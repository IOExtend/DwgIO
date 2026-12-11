using System.Text;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// The DWG codepage enumeration stored at file offset 0x13 (<c>$DWGCODEPAGE</c>, values 0-44) and the
/// Windows codepage each value decodes 8-bit strings with.
/// </summary>
internal static class DwgCodepage
{
    /// <summary>Value used when the file names a codepage outside the table: Western European.</summary>
    internal const int FallbackWindowsCodepage = 1252;

    // Indexed by the DWG value. Value 0 marks no codepage; it decodes as Western European like an
    // unknown value but is not reported, because writers leave it unset.
    private static readonly (string Name, int WindowsCodepage)[] Table =
    [
        ("undefined", FallbackWindowsCodepage), // 0
        ("ascii", 20127),
        ("iso8859-1", 28591),
        ("iso8859-2", 28592),
        ("iso8859-3", 28593),
        ("iso8859-4", 28594),
        ("iso8859-5", 28595),
        ("iso8859-6", 28596),
        ("iso8859-7", 28597),
        ("iso8859-8", 28598),
        ("iso8859-9", 28599), // 10
        ("dos437", 437),
        ("dos850", 850),
        ("dos852", 852),
        ("dos855", 855),
        ("dos857", 857),
        ("dos860", 860),
        ("dos861", 861),
        ("dos863", 863),
        ("dos864", 864),
        ("dos865", 865), // 20
        ("dos869", 869),
        ("dos932", 932),
        ("mac-roman", 10000),
        ("big5", 950),
        ("ksc5601", 949),
        ("johab", 1361),
        ("dos866", 866),
        ("ANSI_1250", 1250),
        ("ANSI_1251", 1251),
        ("ANSI_1252", 1252), // 30
        ("gb2312", 936),
        ("ANSI_1253", 1253),
        ("ANSI_1254", 1254),
        ("ANSI_1255", 1255),
        ("ANSI_1256", 1256),
        ("ANSI_1257", 1257),
        ("ANSI_874", 874),
        ("ANSI_932", 932),
        ("ANSI_936", 936),
        ("ANSI_949", 949), // 40
        ("ANSI_950", 950),
        ("ANSI_1361", 1361),
        ("ANSI_1200", 1200), // UTF-16LE
        ("ANSI_1258", 1258),
    ];

    private static readonly Lazy<bool> ProviderRegistered = new(() =>
    {
        // Only Latin-1, ASCII and the Unicode encodings are built into .NET; the provider adds the rest.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    });

    /// <summary>Highest DWG codepage value in the table.</summary>
    internal static int MaxKnownValue => Table.Length - 1;

    /// <summary>True when <paramref name="value"/> is one of the table's values (0-44).</summary>
    internal static bool IsKnown(int value) => value >= 0 && value < Table.Length;

    /// <summary>Name of a DWG codepage value as AutoCAD spells it, or null outside the table.</summary>
    internal static string? Name(int value) => IsKnown(value) ? Table[value].Name : null;

    /// <summary>Windows codepage used to decode a DWG codepage value; 1252 outside the table.</summary>
    internal static int WindowsCodepage(int value) =>
        IsKnown(value) ? Table[value].WindowsCodepage : FallbackWindowsCodepage;

    /// <summary>Encoding for 8-bit strings written with the DWG codepage <paramref name="value"/>.</summary>
    internal static Encoding GetEncoding(int value)
    {
        _ = ProviderRegistered.Value;
        return Encoding.GetEncoding(WindowsCodepage(value));
    }
}
