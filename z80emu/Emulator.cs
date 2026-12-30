namespace z80emu
{
    using System;
    using System.Collections.Generic;
    using System.Drawing;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using z80emu.Loader;

    public class Emulator
    {
        private IComputer speccy;
        private TapePlayer player;
        private object sync = new object();
        private IMemory observedMemory;
        private IMemory observedMemoryTarget;
        private readonly List<MemoryWrittenEventArgs> pendingMemoryWrites = new List<MemoryWrittenEventArgs>();
        private readonly List<MemoryAccessSample> pendingMemoryAccesses = new List<MemoryAccessSample>();
        private long executionSequence;
        private long activeExecutionSequence;
        private ushort activeProgramCounter;

        public Emulator(bool use128K = false, ILoader loader = null)
        {
            this.speccy = use128K ? new Spectrum128K(loader) : new Spectrum48K(loader);
            this.player = new TapePlayer(this.speccy.CPU.Clock);
        }

        public FrameEventArgs RunToNextFrame(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                lock (this.sync)
                {
                    bool continueExecution = TickCpu();
                    if (!continueExecution)
                    {
                        break;
                    }

                    this.speccy.ULA.SetMic(this.player.Tick());
                    var result = this.speccy.ULA.Tick(this.speccy.Memory);
                    
                    if (result.hasVideo)
                    {
                        var count = this.speccy.ULA.FrameCount;
                        var frame = this.speccy.ULA.GetVideoFrame();
                        var palette = this.speccy.ULA.Palette;
                        return new FrameEventArgs(frame, palette, count);
                    }
                }
            }
            return null;
        }

        public void Run(Func<int> delay, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                lock (this.sync)
                {
                    bool continueExecution = TickCpu();
                    if (!continueExecution)
                    {
                        break;
                    }

                    this.speccy.ULA.SetMic(this.player.Tick());
                    var result = this.speccy.ULA.Tick(this.speccy.Memory);
                    
                    if (result.hasSound)
                    {
                        var frame = this.speccy.ULA.GetSoundFrame();
                        this.NextSound.Invoke(new SoundEventArgs(frame, 0));
                    }

                    if (this.speccy is Spectrum128K s)
                    {
                        var flags = s.EXT.Tick();
                        if (flags.HasFlag(ChannelFlags.ChannelA))
                            this.NextSound.Invoke(new SoundEventArgs(s.EXT.GetSoundFrame(0), 1));
                        if (flags.HasFlag(ChannelFlags.ChannelB))
                            this.NextSound.Invoke(new SoundEventArgs(s.EXT.GetSoundFrame(1), 2));
                        if (flags.HasFlag(ChannelFlags.ChannelC))
                            this.NextSound.Invoke(new SoundEventArgs(s.EXT.GetSoundFrame(2), 3));
                    }

                    if (result.hasVideo)
                    {
                        var sleepMsec = delay();
                        if (sleepMsec != 0) // 0 removes sleep call
                        {
                            Thread.Sleep(sleepMsec);
                        }

                        var count = this.speccy.ULA.FrameCount;
                        var frame = this.speccy.ULA.GetVideoFrame();
                        var palette = this.speccy.ULA.Palette;
                        this.NextFrame.Invoke(new FrameEventArgs(frame, palette, count));
                    }
                }
            }
        }

        public Color[] Palette => this.speccy.ULA.Palette;
        public int SoundFrameSize => this.speccy.ULA.GetSettings().SoundFrameSize;
        public int SoundSamplesPerSec => this.speccy.ULA.GetSettings().SoundSamplesPerSec;
        public int SoundChannelsCount => this.speccy.ULA.GetSettings().SoundChannelsCount;
        public int VideoFrameSize => this.speccy.ULA.GetSettings().VideoFrameSize;

        /// <summary>Raised after each successful CPU tick. Handlers run synchronously on the emulation thread.</summary>
        public event EventHandler<CpuStepCompletedEventArgs> CpuStepCompleted;

        /// <summary>Raised after a CPU tick for each memory write made during that tick.</summary>
        public event EventHandler<MemoryWrittenEventArgs> MemoryWritten;

        // Consumers that need an atomic tick must see the step and its writes together.
        internal event Action<CpuStepCompletedEventArgs, MemoryWrittenEventArgs[], MemoryAccessSample[]> TickRecorded;

        /// <summary>Raised after a Z80 snapshot has been loaded successfully.</summary>
        public event EventHandler<SnapshotLoadedEventArgs> SnapshotLoaded;

        public CpuStateSnapshot GetStateSnapshot()
        {
            lock (this.sync)
            {
                return CaptureState(this.speccy.CPU);
            }
        }

        public void KeyDown(Key key)=> this.speccy.ULA.KeyDown(key);

        public void KeyUp(Key key) => this.speccy.ULA.KeyUp(key);

        public void Dump() => this.speccy.CPU.Dump(this.speccy.Memory);

        public void Load(string file)
        {
            if (file.ToUpper().EndsWith(".TAP"))
            {
                this.player.Load(file);
                return;
            }

            LoadZ80(File.ReadAllBytes(file));
        }

        public void LoadZ80(byte[] data)
        {
            lock(this.sync)
            {
                var fmt = new Z80Format(data);
                this.speccy = fmt.LoadZ80();
                this.observedMemory = null;
                this.observedMemoryTarget = null;
                var snapshotSha256 = Convert.ToHexString(SHA256.HashData(data));
                SnapshotLoaded?.Invoke(this, new SnapshotLoadedEventArgs(snapshotSha256));
            }
        }

        public void LoadSample()
        {
            var loader = new ResourceLoader();
            LoadZ80(loader.SampleSnapshot());
        }

        public event NextFrameEventHandler NextFrame = delegate {};
        public event NextSoundEventHandler NextSound = delegate {};

        private bool TickCpu()
        {
            var cpu = this.speccy.CPU;
            var recorder = TickRecorded;
            var observeStep = CpuStepCompleted != null || recorder != null;
            var before = observeStep ? CaptureState(cpu) : default;
            var instructionExecuted = !cpu.Halted;
            var sequence = this.executionSequence + 1;
            this.pendingMemoryWrites.Clear();
            this.pendingMemoryAccesses.Clear();
            this.activeExecutionSequence = sequence;
            this.activeProgramCounter = cpu.regPC.Value;

            bool continueExecution;
            try
            {
                cpu.CaptureEncoding = observeStep;
                continueExecution = cpu.Tick(GetExecutionMemory(recorder != null));
            }
            catch
            {
                this.pendingMemoryWrites.Clear();
                this.pendingMemoryAccesses.Clear();
                throw;
            }

            if (!continueExecution)
            {
                this.pendingMemoryWrites.Clear();
                this.pendingMemoryAccesses.Clear();
                return false;
            }

            this.executionSequence = sequence;
            var after = observeStep ? CaptureState(cpu) : default;
            var writes = this.pendingMemoryWrites.ToArray();
            var accesses = this.pendingMemoryAccesses.ToArray();
            this.pendingMemoryWrites.Clear();
            this.pendingMemoryAccesses.Clear();

            if (observeStep)
            {
                var step = new CpuStepCompletedEventArgs(sequence, before, after, instructionExecuted)
                {
                    Encoding = instructionExecuted ? cpu.LastEncoding : default,
                    InterruptReturnAddress = cpu.InterruptReturnAddress
                };
                recorder?.Invoke(step, writes, accesses);
                CpuStepCompleted?.Invoke(this, step);
            }

            foreach (var write in writes)
            {
                MemoryWritten?.Invoke(this, write);
            }

            return true;
        }

        private IMemory GetExecutionMemory(bool recording)
        {
            if (!recording && MemoryWritten == null)
            {
                return this.speccy.Memory;
            }

            if (this.observedMemory == null || !ReferenceEquals(this.observedMemoryTarget, this.speccy.Memory))
            {
                this.observedMemoryTarget = this.speccy.Memory;
                this.observedMemory = new ObservedMemory(this.observedMemoryTarget, this);
            }

            return this.observedMemory;
        }

        private void RecordMemoryWrite(ushort address, byte previousValue, byte value)
        {
            var mapping = CaptureMemoryMap().Resolve(address);
            this.pendingMemoryAccesses.Add(new MemoryAccessSample(
                this.activeExecutionSequence,
                this.activeProgramCounter,
                address,
                mapping,
                value,
                IsWrite: true,
                IsInterrupt: this.speccy.CPU.InterruptReturnAddress.HasValue));
            this.pendingMemoryWrites.Add(new MemoryWrittenEventArgs(
                this.activeExecutionSequence,
                address,
                mapping,
                previousValue,
                value)
            {
                IsInterruptWrite = this.speccy.CPU.InterruptReturnAddress.HasValue
            });
        }

        private void RecordMemoryRead(ushort address, MemoryPageMapping mapping, byte value)
        {
            this.pendingMemoryAccesses.Add(new MemoryAccessSample(
                this.activeExecutionSequence,
                this.activeProgramCounter,
                address,
                mapping,
                value,
                IsWrite: false,
                IsInterrupt: this.speccy.CPU.InterruptReturnAddress.HasValue));
        }

        private CpuStateSnapshot CaptureState(CPU cpu)
        {
            return new CpuStateSnapshot(
                cpu.regPC.Value,
                cpu.regSP.Value,
                cpu.regAF.Value,
                cpu.Registers.BC.Value,
                cpu.Registers.DE.Value,
                cpu.Registers.HL.Value,
                cpu.regIX.Value,
                cpu.regIY.Value,
                cpu.regAFx.Value,
                cpu.RegistersCopy.BC.Value,
                cpu.RegistersCopy.DE.Value,
                cpu.RegistersCopy.HL.Value,
                cpu.regI.Value,
                cpu.regR.Value,
                cpu.IFF1,
                cpu.IFF2,
                cpu.InterruptMode,
                cpu.Halted,
                cpu.Clock.Ticks,
                CaptureMemoryMap());
        }

        private MemoryMapSnapshot CaptureMemoryMap()
        {
            if (this.speccy is Spectrum128K spectrum128)
            {
                return spectrum128.MemoryExt.GetMapSnapshot();
            }

            return new MemoryMapSnapshot(
                new MemoryPageMapping(0x0000, MemoryPageKind.Rom, 0),
                new MemoryPageMapping(0x4000, MemoryPageKind.Ram, null),
                new MemoryPageMapping(0x8000, MemoryPageKind.Ram, null),
                new MemoryPageMapping(0xC000, MemoryPageKind.Ram, null));
        }

        private sealed class ObservedMemory : IMemory
        {
            private readonly IMemory inner;
            private readonly Emulator emulator;

            public ObservedMemory(IMemory inner, Emulator emulator)
            {
                this.inner = inner;
                this.emulator = emulator;
            }

            public void Dump() => this.inner.Dump();

            public byte ReadByte(ushort offset)
            {
                var value = this.inner.ReadByte(offset);
                this.emulator.RecordMemoryRead(offset, this.emulator.CaptureMemoryMap().Resolve(offset), value);
                return value;
            }

            public void WriteByte(ushort offset, byte data)
            {
                var previousValue = this.inner.ReadByte(offset);
                this.inner.WriteByte(offset, data);
                var value = this.inner.ReadByte(offset);
                this.emulator.RecordMemoryWrite(offset, previousValue, value);
            }

            public ReadOnlySpan<byte> ReadScreen(ushort offset, ushort size) => this.inner.ReadScreen(offset, size);
        }
    }
}
