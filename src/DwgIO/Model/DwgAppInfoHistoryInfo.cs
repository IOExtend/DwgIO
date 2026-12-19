namespace DwgIO.Model;

/// <summary>A summary of a recognized application history list, excluding embedded property data.</summary>
/// <param name="EntryCount">Number of records in the list, including unexposed records.</param>
/// <param name="RecordedVersion">Application version recorded in the history, if present.</param>
public sealed record DwgAppInfoHistoryInfo(int EntryCount, string? RecordedVersion);
