namespace DwgIO;

/// <summary>
/// Scoped destination for diagnostic messages during a DWG read. Nothing is written unless a public entry point
/// receives a <see cref="DwgReaderOptions.DiagnosticOutput"/> writer; the writer is scoped to the logical call so
/// concurrent reads with different writers do not mix.
/// </summary>
internal static class DiagnosticSink
{
    private static readonly AsyncLocal<TextWriter?> Current = new();

    /// <summary>Sets <paramref name="writer"/> as the active sink until the returned scope is disposed.</summary>
    internal static IDisposable Use(TextWriter? writer) => writer is null ? NullScope.Instance : new Scope(writer);

    /// <summary>Writes one line to the active sink; does nothing when none is set.</summary>
    internal static void WriteLine(string message)
    {
        var writer = Current.Value;
        if (writer is null)
        {
            return;
        }

        lock (writer)
        {
            writer.WriteLine(message);
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly TextWriter? _previous = Current.Value;

        internal Scope(TextWriter writer) => Current.Value = writer;

        public void Dispose() => Current.Value = _previous;
    }

    private sealed class NullScope : IDisposable
    {
        internal static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
