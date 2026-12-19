using System.Text;
using DwgIO.Internal.Parsing;
using Xunit;

namespace DwgIO.Tests;

public sealed class AppInfoHistoryParserTests
{
    [Fact]
    public void RecognizedListReportsVersionAndCountsUnexposedRecords()
    {
        var info = AppInfoHistoryParser.Parse(WriteHistory(addVersion: true));

        Assert.NotNull(info);
        Assert.Equal(2, info.EntryCount);
        Assert.Equal("26.1.0", info.RecordedVersion);
    }

    [Fact]
    public void ListWithoutAVersionStillReportsItsCount()
    {
        var info = AppInfoHistoryParser.Parse(WriteHistory(addVersion: false));

        Assert.NotNull(info);
        Assert.Equal(1, info.EntryCount);
        Assert.Null(info.RecordedVersion);
    }

    [Fact]
    public void RecognizedButTruncatedListFailsWithoutReturningAPartialResult()
    {
        byte[] data = WriteHistory(addVersion: true);

        Assert.Throws<DwgException>(() => AppInfoHistoryParser.Parse(data.AsSpan(0, data.Length - 3)));
    }

    [Fact]
    public void UnknownLayoutIsNotInterpretedAsAnEmptyHistory()
    {
        byte[] data = WriteHistory(addVersion: true);
        data[0] ^= 1;

        Assert.Null(AppInfoHistoryParser.Parse(data));
    }

    private static byte[] WriteHistory(bool addVersion)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(Convert.FromHexString("53DE381DEC4321CA9619E1E2171A2A673BD97FF73CBBCE08A053D8EDD28DC5C7"));
        writer.Write(0u);
        WriteText("AppInfoDataList");
        writer.Write(addVersion ? 2u : 1u);
        writer.Write(new byte[16]); // An unexposed record, deliberately placed before the version.
        WriteText("<prop_set>synthetic private text</prop_set>");
        if (addVersion)
        {
            writer.Write(Convert.FromHexString("1BD848F3CC0A3E4DBAB1CF81F7B450B3"));
            WriteText("26.1.0");
        }

        return data.ToArray();

        void WriteText(string text)
        {
            writer.Write((ushort)(text.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(text + "\0"));
        }
    }
}
