using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace z80emu
{
    /// <summary>Collects compact code-coverage and final RAM-write data for the currently loaded snapshot.</summary>
    public sealed class ExecutionTraceRecorder : IDisposable
    {
        private readonly object sync = new object();
        private readonly Emulator emulator;
        private readonly HashSet<(int Bank, ushort Address)> locations = new HashSet<(int Bank, ushort Address)>();
        private readonly Dictionary<(int Bank, ushort Address), TraceRamWrite> ramWrites = new Dictionary<(int Bank, ushort Address), TraceRamWrite>();
        private string snapshotSha256 = string.Empty;
        private bool isRecording;
        private long cpuTicks;
        private long executedInstructions;

        public ExecutionTraceRecorder(Emulator emulator)
        {
            this.emulator = emulator ?? throw new ArgumentNullException(nameof(emulator));
            this.emulator.SnapshotLoaded += OnSnapshotLoaded;
            this.emulator.CpuStepCompleted += OnCpuStepCompleted;
            this.emulator.MemoryWritten += OnMemoryWritten;
        }

        public bool IsRecording
        {
            get
            {
                lock (this.sync)
                {
                    return this.isRecording;
                }
            }
        }

        public void Stop()
        {
            lock (this.sync)
            {
                this.isRecording = false;
            }
        }

        public ExecutionTraceDocument GetSnapshot()
        {
            lock (this.sync)
            {
                return new ExecutionTraceDocument
                {
                    SnapshotSha256 = this.snapshotSha256,
                    CpuTicks = this.cpuTicks,
                    ExecutedInstructions = this.executedInstructions,
                    Locations = this.locations
                        .OrderBy(location => location.Bank)
                        .ThenBy(location => location.Address)
                        .Select(location => new TraceLocation
                        {
                            Address = location.Address,
                            C000Bank = location.Bank < 0 ? (int?)null : location.Bank
                        })
                        .ToList(),
                    RamWrites = this.ramWrites.Values
                        .OrderBy(write => write.Bank)
                        .ThenBy(write => write.Address)
                        .ToList()
                };
            }
        }

        public void Save(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var document = GetSnapshot();
            if (string.IsNullOrWhiteSpace(document.SnapshotSha256))
            {
                throw new InvalidOperationException("No Z80 snapshot has been loaded for this trace.");
            }

            var json = JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public void Dispose()
        {
            this.emulator.SnapshotLoaded -= OnSnapshotLoaded;
            this.emulator.CpuStepCompleted -= OnCpuStepCompleted;
            this.emulator.MemoryWritten -= OnMemoryWritten;
            Stop();
        }

        private void OnSnapshotLoaded(object sender, SnapshotLoadedEventArgs args)
        {
            lock (this.sync)
            {
                this.locations.Clear();
                this.ramWrites.Clear();
                this.snapshotSha256 = args.SnapshotSha256;
                this.cpuTicks = 0;
                this.executedInstructions = 0;
                this.isRecording = true;
            }
        }

        private void OnCpuStepCompleted(object sender, CpuStepCompletedEventArgs args)
        {
            lock (this.sync)
            {
                if (!this.isRecording)
                {
                    return;
                }

                this.cpuTicks++;
                if (args.InstructionExecuted)
                {
                    this.executedInstructions++;
                    AddLocation(args.Before);
                }

                if (args.After.ProgramCounter != args.Before.ProgramCounter && !args.After.IsHalted)
                {
                    AddLocation(args.After);
                }
            }
        }

        private void OnMemoryWritten(object sender, MemoryWrittenEventArgs args)
        {
            if (args.Page.Kind != MemoryPageKind.Ram)
            {
                return;
            }

            lock (this.sync)
            {
                if (!this.isRecording)
                {
                    return;
                }

                var bank = args.Page.PageNumber ?? -1;
                this.ramWrites[(bank, args.Address)] = new TraceRamWrite
                {
                    Address = args.Address,
                    Bank = args.Page.PageNumber,
                    Value = args.Value
                };
            }
        }

        private void AddLocation(CpuStateSnapshot state)
        {
            var bank = state.MemoryMap.PageC000.PageNumber ?? -1;
            this.locations.Add((bank, state.ProgramCounter));
        }
    }
}
