using System;
using System.Collections.Generic;
using System.Linq;

namespace z80emu;

/// <summary>Complete CPU and 64K memory input for deterministic function tests.</summary>
public sealed record Z80MachineState(
    byte A,
    byte F,
    byte B,
    byte C,
    byte D,
    byte E,
    byte H,
    byte L,
    ushort IX,
    ushort IY,
    ushort SP,
    ushort PC,
    byte I,
    byte R,
    bool IFF1,
    bool IFF2,
    int InterruptMode,
    byte[] Memory);

public sealed record Z80PortAccess(bool IsWrite, byte Port, byte Value);

public sealed record Z80ExecutionResult(
    Z80MachineState State,
    int Instructions,
    bool Returned,
    IReadOnlyList<Z80PortAccess> PortAccesses);

/// <summary>
/// Runs a machine state directly through the z80.net CPU implementation.
/// The runner contains no host-native execution path.
/// </summary>
public sealed class DeterministicRunner
{
    public Z80ExecutionResult Run(
        Z80MachineState initial,
        ReadOnlySpan<byte> program,
        ushort programAddress,
        ushort returnAddress,
        int instructionLimit = 256)
    {
        if (initial.Memory.Length != 0x10000)
            throw new ArgumentException("The deterministic runner needs exactly 65536 memory bytes.", nameof(initial));
        if (instructionLimit < 1)
            throw new ArgumentOutOfRangeException(nameof(instructionLimit));
        if (programAddress + program.Length > 0x10000)
            throw new ArgumentException("The program does not fit in the 64K address space.", nameof(program));

        var memoryBytes = initial.Memory.ToArray();
        program.CopyTo(memoryBytes.AsSpan(programAddress));
        var memory = new Memory(memoryBytes);
        var cpu = new CPU();
        var portAccesses = new List<Z80PortAccess>();

        cpu.regAF.A.Value = initial.A;
        cpu.regAF.F.Value = initial.F;
        cpu.Registers.BC.High.Value = initial.B;
        cpu.Registers.BC.Low.Value = initial.C;
        cpu.Registers.DE.High.Value = initial.D;
        cpu.Registers.DE.Low.Value = initial.E;
        cpu.Registers.HL.High.Value = initial.H;
        cpu.Registers.HL.Low.Value = initial.L;
        cpu.regIX.Value = initial.IX;
        cpu.regIY.Value = initial.IY;
        cpu.regSP.Value = initial.SP;
        cpu.regPC.Value = initial.PC;
        cpu.regI.Value = initial.I;
        cpu.regR.Value = initial.R;
        cpu.IFF1 = initial.IFF1;
        cpu.IFF2 = initial.IFF2;
        cpu.InterruptMode = initial.InterruptMode;

        for (var port = 0; port <= byte.MaxValue; port++)
            cpu.Port.Bind((byte)port, new RecordingDevice((byte)port, portAccesses));

        var executed = 0;
        var returned = false;
        while (executed < instructionLimit)
        {
            if (!cpu.Tick(memory)) break;
            executed++;
            if (cpu.regPC.Value == returnAddress)
            {
                returned = true;
                break;
            }
        }

        var state = new Z80MachineState(
            cpu.regAF.A.Value,
            cpu.regAF.F.Value,
            cpu.Registers.BC.High.Value,
            cpu.Registers.BC.Low.Value,
            cpu.Registers.DE.High.Value,
            cpu.Registers.DE.Low.Value,
            cpu.Registers.HL.High.Value,
            cpu.Registers.HL.Low.Value,
            cpu.regIX.Value,
            cpu.regIY.Value,
            cpu.regSP.Value,
            cpu.regPC.Value,
            cpu.regI.Value,
            cpu.regR.Value,
            cpu.IFF1,
            cpu.IFF2,
            cpu.InterruptMode,
            memoryBytes);
        return new(state, executed, returned, portAccesses.ToArray());
    }

    private sealed class RecordingDevice(byte port, ICollection<Z80PortAccess> accesses) : IDevice
    {
        public byte Read(byte highPart)
        {
            accesses.Add(new(false, port, 0));
            return 0;
        }

        public void Write(byte highPart, byte value) => accesses.Add(new(true, port, value));

        public event EventHandler Interrupt
        {
            add { }
            remove { }
        }
    }
}
