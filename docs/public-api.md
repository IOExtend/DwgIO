---
title: Public API
---

# Public API

The `DwgIO` package is the supported surface listed here. Everything else (the container reader, the cipher, the
checksums, the decompressor, the bit reader and the section parsers under `DwgIO.Internal`) is `internal`. It can
change in any release and is visible only to the test project through `InternalsVisibleTo`.

## Reading a file (`DwgIO`)

| Type | Use |
|---|---|
| `DwgDocument` | Opens a drawing (`Open` / `OpenAsync` from path or stream) and gives `SourcePath` (null for streams), `Path`, `Version`, file and container headers, header variables (`HeaderVariables`), the tables `Layers`, `Linetypes`, `TextStyles` and `Blocks`, section catalog, metadata, handle map, object inventory, entities and `Diagnostics`. `Open` reads pages on demand from a file or a seekable stream and buffers other streams; `OpenAsync` always buffers. `ReadSection(name)` returns decompressed section bytes and reads them from the same file or stream, which must still be available and unchanged; the caller owns the stream. `ReleaseSectionBuffers()` drops the raw input; `SaveJson` / `ToJson` write JSON. |
| `DwgReaderOptions` | What `Open` reads and enforces: `ReadSectionMap`, `ReadSummaryInfo`, `ReadMetadata`, `ReadHeader`, `ReadClasses`, `ReadObjects`, `ReadLayers`, `ReadEntities`, `VerifyChecksums`, `Strict` (throws on diagnostics), `ReleaseSectionBuffers`, `MaxFileBytes`, `MaxSectionBytes`, `MaxDecompressedBytes`, `MaxObjectCount`, `Progress` and `DiagnosticOutput`. |
| `DwgReadProgress` | Synchronous phase updates (`Phase`, `Completed`, `Total`) delivered via `DwgReaderOptions.Progress`. |
| `DwgExitCodes` | Standard CLI exit codes (`Ok = 0`, `Usage = 1`, `FileNotFound = 2`, `UnsupportedVersion = 3`, `ParseError = 4`, `NoPreview = 5`). |
| `DwgException` | Thrown for a damaged or truncated file, exceeded reader limits, `Strict` diagnostic failures, and by `ReadSection` when the input was released, closed, removed or changed, or a section is missing. |
| `DwgUnsupportedVersionException` | Thrown when the version is not recognised. Derives from `DwgException`. |

`DwgDocument.Open` throws `FileNotFoundException` when the file does not exist.

## Model (`DwgIO.Model`)

| Type | Use |
|---|---|
| `DwgVersionInfo`, `DwgContainerFamily` | The release identified from the version magic (`Magic`, `Release`, `Year`, `Family`). |
| `DwgObjectTypes` | The fixed object type codes, per the Open Design Specification: `Name(code)` (the AutoCAD or table name, `RESERVED_XX` for a blank code, `Class_502` for class-defined codes, `Object_XX` otherwise) and `IsEntity(code)`. Class names and flags come from `DwgDocument.Classes`. |
| `DwgFileHeader` | The 128-byte prefix shared by every version: `Version`, `MaintenanceVersion`, `PreviewOffset`, `Codepage`, `CodepageName`. |
| `DwgContainerHeader` | The decrypted header of AutoCAD 2004, 2010 and later files (null for AutoCAD 2007, which stores another header, and for R13 to R2000): page and section map locations, `PageCount`, `GapCount`, `StoredCrc32` and `HeaderCrcValid`. |
| `DwgSectionInfo` | One named section: `Name`, `Size`, `PageCount`, `MaxPageSize`, `Compression`, `Encryption`, `SectionId`. In R13 to R2000 files `SectionId` is the locator record number, or `uint.MaxValue` for the thumbnail and the object area, which have no locator. In AutoCAD 2007 files it is the stored hash code of the section. |
| `DwgSummaryInfo` | Drawing properties (title, author, keywords, ...), custom properties and the created and modified dates. |
| `DwgAppInfo` | The application that saved the drawing. |
| `DwgFileDepList`, `DwgFileDependency` | External files the drawing refers to (fonts, images, references). |
| `DwgPreview`, `DwgPreviewImageKind` | The embedded thumbnail and its format (BMP, PNG or WMF). `DwgDocument.PreviewReadError` provides the reason when the thumbnail section could not be read. |
| `DwgHandleMap`, `DwgHandleMapEntry` | The handle to offset index of the object stream; `Find(handle)` looks up one object. |
| `DwgObjectInfo`, `DwgHandle` | One record of the object stream: offset, size, type code (`TypeName` resolves fixed names and `AcDb:Classes` names) and handle. |
| `DwgClassInfo` | One class definition from `AcDb:Classes` (codes 500+): `ClassNumber`, `AppName`, `CppClassName`, `DxfName`, `ItemClassId`, `IsEntity`, `InstanceCount`. |
| `DwgLayerInfo` | One layer record (`0x33`) from `AcDb:AcDbObjects`: `Handle`, `Name`, `ColorIndex`, `TrueColorRgb`, `IsFrozen`, `IsOff`/`IsOn`, `IsLocked`, `IsPlottable`, `LineWeight` and `IsVisible`. |
| `DwgLinetypeInfo`, `DwgLinetypeDash` | One linetype record (`0x39`): `Handle`, `Name`, `Description`, `PatternLength` and the `Dashes` with their length and optional text or shape. `ByLayer` and `ByBlock` are listed like any other linetype. |
| `DwgTextStyleInfo` | One text style record (`0x35`): `Handle`, `Name`, `FontFile`, `BigFontFile`, `FixedHeight`, `WidthFactor`, `ObliqueAngleRadians` and orientation flags. `IsShapeFile` marks a shape file loaded for linetypes. |
| `DwgBlockInfo`, `DwgSpace` | One block record (`0x31`): `Handle`, `Name`, optional `Description` (also in drawing JSON and DXF BLOCK group 4; omitted with a diagnostic when its stored length is damaged; JSON retains text exceeding the DXF limit of 2,049 encoded bytes), optional R2007+ `InsertionUnits`, `IsExplodable` and `ScalingMode` (JSON and full DXF BLOCK_RECORD groups 70, 280 and 281; the DXF group 70 is 0 for a source code above 20 (Parsecs), because AC1021 defines no US survey units; geometry is not rescaled; omitted without a diagnostic when absent, and reported when the preview length or settings tail is malformed or the settings are ambiguous), base point, external reference data (an R2007+ path that cannot be read is omitted with a diagnostic), `LayoutHandle`, `OwnedEntityHandles` and `Space` (`Model`, `Paper`, `BlockDefinition` or `Unknown`). `IsLoaded` is true for an external reference that the host does not mark as unloaded; it does not check the referenced file. |
| `DwgEntity`, `DwgEntityKind` | A decoded entity with its handle, type, colour (`ColorIndex`, `TrueColorRgb`, optional `ColorBookHandle` identifying a referenced DBCOLOR object without resolving its RGB, and BYLAYER-resolved `EffectiveColorIndex`/`EffectiveTrueColorRgb`), layer (`Layer`, `LayerHandle`, `LayerName`), linetype (`Linetype`, `EffectiveLinetype`, `LinetypeSource`), owner and space (`OwnerHandle`, `Space`), linetype scale (`LineTypeScale`; finite positive non-default values also in native JSON and DXF), decoded lineweight (`LineWeight`, nullable), LINE/POINT signed thickness and extrusion direction (`LinePointThickness`, `LinePointExtrusion`), POINT display rotation in radians (`PointRotation`), `IsModelSpace` and stored `IsInvisible` flags, `Text`/`PlainText` and decoded `Geometry` for LINE, CIRCLE, ARC, POINT, LWPOLYLINE, ELLIPSE, SOLID/TRACE, 3DFACE, RAY, XLINE, TEXT, MTEXT, ATTRIB and ATTDEF. |
| `DwgSplineData` | The stored definition of a SPLINE (`DwgEntity.Spline`): degree, the rational, closed and periodic flags, and either knots, control points, optional weights and two tolerances, or fit points with their tolerance and end tangents. AutoCAD 2013 and later drawings also give the raw spline flags and knot parameterization code. Points and tangents are in world coordinates. |
| `DwgDocument.AppInfoHistory` | Decompressed bytes of `AcDb:AppInfoHistory` when available. May contain personal data. |
| `DwgDocument.AppInfoHistoryInfo` | Entry count and recorded application version for the recognized UTF-16 AppInfoDataList variant. It is null, with a diagnostic, when the stored pages do not cover the declared section size. Embedded history properties are not included in JSON or CLI summaries. |
| `DwgRevHistory` | The save references of `AcDb:RevHistory`: layout version pair and one value per recorded save. |
| `DwgAuxHeader` | The auxiliary header of `AcDb:AuxHeader`: version pair, save counter, creation and last-update times, next handle. |
| `DwgHeaderVariables`, `DwgHeaderHandles`, `DwgInsUnits`, `DwgPoint2D`, `DwgPoint3D` | Drawing system variables from `AcDb:Header`: `$INSUNITS` (`TryGetSceneUnit`), `$MEASUREMENT`, model-space `$INSBASE`/`$EXTMIN`/`$EXTMAX`/`$LIMMIN`/`$LIMMAX`, paper-space `$PINSBASE`/`$PEXTMIN`/`$PEXTMAX`/`$PLIMMIN`/`$PLIMMAX`, `$LUNITS`/`$LUPREC`, `$AUNITS`/`$AUPREC`, `$PDMODE`/`$PDSIZE`, `$LTSCALE`/`$CELTSCALE`/`$DIMSCALE`, `$CELWEIGHT`, `$TDCREATE`/`$TDUPDATE`, `$HANDSEED`, `$HYPERLINKBASE`, `$FINGERPRINTGUID` and `$VERSIONGUID`. `Variables` maps every decoded variable by name, including those without a property (dimension, user, UCS, camera, loft, location and visual style variables); its remarks list the value types. `Handles` holds the header's object references: current layer, text style, linetype, material, dimension and multiline styles, the table control objects, the named object dictionary and the group, multiline style, layout, plot settings, plot style, material, colour and visual style dictionaries, the `*Model_Space` and `*Paper_Space` block records and the `ByLayer`, `ByBlock` and `Continuous` linetypes (0 when absent). |
| `DwgTemplate` | The template description of `AcDb:Template`: description and unit system (English/metric). |

`RevHistory`, `AuxHeader` and `Template` are null, with a diagnostic, when their section is truncated or
malformed.

For MTEXT, the anchor is in drawing coordinates. `MTextExtrusion` / `mtextExtrusion` exposes a non-default
plane normal; its absence means (0, 0, 1). Model-space SVG projects the glyph plane in top view.
The optional `MTextLayout` / `mtextLayout` exposes the stored drawing-direction code, line-spacing
style and relative line-spacing factor (including defaults). The JSON object omits a non-finite factor,
but retains the two integer codes. `MTextBackground` / `mtextBackground` preserves the raw fill or
frame flags, scale, packed color, color index, optional color names and raw transparency when present.
A drawing-window mode stored without those fields keeps only its flags; its scale and color are absent from the JSON.
Before R2007 the names are stored ahead of the transparency, so a name or book that cannot be read also
leaves the transparency out. If the parsed R2004 tail stops short of the stored body boundary, the reader
reports a diagnostic and keeps the fill without its names or transparency.
For multiline ATTRIB and ATTDEF, an incomplete embedded MTEXT fill is diagnosed and the attribute is
not decoded, since the tag and any prompt follow the embedded text fields.
Whole-drawing and model-space DXF preserve supported indexed and RGB fills and drawing-window fills;
a decoded background transparency is written as a signed 32-bit group 441, including explicit zero.
Missing values stay absent. This preserves data, not a rendering guarantee:
[Autodesk lists group 441 as unimplemented](https://help.autodesk.com/cloudhelp/2020/ENU/AutoCAD-DXF/files/GUID-5E5DB93B-F8D3-4433-ADF7-E92E250D2BAB.htm).
The AC1021 output omits the later frame flag and named color books.
SVG and scene previews do not render these masks.

For MTEXT, `PlainText` turns `\P`, `\N` and `\X` into line breaks, converts the caret codes `^I` (tab),
`^J` (line break), `^M` (dropped) and `^ ` (literal caret), strips recognized paragraph properties and
preserves text following malformed paragraph commands. `\M+` multibyte character escapes are left as
stored, and superscript or subscript stacks keep a `/`.

TEXT, ATTRIB and ATTDEF share one `Geometry` layout,
`[x, y, elevation, height, rotationRadians, widthFactor, obliqueRadians, horizontalAlignment, verticalAlignment]`,
in object coordinates (`TextExtrusion`). The `[x, y, elevation]` anchor is the alignment point of justified
text (other than aligned or fit), and the insertion point otherwise. `TextInsertionPoint` always holds the
stored insertion point, and `TextAlignmentPoint` is non-null only for justified text; both JSON listings write
`textInsertionPoint` and `textAlignmentPoint` in that case only.

For a SPLINE defined by control points, the reader adds interior knots that can form corners to the uniform
sample grid. If the combined sample set would exceed the point budget, the reader keeps the uniform grid.
A degree above 100 is not sampled; `Geometry` then holds the control points.

For a SPLINE defined by fit points, `Geometry` holds the fit points themselves. The reader does not rebuild the
curve through them, so scene and SVG output show straight segments from point to point. Only AutoCAD 2013 and
later drawings store whether such a spline is closed; for older ones `DwgSplineData.IsClosed` is false.
A list of `DwgSplineData` that does not belong to the stored form is empty. `Weights` is null when the record
stores no weights, whatever `IsRational` says.

### Layer, linetype, owner and space of an entity

`Layer` and `Linetype` are entries of `DwgDocument.Layers` and `DwgDocument.Linetypes`. `Linetype` is what is
assigned to the entity, so it can be the `ByLayer` or `ByBlock` entry; `LinetypeSource` tells the cases apart.
`EffectiveLinetype` replaces `ByLayer` by the linetype of the layer. It keeps `ByBlock`, because that linetype
depends on the block reference.

`OwnerHandle` is the block record that holds the entity, or for a vertex or attribute the entity it belongs to.
`Space` tells whether the entity is in model space, on a sheet or in a block definition. Do not use block names
for this: AutoCAD can store `*Paper_Space` as the name of every sheet. `IsModelSpace` is the stored flag and
is false for vertices and attributes that have an owner of their own.

A reference that leads to no decoded record does not throw: `Layer`, `Linetype` and `EffectiveLinetype` are
then null and `Space` is `Unknown`, while `LayerHandle` and `OwnerHandle` keep the stored handle. With
`ReadLayers` off, `Layer` is null, as is the effective linetype of entities that inherit it from the layer.

### Dimensions

`Dimension` (`DwgDimensionData`) holds the stored fields of a dimension; `TypeName` tells the variant. Text and block
placement, flags and `StyleHandle` are common to all variants. The points depend on the variant (DXF group in
brackets), and a property that a variant does not store is null:

| `TypeName` | `DefinitionPoint` (10) | `XLine1Point`, `XLine2Point` | Further properties |
|---|---|---|---|
| `DIMENSION_ORDINATE` | origin | feature location (13), leader end (14) | `IsOrdinateX` |
| `DIMENSION_LINEAR` | on the dimension line | extension line origins (13, 14) | `ExtensionLineAngleRadians`, `RotationRadians` |
| `DIMENSION_ALIGNED` | on the dimension line | extension line origins (13, 14) | `ExtensionLineAngleRadians` |
| `DIMENSION_ANG3PT` | on the dimension arc | extension line origins (13, 14) | `VertexPoint` (15) |
| `DIMENSION_ANG2LN` | end of the second line | first line (13, 14) | `SecondLineStartPoint` (15), `DimensionArcPoint` (16) |
| `DIMENSION_RADIUS` | centre | `CurvePoint` repeated, null | `CurvePoint` (15), `LeaderLength` |
| `DIMENSION_DIAMETER` | opposite point on the curve | `CurvePoint` repeated, null | `CurvePoint` (15), `LeaderLength` |
| `ARC_DIMENSION` | on the dimension arc | extension line origins (13, 14) | `VertexPoint` (15), `IsPartialArc`, `ArcStartAngleRadians`, `ArcEndAngleRadians`, `HasArcLeader`, `ArcLeaderPoint1`, `ArcLeaderPoint2` |

3D points are in world coordinates. `TextMidPoint`, `BlockInsertionPoint` and `DimensionArcPoint` are 2D points in the
object coordinate system of `Extrusion` at `Elevation`. Angles are in radians, including `ActualMeasurement` of the two
angular variants. `FlipArrow1` and `FlipArrow2` are null in AutoCAD 2004 drawings, which do not store them. `Flags` is
the stored byte, not DXF group 70.

In JSON the `dimension` object has the same names in camelCase, plus `blockHandle`; points are `[x,y]` or `[x,y,z]`
arrays. `actualMeasurement`, `textMidPoint` and `definitionPoint` are rounded to six decimals, the other numbers are not.
A non-finite `actualMeasurement` is written as null with an export diagnostic, rather than as zero.
Absent optional properties are left out.

Jogged radius dimensions (`LARGE_RADIAL_DIMENSION`) are not decoded, because no drawing was available to check their
layout. They stay in `Entities` with the kind `Unknown` and without `Dimension`.

### Hatches

`Hatch` (`DwgHatchData`) holds the plane, fill, pattern and boundary of a HATCH. Each boundary path in `Loops` has the
sampled outline in `Points`, for drawing, and the stored data in one of two lists; the other one is null:

- `Edges`: `DwgHatchLineEdge`, `DwgHatchArcEdge`, `DwgHatchEllipseEdge` and `DwgHatchSplineEdge` in path order.
- `Vertices`: X, Y and bulge of a polyline path.

`BoundaryHandles` are the entities the path was created from. The list of a path is null, with a message in
`DwgDocument.Diagnostics`, when one of its references cannot be read or is invalid.

All coordinates are 2D points in the object coordinate system of `Extrusion` at `Elevation`, and angles are in radians.
Angles are the stored values: a clockwise arc or ellipse edge runs from `-StartAngleRadians` to `-EndAngleRadians`. Fit
points of a spline are stored since AutoCAD 2010.
`Loops` has every stored path. A degenerate one has fewer than two sampled points and is not drawn.

`PatternType`, `IsDouble`, `PatternLines`, `PixelSize` and `SeedPoints` are null when the hatch does not store them. A
solid fill has no angle, scale, double flag or pattern lines. When the fields after the boundary are damaged, the
boundary and the fields before the damage are kept, and `DwgDocument.Diagnostics` has a message. The fields that were not read
are null, except `Style` and `AngleRadians`, which are 0, and `ScaleSpacing`, which is 1. `Style` was not read when
`PatternType` is null; the angle and scale of a pattern fill were not read when `IsDouble` is null. A hatch
with an unknown edge type or a boundary that does not fit its record is left out of `Entities` and reported.

In JSON, `hatch` has the same data with points as arrays. Each item of `loops` has `flags`, `isClosed`,
`edges` (with `kind`: `line`, `arc`, `ellipse` or `spline`) or `vertices` (`[x,y,bulge]`), and `boundaryHandles`. The
sampled points are not written. `elevation` and the numbers in `gradient` are rounded to six decimals, the other numbers
are not. A non-finite elevation is written as null with an export diagnostic, rather than as zero.
`angleRadians` and `scaleSpacing` are left out for a solid fill.

Not supported: drawing the pattern lines, and pattern names are not looked up in pattern files. Exports show a pattern
hatch as its outline.

### Entity payloads and compatibility

Keep a single `DwgEntity` with a `Kind` discriminator and named, optional properties for
type-specific data. Common fields such as handles, layers and colours stay on that entity.
This keeps inventory and partially decoded entities usable without forcing a subclass per
DWG type, and lets a reader add structured data without changing an existing consumer's
array offsets. For example:

- Use `Text` for the stored string and `PlainText` for its display form. `Attrib` and
  `Dimension` hold their own metadata rather than encoding it in numeric slots.
- Use `Leader` and `MultiLeader` for leaders, see [Leaders](#leaders).
- Use `BlockHeaderHandle` to resolve an INSERT, MINSERT or dimension against `DwgDocument.Blocks`.
- On an INSERT or MINSERT, `BlockName` is the name of the record in `DwgDocument.Blocks` that
  `BlockHeaderHandle` references; on a `BLOCK` record it is the stored name. An anonymous block
  record (`*U`, `*D` and so on, other than model and paper space) is named there without its
  number, so for it `BlockName` is the name of the `BLOCK` record that it owns (`*U25`), or the
  name in `Blocks` if there is no such record. The name is not part of the INSERT geometry array.
  `Insert` (`DwgInsertData`) holds the stored insertion point, three scale factors, rotation in
  radians, extrusion, attribute flag and MINSERT column/row layout. The insertion point is in the
  object coordinate system of the extrusion.
- `Attributes` lists the `ATTRIB` entities an INSERT or MINSERT references, in reference order; read
  each tag from `Attrib.Tag` and the value from `Text` or `PlainText`. The same entities stay in
  `DwgDocument.Entities`. A missing block record, `ATTRIB` or `SEQEND` is reported in
  `Diagnostics`; `BlockName` is then null or the affected attribute is left out.
- Use `Hatch.Loops` for hatch boundaries, see [Hatches](#hatches), and `Viewport` for decoded paper-space viewport data.
  The existing polyline arrays are still used where documented on `DwgEntity.Geometry`; do not
  append unrelated fields or use spare numeric slots for future structured data. A sampled SPLINE
  `Geometry` is not its knot vector or original control points; `Spline` holds those.

The four original `Geometry` layouts are kept unchanged, in drawing units:

| Kind | Array order | Coordinates |
|---|---|---|
| `Line` | `[startX, startY, startZ, endX, endY, endZ]` | Drawing/world coordinates (WCS). |
| `Point` | `[x, y, z]` | WCS. |
| `Circle` | `[centerX, centerY, centerZ, radius]` | Stored object coordinates (OCS) with `CircularExtrusion`. |
| `Arc` | `[centerX, centerY, centerZ, radius, startRadians, endRadians]` | Stored OCS with `CircularExtrusion`; angles are measured in that plane. |

An absent `CircularExtrusion` means the default normal `(0, 0, 1)`. `CircularThickness` is the signed
thickness along that direction in drawing units.
Do not infer that every `DwgEntity` has a usable array: geometry can be absent even for a known kind.

The decoded-document JSON keeps the `geometry` member in the same order when present
(with existing number rounding to six decimal places, and `null` for non-finite values).
Use separate named members for type-specific data, for example `text`, `attrib`, `spline`, `dimension`,
`hatch`, `leader` and `multiLeader`. Add new data through optional fields rather than changing the shape of an existing
field. Both native drawing JSON and `dwgio entities --json` write `isInvisible: true` when
the common entity visibility flag is set; otherwise this field is omitted. This is the
stored flag, not effective visibility inherited from a layer, insert, or viewport.
Hidden entities remain in the JSON inventory. This JSON is a projection, not a complete serialization of the public model: for example,
the sampled boundary points of a hatch are available only through the API.

The `spline` object has the members of `DwgSplineData` in camel case. Points and tangents are `[x,y,z]` arrays,
numbers are not rounded, a non-finite number is written as null and reported once per entity, and a member whose
value is null is left out. ELLIPSE has no such object: `geometry` holds all its stored fields.

Native JSON adds three members to each `INSERT` and `MINSERT` entry (`dwgio entities --json` does not):

- `block`: the block name, omitted when the block record does not resolve.
- `insert`: `insertionPoint` (object coordinates of the extrusion), `scale` and `extrusion` as
  `{x, y, z}`, and `rotation` in radians; `MINSERT` adds `columnCount`, `rowCount`, `columnSpacing`
  and `rowSpacing`. These are not rounded, unlike `geometry`; a non-finite number is `null`.
- `attributes`: `{handle, tag, value}` in reference order, empty when there are none. `value` is the
  stored text. The `ATTRIB` entry with the same handle holds the rest of the record.

#### Export shape

`type`, `handle`, `kind` and `colorIndex` are always written. `kind` is the discriminator; there is no `$type`
member. A single type-specific value, including a point, is a top-level member. Grouped data is one nested object
named after its API property. The examples come from `DwgJsonExporter`, with line breaks changed.

When present, `DwgEntity.Transparency` is exported as the unsigned top-level `transparency` word,
including flags and explicit zero. An absent word is omitted. This is not an opacity percentage or
the separate MTEXT background transparency. No layer or block inheritance is applied to this value.
Both DXF exports omit group 440 for BYLAYER (0) to preserve layer inheritance. They write BYBLOCK
(0x01000000) and explicit alpha (0x02000000 through 0x020000FF), including fully transparent alpha zero.
Each VERTEX of a rebuilt polyline or mesh takes the word of its own source record, not that of the POLYLINE header,
and has no group 440 when that record or its word is unknown.
Unknown words are omitted from DXF. A reserved packed integer tag is diagnosed and supplies no value.

A LINE from `primitives-ac1032.dwg`. It has no type-specific members because its thickness and extrusion
are the defaults:

```json
{
  "type": "LINE", "handle": "48", "kind": "Line",
  "geometry": [1, 2, 3, 4, 6, 8],
  "lineWeight": -1, "colorIndex": 256,
  "layer": "0", "layerHandle": "3C", "effectiveColorIndex": 7
}
```

An ATTRIB from `minsert-attributes-ac1032.dwg`, with a top-level member (`textExtrusion`), text and a nested object:

```json
{
  "type": "ATTRIB", "handle": "4E", "kind": "Attrib",
  "geometry": [8, 19, 30, 2, 0.523599, 1, 0, 0, 0],
  "textExtrusion": { "x": 0, "y": 0.6, "z": 0.8 },
  "lineWeight": -1, "colorIndex": 256,
  "layer": "0", "layerHandle": "3C", "effectiveColorIndex": 7,
  "text": "ARRAY_LABEL",
  "attrib": { "tag": "ID", "flags": 0 }
}
```

A HATCH from `bulged-viewport-ac1032.dwg`, which has structured data and no `geometry`:

```json
{
  "type": "HATCH", "handle": "50", "kind": "Hatch",
  "lineWeight": -1, "colorIndex": 256,
  "layer": "Fill", "layerHandle": "4F", "effectiveColorIndex": 6,
  "hatch": {
    "patternName": "SOLID", "isSolidFill": true, "isAssociative": false,
    "style": 0, "elevation": 0, "loopCount": 1, "extrusion": [0, 0, 1], "patternType": 0,
    "pixelSize": 0, "seedPoints": [],
    "loops": [{
      "flags": 7, "isClosed": true,
      "vertices": [[-6, -6, 0], [6, -6, 0], [6, 6, 0], [-6, 6, 0]],
      "boundaryHandles": ["0"]
    }]
  }
}
```

`dwgio entities --json` is a shorter listing. It writes only `type`, `handle`, `kind`, `geometry`, `isInvisible`,
`colorIndex`, `trueColorRgb` and the text members `textInsertionPoint`, `textAlignmentPoint`, `text`, `plainText`
and `attrib`.

#### Alternatives considered

| | Optional properties and data objects (chosen) | Derived entity types | Property bag |
|---|---|---|---|
| Public API compatibility | Additive. `DwgEntity` stays sealed and existing code compiles. | `DwgEntity` must be unsealed. `Geometry` and the existing properties must stay on the base class or break callers. | Additive, but key names and value types become an unchecked contract. |
| Adding an entity type | A `Kind` value, plus a property or data class if needed. | A class, a decoder path to construct it, and a serialization registration. | A set of keys. |
| Type safety | Members are typed, but the compiler does not tie a member to its `Kind`. | Strongest: a type has only its own members. | None: callers cast and handle missing keys. |
| Readers and consumers | One list and one type. Existing `Kind` switches keep working. | Callers need type tests. Undecoded records still need the base type, so both styles remain. | Every consumer repeats key lookups and conversions. |
| JSON | The exporter writes named members explicitly. | The exporter needs a branch per type. Callers that use `JsonSerializer` on `DwgEntity` lose derived members unless each type is registered with `JsonDerivedType`, which can add a type discriminator beside `kind`. | Easy to write, but the shape depends on the data and cannot be documented per kind. |

The chosen shape gives up compile-time matching of members to kinds. In return, partially decoded records, undecoded
records and existing callers all keep using the same type. To limit the number of members on `DwgEntity`, put related
values in one data class, as `Hatch` and `Dimension` do, and use a flat property only for a single value.

#### Compatibility

This decision needs no migration: existing members, array offsets and JSON members stay as they are. For new data:

- New `DwgEntity` members are optional, never `required`, so code that constructs entities still compiles.
- A new JSON member is omitted when its data is absent. Default values may also be omitted, so document the default.
- JSON consumers should ignore unknown members and accept new `kind` values. Consumers that validate against a
  closed schema must extend it when members are added.
- When a type that was `Unknown` gets a decoder, its `kind` changes. Do not rely on `Unknown` to find a specific type.

The full drawing JSON also writes `viewport` when viewport data was decoded: center, width and height on paper,
view target/direction, display-space view center, model-space view height, twist in radians, lens length and raw
status flags. Frozen-layer and clip-boundary handles use uppercase hexadecimal strings and are omitted when absent.
`solidThickness` is the signed SOLID/TRACE thickness in drawing units (omitted at zero); `isPolyline3dFitted`
is written when the stored 3D polyline carries a fitting marker. Non-finite viewport components and thickness
are written as null with an export diagnostic.

### Leaders

`Leader` (`DwgLeaderData`) holds the path of a LEADER, its plane and offsets, and the handles of its annotation and
dimension style. The text box size is stored only in AutoCAD 2004 drawings and is null for later ones. When the
fields after the path cannot be read, they are null, the path is kept and `DwgDocument.Diagnostics` has a message.
An invalid object reference of a `Leader` or `MultiLeader` is null and is reported there too.

`MultiLeader` (`DwgMultiLeaderData`) holds a MULTILEADER:

- `Roots` with their `Lines`. A line does not repeat the `ConnectionPoint` of its root, where it ends.
- `Text` or `Block`, or neither for a leader without content. `DwgEntity.Text` and `PlainText` give the text too.
- `BlockLabels`, the values of the attributes in the content block.
- The style values of the entity. `OverrideFlags` tells which of them override the style in `StyleHandle`. Values whose
  name starts with `Context` are the ones stored with the drawn leader.

`Geometry` is null for a MULTILEADER. A record that does not match the expected layout is left out of `Entities` and
reported in `Diagnostics`. Text content was checked on drawings saved by AutoCAD in all supported releases. Block content,
block labels and leaders on two sides were checked only on drawings from another writer, and gaps in leader lines only
on synthetic records.

Not supported: the values of the MLEADERSTYLE object, drawing a MULTILEADER in the scene, SVG and DXF exports, and
leaders stored as proxy entities.

In JSON the members `leader` and `multiLeader` have the same names and nesting. Points are arrays, numbers are not
rounded, and values that the release does not store are omitted.

## JSON export (`DwgIO.Json`)

| Type | Use |
|---|---|
| `DwgJsonExporter` | `Write(document, stream, options)` writes an opened `DwgDocument` to a stream; `WriteFile(document, path, options)` writes it to a new file. |
| `DwgJsonExportOptions` | `Indented` (default true), `IncludeSectionContents` (embeds the decompressed bytes of sections as base64; default false), `SectionsToInclude` (names of the sections to embed; empty means every readable section) and `ReportDiagnostic` (optional export warning receiver). `Default` holds the default values. |

```csharp
using DwgIO;
using DwgIO.Json;

var doc = DwgDocument.Open("drawing.dwg");
DwgJsonExporter.WriteFile(doc, "drawing.json", DwgJsonExportOptions.Default);
```

The export has the objects `file`, `version`, `containerHeader`, `summaryInfo`, `appInfo`, `preview`, `fileDepList`
and `objects`, the arrays `layers` and `blocks`, the numbers `pageCount` and `entityCount`, the `entities` array and the `sections` array. An object whose data the drawing does not hold is left
out. Each entry of `blocks` has `handle`, `name`, `space`, `isAnonymous`, `isXref`, `entityCount` and, for a
model or paper space block, `layoutHandle`. In `objects`, `byType` keeps hexadecimal keys and `byTypeName` gives the same counts by readable name.
When history bytes are available, `appInfoHistory` reports `size`. It also reports `entryCount` for a recognized list and `recordedVersion` if that list contains a version entry. The summary omits embedded property data; `IncludeSectionContents` is a separate, explicit option that can include the raw section bytes.

## Full DXF export (`DwgIO.Dxf`)

```csharp
var document = DwgDocument.Open("drawing.dwg");
using var output = File.Create("drawing.dxf");
DwgDxfDrawingResult result = DwgDxfExporter.WriteDrawing(document, output);
foreach (var skip in result.SkippedByType)
    Console.WriteLine($"{skip.Count} x {skip.TypeName}: {skip.Reason}");
```

`WriteDrawing` writes ASCII DXF of version AC1021 (AutoCAD 2007) as UTF-8 without a byte order mark, and leaves the
stream open. By default it writes Unicode directly, including characters outside the basic multilingual plane.
Use `WriteDrawing(document, output, escapeSupplementaryCharacters: true)` for the DXF reader in Autodesk Navisworks
Manage 2027, which does not open files containing four-byte UTF-8 characters. This mode replaces each such character
with two `\U+` escapes for its UTF-16 units. Other readers may display the escapes literally; use ordinary UTF-8 for them.

The file has:

- the header variables that AutoCAD 2007 knows and the reader decodes,
- the tables `VPORT`, `LTYPE`, `LAYER`, `STYLE`, `VIEW`, `UCS`, `APPID`, `DIMSTYLE` and `BLOCK_RECORD`,
- the block definitions and external references, and a layout for model space and each sheet,
  with finite insertion bases copied from the model and active paper-space header variables without moving entities,
- LINE, POINT, CIRCLE, ARC, ELLIPSE, LWPOLYLINE, 2D and 3D POLYLINE, polyface and polygon meshes, SPLINE, RAY, XLINE,
  3DFACE, SOLID, TRACE, TEXT, MTEXT, ATTDEF, INSERT and MINSERT with ATTRIB, DIMENSION, ARC_DIMENSION, LEADER,
  MULTILEADER, HATCH and VIEWPORT.

In the header, trace width and sketch increment must be positive. Default polyline width, fillet radius
and chamfer distances may also be zero. Invalid lengths are omitted individually, without changing
signed thickness, point display size or existing geometry.

Numbers have all their digits and stay in drawing units. Entities, layers, linetypes, text styles, blocks and layouts
keep their handles; vertices, `SEQEND` records and the second piece of a split ARC or ELLIPSE get new ones.
When an ELLIPSE parameter lies outside the first turn, a start and end stored a whole number of turns apart
are written as one whole ellipse with parameters from 0 to 2π, before reducing the endpoint phases.
Names that are empty or used twice in a table are made unique, and all references follow. An entity without a known
layer is normally written to layer `0`. Entities with unread layer references are skipped. In R13/R14 drawings, LINE,
ARC, CIRCLE, POINT, SOLID, TRACE and 3DFACE entities with unresolved nonzero layer references are skipped as
`MissingReference`. A stored null still means layer `0`. A legacy SOLID, TRACE or 3DFACE whose common handle
references cannot all be read is skipped too, because its layer cannot be trusted.
`TEXT`, `ATTRIB` and `ATTDEF` use their resolved text style and the same Unicode escape and placement checks as `TEXT` in
the partial export; an attribute can have an empty value. The sheet viewport has the number 1 also when another viewport
was active last. A hatch stays associative when all its boundary entities are written as one entity each in the same
block. A hatch arc or ellipse that is nearly a whole turn becomes two edges when readback can preserve the opening. A
hatch is skipped as invalid when readers would collapse a short curved edge or move its endpoints too far from their joins,
when a boundary curve has no size, or when a boundary path fills nothing: what it does not trace twice lies on one straight
line. A HATCH boundary or an INSERT or MINSERT insertion point that would not be finite in world coordinates is invalid
too. Control-point splines, including hatch edges, need a nonempty
knot domain. HATCH, INSERT and MINSERT with an ambiguous object-coordinate basis are skipped rather than rotated.
MINSERT requires row and column counts in the DXF signed 16-bit range 1–32767; an invalid array is skipped rather than corrected.
MULTILEADER keeps resolved per-line custom arrowheads, separately from its overall arrowhead.
MTEXT converts Unicode escapes for non-ASCII characters to UTF-8 without changing formatting or literal backslashes.
Escapes for ASCII or control characters that cannot be substituted safely are reported as unsupported.

Both DXF exporters skip R13/R14 single-line text with an invalid, unreadable or unresolved layer reference instead of putting it
on layer `0`; a nonzero reference stays unresolved when no layer records could be read. An explicitly stored null still falls
back to layer `0`. The decoded text remains available in JSON.

`DwgDxfDrawingResult` accounts for every entity record: `Written` (and `WrittenByType`), `Merged` for `BLOCK`, `ENDBLK`,
`VERTEX` and `SEQEND` records represented by a written block or entity sequence, and `Skipped`. Each `DwgDxfSkippedEntity` has
the handle, the type name, a `DwgDxfSkipReason` and a sentence; `SkippedByType` counts them by type and reason. A skipped
entity never stops the export. Skipped are types without a decoder, damaged or inconsistent records, curve-fit and
spline-fit 3D polylines, references to missing blocks, references that make a block contain itself, older copies left
by incremental saves, and deleted entities whose records the file still holds. For multiple decoded copies of an
entity, the handle map identifies the current copy when its offset matches; otherwise the last copy is used.
A recovered entity is classified as deleted only when a complete handle map and a verified owner list both omit it.
In R2013 and R2018 drawings the reader already leaves such entities out of `Entities`, so the result does not count or list
them. The reader is deliberately conservative there and keeps what it cannot prove: an entity of an unlisted or unverifiable
block, a paper entity when a layout in the handle map or `ACAD_LAYOUT` dictionary does not resolve to a sheet whose
list can be checked, and an unlisted `ATTRIB`, vertex or `SEQEND` of a retained `INSERT` or polyline.
Only a layout that resolves to the model-space block is exempt from the sheet check; a `Model` name alone is not enough.
Each slot must name a distinct member of that block or a distinct ATTRIB of that INSERT. A mapped record whose body
could not be decoded can still count, unless its known type, space or explicit owner contradicts the list. An
explicitly empty list is valid.
The block's references must reach the end of its handle stream, and an INSERT's stored SEQEND must belong to that INSERT.
Inconsistent references do not prevent recovery; readable references still determine order.
A 2D POLYLINE with a damaged vertex sequence is still written, with the vertices the reader recovered;
`DwgDocument.Diagnostics` reports it.

Not kept, because the reader does not decode it: dimension styles and multileader styles (dimensions and leaders refer to
a style `Standard`, which has the current dimension variables of the drawing, the current arrowhead blocks and the
dimension text fill colour), multiline styles (so `$CMLSTYLE` is left out), plot settings and plot style objects (so
`$CEPSNTYPE` is left out when it names a plot style by object), MTEXT columns, colour
book names, groups and extended data. A multiline attribute value is written on one line, preserving literal percent runs.

The dimension line and its two extension lines retain their linetypes when the references resolve.
The header uses the exported names in `$DIMLTYPE`, `$DIMLTEX1` and `$DIMLTEX2`; the style `Standard` uses the
matching LTYPE handles (345, 346 and 347). Unresolved references are omitted. For jogged radius dimensions, the
header stores `$DIMJOGANG` in radians and the style stores group 50 in degrees. Missing angles and values
outside the 5–90 degree range are omitted from both.

A spline that has only fit points is written as fit points and tangents. AC1021 has no place for the knot
parameterization that AutoCAD 2013 and later store. The DXF reader of Navisworks assumes chord length, so it
draws a spline with uniform or square-root parameterization with a different shape.

The output was compared with DXF files that AutoCAD saved from the same drawings and was opened in Autodesk Navisworks
Manage 2027. It was not opened in AutoCAD itself.

## Partial DXF export (`DwgIO.Dxf`)

`DwgDxfExporter.Write(document, stream)` writes UTF-8 ASCII DXF (AC1021) for
decoded model-space LINE, POINT, CIRCLE, ARC, LWPOLYLINE, plain 2D/3D POLYLINE, SPLINE, ELLIPSE, RAY, XLINE, 3DFACE, SOLID, TRACE, TEXT and plain MTEXT. It leaves the stream open.
The output includes the standard DXF symbol tables and a default plot style for reader interoperability.
It does not reconstruct layouts, source plot styles or other drawing-wide data; use
`DwgDxfExporter.WriteDrawing` (`dwgio convert`) for whole-drawing export.
The result reports the written count and separate counts for non-model-space,
invalid and unsupported entities. Coordinates stay in drawing units; absent
or unrepresentable insertion units are marked unitless rather than assumed.
The finite non-zero model-space insertion base (`$INSBASE`) is kept as a WCS header point.
It does not shift the exported entities. Default and non-finite bases and paper-space insertion data are omitted.
The model-space `$LIMMIN` and `$LIMMAX` rectangle and `$LIMCHECK` flag are kept together only
when the bounds have finite positive width and height. These are editing limits, not geometry extents or clipping.
The API exposes `LimCheck` and `PLimCheck`; native JSON writes `limCheck` and `pLimCheck` only when true.
Paper-space limits and their check flag are not exported to DXF.
The header also retains valid `$LUNITS` (1–5), `$LUPREC` (0–8), `$AUNITS` (0–4) and
`$AUPREC` (0–8) display settings without rounding geometry or changing its units.
`$CLAYER` keeps the resolved, non-default current layer name when the corresponding layer is exported and not frozen;
missing or unrepresentable values are omitted.
LWPOLYLINE preserves its OCS vertices, elevation, closure, extrusion, bulges, constant width,
complete start/end width pairs, signed thickness and continuous linetype generation. Incomplete width arrays
and vertex IDs are not exported; the centerline Geometry is unchanged.
An LWPOLYLINE whose constant or vertex width is negative or non-finite, whose thickness is non-finite,
or whose width pairs do not match its vertex count is counted as invalid.
3D POLYLINE keeps decoded world-space XYZ vertices and closure; curve-fit and spline-fit 3D polylines
keep their fit marker in `DwgEntity.IsPolyline3dFitted` and are reported as unsupported until their fitted
geometry can be exported. Plain legacy 2D POLYLINE preserves the stored plane, elevation, closure, bulges, signed thickness, default/vertex widths and continuous-linetype flag when its exact vertex and SEQEND sequence is complete. Fitted or unverified legacy sequences remain unsupported.
SPLINE exports open and closed nonperiodic, clamped control-point curves, keeping their original
degree, knots, world-coordinate control points, closure flag and rational weights rather than preview samples.
A closed curve must have equal first and last XYZ control positions. Fit-point and periodic splines are
reported as unsupported; invalid or non-clamped control-point definitions are counted as invalid.
ELLIPSE keeps the world-coordinate centre, major axis and plane, along with the axis ratio
and the start/end parameters in radians. The extrusion is written as a unit direction. Full ellipses use the standard DXF parameter range.
Near-full arcs with nearly coincident parameters are split into two elliptical arcs; a tiny
positive sweep of at most 1e-8 radians is counted as invalid rather than silently discarded by readers.
RAY and XLINE keep their world-coordinate anchors and unit directions as unbounded DXF
entities; they are not clipped to line segments. A missing or unusable direction is counted as invalid.
3DFACE preserves the stored corner order, including the repeated final corner for triangles,
and the invisible-edge flags in world coordinates.
TEXT keeps its stored insertion, alignment and orientation, and uses the DXF Standard text style.
Text with unsafe world placement, including a thickness-displaced anchor, a height or width factor whose glyph
outline would overflow next to the anchor, or an ambiguous OCS basis is counted as invalid.
Carets are escaped, tabs are written as `^I`, and recognized DWG Unicode escapes are written as UTF-8,
so the text reads back unchanged; text whose characters include line breaks or other
control characters is counted as invalid, as is text in which an escape would form a `%%` code or another
escape that the source does not contain. Text longer than 2,049 bytes after encoding is counted as invalid.
ALIGNED and FIT text needs a measurable span between its anchors in both object and world coordinates.
The exporter also checks the fitted scale and outline reach, including slant, for overflow.
MTEXT exports plain paragraph strings, including `\P` line breaks, escaped literal backslashes
(`\\`), escaped braces (`\{` and `\}`), nonbreaking spaces (`\~`), and underline or overline
commands (`\L`/`\l` and `\O`/`\o`), indexed colour commands
(`\Cvalue;`, one to three ASCII digits, 0–256), and true-colour commands
(`\cvalue;`, one to eight ASCII digits, 0–16777215), splitting long text into
250-character DXF chunks without splitting supplementary Unicode characters. It keeps
its world-coordinate insertion, baseline, normal, character height, reference width, attachment and
valid stored direction (1, 3 or 5) and line-spacing style (1 or 2) settings. Other formatting (including the newer
strike-through codes) and control tokens, fields and undocumented spacing or direction codes are counted as unsupported
(`UnsupportedByKind[DwgEntityKind.MText]`) rather than truncated; unsafe or non-finite placement and
invalid layout values are counted as invalid.
Both text types use the DXF Standard style; original fonts, MTEXT columns and block
attributes are not exported.
The finite positive `$LTSCALE`, `$CELTSCALE` and `$TEXTSIZE` header variables are kept.
The API exposes `Thickness` and `PlineWid`; native JSON writes `thickness` and `plineWid` when nonzero
(non-finite values are reported as null). DXF writes finite nonzero signed `$THICKNESS` and finite
positive `$PLINEWID`; existing entities retain their own geometry, widths and thickness.
The API exposes `AngDir`, `MirrText` and `PlineGen`; native JSON emits `angDir`, `mirrText` and
`plineGen` when true. DXF writes explicit on/off values for `$ANGDIR`, `$MIRRTEXT` and `$PLINEGEN`
when a header is available. Existing entity angles, text orientation and linetype generation flags
remain independent of these drawing settings. The UCS-relative angular base is not exported.
The API exposes `OrthoMode`, `FillMode`, `QTextMode` and `PsLtScale`; native JSON emits
`orthoMode`, `fillMode`, `qTextMode` and `psLtScale` only when true. DXF preserves the stored
`$ORTHOMODE`, `$FILLMODE`, `$QTEXTMODE` and `$PSLTSCALE` header flags as zero or one.
These values do not change existing entity geometry, preview rendering or per-layout scaling.
`TraceWid`, `SketchInc`, `FilletRad` and `ChamferA`/`ChamferB`/`ChamferC` are stored
length settings in drawing units. Native JSON writes their camel-case names when supplied (including
zero; non-finite values are null). DXF emits finite positive trace/sketch lengths and finite nonnegative
fillet/chamfer lengths using group 40, without applying them to geometry. Null (not supplied) values
are omitted; the chamfer angle and method are not reconstructed.
`$CELTYPE` is kept only when its nonzero handle uniquely identifies an exported built-in linetype
(BYLAYER, BYBLOCK or CONTINUOUS). Unresolved or custom current linetypes are omitted.
SOLID and TRACE keep their original object-coordinate corners, elevation, extrusion direction,
and signed thickness. The extrusion is written as a unit direction. Near the arbitrary OCS axis cutoff,
the direction moves by about 1e-14 and the corners are re-expressed to preserve their world positions.
If the re-expressed corners are unsafe, the exporter keeps the stored corners only if a DXF reader can
safely reconstruct their world coordinates with the adjusted direction. An entity without a stable direction
or safely representable world corners is skipped and counted as invalid.
When the DWG header is available, the DXF keeps the POINT display mode and
any finite point size. Explicit decoded layer lineweights are written in hundredths
of a millimetre; default or inherited layer lineweights fall back to the DXF default.
Decoded per-entity lineweights preserve explicit values and the standard inheritance settings.
The public `DwgEntity.LineWeight` and native entity JSON `lineWeight` report the stored
assignment in hundredths of a millimetre, including 0, or -1 (BYLAYER), -2 (BYBLOCK),
and -3 (DEFAULT). Unavailable or unrecognized values are null in the API and omitted
from JSON. These are assignments rather than resolved display widths; scene and SVG
rendering are unchanged.

## Scene conversion (`DwgIO.Scene`)

Install `DwgIO.Scene.Adapter` to turn a drawing into a neutral [IOScene](https://www.nuget.org/packages/IOScene)
scene document. The adapter depends on `DwgIO` and `IOScene`. `DwgIO.Scene` includes the adapter and the existing exporter APIs.
The converter produces one model for the drawing. Elements emitted from DWG entities carry the source entity handle
in `SourceId`. By default, block references expand into elements for their contents. Repeated placements of a block
can produce several elements with the same `SourceId`.
The scene includes line, point and triangle geometry and text annotations in metres, supported entity colours on
placements and a report in `DwgSceneResult.Diagnostics`.

| Type | Use |
|---|---|
| `DwgSceneReader` | `Read(path, options?)` opens and converts a drawing file (releasing raw section buffers automatically); `Read(stream, documentName?, options?)` converts a drawing from a stream; `Read(document, options)` converts an already opened `DwgDocument` (which needs `ModelKey`). |
| `DwgSceneOptions` | `LengthUnit` (`mm`, `cm`, `m`, `ft`, `in`; default `m`), `UseDrawingUnits` (prefers `$INSUNITS` when supported), `ModelKey`, and `ReadProgress` (`IProgress<DwgReadProgress>?`). |
| `DwgSceneResult` | The `Document` (an `IOScene.SceneDocument`), `Diagnostics`, element and geometry counters, the applied `MetresPerUnit` and `UnitAssumed`. |

```csharp
using DwgIO.Scene;

var result = DwgSceneReader.Read("drawing.dwg", new DwgSceneOptions { LengthUnit = "mm" });
IOScene.SceneJson.Save(result.Document, "drawing.scene.json");
```

LINE and POINT retain their WCS anchors and signed thickness in the scene. A LINE with nonzero thickness
sweeps a quadrilateral along its extrusion direction (or an extended segment if the surface collapses);
a POINT with thickness becomes a line segment. The displacement follows any enclosing block transform.
Wireframe paper-space viewports project the swept LINE's boundary without its triangulation diagonal.
Other thickness-bearing entity kinds and the model-space SVG preview are unchanged.

The scene validates against the IOScene contract (`SceneDocument.Validate` reports no error) and round-trips through
IOScene JSON with its line, point and triangle topology.

Solid `HATCH` fills preserve islands according to the recorded detection style. Floating viewports project and clip
the fill to the paper viewport. `DwgHatchData.Style` and the drawing JSON `hatch.style` expose that setting.
In the wireframe paper-space projection, `3DFACE` contributes its visible boundary edges, not its triangulation.
Each viewport suppresses projected content on its own frozen layers; model space and other viewports are unaffected.
`DwgLayoutInfo.SheetViewportHandle` identifies the viewport that represents the paper sheet itself. It is null when
that cannot be told, for example when the sheet viewport of an R2000 drawing could not be decoded; every listed
viewport is then projected, and the whole-drawing DXF export numbers none of them as the sheet.
`LastActiveViewportHandle` identifies the last active viewport, which can be a floating viewport. Changing the active
viewport does not change which floating viewports are projected into the sheet.
If freezing leaves a paper-space sheet empty, the sheet remains available with bounds based on its viewports.
`DwgViewportData.FrozenLayerHandles` exposes the host drawing’s stored references. XREF layer overrides are not resolved.
[AutoCAD hatch island detection](https://help.autodesk.com/cloudhelp/2023/ENU/AutoCAD-Core/files/GUID-981679AC-7097-4724-A30D-33F1CAFDD81D.htm)

SVG previews fill unshifted two-colour LINEAR `HATCH` gradients with explicit RGB endpoints at 0 and 1.
The preview uses the stored angle and spans the boundary in the hatch plane. Island detection matches solid
hatches. Other gradient types and scene-based exports still show outlines.
`DwgHatchData.IsGradient` and the optional JSON field `hatch.isGradient` identify
gradient fills. `IsSolidFill` retains the drawing's solid-fill flag, which can
also be set on a gradient. Decoded gradients expose their name, angle (radians), shift,
single-colour flag, tint and ordered colour stops through `DwgHatchData.Gradient`
and the optional JSON object `hatch.gradient`. The stop index, raw packed colour (including method byte) and
additional colour byte are preserved as stored, with RGB exposed as the low 24 bits.

Visible `ATTRIB` labels follow the space of their owning `INSERT`. A dimension without rendered block graphics
uses a label based on its override text or recorded measurement at its text midpoint.

## CLI Exporters (`dwgio`)

`DwgIO.Scene` provides `DwgSceneExport` for OBJ/GLB, `DwgSvgExporter` for SVG and `DwgViewerExport` for standalone 3D HTML.

For legacy POLYLINE_2D, `DwgEntity.Polyline2dFlags` and `Polyline2dCurveType` expose
the raw stored header values, including zero. `Polyline2dVertexFlags` retains complete stored
VERTEX_2D role flags in the same assembled order as coordinates and bulges, including zero entries;
null means unavailable. Native JSON emits the raw header flags when bits other than closure are set,
the curve type when nonzero, and the complete vertex-role list when at least one flag is nonzero.
Fitted geometry is not reconstructed by this metadata.
When the stored vertex list of a POLYLINE_2D is incomplete or inconsistent, the vertices are returned in record order
and `DwgDocument.Diagnostics` reports it.

`DwgEntity.PolyfaceMesh` (`DwgPolyfaceMeshData`) holds the vertices and faces of a POLYLINE_PFACE, and
`DwgEntity.PolygonMesh` (`DwgPolygonMeshData`) the grid settings, vertices and vertex flags of a POLYLINE_MESH.
Vertices are in world coordinates. The indices of a `DwgPolyfaceFace` start at 1; 0 is unused, and a negative index
marks the edge that starts at that vertex as invisible. A smoothed polygon mesh stores control points and surface
points in one list; use `VertexFlags` to tell them apart. Both properties are null, with a diagnostic, when a vertex or
the SEQEND is missing or belongs to another entity, or when a vertex or face without a stored owner is listed by more
than one polyline. `Geometry` stays null. Native JSON has the same data, unrounded, in
`polyfaceMesh` and `polygonMesh`. The polygon mesh layout follows the format specification and was checked with
drawings from one independent writer only. The scene adapter draws complete polyface meshes using referenced
vertices, triangulates quads in a consistent local boundary projection (dominant axis first), or in two distinct planes
sharing the first-to-third corner diagonal for a sharp fold with no valid coordinate projection, and respects
negative outgoing edge indices in paper viewports. Area and winding checks use the stored binary64 coordinates, including after INSERT placement
and conversion to metres. Coplanar overlap after placement is rejected; a planar quad may use its other
locally valid diagonal if rounding collapses or reverses the preferred split. A missing vertex, another repeated index in a
four-slot face or a face without a consistent, nondegenerate triangulation leaves the mesh without scene geometry.
Triangles use a zero fourth index or repeat the third one. The scene adapter also draws complete unsmoothed polygon grids (stored mesh vertices only),
joining adjacent M/N vertices and closing each direction when its flag is set. The same triangulation and placement validation applies.
When neither split of a grid cell survives placement and the ends of one side are at most one binary64 interval apart
at their largest coordinate magnitude, as at a rounded pole, the cell draws the remaining triangle only if the lost
area is negligible after applying the linear part of placement, before coordinate rounding.
Paper viewports show each grid edge without a triangulation diagonal. Smoothed or incomplete grids and standalone SVG are not drawn.
Full DXF export supports both mesh types; the partial DXF command does not.
The vertex records are listed with the kind `Vertex` and without geometry of their own; the scene leaves them out.

For LWPOLYLINE and legacy POLYLINE_2D, `DwgEntity.PolylineExtrusion` exposes the stored extrusion
normal when present. Their `Geometry` arrays retain the OCS vertices, bulges and elevation, and
`PolylineThickness` retains signed thickness in drawing units. `PolylineConstantWidth` exposes the
stored LWPOLYLINE constant width; `LwPolylineLinetypeGeneration` exposes the continuous-linetype setting,
and `PolylineDefaultWidths` exposes the legacy POLYLINE_2D
default start/end pair (X/Y). `PolylineVertexWidths` returns stored pairs in the assembled vertex
order for either kind. The equivalent native JSON fields are `polylineExtrusion`, `polylineThickness`,
`polylineConstantWidth`, `polylineDefaultWidths` and `polylineVertexWidths` (objects with start/end).
The JSON property `lwPolylineLinetypeGeneration` is written only when enabled.
Default plane and zero scalar fields are omitted; incomplete width arrays are not written.
Legacy width data is omitted when entirely zero and does not change centerline geometry.
The SVG exporter projects
LWPOLYLINE and HATCH into the world top view and reports skipped hatches through
`DwgSvgOptions.ReportDiagnostic` when supplied. In the default extrusion plane, SVG retains the
precision of arc radii and endpoints so that short bulged segments keep their shape and fit the viewBox.
Tilted bulged polylines use elliptical arcs in a local coordinate system, with their position applied
by an SVG translation. Projections that collapse to a line include their interior turning points.

For ARC and CIRCLE, `DwgEntity.CircularExtrusion` exposes the stored non-default normal and
`CircularThickness` retains the signed thickness. JSON includes `circularExtrusion` when that normal is
finite and `circularThickness` when nonzero and finite. DXF preserves the thickness in group 39;
scene and SVG still show the base curve, not the extruded surface. The geometry payload keeps the centre and arc angles
in object coordinates. The scene and SVG exporters apply the normal when placing the curve and report
invalid normals that prevent geometry from being exported.

SVG writes projected ARC, CIRCLE and ELLIPSE paths around a local centre, then applies the world
offset as a translation. This preserves narrow arcs far from the drawing origin. Edge-on spans and
spans with coincident local endpoints use line segments through their interior extrema.
Flat arcs also use local coordinates when rounding would erase their radius or the gap between their
endpoints. If the world-coordinate viewBox cannot enclose a local curve at renderer precision,
SVG uses a shared local coordinate system for the viewBox and the drawing.

For SOLID and TRACE, `DwgEntity.SolidExtrusion` exposes the stored non-default normal. The geometry
payload keeps the corners in object coordinates, and JSON includes `solidExtrusion` when the normal is finite.
The scene and SVG exporters transform the corners and report skipped geometry.

Model-space SVG applies the stored oblique angle of single-line `TEXT` and `ATTRIB` labels as a shear
about the text anchor before rotating and projecting the text plane. MTEXT, HTML export and scene
output do not apply oblique text shear.

The CLI uses these exporters and adds a 2D HTML viewer:

- `dwgio drawing.dwg drawing.html` exports the interactive 3D WebGL viewer via [IOViewer](https://github.com/IOExtend/IOViewer). You can also pass `--mode 3d`.
- `dwgio drawing.dwg drawing.html --mode 2d` exports an AutoCAD-style top view. Use `--bg black|slate|light` to set its background.
- `dwgio drawing.dwg drawing.html --mode auto` opens paper sheets or flat linework in 2D. Paper sheets remain selectable when the viewer starts in 3D model space.
- `dwgio drawing.dwg out.obj --unit mm` and `dwgio drawing.dwg out.glb --unit mm` pass `--unit` to the scene converter.
  These direct CLI exports include only model space, including when the drawing has no block or layout tables.
- The scene, OBJ, GLB and HTML commands use metres by default. Pass `--unit auto` to use a supported `$INSUNITS`.
- External DWG references are skipped by default. Library callers can set `DwgSceneOptions.ResolveXrefs = true` to read trusted sibling DWG files by name.
  Names are resolved literally using the filesystem's case rules, without listing the directory. Spellings
  that differ only by case share one cache and cycle key when the files they open have identical content.

## Diagnostics

The library never writes to the console. `DwgDocument.Diagnostics` collects warnings and parse failures from
opening the drawing and explicit section reads. `dwgio inspect` prints the first three messages.

Use `DwgJsonExportOptions.ReportDiagnostic` or `DwgSvgOptions.ReportDiagnostic` to collect warnings during
export. These warnings are reported independently of the document's read diagnostics.

[dwg-example]: https://github.com/LibreDWG/libredwg/blob/ed54d84fd1eed1f63b2fdaff7ea056737d21267e/test/test-data/example_2010.dwg
