using System.Globalization;
using System.Text;

namespace DwgIO.Tests;

// A small ASCII DXF reader for checking exported files. It follows the DXF group-code format only and shares no code
// with the exporter, so an exporter mistake cannot be hidden by the same mistake here. Malformed input throws
// FormatException with the line number.

/// <summary>A group code, its value as written and the line number of the code.</summary>
internal readonly record struct DxfPair(int Code, string Value, int Line);

internal readonly record struct DxfPoint(double X, double Y, double Z);

/// <summary>A header variable, a table record or (as <see cref="DxfEntity"/>) an entity. Lookups see the record's own
/// groups only: the handles inside 102 "{...}" application groups would otherwise shadow them.
/// <see cref="Pairs"/> keeps every group. Strings are returned as written, without decoding "^J" or "\U+XXXX".</summary>
internal class DxfRecord
{
    private readonly List<DxfPair> _own = [];

    public DxfRecord(string type, int line, IReadOnlyList<DxfPair> pairs)
    {
        Type = type;
        Line = line;
        Pairs = pairs;
        int depth = 0;
        foreach (var pair in pairs)
        {
            if (pair.Code == 102 && pair.Value.StartsWith('{')) depth++;
            else if (pair.Code == 102 && pair.Value == "}")
            {
                if (--depth < 0) throw DxfReader.Error(pair.Line, "102 '}' has no opening group");
            }
            else if (depth == 0) _own.Add(pair);
        }
        if (depth != 0) throw DxfReader.Error(line, $"{type} has an unterminated 102 group");
    }

    /// <summary>The value of the 0 group, or the $NAME of a header variable.</summary>
    public string Type { get; }
    public int Line { get; }
    public IReadOnlyList<DxfPair> Pairs { get; }

    /// <summary>Group 2: the name of a table record, block or block reference.</summary>
    public string Name => Value(2);

    /// <summary>Group 5 (105 in a DIMSTYLE record), or null.</summary>
    public ulong? Handle => Hex(Type == "DIMSTYLE" ? 105 : 5);

    /// <summary>Group 330, or null.</summary>
    public ulong? Owner => Hex(330);

    public bool Has(int code) => _own.Exists(pair => pair.Code == code);

    public IEnumerable<string> Values(int code) => _own.Where(pair => pair.Code == code).Select(pair => pair.Value);

    public string Value(int code) => Values(code).FirstOrDefault() ?? throw Missing(code);

    public string? ValueOrNull(int code) => Values(code).FirstOrDefault();

    public double Double(int code) => ParseDouble(Value(code));

    public double Double(int code, double fallback) => Has(code) ? Double(code) : fallback;

    public IReadOnlyList<double> Doubles(int code) => [.. Values(code).Select(ParseDouble)];

    public long Int(int code) => long.Parse(Value(code), NumberStyles.Integer, CultureInfo.InvariantCulture);

    public long Int(int code, long fallback) => Has(code) ? Int(code) : fallback;

    /// <summary>The first point whose X is in group <paramref name="code"/>.</summary>
    public DxfPoint Point(int code = 10) => Points(code) is [var first, ..] ? first : throw Missing(code);

    /// <summary>Every point whose X is in group <paramref name="code"/>, in file order, such as polyline vertices or spline
    /// control points. Y is in code + 10 and Z in code + 20; Z is 0 when the file has none.</summary>
    public IReadOnlyList<DxfPoint> Points(int code = 10)
    {
        var points = new List<(double X, double? Y, double? Z, int Line)>();
        foreach (var pair in _own)
        {
            if (pair.Code == code) points.Add((ParseDouble(pair.Value), null, null, pair.Line));
            else if (pair.Code == code + 10)
            {
                if (points.Count == 0 || points[^1].Y != null) throw DxfReader.Error(pair.Line, $"group {pair.Code} has no group {code}");
                points[^1] = points[^1] with { Y = ParseDouble(pair.Value) };
            }
            else if (pair.Code == code + 20)
            {
                if (points.Count == 0 || points[^1].Z != null) throw DxfReader.Error(pair.Line, $"group {pair.Code} has no group {code}");
                points[^1] = points[^1] with { Z = ParseDouble(pair.Value) };
            }
        }

        return [.. points.Select(p => new DxfPoint(p.X,
            p.Y ?? throw DxfReader.Error(p.Line, $"point in group {code} has no group {code + 10}"), p.Z ?? 0))];
    }

    private static double ParseDouble(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private ulong? Hex(int code) => ValueOrNull(code) is not { } value ? null
        : ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong handle) ? handle
        : throw DxfReader.Error(Line, $"{Type} group {code} '{value}' is not a handle");

    private KeyNotFoundException Missing(int code) => new($"{Type} at DXF line {Line} has no group {code}.");
}

/// <summary>A graphical entity. The VERTEX records of a POLYLINE and the ATTRIB records of an INSERT are its
/// <see cref="Children"/>, closed by <see cref="SequenceEnd"/>.</summary>
internal sealed class DxfEntity(string type, int line, IReadOnlyList<DxfPair> pairs) : DxfRecord(type, line, pairs)
{
    public IReadOnlyList<DxfEntity> Children { get; init; } = [];
    public DxfEntity? SequenceEnd { get; init; }
    public IEnumerable<DxfEntity> SelfAndChildren => Children.Prepend(this);

    /// <summary>Group 8, or null.</summary>
    public string? Layer => ValueOrNull(8);

    public bool IsPaperSpace => Int(67, 0) == 1;
}

/// <summary>A symbol table. <see cref="Declaration"/> holds the groups of the TABLE record itself.</summary>
internal sealed record DxfTable(string Name, DxfRecord Declaration, IReadOnlyList<DxfRecord> Records);

/// <summary>A block definition between its BLOCK and ENDBLK records.</summary>
internal sealed record DxfBlock(string Name, DxfEntity Begin, IReadOnlyList<DxfEntity> Entities, DxfEntity End);

internal sealed class DxfDrawing
{
    /// <summary>Section names in file order, including those whose content is not read.</summary>
    public required IReadOnlyList<string> Sections { get; init; }

    /// <summary>Header variables by name, such as "$INSBASE".</summary>
    public required IReadOnlyDictionary<string, DxfRecord> Header { get; init; }

    public required IReadOnlyDictionary<string, DxfTable> Tables { get; init; }

    /// <summary>Block definitions by name, ignoring case, including the model and paper space blocks.</summary>
    public required IReadOnlyDictionary<string, DxfBlock> Blocks { get; init; }

    /// <summary>The ENTITIES section. Entities of further layouts are in their *Paper_Space blocks.</summary>
    public required IReadOnlyList<DxfEntity> Entities { get; init; }

    public IEnumerable<DxfEntity> ModelSpace => Entities.Where(entity => !entity.IsPaperSpace);
    public IEnumerable<DxfEntity> PaperSpace => Entities.Where(entity => entity.IsPaperSpace);

    /// <summary>The records of a table, or none when the file has no such table.</summary>
    public IReadOnlyList<DxfRecord> Records(string table) => Tables.TryGetValue(table, out var found) ? found.Records : [];
}

internal static class DxfReader
{
    /// <summary>Entity counts by type. Children are not counted; pass SelectMany(e => e.SelfAndChildren) for that.</summary>
    public static Dictionary<string, int> CountByType(this IEnumerable<DxfEntity> entities) =>
        entities.GroupBy(entity => entity.Type).ToDictionary(group => group.Key, group => group.Count());

    public static FormatException Error(int line, string message) => new($"DXF line {line}: {message}.");

    /// <summary>Reads UTF-8 (AC1021 and later, or plain ASCII) from the current position of the stream.</summary>
    public static DxfDrawing Read(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        try
        {
            return Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer.ToArray()));
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException("DXF is not valid UTF-8.", exception);
        }
    }

    public static DxfDrawing Parse(string text)
    {
        var records = ReadRecords(text);
        var sections = new List<string>();
        var header = new Dictionary<string, DxfRecord>(StringComparer.Ordinal);
        var tables = new Dictionary<string, DxfTable>(StringComparer.OrdinalIgnoreCase);
        var blocks = new Dictionary<string, DxfBlock>(StringComparer.OrdinalIgnoreCase);
        var entities = new List<DxfEntity>();
        int i = 0;
        while (true)
        {
            if (i == records.Count) throw new FormatException("DXF ends without 0/EOF.");
            var section = records[i++];
            if (section.Type == "EOF")
            {
                if (section.Pairs.Count != 0 || i != records.Count) throw Error(section.Line, "content after 0/EOF");
                break;
            }
            if (section.Type != "SECTION") throw Error(section.Line, $"expected 0/SECTION or 0/EOF, found 0/{section.Type}");
            if (section.Pairs is not [{ Code: 2, Value: var name }, ..]) throw Error(section.Line, "SECTION has no 2/name group");
            if (sections.Contains(name)) throw Error(section.Line, $"second {name} section");
            sections.Add(name);

            int first = i;
            while (i < records.Count && records[i].Type is not ("ENDSEC" or "SECTION" or "EOF")) i++;
            if (i == records.Count || records[i].Type != "ENDSEC")
                throw Error(section.Line, $"section {name} is not terminated with ENDSEC");
            var body = records.GetRange(first, i - first);
            RequireBare(records[i++]);

            // Other sections (CLASSES, OBJECTS, THUMBNAILIMAGE, ...) only have to be terminated.
            if (name is "TABLES" or "BLOCKS" or "ENTITIES" && section.Pairs.Count != 1)
                throw Error(section.Pairs[1].Line, $"unexpected group {section.Pairs[1].Code} after the {name} section name");
            if (name == "HEADER") ReadHeader(section, body, header);
            else if (name == "TABLES") ReadTables(body, tables);
            else if (name == "BLOCKS") ReadBlocks(body, blocks);
            else if (name == "ENTITIES") entities = ReadEntities(body);
        }

        return new DxfDrawing { Sections = sections, Header = header, Tables = tables, Blocks = blocks, Entities = entities };
    }

    // Splits the file into records that each start with a 0 group.
    private static List<Record> ReadRecords(string text)
    {
        string[] lines = text.TrimStart('\uFEFF').Split('\n');
        int count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        if (count % 2 != 0)
            throw new FormatException($"DXF has an odd number of lines ({count}); each group code line needs a value line.");

        var records = new List<Record>();
        for (int i = 0; i < count; i += 2)
        {
            if (!int.TryParse(lines[i], NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                    CultureInfo.InvariantCulture, out int code) || code is < 0 or > 1071)
                throw Error(i + 1, $"'{lines[i].TrimEnd('\r')}' is not a group code");
            if (code == 999) continue; // comment

            var pair = new DxfPair(code, lines[i + 1].TrimEnd('\r'), i + 1);
            CheckValue(pair);
            if (code == 0) records.Add(new Record(pair.Value, pair.Line, []));
            else if (records.Count != 0) records[^1].Pairs.Add(pair);
            else throw Error(pair.Line, $"group {code} before the first 0 group");
        }

        return records;
    }

    // The group code decides the value type.
    private static void CheckValue(DxfPair pair)
    {
        const NumberStyles integer = NumberStyles.Integer;
        var culture = CultureInfo.InvariantCulture;
        bool valid = pair.Code switch
        {
            (>= 10 and <= 59) or (>= 110 and <= 149) or (>= 210 and <= 239) or (>= 460 and <= 469) or (>= 1010 and <= 1059) =>
                double.TryParse(pair.Value, NumberStyles.Float, culture, out double number) && double.IsFinite(number),
            (>= 60 and <= 79) or (>= 170 and <= 179) or (>= 270 and <= 289) or (>= 370 and <= 389) or (>= 400 and <= 409)
                or (>= 1060 and <= 1070) => short.TryParse(pair.Value, integer, culture, out _),
            (>= 90 and <= 99) or (>= 420 and <= 429) or (>= 440 and <= 449) or 1071 => int.TryParse(pair.Value, integer, culture, out _),
            (>= 160 and <= 169) or (>= 450 and <= 459) => long.TryParse(pair.Value, integer, culture, out _),
            >= 290 and <= 299 => pair.Value.Trim() is "0" or "1",
            _ => true,
        };
        if (!valid) throw Error(pair.Line, $"'{pair.Value}' is not a valid value for group {pair.Code}");
    }

    private static void RequireBare(Record marker)
    {
        if (marker.Pairs.Count != 0)
            throw Error(marker.Pairs[0].Line, $"unexpected group {marker.Pairs[0].Code} after 0/{marker.Type}");
    }

    private static void ReadHeader(Record section, List<Record> body, Dictionary<string, DxfRecord> header)
    {
        if (body.Count != 0) throw Error(body[0].Line, $"0/{body[0].Type} in the HEADER section");
        var pairs = section.Pairs;
        for (int i = 1, next; i < pairs.Count; i = next)
        {
            var variable = pairs[i];
            if (variable.Code != 9) throw Error(variable.Line, $"expected a 9/$NAME group in HEADER, found group {variable.Code}");
            next = i + 1;
            while (next < pairs.Count && pairs[next].Code != 9) next++;
            if (next == i + 1) throw Error(variable.Line, $"header variable {variable.Value} has no value");
            if (!header.TryAdd(variable.Value, new DxfRecord(variable.Value, variable.Line, pairs.GetRange(i + 1, next - i - 1))))
                throw Error(variable.Line, $"second header variable {variable.Value}");
        }
    }

    private static void ReadTables(List<Record> body, Dictionary<string, DxfTable> tables)
    {
        int i = 0;
        while (i < body.Count)
        {
            var start = body[i++];
            if (start.Type != "TABLE") throw Error(start.Line, $"expected 0/TABLE, found 0/{start.Type}");
            var declaration = new DxfRecord(start.Type, start.Line, start.Pairs);
            string name = declaration.ValueOrNull(2) ?? throw Error(start.Line, "TABLE has no name");

            var rows = new List<DxfRecord>();
            for (; i < body.Count && body[i].Type is not ("ENDTAB" or "TABLE"); i++)
            {
                var row = new DxfRecord(body[i].Type, body[i].Line, body[i].Pairs);
                if (row.Type != name) throw Error(row.Line, $"0/{row.Type} record in the {name} table");
                if (!row.Has(2)) throw Error(row.Line, $"{name} record has no name");
                rows.Add(row);
            }
            if (i == body.Count || body[i].Type != "ENDTAB") throw Error(start.Line, $"table {name} is not terminated with ENDTAB");
            RequireBare(body[i++]);
            if (!tables.TryAdd(name, new DxfTable(name, declaration, rows))) throw Error(start.Line, $"second {name} table");
        }
    }

    private static void ReadBlocks(List<Record> body, Dictionary<string, DxfBlock> blocks)
    {
        int i = 0;
        while (i < body.Count)
        {
            var start = body[i++];
            if (start.Type != "BLOCK") throw Error(start.Line, $"expected 0/BLOCK, found 0/{start.Type}");
            var begin = Entity(start);
            string name = begin.ValueOrNull(2) ?? throw Error(start.Line, "BLOCK has no name");

            int first = i;
            while (i < body.Count && body[i].Type is not ("ENDBLK" or "BLOCK")) i++;
            if (i == body.Count || body[i].Type != "ENDBLK") throw Error(start.Line, $"block {name} is not terminated with ENDBLK");
            var entities = ReadEntities(body.GetRange(first, i - first));
            if (!blocks.TryAdd(name, new DxfBlock(name, begin, entities, Entity(body[i++]))))
                throw Error(start.Line, $"second block {name}");
        }
    }

    private static List<DxfEntity> ReadEntities(List<Record> body)
    {
        var entities = new List<DxfEntity>();
        int i = 0;
        while (i < body.Count)
        {
            var start = body[i++];
            if (start.Type is "VERTEX" or "ATTRIB" or "SEQEND" or "BLOCK" or "ENDBLK" or "TABLE" or "ENDTAB")
                throw Error(start.Line, $"0/{start.Type} is out of place");

            var entity = Entity(start);
            string? childType = start.Type == "POLYLINE" ? "VERTEX"
                : start.Type == "INSERT" && entity.Int(66, 0) == 1 ? "ATTRIB"
                : null;
            if (childType != null)
            {
                var children = new List<DxfEntity>();
                while (i < body.Count && body[i].Type == childType) children.Add(Entity(body[i++]));
                if (i == body.Count || body[i].Type != "SEQEND")
                    throw Error(start.Line, $"{start.Type} is not terminated with SEQEND");
                entity = new DxfEntity(start.Type, start.Line, start.Pairs) { Children = children, SequenceEnd = Entity(body[i++]) };
            }
            entities.Add(entity);
        }

        return entities;
    }

    private static DxfEntity Entity(Record record) => new(record.Type, record.Line, record.Pairs);

    private sealed record Record(string Type, int Line, List<DxfPair> Pairs);
}
