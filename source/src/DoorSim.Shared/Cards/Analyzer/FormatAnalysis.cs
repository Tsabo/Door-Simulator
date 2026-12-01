namespace DoorSim.Shared.Cards.Analyzer;

/// <summary>
/// Everything <see cref="CardFormatAnalyzer" /> derives from a mask set in one pass, so a caller
/// doesn't re-parse the masks to render field widths beside the issue list.
/// </summary>
public sealed record FormatAnalysis(
    IReadOnlyList<FormatIssue> Issues,
    int CardBits,
    ulong MaxCardNumber,
    int FacilityBits,
    ulong MaxFacilityCode,
    int ParityRuleCount,
    IReadOnlyList<int> ParityBitPositions)
{
    /// <summary>The worst level present, which is the overall verdict.</summary>
    public IssueLevel Verdict => Issues.Count == 0
        ? IssueLevel.Ok
        : Issues.Max(p => p.Level);

    /// <summary>True when nothing in the mask set is an outright error.</summary>
    public bool IsValid => Verdict != IssueLevel.Error;
}