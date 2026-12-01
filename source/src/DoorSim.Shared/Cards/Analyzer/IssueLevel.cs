namespace DoorSim.Shared.Cards.Analyzer;

/// <summary>How badly a <see cref="FormatIssue" /> reflects on a format definition.</summary>
public enum IssueLevel
{
    /// <summary>Nothing wrong — the summary row shown when a format is clean.</summary>
    Ok,

    /// <summary>Worth knowing, but a legitimate way to define a format.</summary>
    Notice,

    /// <summary>Almost certainly an authoring mistake, but it still encodes.</summary>
    Warn,

    /// <summary>The format is unusable, or encodes the wrong credential.</summary>
    Error
}