# Changelog

All notable changes are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the project follows [Semantic Versioning](https://semver.org/); versions before 1.0 may change the
API between minor releases.

## [Unreleased]

### Added

- Preserve R2010+ legacy 2D polyline vertex identifiers in the native model and JSON.

- Keep the model-space UCS and its elevation together in the partial DXF export.

- Preserve the drawing’s angle base in model-space DXF export, matching whole-drawing conversion.

- Preserve stored MTEXT background and frame settings in native JSON and supported background fills in DXF.

### Changed

- Avoid trying the same suffixes repeatedly when whole-drawing DXF export makes duplicate table names unique. Names and references are unchanged.

- Look up frozen layers by handle in whole-drawing DXF export instead of scanning the layer table for each viewport reference.

- Use about half the memory for drawings with hundreds of thousands of entities: `ReleaseSectionBuffers` also drops the references only the reader needs, rarely used entity data takes space only where it is set, and sheet viewports project the lines of the scene instead of a copy of every segment.

### Fixed

- Omit invalid spline and mesh editing defaults from whole-drawing DXF headers, as in the partial export. Valid settings, including negative `$SPLINESEGS`, are preserved.

- Draw polyface meshes whose triangles repeat the third vertex index in the fourth one, as `3DFACE` does. The scene adapter left such a mesh without geometry.

- Leave the vertex and face records of polyface and polygon meshes out of the scene, as those of other polylines. They counted as content of the paper layout, so a viewer opened an empty sheet instead of the model.

- Keep 2D polyline and HATCH entities with invalid stored extrusion normals in scene metadata without drawing them on an invented default plane; report the omitted geometry.

- Preserve LINE and POINT signed thickness in 3D scene geometry, including INSERT transforms and wireframe sheet projections, instead of flattening them to the base line or point.

- Write non-finite `dimension.actualMeasurement` and `hatch.elevation` as JSON null instead of zero, retaining six-decimal rounding of finite values and reporting the replacements.
- Keep separately named XREF drawings distinct when their filenames differ only by case on a case-sensitive volume.

## [0.8.0] - 2026-12-29

### Added

- Include decoded VIEWPORT placement and references, nonzero SOLID/TRACE thickness, and fitted 3D polyline markers in the full drawing JSON.

- Read R13/R14 block tables, names and base points, and follow validated member links so decoded INSERTs can place supported block geometry (#30).

- Read single-line TEXT, ATTRIB and ATTDEF in R13/R14, with fixture checks for text placement and common entity data (#30).

- Read R13/R14 LINE endpoints, signed thickness and extrusion from their explicit packed-double fields (#30).
- Decode legacy ARC, CIRCLE and POINT geometry, thickness, normal and angles; report invalid boundaries without reading displaced references (#30).
- Keep the geometry of a legacy LINE, ARC, CIRCLE or POINT whose stored size stops inside its body; DXF writers skip entities whose layer was not read instead of writing them on layer 0 (#30). A legacy record whose stored size does not fit the record is undecodable, because no body boundary can be established from it.

- Draw complete unsmoothed polygon meshes in IOScene, respecting M/N closure, block placement and units;
  paper-space viewports show the grid edges without triangulation diagonals.
- Public test drawings for R13 and R14 (AC1012, AC1014), a US Forest Service drawing and a drawing written with
  ACadSharp, and fixture tests of the sections, inventory and classes of R13, R14 and R2000 drawings (#33).
- Draw complete triangular and quadrilateral polyface meshes in IOScene, retaining source identity and units;
  paper-space viewports show only visible boundary edges.
- R13, R14 and R2000 drawings (AC1012, AC1014, AC1015) open instead of failing with
  `DwgUnsupportedVersionException`: the section locators are checked and listed under the section names of
  later releases, and the object map gives the object inventory. R2000 header variables, layers, linetypes, text
  styles, block records, layouts and entities are read too, checked against AutoCAD's DXF of the same drawings,
  including attribute and vertex sequences, MULTILEADER colours and layout names. For R13 and R14 a diagnostic
  reports that linetypes, text styles and blocks are not read, and another that their entity data is not decoded reliably yet.
  R13 and R14 layer names, indexed colours, state flags and linetype references are decoded separately.
  A record that the object map lists and whose checksum is wrong is kept and reported unless another listed
  record contradicts it; `VerifyChecksums` leaves it out (#30).
- Decode polyface meshes and polygon meshes (`POLYLINE_PFACE`, `POLYLINE_MESH`) with their vertices and faces.
  `DwgEntity.PolyfaceMesh` and `DwgEntity.PolygonMesh` hold the data; the JSON export writes it to `polyfaceMesh`
  and `polygonMesh`. Polygon meshes are not drawn yet.
- Open AutoCAD 2007 (AC1021) drawings like the other supported releases: section catalog, metadata, header
  variables, tables, blocks and entities, and every CLI command and export. Bytes damaged within the limits
  of the Reed–Solomon code are repaired and reported in `DwgDocument.Diagnostics`. Files with more than 1024
  sections, with more than 16 MiB of declared section data that no stored page covers, or whose sections
  together declare more than 16 MiB plus 64 times the file length are rejected (#29).
- `DwgDxfExporter.WriteDrawing` writes the whole decoded drawing as ASCII DXF (AutoCAD 2007, UTF-8): header variables,
  tables, blocks, layouts and the entities of model space, paper space and block definitions, including block
  references with attributes, dimensions, leaders, hatches, meshes and viewports. `DwgDxfDrawingResult` lists every
  entity left out with its type, handle and reason. `DwgDxfExporter.Write` and `dwgio dxf` are unchanged (#31).
- `dwgio convert <file.dwg> <out.dxf>` writes the whole decoded drawing as ASCII DXF and reports the reader's
  diagnostics and the skipped entities by type and reason; these alone do not fail the command. A drawing whose
  objects cannot be read ends with exit code 4 and does not replace the target (#31).
- `DwgHeaderVariables.Variables` maps every header variable of R2004 and later drawings by name, and the
  JSON export writes it as `headerVariables.variables`. The reader now also decodes the camera, loft,
  geographic location, frame, interference and shadow variables that R2007 and later store after the
  standard linetypes. `CeTrueColorRgb` / `ceTrueColorRgb` holds a true current colour (#27).
- Raw section extraction from AutoCAD 2007 (AC1021) drawings now repairs damaged bytes in the file header,
  page map, section map and section data, reads the uncompressed `AcDb:Preview`, `AcDb:AppInfo` and
  `AcDb:AppInfoHistory` sections, and restores zero pages that the writer left out. Normal open still
  refuses these drawings (#29).
- `DwgDocument.Linetypes` and `DwgDocument.TextStyles` list the linetypes with their patterns and the text styles.
- `DwgEntity.Layer`, `Linetype`, `EffectiveLinetype` and `LinetypeSource` give the layer and linetype of an entity,
  including ByLayer and ByBlock assignments.
- `DwgBlockInfo.Space` and `DwgEntity.Space` tell model space, paper space and block definitions apart.
- The JSON export lists the block records in `blocks`.
- `DwgEntity.Leader` and the JSON member `leader` give the points, plane, offsets, annotation and dimension style of
  a LEADER.
- MULTILEADER entities are decoded: `DwgEntity.MultiLeader` and the JSON member `multiLeader` give the leader lines,
  the text or block content with its attribute values, and the style values. `Text` holds the text content. They are
  not drawn in the exports yet.
- `DwgEntity.Spline` and the JSON member `spline` give the stored definition of a SPLINE: degree, flags, knots,
  control points, weights, fit points, tolerances and end tangents (#28).
- `DwgDimensionData` gives every stored field of ordinate, linear, aligned, angular, radius and diameter dimensions:
   the points and angles of each variant, the text and block placement, the arrow flips and the dimension style handle.
   The `dimension` object of the JSON export contains them too.
- `DwgHatchLoop` gives the stored boundary of a HATCH: lines, arcs, elliptical arcs, splines or polyline vertices with
  bulges, and the handles of the boundary entities. `DwgHatchData` adds the pattern type, pattern lines, double flag,
  pixel size and seed points. The `hatch` object of the JSON export contains them too, together with the pattern angle
  and scale (#28).
- Arc length dimensions (`ARC_DIMENSION`) are decoded, and scenes draw them from their block.

### Changed

- Avoid formatting ordinary SVG line coordinates twice when a drawing also contains arcs.
- Whole-drawing DXF export avoids formatting and capturing entity text during the handle and validation pass.
- Avoid allocating a separate string for every unchanged character after an escape in full DXF export (#31).

- `DwgEntity.OwnerHandle` is no longer null for entities directly in model or paper space; it gives the handle of
  the block record of that space.
- The vertices of a POLYLINE have the new kind `Vertex` instead of `Unknown`; the meshes have `PolyfaceMesh` and
  `PolygonMesh`.
- Report a 2D POLYLINE whose stored vertex list is incomplete or inconsistent, and an LWPOLYLINE whose number of
  bulges or widths differs from its number of vertices. The geometry is still returned as before, but opening
  such a drawing with `DwgReaderOptions.Strict` now fails.
- An LWPOLYLINE whose vertices or bulges do not fit in its record is reported and left out; previously it could get
  wrong coordinates.
- `DwgHatchData.Loops`, and `hatch.loopCount` in JSON, include degenerate boundary paths, which were left out before.
  Exports still do not draw them.
- `DwgDocument.Open` reads the pages of a file or a seekable stream on demand instead of loading the whole
  input into memory. `ReadSection` now goes back to that file or stream: keep the stream open, and the file
  in place and unchanged, until the last call; otherwise it throws `DwgException`. Before, the stream could
  be closed right after `Open`. Streams that cannot seek and `OpenAsync` still buffer the input (#37).

### Fixed

- Decode R13/R14 INSERT and MINSERT placement, including independent scale factors and array spacing; validate the body and reference boundaries without reconstructing unresolved blocks (#30).
- Decode R13/R14 2D POLYLINE elevation, signed thickness and extrusion explicitly; verify the common references for owner and layer, trust a complete stored vertex sequence when its tail matches the handle stream, and otherwise assemble the vertices in record order (#30).
- Decode the four explicit R13/R14 3DFACE corners and invisible edge flags; retain layer and owner references only when the common references have the expected kinds and no extra bytes follow.

- Decode R13/R14 SOLID and TRACE thickness and extrusion as explicit fields; verify the fixed body boundary before reading layer and owner references.

- Skip MINSERT arrays with row or column counts outside 1–32767 instead of exporting invalid arrays or suppressing valid references in the block graph.
- Skip block references with a zero scale factor during full DXF export instead of emitting invalid INSERT or MINSERT records or guessing a replacement scale.

- Full DXF export keeps the stored model and active paper-space insertion bases in their LAYOUT records as well as the HEADER. The paper-space base is written only to the sheet that the header names as active; a sheet the exporter picks as a fallback keeps an unknown anchor. Other sheet anchors remain unknown; entity coordinates are unchanged.
- Keep nonrectangular viewport clipping references within their own paper-space layout during full DXF export; cross-layout references fall back to the viewport rectangle.
- Preserve polygon-grid pole cells when block placement rounds adjacent corners to the same position.

- Leave an erased entity out of R2013 and R2018 drawing output only when a complete handle map with unique,
  resolved entries omits it and the verified member list of every block that can own it does not name it. An
  entity on a paper sheet that names no owner needs the lists of all sheets, including the active sheet named by
  the mapped block control and layouts named by the handle map or either layout dictionary reference (in the
  named-objects dictionary or drawing header). Entities of unlisted or unverifiable blocks and unlisted sequence
  records of retained INSERTs and polylines are kept, as is every recovered entity of a damaged, missing
  or contradicted map. Owned records of an erased entity are left out with it, and the raw object inventory is
  unchanged. Report incomplete or contradicted maps of these releases rather than using them to infer erasure.
- Read the layout names of R2004 (AC1018) drawings. Layouts appeared as `Layout_<handle>` in
  `DwgDocument.Layouts`, scenes, the HTML viewer and DXF export.

- Apply stored nonunit TEXT and ATTRIB width factors in model-space SVG, including the projected label bounds.

- Preserve subpixel gaps between clipped construction lines and avoid collapsing ARC paths when a
  renderer rounds the integer and fractional parts of path coordinates separately.

- The handle map now ends at its empty end block. Bytes that an earlier, longer map left behind it no longer
  cause false `handle map:` diagnostics (which made `Strict` opening fail), add rows that are not in the map or
  make `DwgHandleMap.Find` throw on a duplicate handle. Block checksums are now verified, and a map without
  an end block is reported.
- Reject R13–R2000 section-locator counts larger than the one-byte ID space, and report out-of-range
  object-map rows even when reading only the catalog. Report invalid or unreadable layer and text-style
  references on R13/R14 TEXT, ATTRIB and ATTDEF without treating stored nulls as errors (#30).
- Preserve sharply folded noncoplanar polyface quads that have no consistent coordinate-plane projection;
  filter winding predicates for scaled and rotated INSERT placements without per-face exact allocations in well-conditioned cases.
- Every record that the handle map lists and whose checksum is valid is now in `DwgDocument.Objects`. The only
  exception is a crafted file that exceeds the limit on checksum work, which is reported. Leftover
  bytes of earlier saves could look like a record, hide listed records behind them and appear as objects or
  entities that do not exist. Records that the map does not list are now kept only with a valid checksum, a
  handle other than 0 and no overlap with a listed record. A listed record with a wrong checksum is kept and
  reported; without a handle map every readable record is. These new diagnostics make `Strict` opening fail
  for such drawings.

- **Behavior change:** `DwgBlockInfo.IsLoaded` was inverted for external references, because the drawing stores
  whether a reference is unloaded. It is now true for a reference that is not marked unloaded and false for an
  unloaded one, so code that negated the old value must stop doing so. Other blocks still report false.
- Decode SPLINEs defined by fit points. They were left out of `DwgDocument.Entities` with a diagnostic, or in
  older drawings listed with an empty curve. Scenes and SVG show them as straight segments through the fit
  points, and DXF export reports them as unsupported (#28).
- Leave out an ELLIPSE or SPLINE whose data runs past its record or has implausible counts, or a SPLINE of an
  unknown form, with a diagnostic, instead of decoding unrelated bytes or an empty curve.
- Draw clockwise elliptical edges of hatch boundaries on the correct side; the boundary jumped to the mirrored arc.
- Leave out a HATCH with an unknown boundary edge type or an implausible count, with a diagnostic, instead of decoding
  unrelated bytes. Damaged fields after the boundary, and boundary references that cannot be read, are now reported; the
  boundary is kept, but opening such a drawing with `DwgReaderOptions.Strict` fails.

- Report a diagnostic for a damaged `AcDb:RevHistory`, `AcDb:AuxHeader`, `AcDb:Template` or
  `AcDb:AppInfoHistory` section that was read without one: stored pages shorter than the declared size, a
  cut-off R2018 auxiliary header, a missing auxiliary header marker, an undefined unit system or a
  signature cut short. `DwgAuxHeader.Handseed` no longer includes the educational plot stamp (#36).

- Decode the `AcDb:Template` description as UTF-16 in R2007 and later drawings so `$MEASUREMENT`
  reads the stored unit system instead of bytes from the description.

- Leave out the replaced copies of layers in drawings that were saved incrementally, and take the layer name and
  colour of an entity from the current copy.
- Leave out the replaced copies of entities and layouts in such drawings, so `DwgDocument.Entities`,
  `DwgDocument.Layouts` and the JSON, scene, SVG and DXF exports no longer show outdated geometry beside the
  current one.
- Read external references completely; in AutoCAD 2004 drawings such a block could be missing from
  `DwgDocument.Blocks`.
- List the entities of a block correctly in `DwgBlockInfo.OwnedEntityHandles` for AutoCAD 2010 and later
  drawings; the list started with the BLOCK entity and missed the last two entities. In drawings with several
  sheets, the last two entities of the active sheet could therefore be shown on another one.
- Resolve the block of an INSERT, MINSERT or DIMENSION with its own plot style in AutoCAD 2010 and later
  drawings; previously it pointed to another object, so scenes left the block out. The attribute and
  vertex lists of such entities are read correctly too, so a polyline keeps its stored vertex order.

- Preserve R2007 MTEXT indexed colour changes in DXF; malformed commands remain unsupported.

- Preserve complete 24-bit MTEXT true-colour changes in R2007 DXF without rewriting the stored text.
  Out-of-range and incomplete colour commands remain unsupported.

- Take the entity flag of every fixed object type from one table instead of a code range.
  Reserved codes are now named `RESERVED_XX` (code 0 is `UNUSED`), a class entry numbered
  below 500 no longer changes a fixed type, `objects.byTypeName` in JSON adds up types that
  share a name instead of repeating the key, and entity diagnostics name the type (#20).

- Report inconsistent `AcDb:Classes` lists in `DwgDocument.Diagnostics`: repeated or out-of-range class
  numbers, data left after the declared entries, an impossible maximum class number and a missing string
  stream. `DwgDocument.ReadClassTable` and `dwgio classes` now reject a maximum class number of 1 to 498
  instead of returning an empty list.

- Keep the stored insertion and alignment points of justified TEXT, ATTRIB and ATTDEF available
  in the API and JSON, list their text and attribute data in `dwgio entities --json`, and show
  annotation samples in `dwgio inspect`, one line per entity.

- Turn MTEXT column and dimension breaks and caret control codes into plain text, keep
  multibyte character escapes, and drop the stray space in caret tolerance stacks.

- Preserve MTEXT underline and overline commands in DXF without changing paragraph layout;
  strike-through and other rich formatting remain unsupported.

- `$CECOLOR` of R2004 and later drawings is the colour the header stores (256 = BYLAYER for a default
  drawing), not the unused index 0.

- `$CELWEIGHT` uses the codes AutoCAD writes (29 = BYLAYER, 30 = BYBLOCK, 31 = DEFAULT) and gives an
  explicit lineweight in hundredths of a millimetre instead of its table index. Before, AutoCAD drawings
  with BYLAYER read as DEFAULT.

- A header whose string stream ends early, or that ends before the R2007 and later tail is complete, now
  produces a diagnostic instead of empty strings or partial values.

- `inspect` prints `Current layer: not set` when the header stores no layer reference.

- Preserve literal MTEXT escapes for backslashes, braces and nonbreaking spaces in DXF,
  including across Unicode chunk boundaries; other formatting remains unsupported.

- Read object text whole in AutoCAD 2007 and later drawings when the record holds 2,047 or more
  UTF-16 characters; previously such text could be decoded as a fragment.

- Preserve stored trace width, sketch increment, fillet radius and chamfer distances/length in
  the API, native JSON and DXF without changing existing geometry.

- Retain stored orthogonal input, fill, quick-text and paper-space linetype-scaling flags in the API,
  native JSON and DXF header without changing geometry or preview rendering.

- Preserve angular direction, text mirroring and default continuous polyline linetype
  settings in the API, native JSON and DXF without changing existing entities.

- Read the drawing's default thickness and polyline width in the API and native JSON;
  preserve valid non-default values in DXF without altering existing entities.

- Preserve the model-space grid limits and limits-checking setting in DXF without clipping existing geometry;
  expose model and paper-space check flags in the API and native JSON.

- Preserve valid linear and angular display formats and precision and the resolved current layer
  in DXF; existing geometry and insertion units are unchanged.

- Preserve the finite non-zero model-space insertion base in DXF so subsequent drawing
  insertion keeps the anchor without shifting source coordinates.

- Preserve finite positive linetype scales and default text height, and a resolved built-in current
  linetype in DXF, independently of existing entity scales and heights.

- Use stored exact horizontal MTEXT line spacing for SVG line breaks, including blank
  rows, attachment and viewport bounds; other layout modes retain the preview approximation.

- Preserve MTEXT drawing direction and line-spacing settings in the public model and native JSON
  without changing preview layout or existing geometry offsets.

- Preserve the stored entity invisibility flag in native JSON and `dwgio entities --json`
  without filtering hidden geometry or conflating it with inherited layer visibility.

- Expose decoded per-entity lineweights in the public model and native JSON, preserving
  explicit and inherited assignments while leaving DXF and display geometry unchanged.

- Preserve finite positive non-default per-entity linetype scales in native JSON and DXF group 48,
  including assembled legacy polylines. Custom linetype patterns remain unsupported.

- Preserve stored POINT display rotation in the API, native JSON and DXF group 50; WCS positions and preview rendering are unchanged.

- Preserve continuous linetype generation for LWPOLYLINE in the API, JSON and DXF; centerline geometry is unchanged.

- Preserve stored POLYLINE_2D header flags, curve type and ordered VERTEX_2D role flags in the API
  and native JSON; fitted geometry and centerline exports are unchanged.

- Preserve stored legacy POLYLINE_2D default and per-vertex width pairs in native JSON and the API,
  in assembled vertex order, without changing centerline exports.

- Native JSON preserves the 2D polyline plane and signed thickness, plus LWPOLYLINE constant and
  per-vertex widths. Legacy polyline thickness survives vertex assembly; centerline exports are unchanged.

- Preserve ARC and CIRCLE signed thickness in DXF and native JSON without changing their base curves.

- DXF and native JSON exports preserve LINE and POINT signed thickness and extrusion direction without changing their WCS positions.

- Preserve decoded per-entity lineweights in DXF export (#31).
- Preserve constant and per-vertex widths and signed thickness of LWPOLYLINE entities in DXF export (#31).

- Decode multiline `ATTRIB` and `ATTDEF` records of AutoCAD 2018 and later drawings, which failed with a
  packed double error: tag, prompt and the value of the embedded MTEXT are read, and `PlainText` drops
  its formatting codes.

### Added

- Expose INSERT/MINSERT placement and array layout as `DwgEntity.Insert`, their ATTRIB entities as
  `DwgEntity.Attributes`, and the referenced or stored block name as `DwgEntity.BlockName` (numbered,
  such as `*U25`, for an anonymous block). A block record, ATTRIB or SEQEND that cannot be found, or a
  SEQEND owned by another entity, is reported in `DwgDocument.Diagnostics`. Native JSON writes them as
  `block`, `insert` and `attributes` on each INSERT and MINSERT (#25).
- Export plain MTEXT paragraphs with their WCS anchors, orientations and stored paragraph layout in DXF, including long Unicode text using group 3/1 chunks.

- Export closed nonperiodic clamped control-point SPLINE curves with the native closure flag and weights (#31).

- Export plain legacy 2D POLYLINE sequences to DXF with stored plane, bulges, widths, thickness and linetype generation (#31).

- Export open, clamped control-point SPLINE entities to DXF with their native knots, control points and weights, not sampled polylines.

- Read the class table without decoding objects with `dwgio classes` or `DwgDocument.ReadClassTable`, including supported AutoCAD 2007 class sections.
- Inspect stored DWG header variables without opening drawing objects, including supported AutoCAD 2007 files.

- Extract supported raw sections from AutoCAD 2007 (AC1021) files with `dwgio extract` or `DwgDocument.ReadRawSection`. Normal open and entity export still require a supported drawing version.

## [0.7.0] - 2026-12-19

### Added

- Report stored model-space extents and the current layer in `dwgio inspect` (#27).

### Fixed

- Opening a DWG with `ReadSectionMap = false` no longer allocates a buffer the size of the drawing.

- Leave room for wide Latin capitals in model-space SVG labels instead of clipping them at the viewBox.

- Project tilted and inverted MTEXT planes in model-space SVG without moving their drawing-coordinate anchors.
- Avoid copying the whole input when opening a DWG whose read buffer already matches its exact byte length.
- Keep the projected model view in HTML paper-space sheets when only its viewport frame layer is off or frozen. Inactive viewports remain unprojected.
- Recover missing ATTRIB owners from the stored INSERT/MINSERT attribute handle list (R2004+), so previews apply the insertion’s visibility to its attached labels.
- Model-space SVG preserves distant HATCH contours, holes and supported linear gradients without rounding away nearby vertices.
- SVG previews preserve blank rows and vertical alignment in multiline text.
- Diagonal MTEXT fractions now use a slash in plain text and exports instead of exposing the formatting separator `#`. The original formatted text is unchanged.
- Sheet viewports no longer emit zero-area solid HATCH fills when the hatch is viewed edge-on. The hatch outline remains visible, and model-space fills are unchanged.
- JSON export: a header variable that holds NaN or infinity (`ltScale`, `textSize`, `pdSize`, `ceLtScale`, `dimScale` and the components of the insertion base, extents and limits) is written as `null` and reported once through `DwgJsonExportOptions.ReportDiagnostic`, as entity geometry already was. Before, `Utf8JsonWriter` threw on the value and the whole export failed. Finite values are written unchanged.
- Repeat visible MINSERT attributes across the block array in scene and HTML exports, with rotated spacing and no extra text scaling.
- HTML previews honor globally off and frozen layers, including layer-0 block inheritance, without filtering the neutral scene by default.
- SVG export leaves room for thick custom strokes, including round end caps and mitered corners, instead of cutting them off at the viewport edges.
- R2004 (AC1018) object records: read the 32-bit object size that R2000–R2007 store after the type code (ODA 20.1), so object handles, entity fields and the trailing handle stream (owner, layer, block) are found. Entities now read material and shadow flags only from R2007 on. Before, every R2004 object after the type was shifted by 32 bits and entities decoded as garbage or not at all.
- SVG export skips individual 3D polylines, splines, leaders, SOLID/TRACE and 3DFACE entities whose projected coordinates overflow at the requested scale, reporting them without discarding valid geometry.
- R2004 (AC1018) LAYER and BLOCK_RECORD records: always read the xref index that table records before R2007 store after the 64-flag (ODA 20.4). It was skipped whenever the 64-flag was set, which shifted the flags, colour and handles of most layers: an AutoCAD 2025 drawing saved as R2004 gave 7 of 21 layers, all with wrong values, and entities without layer names. R2010 and later drawings decode as before.
- Model-space SVG skips entities on globally off or frozen layers and excludes them from the drawing bounds. Locked, non-plottable and viewport-only flags do not hide a layer in this preview. A block attribute on layer `0` follows the insertion layer. Freezing the insertion layer hides all of its attributes.
- `AcDb:Header`: read the variables in the documented order (ODA specification, header variables section). The handle references (`$CLAYER`, `$TEXTSTYLE`, `$CELTYPE`, `$DIMSTYLE`, `$CMLSTYLE`) and the paper-space block come before the model-space block. Before, `ExtMin`/`ExtMax`/`LimMin`/`LimMax` of R2010 and later drawings held the paper-space values (`$PEXTMIN`/`$PEXTMAX`/`$PLIMMIN`/`$PLIMMAX`), `InsBase` was misaligned, and an AutoCAD R2004 drawing gave no header at all ("AcDb:Header string of 39296 bytes exceeds remaining bits"). The GUIDs are now read at their place instead of being searched for. The second 32-bit size word of the section is expected only for R2010/R2013 with a maintenance version above 3, and for R2018. R2007 and later headers also honor the extended string-stream length (#27).

- R2004 (AC1018) `AcDb:SummaryInfo`: string byte counts include the NUL terminator, as in the ODA specification, and the text is decoded with the drawing codepage instead of UTF-8. Before, an AutoCAD R2004 drawing gave no summary at all ("does not match any known string layout"), and `primitives-ac1018.dwg` gave a title of one NUL character and no dates.
- The DWG codepage at file offset 0x13 maps every documented value 0–44 to its encoding, for example 27 = DOS 866, 31 = GB2312, 34 = Hebrew, 37 = Thai and 44 = Vietnamese. Values outside the table, which were silently decoded as Windows-1252, still decode as Windows-1252 and now add a diagnostic. `DwgFileHeader.CodepageName` names every value in the table.

### Added
- Summarize recognized `AcDb:AppInfoHistory` lists without exporting their embedded property data (#36).
- `DwgHeaderVariables.PInsBase`, `PExtMin`, `PExtMax`, `PLimMin`, `PLimMax` (paper space), `HyperlinkBase`, and `Handles` (`DwgHeaderHandles`: table control objects, named object and other root dictionaries, `*Model_Space`/`*Paper_Space` block records, the `ByLayer`/`ByBlock`/`Continuous` linetypes and the current layer, styles and material), also in the JSON `headerVariables` object (#27).
- `test-files/public/primitives-ac1018.dwg`, an original R2004 drawing written by ACadSharp 3.8.35, checked by the public primitives test.

## [0.6.0] - 2026-12-06

### Added
- Model-space block references, paper-space sheets and clipped floating viewport geometry in scene and HTML exports (#78).
- Solid hatch fills, dimension labels and visible block attributes in scene exports (#79).
- Public fixture drawings for AutoCAD 2010, 2013 and 2018 (#67).
- `TEXT` (`0x01`) and `MTEXT` (`0x2C`) decoding (`DwgEntityKind.Text`, `DwgEntityKind.MText`, `DwgEntity.Text`, `DwgEntity.PlainText` formatting stripper) and text rendering across `DwgJsonExporter`, `DwgSvgExporter`, `dwgio inspect`/`entities`, and the 2D HTML viewer.
- `LAYER` (`0x33`) table decoding (`DwgLayerInfo`, `DwgDocument.Layers`, `DwgReaderOptions.ReadLayers`) and entity `LayerHandle` / `LayerName` / `EffectiveColorIndex` / `EffectiveTrueColorRgb` `BYLAYER` colour resolution across `DwgIO`, `DwgIO.Scene`, JSON export, SVG, `dwgio inspect` and the 2D HTML viewer (with interactive layer visibility chips).
- `--unit auto` reads a supported `$INSUNITS` for scene, OBJ, GLB and HTML exports. These commands default to metres.
- `AcDb:Header` parsing (`DwgHeaderVariables`, `DwgInsUnits`, `DwgPoint2D`, `DwgPoint3D`, `DwgDocument.HeaderVariables`, `DwgReaderOptions.ReadHeader`) exposing `$INSUNITS`, `$MEASUREMENT`, extents/limits, units formatting, point style (`$PDMODE`/`$PDSIZE`), linetype/text/dim scales, timestamps, `$HANDSEED`, and GUIDs in JSON export, `dwgio inspect`, `DwgSceneOptions.UseDrawingUnits` and the 2D HTML viewer.
- `AcDb:Classes` parsing (`DwgClassInfo`, `DwgDocument.Classes`, `DwgReaderOptions.ReadClasses`) resolving class names (codes 500+) and `IsEntity` flags in `DwgObjectInfo`, JSON export and `dwgio inspect`.
- Entity geometry decoding for `LWPOLYLINE` (including bulges and elevation), `ELLIPSE`, `SOLID`/`TRACE`, `3DFACE`, `RAY`, `XLINE` and 24-bit `TrueColorRgb` across `DwgIO`, `DwgIO.Scene`, SVG and the 2D AutoCAD HTML viewer.
- `DwgReaderOptions`: `Strict`, `MaxFileBytes`, `MaxSectionBytes`, `MaxDecompressedBytes`, `MaxObjectCount`,
  `ReleaseSectionBuffers`, `Progress` (`IProgress<DwgReadProgress>`), and `DiagnosticOutput` (`TextWriter?`).
- `DwgDocument`: `SourcePath`, `OpenAsync` (path and stream overloads), `ReleaseSectionBuffers()`, `SaveJson` and `ToJson`.
- `DwgExitCodes` public constants matching the CLI exit codes.
- `DwgSceneReader.Read(Stream, ...)` and `DwgSceneOptions.ReadProgress`.
- Standalone IOViewer HTML with a top-down 2D mode (`--mode 2d`), Black / Slate / Light themes (`--bg`),
  and automatic 2D mode for paper sheets or flat drawings (`--mode auto`). HTML defaults to the 3D view.
- `--unit` support on direct `.obj`, `.glb` and `.html` CLI exports, and input/output collision checks across CLI commands.

### Changed
- Updated package dependencies to `IOScene` `[0.1.2, 0.2.0-0.0)`, `IOScene.Formats` `0.1.0-preview.2` and `IOViewer` `0.4.4`.

### Fixed
- Direct CLI exports to OBJ and GLB include only model space, including drawings without block and layout tables (#81, #82).
- MTEXT plain text and scene annotations remove recognized paragraph properties and preserve semicolons and text following malformed commands (#83, #84).

## [0.5.0] - 2026-11-20

### Added
- `DwgIO.Scene.Adapter` provides scene conversion with only DwgIO and IOScene as dependencies.
  The `DwgIO.Scene` package retains its export API and forwards the existing conversion types.
- JSON and SVG export options expose a `ReportDiagnostic` callback for export warnings.
  Document diagnostics cover DWG reads.
- CI builds the native engine and scene adapter with `BuildNativeCoreOnly` enabled.
- CI runs the tests on Linux and macOS as well as Windows (both target frameworks), replacing the Linux
  build-only job (#34).
- `test-files/public`: the folder for committed redistributable test drawings, with the origin and licence
  recorded next to each file; the fixture search includes it, so a committed drawing turns the skipped
  fixture tests into real runs in CI (#33, infrastructure — the drawings themselves follow).
- `DwgDocument.Open(Stream, documentName?, options?)`: a drawing can now come from a stream (a network
  handle, an archive entry, an already-open file). The stream is read to memory once, so the results are
  identical to `Open(path)` on the same bytes; the unsupported-version message names the source (#37, first
  step — reading data pages on demand remains open).
- `AcDb:RevHistory`, `AcDb:AuxHeader` and `AcDb:Template` parsing exposes the revision values, auxiliary
  header and template description on `DwgDocument`, in JSON and in `dwgio inspect`. The undecoded
  `AcDb:AppInfoHistory` section is exposed as decompressed bytes, with its size in JSON and CLI output (#36).
- Fixed object type names are available in `DwgObjectInfo.TypeName`, `dwgio inspect` and the JSON
  `objects.byTypeName` field. Existing `objects.byType` keys are preserved (#20, fixed types only).
- `dwgio --version` and `--help` (and `-v`/`-h`) print the version and the usage with exit code 0; an unknown
  option still exits 1 (#18).
- `dwgio entities <file.dwg> [--type LINE,CIRCLE] [--json]` lists decoded entities one line each or as a JSON
  array, with the type filter validated against the known type names (#19). The JSON export writes to standard
  output when the target is `-` (#19).
- `DwgSceneReader` converts a drawing into a neutral [IOScene](https://www.nuget.org/packages/IOScene) scene
  document, the shared scene model of the IOExtend tools. One element per decoded entity with the handle as
  `SourceId`, line and point geometries scaled to metres (`DwgSceneOptions.LengthUnit`), ACI colours on the
  placements and a conversion report (`DwgSceneResult`). The scene passes the IOScene structural validation and
  round-trips through the IOScene JSON format.
- `dwgio scene <file.dwg> <out.json> [--unit mm|cm|m|ft|in]` writes the scene document.
- `DwgSceneExport.SaveObj`/`SaveGlb` write a drawing to Wavefront OBJ (with an adjacent MTL colour library,
  written as a pair) and binary glTF (GLB) through the IOScene writers; `dwgio drawing.dwg out.obj` and
  `dwgio drawing.dwg out.glb` dispatch by extension. These exporters use `IOScene.Formats` 0.1.0-preview.1.
- `DwgSvgExporter` and `dwgio svg <file.dwg> <out.svg> [--scale n]` draw model space to SVG (#32): LINE,
  CIRCLE, ARC and POINT in the top view with the y axis up, in their ACI colours, inside a view box that
  contains every exported entity. Polylines, curves and text follow as the core decodes them.
- `DwgViewerExport.SaveViewer` and `dwgio drawing.dwg out.html` write a standalone interactive 3D HTML viewer
  (the IOViewer WebGL runtime embedded with the IOScene scene document; no server, no external scripts).
- `dwgio inspect` is written through a `TextWriter`, so the report is testable directly.

### Fixed
- Preview extraction maps image offsets through the section pages, wraps bare bitmaps and keeps WMF images
  identified as WMF (#10).
- `AcDb:AppInfo` entries are decoded by identifier, including when the producer writes them out of order (#11).
- Section reads accept the small trailing size discrepancy found in real drawings and preserve section diagnostics (#12).
- JSON exports write non-finite geometry values as `null`. File replacement preserves existing access rights (#9).
- `DwgAppInfo.Product` is filled from the product XML's `name` attribute ("AutoCAD", "AutoCAD LT",
  "Teigha(R)", ...), so `dwgio inspect` and the JSON export name the product instead of an empty string (#35).
- `dwgio preview` exits with code 5 when the drawing has no thumbnail, distinct from the parse-error code, and
  reports a mismatch between the requested output extension and the image kind on standard error instead of
  keeping both silent (#14).
- Encrypted sections (encryption flag 1) are reported in `Diagnostics` and by `dwgio inspect` (the section
  table marks them) instead of being skipped silently; decrypting them remains out of scope (#38).
- Object stream: after a gap (a zero run or a broken record) the object walk resynchronises at the next
  handle-map offset instead of stopping, and every early stop or skipped gap is reported in `Diagnostics`; the
  inventory-versus-handle-map difference is reported as well, and `DwgHandleMap.Parse` reports truncated blocks
  and drops negative offsets with a diagnostic (#13).
- Fixture tests skip drawings of an unsupported version and count them in the skip reason, so one AC1021 file
  in the fixture folder does not fail every test (#17).
- Entity colour: the DXF 62 index takes the low 9 bits of the stored colour value, so BYLAYER (256) is reported
  as 256 and not as 0 (which also means BYBLOCK) (#40). The JSON export writes `colorIndex` for BYBLOCK and
  BYLAYER so they are distinguishable.
- `dwgio` formats counts and byte sizes invariantly; the output no longer follows the machine's digit grouping
  (#15).
- `dwgio inspect` always prints the diagnostic total and the first diagnostics, whether or not any entity was
  decoded (#16).
- Packed 16-bit and 32-bit integers in their full-width form are read little-endian. They were read with their bytes
  reversed, so entity records that store a colour, extended data size or reactor count in that form were decoded from
  the wrong bit position and failed or gave NaN or absurd coordinates (#7).

## [0.4.0] - 2026-11-11

### Added
- Entity decoding: common entity data (extended data chain, graphics preview, entity mode, reactors, colour,
  linetype scale, visual styles, invisibility, lineweight) and geometry bodies for LINE, CIRCLE, ARC and POINT.
- `DwgDocument.Entities`: decoded entities with geometry; exposed in the JSON export
  and in `dwgio inspect` (entity-kind counts and sample coordinates).
- Bit-packed primitives: packed 32- and 64-bit integers, packed doubles, doubles stored as a patch of a default
  value, unpacked doubles and single bits; corrected the 2-bit tags of packed shorts (tag 11 = 256) and packed
  integers (tag 00 = full 32-bit value).
- Banner and logo redrawn.
- Contributing guide, security policy, code of conduct, issue and pull request templates, Dependabot configuration
  and a description of the private test fixtures (`docs/test-fixtures.md`).
- Documentation site built with docfx: getting started, public API and the generated API reference.

### Changed (breaking)
- Only the types listed in `docs/public-api.md` are public. The container reader, cipher, checksums, decompressor,
  bit reader and section parsers under `DwgIO.Internal` are now `internal`, and so are the `Parse` methods of the
  header and handle map types and `DwgVersionInfo.FromMagic`.
- The file header, container header, handle map and object types moved to `DwgIO.Model`, and the JSON exporter and
  its options to `DwgIO.Json`. `DwgDocument.CommonHeader` is now `FileHeader` and `DwgDocument.Header` is now
  `ContainerHeader`.
- Property names of the header, handle map and section types and the matching JSON export keys changed to clearer
  names; the current names are listed in `docs/public-api.md` and the generated API reference.
- The JSON `type` value and `DwgEntity.TypeName` use AutoCAD entity names for 3D faces, 3D solids, 2D and 3D
  polylines and vertices, and table names for block records, layers, text styles and linetypes.

### Changed
- The NuGet package icon lives in each project folder (`src/DwgIO/icon.png`, `src/DwgIO.Cli/icon.png`).
- Tests that need real drawings are reported as skipped, with a reason, when no drawing is available, instead of
  passing without running.
- `THIRD-PARTY-NOTICES.md` carries the Autodesk trademark notice and is included in the NuGet packages.
- README and changelog describe the file format in the project's own words.
- CLI help lists the `preview` command; error messages no longer cite external documents.
- Fixture tests look for drawings in `DWGIO_TEST_FILES` and in a `test_files` folder (each folder and one level of
  subfolders) and run on .NET 8 as well as .NET 10.
- Packages include Source Link.

### Fixed
- Crafted files can no longer cause huge allocations, integer overflow in bounds checks or crashes with exceptions
  other than `DwgException`: declared section sizes are checked against their page count, page size and the largest
  array before allocation; each page is limited to the section's page size; section buffers and decompressed pages of
  one document together are limited to 8 GiB; section-map entry and page counts are checked against the map before lists are sized; preview
  image ranges, page payload sizes and SummaryInfo dates are range-checked; pages past the section end are no longer
  decompressed; page checksums are computed only when `VerifyChecksums` is set.
- The decompressor no longer reads a stale buffer when the output grows during an overlapping back-reference, and it
  presizes its output only up to 1 MiB instead of trusting the size declared in the file.
- `DwgDocument.Open` and `ReadSection` report malformed data as `DwgException` (with the original exception as
  `InnerException`), and the best-effort section readers record such failures in `Diagnostics`.

### Known limitations
- Some entity bodies are not decoded yet; they are recorded in `DwgDocument.Diagnostics`.

## [0.3.0] - 2026-11-11

### Added
- Handle map parsing (`AcDb:Handles`): each block starts from an absolute handle/offset pair followed by
  variable-length deltas; a truncated tail is tolerated. `DwgDocument.HandleMap` and `Find(handle)`.
- Object stream inventory (`AcDb:AcDbObjects`): sequential walk of the object records
  (size, handle-stream bit count, type, handle, payload, CRC).
- Metadata parsers: `AcDb:AppInfo` (the AutoCAD 2007 and later layout: UTF-16 strings
  whose length includes the terminating NUL, build version from the ProductInformation XML), `AcDb:FileDepList`
  (features and file dependencies), `AcDb:Preview` (BMP, WMF and PNG extraction).
- AutoCAD codepage mapping (29 → 1251, 30 → 1252, 38 → 932, ...) for legacy 8-bit strings.
- `DwgDocument.Diagnostics`: best-effort parse failures are collected instead of
  silently swallowed.
- CLI: `dwgio preview <in> <out>` extracts the embedded thumbnail; `inspect` now shows
  summary info, app info, preview, file dependencies and the object-type histogram.

### Fixed
- The bit-level payload of an object record starts at the handle-stream bit count, after the size field;
  the sequential walk mis-read object types on R2010 and later files.

## [0.2.0] - 2026-11-11

### Added
- CRC verification: file-header CRC-32 validation (`R2004Header.HeaderCrcValid`)
  and data-page header and payload checksum verification via `DwgReaderOptions.VerifyChecksums`.
- `DwgSummaryInfo` parsing (`AcDb:SummaryInfo`): title, subject, author, keywords, comments,
  last saved by, revision, hyperlink base, custom properties, and Julian-date-based
  created/modified UTC timestamps. Surfaced in the JSON export and in `dwgio inspect`.
- Branding: pixel-art banner, logo and icon (red Dwg and sky-blue IO); `icon.png` is the NuGet package icon.

## [0.1.0] - 2026-11-11

### Added
- Version detection for DWG releases AC1012 (R13) through AC1032 (R2018).
- Container reader for the AutoCAD 2004 and later releases AC1018, AC1024, AC1027 and AC1032:
  XOR-masked file header (key stream from the Visual C++ `rand()` generator, seed 1), page map,
  section map, and data pages with XOR-masked headers.
- Decompression of section data with 1-based back-reference offsets, as AutoCAD-written files store them,
  overlapping back-references, and limits against decompression bombs.
- `DwgDocument` API: `Open`, `ReadSection`, version info, named-section catalog.
- CLI `dwgio`: `inspect` (version and section table), JSON export, section `extract`.
- Unit tests for the cipher, decompression and version detection, plus optional smoke tests that run on
  drawings in the folder named by `DWGIO_TEST_FILES`.
