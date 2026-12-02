namespace DoorSim.Shared.Models;

/// <summary>
/// Snapshot of the reader's character display, as last written by the panel via osdp_TEXT.
/// Only populated for OSDP readers; null for Wiegand (no text channel).
/// </summary>
/// <param name="Lines">One entry per display row, each padded to the display's column count.</param>
/// <param name="IsTemporary">True while a temporary osdp_TEXT is shown; it reverts to the permanent text when it expires.</param>
public record ReaderDisplayState(IReadOnlyList<string> Lines, bool IsTemporary);
