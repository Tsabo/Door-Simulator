namespace DoorSim.Shared.Models;

/// <summary>
/// What the panel is currently showing on a reader: LED/buzzer (osdp_LED / osdp_BUZ) and the
/// character display (osdp_TEXT). Both are null for Wiegand, which has no back-channel.
/// </summary>
public record ReaderFeedback(ReaderLedState? Led, ReaderDisplayState? Display);
