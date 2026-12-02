namespace DwgIO;

/// <summary>Exit codes returned by the <c>dwgio</c> command line tool.</summary>
public static class DwgExitCodes
{
    /// <summary>The command succeeded.</summary>
    public const int Ok = 0;

    /// <summary>The command line arguments or options are invalid.</summary>
    public const int Usage = 1;

    /// <summary>The input DWG file does not exist.</summary>
    public const int FileNotFound = 2;

    /// <summary>The DWG version is not supported yet or not recognised.</summary>
    public const int UnsupportedVersion = 3;

    /// <summary>The file could not be parsed, or an unexpected error occurred.</summary>
    public const int ParseError = 4;

    /// <summary>The drawing has no embedded thumbnail preview.</summary>
    public const int NoPreview = 5;
}
