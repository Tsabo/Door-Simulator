namespace DoorSim.Shared.Cards.Analyzer;

/// <summary>One finding about a format definition.</summary>
public sealed record FormatIssue(IssueLevel Level, string Message);