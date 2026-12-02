using DoorSim.Hardware;
using DoorSim.Shared.Models;
using OSDP.Net.Model.CommandData;

namespace DoorSim.Tests;

public class OsdpTextMapperTests
{
    [Test]
    public async Task Blank_IsRowsOfSpaces()
    {
        await Assert.That(OsdpTextMapper.Blank(2, 4)).IsEquivalentTo(new[] { "    ", "    " });
    }

    [Test]
    public async Task SizeOf_NullsResolveToDefaults()
    {
        var size = OsdpTextMapper.SizeOf(MakeDoor());

        await Assert.That(size).IsEqualTo((ReaderDisplayDefaults.Rows, ReaderDisplayDefaults.Columns));
    }

    [Test]
    public async Task Apply_WritesAtRowAndColumn()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(2, 6), 2, 3, "AB", false);

        await Assert.That(lines).IsEquivalentTo(new[] { "      ", "  AB  " });
    }

    [Test]
    public async Task Apply_NoWrap_TruncatesAtEndOfRow()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(2, 4), 1, 3, "ABCD", false);

        await Assert.That(lines).IsEquivalentTo(new[] { "  AB", "    " });
    }

    [Test]
    public async Task Apply_Wrap_ContinuesOnNextRow()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(2, 4), 1, 3, "ABCD", true);

        await Assert.That(lines).IsEquivalentTo(new[] { "  AB", "CD  " });
    }

    [Test]
    public async Task Apply_Wrap_StopsAtEndOfDisplay()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(1, 4), 1, 1, "ABCDEF", true);

        await Assert.That(lines).IsEquivalentTo(new[] { "ABCD" });
    }

    [Test]
    public async Task Apply_ZeroRowAndColumn_TreatedAsOne()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(1, 4), 0, 0, "X", false);

        await Assert.That(lines).IsEquivalentTo(new[] { "X   " });
    }

    [Test]
    public async Task Apply_RowOffDisplay_WritesNothing()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(2, 4), 3, 1, "X", true);

        await Assert.That(lines).IsEquivalentTo(new[] { "    ", "    " });
    }

    [Test]
    public async Task Apply_NonPrintable_RendersAsSpace()
    {
        var lines = OsdpTextMapper.Apply(OsdpTextMapper.Blank(1, 4), 1, 1, "A\u0001B", false);

        await Assert.That(lines).IsEquivalentTo(new[] { "A B " });
    }

    [Test]
    public async Task Apply_OverwritesExistingText_AndLeavesInputUntouched()
    {
        string[] buffer = ["HELLO", "WORLD"];

        var lines = OsdpTextMapper.Apply(buffer, 2, 1, "J", false);

        await Assert.That(lines).IsEquivalentTo(new[] { "HELLO", "JORLD" });
        await Assert.That(buffer).IsEquivalentTo(new[] { "HELLO", "WORLD" });
    }

    [Test]
    [Arguments(TextCommand.PermanentTextNoWrap, false, false)]
    [Arguments(TextCommand.PermanentTextWithWrap, false, true)]
    [Arguments(TextCommand.TemporaryTextNoWrap, true, false)]
    [Arguments(TextCommand.TemporaryTextWithWrap, true, true)]
    public async Task Command_TemporaryAndWrapFlags(TextCommand command, bool temporary, bool wraps)
    {
        await Assert.That(OsdpTextMapper.IsTemporary(command)).IsEqualTo(temporary);
        await Assert.That(OsdpTextMapper.Wraps(command)).IsEqualTo(wraps);
    }

    [Test]
    public async Task TemporaryDuration_IsSeconds_ZeroMeansNoTimeout()
    {
        await Assert.That(OsdpTextMapper.TemporaryDuration(0)).IsNull();
        await Assert.That(OsdpTextMapper.TemporaryDuration(3)).IsEqualTo(TimeSpan.FromSeconds(3));
    }

    // -------------------------------------------------------------------------
    // osdp_CAP: Has LCD advertises text output
    // -------------------------------------------------------------------------

    [Test]
    public async Task Capabilities_NoDisplay_NoTextOutput()
    {
        await Assert.That(TextOutputCapability(MakeDoor())).IsNull();
    }

    [Test]
    [Arguments(null, (byte)2)]
    [Arguments((byte)1, (byte)1)]
    [Arguments((byte)2, (byte)2)]
    [Arguments((byte)3, (byte)3)]
    [Arguments((byte)4, (byte)3)]
    public async Task Capabilities_HasDisplay_AdvertisesComplianceForRows(byte? rows, byte compliance)
    {
        var door = MakeDoor() with { HasDisplay = true, DisplayRows = rows };

        await Assert.That(TextOutputCapability(door)).IsEqualTo((compliance, (byte)1));
    }

    [Test]
    public async Task Capabilities_ExplicitTextOutput_WinsOverHasDisplay()
    {
        var door = MakeDoor() with
        {
            HasDisplay = true,
            DisplayRows = 4,
            OsdpCapTextOutputCompliance = 1,
            OsdpCapTextOutputDisplays = 2,
        };

        await Assert.That(TextOutputCapability(door)).IsEqualTo(((byte)1, (byte)2));
    }

    // Function code 6 is ReaderTextOutput; the reply is a flat list of (code, compliance, numberOf).
    private static (byte Compliance, byte NumberOf)? TextOutputCapability(DoorConfiguration door)
    {
        var data = OsdpCapabilityMapper.BuildCapabilities(door).BuildData();

        for (var i = 0; i < data.Length; i += 3)
        {
            if (data[i] == 6)
                return (data[i + 1], data[i + 2]);
        }

        return null;
    }

    private static DoorConfiguration MakeDoor() => new(
        1, "LCD Door", ProtocolType.Osdp,
        null, null, 0, "/dev/ttyUSB0", null, null, null, null, null, null, null, null, null);
}
