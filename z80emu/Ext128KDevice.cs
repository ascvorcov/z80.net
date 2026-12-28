using System;
using System.Buffers;

namespace z80emu
{
    class Ext128KDevice : IDevice
    {
        private AYChip ay;
        private MemoryExtended memory;
        private Clock clock;

        public Ext128KDevice(MemoryExtended memory, AYChip ay, Clock clock)
        {
            this.memory = memory;
            this.ay = ay;
            this.clock = clock;
        }

        event EventHandler IDevice.Interrupt
        {
            add{} remove{} // unused
        }

        byte IDevice.Read(byte highPart)
        {
            if (highPart == 0xFF)
            {
                return this.ay.GetSelectedRegister();
            }
            else if (highPart == 0xBF)
            {
                return this.ay.ReadFromSelectedRegister();
            }

            return 0xFF;
        }

        void IDevice.Write(byte highPart, byte value)
        {
            if (highPart == 0xFF)
            {
                this.ay.SelectRegister(value);
            }
            else if (highPart == 0xBF)
            {
                this.ay.WriteToSelectedRegister(value);
            }
            else if (highPart == 0x7F)
            {
                this.memory.ApplyPaging(value);
            }
        }

        public ChannelFlags Tick() => this.ay.Tick(clock.Ticks / 2);

        public byte[] GetSoundFrame(int channel) => this.ay.GetSoundFrame(channel);
    }
}
