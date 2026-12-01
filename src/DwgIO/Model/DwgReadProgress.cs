namespace DwgIO;

/// <summary>A progress update from a DWG file read.</summary>
/// <param name="Phase">Machine-readable name of the current reader phase.</param>
/// <param name="Completed">Completed units of work within the phase.</param>
/// <param name="Total">Total units of work in that phase, or zero when no count is available.</param>
public readonly record struct DwgReadProgress(string Phase, long Completed = 0, long Total = 0);
