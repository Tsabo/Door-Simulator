using OSDP.Net.Model.CommandData;

namespace DoorSim.Hardware;

/// <summary>
/// Applies osdp_TEXT commands to the mock reader's character display buffer.
/// </summary>
/// <remarks>
/// Pure and static for the same reason as <see cref="OsdpCapabilityMapper" />: the
/// <see cref="LoggingDevice" /> handlers are unreachable from tests, so the logic lives here
/// and the handler stays a thin pass-through.
/// </remarks>
internal static class OsdpTextMapper
{
    /// <summary>A display of <paramref name="rows" /> blank rows, each <paramref name="columns" /> wide.</summary>
    public static string[] Blank(int rows, int columns) =>
        [.. Enumerable.Repeat(new string(' ', columns), rows)];

    /// <summary>The door's display size, with nulls resolved to <see cref="ReaderDisplayDefaults" />.</summary>
    public static (int Rows, int Columns) SizeOf(DoorConfiguration door) =>
        (door.DisplayRows ?? ReaderDisplayDefaults.Rows, door.DisplayColumns ?? ReaderDisplayDefaults.Columns);

    public static bool IsTemporary(TextCommand command) =>
        command is TextCommand.TemporaryTextNoWrap or TextCommand.TemporaryTextWithWrap;

    public static bool Wraps(TextCommand command) =>
        command is TextCommand.PermanentTextWithWrap or TextCommand.TemporaryTextWithWrap;

    /// <summary>
    /// How long temporary text stays up. The OSDP spec gives Temp Text Time in seconds (the
    /// vendored OSDP.Net doc comment says 100 ms units, which disagrees with the spec).
    /// Zero means no timeout: the text stays until the next osdp_TEXT.
    /// </summary>
    public static TimeSpan? TemporaryDuration(byte temporaryTextTime) =>
        temporaryTextTime == 0
            ? null
            : TimeSpan.FromSeconds(temporaryTextTime);

    /// <summary>
    /// Returns a copy of <paramref name="buffer" /> with <paramref name="text" /> written at the
    /// 1-based <paramref name="row" />/<paramref name="column" />. Without wrap, text past the
    /// end of the row is dropped; with wrap, it continues at column 1 of the next row until the
    /// display runs out. A row or column of 0 is treated as 1; a start position off the display
    /// writes nothing. Non-printable characters render as spaces.
    /// </summary>
    public static string[] Apply(IReadOnlyList<string> buffer, byte row, byte column, string text, bool wrap)
    {
        var lines = buffer.Select(l => l.ToCharArray()).ToArray();

        if (lines.Length == 0)
            return [];

        var columns = lines[0].Length;
        var r = Math.Max((int)row, 1) - 1;
        var c = Math.Max((int)column, 1) - 1;

        foreach (var ch in text)
        {
            if (c >= columns)
            {
                if (!wrap)
                    break;

                r++;
                c = 0;
            }

            if (r >= lines.Length)
                break;

            lines[r][c++] = ch is >= ' ' and <= '~'
                ? ch
                : ' ';
        }

        return [.. lines.Select(l => new string(l))];
    }
}
