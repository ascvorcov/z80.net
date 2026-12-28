using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace z80emu
{
    /// <summary>Collects instruction versions, their transitions and the latest RAM writes for the currently loaded snapshot.</summary>
    public sealed class ExecutionTraceRecorder : IDisposable
    {
        private readonly object sync = new object();
        private readonly Emulator emulator;
        private readonly record struct VersionKey(ushort Address, int? Bank, int? Rom, InstructionEncoding Encoding);
        private sealed class Version
        {
            public VersionKey Key;
            public long Hits;
            public Dictionary<(int Offset, int? From), long> Writers;
            public readonly Dictionary<(int To, ushort? InterruptReturnAddress), long> Successors = new();

            public TraceLocation Export() => new TraceLocation
            {
                Address = Key.Address,
                C000Bank = Key.Bank,
                RomPage = Key.Rom,
                Bytes = Key.Encoding.ToHex(),
                Hits = Hits,
                Writers = Writers?.Select(entry => new TraceCodeWriter
                {
                    Offset = entry.Key.Offset,
                    From = entry.Key.From,
                    Fetches = entry.Value
                }).ToList() ?? new List<TraceCodeWriter>(),
                Successors = Successors.Select(edge => new TraceEdge
                {
                    To = edge.Key.To,
                    Count = edge.Value,
                    InterruptReturnAddress = edge.Key.InterruptReturnAddress
                }).ToList()
            };
        }

        private readonly Dictionary<VersionKey, int> indices = new();
        private readonly List<Version> locations = new();
        private readonly Dictionary<(int Bank, int Offset), TraceRamWrite> ramWrites = new();
        private readonly Dictionary<(int Bank, int Offset), int?> lastChange = new();
        private int previous = -1;
        private ushort? pendingInterrupt;
        private string snapshotSha256 = string.Empty;
        private bool isRecording;
        private bool disposed;
        private long cpuTicks;
        private long executedInstructions;

        public ExecutionTraceRecorder(Emulator emulator)
        {
            this.emulator = emulator ?? throw new ArgumentNullException(nameof(emulator));
            this.emulator.SnapshotLoaded += OnSnapshotLoaded;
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
                this.emulator.TickRecorded -= OnTickRecorded;
                this.isRecording = false;
            }
        }

        public ExecutionTraceDocument GetSnapshot()
        {
            lock (this.sync)
            {
                return new ExecutionTraceDocument
                {
                    SchemaVersion = 2,
                    SnapshotSha256 = this.snapshotSha256,
                    CpuTicks = this.cpuTicks,
                    ExecutedInstructions = this.executedInstructions,
                    // Array order is the stable version ID. Do not sort after collecting edges.
                    Locations = this.locations.Select(location => location.Export()).ToList(),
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
            lock (this.sync)
            {
                this.disposed = true;
                this.emulator.SnapshotLoaded -= OnSnapshotLoaded;
                Stop();
            }
        }

        private void OnSnapshotLoaded(object sender, SnapshotLoadedEventArgs args)
        {
            lock (this.sync)
            {
                if (this.disposed) return;
                if (!this.isRecording)
                    this.emulator.TickRecorded += OnTickRecorded;
                this.indices.Clear();
                this.locations.Clear();
                this.previous = -1;
                this.pendingInterrupt = null;
                this.ramWrites.Clear();
                this.lastChange.Clear();
                this.snapshotSha256 = args.SnapshotSha256;
                this.cpuTicks = 0;
                this.executedInstructions = 0;
                this.isRecording = true;
            }
        }

        private void OnTickRecorded(CpuStepCompletedEventArgs args, MemoryWrittenEventArgs[] writes)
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
                    RecordVersion(args.Before, args.Encoding);
                    this.pendingInterrupt = null;
                }

                // Idle HALT cycles do not execute instructions, but can accept an interrupt.
                if (args.InterruptReturnAddress.HasValue)
                    this.pendingInterrupt = args.InterruptReturnAddress;

                // Stop/Save from the UI cannot cut between this fetch and its own writes.
                foreach (var write in writes)
                    RecordWrite(write);
            }
        }

        private void RecordWrite(MemoryWrittenEventArgs args)
        {
            if (args.Page.Kind != MemoryPageKind.Ram)
                return;

            var physical = Physical(args.Address, args.Page.PageNumber);
            if (args.ValueChanged)
                this.lastChange[physical] = args.IsInterruptWrite ? null : this.previous;
            this.ramWrites[physical] = new TraceRamWrite
            {
                Address = args.Address,
                Bank = args.Page.PageNumber,
                Value = args.Value
            };
        }

        // On 128K the fixed pages and the paged window may alias the same RAM byte.
        private static (int Bank, int Offset) Physical(ushort address, int? bank) =>
            bank.HasValue ? (bank.Value, address & 0x3FFF) : (-1, address);

        private void RecordVersion(CpuStateSnapshot state, InstructionEncoding encoding)
        {
            var key = new VersionKey(state.ProgramCounter, state.MemoryMap.PageC000.PageNumber,
                state.MemoryMap.Page0000.PageNumber, encoding);
            if (!this.indices.TryGetValue(key, out var index))
            {
                index = this.locations.Count;
                this.indices.Add(key, index);
                this.locations.Add(new Version { Key = key });
            }

            var version = this.locations[index];
            version.Hits++;
            for (var i = 0; i < encoding.Length; i++)
            {
                var address = unchecked((ushort)(state.ProgramCounter + i));
                var page = state.MemoryMap.Resolve(address);
                if (page.Kind != MemoryPageKind.Ram ||
                    !this.lastChange.TryGetValue(Physical(address, page.PageNumber), out var writer))
                    continue;
                version.Writers ??= new();
                version.Writers.TryGetValue((i, writer), out var fetches);
                version.Writers[(i, writer)] = fetches + 1;
            }

            if (this.previous >= 0)
            {
                var edges = this.locations[this.previous].Successors;
                var transition = (index, this.pendingInterrupt);
                edges.TryGetValue(transition, out var count);
                edges[transition] = count + 1;
            }
            this.previous = index;
        }
    }
}
