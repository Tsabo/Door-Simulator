using DoorSim.Shared.Models;

namespace DoorSim.Shared.Cards.Catalog;

/// <summary>A ready-made card format definition, offered as a starting point in the editor.</summary>
public sealed record CardFormatTemplate(
    string Name,
    string CardMask,
    string? Parity1Mask,
    string? Parity2Mask,
    string? Parity3Mask,
    string Description,
    FormatProvenance Provenance)
{
    /// <summary>Frame width — the card mask's length, one character per bit.</summary>
    public int BitCount => CardMask.Length;

    /// <summary>
    /// Projects the template into the persisted DTO shape with <c>Id = 0</c>, so the editor can load
    /// it through the same path it uses for a saved format. The result is an unsaved draft.
    /// </summary>
    public CustomCardFormat ToFormat() =>
        new(0, Name, CardMask, Parity1Mask, Parity2Mask, Parity3Mask, DateTimeOffset.UtcNow);
}