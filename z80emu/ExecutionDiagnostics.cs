using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace z80emu
{
    public enum MemoryPageKind
    {
        Rom,
        Ram
    }

    public readonly record struct MemoryPageMapping(ushort StartAddress, MemoryPageKind Kind, int? PageNumber);

    public readonly record struct MemoryMapSnapshot(
        MemoryPageMapping Page0000,
        MemoryPageMapping Page4000,
        MemoryPageMapping Page8000,
        MemoryPageMapping PageC000)
    {
        public MemoryPageMapping Resolve(ushort address)
        {
            return address switch
            {
                < 0x4000 => Page0000,
                < 0x8000 => Page4000,
                < 0xC000 => Page8000,
                _ => PageC000
            };
        }
    }

    public readonly record struct CpuStateSnapshot(
        ushort ProgramCounter,
        ushort StackPointer,
        ushort AF,
        ushort BC,
        ushort DE,
        ushort HL,
        ushort IX,
        ushort IY,
        ushort AFAlternate,
        ushort BCAlternate,
        ushort DEAlternate,
        ushort HLAlternate,
        byte I,
        byte R,
        bool IFF1,
        bool IFF2,
        int InterruptMode,
        bool IsHalted,
        long TStates,
        MemoryMapSnapshot MemoryMap);

    public sealed class SnapshotLoadedEventArgs : EventArgs
    {
        public SnapshotLoadedEventArgs(string snapshotSha256)
        {
            SnapshotSha256 = snapshotSha256;
        }

        public string SnapshotSha256 { get; }
    }

    public sealed class ExecutionTraceDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; init; } = 1;

        [JsonPropertyName("snapshotSha256")]
        public string SnapshotSha256 { get; init; } = string.Empty;

        [JsonPropertyName("cpuTicks")]
        public long CpuTicks { get; init; }

        [JsonPropertyName("executedInstructions")]
        public long ExecutedInstructions { get; init; }

        [JsonPropertyName("locations")]
        public List<TraceLocation> Locations { get; init; } = new List<TraceLocation>();

        [JsonPropertyName("ramWrites")]
        public List<TraceRamWrite> RamWrites { get; init; } = new List<TraceRamWrite>();
    }

    public sealed class TraceLocation
    {
        [JsonPropertyName("address")]
        public ushort Address { get; init; }

        [JsonPropertyName("c000Bank")]
        public int? C000Bank { get; init; }
    }

    public sealed class TraceRamWrite
    {
        [JsonPropertyName("address")]
        public ushort Address { get; init; }

        [JsonPropertyName("bank")]
        public int? Bank { get; init; }

        [JsonPropertyName("value")]
        public byte Value { get; init; }
    }

    public sealed class CpuStepCompletedEventArgs : EventArgs
    {
        public CpuStepCompletedEventArgs(long sequence, CpuStateSnapshot before, CpuStateSnapshot after, bool instructionExecuted)
        {
            Sequence = sequence;
            Before = before;
            After = after;
            InstructionExecuted = instructionExecuted;
        }

        public long Sequence { get; }
        public CpuStateSnapshot Before { get; }
        public CpuStateSnapshot After { get; }
        public bool InstructionExecuted { get; }
    }

    public sealed class MemoryWrittenEventArgs : EventArgs
    {
        public MemoryWrittenEventArgs(long sequence, ushort address, MemoryPageMapping page, byte previousValue, byte value)
        {
            Sequence = sequence;
            Address = address;
            Page = page;
            PreviousValue = previousValue;
            Value = value;
        }

        public long Sequence { get; }
        public ushort Address { get; }
        public MemoryPageMapping Page { get; }
        public byte PreviousValue { get; }
        public byte Value { get; }
        public bool ValueChanged => PreviousValue != Value;
    }
}
