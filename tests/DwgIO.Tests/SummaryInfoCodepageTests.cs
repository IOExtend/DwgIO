using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>R2004 SummaryInfo strings and the DWG codepage table, built from synthetic payloads.</summary>
public class SummaryInfoCodepageTests
{
    private const int Ansi1251 = 29;
    private const int Dos866 = 27;
    private const int Ansi1252 = 30;

    // 2024-01-01 is Julian day 2460311; 43 200 000 ms is noon.
    private const uint Day = 2460311;
    private const uint Noon = 43_200_000;

    static SummaryInfoCodepageTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>R2004 layout: u16 byte count including the NUL, the bytes, the NUL.</summary>
    private static void WriteAnsi(List<byte> data, string text, int windowsCodepage)
    {
        var bytes = Encoding.GetEncoding(windowsCodepage).GetBytes(text);
        WriteU16(data, (ushort)(bytes.Length + 1));
        data.AddRange(bytes);
        data.Add(0);
    }

    private static void WriteUnicode(List<byte> data, string text)
    {
        WriteU16(data, (ushort)(text.Length + 1));
        foreach (char c in text + '\0')
        {
            WriteU16(data, c);
        }
    }

    private static void WriteU16(List<byte> data, ushort value)
    {
        data.Add((byte)value);
        data.Add((byte)(value >> 8));
    }

    private static void WriteU32(List<byte> data, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        data.AddRange(buffer.ToArray());
    }

    /// <summary>Title, subject, author, keywords, comments, last saved by, revision, hyperlink base, then
    /// the editing time, the two dates and the custom properties.</summary>
    private static byte[] BuildSummary(Action<List<byte>, string> writeString, string[] strings,
        params (string Key, string Value)[] properties)
    {
        Assert.Equal(8, strings.Length);
        var data = new List<byte>();
        foreach (string text in strings)
        {
            writeString(data, text);
        }

        WriteU32(data, 0); // total editing time, days
        WriteU32(data, 0); // total editing time, milliseconds
        WriteU32(data, Day);
        WriteU32(data, Noon);
        WriteU32(data, Day + 1);
        WriteU32(data, 0);
        WriteU16(data, (ushort)properties.Length);
        foreach (var (key, value) in properties)
        {
            writeString(data, key);
            writeString(data, value);
        }

        return [.. data];
    }

    [Fact]
    public void R2004Summary_EmptyStringsAreOneNulByte()
    {
        var payload = BuildSummary((d, s) => WriteAnsi(d, s, 1252), ["", "", "", "", "", "", "", ""]);
        Assert.Equal(new byte[] { 0x01, 0x00, 0x00 }, payload.Take(3).ToArray());

        var summary = SummaryInfoParser.Parse(payload, Ansi1252);

        Assert.Equal(string.Empty, summary.Title);
        Assert.Equal(string.Empty, summary.HyperlinkBase);
        Assert.Equal(new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc), summary.CreatedUtc);
        Assert.Equal(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), summary.ModifiedUtc);
        Assert.Empty(summary.Properties);
    }

    [Fact]
    public void R2004Summary_DecodesStringsWithTheDrawingCodepage()
    {
        var payload = BuildSummary((d, s) => WriteAnsi(d, s, 1251),
            ["План этажа", "Тема", "Автор", "", "Комментарий", "", "2", ""],
            ("Объект", "Корпус Б"));

        var summary = SummaryInfoParser.Parse(payload, Ansi1251);

        Assert.Equal("План этажа", summary.Title);
        Assert.Equal("Тема", summary.Subject);
        Assert.Equal("Автор", summary.Author);
        Assert.Equal("Комментарий", summary.Comments);
        Assert.Equal("2", summary.RevisionNumber);
        Assert.Equal(new KeyValuePair<string, string>("Объект", "Корпус Б"), Assert.Single(summary.Properties));
        Assert.Equal(new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc), summary.CreatedUtc);
    }

    [Fact]
    public void R2004Summary_DecodesDosCyrillic()
    {
        var payload = BuildSummary((d, s) => WriteAnsi(d, s, 866), ["Чертёж", "", "Иванов", "", "", "", "", ""]);

        var summary = SummaryInfoParser.Parse(payload, Dos866);

        Assert.Equal("Чертёж", summary.Title);
        Assert.Equal("Иванов", summary.Author);
    }

    [Fact]
    public void R2004Summary_WrongCodepageGivesDifferentText()
    {
        // Guards the test above against a decoder that ignores the codepage.
        var payload = BuildSummary((d, s) => WriteAnsi(d, s, 866), ["Чертёж", "", "", "", "", "", "", ""]);

        Assert.NotEqual("Чертёж", SummaryInfoParser.Parse(payload, Ansi1251).Title);
    }

    [Fact]
    public void R2004Summary_StringWithoutTerminatorIsRejected()
    {
        var payload = BuildSummary((d, s) => WriteAnsi(d, s, 1252), ["Title", "", "", "", "", "", "", ""]);
        // Title is "Title" + NUL with count 6; replace the NUL so the count covers no terminator.
        Assert.Equal(0, payload[2 + 5]);
        payload[2 + 5] = (byte)'!';

        Assert.Throws<DwgException>(() => SummaryInfoParser.Parse(payload, Ansi1252));
    }

    [Fact]
    public void R2007Summary_UnicodeLayoutIsUnchanged()
    {
        var payload = BuildSummary(WriteUnicode, ["Title", "", "Автор", "", "", "", "", ""], ("Key", "Value"));

        var summary = SummaryInfoParser.Parse(payload, Ansi1252);

        Assert.Equal("Title", summary.Title);
        Assert.Equal("Автор", summary.Author);
        Assert.Equal(new KeyValuePair<string, string>("Key", "Value"), Assert.Single(summary.Properties));
    }

    [Theory]
    [InlineData(0, 1252)]
    [InlineData(1, 20127)]
    [InlineData(2, 28591)]
    [InlineData(3, 28592)]
    [InlineData(4, 28593)]
    [InlineData(5, 28594)]
    [InlineData(6, 28595)]
    [InlineData(7, 28596)]
    [InlineData(8, 28597)]
    [InlineData(9, 28598)]
    [InlineData(10, 28599)]
    [InlineData(11, 437)]
    [InlineData(12, 850)]
    [InlineData(13, 852)]
    [InlineData(14, 855)]
    [InlineData(15, 857)]
    [InlineData(16, 860)]
    [InlineData(17, 861)]
    [InlineData(18, 863)]
    [InlineData(19, 864)]
    [InlineData(20, 865)]
    [InlineData(21, 869)]
    [InlineData(22, 932)]
    [InlineData(23, 10000)]
    [InlineData(24, 950)]
    [InlineData(25, 949)]
    [InlineData(26, 1361)]
    [InlineData(27, 866)]
    [InlineData(28, 1250)]
    [InlineData(29, 1251)]
    [InlineData(30, 1252)]
    [InlineData(31, 936)]
    [InlineData(32, 1253)]
    [InlineData(33, 1254)]
    [InlineData(34, 1255)]
    [InlineData(35, 1256)]
    [InlineData(36, 1257)]
    [InlineData(37, 874)]
    [InlineData(38, 932)]
    [InlineData(39, 936)]
    [InlineData(40, 949)]
    [InlineData(41, 950)]
    [InlineData(42, 1361)]
    [InlineData(43, 1200)]
    [InlineData(44, 1258)]
    public void CodepageTable_ResolvesEveryDocumentedValue(int dwgValue, int windowsCodepage)
    {
        Assert.True(DwgCodepage.IsKnown(dwgValue));
        Assert.NotNull(DwgCodepage.Name(dwgValue));
        Assert.Equal(windowsCodepage, MetadataByteCursor.GetEncoding(dwgValue).CodePage);
    }

    [Theory]
    [InlineData(27, new byte[] { 0x8F, 0xE0, 0xA8, 0xA2, 0xA5, 0xE2 }, "Привет")]
    [InlineData(29, new byte[] { 0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2 }, "Привет")]
    [InlineData(34, new byte[] { 0xF9, 0xEC, 0xE5, 0xED }, "שלום")]
    [InlineData(37, new byte[] { 0xA1, 0xD2 }, "กา")]
    [InlineData(44, new byte[] { 0xD0, 0x61 }, "Đa")]
    public void CodepageTable_DecodesLegacyBytes(int dwgValue, byte[] bytes, string expected)
    {
        Assert.Equal(expected, MetadataByteCursor.GetEncoding(dwgValue).GetString(bytes));
    }

    [Theory]
    [InlineData(45)]
    [InlineData(0xFFFF)]
    public void CodepageTable_UnknownValueFallsBackToWesternEuropean(int dwgValue)
    {
        Assert.False(DwgCodepage.IsKnown(dwgValue));
        Assert.Null(DwgCodepage.Name(dwgValue));
        Assert.Equal(1252, MetadataByteCursor.GetEncoding(dwgValue).CodePage);
    }

    [Theory]
    [InlineData(27, "dos866")]
    [InlineData(29, "ANSI_1251")]
    [InlineData(30, "ANSI_1252")]
    [InlineData(44, "ANSI_1258")]
    [InlineData(45, "codepage 45")]
    public void FileHeader_NamesTheCodepage(int dwgValue, string expected)
    {
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1018"u8.ToArray()),
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = (ushort)dwgValue,
        };

        Assert.Equal(expected, header.CodepageName);
    }
}
