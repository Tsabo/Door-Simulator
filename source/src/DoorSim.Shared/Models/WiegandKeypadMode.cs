using System.ComponentModel;

namespace DoorSim.Shared.Models;

[Description("How keypad presses are encoded on the Wiegand data lines.")]
public enum WiegandKeypadMode
{
    [Description("4 bits per key (HID default) — 0-9 as their value, * = 1010, # = 1011.")]
    FourBit,

    [Description("8 bits per key — inverted nibble followed by the key nibble (e.g. 1 = 11100001).")]
    EightBit,

    [Description("Buffered PIN — digits are collected until # and sent as the card number of a 26-bit frame with the configured facility code.")]
    Pin26,
}
