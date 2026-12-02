using DoorSim.Hardware;
using DoorSim.Shared.Models;

namespace DoorSim.Tests;

public class KeypadEncodingTests
{
    // -------------------------------------------------------------------------
    // Burst framing
    // -------------------------------------------------------------------------

    [Test]
    [Arguments('0', "0000")]
    [Arguments('1', "0001")]
    [Arguments('5', "0101")]
    [Arguments('9', "1001")]
    [Arguments('*', "1010")]
    [Arguments('#', "1011")]
    public async Task FourBit_EncodesKeyValue(char key, string expected)
    {
        await Assert.That(KeypadEncoding.FourBit(key)).IsEqualTo(expected);
    }

    [Test]
    [Arguments('0', "11110000")]
    [Arguments('1', "11100001")]
    [Arguments('9', "01101001")]
    [Arguments('*', "01011010")]
    [Arguments('#', "01001011")]
    public async Task EightBit_IsInvertedNibbleThenNibble(char key, string expected)
    {
        await Assert.That(KeypadEncoding.EightBit(key)).IsEqualTo(expected);
    }

    [Test]
    public async Task WiegandFrames_FourBit_OneFramePerKey()
    {
        var frames = KeypadEncoding.WiegandFrames("12#", WiegandKeypadMode.FourBit, 0);

        await Assert.That(frames).IsEquivalentTo(new[] { "0001", "0010", "1011" });
    }

    [Test]
    public async Task WiegandFrames_EightBit_OneFramePerKey()
    {
        var frames = KeypadEncoding.WiegandFrames("1*", WiegandKeypadMode.EightBit, 0);

        await Assert.That(frames).IsEquivalentTo(new[] { "11100001", "01011010" });
    }

    // -------------------------------------------------------------------------
    // Pin26
    // -------------------------------------------------------------------------

    [Test]
    public async Task Pin26_FacilityZero_MatchesHandBuiltFrame()
    {
        // FC 0, CN 1234 = 0x04D2. EP covers 0000 0000 0000 (even → 0); OP covers
        // 0100 1101 0010, five ones (already odd → 0).
        const string expected = "0" + "00000000" + "0000010011010010" + "0";

        await Assert.That(KeypadEncoding.Pin26(1234, 0)).IsEqualTo(expected);
    }

    [Test]
    public async Task Pin26_UsesConfiguredFacilityCode()
    {
        // FC 255, CN 1. EP covers eight ones + 0000 (even → 0); OP covers a single one (odd → 0).
        const string expected = "0" + "11111111" + "0000000000000001" + "0";

        await Assert.That(KeypadEncoding.Pin26(1, 255)).IsEqualTo(expected);
    }

    [Test]
    public async Task WiegandFrames_Pin26_OneFramePerSubmittedPin()
    {
        var frames = KeypadEncoding.WiegandFrames("12#345#", WiegandKeypadMode.Pin26, 7);

        await Assert.That(frames).IsEquivalentTo(new[] { KeypadEncoding.Pin26(12, 7), KeypadEncoding.Pin26(345, 7) });
    }

    [Test]
    public async Task WiegandFrames_Pin26_StarClearsBuffer()
    {
        var frames = KeypadEncoding.WiegandFrames("99*42#", WiegandKeypadMode.Pin26, 0);

        await Assert.That(frames).IsEquivalentTo(new[] { KeypadEncoding.Pin26(42, 0) });
    }

    [Test]
    public async Task WiegandFrames_Pin26_LeadingZerosAreAccepted()
    {
        var frames = KeypadEncoding.WiegandFrames("000001#", WiegandKeypadMode.Pin26, 0);

        await Assert.That(frames).IsEquivalentTo(new[] { KeypadEncoding.Pin26(1, 0) });
    }

    [Test]
    [Arguments("1234", "only transmits on '#'")]
    [Arguments("12#34", "only transmits on '#'")]
    [Arguments("#", "at least one digit")]
    [Arguments("12*#", "at least one digit")]
    [Arguments("65536#", "cannot exceed 65535")]
    [Arguments("99999999999999999999#", "cannot exceed 65535")]
    public async Task WiegandFrames_Pin26_InvalidEntry_Throws(string keys, string message)
    {
        await Assert.That(() => KeypadEncoding.WiegandFrames(keys, WiegandKeypadMode.Pin26, 0))
            .Throws<ArgumentException>()
            .WithMessageContaining(message);
    }

    // -------------------------------------------------------------------------
    // Validation
    // -------------------------------------------------------------------------

    [Test]
    [Arguments("", "cannot be empty")]
    [Arguments("12a4", "only the digits")]
    [Arguments("12 4", "only the digits")]
    [Arguments("123456789012345678901234567890123", "cannot exceed 32")]
    public async Task ValidateKeys_Invalid_ReturnsError(string keys, string message)
    {
        await Assert.That(KeypadEncoding.ValidateKeys(keys)).Contains(message);
    }

    [Test]
    public async Task ValidateKeys_AllKeys_IsValid()
    {
        await Assert.That(KeypadEncoding.ValidateKeys("0123456789*#")).IsNull();
    }

    [Test]
    public async Task ValidateFor_DoorWithoutKeypad_ReturnsError()
    {
        var door = MakeDoor(ProtocolType.Osdp) with { HasKeypad = false };

        await Assert.That(KeypadEncoding.ValidateFor(door, "1234#")).Contains("has no keypad");
    }

    [Test]
    public async Task ValidateFor_Osdp_DoesNotRequireHash()
    {
        var door = MakeDoor(ProtocolType.Osdp) with { WiegandKeypadMode = WiegandKeypadMode.Pin26 };

        await Assert.That(KeypadEncoding.ValidateFor(door, "1234")).IsNull();
    }

    [Test]
    public async Task ValidateFor_WiegandFourBit_DoesNotRequireHash()
    {
        await Assert.That(KeypadEncoding.ValidateFor(MakeDoor(ProtocolType.Wiegand), "1234")).IsNull();
    }

    [Test]
    public async Task ValidateFor_WiegandPin26_RequiresHash()
    {
        var door = MakeDoor(ProtocolType.Wiegand) with { WiegandKeypadMode = WiegandKeypadMode.Pin26 };

        await Assert.That(KeypadEncoding.ValidateFor(door, "1234")).Contains("only transmits on '#'");
    }

    [Test]
    public async Task ThrowIfInvalid_NoKeypad_ThrowsInvalidOperation()
    {
        var door = MakeDoor(ProtocolType.Wiegand) with { HasKeypad = false };

        await Assert.That(() => KeypadEncoding.ThrowIfInvalid(door, "1"))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task EffectiveMode_NullIsFourBit()
    {
        await Assert.That(KeypadEncoding.EffectiveMode(MakeDoor(ProtocolType.Wiegand))).IsEqualTo(WiegandKeypadMode.FourBit);
    }

    private static DoorConfiguration MakeDoor(ProtocolType protocol) => new(
        1, "Keypad Door", protocol,
        null, null, null, null, null, null, null, null, null, null, null, null, null,
        HasKeypad: true);
}
