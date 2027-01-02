<p align="center">
  <img src="docs/images/dwgio-banner.png" alt="DwgIO" width="640">
</p>

[![NuGet downloads for all DwgIO packages](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fraw.githubusercontent.com%2FIOExtend%2F.github%2Fnuget-stats%2Fdownloads.json&query=%24.totals.DwgIO&label=NuGet%20downloads&style=flat-square&color=38BDF8&logo=nuget)](https://github.com/IOExtend/.github/blob/nuget-stats/README.md#dwgio)

DwgIO is a .NET library and command line tool that reads Autodesk AutoCAD drawings (`.dwg`) directly from disk, without AutoCAD or the AutoCAD API, and exports their metadata and contents to JSON.

## What it does

- Detects the DWG version of a file, from AC1012 (R13) to AC1032 (R2018).
- Opens the flat section-locator containers of R13, R14 and R2000, and the paged, compressed containers of AutoCAD 2004 and later drawings, with optional checksum verification. Damaged bytes of AutoCAD 2007 drawings are repaired where the error correction in the file allows it.
- Reads named sections (`AcDb:Header`, `AcDb:AcDbObjects`, ...) as decompressed bytes.
- Parses drawing metadata: summary information with custom properties and dates, application information, file dependencies and the embedded thumbnail preview.
- Lists drawing objects through the handle map, resolves class-defined type names and decodes supported entity geometry, text, block references, and hatch boundaries and patterns.
- Lists layers, linetypes, text styles and block definitions, and gives the layer, linetype, owner and space (model, paper or block definition) of each entity.
- Writes a JSON export of the metadata, the section catalog, layers, blocks and the decoded entities, including known per-entity lineweights and inheritance values.
- Converts a drawing into a neutral [IOScene](https://www.nuget.org/packages/IOScene) scene document (`DwgIO.Scene.Adapter` package): geometry in metres, ACI and supported true colours, entity handles as source IDs.
- Exports the scene to Wavefront OBJ (with an MTL colour library) and binary glTF (GLB) through the CLI.
- Draws supported model-space geometry and text to SVG (`dwgio svg`) in the top view, honoring hidden 3DFACE edges.
- Writes a standalone interactive [IOViewer](https://github.com/IOExtend/IOViewer) HTML file. Use `--mode 2d` for the AutoCAD-style top view, including named paper-space sheets and clipped viewports. HTML previews omit entities marked invisible in the drawing.

## Install

Install the command line tool:

```sh
dotnet tool install --global DwgIO.Cli
```

and add the libraries to a .NET project:

```sh
dotnet add package DwgIO
dotnet add package DwgIO.Scene
```

The libraries target .NET 8 and .NET 10 and support Windows, Linux and macOS without third-party native dependencies. The DWG reader is managed; the scene adapter uses operating-system file IDs to identify case aliases of external references. When a filesystem does not supply an ID, the adapter keeps the literal path. Tests run on Windows, Linux and macOS.

## Command line

Print the version, metadata, object and entity summary and section table of a drawing:

```sh
dwgio inspect drawing.dwg
dwgio inspect drawing.dwg --header-only
```

When the drawing header is available, `inspect` reports insertion units, stored model-space
extents (not a new geometry measurement) and the current layer: its name and handle, `unresolved` when
no layer has that handle, or `not set` when the drawing stores no reference.

The library exposes common header variables as properties of `DwgDocument.HeaderVariables` and all
decoded ones by name in `HeaderVariables.Variables` (`Variables["$LATITUDE"]`); the JSON export writes
both, the latter as `headerVariables.variables`.

Export metadata, the section catalog and the decoded entities to JSON:

```sh
dwgio drawing.dwg drawing.json
```

Export decoded model-space LINE, POINT, CIRCLE, ARC, LWPOLYLINE, plain 2D/3D POLYLINE, SPLINE, ELLIPSE, RAY, XLINE, 3DFACE, SOLID, TRACE, TEXT and plain MTEXT entities to ASCII DXF
(AutoCAD 2007 format, UTF-8):

```sh
dwgio dxf drawing.dwg drawing.dxf
```

Convert the whole decoded drawing to ASCII DXF (AutoCAD 2007, UTF-8), including tables, blocks, layouts and every decoded entity type:

```sh
dwgio convert drawing.dwg drawing.dxf
```

`dwgio convert` calls `DwgDxfExporter.WriteDrawing`. It prints the number of written entities. Standard error lists the reader's diagnostics and the skipped entities by type and reason; neither makes the command fail. When no object of the drawing can be read, the command ends with exit code 4 and leaves an existing target file as it was.
For Autodesk Navisworks Manage 2027 only, append `--navisworks-compatible` to escape supplementary Unicode characters.
Other readers may show the escapes literally, so ordinary UTF-8 is the default.
The library method `DwgDxfExporter.WriteDrawing` writes the whole decoded drawing, with tables, blocks, layouts
and all decoded entity types; see [Full DXF export](docs/public-api.md#full-dxf-export-dwgiodxf).

`dwgio dxf` is a partial export, not a full DWG-to-DXF conversion. Source coordinates and circular
entity planes are kept, along with supported insertion units, layer names, colours, visibility
and explicit decoded layer lineweights (for example 0.50 mm). Layers with the default or an
inherited lineweight use the DXF default. Decoded per-entity lineweights preserve explicit values
and the standard inheritance settings.
Both DXF exports preserve BYBLOCK and explicit entity opacity, translating DWG ENC method 3 to DXF group 440's
explicit-alpha encoding. BYLAYER omits group 440; JSON keeps the original DWG word.
A finite non-zero model-space insertion base (`$INSBASE`) is kept in the DXF header
without translating the entities; paper-space insertion data is not exported.
The model-space UCS origin and orthonormal X and Y axes are written together with the default
elevation along the UCS normal. An incomplete or invalid frame is omitted. This preserves header
settings for new input, not named UCS records or viewport overrides, and does not move existing geometry.
A finite, ordered model-space grid rectangle (`$LIMMIN`, `$LIMMAX`) and its limits-checking setting
(`$LIMCHECK`) are preserved. They do not clip existing entities; invalid limits and paper-space limits are omitted.
Valid linear and angular display formats and precisions are retained, as is the current layer
when its non-default name resolves to an exported, thawed layer. These settings do not change
entity coordinates, DXF angles or insertion units.
The partial export also preserves the drawing’s user variables (`$USERI1` through `$USERI5` and
`$USERR1` through `$USERR5`) without unit conversion. Missing slots and non-finite real values are omitted.
Decoded spline and mesh editing settings (`$SPLFRAME`, `$SPLINETYPE`, `$SPLINESEGS`, `$SURFTYPE`,
`$SURFU`, `$SURFV`, `$SURFTAB1` and `$SURFTAB2`) are retained in HEADER. They do not refit existing
curves or add mesh geometry to the partial export.
LINE and POINT retain their world coordinates, signed thickness and extrusion direction
in the DXF export. The 3D scene sweeps nonzero LINE thickness into a surface and POINT thickness
into a segment, including block transforms; wireframe paper-space views project the swept edges.
Each swept LINE or POINT also keeps its centreline or anchor as a second scene geometry on the same element,
so a top view of a default-extrusion LINE or POINT still shows it; paper-space views draw a swept POINT's mark
where its segment does not show, such as a view along the extrusion or an anchor on the window edge with the
sweep leading outside.
A LINE sweep whose rounded corners cannot be triangulated with the source winding is drawn as its
outline and reported by the `line-point-sweep-outline` diagnostic.
When a sweep along the LINE would lose a join after rounding, the scene keeps the base edge and attaches the extension to its endpoint.
The model-space SVG preview still shows the centerline or point.
A non-finite thickness is omitted. An unusable (zero or non-finite) extrusion omits both
the thickness and the extrusion, while the coordinates are still written.
ARC and CIRCLE also keep their finite signed thickness in DXF and native JSON; SVG and
scene previews still show the base curve rather than an extruded surface.
Exact full-turn arcs are written as circles. Near-full arcs with DXF end angles close enough
for readers to treat as coincident are written as two arcs. Short arcs whose DXF angles round
to the same value are skipped and counted as invalid.
Near the arbitrary-axis cutoff, a circular extrusion may be adjusted slightly so different readers use the same local axes.
The centre is then re-expressed in those axes, so arcs stay joined to adjoining geometry apart from a tilt of
about 1e-14 radians and double-precision rounding of the coordinates.
An entity is counted as invalid if estimated centre or arc endpoint movement (including a roundoff
budget) exceeds one millionth of its radius. For partial arcs there is an additional endpoint
limit relative to their chord: one millionth for sweeps up to 180°, one percent for larger sweeps.
These limits apply only when the extrusion needs adjustment.
Handles are generated for the new file. Blocks, paper space, custom linetypes, colour-book
references and other geometry are not reconstructed. The CLI reports how many entities it skipped.
LWPOLYLINE export preserves the original plane, elevation, vertices, closure, bulges, constant width,
complete vertex width pairs and signed thickness.
Near the DXF arbitrary-axis cutoff, the extrusion can be adjusted slightly to preserve the local axes across readers.
A polyline is skipped and counted as invalid if its vertices would move too far relative to an adjoining segment or overflow in world coordinates, or if its constant or vertex width is negative or non-finite, its thickness is non-finite, or its width pairs do not match its vertex count.
3D POLYLINE keeps decoded XYZ vertices in world coordinates and the closed flag; curve-fit and spline-fit 3D polylines are skipped and reported as unsupported. Plain legacy 2D POLYLINE preserves its OCS vertices, bulges, elevation, extrusion, signed thickness, default and vertex widths, closure and continuous-linetype flag, when its stored vertex/SEQEND sequence is complete. Fitted or unverified legacy sequences remain unsupported. LWPOLYLINE preserves its continuous-linetype flag; vertex IDs are not exported.
Open and closed nonperiodic, clamped control-point SPLINE curves keep their original degree, knots, world-coordinate
control points, closure flag and rational weights rather than their preview samples. Closed curves require coincident
first and last control positions; mismatching endpoints are not repaired. Fit-point and periodic splines remain
unsupported; invalid or non-clamped control-point definitions are skipped.
ELLIPSE keeps the world-coordinate centre, major axis and plane, along with the axis ratio
and the start/end parameters in radians. The extrusion is written as a unit direction. Full ellipses use the standard DXF parameter range.
Near-full arcs with nearly coincident parameters are split into two elliptical arcs; a tiny
positive sweep of at most 1e-8 radians is counted as invalid rather than silently discarded by readers.
RAY and XLINE keep their world-coordinate anchors and unit directions as unbounded DXF
entities; they are not clipped to line segments. A missing or unusable direction is counted as invalid.
3DFACE preserves the stored corner order, including the repeated final corner for triangles,
and the invisible-edge flags in world coordinates.
TEXT keeps its stored insertion, alignment and orientation, and uses the DXF Standard text style.
The extrusion is normalized; text with unsafe world placement, including a thickness-displaced anchor,
a height or width factor whose glyph outline would overflow next to the anchor, or an ambiguous OCS basis
is counted as invalid.
Carets are escaped, tabs are written as `^I`, and recognized DWG Unicode escapes are written as UTF-8,
so the text reads back unchanged; text whose characters include line breaks or other
control characters is counted as invalid, as is text in which an escape would form a `%%` code or another
escape that the source does not contain. Text longer than 2,049 bytes after encoding is skipped, not truncated.
ALIGNED and FIT text needs a measurable span between its anchors in both object and world coordinates.
The exporter also checks the fitted scale and outline reach, including slant, for overflow.
MTEXT exports plain paragraph strings, including `\P` line breaks, escaped literal backslashes
(`\\`), escaped braces (`\{` and `\}`), nonbreaking spaces (`\~`), and underline or overline
commands (`\L`/`\l` and `\O`/`\o`), indexed colour commands
(`\Cvalue;`, one to three ASCII digits, 0–256), and true-colour commands
(`\cvalue;`, one to eight ASCII digits, 0–16777215), splitting long text into
250-character DXF chunks without splitting supplementary Unicode characters. It keeps
its world-coordinate insertion, baseline, normal, character height, reference width, attachment and
valid stored direction (1, 3 or 5) and line-spacing style (1 or 2) settings.
Other rich formatting (including the newer strike-through codes), fields, other control tokens and undocumented layout codes
are skipped and reported as unsupported rather than truncated; unsafe placement is counted as invalid.
Supported indexed, RGB and drawing-window MTEXT background fills are preserved in DXF. When present, the raw
background transparency is written as group 441; viewers may ignore it. Text frames are not
reconstructed. Both text types use the Standard style; original fonts,
MTEXT columns and block attributes are not reconstructed.
Finite positive global and current-entity linetype scales (`$LTSCALE`, `$CELTSCALE`) and default text height
(`$TEXTSIZE`) are retained, along with a built-in current linetype (`$CELTYPE`) when unambiguously identified.
Current indexed colour (`$CECOLOR`, including BYBLOCK and BYLAYER) and standard lineweight
(`$CELWEIGHT`, including DEFAULT, BYBLOCK and BYLAYER) are retained. A true-colour current
setting is omitted rather than substituting its fallback index.
The lineweight display switch (`$LWDISPLAY`) and the end cap and join styles for new objects
(`$ENDCAPS`, `$JOINSTYLE`) are preserved independently of the current lineweight.
Individual entities keep BYBLOCK and CONTINUOUS overrides rather than reverting to BYLAYER.
Existing entity heights and scales are unchanged, and custom linetypes are not reconstructed.
The finite non-zero signed drawing thickness (`$THICKNESS`) and positive default polyline width
(`$PLINEWID`) are also retained without applying them to existing entities.
The angle base (`$ANGBASE`) is converted from radians to degrees when the result is finite.
It sets the zero direction for angle input without rotating existing geometry.
The angular direction, mirrored-text and default continuous polyline linetype settings
(`$ANGDIR`, `$MIRRTEXT`, `$PLINEGEN`) retain their explicit on/off values, without changing existing entities.
The stored orthogonal input, fill, quick-text and paper-space linetype-scaling flags
(`$ORTHOMODE`, `$FILLMODE`, `$QTEXTMODE`, `$PSLTSCALE`) are retained as DXF header settings only;
geometry, preview rendering and per-layout scaling are unchanged.
Finite positive trace width and sketch increment (`$TRACEWID`, `$SKETCHINC`) and finite nonnegative
fillet/chamfer lengths (`$FILLETRAD`, `$CHAMFERA`, `$CHAMFERB`, `$CHAMFERC`) are preserved as
editing defaults, including zero fillet/chamfer distances. No existing entity is changed; the chamfer angle is not exported.
SOLID and TRACE keep their original object-coordinate corners, elevation, extrusion direction,
and signed thickness. The extrusion is written as a unit direction. Near the arbitrary OCS axis cutoff,
the direction moves by about 1e-14 and the corners are re-expressed to preserve their world positions.
If the re-expressed corners are unsafe, the exporter keeps the stored corners only if a DXF reader can
safely reconstruct their world coordinates with the adjusted direction. An entity without a stable direction
or safely representable world corners is skipped and counted as invalid.

Write the decompressed bytes of one named section:

```sh
dwgio extract drawing.dwg AcDb:Header header.bin
```

Save the embedded thumbnail preview. Without an extension, `.png`, `.wmf` or `.bmp` is added to match the image; a mismatching extension is reported on standard error, and a drawing without a thumbnail exits with code 5:

```sh
dwgio preview drawing.dwg thumbnail
```

Export a neutral IOScene scene document (geometry in metres, supported entity colours and source handles). Use
`--unit mm|cm|m|ft|in` to set the drawing unit. With `--unit auto`, a supported `$INSUNITS` provides the unit.
The default and the fallback for missing or unsupported drawing units are both metres.
Resolved scene colours carry explicit entity opacity. BYBLOCK opacity follows the enclosing INSERT independently
of colour, including nested blocks. Layer opacity is not decoded. Entities without a resolved colour remain uncoloured.

```sh
dwgio scene drawing.dwg drawing.scene.json --unit mm
```

The plain export command writes OBJ, GLB and HTML by output extension and accepts the same `--unit` values.
OBJ and GLB contain model space only; use HTML to view paper-space sheets and their viewports:

```sh
dwgio drawing.dwg drawing.obj --unit mm   # Wavefront OBJ + drawing.mtl with materials
dwgio drawing.dwg drawing.glb --unit mm   # binary glTF for viewers and web scenes
```

Draw model space to SVG (X to the right, Y up, supported entity colours; `--scale` sets pixels per drawing unit).
Explicit entity opacity applies to both fill and stroke. BYBLOCK attributes inherit explicit opacity from their owning INSERT.
Layer transparency is not decoded; unresolved opacity stays opaque. Transparent geometry still contributes to the viewBox.
Characters that XML 1.0 cannot represent are replaced with U+FFFD in the SVG, with a warning for each affected label.
TEXT and ATTRIB labels keep their stored oblique angle as a shear about the anchor before the text plane is projected.
Usable positive width factors scale the glyph baseline before that shear, except in two-point Aligned/Fit modes.
The SVG viewport uses estimated text bounds, not font metrics; unusually wide symbols or ligatures
may extend beyond the viewport, depending on the renderer and its selected font.
MTEXT, HTML export and scene output do not apply oblique text shear.
Model-space SVG applies valid exact line-spacing factors to explicit horizontal MTEXT
line breaks (nominal baseline distance = text height × 5/3 × factor), including blank rows
and vertical attachment when framing. Font substitution, wrapping, vertical text flow and
variable-height AtLeast layout remain approximate; HTML and scene spacing are unchanged.
RAY and XLINE are clipped to the SVG viewport without enlarging the extents of finite geometry.
When the drawing contains only construction lines, their anchors frame the view:

```sh
dwgio svg drawing.dwg drawing.svg --scale 2
```

Open the drawing in the standalone 3D viewer, or choose the AutoCAD-style top view with `--mode 2d`. Use `--mode auto` to start in 2D when the drawing has paper sheets or flat linework. Paper-space viewports project and clip model-space points, linework, solid hatch fills and planar SOLID/TRACE fills. Simple closed LWPOLYLINE and legacy POLYLINE_2D masks parallel to the paper plane support straight and bulged segments, including concave outlines. Bulges follow the visible tessellated border, with a limit of 128 mask vertices after sampling. Circles and full ellipses parallel to the sheet use the same 64-segment approximation as their visible outlines. Text is filtered by its anchor, not clipped glyph by glyph. Other mask shapes use the rectangular window and emit an `unsupported-viewport-clip` diagnostic:

```sh
dwgio drawing.dwg drawing.html
dwgio drawing.dwg drawing-slate.html --mode 2d --bg slate
dwgio drawing.dwg drawing-3d.html --mode 3d
```

List the decoded entities, one line each, optionally filtered by type and as JSON. TEXT, MTEXT,
ATTRIB and ATTDEF entries carry `text`, `plainText` when it differs, and `attrib` for attributes:

```sh
dwgio entities drawing.dwg --type LINE,CIRCLE
dwgio entities drawing.dwg --json
```

The JSON export also writes to standard output when the target is `-`:

```sh
dwgio drawing.dwg - | jq .summaryInfo
```

The JSON writer emits the layer and block tables and entity data incrementally, including on standard output.
Each INSERT and MINSERT entry names its `block`, holds its placement and array layout in `insert` and
lists its `attributes` with tags and values; see [Public API](docs/public-api.md).
A SPLINE carries its stored definition in `spline`: degree and flags with either knots, control points and weights,
or fit points, their tolerance and end tangents. The `geometry` of a fit-point spline is the fit points; the curve
through them is not rebuilt.
2D polyline geometry is stored in object coordinates: native JSON includes `polylineExtrusion`
for a finite non-default plane and `polylineThickness` for finite nonzero signed thickness.
LWPOLYLINE also includes finite nonzero `polylineConstantWidth` and complete finite
`polylineVertexWidths` pairs (start/end, in vertex order). Legacy POLYLINE_2D includes stored
`polylineDefaultWidths` and stored vertex-width pairs when width data is nonzero; a zero pair
is retained within a nonzero array. Legacy widths describe stored values, not a thickened
mesh. Legacy 2D polyline JSON also includes the raw header flags (`polyline2dFlags`) when
flags other than closure are set, nonzero stored curve type (`polyline2dCurveType`) and complete
vertex-role arrays (`polyline2dVertexFlags`) when any role is nonzero, in assembled vertex order.
For R2010 and later, `polyline2dVertexIds` retains signed identifiers in verified child order,
including zero entries. Incomplete, unverified and all-zero arrays are omitted.
The array is also omitted when two sequences with valid terminators claim the same ownerless vertex.
A competing list with missing, repeated, or foreign vertices, or one that omits a stored vertex backlink, does not count.
A vertex or `SEQEND` in the reserved entity mode 3 is not ownership evidence: a sequence naming one has no array and does not compete.
These are stored flags, not a reconstruction
of curve-fit or spline-fit geometry. Polyface and polygon meshes have their stored vertices and faces
in `polyfaceMesh` and `polygonMesh`. DXF exports plain legacy 2D polylines with complete stored sequences; fitted or unverified sequences remain unsupported.
The decoded drawing is still held in memory during export.

`dwgio --version` prints the package version, `dwgio --help` the usage. Errors go to standard error.
For R13-R2000 drawings, commands that open the drawing also write its diagnostics to standard error as warnings.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | The command succeeded. |
| 1 | The command line is wrong. |
| 2 | The input file does not exist. |
| 3 | The DWG version is not recognised. |
| 4 | The file could not be parsed, no object of it could be read (`convert`), or an unexpected error occurred. |
| 5 | The drawing has no thumbnail preview (`preview`). |

## Library

Open a drawing (from a path or from a stream — a network handle, an archive entry, an already-open file; `Open(Stream)` gives the same results as `Open(path)`; set `ReadSectionMap = false` to inspect only the shared file header), list its sections and read one of them:

```csharp
using System;
using DwgIO;

var doc = DwgDocument.Open("drawing.dwg");

Console.WriteLine($"{doc.Version.Release} ({doc.Version.Magic})");

// or from a stream:
// var doc = DwgDocument.Open(httpResponse.Content.ReadAsStream(), "remote.dwg");

foreach (var section in doc.Sections)
{
    Console.WriteLine($"{section.Name,-24} {section.Size,12} bytes  pages={section.PageCount}");
}

byte[] header = doc.ReadSection("AcDb:Header");

foreach (var entity in doc.Entities)
{
    Console.WriteLine(entity);
}
```

`Open` reads only the pages it needs. `ReadSection` reads further pages from the same file or stream later, so keep a
seekable stream open, and the file in place and unchanged, until the last call. The caller always owns the stream.
A stream that cannot seek, such as a network response, is buffered in memory, and so is the input of `OpenAsync`. For
metadata only, set `ReadObjects = false` to skip object inventory. R13 to R2000 catalog discovery still probes
mapped record headers, and with `VerifyChecksums` it reads candidate records within a bounded checksum budget and
reports a record that the budget does not let it check.

`DwgDocument.Open` throws `FileNotFoundException` for a missing file, `DwgUnsupportedVersionException` for a version that is not recognised, and `DwgException` for a damaged or truncated file. The library writes nothing to the console: parts of a drawing that could not be decoded are listed in `DwgDocument.Diagnostics`. `DwgReaderOptions` selects what is read and turns on checksum verification (`VerifyChecksums`).

The JSON export is `DwgJsonExporter` in the `DwgIO.Json` namespace. See [Getting started](docs/getting-started.md) and [Public API](docs/public-api.md) for the supported types.

`DwgSceneReader` converts a drawing into an `IOScene.SceneDocument`, the neutral model shared with RvtIO and NwcIO.
Install `DwgIO.Scene.Adapter` for conversion or `DwgIO.Scene` for conversion and the existing export APIs.

```csharp
using DwgIO.Scene;

var scene = DwgSceneReader.Read("drawing.dwg", new DwgSceneOptions { LengthUnit = "mm" });
IOScene.SceneJson.Save(scene.Document, "drawing.scene.json");
```

Every coordinate is scaled to metres by `LengthUnit` (a DWG stores plain numbers, so the unit is a caller decision and `UnitAssumed` records it), entity handles are preserved as source IDs. Depending on the entity, the scene contains line, point or triangle geometry and text annotations. Block placements and supported layer/true-colour resolution are included.

The documentation site with the API reference is at <https://ioextend.github.io/DwgIO/>. [![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/IOExtend/DwgIO) offers an automatically generated overview of the repository.

## Status

| Area | Status |
| --- | --- |
| Version detection (AC1012 to AC1032) | done |
| AutoCAD 2004 and later container (AC1018, AC1024, AC1027, AC1032): file header, page map, section map, data pages | done |
| Decompression of section data | done |
| Checksum verification (file header CRC-32, data page checksums) | done |
| `AcDb:SummaryInfo` parsing (metadata, custom properties, dates) | done |
| Reading named sections (`AcDb:Header`, `AcDb:AcDbObjects`, ...) | done |
| `AcDb:AppInfo`, `AcDb:FileDepList` and `AcDb:Preview` parsing | done |
| Handle map and object stream inventory | done |
| Entity decoding: primitives, polylines, splines, text, blocks, hatches and supported dimensions/leaders | partial; see below |
| IOScene scene conversion (`DwgIO.Scene`): geometry, annotations, blocks, colours and layouts | partial |
| OBJ, GLB, SVG and standalone 2D/3D HTML viewer export (`DwgIO.Cli`) | done (partial) |
| AutoCAD 2007 container (AC1021): file header, page map, section map, data pages, Reed–Solomon error correction, CRC checks | done |
| R13 to R2000 container (AC1012 to AC1015): section locators, plain sections, object map, object inventory | done; R13 and R14 entity decoding incomplete |

## Supported versions

| Magic | Release | Container | Status |
| --- | --- | --- | --- |
| AC1012 | R13 | flat section locators | sections, classes, layers, object inventory and partial entities, including LINE and single-line text |
| AC1014 | R14 | flat section locators | sections, classes, layers, object inventory and partial entities, including LINE and single-line text |
| AC1015 | R2000 | flat section locators | sections, header variables, classes, layers, linetypes, text styles, blocks, layouts, entities and object inventory; entity support as listed under Limitations |
| AC1018 | R2004 | paged, compressed sections | partial; container opens real drawings, entity parity incomplete |
| AC1021 | R2007 | Reed-Solomon coded pages | done |
| AC1024 | R2010 | paged, compressed sections | done |
| AC1027 | R2013 | paged, compressed sections | done |
| AC1032 | R2018 | paged, compressed sections | done |

## Limitations

- The library is pre-1.0. The API can change before 1.0.
- Drawings saved as R13 and R14 open with their section catalog and object inventory. LINE, ARC, CIRCLE, POINT, SOLID and TRACE geometry, thickness and extrusion, 3DFACE corners and invisible edges, 2D POLYLINE headers with explicit thickness, elevation and extrusion, and the placement and content of TEXT, ATTRIB and ATTDEF are decoded. Other entity data is not decoded reliably yet: block references and geometry can be missing or wrong. Opening one with entity decoding reports this in `DwgDocument.Diagnostics`. Layer names, colours, visibility and lock flags are read; header variables, linetypes and text styles are not read; block tables and the membership of decoded entities are read. A diagnostic reports those table records. For LINE, ARC, CIRCLE, POINT, SOLID, TRACE and 3DFACE, a stored body boundary after the complete geometry leaves the geometry in the native model, but its owner and layer are not read; DXF writers skip it rather than placing it on layer 0. A boundary that cuts the body short or lies outside the record makes the entity undecodable. A layer reference that is unassigned or not reached is treated as unread, as is the layer of a SOLID, TRACE or 3DFACE whose common references cannot all be read. For R13/R14 3DFACE, unassigned reference codes, common references stored with the wrong kind (for example an owner or reactor stored with code 5, an extension dictionary with code 5, or a layer with code 4), or extra whole bytes after the expected common handles also leave the owner and layer unknown. Some R14 writers also store a linetype pointer with BYLAYER and explicit null links, leaving an extra reference after the expected handle sequence. These faces keep their decoded corners in the native model but are skipped by DXF, SVG and HTML export until that alternate reference layout can be verified. The full legacy 3DFACE edge mask must be in the range 0–15 before geometry or references are trusted. A 3DFACE with an unread layer or a nonzero layer reference that does not resolve to a decoded layer is also skipped by SVG, HTML and scene conversion with hidden layers enabled, rather than treated as a visible default layer. A stored null layer remains on the default layer. Unfiltered scene data exports retain the decoded geometry. R13/R14 2D POLYLINE headers must end at the stored body boundary and contain complete common references. Complete valid common references keep the owner and layer even when the following first/last vertex and SEQEND fields do not match the rest of the handle stream; that tail then withholds only the stored sequence and SEQEND, and the vertices assemble in record order with a diagnostic. An unverified header retains its native values but not its owner, layer or stored sequence; DXF and visibility-filtered previews do not assign an unread or unresolved layer to layer 0. `dwgio dxf` still requires a validated vertex chain and supported vertex roles; `dwgio convert` also writes a polyline whose vertices were assembled in record order, provided its layer is known. The preview does not reconstruct fitted curves.
- For R13/R14 2D POLYLINE, a reference to a known non-dictionary object as the extension dictionary leaves the owner and layer unread. If the layer reference is null and the extension dictionary reference is nonzero, the dictionary must resolve and name the polyline as its owner before layer 0 is used. Otherwise, the geometry may still be decoded but is not exported on layer 0. A rejected polyline header also ends record-order vertex recovery for the preceding polyline.
- R13/R14 INSERT and MINSERT retain the stored placement and array layout in the native model. A body that
  ends short of the expected fields or outside the record is undecodable; if there are extra body bits,
  the native placement is retained but its references are withheld. Owner and layer recovery requires a
  complete common reference sequence with expected kinds; a nonzero extension dictionary must resolve to its owned record.
  An apparent null dictionary is rejected when a current dictionary record names the insert as its owner.
  An unresolved block does not detach an independently verified attribute list on a known non-null layer.
  An apparent null layer requires both a verified block pointer and a valid, unambiguous attribute sequence when attributes are advertised.
  A legacy attribute sequence must end at a SEQEND that explicitly stores a matching or null owner, not a
  terminator marked directly in model or paper space.
  R13/R14 block records provide names, flags, base points and the stored first/last member references.
  The reader checks the body, delimiter types, ownership and common references before following that sequence; a malformed sequence cannot establish membership, while explicitly owned entities remain a fallback.
  A unique member sequence assigns its block as the owner of an entity with a verified null owner reference; unread owners are not treated as null, and multiply claimed entities keep no owner.
  Model-only DXF and SVG include supported entities verified as model-block members even when they are not marked as directly in model space.
  Without named layouts, scene and HTML previews show paper-space geometry alongside model space when paper space is enabled.
  Entities stored directly in model space remain visible even if the model-space block record is missing.
  When paper space is included and layer filtering is disabled, scenes also preserve unassigned geometry at its stored coordinates without expanding it as part of a block. The entity visibility filter still applies.
  Decoded INSERTs can expand the supported geometry of their referenced blocks; a nonzero layer reference that does not resolve is not expanded in visibility-filtered scenes or written on layer 0, while a stored null layer remains on the default layer. Unsupported entity bodies and layout details remain unresolved.
- In R2000 drawings, the entity list of a block is resolved from the stored first and last entity links, and so are the attributes of an INSERT and the vertices of a POLYLINE; without entity decoding the block lists are not read and a diagnostic reports it.
  A valid POLYLINE or INSERT sequence takes precedence over record order. Incomplete sequences do not claim ownerless children, and conflicting complete sequences produce diagnostics instead of assigning their shared children by record order.
  If the handle map exceeds the section-size or object-count limit, the object section is omitted from the catalog and a diagnostic is reported even with `ReadObjects = false`.
  In R2000, when the stored entity sequences of more than one block or sheet claim the same entity without a stored owner, no block lists it and it has no owner (an entity marked as paper space stays in paper space); a diagnostic reports the ambiguity.
- In AutoCAD 2007 (AC1021) drawings, bytes damaged within the limits of the Reed–Solomon code (8 per 255 in the header and maps, 2 per 255 in section data) are repaired when the stored CRC confirms the result, and each repair is listed in `DwgDocument.Diagnostics`. Larger damage to the header or maps is an error; in a section it is reported and that section is skipped. The backup copies of the header and maps are not used. `ReadRawSection`, `ReadStoredHeaderVariables`, `ReadClassTable` and the commands `extract`, `inspect --header-only` and `classes` repair without reporting it. Encrypted sections are not supported. A file with more than 1024 sections or more than one unnamed section is rejected, as is one whose sections together declare more than 16 MiB that no stored page covers, or more than 16 MiB plus 64 times the file length in total. `ContainerHeader` is null for these drawings.
- `dwgio inspect drawing.dwg --header-only` and `DwgDocument.ReadStoredHeaderVariables` read the stored header without opening drawing objects. The current layer is shown by handle only and stored extents are not recomputed.
- Entity support is partial. LINE, CIRCLE, ARC, POINT, LWPOLYLINE, 2D/3D POLYLINE, ELLIPSE, SPLINE, SOLID/TRACE, 3DFACE, RAY/XLINE, TEXT/MTEXT, ATTRIB/ATTDEF, INSERT/MINSERT, HATCH, DIMENSION (including ARC_DIMENSION), LEADER and MULTILEADER have decoders, but not every variant or export is supported. Jogged radius dimensions (LARGE_RADIAL_DIMENSION) are listed as `Unknown` without dimension data. MULTILEADER is available in the API, in JSON and in `DwgDxfExporter.WriteDrawing`: the scene, SVG and `dwgio dxf` exports leave it out, and the values of its MLEADERSTYLE are not decoded. RAY/XLINE are clipped to rectangular paper-space viewports in the HTML export, and to the finite drawing view in SVG; they remain undrawn in the unbounded scene model. TEXT and single-line attribute anchors use their stored object coordinate system; SVG projects the text plane, while scene annotations use a position and planar rotation rather than full 3D glyph geometry. Model-space SVG projects MTEXT using its stored plane; edge-on MTEXT is omitted. HTML paper-space viewports project tilted MTEXT baselines using the stored 3D direction. SVG previews fill unshifted two-colour LINEAR gradients with stored RGB endpoints; other SVG gradients and all scene-based gradient hatches still show outlines. Hatch pattern lines are decoded but not drawn. Unsupported or undecodable bodies are not guaranteed to have geometry; inspect `DwgDocument.Diagnostics`.
- Sheet labels follow their projected 3D baselines, and a label whose baseline points along the view is omitted. Labels otherwise retain their screen-facing size; glyphs are not skewed.
- Polyface and polygon meshes (the other two kinds of POLYLINE) have decoders too. The scene draws valid triangular and quadrilateral polyface faces, using signed indices only for paper-viewport edge visibility. The scene also draws complete unsmoothed polygon grids, including M and N closure; paper viewports show grid edges without triangulation diagonals. Smoothed or incomplete grids, standalone SVG mesh output and the partial `dwgio dxf` command remain unsupported. Curve-fit and spline-fit polylines keep their stored vertices and are not rebuilt, and only complete R2010+ LWPOLYLINE vertex ID arrays are exposed in the API (`LwPolylineVertexIds`) and native JSON (`lwPolylineVertexIds`), not in AC1021 DXF.
- There is no support for writing or modifying DWG files.

## Build from source and tests

Use the .NET SDK selected by `global.json`, which specifies 10.0.401 with `latestFeature` roll-forward.

From the repository root:

```sh
dotnet build DwgIO.slnx -c Release
dotnet test
```

CI uses committed public drawings for every release from R13 to R2018. Set `DWGIO_TEST_FILES` or use a
`test_files` folder to include private drawings in local tests. See [test fixtures](docs/test-fixtures.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md). Release changes are recorded in [CHANGELOG.md](CHANGELOG.md).

## Security

Report vulnerabilities through GitHub private vulnerability reporting in the repository's Security tab. Do not open public issues for security vulnerabilities. See [SECURITY.md](SECURITY.md).

## License and trademarks

DwgIO is licensed under the [MIT License](LICENSE).

Autodesk, AutoCAD and DWG are registered trademarks or trademarks of Autodesk, Inc. DwgIO is not affiliated with, endorsed by or sponsored by Autodesk.

The file format is read by analysing files for interoperability. No Autodesk code or binaries are used or included.
