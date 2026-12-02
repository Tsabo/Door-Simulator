namespace DoorSim.Shared.Cards.Catalog;

/// <summary>Where a catalogue entry's bit layout comes from.</summary>
/// <remarks>
/// Surfaced in the UI on purpose: the two levels are not equally trustworthy, and an engineer
/// picking a format should see that at the point of choice rather than discover it later.
/// </remarks>
public enum FormatProvenance
{
    /// <summary>
    /// The mask set is asserted byte-for-byte against one of <c>WiegandTransmitter</c>'s
    /// fixed-format builders, or against a known-good credential, in the test suite.
    /// </summary>
    RepoVerified,

    /// <summary>
    /// Field widths come from published HID format tables; the parity structure is reused verbatim
    /// from a <see cref="RepoVerified" /> entry of the same frame width. Confirm against a vendor
    /// spec before relying on it in production.
    /// </summary>
    PublishedSpec
}