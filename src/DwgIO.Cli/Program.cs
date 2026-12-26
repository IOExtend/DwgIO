using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DwgIO.Dxf;
using DwgIO.Export;
using DwgIO.Json;
using DwgIO.Model;
using DwgIO.Output;
using DwgIO.Scene;
using DwgViewerExport = DwgIO.Export.DwgViewerExport;
using IOScene;

namespace DwgIO.Cli;

internal static class Program
{
    /// <summary>Formats a count or byte size with digit grouping, invariantly, so the output does not depend
    /// on the machine's locale.</summary>
    internal static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Formats a bare number, invariantly.</summary>
    internal static string Plain(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static int Main(string[] args)
    {
        using var stdout = Console.OpenStandardOutput();
        return Run(args, Console.Out, Console.Error, stdout);
    }

    /// <summary>Runs one command. Internal for the CLI tests.</summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error, Stream? stdout = null)
    {
        if (args.Length == 0)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        try
        {
            return args[0] switch
            {
                "--version" or "-v" => PrintVersion(output),
                "--help" or "-h" => PrintHelp(output),
                "inspect" => Inspect(args, output, error),
                "classes" => Classes(args, output),
                "extract" => Extract(args, output, error),
                "preview" => Preview(args, output, error),
                "scene" => Scene(args, output, error),
                "svg" => Svg(args, output, error),
                "dxf" => Dxf(args, output, error),
                "convert" => Convert(args, output, error),
                "entities" => Entities(args, output, error, stdout),
                string option when option.StartsWith('-') => UnknownOption(option, output, error),
                _ => Export(args, output, error, stdout),
            };
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return DwgExitCodes.Usage;
        }
        catch (FileNotFoundException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return DwgExitCodes.FileNotFound;
        }
        catch (DwgUnsupportedVersionException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return DwgExitCodes.UnsupportedVersion;
        }
        catch (DwgException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return DwgExitCodes.ParseError;
        }
        catch (Exception ex)
        {
            error.WriteLine($"unexpected error: {ex.Message}");
            return DwgExitCodes.ParseError;
        }
    }

    private static int PrintVersion(TextWriter output)
    {
        string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? "unknown";
        output.WriteLine(version);
        return DwgExitCodes.Ok;
    }

    private static int PrintHelp(TextWriter output)
    {
        PrintUsage(output);
        return DwgExitCodes.Ok;
    }

    private static int UnknownOption(string option, TextWriter output, TextWriter error)
    {
        error.WriteLine($"error: unknown option {option}.");
        PrintUsage(output);
        return DwgExitCodes.Usage;
    }

    private static void PrintUsage(TextWriter output)
    {
        output.WriteLine("""
            dwgio — read Autodesk DWG files without AutoCAD

            Usage:
              dwgio inspect <file.dwg>                 Print version + section table
              dwgio classes <file.dwg>                 Write the DWG class table as JSON (no entity decoding)
              dwgio <file.dwg> <output> [--unit u] [--mode 2d|3d|auto] [--bg black|slate|light]
                                                       Export metadata, section catalog and entities to JSON,
                                                       or the scene to OBJ (.obj), GLB (.glb) or a standalone
                                                       interactive HTML viewer (.html; 3D IOViewer by default)
              dwgio inspect <file.dwg> --header-only   Print stored header variables without decoding objects
              dwgio extract <file.dwg> <section> <out> Write a named section's decompressed bytes
              dwgio preview <file.dwg> <out>           Write the embedded thumbnail image
              dwgio scene <file.dwg> <out.json> [--unit u]  Export a neutral IOScene scene document
                                                       (u: mm, cm, m (default), ft, in or auto)
              dwgio dxf <file.dwg> <out.dxf>             Export supported model-space primitives to ASCII DXF
              dwgio convert <file.dwg> <out.dxf> [--navisworks-compatible]
                                                        Convert the whole decoded drawing to ASCII DXF with a skip report
              dwgio svg <file.dwg> <out.svg> [--scale s]    Draw model space to SVG (s: px per unit, default 1)
              dwgio entities <file.dwg> [--type LINE,CIRCLE] [--json]
                                                       List decoded entities, one line each or as JSON
              dwgio --version                          Print the version
              dwgio --help                             Print this usage

            Sections are named as stored, e.g. AcDb:Header, AcDb:Classes, AcDb:SummaryInfo.
            """);
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";

    private static DwgDocument OpenDocument(string path, TextWriter error, DwgReaderOptions? options = null)
    {
        var document = DwgDocument.Open(path, options);
        if (document.Version.Family == DwgContainerFamily.R13R15)
        {
            // These releases decode entities incompletely; report what the document recorded on standard error.
            foreach (string diagnostic in document.Diagnostics)
            {
                error.WriteLine($"warning: {diagnostic}");
            }
        }

        return document;
    }

    private static readonly JsonSerializerOptions ClassJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static int Classes(string[] args, TextWriter output)
    {
        if (args.Length != 2)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        output.WriteLine(JsonSerializer.Serialize(DwgDocument.ReadClassTable(args[1]), ClassJson));
        return DwgExitCodes.Ok;
    }

    private static int Inspect(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 3 && args[2] == "--header-only")
        {
            WriteStoredHeader(DwgDocument.ReadStoredHeaderVariables(args[1]), output);
            return DwgExitCodes.Ok;
        }

        if (args.Length != 2)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        var doc = OpenDocument(args[1], error);
        return InspectDocument(doc, output);
    }

    private static void WriteStoredHeader(DwgHeaderVariables hv, TextWriter output, string? layerName = null)
    {
        static string Point(DwgPoint3D point) => FormattableString.Invariant($"({point.X}, {point.Y}, {point.Z})");

        output.WriteLine(
            $"Header: insunits={hv.InsUnits}  lunits={hv.LUnits}  pdmode={hv.PdMode}  ltscale={Plain(hv.LtScale)}  handseed={hv.Handseed:X}");
        output.WriteLine($"  Stored model extents: min={Point(hv.ExtMin)}  max={Point(hv.ExtMax)}");
        if (hv.Handles.CurrentLayer is 0)
        {
            output.WriteLine("  Current layer: not set");
        }
        else
        {
            string layer = layerName is null ? "" : $"{layerName}  ";
            output.WriteLine($"  Current layer: {layer}(handle={hv.Handles.CurrentLayer:X})");
        }
    }

    /// <summary>Writes the inspect report of an opened document. Internal for the CLI tests.</summary>
    internal static int InspectDocument(DwgDocument doc, TextWriter output)
    {
        output.WriteLine($"{doc.Path}  ({Count(doc.FileSize)} bytes)");
        output.WriteLine($"Version: {doc.Version}  codepage={doc.FileHeader.CodepageName}  pages={doc.PageCount?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}  headerCrc={(doc.ContainerHeader?.HeaderCrcValid == true ? "ok" : doc.ContainerHeader is null ? "n/a" : "MISMATCH")}");
        if (doc.SummaryInfo is { } summary)
        {
            var title = string.IsNullOrWhiteSpace(summary.Title) ? "(no title)" : summary.Title;
            output.WriteLine(FormattableString.Invariant($"Summary: \"{title}\"  author={summary.Author}  savedBy={summary.LastSavedBy}  modified={summary.ModifiedUtc:yyyy-MM-dd HH:mm} UTC  revision={summary.RevisionNumber}"));
            foreach (var property in summary.Properties)
            {
                output.WriteLine($"  custom: {property.Key} = {property.Value}");
            }
        }

        if (doc.AppInfo is { } appInfo)
        {
            output.WriteLine($"App: {appInfo.Name}  version={appInfo.Version}  product={appInfo.Product}");
            if (!string.IsNullOrEmpty(appInfo.Comment))
            {
                output.WriteLine($"  comment: {Truncate(appInfo.Comment, 120)}");
            }
        }

        if (!doc.AppInfoHistory.IsEmpty)
        {
            if (doc.AppInfoHistoryInfo is { } history)
            {
                output.WriteLine($"App history: {Count(doc.AppInfoHistory.Length)} bytes, {Count(history.EntryCount)} entries");
            }
            else
            {
                output.WriteLine($"App history: {Count(doc.AppInfoHistory.Length)} bytes (raw)");
            }
        }

        if (doc.RevHistory is { } revHistory)
        {
            output.WriteLine($"Rev history: layout {revHistory.ClassVersion}.{revHistory.ClassMinor}  saves={Count(revHistory.Histories.Count)}");
        }

        if (doc.AuxHeader is { } auxHeader)
        {
            output.WriteLine(FormattableString.Invariant($"Aux header: saves={Count(auxHeader.Numsaves)}  created={auxHeader.CreatedUtc:yyyy-MM-dd HH:mm} UTC  updated={auxHeader.ModifiedUtc:yyyy-MM-dd HH:mm} UTC  handseed={auxHeader.Handseed:X}"));
        }

        if (doc.Template is { } template)
        {
            string units = template.IsMetric ? "metric" : "english";
            output.WriteLine($"Template: \"{Truncate(template.Description, 60)}\"  units={units}");
        }

        if (doc.HeaderVariables is { } hv)
        {
            string? name = doc.Layers.FirstOrDefault(layer => layer.Handle == hv.Handles.CurrentLayer)?.Name;
            WriteStoredHeader(hv, output, name ?? "unresolved");
        }

        if (doc.Preview is { } preview)
        {
            output.WriteLine($"Preview: {preview.ImageKind} {Count(preview.ImageBytes.Length)} bytes");
        }

        if (doc.FileDepList is { } deps && deps.Files.Count > 0)
        {
            output.WriteLine($"File dependencies: {deps.Files.Count}");
            foreach (var dep in deps.Files.Take(5))
            {
                output.WriteLine($"  {dep.Filename}  ({Count(dep.FileSize)} bytes)");
            }
        }

        if (doc.Classes.Count > 0)
        {
            output.WriteLine($"Classes: {Count(doc.Classes.Count)}");
        }

        if (doc.Layers.Count > 0)
        {
            output.WriteLine($"Layers: {Count(doc.Layers.Count)}");
            foreach (var layer in doc.Layers.Take(8))
            {
                string state = layer.IsFrozen ? "frozen" : layer.IsOff ? "off" : "on";
                string colorDesc = layer.TrueColorRgb is { } rgb ? $"#{rgb:X6}" : $"aci={layer.ColorIndex}";
                output.WriteLine($"  {layer.Name}  ({colorDesc}, {state})");
            }
        }

        if (doc.Objects.Count > 0)
        {
            output.WriteLine($"Objects: {Count(doc.Objects.Count)}  (handle map: {Count(doc.HandleMap?.Count ?? 0)})");
            foreach (var group in doc.Objects.GroupBy(o => o.TypeName).OrderByDescending(g => g.Count()).Take(8))
            {
                output.WriteLine($"  {group.Key}: {Count(group.Count())}");
            }
        }

        if (doc.Entities.Count > 0)
        {
            output.WriteLine($"Entities decoded: {Count(doc.Entities.Count)}");
            foreach (var group in doc.Entities.GroupBy(e => e.Kind).OrderByDescending(g => g.Count()))
            {
                output.WriteLine($"  {group.Key}: {Count(group.Count())}");
            }

            foreach (var entity in doc.Entities.Where(e => e.Kind is not (DwgEntityKind.Unknown or DwgEntityKind.Vertex)).Take(5))
            {
                output.WriteLine($"  {entity}");
            }

            // Annotations usually follow the first records, so they get samples of their own.
            var annotations = doc.Entities
                .Where(e => e.Kind is DwgEntityKind.Text or DwgEntityKind.MText or DwgEntityKind.Attrib or DwgEntityKind.AttDef)
                .GroupBy(e => e.Kind).OrderBy(g => g.Key).SelectMany(g => g.Take(2)).ToList();
            if (annotations.Count > 0)
            {
                output.WriteLine("Text samples:");
                foreach (var entity in annotations)
                {
                    output.WriteLine($"  {Truncate(entity.ToString(), 160)}");
                }
            }
        }

        if (doc.Diagnostics.Count > 0)
        {
            // Always printed, whether or not any entity was decoded: a failed section shows up here alone.
            output.WriteLine($"Diagnostics: {Count(doc.Diagnostics.Count)}");
            foreach (var diagnostic in doc.Diagnostics.Take(3))
            {
                output.WriteLine($"  {diagnostic}");
            }
        }

        output.WriteLine();

        if (doc.Sections.Count == 0)
        {
            output.WriteLine("(section map not read)");
            return DwgExitCodes.Ok;
        }

        output.WriteLine($"{"Name",-28} {"Size",12} {"Pages",6} {"Compr",6} {"Enc",4} Id");
        foreach (var s in doc.Sections)
        {
            string name = s.Encryption == 1 ? $"{s.Name} [encrypted]" : s.Name;
            output.WriteLine($"{name,-28} {Count(s.Size),12} {s.PageCount,6} {s.Compression,6} {s.Encryption,4} {s.SectionId}");
        }

        return DwgExitCodes.Ok;
    }

    private static int Export(string[] args, TextWriter output, TextWriter error, Stream? stdout)
    {
        string? unit = null;
        DwgViewerMode? mode = null;
        DwgCadTheme? theme = null;
        var positional = new List<string>(2);

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--unit":
                    if (i + 1 >= args.Length)
                    {
                        error.WriteLine("error: --unit needs a value (mm, cm, m, ft, in or auto).");
                        return DwgExitCodes.Usage;
                    }

                    unit = args[++i];
                    if (!IsAutoUnit(unit) && !DwgSceneReader.IsSupportedUnit(unit))
                    {
                        error.WriteLine($"error: unknown length unit '{unit}'. Use mm, cm, m, ft, in or auto.");
                        return DwgExitCodes.Usage;
                    }

                    break;
                case "--mode":
                    if (i + 1 >= args.Length)
                    {
                        error.WriteLine("error: --mode needs a value (2d, 3d or auto).");
                        return DwgExitCodes.Usage;
                    }

                    mode = args[++i].ToLowerInvariant() switch
                    {
                        "auto" => DwgViewerMode.Auto,
                        "2d" => DwgViewerMode.Cad2D,
                        "3d" => DwgViewerMode.Scene3D,
                        var bad => throw new UsageException($"unknown viewer mode '{bad}'. Use auto, 2d or 3d."),
                    };
                    break;
                case "--bg":
                    if (i + 1 >= args.Length)
                    {
                        error.WriteLine("error: --bg needs a value (black, slate or light).");
                        return DwgExitCodes.Usage;
                    }

                    theme = args[++i].ToLowerInvariant() switch
                    {
                        "black" => DwgCadTheme.Black,
                        "slate" => DwgCadTheme.Slate,
                        "light" => DwgCadTheme.Light,
                        var bad => throw new UsageException($"unknown background theme '{bad}'. Use black, slate or light."),
                    };
                    break;
                case string option when option.StartsWith('-') && !(option == "-" && positional.Count == 1):
                    return UnknownOption(option, output, error);
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count != 2)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        string source = positional[0];
        string target = positional[1];
        if (!CheckOutputDistinct(source, target, error))
        {
            return DwgExitCodes.Usage;
        }

        var doc = OpenDocument(source, error);
        return ExportDocument(doc, target, output, error, unit, mode, theme, stdout);
    }

    /// <summary>Exports an opened document to a target path, where <c>-</c> means standard output. Internal for the CLI tests.</summary>
    internal static int ExportDocument(
        DwgDocument doc,
        string target,
        TextWriter output,
        TextWriter error,
        string? unit = null,
        DwgViewerMode? mode = null,
        DwgCadTheme? theme = null,
        Stream? stdout = null)
    {
        if (target == "-")
        {
            // The JSON export to standard output: no summary line may pollute the stream.
            if (stdout is not null)
            {
                DwgJsonExporter.Write(doc, stdout, DwgJsonExportOptions.Default);
            }
            else
            {
                using var json = new MemoryStream();
                DwgJsonExporter.Write(doc, json, DwgJsonExportOptions.Default);
                output.Write(Encoding.UTF8.GetString(json.ToArray()));
            }
            return DwgExitCodes.Ok;
        }

        string? inputPath = doc.SourcePath ?? (File.Exists(doc.Path) ? doc.Path : null);
        if (inputPath is not null && !CheckOutputDistinct(inputPath, target, error))
        {
            return DwgExitCodes.Usage;
        }

        var sceneOptions = SceneOptionsFor(unit);

        if (Path.GetExtension(target).Equals(".obj", StringComparison.OrdinalIgnoreCase))
        {
            string mtlTarget = ObjMaterialPath.ForObj(target);
            if (inputPath is not null && !CheckOutputDistinct(inputPath, mtlTarget, error))
            {
                return DwgExitCodes.Usage;
            }

            sceneOptions.IncludePaperSpace = false;
            var objResult = DwgSceneExport.SaveObj(doc, target, sceneOptions);
            output.WriteLine($"{doc.Version}  elements={objResult.ElementCount} ({objResult.ElementsWithGeometry} with geometry)  ->  {target}");
        }
        else if (Path.GetExtension(target).Equals(".glb", StringComparison.OrdinalIgnoreCase))
        {
            sceneOptions.IncludePaperSpace = false;
            var glbResult = DwgSceneExport.SaveGlb(doc, target, sceneOptions);
            output.WriteLine($"{doc.Version}  elements={glbResult.ElementCount} ({glbResult.ElementsWithGeometry} with geometry)  ->  {target}");
        }
        else if (Path.GetExtension(target).Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            var viewerOptions = new DwgViewerOptions
            {
                Mode = mode ?? DwgViewerMode.Scene3D,
                Theme = theme ?? DwgCadTheme.Black,
            };
            var htmlResult = DwgViewerExport.SaveViewer(doc, target, sceneOptions, viewerOptions);
            output.WriteLine($"{doc.Version}  elements={htmlResult.ElementCount} ({htmlResult.ElementsWithGeometry} with geometry)  ->  {target}");
        }
        else
        {
            DwgJsonExporter.WriteFile(doc, target, DwgJsonExportOptions.Default);
            output.WriteLine($"{doc.Version}  sections={doc.Sections.Count}  ->  {target}");
        }

        return DwgExitCodes.Ok;
    }

    private static int Extract(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 4)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(args[1], args[3], error))
        {
            return DwgExitCodes.Usage;
        }

        var bytes = DwgDocument.ReadRawSection(args[1], args[2]);
        AtomicOutput.Write(args[3], stream => stream.Write(bytes));
        output.WriteLine($"{args[2]}: {Count(bytes.Length)} bytes ->  {args[3]}");
        return DwgExitCodes.Ok;
    }

    private static int Svg(string[] args, TextWriter output, TextWriter error)
    {
        double scale = 1.0;
        var positional = new List<string>(2);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--scale")
            {
                if (i + 1 >= args.Length || !double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || !double.IsFinite(scale) || scale <= 0)
                {
                    error.WriteLine("error: --scale needs a positive number of pixels per drawing unit.");
                    return DwgExitCodes.Usage;
                }

                i++;
            }
            else if (args[i].StartsWith('-'))
            {
                return UnknownOption(args[i], output, error);
            }
            else
            {
                positional.Add(args[i]);
            }
        }

        if (positional.Count != 2)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(positional[0], positional[1], error))
        {
            return DwgExitCodes.Usage;
        }

        var doc = OpenDocument(positional[0], error);
        DwgSvgExporter.WriteFile(doc, positional[1], new DwgSvgOptions
        {
            Scale = scale,
            ReportDiagnostic = message => error.WriteLine($"warning: {message}"),
        });
        output.WriteLine($"{doc.Version}  entities={Count(doc.Entities.Count)}  ->  {positional[1]}");
        return DwgExitCodes.Ok;
    }

    private static int Dxf(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3 || args[1].StartsWith('-') || args[2].StartsWith('-')
            || !Path.GetExtension(args[2]).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("error: use dwgio dxf <file.dwg> <out.dxf>.");
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(args[1], args[2], error))
        {
            return DwgExitCodes.Usage;
        }

        var document = OpenDocument(args[1], error);
        DwgDxfExportResult result = null!;
        AtomicOutput.Write(args[2], stream => result = DwgDxfExporter.Write(document, stream));
        output.WriteLine($"DXF (model-space primitives): wrote {Count(result.Written)} entities -> {args[2]}");
        if (result.OutsideModelSpace > 0)
        {
            error.WriteLine($"warning: skipped {Count(result.OutsideModelSpace)} entities outside model space.");
        }

        if (result.Invalid > 0)
        {
            error.WriteLine($"warning: skipped {Count(result.Invalid)} entities with invalid geometry or invalid/unresolved layers.");
        }

        foreach (var (kind, count) in result.UnsupportedByKind)
        {
            error.WriteLine($"warning: skipped {Count(count)} unsupported model-space entities ({kind}).");
        }

        return DwgExitCodes.Ok;
    }

    private static int Convert(string[] args, TextWriter output, TextWriter error)
    {
        bool navisworksCompatible = args.Length == 4 && args[3] == "--navisworks-compatible";
        if ((args.Length != 3 && !navisworksCompatible) || args[1].StartsWith('-') || args[2].StartsWith('-')
            || !Path.GetExtension(args[2]).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("error: use dwgio convert <file.dwg> <out.dxf> [--navisworks-compatible].");
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(args[1], args[2], error))
        {
            return DwgExitCodes.Usage;
        }

        DwgDocument document;
        try
        {
            document = DwgDocument.Open(args[1]);
        }
        catch (FileNotFoundException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"error: cannot read '{args[1]}': {ex.Message}");
            return DwgExitCodes.ParseError;
        }

        return ConvertDocument(document, args[2], output, error, navisworksCompatible);
    }

    /// <summary>
    /// Writes an opened drawing to a DXF path and reports what the reader could not read and the entities left out.
    /// A drawing without any object record is an error and leaves the target as it was. Internal for the CLI tests.
    /// </summary>
    internal static int ConvertDocument(DwgDocument document, string target, TextWriter output, TextWriter error,
        bool navisworksCompatible = false)
    {
        foreach (string diagnostic in document.Diagnostics)
        {
            error.WriteLine($"warning: {diagnostic}");
        }

        // Every drawing has at least its table objects, so an empty inventory means that the object data is lost.
        if (document.Objects.Count == 0)
        {
            error.WriteLine($"error: no objects could be read from '{document.Path}'; '{target}' was not written.");
            return DwgExitCodes.ParseError;
        }

        DwgDxfDrawingResult result = null!;
        try
        {
            AtomicOutput.Write(target, stream => result = DwgDxfExporter.WriteDrawing(document, stream, navisworksCompatible));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"error: cannot write '{target}': {ex.Message}");
            return DwgExitCodes.ParseError;
        }

        output.WriteLine($"DXF: wrote {Count(result.Written)} entities, skipped {Count(result.Skipped.Count)}  ->  {target}");
        if (result.Written == 0)
        {
            error.WriteLine("warning: the DXF file has no entities.");
        }

        foreach (var skip in result.SkippedByType)
        {
            error.WriteLine($"warning: skipped {Count(skip.Count)} {skip.TypeName} entities ({skip.Reason}).");
        }

        return DwgExitCodes.Ok;
    }

    private static int Scene(string[] args, TextWriter output, TextWriter error)
    {
        string? unit = null;
        var positional = new List<string>(3);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--unit")
            {
                if (i + 1 >= args.Length)
                {
                    error.WriteLine("error: --unit needs a value (mm, cm, m, ft, in or auto).");
                    return DwgExitCodes.Usage;
                }

                unit = args[++i];
            }
            else if (args[i].StartsWith('-'))
            {
                return UnknownOption(args[i], output, error);
            }
            else
            {
                positional.Add(args[i]);
            }
        }

        if (positional.Count != 2)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(positional[0], positional[1], error))
        {
            return DwgExitCodes.Usage;
        }

        if (unit is not null && !IsAutoUnit(unit) && !DwgSceneReader.IsSupportedUnit(unit))
        {
            error.WriteLine($"error: unknown length unit '{unit}'. Use mm, cm, m, ft, in or auto.");
            return DwgExitCodes.Usage;
        }

        var options = SceneOptionsFor(unit);
        options.ModelKey = Path.GetFileName(positional[0]);
        var result = DwgSceneReader.Read(
            OpenDocument(positional[0], error, new DwgReaderOptions { ReleaseSectionBuffers = true }), options);
        AtomicOutput.Write(positional[1], stream => SceneJson.Write(result.Document, stream));
        output.WriteLine(
            $"{result.Document.Title}: {Count(result.ElementCount)} elements ({Count(result.ElementsWithGeometry)} with geometry)  ->  {positional[1]}");
        foreach (var diagnostic in result.Diagnostics.Take(5))
        {
            output.WriteLine($"  {diagnostic.Severity.ToString().ToLowerInvariant()}: {diagnostic.Message}");
        }

        if (result.Diagnostics.Count > 5)
        {
            output.WriteLine($"  ... and {Count(result.Diagnostics.Count - 5)} more");
        }

        return DwgExitCodes.Ok;
    }

    private static bool IsAutoUnit(string? unit) => string.Equals(unit, "auto", StringComparison.OrdinalIgnoreCase);

    private static DwgSceneOptions SceneOptionsFor(string? unit) => IsAutoUnit(unit)
        ? new DwgSceneOptions { UseDrawingUnits = true }
        : new DwgSceneOptions { LengthUnit = unit ?? "m" };

    private static int Preview(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        if (!CheckOutputDistinct(args[1], args[2], error))
        {
            return DwgExitCodes.Usage;
        }

        var doc = OpenDocument(args[1], error);
        return PreviewDocument(doc, args[2], output, error);
    }

    /// <summary>Writes the thumbnail of an opened document. Internal for the CLI tests.</summary>
    internal static int PreviewDocument(DwgDocument doc, string requested, TextWriter output, TextWriter error)
    {
        if (doc.PreviewReadError is not null)
        {
            error.WriteLine($"error: {doc.PreviewReadError}");
            return DwgExitCodes.ParseError;
        }

        var preview = doc.Preview;
        if (preview is null || !preview.HasImage)
        {
            error.WriteLine("error: this drawing has no thumbnail preview.");
            return DwgExitCodes.NoPreview;
        }

        var (target, warning) = ResolvePreviewTarget(preview.ImageKind, requested);
        string? inputPath = doc.SourcePath ?? (File.Exists(doc.Path) ? doc.Path : null);
        if (inputPath is not null && !CheckOutputDistinct(inputPath, target, error))
        {
            return DwgExitCodes.Usage;
        }

        if (warning is not null)
        {
            error.WriteLine(warning);
        }

        AtomicOutput.Write(target, stream => stream.Write(preview.ImageBytes));
        output.WriteLine($"Preview: {preview.ImageKind} {Count(preview.ImageBytes.Length)} bytes ->  {target}");
        return DwgExitCodes.Ok;
    }

    /// <summary>Chooses the output path for a preview: the kind's extension is added when the path has none, and
    /// a mismatching extension is reported instead of being changed. Internal for the CLI tests.</summary>
    internal static (string Target, string? Warning) ResolvePreviewTarget(DwgPreviewImageKind kind, string requested)
    {
        string expected = kind switch
        {
            DwgPreviewImageKind.Png => ".png",
            DwgPreviewImageKind.Wmf => ".wmf",
            _ => ".bmp",
        };
        bool isDirectory = requested.EndsWith(Path.DirectorySeparatorChar) || requested.EndsWith('/');
        if (!Path.HasExtension(requested) || isDirectory)
        {
            return (requested + expected, null);
        }

        string actual = Path.GetExtension(requested);
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            return (requested, $"warning: the image is {kind} (expected {expected}); the requested path keeps {actual}");
        }

        return (requested, null);
    }

    /// <summary>Lists decoded entities, one line each, or as a JSON array with --json (#19).</summary>
    private static int Entities(string[] args, TextWriter output, TextWriter error, Stream? stdout)
    {
        string? file = null;
        string? types = null;
        bool json = false;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--type":
                    if (i + 1 >= args.Length)
                    {
                        error.WriteLine("error: --type needs a comma-separated list of type names (e.g. LINE,CIRCLE).");
                        return DwgExitCodes.Usage;
                    }

                    types = args[++i];
                    break;
                case "--json":
                    json = true;
                    break;
                case string option when option.StartsWith('-'):
                    return UnknownOption(option, output, error);
                default:
                    if (file is not null)
                    {
                        error.WriteLine($"error: unexpected argument '{args[i]}'.");
                        return DwgExitCodes.Usage;
                    }

                    file = args[i];
                    break;
            }
        }

        HashSet<string>? filter = null;
        if (types is not null)
        {
            filter = [];
            foreach (string name in types.Split(','))
            {
                string trimmed = name.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (!DwgObjectTypes.KnownNames.Contains(trimmed))
                {
                    error.WriteLine($"error: unknown type '{trimmed}'. Known types include LINE, CIRCLE, ARC, POINT, TEXT and MTEXT.");
                    return DwgExitCodes.Usage;
                }

                filter.Add(trimmed);
            }

            if (filter.Count == 0)
            {
                error.WriteLine("error: --type needs at least one type name.");
                return DwgExitCodes.Usage;
            }
        }

        if (file is null)
        {
            PrintUsage(output);
            return DwgExitCodes.Usage;
        }

        var doc = OpenDocument(file, error);
        return EntitiesDocument(doc, json, filter, output, stdout);
    }

    /// <summary>Writes the entities of an opened document, filtered by type; internal for the CLI tests.</summary>
    internal static int EntitiesDocument(DwgDocument document, bool json, HashSet<string>? filter, TextWriter output, Stream? stdout = null)
    {
        IEnumerable<DwgEntity> entities = document.Entities;
        if (filter is not null)
        {
            entities = entities.Where(e => filter.Contains(e.TypeName));
        }

        if (json)
        {
            if (stdout is not null) WriteEntitiesJson(stdout, entities);
            else
            {
                using var buffer = new MemoryStream();
                WriteEntitiesJson(buffer, entities);
                output.Write(Encoding.UTF8.GetString(buffer.ToArray()));
            }
        }
        else
        {
            foreach (var entity in entities)
            {
                output.WriteLine(entity.ToString());
            }
        }

        return DwgExitCodes.Ok;
    }

    private static void WriteEntitiesJson(Stream output, IEnumerable<DwgEntity> entities)
    {
        const int flushThreshold = 64 * 1024;
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartArray();
        foreach (var entity in entities)
        {
            writer.WriteStartObject();
            writer.WriteString("type", entity.TypeName);
            writer.WriteString("handle", entity.Handle.ToString("X", CultureInfo.InvariantCulture));
            writer.WriteString("kind", entity.Kind.ToString());
            if (entity.Geometry is { } geometry)
            {
                writer.WriteStartArray("geometry");
                foreach (var value in geometry)
                {
                    if (double.IsFinite(value))
                    {
                        writer.WriteNumberValue(Math.Round(value, 6));
                    }
                    else
                    {
                        writer.WriteNullValue();
                    }
                    if (writer.BytesPending >= flushThreshold) writer.Flush();
                }

                writer.WriteEndArray();
            }

            if (entity.IsInvisible)
            {
                writer.WriteBoolean("isInvisible", true);
            }

            writer.WriteNumber("colorIndex", entity.ColorIndex);
            if (entity.TrueColorRgb is { } trueColor)
            {
                writer.WriteString("trueColorRgb", $"#{trueColor:X6}");
            }

            WriteEntityText(writer, entity);
            writer.WriteEndObject();
            if (writer.BytesPending >= flushThreshold) writer.Flush();
        }

        writer.WriteEndArray();
    }

    // Same member names and omission rules as the native drawing JSON.
    private static void WriteEntityText(Utf8JsonWriter writer, DwgEntity entity)
    {
        if (entity.TextAlignmentPoint is { } alignment && entity.TextInsertionPoint is { } insertion)
        {
            WriteTextPoint(writer, "textInsertionPoint", insertion);
            WriteTextPoint(writer, "textAlignmentPoint", alignment);
        }

        if (entity.Text is { } rawText)
        {
            writer.WriteString("text", rawText);
            if (entity.PlainText is { } plainText && plainText != rawText)
            {
                writer.WriteString("plainText", plainText);
            }
        }

        if (entity.Attrib is { } attrib)
        {
            writer.WriteStartObject("attrib");
            writer.WriteString("tag", attrib.Tag);
            if (!string.IsNullOrEmpty(attrib.Prompt))
            {
                writer.WriteString("prompt", attrib.Prompt);
            }

            writer.WriteNumber("flags", attrib.Flags);
            writer.WriteEndObject();
        }
    }

    private static void WriteTextPoint(Utf8JsonWriter writer, string name, DwgPoint3D point)
    {
        writer.WriteStartObject(name);
        foreach (var (axis, value) in new[] { ("x", point.X), ("y", point.Y), ("z", point.Z) })
        {
            if (double.IsFinite(value))
            {
                writer.WriteNumber(axis, value);
            }
            else
            {
                writer.WriteNull(axis);
            }
        }

        writer.WriteEndObject();
    }

    private static bool CheckOutputDistinct(string inputPath, string outputPath, TextWriter error)
    {
        if (outputPath == "-")
        {
            return true;
        }

        if (PathsReferToSameFile(inputPath, outputPath))
        {
            error.WriteLine($"error: output path '{outputPath}' must differ from the input file '{inputPath}'.");
            return false;
        }

        return true;
    }

    private static bool PathsReferToSameFile(string a, string b)
    {
        string fullA = Path.GetFullPath(a);
        string fullB = Path.GetFullPath(b);
        return PathsMatch(fullA, fullB)
            || (OperatingSystem.IsWindows() && WindowsEntryPath.Matches(fullA, fullB))
            || PathsMatch(ResolvePath(fullA), ResolvePath(fullB));
    }

    private static bool PathsMatch(string a, string b)
    {
        if (a == b) return true;
        if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            // Case sensitivity belongs to the directory. If either spelling does
            // not exist, the two spellings cannot address the same existing entry.
            _ = File.GetAttributes(a);
            _ = File.GetAttributes(b);

            while (a != b && Path.GetDirectoryName(a) is { } parentA && Path.GetDirectoryName(b) is { } parentB)
            {
                string nameA = Path.GetFileName(a);
                string nameB = Path.GetFileName(b);
                if (nameA != nameB)
                {
                    bool foundA = false, foundB = false;
                    foreach (string entry in Directory.EnumerateFileSystemEntries(parentA))
                    {
                        string name = Path.GetFileName(entry);
                        foundA |= name == nameA;
                        foundB |= name == nameB;
                        if (foundA && foundB) return false;
                    }
                }

                a = parentA;
                b = parentB;
            }

            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retain the existing comparison for paths whose entries cannot be inspected.
            return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        }
    }

    private static string ResolvePath(string full)
    {
        try
        {
            string candidate = full;
            // Resolve each ancestor as well as the leaf: replacing a file through a
            // linked directory replaces the same directory entry as its real path.
            for (int linkCount = 0; linkCount < 64; linkCount++)
            {
                string prefix = Path.GetPathRoot(candidate)!;
                var names = candidate[prefix.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                bool followedLink = false;
                for (int i = 0; i < names.Length; i++)
                {
                    prefix = Path.Join(prefix, names[i]);
                    FileSystemInfo info = i == names.Length - 1 ? new FileInfo(prefix) : new DirectoryInfo(prefix);
                    if (info.LinkTarget is null || info.ResolveLinkTarget(returnFinalTarget: false) is not { } target)
                    {
                        continue;
                    }

                    // Restart from the target's root; it may itself contain linked directories.
                    candidate = target.FullName;
                    for (int j = i + 1; j < names.Length; j++)
                    {
                        candidate = Path.Join(candidate, names[j]);
                    }

                    followedLink = true;
                    break;
                }

                if (!followedLink)
                {
                    return candidate;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return full;
    }

    private sealed class UsageException(string message) : DwgException(message);
}
