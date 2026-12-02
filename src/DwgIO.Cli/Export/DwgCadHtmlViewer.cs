using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DwgIO.Model;
using DwgIO.Scene;

namespace DwgIO.Export;

/// <summary>
/// Generates a self-contained AutoCAD-style 2D interactive HTML viewer for decoded DWG entities.
/// </summary>
internal static class DwgCadHtmlViewer
{
    public static void Export(DwgDocument document, Stream output, DwgViewerOptions options, string lengthUnit)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);

        string title = string.IsNullOrWhiteSpace(options.Title)
            ? System.IO.Path.GetFileName(document.Path)
            : options.Title;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "DWG 2D Viewer";
        }

        string payloadJson = BuildPayloadJson(document, options, title, lengthUnit);
        string safeJson = payloadJson.Replace("</", "<\\/", StringComparison.Ordinal);
        string themeAttr = options.Theme switch
        {
            DwgCadTheme.Slate => "slate",
            DwgCadTheme.Light => "light",
            _ => "black",
        };

        string html = HtmlTemplate
            .Replace("{{TITLE}}", WebUtility.HtmlEncode(title), StringComparison.Ordinal)
            .Replace("{{THEME}}", themeAttr, StringComparison.Ordinal)
            .Replace("{{PAYLOAD}}", safeJson, StringComparison.Ordinal);

        byte[] bytes = Encoding.UTF8.GetBytes(html);
        output.Write(bytes);
        output.Flush();
    }

    private static string BuildPayloadJson(DwgDocument document, DwgViewerOptions options, string title, string lengthUnit)
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
        {
            w.WriteStartObject();
            w.WriteString("kind", "dwgio-cad2d");
            w.WriteNumber("format", 1);
            w.WriteString("title", title);
            w.WriteString("version", document.Version.ToString());
            w.WriteString("unit", lengthUnit);
            if (document.HeaderVariables is { } header)
            {
                w.WriteNumber("pdmode", header.PdMode);
                w.WriteNumber("pdsize", double.IsFinite(header.PdSize) ? header.PdSize : 0.0);
                w.WriteString("insunits", header.InsUnits.ToString());
            }

            w.WriteString("theme", options.Theme switch
            {
                DwgCadTheme.Slate => "slate",
                DwgCadTheme.Light => "light",
                _ => "black",
            });
            w.WriteNumber("totalEntities", document.Entities.Count);

            w.WriteStartArray("layers");
            foreach (var layer in document.Layers)
            {
                w.WriteStartObject();
                w.WriteString("handle", layer.Handle.ToString("X", CultureInfo.InvariantCulture));
                w.WriteString("name", layer.Name);
                w.WriteNumber("colorIndex", layer.ColorIndex);
                bool layerAdaptive = layer.TrueColorRgb is null && IsAdaptiveColor(layer.ColorIndex);
                w.WriteBoolean("isAdaptiveColor", layerAdaptive);
                w.WriteString("rgb", FormatFixedRgb(layer.ColorIndex, layer.TrueColorRgb));
                w.WriteBoolean("isOn", layer.IsOn);
                w.WriteBoolean("isFrozen", layer.IsFrozen);
                w.WriteBoolean("isLocked", layer.IsLocked);
                w.WriteBoolean("visible", layer.IsVisible);
                w.WriteEndObject();
            }

            w.WriteEndArray();

            w.WriteStartArray("entities");
            int drawnCount = 0;
            int skippedNonFinite = 0;
            foreach (var entity in document.Entities)
            {
                if (!options.IncludePaperSpace && !entity.IsModelSpace)
                {
                    continue;
                }

                if (entity.Kind == DwgEntityKind.Unknown || entity.Geometry is null)
                {
                    continue;
                }

                if (!entity.Geometry.All(double.IsFinite))
                {
                    skippedNonFinite++;
                    continue;
                }

                string? textValue = entity.PlainText;
                if (!TryExpandBounds(entity, textValue, ref minX, ref minY, ref maxX, ref maxY, out var ellipseMinor))
                {
                    continue;
                }

                drawnCount++;
                int effColorIndex = entity.EffectiveColorIndex;
                uint? effTrueColor = entity.EffectiveTrueColorRgb;
                w.WriteStartObject();
                w.WriteString("handle", entity.Handle.ToString("X", CultureInfo.InvariantCulture));
                w.WriteString("type", entity.TypeName);
                w.WriteString("kind", entity.Kind.ToString().ToLowerInvariant());
                w.WriteString("layer", entity.LayerName ?? "0");
                if (entity.LayerHandle is { } layerHandle)
                {
                    w.WriteString("layerHandle", layerHandle.ToString("X", CultureInfo.InvariantCulture));
                }

                w.WriteNumber("colorIndex", effColorIndex);
                if (effColorIndex != entity.ColorIndex)
                {
                    w.WriteNumber("rawColorIndex", entity.ColorIndex);
                }

                bool adaptive = effTrueColor is null && IsAdaptiveColor(effColorIndex);
                w.WriteBoolean("isAdaptiveColor", adaptive);
                w.WriteString("rgb", FormatFixedRgb(effColorIndex, effTrueColor));
                if (effTrueColor is { } trueColor)
                {
                    w.WriteString("trueColorRgb", string.Create(CultureInfo.InvariantCulture, $"#{trueColor:X6}"));
                }

                w.WriteNumber("lineTypeScale", double.IsFinite(entity.LineTypeScale) ? Math.Round(entity.LineTypeScale, 6) : 1.0);
                w.WriteBoolean("modelSpace", entity.IsModelSpace);
                if (textValue is not null)
                {
                    w.WriteString("text", textValue);
                    var (column, row) = TextPlacement.Alignment(entity.Kind, entity.Geometry);
                    w.WriteNumber("textColumn", column);
                    w.WriteNumber("textRow", row);
                }

                if (ellipseMinor is { } minor)
                {
                    w.WriteNumber("ellipseMinorX", minor.X);
                    w.WriteNumber("ellipseMinorY", minor.Y);
                }

                w.WriteStartArray("geom");
                foreach (double v in entity.Geometry)
                {
                    w.WriteNumberValue(v);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteNumber("drawnCount", drawnCount);
            w.WriteNumber("skippedNonFinite", skippedNonFinite);

            w.WriteStartObject("bounds");
            if (minX <= maxX && minY <= maxY)
            {
                w.WriteBoolean("empty", false);
                w.WriteNumber("minX", minX);
                w.WriteNumber("minY", minY);
                w.WriteNumber("maxX", maxX);
                w.WriteNumber("maxY", maxY);
            }
            else
            {
                w.WriteBoolean("empty", true);
                w.WriteNumber("minX", -10);
                w.WriteNumber("minY", -10);
                w.WriteNumber("maxX", 10);
                w.WriteNumber("maxY", 10);
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static bool IsAdaptiveColor(int colorIndex) => colorIndex is <= 0 or 7 or >= 256;

    private static string? FormatFixedRgb(int colorIndex, uint? trueColorRgb)
    {
        if (trueColorRgb is { } rgb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"#{rgb:X6}");
        }

        if (IsAdaptiveColor(colorIndex))
        {
            return null;
        }

        (byte r, byte g, byte b) = DwgAciPalette.RgbOf(colorIndex);
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }

    private static bool TryExpandBounds(
        DwgEntity entity, string? text, ref double minX, ref double minY, ref double maxX, ref double maxY,
        out (double X, double Y, double Z)? ellipseMinor)
    {
        ellipseMinor = null;
        switch (entity.Kind, entity.Geometry)
        {
            case (DwgEntityKind.Line, [var x1, var y1, _, var x2, var y2, _]):
                Expand(x1, y1, ref minX, ref minY, ref maxX, ref maxY);
                Expand(x2, y2, ref minX, ref minY, ref maxX, ref maxY);
                return true;
            case (DwgEntityKind.Circle, [var cx, var cy, _, var r]) when r > 0:
                Expand(cx - r, cy - r, ref minX, ref minY, ref maxX, ref maxY);
                Expand(cx + r, cy + r, ref minX, ref minY, ref maxX, ref maxY);
                return true;
            case (DwgEntityKind.Arc, [var cx, var cy, _, var r, var startRaw, var endRaw]) when r > 0:
                var (start, span) = ArcAngles.Normalize(startRaw, endRaw);
                Expand(cx + r * Math.Cos(start), cy + r * Math.Sin(start), ref minX, ref minY, ref maxX, ref maxY);
                Expand(cx + r * Math.Cos(start + span), cy + r * Math.Sin(start + span), ref minX, ref minY, ref maxX, ref maxY);
                for (int k = 0; k < 4; k++)
                {
                    double angle = k * Math.PI / 2.0;
                    if (ArcAngles.PositiveAngle(angle - start) <= span)
                    {
                        Expand(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle), ref minX, ref minY, ref maxX, ref maxY);
                    }
                }

                return true;
            case (DwgEntityKind.Point, [var x, var y, _]):
                Expand(x, y, ref minX, ref minY, ref maxX, ref maxY);
                return true;
            case (DwgEntityKind.Polyline, { Length: >= 5 } g):
                int count = (g.Length - 2) / 3;
                for (int i = 0; i < count; i++)
                {
                    Expand(g[2 + i * 3], g[2 + i * 3 + 1], ref minX, ref minY, ref maxX, ref maxY);
                }

                return count > 0;
            case (DwgEntityKind.Ellipse, { Length: 12 } g) when EllipseAxes.TryGetMinor(g, out var minor):
                ellipseMinor = minor;
                double centerX = g[0], centerY = g[1], mx = g[3], my = g[4];
                var (eStart, eSpan) = ArcAngles.Normalize(g[7], g[8]);
                for (int i = 0; i <= 32; i++)
                {
                    double a = eStart + eSpan * i / 32;
                    Expand(centerX + mx * Math.Cos(a) + minor.X * Math.Sin(a), centerY + my * Math.Cos(a) + minor.Y * Math.Sin(a),
                        ref minX, ref minY, ref maxX, ref maxY);
                }

                return true;
            case (DwgEntityKind.Solid or DwgEntityKind.Face3d, { Length: 12 } g):
                for (int i = 0; i < 4; i++)
                {
                    Expand(g[i * 3], g[i * 3 + 1], ref minX, ref minY, ref maxX, ref maxY);
                }

                return true;
            case (DwgEntityKind.Ray or DwgEntityKind.XLine, [var rx, var ry, _, _, _, _]):
                Expand(rx, ry, ref minX, ref minY, ref maxX, ref maxY);
                return true;
            case (DwgEntityKind.Text or DwgEntityKind.MText, { Length: >= 5 } g) when g[3] > 0 && text is { Length: > 0 }:
                var (column, row) = TextPlacement.Alignment(entity.Kind, g);
                var textBounds = TextPlacement.EstimateBounds(g[0], -g[1], g[3], g[4], text, column, row);
                Expand(textBounds.MinX, -textBounds.MaxY, ref minX, ref minY, ref maxX, ref maxY);
                Expand(textBounds.MaxX, -textBounds.MinY, ref minX, ref minY, ref maxX, ref maxY);
                return true;
            default:
                return false;
        }
    }

    private static void Expand(double x, double y, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        if (x < minX) minX = x;
        if (y < minY) minY = y;
        if (x > maxX) maxX = x;
        if (y > maxY) maxY = y;
    }

    private const string HtmlTemplate = """
<!DOCTYPE html>
<html lang="en" data-theme="{{THEME}}">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>{{TITLE}} — DwgIO 2D CAD</title>
<style>
  :root {
    --bg-canvas: #000000;
    --bg-panel: rgba(20, 24, 30, 0.94);
    --bg-bar: #161a21;
    --bg-item: rgba(255, 255, 255, 0.04);
    --bg-hover: rgba(56, 189, 248, 0.14);
    --bg-active: rgba(56, 189, 248, 0.24);
    --border: rgba(255, 255, 255, 0.12);
    --text: #e6edf3;
    --text-muted: #8b949e;
    --accent: #38bdf8;
    --grid-minor: rgba(255, 255, 255, 0.055);
    --grid-major: rgba(255, 255, 255, 0.13);
    --crosshair: rgba(255, 255, 255, 0.35);
    --ucs-text: #94a3b8;
  }
  html[data-theme="slate"] {
    --bg-canvas: #212830;
    --grid-minor: rgba(255, 255, 255, 0.05);
    --grid-major: rgba(255, 255, 255, 0.12);
  }
  html[data-theme="light"] {
    --bg-canvas: #ffffff;
    --bg-panel: rgba(248, 250, 252, 0.96);
    --bg-bar: #f1f5f9;
    --bg-item: rgba(15, 23, 42, 0.04);
    --bg-hover: rgba(2, 132, 199, 0.12);
    --bg-active: rgba(2, 132, 199, 0.2);
    --border: rgba(15, 23, 42, 0.14);
    --text: #0f172a;
    --text-muted: #475569;
    --accent: #0284c7;
    --grid-minor: rgba(15, 23, 42, 0.06);
    --grid-major: rgba(15, 23, 42, 0.14);
    --crosshair: rgba(15, 23, 42, 0.35);
    --ucs-text: #475569;
  }
  * { box-sizing: border-box; }
  html, body {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    overflow: hidden;
    background: var(--bg-canvas);
    color: var(--text);
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif;
    font-size: 12px;
    user-select: none;
  }
  .app {
    display: flex;
    flex-direction: column;
    width: 100%;
    height: 100%;
  }
  .topbar {
    height: 38px;
    background: var(--bg-bar);
    border-bottom: 1px solid var(--border);
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 0 10px;
    gap: 8px;
    z-index: 10;
  }
  .brand {
    display: flex;
    align-items: center;
    gap: 8px;
    min-width: 0;
  }
  .badge {
    background: rgba(56, 189, 248, 0.16);
    color: var(--accent);
    border: 1px solid rgba(56, 189, 248, 0.35);
    border-radius: 4px;
    padding: 2px 6px;
    font-weight: 600;
    font-size: 11px;
    white-space: nowrap;
  }
  .doc-title {
    font-weight: 600;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .doc-meta {
    color: var(--text-muted);
    white-space: nowrap;
    font-size: 11px;
  }
  .toolbar {
    display: flex;
    align-items: center;
    gap: 4px;
    flex-wrap: nowrap;
  }
  .btn {
    background: var(--bg-item);
    color: var(--text);
    border: 1px solid var(--border);
    border-radius: 4px;
    padding: 4px 8px;
    font-size: 11px;
    cursor: pointer;
    white-space: nowrap;
  }
  .btn:hover { background: var(--bg-hover); border-color: var(--accent); }
  .btn.active { background: var(--bg-active); border-color: var(--accent); color: var(--accent); }
  select.btn { padding: 3px 6px; }
  .workspace {
    position: relative;
    flex: 1;
    display: flex;
    min-height: 0;
  }
  .sidebar {
    width: 268px;
    background: var(--bg-panel);
    border-right: 1px solid var(--border);
    display: flex;
    flex-direction: column;
    min-height: 0;
    z-index: 5;
  }
  .sidebar.collapsed { display: none; }
  .sidebar-head {
    padding: 8px;
    border-bottom: 1px solid var(--border);
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .search {
    width: 100%;
    background: var(--bg-item);
    color: var(--text);
    border: 1px solid var(--border);
    border-radius: 4px;
    padding: 5px 8px;
    font-size: 12px;
    outline: none;
  }
  .search:focus { border-color: var(--accent); }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
  }
  .chip {
    background: var(--bg-item);
    color: var(--text-muted);
    border: 1px solid var(--border);
    border-radius: 3px;
    padding: 2px 6px;
    font-size: 10px;
    cursor: pointer;
  }
  .chip.active {
    background: var(--bg-active);
    color: var(--text);
    border-color: var(--accent);
  }
  .layer-list {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
    max-height: 76px;
    overflow-y: auto;
  }
  .layer-chip {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    background: var(--bg-item);
    color: var(--text);
    border: 1px solid var(--border);
    border-radius: 3px;
    padding: 2px 6px;
    font-size: 10px;
    cursor: pointer;
  }
  .layer-chip.hidden-layer {
    opacity: 0.45;
    text-decoration: line-through;
  }
  .entity-list {
    flex: 1;
    overflow-y: auto;
    padding: 4px;
  }
  .entity-row {
    display: flex;
    align-items: center;
    gap: 7px;
    padding: 5px 7px;
    border-radius: 4px;
    cursor: pointer;
    font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
    font-size: 11px;
  }
  .entity-row:hover { background: var(--bg-hover); }
  .entity-row.selected { background: var(--bg-active); outline: 1px solid var(--accent); }
  .swatch {
    width: 10px;
    height: 10px;
    border-radius: 2px;
    border: 1px solid var(--border);
    flex-shrink: 0;
  }
  .entity-handle { color: var(--text-muted); margin-left: auto; }
  .viewport-wrap {
    position: relative;
    flex: 1;
    min-width: 0;
    min-height: 0;
    background: var(--bg-canvas);
  }
  canvas {
    display: block;
    width: 100%;
    height: 100%;
    cursor: crosshair;
  }
  .props {
    position: absolute;
    top: 10px;
    right: 10px;
    width: 260px;
    background: var(--bg-panel);
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 10px;
    backdrop-filter: blur(8px);
    z-index: 6;
    user-select: text;
  }
  .props.hidden { display: none; }
  .props-title {
    display: flex;
    align-items: center;
    justify-content: space-between;
    font-weight: 600;
    margin-bottom: 8px;
    padding-bottom: 6px;
    border-bottom: 1px solid var(--border);
  }
  .props-grid {
    display: grid;
    grid-template-columns: 92px 1fr;
    gap: 4px 8px;
    font-size: 11px;
  }
  .props-key { color: var(--text-muted); }
  .props-val { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; word-break: break-word; }
  .empty-banner {
    position: absolute;
    top: 50%;
    left: 50%;
    transform: translate(-50%, -50%);
    background: var(--bg-panel);
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 12px 16px;
    color: var(--text-muted);
    pointer-events: none;
  }
  .empty-banner[hidden] { display: none; }
  .statusbar {
    height: 26px;
    background: var(--bg-bar);
    border-top: 1px solid var(--border);
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 0 10px;
    font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
    font-size: 11px;
    color: var(--text-muted);
    z-index: 10;
  }
  .status-group {
    display: flex;
    align-items: center;
    gap: 14px;
  }
</style>
</head>
<body>
<div class="app">
  <header class="topbar">
    <div class="brand">
      <span class="badge" id="lbl-mode">2D CAD</span>
      <span class="doc-title" id="doc-title">{{TITLE}}</span>
      <span class="doc-meta" id="doc-meta"></span>
    </div>
    <div class="toolbar">
      <button type="button" class="btn" id="btn-sidebar" title="Toggle entity list"></button>
      <button type="button" class="btn" id="btn-fit" title="Zoom Extents (F / Home)"></button>
      <button type="button" class="btn active" id="btn-grid" title="Toggle grid &amp; UCS"></button>
      <button type="button" class="btn active" id="btn-crosshair" title="Toggle CAD crosshair"></button>
      <select class="btn" id="sel-point" aria-label="Point style">
        <option value="target">⊕ Point</option>
        <option value="cross">+ Point</option>
        <option value="dot">• Point</option>
      </select>
      <select class="btn" id="sel-theme" aria-label="Canvas background">
        <option value="black">Black (#000)</option>
        <option value="slate">Slate (#212830)</option>
        <option value="light">Light (#FFF)</option>
      </select>
      <button type="button" class="btn" id="btn-lang">RU</button>
    </div>
  </header>
  <div class="workspace">
    <aside class="sidebar" id="sidebar">
      <div class="sidebar-head">
        <input type="search" class="search" id="search-input" />
        <div class="layer-list" id="layer-chips"></div>
        <div class="chips" id="type-chips"></div>
      </div>
      <div class="entity-list" id="entity-list"></div>
    </aside>
    <main class="viewport-wrap">
      <canvas id="cad-canvas"></canvas>
      <div class="props hidden" id="props-panel">
        <div class="props-title">
          <span id="props-heading"></span>
          <button type="button" class="btn" id="btn-close-props">×</button>
        </div>
        <div class="props-grid" id="props-grid"></div>
      </div>
      <div class="empty-banner" id="empty-banner" hidden></div>
    </main>
  </div>
  <footer class="statusbar">
    <div class="status-group">
      <span id="status-coords">X: 0.000  Y: 0.000</span>
      <span id="status-zoom">100%</span>
    </div>
    <div class="status-group">
      <span id="status-hint"></span>
      <span id="status-count"></span>
    </div>
  </footer>
</div>
<script type="application/json" id="dwgio-cad-data">{{PAYLOAD}}</script>
<script>
(() => {
  const data = JSON.parse(document.getElementById('dwgio-cad-data').textContent);
  const canvas = document.getElementById('cad-canvas');
  const ctx = canvas.getContext('2d');
  const sidebar = document.getElementById('sidebar');
  const entityList = document.getElementById('entity-list');
  const layerChips = document.getElementById('layer-chips');
  const typeChips = document.getElementById('type-chips');
  const searchInput = document.getElementById('search-input');
  const propsPanel = document.getElementById('props-panel');
  const propsHeading = document.getElementById('props-heading');
  const propsGrid = document.getElementById('props-grid');
  const emptyBanner = document.getElementById('empty-banner');
  const statusCoords = document.getElementById('status-coords');
  const statusZoom = document.getElementById('status-zoom');
  const statusHint = document.getElementById('status-hint');
  const statusCount = document.getElementById('status-count');
  const docMeta = document.getElementById('doc-meta');
  const selTheme = document.getElementById('sel-theme');
  const selPoint = document.getElementById('sel-point');
  const btnSidebar = document.getElementById('btn-sidebar');
  const btnFit = document.getElementById('btn-fit');
  const btnGrid = document.getElementById('btn-grid');
  const btnCrosshair = document.getElementById('btn-crosshair');
  const btnLang = document.getElementById('btn-lang');
  const btnCloseProps = document.getElementById('btn-close-props');

  const i18n = {
    en: {
      mode: '2D CAD · Model',
      sidebar: 'Entities',
      fit: 'Zoom Extents',
      grid: 'Grid',
      crosshair: 'Crosshair',
      search: 'Search handle or type…',
      all: 'All',
      props: 'Properties',
      empty: 'No drawable 2D entities in model space.',
      hint: 'Drag: Pan · Wheel: Zoom · Click: Select · Double-click: Fit',
      drawn: 'Shown',
      type: 'Type',
      handle: 'Handle',
      color: 'ACI Color',
      layer: 'Layer',
      ltscale: 'LT Scale',
      space: 'Space',
      model: 'Model',
      paper: 'Paper',
      start: 'Start',
      end: 'End',
      length: 'Length',
      center: 'Center',
      radius: 'Radius',
      angles: 'Angles (deg)',
      position: 'Position',
      bylayer: 'BYLAYER',
      byblock: 'BYBLOCK',
      white: 'White/Black',
      themeBlack: 'Black (#000)',
      themeSlate: 'Slate (#212830)',
      themeLight: 'Light (#FFF)',
    },
    ru: {
      mode: '2D CAD · Модель',
      sidebar: 'Объекты',
      fit: 'Показать всё',
      grid: 'Сетка',
      crosshair: 'Перекрестие',
      search: 'Поиск по handle или типу…',
      all: 'Все',
      props: 'Свойства',
      empty: 'В пространстве модели нет поддерживаемой 2D-геометрии.',
      hint: 'Тянуть: панорама · Колесо: масштаб · Клик: выбор · 2×клик: вписать',
      drawn: 'Объектов',
      type: 'Тип',
      handle: 'Handle',
      color: 'Цвет ACI',
      layer: 'Слой',
      ltscale: 'Масштаб линий',
      space: 'Пространство',
      model: 'Модель',
      paper: 'Лист',
      start: 'Начало',
      end: 'Конец',
      length: 'Длина',
      center: 'Центр',
      radius: 'Радиус',
      angles: 'Углы (°)',
      position: 'Координаты',
      bylayer: 'ПО СЛОЮ',
      byblock: 'ПО БЛОКУ',
      white: 'Белый/Чёрный',
      themeBlack: 'Чёрный (#000)',
      themeSlate: 'Графит (#212830)',
      themeLight: 'Светлый (#FFF)',
    }
  };

  let lang = (navigator.language || '').toLowerCase().startsWith('ru') ? 'ru' : 'en';
  let theme = data.theme || 'black';
  let showGrid = true;
  let showCrosshair = true;
  let pointStyle = (() => {
    const pm = typeof data.pdmode === 'number' ? data.pdmode : 0;
    if ((pm & 0x20) !== 0 || (pm & 0x0F) === 3) return 'target';
    if (pm === 1) return 'dot';
    if (pm === 0 || (pm & 0x0F) === 2) return 'target';
    return 'target';
  })();
  let activeType = 'ALL';
  let searchQuery = '';
  let selectedIndex = -1;
  let hoveredIndex = -1;

  // World-to-screen camera: sx = (wx - cam.x) * cam.scale + width / 2, sy = -(wy - cam.y) * cam.scale + height / 2.
  const cam = { x: 0, y: 0, scale: 1 };
  let pointerWorld = null;
  let pointerScreen = null;
  let drag = null;

  const entities = data.entities || [];
  const rawLayers = data.layers || [];
  const layerMap = new Map(rawLayers.map((l) => [l.name, l]));
  const layerNames = rawLayers.length > 0
    ? rawLayers.map((l) => l.name)
    : Array.from(new Set(entities.map((e) => e.layer || '0')));
  const layerVisible = new Map(layerNames.map((name) => {
    const info = layerMap.get(name);
    return [name, info ? info.visible !== false : true];
  }));
  const types = ['ALL', ...Array.from(new Set(entities.map((e) => e.type)))];

  function isEntityVisible(e) {
    const lname = e.layer || '0';
    return layerVisible.has(lname) ? layerVisible.get(lname) : true;
  }

  function t(key) {
    return i18n[lang][key] ?? key;
  }

  function resolveColor(entity) {
    if (entity.isAdaptiveColor || !entity.rgb) {
      return theme === 'light' ? '#000000' : '#ffffff';
    }
    return entity.rgb;
  }

  function applyTheme(next) {
    theme = next;
    document.documentElement.setAttribute('data-theme', theme);
    selTheme.value = theme;
    renderList();
    draw();
    if (selectedIndex >= 0) renderProps(entities[selectedIndex]);
  }

  function applyTexts() {
    document.documentElement.lang = lang;
    document.getElementById('lbl-mode').textContent = t('mode');
    btnSidebar.textContent = t('sidebar');
    btnFit.textContent = t('fit');
    btnGrid.textContent = t('grid');
    btnCrosshair.textContent = t('crosshair');
    searchInput.placeholder = t('search');
    propsHeading.textContent = t('props');
    emptyBanner.textContent = t('empty');
    statusHint.textContent = t('hint');
    btnLang.textContent = lang === 'en' ? 'RU' : 'EN';
    selTheme.options[0].textContent = t('themeBlack');
    selTheme.options[1].textContent = t('themeSlate');
    selTheme.options[2].textContent = t('themeLight');
    docMeta.textContent = `${data.version} · ${data.unit} · ${t('drawn')}: ${entities.length}`;
    statusCount.textContent = `${t('drawn')}: ${entities.length} / ${data.totalEntities}`;
    renderChips();
    renderList();
    if (selectedIndex >= 0) renderProps(entities[selectedIndex]);
  }

  function resizeCanvas() {
    const rect = canvas.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    const w = Math.max(1, Math.floor(rect.width * dpr));
    const h = Math.max(1, Math.floor(rect.height * dpr));
    if (canvas.width !== w || canvas.height !== h) {
      canvas.width = w;
      canvas.height = h;
    }
    draw();
  }

  function fitBounds(bounds = data.bounds) {
    const rect = canvas.getBoundingClientRect();
    const w = Math.max(1, rect.width);
    const h = Math.max(1, rect.height);
    const minX = bounds.minX;
    const minY = bounds.minY;
    const maxX = bounds.maxX;
    const maxY = bounds.maxY;
    let spanX = maxX - minX;
    let spanY = maxY - minY;
    if (!Number.isFinite(spanX) || spanX <= 0) spanX = 10;
    if (!Number.isFinite(spanY) || spanY <= 0) spanY = 10;
    cam.x = (minX + maxX) * 0.5;
    cam.y = (minY + maxY) * 0.5;
    cam.scale = 0.84 * Math.min(w / spanX, h / spanY);
    if (!Number.isFinite(cam.scale) || cam.scale <= 0) cam.scale = 1;
    updateZoomStatus();
    draw();
  }

  function entityBounds(e) {
    const g = e.geom;
    if (e.kind === 'line') {
      return {
        minX: Math.min(g[0], g[3]),
        minY: Math.min(g[1], g[4]),
        maxX: Math.max(g[0], g[3]),
        maxY: Math.max(g[1], g[4]),
      };
    }
    if (e.kind === 'circle' || e.kind === 'arc') {
      const r = Math.max(g[3], 1);
      return { minX: g[0] - r, minY: g[1] - r, maxX: g[0] + r, maxY: g[1] + r };
    }
    if (e.kind === 'polyline') {
      let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
      const n = Math.floor((g.length - 2) / 3);
      for (let i = 0; i < n; i++) {
        minX = Math.min(minX, g[2 + i * 3]);
        minY = Math.min(minY, g[2 + i * 3 + 1]);
        maxX = Math.max(maxX, g[2 + i * 3]);
        maxY = Math.max(maxY, g[2 + i * 3 + 1]);
      }
      return { minX, minY, maxX, maxY };
    }
    if (e.kind === 'ellipse') {
      const rx = Math.hypot(g[3], e.ellipseMinorX);
      const ry = Math.hypot(g[4], e.ellipseMinorY);
      return { minX: g[0] - rx, minY: g[1] - ry, maxX: g[0] + rx, maxY: g[1] + ry };
    }
    if (e.kind === 'solid' || e.kind === 'face3d') {
      return {
        minX: Math.min(g[0], g[3], g[6], g[9]),
        minY: Math.min(g[1], g[4], g[7], g[10]),
        maxX: Math.max(g[0], g[3], g[6], g[9]),
        maxY: Math.max(g[1], g[4], g[7], g[10]),
      };
    }
    return { minX: g[0] - 1, minY: g[1] - 1, maxX: g[0] + 1, maxY: g[1] + 1 };
  }

  function worldToScreen(wx, wy, w, h) {
    return [(wx - cam.x) * cam.scale + w * 0.5, -(wy - cam.y) * cam.scale + h * 0.5];
  }

  function screenToWorld(sx, sy, w, h) {
    return [(sx - w * 0.5) / cam.scale + cam.x, -(sy - h * 0.5) / cam.scale + cam.y];
  }

  function updateZoomStatus() {
    const pct = cam.scale >= 1 ? `${cam.scale.toFixed(2)} px/u` : `${(cam.scale * 100).toFixed(2)}%`;
    statusZoom.textContent = pct;
  }

  function normalizeAngle(rad) {
    const tau = Math.PI * 2;
    let a = rad % tau;
    if (a < 0) a += tau;
    return a;
  }

  function arcSpan(start, end) {
    const s = normalizeAngle(start);
    let sp = normalizeAngle(end) - s;
    if (sp <= 0) sp += Math.PI * 2;
    return [s, sp];
  }

  function drawGridAndUcs(w, h) {
    const styles = getComputedStyle(document.documentElement);
    const minorColor = styles.getPropertyValue('--grid-minor').trim();
    const majorColor = styles.getPropertyValue('--grid-major').trim();
    const ucsText = styles.getPropertyValue('--ucs-text').trim();

    const targetPx = 70;
    const rawStep = targetPx / cam.scale;
    const pow = Math.pow(10, Math.floor(Math.log10(Math.max(rawStep, 1e-12))));
    const norm = rawStep / pow;
    const majorStep = norm < 2 ? pow : norm < 5 ? 2 * pow : 5 * pow;
    const minorStep = majorStep / 5;

    const [leftW, topW] = screenToWorld(0, 0, w, h);
    const [rightW, bottomW] = screenToWorld(w, h, w, h);

    if (minorStep * cam.scale >= 8) {
      ctx.beginPath();
      ctx.strokeStyle = minorColor;
      ctx.lineWidth = 1;
      const startX = Math.floor(leftW / minorStep) * minorStep;
      for (let x = startX; x <= rightW; x += minorStep) {
        const [sx] = worldToScreen(x, 0, w, h);
        ctx.moveTo(Math.round(sx) + 0.5, 0);
        ctx.lineTo(Math.round(sx) + 0.5, h);
      }
      const startY = Math.floor(bottomW / minorStep) * minorStep;
      for (let y = startY; y <= topW; y += minorStep) {
        const [, sy] = worldToScreen(0, y, w, h);
        ctx.moveTo(0, Math.round(sy) + 0.5);
        ctx.lineTo(w, Math.round(sy) + 0.5);
      }
      ctx.stroke();
    }

    ctx.beginPath();
    ctx.strokeStyle = majorColor;
    ctx.lineWidth = 1;
    const startMX = Math.floor(leftW / majorStep) * majorStep;
    for (let x = startMX; x <= rightW; x += majorStep) {
      const [sx] = worldToScreen(x, 0, w, h);
      ctx.moveTo(Math.round(sx) + 0.5, 0);
      ctx.lineTo(Math.round(sx) + 0.5, h);
    }
    const startMY = Math.floor(bottomW / majorStep) * majorStep;
    for (let y = startMY; y <= topW; y += majorStep) {
      const [, sy] = worldToScreen(0, y, w, h);
      ctx.moveTo(0, Math.round(sy) + 0.5);
      ctx.lineTo(w, Math.round(sy) + 0.5);
    }
    ctx.stroke();

    // World origin axes (AutoCAD X red, Y green).
    const [ox, oy] = worldToScreen(0, 0, w, h);
    if (ox >= -50 && ox <= w + 50 && oy >= -50 && oy <= h + 50) {
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.strokeStyle = '#ef4444';
      ctx.moveTo(ox, oy);
      ctx.lineTo(ox + 28, oy);
      ctx.stroke();

      ctx.beginPath();
      ctx.strokeStyle = '#22c55e';
      ctx.moveTo(ox, oy);
      ctx.lineTo(ox, oy - 28);
      ctx.stroke();
    }

    // Corner UCS icon.
    const ux = 26;
    const uy = h - 24;
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.strokeStyle = '#ef4444';
    ctx.moveTo(ux, uy);
    ctx.lineTo(ux + 24, uy);
    ctx.stroke();
    ctx.beginPath();
    ctx.strokeStyle = '#22c55e';
    ctx.moveTo(ux, uy);
    ctx.lineTo(ux, uy - 24);
    ctx.stroke();
    ctx.fillStyle = ucsText;
    ctx.font = '10px ui-monospace, monospace';
    ctx.fillText('X', ux + 27, uy + 3);
    ctx.fillText('Y', ux - 3, uy - 28);
  }

  function drawPoint(sx, sy, color, isHighlight) {
    const r = isHighlight ? 6 : 4;
    ctx.strokeStyle = color;
    ctx.fillStyle = color;
    ctx.lineWidth = isHighlight ? 2 : 1.25;
    if (pointStyle === 'dot') {
      ctx.beginPath();
      ctx.arc(sx, sy, isHighlight ? 3.5 : 2.5, 0, Math.PI * 2);
      ctx.fill();
      return;
    }
    ctx.beginPath();
    ctx.moveTo(sx - r, sy);
    ctx.lineTo(sx + r, sy);
    ctx.moveTo(sx, sy - r);
    ctx.lineTo(sx, sy + r);
    ctx.stroke();
    if (pointStyle === 'target') {
      ctx.beginPath();
      ctx.arc(sx, sy, r * 0.72, 0, Math.PI * 2);
      ctx.stroke();
    }
  }

  function drawEntity(entity, w, h, overrideColor, lineWidth) {
    const g = entity.geom;
    const color = overrideColor || resolveColor(entity);
    ctx.strokeStyle = color;
    ctx.lineWidth = lineWidth;

    if (entity.kind === 'line') {
      const [x1, y1] = worldToScreen(g[0], g[1], w, h);
      const [x2, y2] = worldToScreen(g[3], g[4], w, h);
      ctx.beginPath();
      ctx.moveTo(x1, y1);
      ctx.lineTo(x2, y2);
      ctx.stroke();
    } else if (entity.kind === 'circle') {
      const [cx, cy] = worldToScreen(g[0], g[1], w, h);
      const r = g[3] * cam.scale;
      if (r <= 0 || !Number.isFinite(r)) return;
      ctx.beginPath();
      ctx.arc(cx, cy, r, 0, Math.PI * 2);
      ctx.stroke();
    } else if (entity.kind === 'arc') {
      const [cx, cy] = worldToScreen(g[0], g[1], w, h);
      const r = g[3] * cam.scale;
      if (r <= 0 || !Number.isFinite(r)) return;
      const [start, span] = arcSpan(g[4], g[5]);
      // Canvas Y points down, so world CCW [start, start + span] sweeps anticlockwise from -start to -(start + span).
      ctx.beginPath();
      ctx.arc(cx, cy, r, -start, -(start + span), true);
      ctx.stroke();
    } else if (entity.kind === 'point') {
      const [px, py] = worldToScreen(g[0], g[1], w, h);
      drawPoint(px, py, color, !!overrideColor);
    } else if (entity.kind === 'polyline') {
      const count = Math.floor((g.length - 2) / 3);
      if (count < 2) return;
      const closed = g[0] !== 0;
      const segs = closed ? count : count - 1;
      ctx.beginPath();
      const [sx0, sy0] = worldToScreen(g[2], g[3], w, h);
      ctx.moveTo(sx0, sy0);
      for (let i = 0; i < segs; i++) {
        const next = (i + 1) % count;
        const x1 = g[2 + i * 3], y1 = g[2 + i * 3 + 1], bulge = g[2 + i * 3 + 2];
        const x2 = g[2 + next * 3], y2 = g[2 + next * 3 + 1];
        if (Math.abs(bulge) < 1e-12) {
          const [sx, sy] = worldToScreen(x2, y2, w, h);
          ctx.lineTo(sx, sy);
        } else {
          const dx = x2 - x1, dy = y2 - y1;
          const chord = Math.hypot(dx, dy);
          if (chord <= 1e-12) continue;
          const radius = chord * (1 + bulge * bulge) / (4 * Math.abs(bulge));
          const hOff = chord * (1 - bulge * bulge) / (4 * bulge);
          const cx = (x1 + x2) * 0.5 - hOff * (dy / chord);
          const cy = (y1 + y2) * 0.5 + hOff * (dx / chord);
          const [scx, scy] = worldToScreen(cx, cy, w, h);
          const a1 = Math.atan2(y1 - cy, x1 - cx);
          const a2 = Math.atan2(y2 - cy, x2 - cx);
          ctx.arc(scx, scy, radius * cam.scale, -a1, -a2, bulge > 0);
        }
      }
      ctx.stroke();
    } else if (entity.kind === 'ellipse') {
      const cx = g[0], cy = g[1], mx = g[3], my = g[4];
      const nx = entity.ellipseMinorX, ny = entity.ellipseMinorY;
      const [start, span] = arcSpan(g[7], g[8]);
      const steps = Math.max(16, Math.min(256, Math.ceil(span / (5 * Math.PI / 180))));
      ctx.beginPath();
      for (let i = 0; i <= steps; i++) {
        const a = start + (span * i) / steps;
        const [sx, sy] = worldToScreen(cx + mx * Math.cos(a) + nx * Math.sin(a), cy + my * Math.cos(a) + ny * Math.sin(a), w, h);
        if (i === 0) ctx.moveTo(sx, sy);
        else ctx.lineTo(sx, sy);
      }
      ctx.stroke();
    } else if (entity.kind === 'solid' || entity.kind === 'face3d') {
      const order = entity.kind === 'solid' ? [0, 3, 9, 6] : [0, 3, 6, 9];
      ctx.beginPath();
      for (let i = 0; i < 4; i++) {
        const idx = order[i];
        const [sx, sy] = worldToScreen(g[idx], g[idx + 1], w, h);
        if (i === 0) ctx.moveTo(sx, sy);
        else ctx.lineTo(sx, sy);
      }
      ctx.closePath();
      if (entity.kind === 'solid') {
        ctx.save();
        ctx.globalAlpha = 0.25;
        ctx.fillStyle = color;
        ctx.fill();
        ctx.restore();
      }
      ctx.stroke();
    } else if (entity.kind === 'ray' || entity.kind === 'xline') {
      const len = Math.max(w, h) / cam.scale + Math.hypot(cam.x - g[0], cam.y - g[1]) + 100;
      const dirLen = Math.hypot(g[3], g[4]);
      if (dirLen <= 1e-12) return;
      const ux = g[3] / dirLen, uy = g[4] / dirLen;
      const [sx1, sy1] = entity.kind === 'ray'
        ? worldToScreen(g[0], g[1], w, h)
        : worldToScreen(g[0] - ux * len, g[1] - uy * len, w, h);
      const [sx2, sy2] = worldToScreen(g[0] + ux * len, g[1] + uy * len, w, h);
      ctx.save();
      ctx.setLineDash([6, 4]);
      ctx.beginPath();
      ctx.moveTo(sx1, sy1);
      ctx.lineTo(sx2, sy2);
      ctx.stroke();
      ctx.restore();
    } else if (entity.kind === 'text' || entity.kind === 'mtext') {
      const content = entity.text || '';
      if (!content) return;
      const th = g[3] > 0 ? g[3] : 1;
      const hPx = th * cam.scale;
      if (hPx < 0.7 || !Number.isFinite(hPx)) return;
      const [sx, sy] = worldToScreen(g[0], g[1], w, h);
      const rot = g[4] || 0;
      const lines = content.split('\n');
      ctx.save();
      ctx.translate(sx, sy);
      if (Math.abs(rot) > 1e-6) ctx.rotate(-rot);
      ctx.fillStyle = color;
      ctx.font = `${hPx}px ui-sans-serif, system-ui, sans-serif`;
      const col = entity.textColumn, row = entity.textRow;
      ctx.textAlign = col === 1 ? 'center' : col === 2 ? 'right' : 'left';
      ctx.textBaseline = row === 0 ? 'top' : row === 1 ? 'middle' : row === 2 ? 'bottom' : 'alphabetic';
      const lineStep = hPx * 1.25;
      const firstBaseline = row > 0 ? -(lines.length - 1) * lineStep * row / 2 : 0;
      for (let li = 0; li < lines.length; li++) {
        ctx.fillText(lines[li], 0, firstBaseline + li * lineStep);
      }
      ctx.restore();
    }
  }

  function draw() {
    const dpr = window.devicePixelRatio || 1;
    const w = canvas.width / dpr;
    const h = canvas.height / dpr;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);

    if (showGrid) drawGridAndUcs(w, h);

    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';
    for (let i = 0; i < entities.length; i++) {
      if (i === selectedIndex || i === hoveredIndex) continue;
      if (!isEntityVisible(entities[i])) continue;
      drawEntity(entities[i], w, h, null, 1.35);
    }

    if (hoveredIndex >= 0 && hoveredIndex !== selectedIndex && isEntityVisible(entities[hoveredIndex])) {
      drawEntity(entities[hoveredIndex], w, h, '#38bdf8', 2.4);
    }
    if (selectedIndex >= 0 && isEntityVisible(entities[selectedIndex])) {
      drawEntity(entities[selectedIndex], w, h, '#38bdf8', 3.0);
    }

    if (showCrosshair && pointerScreen) {
      const chColor = getComputedStyle(document.documentElement).getPropertyValue('--crosshair').trim();
      ctx.save();
      ctx.strokeStyle = chColor;
      ctx.lineWidth = 1;
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      ctx.moveTo(Math.round(pointerScreen[0]) + 0.5, 0);
      ctx.lineTo(Math.round(pointerScreen[0]) + 0.5, h);
      ctx.moveTo(0, Math.round(pointerScreen[1]) + 0.5);
      ctx.lineTo(w, Math.round(pointerScreen[1]) + 0.5);
      ctx.stroke();
      ctx.restore();
    }

    emptyBanner.hidden = entities.length > 0;
  }

  function distanceToSegment(px, py, x1, y1, x2, y2) {
    const dx = x2 - x1;
    const dy = y2 - y1;
    const len2 = dx * dx + dy * dy;
    if (len2 === 0) return Math.hypot(px - x1, py - y1);
    const tVal = Math.max(0, Math.min(1, ((px - x1) * dx + (py - y1) * dy) / len2));
    return Math.hypot(px - (x1 + tVal * dx), py - (y1 + tVal * dy));
  }

  function hitTest(wx, wy) {
    const tol = 8 / cam.scale;
    let best = -1;
    let bestDist = tol;
    for (let i = 0; i < entities.length; i++) {
      const e = entities[i];
      if (!isEntityVisible(e)) continue;
      const g = e.geom;
      let d = Infinity;
      if (e.kind === 'line') {
        d = distanceToSegment(wx, wy, g[0], g[1], g[3], g[4]);
      } else if (e.kind === 'circle') {
        d = Math.abs(Math.hypot(wx - g[0], wy - g[1]) - g[3]);
      } else if (e.kind === 'arc') {
        const [start, span] = arcSpan(g[4], g[5]);
        const ang = normalizeAngle(Math.atan2(wy - g[1], wx - g[0]));
        const delta = normalizeAngle(ang - start);
        if (delta <= span) {
          d = Math.abs(Math.hypot(wx - g[0], wy - g[1]) - g[3]);
        } else {
          const x1 = g[0] + g[3] * Math.cos(start);
          const y1 = g[1] + g[3] * Math.sin(start);
          const x2 = g[0] + g[3] * Math.cos(start + span);
          const y2 = g[1] + g[3] * Math.sin(start + span);
          d = Math.min(Math.hypot(wx - x1, wy - y1), Math.hypot(wx - x2, wy - y2));
        }
      } else if (e.kind === 'point') {
        d = Math.hypot(wx - g[0], wy - g[1]);
      } else if (e.kind === 'polyline') {
        const count = Math.floor((g.length - 2) / 3);
        const closed = g[0] !== 0;
        const segs = closed ? count : count - 1;
        for (let k = 0; k < segs; k++) {
          const next = (k + 1) % count;
          d = Math.min(d, distanceToSegment(wx, wy, g[2 + k * 3], g[2 + k * 3 + 1], g[2 + next * 3], g[2 + next * 3 + 1]));
        }
      } else if (e.kind === 'ellipse') {
        const cx = g[0], cy = g[1], mx = g[3], my = g[4];
        const nx = e.ellipseMinorX, ny = e.ellipseMinorY;
        const [start, span] = arcSpan(g[7], g[8]);
        let prevX = cx + mx * Math.cos(start) + nx * Math.sin(start);
        let prevY = cy + my * Math.cos(start) + ny * Math.sin(start);
        for (let s = 1; s <= 32; s++) {
          const a = start + (span * s) / 32;
          const curX = cx + mx * Math.cos(a) + nx * Math.sin(a);
          const curY = cy + my * Math.cos(a) + ny * Math.sin(a);
          d = Math.min(d, distanceToSegment(wx, wy, prevX, prevY, curX, curY));
          prevX = curX;
          prevY = curY;
        }
      } else if (e.kind === 'solid' || e.kind === 'face3d') {
        const order = e.kind === 'solid' ? [0, 3, 9, 6] : [0, 3, 6, 9];
        for (let k = 0; k < 4; k++) {
          const a = order[k], b = order[(k + 1) % 4];
          d = Math.min(d, distanceToSegment(wx, wy, g[a], g[a + 1], g[b], g[b + 1]));
        }
      } else if (e.kind === 'ray' || e.kind === 'xline') {
        const dirLen = Math.hypot(g[3], g[4]);
        if (dirLen > 1e-12) {
          const ux = g[3] / dirLen, uy = g[4] / dirLen;
          const proj = (wx - g[0]) * ux + (wy - g[1]) * uy;
          if (e.kind === 'xline' || proj >= 0) {
            d = Math.hypot(wx - (g[0] + proj * ux), wy - (g[1] + proj * uy));
          } else {
            d = Math.hypot(wx - g[0], wy - g[1]);
          }
        }
      } else if (e.kind === 'text' || e.kind === 'mtext') {
        const th = Math.max(g[3] || 1, 0.1);
        d = Math.hypot(wx - g[0], wy - g[1]) <= th * 1.5 ? 0 : Math.hypot(wx - g[0], wy - g[1]);
      }
      if (d <= bestDist) {
        bestDist = d;
        best = i;
      }
    }
    return best;
  }

  function fmt(n) {
    return Number.isFinite(n) ? Number(n.toFixed(4)).toString() : '—';
  }

  function colorLabel(e) {
    if (e.trueColorRgb) return `RGB ${e.trueColorRgb}`;
    if (e.colorIndex === 256) return `256 (${t('bylayer')})`;
    if (e.colorIndex === 0) return `0 (${t('byblock')})`;
    if (e.colorIndex === 7) return `7 (${t('white')})`;
    return `${e.colorIndex} (${e.rgb || ''})`;
  }

  function renderProps(e) {
    if (!e) {
      propsPanel.classList.add('hidden');
      return;
    }
    propsPanel.classList.remove('hidden');
    const rows = [
      [t('type'), e.type],
      [t('handle'), e.handle],
      [t('layer'), e.layer || '0'],
      [t('color'), colorLabel(e)],
      [t('ltscale'), fmt(e.lineTypeScale)],
      [t('space'), e.modelSpace ? t('model') : t('paper')],
    ];
    const g = e.geom;
    if (e.kind === 'line') {
      const len = Math.hypot(g[3] - g[0], g[4] - g[1], g[5] - g[2]);
      rows.push([t('start'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push([t('end'), `(${fmt(g[3])}, ${fmt(g[4])}, ${fmt(g[5])})`]);
      rows.push([t('length'), fmt(len)]);
    } else if (e.kind === 'circle') {
      rows.push([t('center'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push([t('radius'), fmt(g[3])]);
    } else if (e.kind === 'arc') {
      const d1 = (g[4] * 180) / Math.PI;
      const d2 = (g[5] * 180) / Math.PI;
      rows.push([t('center'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push([t('radius'), fmt(g[3])]);
      rows.push([t('angles'), `${fmt(d1)}° .. ${fmt(d2)}°`]);
    } else if (e.kind === 'point') {
      rows.push([t('position'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
    } else if (e.kind === 'polyline') {
      const count = Math.floor((g.length - 2) / 3);
      rows.push(['Vertices', String(count)]);
      rows.push(['Closed', g[0] !== 0 ? 'Yes' : 'No']);
      rows.push(['Elevation', fmt(g[1])]);
    } else if (e.kind === 'ellipse') {
      rows.push([t('center'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push(['Major Axis', `(${fmt(g[3])}, ${fmt(g[4])}, ${fmt(g[5])})`]);
      rows.push(['Ratio', fmt(g[6])]);
    } else if (e.kind === 'solid' || e.kind === 'face3d') {
      rows.push(['P1', `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push(['P2', `(${fmt(g[3])}, ${fmt(g[4])}, ${fmt(g[5])})`]);
      rows.push(['P3', `(${fmt(g[6])}, ${fmt(g[7])}, ${fmt(g[8])})`]);
      rows.push(['P4', `(${fmt(g[9])}, ${fmt(g[10])}, ${fmt(g[11])})`]);
    } else if (e.kind === 'ray' || e.kind === 'xline') {
      rows.push([t('position'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push(['Direction', `(${fmt(g[3])}, ${fmt(g[4])}, ${fmt(g[5])})`]);
    } else if (e.kind === 'text' || e.kind === 'mtext') {
      rows.push([t('position'), `(${fmt(g[0])}, ${fmt(g[1])}, ${fmt(g[2])})`]);
      rows.push(['Height', fmt(g[3])]);
      rows.push(['Rotation', `${fmt((g[4] || 0) * 180 / Math.PI)}°`]);
      if (e.text) rows.push(['Text', e.text]);
    }

    propsGrid.innerHTML = '';
    for (const [k, v] of rows) {
      const ke = document.createElement('div');
      ke.className = 'props-key';
      ke.textContent = k;
      const ve = document.createElement('div');
      ve.className = 'props-val';
      ve.textContent = v;
      propsGrid.append(ke, ve);
    }
  }

  function selectEntity(idx) {
    selectedIndex = idx;
    renderProps(idx >= 0 ? entities[idx] : null);
    renderList();
    draw();
  }

  function renderLayerChips() {
    layerChips.innerHTML = '';
    if (layerNames.length === 0) {
      layerChips.style.display = 'none';
      return;
    }
    layerChips.style.display = 'flex';
    for (const lname of layerNames) {
      const info = layerMap.get(lname);
      const vis = layerVisible.get(lname) !== false;
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'layer-chip' + (vis ? '' : ' hidden-layer');
      const sw = document.createElement('span');
      sw.className = 'swatch';
      sw.style.background = info ? resolveColor(info) : (theme === 'light' ? '#000000' : '#ffffff');
      const txt = document.createElement('span');
      txt.textContent = lname;
      btn.append(sw, txt);
      btn.addEventListener('click', () => {
        layerVisible.set(lname, !vis);
        renderLayerChips();
        renderList();
        draw();
      });
      layerChips.append(btn);
    }
  }

  function renderChips() {
    renderLayerChips();
    typeChips.innerHTML = '';
    for (const type of types) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'chip' + (activeType === type ? ' active' : '');
      const count = type === 'ALL' ? entities.length : entities.filter((e) => e.type === type).length;
      btn.textContent = `${type === 'ALL' ? t('all') : type} (${count})`;
      btn.addEventListener('click', () => {
        activeType = type;
        renderChips();
        renderList();
      });
      typeChips.append(btn);
    }
  }

  function renderList() {
    const q = searchQuery.trim().toLowerCase();
    entityList.innerHTML = '';
    const frag = document.createDocumentFragment();
    for (let i = 0; i < entities.length; i++) {
      const e = entities[i];
      if (!isEntityVisible(e)) continue;
      if (activeType !== 'ALL' && e.type !== activeType) continue;
      if (q && !e.type.toLowerCase().includes(q) && !e.handle.toLowerCase().includes(q) && !(e.layer || '').toLowerCase().includes(q) && !(e.text || '').toLowerCase().includes(q)) continue;
      const row = document.createElement('div');
      row.className = 'entity-row' + (i === selectedIndex ? ' selected' : '');
      const swatch = document.createElement('span');
      swatch.className = 'swatch';
      swatch.style.background = resolveColor(e);
      const label = document.createElement('span');
      label.textContent = e.type;
      const handle = document.createElement('span');
      handle.className = 'entity-handle';
      handle.textContent = `#${e.handle}`;
      row.append(swatch, label, handle);
      row.addEventListener('click', () => selectEntity(i));
      row.addEventListener('dblclick', () => {
        selectEntity(i);
        fitBounds(entityBounds(e));
      });
      frag.append(row);
    }
    entityList.append(frag);
  }

  canvas.addEventListener('pointerdown', (ev) => {
    if (ev.button !== 0 && ev.button !== 1 && ev.button !== 2) return;
    canvas.setPointerCapture(ev.pointerId);
    drag = {
      id: ev.pointerId,
      startX: ev.clientX,
      startY: ev.clientY,
      camX: cam.x,
      camY: cam.y,
      moved: false,
      button: ev.button,
    };
  });

  canvas.addEventListener('pointermove', (ev) => {
    const rect = canvas.getBoundingClientRect();
    const sx = ev.clientX - rect.left;
    const sy = ev.clientY - rect.top;
    pointerScreen = [sx, sy];
    const [wx, wy] = screenToWorld(sx, sy, rect.width, rect.height);
    pointerWorld = [wx, wy];
    statusCoords.textContent = `X: ${wx.toFixed(3)}  Y: ${wy.toFixed(3)}`;

    if (drag && drag.id === ev.pointerId) {
      const dx = ev.clientX - drag.startX;
      const dy = ev.clientY - drag.startY;
      if (Math.hypot(dx, dy) > 3) drag.moved = true;
      if (drag.moved) {
        cam.x = drag.camX - dx / cam.scale;
        cam.y = drag.camY + dy / cam.scale;
        draw();
        return;
      }
    }

    const nextHover = hitTest(wx, wy);
    if (nextHover !== hoveredIndex) {
      hoveredIndex = nextHover;
    }
    draw();
  });

  canvas.addEventListener('pointerup', (ev) => {
    if (!drag || drag.id !== ev.pointerId) return;
    const wasClick = !drag.moved && drag.button === 0;
    drag = null;
    if (wasClick) {
      const rect = canvas.getBoundingClientRect();
      const [wx, wy] = screenToWorld(ev.clientX - rect.left, ev.clientY - rect.top, rect.width, rect.height);
      selectEntity(hitTest(wx, wy));
    }
  });

  canvas.addEventListener('pointerleave', () => {
    pointerScreen = null;
    hoveredIndex = -1;
    draw();
  });

  canvas.addEventListener('dblclick', () => fitBounds());
  canvas.addEventListener('contextmenu', (ev) => ev.preventDefault());

  canvas.addEventListener('wheel', (ev) => {
    ev.preventDefault();
    const rect = canvas.getBoundingClientRect();
    const sx = ev.clientX - rect.left;
    const sy = ev.clientY - rect.top;
    const [wxBefore, wyBefore] = screenToWorld(sx, sy, rect.width, rect.height);
    const factor = Math.exp(-ev.deltaY * 0.0012);
    const nextScale = Math.max(1e-6, Math.min(1e6, cam.scale * factor));
    cam.scale = nextScale;
    const [wxAfter, wyAfter] = screenToWorld(sx, sy, rect.width, rect.height);
    cam.x += wxBefore - wxAfter;
    cam.y += wyBefore - wyAfter;
    updateZoomStatus();
    draw();
  }, { passive: false });

  window.addEventListener('keydown', (ev) => {
    if (document.activeElement === searchInput) {
      if (ev.key === 'Escape') searchInput.blur();
      return;
    }
    if (ev.key === 'Escape') selectEntity(-1);
    else if (ev.key === 'Home' || ev.key === 'f' || ev.key === 'F') fitBounds();
  });

  btnSidebar.addEventListener('click', () => {
    sidebar.classList.toggle('collapsed');
    resizeCanvas();
  });
  btnFit.addEventListener('click', () => fitBounds());
  btnGrid.addEventListener('click', () => {
    showGrid = !showGrid;
    btnGrid.classList.toggle('active', showGrid);
    draw();
  });
  btnCrosshair.addEventListener('click', () => {
    showCrosshair = !showCrosshair;
    btnCrosshair.classList.toggle('active', showCrosshair);
    draw();
  });
  selPoint.addEventListener('change', () => {
    pointStyle = selPoint.value;
    draw();
  });
  selTheme.addEventListener('change', () => applyTheme(selTheme.value));
  btnLang.addEventListener('click', () => {
    lang = lang === 'en' ? 'ru' : 'en';
    applyTexts();
  });
  btnCloseProps.addEventListener('click', () => selectEntity(-1));
  searchInput.addEventListener('input', () => {
    searchQuery = searchInput.value;
    renderList();
  });

  new ResizeObserver(resizeCanvas).observe(canvas);
  selPoint.value = pointStyle;
  applyTexts();
  applyTheme(theme);
  requestAnimationFrame(() => {
    resizeCanvas();
    fitBounds();
  });
})();
</script>
</body>
</html>
""";
}
