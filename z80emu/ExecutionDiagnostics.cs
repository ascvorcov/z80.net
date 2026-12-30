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

        /// <summary>Aggregated data-memory accesses observed during execution.</summary>
        [JsonPropertyName("memoryAccesses")]
        public List<TraceMemoryAccess> MemoryAccesses { get; init; } = new List<TraceMemoryAccess>();
    }

    public sealed class TraceLocation
    {
        [JsonPropertyName("address")]
        public ushort Address { get; init; }

        [JsonPropertyName("c000Bank")]
        public int? C000Bank { get; init; }

        // Schema 2 adds the fetched bytes, page context and observed version-to-version edges.
        [JsonPropertyName("romPage")]
        public int? RomPage { get; init; }

        [JsonPropertyName("bytes")]
        public string Bytes { get; init; } = string.Empty;

        [JsonPropertyName("hits")]
        public long Hits { get; init; }

        [JsonPropertyName("successors")]
        public List<TraceEdge> Successors { get; init; } = new List<TraceEdge>();

        [JsonPropertyName("writers")]
        public List<TraceCodeWriter> Writers { get; init; } = new List<TraceCodeWriter>();
    }

    /// <summary>Last value-changing write seen for an instruction byte before one or more fetches.</summary>
    public sealed class TraceCodeWriter
    {
        [JsonPropertyName("offset")]
        public int Offset { get; init; }

        /// <summary>Location index of the writer, or null for an interrupt stack write.</summary>
        [JsonPropertyName("from")]
        public int? From { get; init; }

        [JsonPropertyName("fetches")]
        public long Fetches { get; init; }
    }

    public sealed class TraceEdge
    {
        /// <summary>Zero-based index in the document's locations array.</summary>
        [JsonPropertyName("to")]
        public int To { get; init; }

        [JsonPropertyName("count")]
        public long Count { get; init; }

        [JsonPropertyName("interruptReturnAddress")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ushort? InterruptReturnAddress { get; init; }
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

    public enum TraceMemoryAccessKind
    {
        Read,
        Write
    }

    /// <summary>
    /// A byte memory access attributed to the instruction that caused it. Entries
    /// are aggregated by source, address, mapping and access kind.
    /// </summary>
    public sealed class TraceMemoryAccess
    {
        [JsonPropertyName("sourceAddress")]
        public ushort SourceAddress { get; init; }

        [JsonPropertyName("address")]
        public ushort Address { get; init; }

        [JsonPropertyName("kind")]
        public TraceMemoryAccessKind Kind { get; init; }

        /// <summary>Width of the observed byte access, in bits.</summary>
        [JsonPropertyName("width")]
        public int Width { get; init; } = 8;

        [JsonPropertyName("bank")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Bank { get; init; }

        [JsonPropertyName("romPage")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RomPage { get; init; }

        [JsonPropertyName("value")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public byte? Value { get; init; }

        [JsonPropertyName("count")]
        public long Count { get; init; } = 1;
    }

    /// <summary>Instruction bytes in fetch order, low byte first. Empty on HALT wait cycles.</summary>
    public readonly record struct InstructionEncoding(uint Packed, byte Length)
    {
        internal static InstructionEncoding Read(IMemory memory, ushort pc, byte length)
        {
            if (length is < 1 or > 4)
                throw new InvalidOperationException($"Unexpected instruction length {length}.");
            uint packed = 0;
            for (var i = 0; i < length; i++)
                packed |= (uint)memory.ReadByte(unchecked((ushort)(pc + i))) << (8 * i);
            return new InstructionEncoding(packed, length);
        }

        public string ToHex()
        {
            Span<byte> buffer = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer, Packed);
            return Convert.ToHexString(buffer[..Length]);
        }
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
        public InstructionEncoding Encoding { get; init; }
        /// <summary>PC pushed by an interrupt accepted at the end of this tick, if any.</summary>
        public ushort? InterruptReturnAddress { get; init; }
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
        public bool IsInterruptWrite { get; init; }
        public bool ValueChanged => PreviousValue != Value;
    }

    internal readonly record struct MemoryAccessSample(
        long Sequence,
        ushort SourceAddress,
        ushort Address,
        MemoryPageMapping Page,
        byte Value,
        bool IsWrite,
        bool IsInterrupt);
}
