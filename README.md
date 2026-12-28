# ZX Spectrum 48K-128K emulator

Simple .NET 11 implementation of Z80 CPU emulator, ULA/AY chip and .Z80/.TAP file format reader.
UI is implemented using cross-platform Avalonia library.

![](images/win7.png)

## Features:

* Runs both under windows and linux
* Can load and play z80 v1 and v2 format apps
* Can play TAP files
* Processor and ULA emulation not coupled with UI
* Clock cycles are emulated, not affected by real time - supports single-frame stepping
* Instruction timing according to specs
* Passes zexdoc and zexall tests
* Capable of running at 1K FPS
* Contains reader of zx spectrum floating point format

## Execution diagnostics

`Emulator.CpuStepCompleted` reports the CPU state before and after each successful CPU tick. The snapshot includes registers, interrupt state, T-states, and the 16K memory-page mapping. `InstructionExecuted` is false for a halted CPU tick that only advances time.

`Emulator.MemoryWritten` reports writes made during a CPU tick, including the logical address, old and new values, and the physical RAM bank when one is mapped. Events carry the same sequence number as the corresponding CPU step. Diagnostics add no memory wrapper or register snapshots when no diagnostic event is subscribed.

```csharp
emulator.CpuStepCompleted += (_, step) =>
{
    var location = step.Before.MemoryMap.Resolve(step.Before.ProgramCounter);
    Console.WriteLine($"{step.Sequence}: {location.Kind} page {location.PageNumber} " +
                      $"{step.Before.ProgramCounter:X4} -> {step.After.ProgramCounter:X4}");
};

emulator.MemoryWritten += (_, write) =>
    Console.WriteLine($"{write.Sequence}: write {write.Value:X2} to {write.Page.Kind} " +
                      $"page {write.Page.PageNumber}:{write.Address:X4}");
```

### Session trace schema 2

Attach `ExecutionTraceRecorder` before loading a snapshot. The desktop UI uses the same recorder.
Each `locations` index identifies an executed version by PC, C000 bank, ROM page and fetched
`bytes` (hex in memory order, captured before the handler). `hits` counts executions.
`successors` counts pairs of consecutive executed versions by index. If an interrupt intervened,
`interruptReturnAddress` gives the logical PC pushed on the stack and `to` is the handler entry.
HALT wait ticks and the unexecuted PC after the last tick do not create locations.

For each instruction byte, `writers` groups fetches by the last instruction that changed the
physical RAM byte. `offset` is relative to PC and `from` is a location index or null for an
interrupt stack write. Original bytes have no writer. `ramWrites` keeps the last value per
physical RAM byte for reconstructing the final state. The trace aggregates observations and
does not retain a timeline or a full memory image per step.

## Bugs and limitations:

* Ubuntu version doesn't react on keydown events
* Sound output supported only on win32
* No joystick support
* AF register undocumented bits 3 and 5 behavior is not completely implemented
* Non-maskable interrupts are not supported
* Output tv signal is done line-by-line instead of pixel-by-pixel, so some game effects look invalid
* Contended memory emulation is not implemented
* R register increment is simplified and based only on instruction size

