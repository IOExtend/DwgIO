# Redistributable test drawings (#33)

These small DWG drawings exercise every release from R13 to R2018 in CI on Windows, Linux and macOS.

## AutoCAD-saved drawings

| Drawing | DWG release | File in the source repository | SHA-256 of the committed file |
| --- | --- | --- | --- |
| `autocad-basics-ac1018.dwg` | AC1018 (2004) | `basics-2004.dwg` | `7fb895fd22d058a2376805bf6cb05ca0519f9747f2ff86a1a112b1c559b8dca6` |
| `autocad-basics-ac1021.dwg` | AC1021 (2007) | `basics-2007.dwg` | `dfbd0dbde722925f7cc138cdad8fab5f8c136afd50a94f04b100a4c7d6e8cc1e` |
| `autocad-basics-ac1024.dwg` | AC1024 (2010) | `basics-2010.dwg` | `73e298a5a0fbc77b8f00df3ba29c5f21356b51835e836176c4ecc7e896172b63` |
| `autocad-basics-ac1027.dwg` | AC1027 (2013) | `basics-2013.dwg` | `e35e557e1cd407133031aa1afb3c879fd93465b01aaff785e76b4101907a30bf` |
| `autocad-basics-ac1032.dwg` | AC1032 (2018) | `basics-2018.dwg` | `b5671676f7669d6f8352915ebbc8452d760da453a80fc96afd4a277b12e3d4c5` |

**Origin:** modified copies of the drawings in
[005SNN/omd-test-drawings at `5f87134`](https://github.com/005SNN/omd-test-drawings/tree/5f87134a0989ece1da587f134b53192d146ed7b1),
drawn on purpose as test data in AutoCAD LT 2027 for Mac on 2026-11-29. The repository states that nothing in it
comes from a real job. **Author:** GitHub user [005SNN](https://github.com/005SNN).

**Licence:** [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/legalcode), public domain, no attribution
required. The source README says: "Released into the public domain under **CC0 1.0** (`LICENSE`): use them for
anything, no attribution needed."

**Contents:** one drawing saved in five releases, in millimetres, layers `0` and `Defpoints`. Model space holds:

- three INSERTs: block `PLAIN` at (20, 20) and at (50, 20) with scale 2 and rotation 30°, block `TAGGED` at (90, 20)
  with attribute `MARK` = `B7` at (97, 18.5);
- five LWPOLYLINEs, the last one from (120, 100) to (160, 100) widening from 1 to 3;
- two HATCHes (`ANSI31` and `SOLID`) and two DIMENSIONs (linear 60, aligned about 67.082);
- TEXT `BASIC TEXT 2004` at (0, 190) and MTEXT `BASIC MTEXT` at (80, 195), both of height 5 (the text is the same
  in every release).
- the layouts `Model`, `Layout1` and `Layout2`.

The source repository holds AutoCAD's own DXF of each drawing (`basics-<year>.dxf`), an independent reference for
expected values. Each DXF was saved after its DWG, so `$HANDSEED` differs.

**Changes to the source files:** the personal metadata that AutoCAD had stored is overwritten with neutral text of
the same length. The "last saved by" name is `fixture`, the drawing's save path is under `/fixtures/`, and the plot
configuration path in the layout plot settings is under `C:\fixtures\plotters\`. The checksums covering these bytes
are recomputed, and in every release but R2004 the changed page of the object section is compressed again. Entities,
tables, layouts, header variables and the preview image read the same as in the source files. The changed copies have
not been opened in AutoCAD.

More R2007 drawings are described under [AutoCAD 2007 drawings](#autocad-2007-drawings-ac1021).

### AutoCAD 2000 drawings (AC1015)

| Drawing | File in the source repository | SHA-256 of the committed file |
| --- | --- | --- |
| `floor-plan-ac1015.dwg` | `omd-plan-2000.dwg` | `d7efafab2859f8e2a2bf3973114e151ac7867c297ea9866083b60e77cca6eaa0` |
| `attributes-ac1015.dwg` | `attrib-2000.dwg` | `13cc52a229e74ce026820a21de9011344da4673872c81749c80e9ce4e413d99f` |
| `polyline-arcs-ac1015.dwg` | `pl2darc-2000.dwg` | `27d3231e3fd1af160d671d3151fd3923f717a1395c5789a00551f819e712f8e4` |

**Origin and licence:** modified copies of drawings in
[005SNN/omd-test-drawings at `5f87134`](https://github.com/005SNN/omd-test-drawings/tree/5f87134a0989ece1da587f134b53192d146ed7b1),
drawn on purpose as test data in AutoCAD LT 2027 for Mac and saved as AutoCAD 2000 drawings. **Author:** GitHub user
[005SNN](https://github.com/005SNN). **Licence:**
[CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/legalcode), as for the drawings above; the source
repository states that nothing in it comes from a real job.

**Changes to the source files:** the personal text that the drawings stored is overwritten with neutral text of the
same length: the "last saved by" name is `fixture`, the save path is under `/fixtures/` and, in the attribute and
polyline drawings, the plot configuration path is under `C:\fixtures\plotters\`. The checksums of the changed object
records are recomputed. DwgIO decodes the same entities, tables, layouts and header variables from the source files
and the copies. The changed copies have not been opened in AutoCAD.

**Contents** (millimetre drawings, code page ANSI_1252):

- `floor-plan-ac1015.dwg`: layers `0`, `A-WALL`, `A-DIMS`, `A-VPORT` and `Defpoints`. Model space: a closed
  LWPOLYLINE, 3 LINE, CIRCLE, SOLID and 8 DIMENSION with their anonymous blocks `*D0` to `*D7`. A sheet with three
  viewports.
- `attributes-ac1015.dwg`: block `TB` (a LWPOLYLINE and ATTDEF `SHEET` and `TITLE`), inserted once with the
  attributes `SHEET` = `A-02` and `TITLE` = `HOUSE`.
- `polyline-arcs-ac1015.dwg`: one closed 2D POLYLINE of four vertices, one segment a half circle.

**Where the expected values come from:** none was captured from DwgIO. Entities, handles, layers, header variables,
tables and layouts are those of AutoCAD's DXF export of each drawing, which lies next to the source file with the
extension `.dxf` and is not committed (SHA-256 in table order:
`3caaa4dcfa672a4f0957da7a678ec8f185a0ab1ca73f95fc6a2e92baf55e9f87`,
`bfb38293f35ce52886b0377f761f9513038812f96f49db765ff22864a2691f72`,
`289929c217f4ffb16b8de03e7c3343dbe73f34a6cbd432a92ba2fb9e22f51759`). Section sizes, the object count and the number
of records of each type code were read from the section locators and the object map as the Open Design Specification
lays them out, with a separate script. `R2000FixtureTests` holds these values, and `LegacyFixtureTests` the sections,
full handle list, classes, header variables and tables of `floor-plan-ac1015.dwg`.

## R13 and R14 drawings

These releases have focused fixture checks for their container, object inventory, layers, classes, LINE and TEXT,
including common entity fields. The broader entity suite still excludes them (#30).

| Drawing | DWG release | SHA-256 of the committed file |
| --- | --- | --- |
| `usfs-bar-graph-ac1012.dwg` | AC1012 (R13) | `b2807babf7922b8dc66c0d3a010c225e2812180f0871bb3854ec3342dc7ee463` |
| `inventory-ac1014.dwg` | AC1014 (R14) | `df9a0d4364998e371ecd0f1ec041af64bf5bf1b8c9d2ddc68f81d4ff6c9a02b3` |
| `text-ac1014.dwg` | AC1014 (R14) | `42b544372e184a583307d5dd983dad65d38db3c4c134aeeb0680b3a421241d4d` |

### R13: US Forest Service drawing

**Origin:** `HM000009.DWG` ("BAR GRAPH") of the road construction drawings of the US Forest Service, Region 6,
unchanged, from the
[Internet Archive copy](https://web.archive.org/web/20170621040923id_/https://www.fs.fed.us/.ftproot/pub/acad/dev/roads/HM000009.DWG)
of the agency's download folder. It was last saved on 1996-12-16, before AutoCAD Release 14 shipped.

**Licence:** a work of the US federal government, which is not subject to copyright in the United States
(17 U.S.C. §105). The agency's
[download page](https://web.archive.org/web/20011118124709/http://www.fs.fed.us:80/.ftproot/pub/acad/dev/roads/roadscon.htm)
lists the file and says of the drawings: "These drawings are created in AutoCad Ver 13 and Ver 14. They are public
property and are not for sale. They are made available for professional use by engineers qualified to adapt these
drawings to local conditions. The user accepts full liability for their use."

**Contents:** layers `0`, `BORDER`, `TEXT`, `GRAPH` and `BLOCKS`; text styles `STANDARD` and `SIMPLEX`; no classes.
Model space holds one 2D POLYLINE, 63 LINE, 3 TRACE and 11 TEXT: a drawing border, four scale bars and the title
block texts (title, drawing number, date and sheet fields). It names no person.

**Where the expected values come from:** the section sizes and handles from the file's own locator table and object
map, and the records by handle from ACadSharp 3.8.35 and the type codes stored in them. ACadSharp lists the TRACE
records as `Solid`. LINE geometry and common fields and TEXT content, stored positions and alignment were checked
against ACadSharp's readback of the same drawing.

### R14: written for DwgIO

**Origin and licence:** created from scratch for DwgIO #33 with ACadSharp 3.8.35, distributed under
[DwgIO's MIT licence](../../LICENSE). It has not been opened in AutoCAD.

**Contents:** layers `0` and `Walls` (colour 1); text styles `Standard` and `Notes` (`romans.shx`, width 0.8); a block
`Mark` with one circle of radius 2; one line from (1, 2, 3) to (4, 6, 8) on `Walls` in model space; six classes.
ACadSharp 3.8.35 does not link R14 entities to each other (it reads back only the first of several in a block), so
model space and the block hold one entity each. To regenerate with the console project described under
[Drawings written for DwgIO](#drawings-written-for-dwgio):

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

var drawing = new CadDocument(ACadVersion.AC1014);
var walls = new Layer("Walls") { Color = new Color(1) };
drawing.Layers.Add(walls);
drawing.TextStyles.Add(new TextStyle("Notes") { Filename = "romans.shx", Width = 0.8 });
var mark = new BlockRecord("Mark");
mark.Entities.Add(new Circle(new XYZ(0, 0, 0), 2));
drawing.BlockRecords.Add(mark);
drawing.Entities.Add(new Line(new XYZ(1, 2, 3), new XYZ(4, 6, 8)) { Layer = walls });
DwgWriter.Write("inventory-ac1014.dwg", drawing);
```

`text-ac1014.dwg` was also created from scratch with ACadSharp 3.8.35 for DwgIO (#30), under the same MIT licence.
It contains one centered model-space TEXT with separate insertion and alignment points, nondefault width, rotation,
obliquing and thickness, and an explicit entity colour distinct from its layer colour. Expected placement and
common data come from these inputs and ACadSharp's readback. It has not been opened in AutoCAD.

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

var drawing = new CadDocument(ACadVersion.AC1014);
var layer = new Layer("Notes") { Color = new Color(3) };
drawing.Layers.Add(layer);
drawing.Entities.Add(new TextEntity
{
    Value = "Legacy label", Layer = layer, Color = new Color(6),
    InsertPoint = new XYZ(1.25, 2.5, 3.25), AlignmentPoint = new XYZ(8.5, -6.25, 3.25),
    HorizontalAlignment = TextHorizontalAlignment.Center,
    Height = 1.5, Rotation = 0.4, WidthFactor = 0.75, ObliqueAngle = 0.2, Thickness = -0.5,
    LineTypeScale = 2.5,
});
DwgWriter.Write("text-ac1014.dwg", drawing);
```

The writer emits a BYLAYER reference for `TEXT` handle `49` but sets the common flag that says the reference is
omitted. The committed file clears that flag to match the stored handle. To reproduce the edit, clear bit 65
(zero-based, most significant bit first) of the payload starting after the two-byte length prefix at file offset
2448. Recompute the little-endian CRC-16 of the 127 bytes starting at offset 2448, including that prefix, with
seed `0xC0C1` and reflected polynomial `0xA001`. Store it immediately after those bytes. The locators and object
map do not change.

## Drawings written for DwgIO

**Author:** for the drawings written for DwgIO, the contributor whose commit added the file
(`git log -- test-files/public/<name>`).

| Drawing | DWG release | SHA-256 of the committed file |
| --- | --- | --- |
| `primitives-ac1018.dwg` | AC1018 (2004) | `76d5225a611dedc4058e0a1387747b8eaefb8e4ecfe7e09985604bfbe1506efd` |
| `primitives-ac1024.dwg` | AC1024 (2010) | `e28711b8b875d7d8203e0eef784304e39c95d12e44d28b236fa0765c700c372c` |
| `primitives-ac1027.dwg` | AC1027 (2013) | `1f04c46e0af453898f941b3242843bf07576a55f9066ec52db5830b331dc28c3` |
| `primitives-ac1032.dwg` | AC1032 (2018) | `73443dc0d95e9081aeb16ddb9c7f223ccb96541368c1f08ef4c5318aba3bd112` |

**Origin and licence:** Each drawing was created from scratch for DwgIO #33 and is distributed
under [DwgIO's MIT licence](../../LICENSE). The independent writer is
[ACadSharp 3.8.35](https://www.nuget.org/packages/ACadSharp/3.8.35) (MIT).
No vendor or third-party drawing, writer implementation, or assembly is included.

**Contents:** Model space, default layer `0`: one line from (1, 2, 3) to (4, 6, 8), one arc
centred at (-3, 7, 2) with radius 5 from π/6 to π/2 radians, one circle centred at (7, -2, 1)
with radius 4, and one point at (-5, -6, 9). These values are authored inputs, not values
captured from DwgIO. The xUnit theory checks the decoded values and version for every file.

**R2004 metadata:** ACadSharp 3.8.35 writes a malformed `AcDb:AppInfo` string length in this fixture.
The AppInfo smoke test checks the expected diagnostic for the committed bytes. The geometry, layer and
container checks also run on this drawing.

### Regenerating equivalent drawings

Outside this repository, create a disposable .NET 10 console project and add the pinned writer:

```sh
dotnet new console --framework net10.0 -o DwgFixtureGenerator
cd DwgFixtureGenerator
dotnet add package ACadSharp --version 3.8.35
```

Replace `Program.cs` with this original fixture recipe:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    drawing.Entities.Add(new Line(new XYZ(1, 2, 3), new XYZ(4, 6, 8)));
    drawing.Entities.Add(new Arc(new XYZ(-3, 7, 2), 5, Math.PI / 6, Math.PI / 2));
    drawing.Entities.Add(new Circle(new XYZ(7, -2, 1), 4));
    drawing.Entities.Add(new Point(new XYZ(-5, -6, 9)));
    var name = $"primitives-{version.ToString().ToLowerInvariant()}.dwg";
    DwgWriter.Write(name, drawing);
}
```

Run `dotnet run -c Release`. Writer metadata such as timestamps can change the bytes, so the hashes
above identify the committed drawings, not all equivalent regenerations. Validate the version and
geometry with DwgIO before replacing a file, then update the recorded hash. These fixtures exercise
the independent writer's output, not every DWG writer or entity kind.

### Block references in every supported release

Four original MIT-licensed drawings created for DwgIO #25 with ACadSharp 3.8.35.

| Drawing | DWG release | SHA-256 of the committed file |
| --- | --- | --- |
| `block-references-ac1018.dwg` | AC1018 (2004) | `43c5bf2a57947a695f87b7a879c23016cbb05902a22adf79a0e2478351083d3e` |
| `block-references-ac1024.dwg` | AC1024 (2010) | `2f9289d9e77cee5245757739c1dc3eec5dcdebec872979205e4e0dc5c78f1778` |
| `block-references-ac1027.dwg` | AC1027 (2013) | `70a755af2ecc97cb81f38d7e936fd1a44e83b91ea9e9a0bc890802d456277050` |
| `block-references-ac1032.dwg` | AC1032 (2018) | `d3704c07bb998150fa1f86e429d4bf1c468ef2b22186ddbdd453e20cc0b76ef4` |

Each holds the blocks `Symbol` and `Door`, one line each, and three model-space references:

- `INSERT` of Symbol without attributes at (10, 20, 30), scale (2, 3, 4), rotation π/6, normal (0, 0.6, 0.8).
- `INSERT` of Door at (100, 50, 0) with attributes `MARK` = `D-101` and `SIZE` = `900 x 2100 Ø`.
- `MINSERT` of Symbol at (0, 100, 0), rotation π/2, 3 columns 7 apart and 2 rows 11 apart, without attributes.

The AC1018 file has the same malformed `AcDb:AppInfo` string as the R2004 primitives. To regenerate with the
console project above, replace `Program.cs` with:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    var symbol = new BlockRecord("Symbol");
    symbol.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(2, 1, 0)));
    drawing.BlockRecords.Add(symbol);
    var door = new BlockRecord("Door");
    door.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(9, 0, 0)));
    drawing.BlockRecords.Add(door);

    drawing.Entities.Add(new Insert(symbol)
    {
        InsertPoint = new XYZ(10, 20, 30), Normal = new XYZ(0, 0.6, 0.8),
        Rotation = Math.PI / 6, XScale = 2, YScale = 3, ZScale = 4,
    });

    var attributed = new Insert(door) { InsertPoint = new XYZ(100, 50, 0) };
    attributed.Attributes.Add(new AttributeEntity
    {
        Tag = "MARK", Value = "D-101", Height = 2, InsertPoint = new XYZ(100, 55, 0),
    });
    attributed.Attributes.Add(new AttributeEntity
    {
        Tag = "SIZE", Value = "900 x 2100 \u00D8", Height = 2, InsertPoint = new XYZ(100, 60, 0),
    });
    drawing.Entities.Add(attributed);

    drawing.Entities.Add(new Insert(symbol)
    {
        InsertPoint = new XYZ(0, 100, 0), Rotation = Math.PI / 2,
        ColumnCount = 3, RowCount = 2, ColumnSpacing = 7, RowSpacing = 11,
    });

    DwgWriter.Write($"block-references-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

### Non-zero block base point

`nonzero-block-base-ac1032.dwg` is an original MIT-licensed drawing authored as
an R2018 DXF with ezdxf 1.4.5 and saved as DWG with ACadSharp 3.8.35
(`DwgWriter.Write(path, DxfReader.Read(source))`).
SHA-256: `4b00a4dba77aaf3ce8aeab762c6a97c36471a5d0e88a05ca14cd428ac5d86169`.

Block Marker has base point (1, −2, 3) and one LINE from the base point to
(3, −1, 4). Model space inserts Marker at (10, 20, 30) with unit scale and at
(40, 50, 60) with scale (2, 3, 4) and rotation 90°. A standalone line runs
from (70, 80, 90) to (72, 81, 91). The expected world endpoints are checked
against the matching DXF, expanding both inserts with ezdxf.

### TEXT in non-default object coordinate systems

`text-ocs-ac1032.dwg` is an original MIT-licensed drawing created with ACadSharp 3.8.35.
SHA-256: `b1659d0786fe1f725bb4f9c2516ea85c0f1748d10f4cabe8ee779d0ce58e29cb`.
Three TEXT entities share OCS anchor (2, 3, 4), height 1 and zero rotation; the reflected
and inclined planes give world anchors (-2, 3, -4) and (-2, 0, 5). To regenerate:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (var (label, normal) in new[] { ("default", new XYZ(0, 0, 1)), ("reflected", new XYZ(0, 0, -1)), ("inclined", new XYZ(0, 0.6, 0.8)) })
    drawing.Entities.Add(new TextEntity(label) { InsertPoint = new XYZ(2, 3, 4), Height = 1, Normal = normal });
DwgWriter.Write("text-ocs-ac1032.dwg", drawing);
```

### Right-aligned TEXT

`text-aligned-ac1032.dwg` is an original MIT-licensed drawing created for the TEXT alignment regression test
with the same ACadSharp 3.8.35 writer. Its SHA-256 is
`e1ffab79f12b9eee13047be11ca02d42675ab78c7859af267dda0861b633690d`.
It contains one model-space TEXT on layer `0`, with insertion point (1, 2, 0), alignment point (20, 10, 0),
height 2 and right alignment. To regenerate it with the console project above, replace the primitive loop with:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
drawing.Entities.Add(new TextEntity("Right aligned")
{
    InsertPoint = new XYZ(1, 2, 0),
    AlignmentPoint = new XYZ(20, 10, 0),
    Height = 2,
    HorizontalAlignment = TextHorizontalAlignment.Right,
});
DwgWriter.Write("text-aligned-ac1032.dwg", drawing);
```

### Legacy 2D polyline coordinate systems

`legacy-polyline-ocs-ac1032.dwg` is an original MIT-licensed drawing generated using
ACadSharp 3.8.35. SHA-256: `5a2468d85a1fe49f7878287c9ff5079115a3a1bd82b1821348e67c686232e896`.
It contains three closed legacy 2D polylines with the same three OCS corners (1, 2), (4, 2), (4, 3)
at elevation 5, with normals (0, 0.6, 0.8), (0, 0, -1), and (0, 0, 1).
To regenerate, use the console project above with:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (var normal in new[] { new XYZ(0, .6, .8), new XYZ(0, 0, -1), new XYZ(0, 0, 1) })
{
    var polyline = new Polyline2D { Normal = normal, Elevation = 5, IsClosed = true };
    polyline.Vertices.Add(new Vertex2D { Location = new XYZ(1, 2, 0) });
    polyline.Vertices.Add(new Vertex2D { Location = new XYZ(4, 2, 0) });
    polyline.Vertices.Add(new Vertex2D { Location = new XYZ(4, 3, 0) });
    drawing.Entities.Add(polyline);
}
DwgWriter.Write("legacy-polyline-ocs-ac1032.dwg", drawing);
```

### Triangular SOLID and 3DFACE

`triangular-faces-ac1032.dwg` is an original MIT-licensed drawing created with ACadSharp 3.8.35.
SHA-256: `d8191f30a9bd7dd174b4099650706c5c62b708146f0e11a062ab4870f1a8093b`.
It contains an inclined triangular SOLID, a triangular 3DFACE in a vertical plane, and corresponding
four-corner entities as controls. The third and fourth corners of each triangle coincide, as specified
for [SOLID](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-E0C5F04E-D0C5-48F5-AC09-32733E8848F2.htm)
and [3DFACE](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-747865D5-51F0-45F2-BEFE-9572DBC5B151.htm).
To regenerate using the same console project:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
drawing.Entities.Add(new Solid
{
    FirstCorner = new XYZ(1, 2, 5), SecondCorner = new XYZ(4, 2, 5),
    ThirdCorner = new XYZ(1, 6, 5), FourthCorner = new XYZ(1, 6, 5),
    Normal = new XYZ(0, .6, .8),
});
drawing.Entities.Add(new Face3D
{
    FirstCorner = new XYZ(10, 0, 2), SecondCorner = new XYZ(13, 0, 2),
    ThirdCorner = new XYZ(10, 0, 6), FourthCorner = new XYZ(10, 0, 6),
});
drawing.Entities.Add(new Solid
{
    FirstCorner = new XYZ(20, 0, 0), SecondCorner = new XYZ(23, 0, 0),
    ThirdCorner = new XYZ(20, 4, 0), FourthCorner = new XYZ(23, 4, 0),
});
drawing.Entities.Add(new Face3D
{
    FirstCorner = new XYZ(30, 0, 2), SecondCorner = new XYZ(33, 0, 2),
    ThirdCorner = new XYZ(33, 4, 2), FourthCorner = new XYZ(30, 4, 2),
});
DwgWriter.Write("triangular-faces-ac1032.dwg", drawing);
```

## How a drawing qualifies

Before committing a file, record here, next to the file name:

1. **Origin** — where the drawing came from, and who produced it.
2. **Licence** — why it may be redistributed in this MIT-licensed repository (own drawing, written
   permission of the author, a licence that allows redistribution, or a file created from scratch).
3. **Contents** — one line on what the drawing holds (entities, layers), so tests can be written against it.

When the licence is in doubt, the file stays out. The private-folder mechanism (`DWGIO_TEST_FILES`,
see `docs/test-fixtures.md`) remains the place for larger local test sets.

### 3DFACE with first corner at Z=0

`face3d-zero-z-ac1032.dwg` is an original MIT-licensed drawing created with ACadSharp 3.8.35.
SHA-256: `32bd10114ec4acf97def1f79cb1f7cdd716c6f16bc35e0f4105bd0466bd45107`.
It contains two 3DFACE quads whose first corner has Z=0: one horizontal and one with later
corners at different heights. To regenerate using the same console project:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
drawing.Entities.Add(new Face3D
{
    FirstCorner = new XYZ(30, 0, 0), SecondCorner = new XYZ(33, 0, 0),
    ThirdCorner = new XYZ(33, 4, 0), FourthCorner = new XYZ(30, 4, 0),
});
drawing.Entities.Add(new Face3D
{
    FirstCorner = new XYZ(10, 2, 0), SecondCorner = new XYZ(13, 2, 2),
    ThirdCorner = new XYZ(13, 6, 2), FourthCorner = new XYZ(10, 6, 0),
});
DwgWriter.Write("face3d-zero-z-ac1032.dwg", drawing);
```

### Rotated block arrays

`rotated-minsert-ac1032.dwg` is an original MIT-licensed drawing created as
an R2018 DXF in ezdxf 1.4.5 and saved as DWG with ACadSharp 3.8.35
(`DwgWriter.Write(path, DxfReader.Read(source))`).
SHA-256: `525da4c835f0ed77b62ebd9eadbe5485f92edd832fa0b9a504499429b6ff4d4a`.

Define block Marker with base point (0, 0, 0) and one LINE from that point to
(2, 1, 1). Make three 2 by 2 block arrays, with 7 units between columns, 11
between rows, and scales (2, 3, 4). Insert them at (10, 20, 30) with rotation
90°, at (40, 50, 60) with rotation −90° and extrusion (0, 0.6, 0.8), and at
(70, 80, 90) with no rotation. The DXF insertion points are in OCS. Add a
single INSERT at (100, 110, 120) rotated 90°, with unit scale. The reference
endpoints are obtained from ezdxf's virtual lines for these placements.

### MINSERT attributes on an inclined plane

`minsert-attributes-ac1032.dwg` is an original MIT-licensed drawing generated
with ACadSharp 3.8.35. SHA-256: `6ce3b7345ae3a80a4354df0019afa734cfcb9917b1c7b65bb51de362fc336421`.
The 2-by-2 array rotates 90°, with non-uniform block scaling and an inclined
normal. The expected label anchors come from expanding the equivalent DXF
with ezdxf 1.4.5, then converting each attribute anchor to WCS.
To regenerate with the console project above:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
var drawing = new CadDocument(ACadVersion.AC1032);
var block = new BlockRecord("Marker");
block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
drawing.BlockRecords.Add(block);
var array = new Insert(block)
{
    InsertPoint = new XYZ(10, 20, 30), Normal = new XYZ(0, 0.6, 0.8),
    Rotation = Math.PI / 2, XScale = 2, YScale = 3,
    ColumnCount = 2, RowCount = 2, ColumnSpacing = 7, RowSpacing = 11,
};
array.Attributes.Add(new AttributeEntity
{
    Tag = "ID", Value = "ARRAY_LABEL", Height = 2, Rotation = Math.PI / 6,
    InsertPoint = new XYZ(8, 19, 30), Normal = array.Normal,
});
drawing.Entities.Add(array);
DwgWriter.Write("minsert-attributes-ac1032.dwg", drawing);
DxfWriter.Write("minsert-attributes.dxf", drawing);
```

### Spline corner reference

`spline-corner-ac1032.dwg` is an original MIT-licensed drawing created with ACadSharp 3.8.35.
SHA-256: `d12b39eeec83da754c19eb7fc6ae926a21e7714c88978298cbfa5fe3feb35cc3`.
It has a quadratic spline with two straight spans that meet at (2, 0, 0).
The doubled interior knot at 0.13 puts the corner between the usual uniform samples.
To regenerate using the same console project:

```csharp
var drawing = new CadDocument(ACadVersion.AC1032);
var spline = new Spline { Degree = 2 };
spline.ControlPoints.AddRange([new(0, 0, 0), new(1, 0, 0), new(2, 0, 0), new(2, 1, 0), new(2, 2, 0)]);
spline.Knots.AddRange([0, 0, 0, .13, .13, 1, 1, 1]);
drawing.Entities.Add(spline);
DwgWriter.Write("spline-corner-ac1032.dwg", drawing);
```

### Closed nonperiodic spline reference

`closed-clamped-splines-ac1032.dwg` is an original MIT-licensed drawing generated with ACadSharp 3.8.35.
SHA-256: `5148659e7d1b714e5c31b9b58af6443050cf0d6d1e6424cd3846f632c5f3b5d3`.
It contains a closed nonperiodic quadratic 3D lens and a closed rational circle with radius 3.
Both curves have clamped knots and coincident first/last XYZ control points. To regenerate:

```csharp
var d = new CadDocument(ACadVersion.AC1032);
var lens = new Spline { Degree = 2, IsClosed = true };
lens.ControlPoints.AddRange([new(13,20,8), new(15,23,9), new(17,20,8), new(15,17,7), new(13,20,8)]);
lens.Knots.AddRange([0,0,0,.5,.5,1,1,1]);
d.Entities.Add(lens);
var circle = new Spline { Degree = 2, IsClosed = true };
circle.Flags |= SplineFlags.Rational;
circle.ControlPoints.AddRange([new(33,20,8), new(33,23,8), new(30,23,8),
    new(27,23,8), new(27,20,8), new(27,17,8), new(30,17,8), new(33,17,8), new(33,20,8)]);
circle.Knots.AddRange([0,0,0,.25,.25,.5,.5,.75,.75,1,1,1]);
double w = Math.Sqrt(.5);
circle.Weights.AddRange([1,w,1,w,1,w,1,w,1]);
d.Entities.Add(circle);
DwgWriter.Write("closed-clamped-splines-ac1032.dwg", d);
```

### Ellipses and splines

| Drawing | SHA-256 |
| --- | --- |
| `curves-ac1018.dwg` | `0f7c61a8b9902444876990984209d0559ea58a27489161315e9a0524f28600c2` |
| `curves-ac1024.dwg` | `b010735cbb5aeeb6e0b07628714409abc202c5d74bcf76c6375d5edac187b935` |
| `curves-ac1027.dwg` | `cf4c86682b9c8e310f0573fe40c665ee58bcac1a1b113305a5f37c93e8e7cd24` |
| `curves-ac1032.dwg` | `4c134aea92b801ea10b81862d84cca4ca248131975b1d5a1736ff02a30c1f0b5` |

These original MIT-licensed drawings were created from scratch with ACadSharp 3.8.35. Each holds a partial
ellipse in the default plane, a partial ellipse with normal (0, 0.6, 0.8), a rational quadratic spline on four
control points and a cubic spline on four fit points with both tangents. Like the R2004 primitives, the AC1018
file has a malformed `AcDb:AppInfo` string. To regenerate using the same console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    drawing.Entities.Add(new Ellipse
    {
        Center = new XYZ(1, 2, 3), MajorAxisEndPoint = new XYZ(4, 3, 0), RadiusRatio = 0.5,
        StartParameter = 0.25, EndParameter = 2.5,
    });
    drawing.Entities.Add(new Ellipse
    {
        Center = new XYZ(11, 12, 13), MajorAxisEndPoint = new XYZ(7, 0, 0), Normal = new XYZ(0, 0.6, 0.8),
        RadiusRatio = 0.25, StartParameter = 3.5, EndParameter = 5.5,
    });

    var control = new Spline { Degree = 2 };
    control.ControlPoints.AddRange(new[] { new XYZ(20, 1, 2), new XYZ(23, 7, 3), new XYZ(29, 1, 4), new XYZ(31, 5, 6) });
    control.Knots.AddRange(new[] { 0d, 0, 0, 0.4, 1, 1, 1 });
    control.Weights.AddRange(new[] { 1d, 0.75, 1.25, 2 });
    control.Flags |= SplineFlags.Rational;
    control.KnotTolerance = 1e-7;
    control.ControlPointTolerance = 2e-7;
    drawing.Entities.Add(control);

    var fit = new Spline { Degree = 3 };
    fit.FitPoints.AddRange(new[] { new XYZ(40, 1, 2), new XYZ(43, 8, 3), new XYZ(47, 2, 4), new XYZ(52, 6, 5) });
    fit.FitTolerance = 0.125;
    fit.StartTangent = new XYZ(1, 2, 0.5);
    fit.EndTangent = new XYZ(3, -1, 0.25);
    drawing.Entities.Add(fit);

    DwgWriter.Write($"curves-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

### Global layer visibility

`global-layer-visibility-ac1032.dwg` is an original MIT-licensed drawing
generated with ACadSharp 3.8.35. SHA-256: `bd58c954c9b5c611db91428638d12744e955e0bfc5fa951f49623524be3b2e6d`.
The drawing contains standalone lines and nested inserts on visible, off and
frozen layers, with both inherited and explicitly assigned child layers.
The visible layer is locked and non-plottable. To regenerate with the
console project above:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

var doc = new CadDocument(ACadVersion.AC1032);
var off = new Layer("SwitchOff") { IsOn = false };
var frozen = new Layer("Frozen") { Flags = LayerFlags.Frozen };
var visible = new Layer("Visible") { PlotFlag = false, Flags = LayerFlags.Locked };
foreach (var layer in new[] { off, frozen, visible })
    doc.Layers.Add(layer);

Line At(double x, double y, Layer layer) =>
    new Line(new XYZ(x, y, 0), new XYZ(x + 1, y, 0)) { Layer = layer };
doc.Entities.Add(At(0, 0, visible));
doc.Entities.Add(At(100, 0, off));
doc.Entities.Add(At(200, 0, frozen));

var symbol = new BlockRecord("Symbol");
symbol.Entities.Add(At(0, 0, doc.Layers["0"]));
symbol.Entities.Add(At(0, 2, visible));
symbol.Entities.Add(At(0, 4, off));
doc.BlockRecords.Add(symbol);

var outer = new BlockRecord("Outer");
outer.Entities.Add(new Insert(symbol) { Layer = doc.Layers["0"] });
doc.BlockRecords.Add(outer);
foreach (var (x, name, layer) in new[] { (10, "ON", visible), (300, "OFF", off), (400, "FROZEN", frozen) })
{
    var insert = new Insert(outer) { Layer = layer, InsertPoint = new XYZ(x, 0, 0) };
    insert.Attributes.Add(new AttributeEntity { Layer = doc.Layers["0"], Tag = "INHERIT", Value = name + "_INHERIT", Height = 1, InsertPoint = new XYZ(x, 5, 0) });
    insert.Attributes.Add(new AttributeEntity { Layer = visible, Tag = "EXPLICIT", Value = name + "_EXPLICIT", Height = 1, InsertPoint = new XYZ(x, 6, 0) });
    doc.Entities.Add(insert);
}
DwgWriter.Write("global-layer-visibility-ac1032.dwg", doc);
DxfWriter.Write("global-layer-visibility.dxf", doc);
```

### Nested block colours

`nested-block-colors-ac1032.dwg` is an original MIT-licensed drawing authored as
an R2018 DXF with ezdxf 1.4.5, then read with ACadSharp 3.8.35's `DxfReader` and
saved with its `DwgWriter`. SHA-256: `dc0bb0b77205880fd96235af1cb4827a3db930be3cc9ade92570451427f564f4`.

The `Leaf` block has four horizontal lines from X=0 to X=3, at Y=0..3 in order:
layer 0/BYLAYER, layer 0/BYBLOCK, layer FIXED/BYLAYER (ACI 4), and layer 0/ACI 3.
The `Outer` block inserts Leaf twice on layer 0: at (2, 0) with BYBLOCK and
at (2, 10) with BYLAYER. Model space inserts Outer at (10, 0) on layer R (ACI 1)
with explicit ACI 5 and at (20, 0) on layer RGB (true colour `#1973A9`, ACI 2)
with explicit ACI 2. It also contains a standalone FIXED/BYLAYER line from
(30, 0) to (33, 0). Default layer 0 has ACI 7. Verify the expanded line
colours and coordinates using ezdxf's drawing frontend on the original DXF.

### Concave paper viewport masks

`concave-viewport-ac1032.dwg` is an original MIT-licensed drawing generated
with ACadSharp 3.8.35 (R2018 writer). SHA-256:
`573d2399e0feef5f14834bedf6aab950d06d61d7a65cbbad3f908cd83ddf25f2`.

Layout1 contains three 10-by-10 top viewports at the same 1:1 scale, centered at
(5,5), (20,5) and (35,5). The first two link to closed paper-space LWPOLYLINEs
with relative vertices (0,0), (10,0), (10,10), (7,10), (7,3), (3,3), (3,10)
and (0,10), measured from the bottom-left. Only the middle viewport freezes
the Frozen layer. The third is rectangular. The model contains two crossing
lines at y=1 and y=2, two points at (-4,1) and (0,1), and a solid hatch spanning
[-6,6] on both axes. The notch splits both lines, rejects the point at x=0,
and reduces the hatch from 100 to 72 square units in either masked viewport.

### Planar solids in paper viewports

`planar-solids-viewports-ac1032.dwg` is an original MIT-licensed AC1032 drawing
generated with ACadSharp 3.8.35. SHA-256: `3bef8ea954d81ebfab79cae48c54f6072178010e46b1a2406a983473cff6f789`.

The three 1:1 top viewports use the same masks and positions as the concave
viewport fixture. A red SOLID strip on RectSolid spans x=-7 to 7 and y=0 to 2
in model space. The first viewport clips it to two filled strips of total area
12; the middle viewport freezes RectSolid; the third clips it to a rectangle
of area 20. A blue triangular SOLID with normal (0,0.6,0.8) projects to area
2.4 in each masked viewport and 3.2 in the rectangular viewport. A third SOLID with normal (0,1,0) is edge-on in top view and
retains its model mesh without producing a sheet fill.

### Circular paper viewport masks

`circle-viewport-ac1032.dwg` is an original MIT-licensed AC1032 drawing
generated with ACadSharp 3.8.35. SHA-256: `eeed9056a96b9e726b15957f0857f491a083c7227569f1bf1d0bd3aa7f5045da`.

There are three 1:1 square viewport windows centered at (5,5), (20,5) and
(35,5). The first two use radius-5 circle masks; the second circle's OCS
normal is -Z and its stored center is (-20,5). Only the second viewport
freezes the Frozen layer. The fixtures are a crossing line at model y=3,
a diameter line on Frozen, points (-1,3) and (4.5,3), and a solid hatch
spanning [-6,6] on both axes. The circle mask clips the crossing line to a
chord, drops the corner point and turns the hatch into a disk; the third
viewport retains the rectangle.

### Text baselines in tilted paper viewports

`tilted-text-viewport-ac1032.dwg` is an original MIT-licensed AC1032 drawing
generated with ACadSharp 3.8.35. SHA-256: `2fedf44d013db20d2e78cd5a9c0b6479f7eefb9f3f596b01b4cad10c0fb18cea`.

An inclined TEXT baseline follows the model guide with direction (3,0,4).
The paper sheet shows the same geometry through top (+Z), side (+X), and
twisted (-Y, 30 degrees) viewports. A second label has a baseline along the
side view axis, and a third is on a layer frozen only in the twisted view.

### Elliptical paper viewport masks

`ellipse-viewport-ac1032.dwg` is an original MIT-licensed AC1032 drawing
generated with ACadSharp 3.8.35. SHA-256: `9094db5ac3c6af26014ea889a1a702896273daf3f4b45a7376f66ba94b95f1ab`.

The first two viewport masks are full ellipses with major vector (4,3) and
ratio 0.5, centered at (5,5) and (20,5). The second has negative extrusion
and freezes the Frozen layer; the third viewport is rectangular at (35,5).
A solid hatch, two horizontal lines, and two points demonstrate the smaller,
rotated mask versus its rectangular window.

### Bulged polyline paper viewport masks

`bulged-viewport-ac1032.dwg` is an original MIT-licensed AC1032 drawing
generated with ACadSharp 3.8.35. SHA-256: `4d9285f499b4184f73c9c5790c37472f659cdec3bb3ef448387fbeec2608f596`.

The first two viewports reference closed, two-vertex LWPOLYLINEs with a
semicircular closing segment. The first mask covers the left half of the
window; the second uses a negative OCS normal to cover the right half and
freezes the Frozen layer. A third rectangular viewport is the control.
The model contains two lines, two points, and a solid hatch.

## The fixture search

The fixture checks read the copies of these drawings made in the test output, plus any private drawings; see
[test fixtures](../../docs/test-fixtures.md). A missing drawing fails its test even when no private folder is
configured.

### Owned INSERT attributes

`insert-owned-attribs-ac1032.dwg` is an original MIT-licensed drawing generated
with ACadSharp 3.8.35. SHA-256: `4b735848fc5948ac51628979f326315ea7eb87f173270292132adf107f9c69b3`.
It contains a block with one line, inserted at (20, 0, 0) and (2000, 0, 0).
Each INSERT owns two attributes; only the far INSERT is invisible. A nearby
standalone TEXT must remain visible. The labels identify their source. To
regenerate with the console project above:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
var drawing = new CadDocument(ACadVersion.AC1032);
var block = new BlockRecord("Symbol");
block.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(10,0,0)));
drawing.BlockRecords.Add(block);
drawing.Entities.Add(new Line(new XYZ(0,0,0),new XYZ(5,0,0)));
foreach (var (x, label, invisible) in new[] { (2000, "HIDDEN", true), (20, "VISIBLE", false) })
{
    var insert = new Insert(block) { InsertPoint = new XYZ(x,0,0), IsInvisible = invisible };
    insert.Attributes.Add(new AttributeEntity { Tag="NAME", Value=label+"_LABEL", InsertPoint=new XYZ(x,0,0), Height=1 });
    insert.Attributes.Add(new AttributeEntity { Tag="TWO", Value=label+"_SECOND", InsertPoint=new XYZ(x,1,0), Height=1 });
    drawing.Entities.Add(insert);
}
drawing.Entities.Add(new TextEntity("FREE_LABEL") { InsertPoint=new XYZ(1,1,0), Height=1 });
DwgWriter.Write("insert-owned-attribs-ac1032.dwg",drawing);
```

### MTEXT on tilted, inverted and edge-on planes

`mtext-plane-ac1032.dwg` (AC1032; SHA-256
`b26a10d942e9b62a63666b50a821284c98bc0087e352e7c2be1b00f5f7544a8e`)
was authored from scratch with ACadSharp 3.8.35 and is distributed under the repository MIT license.
It contains a line from (0,0,0) to (180,0,0) and three top-left MTEXT labels of height 10,
all with WCS baseline (1,0,0). The labels are TILTED at (20,30,7) with normal (0,0.6,0.8),
MIRRORED at (70,30,7) with normal (0,0,-1), and EDGE at (140,30,7) with normal (0,1,0).
The independent writer's equivalent DXF records the same inputs.

### Entity lineweights

Original MIT-licensed drawings authored with ACadSharp 3.8.35:

- `entity-lineweights-ac1024.dwg`: SHA-256 `6559806dc70812b7046379a7f788d94ab734dfb1e721225925b7325855505161`.
- `entity-lineweights-ac1032.dwg`: SHA-256 `5f337754cfee5d0ab71ef35259b69afe85b6bcfd427a87c6601a280c598180b9`.

Each contains 27 horizontal model-space lines. Their Y coordinate is 10 plus
the authored DXF lineweight in hundredths of a millimetre (including the three
inheritance values -1, -2 and -3). The positions identify each value
independently of entity order. Regenerate with the pinned console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
foreach (var version in new[] { ACadVersion.AC1024, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    foreach (var value in Enum.GetValues<LineWeightType>().Where(v => (int)v >= -3))
    {
        int y = (int)value + 10;
        drawing.Entities.Add(new Line
        {
            StartPoint = new XYZ(0, y, 0), EndPoint = new XYZ(10, y, 0),
            LineWeight = value,
        });
    }
    DwgWriter.Write($"entity-lineweights-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

### LINE and POINT signed thickness

`line-point-thickness-ac1032.dwg` is an original MIT-licensed drawing authored
using ACadSharp 3.8.35. SHA-256:
`909dbd4d6c0473333afe8b8c2c0a3c601ce200fceea2ef6c700cf3a9a6d0d313`.

It contains six model-space primitives with distinct WCS start/location X coordinates:
two lines and two points with positive/negative thickness and inclined/inverted
normals, followed by a zero-thickness line and point. Regenerate with the pinned
console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var d = new CadDocument(ACadVersion.AC1032);
d.Entities.Add(new Line { StartPoint = new XYZ(1, 2, 3), EndPoint = new XYZ(4, 6, 8), Thickness = 2.5, Normal = new XYZ(0, 0.6, 0.8) });
d.Entities.Add(new Line { StartPoint = new XYZ(10, 2, 3), EndPoint = new XYZ(14, 6, 8), Thickness = -1.5, Normal = new XYZ(0, 0, -1) });
d.Entities.Add(new Point { Location = new XYZ(3, 4, 5), Thickness = 1.25, Normal = new XYZ(0.6, 0, 0.8) });
d.Entities.Add(new Point { Location = new XYZ(13, 4, 5), Thickness = -3.5, Normal = new XYZ(0, 0, -1) });
d.Entities.Add(new Line { StartPoint = new XYZ(20, 2, 3), EndPoint = new XYZ(24, 6, 8) });
d.Entities.Add(new Point { Location = new XYZ(23, 4, 5) });
DwgWriter.Write("line-point-thickness-ac1032.dwg", d);
```

The independent writer's equivalent DXF records the same positions, thicknesses
and extrusion directions.

### ARC and CIRCLE signed thickness

`circular-thickness-ac1032.dwg` is an original MIT-licensed drawing authored with
ACadSharp 3.8.35 (SHA-256:
`eeffb686c07d7eef764502a76a997e35a6e0718d29068f7f368cc7b24c907909`).
It contains two arcs and two circles with signed thickness, inclined/inverted normals
and nonzero OCS centre coordinates, plus a sharp zero-thickness arc and circle.
Regenerate with the pinned console project:

```csharp
using System;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var d = new CadDocument(ACadVersion.AC1032);
d.Entities.Add(new Arc(new XYZ(1, 2, 3), 4, Math.PI / 6, Math.PI / 2) { Thickness = 2.5, Normal = new XYZ(0, 0.6, 0.8) });
d.Entities.Add(new Arc(new XYZ(11, 2, 3), 4, Math.PI / 3, Math.PI) { Thickness = -1.5, Normal = new XYZ(0, 0, -1) });
d.Entities.Add(new Circle(new XYZ(21, 2, 3), 5) { Thickness = 1.25, Normal = new XYZ(0.6, 0, 0.8) });
d.Entities.Add(new Circle(new XYZ(31, 2, 3), 5) { Thickness = -3.5, Normal = new XYZ(0, 0, -1) });
d.Entities.Add(new Arc(new XYZ(41, 2, 3), 4, Math.PI / 6, Math.PI / 2));
d.Entities.Add(new Circle(new XYZ(51, 2, 3), 5));
DwgWriter.Write("circular-thickness-ac1032.dwg", d);
```

### Legacy 2D polyline signed thickness

`legacy-thickness-ac1032.dwg` is an original MIT-licensed drawing created with ACadSharp 3.8.35.
SHA-256: `2341d6ced163da32b32fbede67a18ca45772e9ab0a731f52dd803bc29287f81d`.
The three closed legacy polylines use the same vertices at elevation 5, the middle vertex has
bulge 0.25, and their signed thicknesses are 2.5, -1.5 and zero. Regenerate using the pinned
console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (var (normal, thickness) in new[] { (new XYZ(0,.6,.8), 2.5), (new XYZ(0,0,-1), -1.5), (new XYZ(0,0,1), 0.0) })
{
    var p = new Polyline2D { Normal = normal, Thickness = thickness, Elevation = 5, IsClosed = true };
    p.Vertices.Add(new Vertex2D { Location = new XYZ(1, 2, 0) });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4, 2, 0), Bulge = .25 });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4, 3, 0) });
    drawing.Entities.Add(p);
}
DwgWriter.Write("legacy-thickness-ac1032.dwg", drawing);
```

The independent writer's DWG reader returns all three original thicknesses and the normals.

### Legacy 2D polyline widths

`legacy-widths-ac1032.dwg` is an original MIT-licensed drawing authored with ACadSharp 3.8.35.
SHA-256: `2eadeda8438f435a6e4b434a4040f498813aeef060d20a61a2f34a232eb8ce75`.
The two closed legacy polylines share vertices, bulge, elevation and an inclined plane; the
first has header widths (0.75, 1.25) and vertex width pairs (0.5, 0.5), (0.125, 0.875), (0, 0).
The second stores zero widths. The equal nonzero pair tests decoding equal start and end widths.
Regenerate using the pinned disposable console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (bool widths in new[] { true, false })
{
    var p = new Polyline2D { Normal = new XYZ(0,.6,.8), Thickness = 2.5, Elevation = 5, IsClosed = true,
        StartWidth = widths ? .75 : 0, EndWidth = widths ? 1.25 : 0 };
    p.Vertices.Add(new Vertex2D { Location = new XYZ(1,2,0), StartWidth = widths ? .5 : 0, EndWidth = widths ? .5 : 0 });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4,2,0), Bulge = .25, StartWidth = widths ? .125 : 0, EndWidth = widths ? .875 : 0 });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4,3,0), StartWidth = 0, EndWidth = 0 });
    drawing.Entities.Add(p);
}
DwgWriter.Write("legacy-widths-ac1032.dwg", drawing);
```

The independent DWG reader recovers both headers and all six vertex width pairs.

### Legacy 2D polyline flags and vertex roles

`legacy-polyline-flags-ac1032.dwg` is an original MIT-licensed drawing authored with ACadSharp 3.8.35.
SHA-256: `a2c051f5110eb2633d01be23d89123de3f21af03b75630fbddf98d2256b00cbf`.
Three closed 2D polylines on the same inclined plane have ordinary, continuous-linetype and
cubic spline-fit flags respectively. The last has two spline-frame control points and one
spline-generated vertex. These are stored-role controls, not a fitted geometry reference.

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var doc = new CadDocument(ACadVersion.AC1032);
foreach (int mode in new[] { 0, 1, 2 })
{
    var p = new Polyline2D { Normal = new XYZ(0,.6,.8), Elevation = 5,
        Flags = PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM |
            (mode == 1 ? PolylineFlags.ContinuousLinetypePattern :
             mode == 2 ? PolylineFlags.SplineFit : PolylineFlags.Default),
        SmoothSurface = mode == 2 ? SmoothSurfaceType.Cubic : SmoothSurfaceType.NoSmooth };
    for (int j = 0; j < 3; j++)
        p.Vertices.Add(new Vertex2D { Location = new XYZ(mode*10+j*2, j == 1 ? 0 : 2, 0),
            Flags = mode == 2 ? (j == 1 ? VertexFlags.SplineVertexFromSplineFitting :
                VertexFlags.SplineFrameControlPoint) : VertexFlags.Default });
    doc.Entities.Add(p);
}
DwgWriter.Write("legacy-polyline-flags-ac1032.dwg", doc);
```

The independent DWG reader reports header flags 1, 129 and 5; curve types 0, 0 and 6;
and vertex flags (0,0,0), (0,0,0) and (16,8,16) respectively.


### Plain legacy 2D polyline DXF export

`plain-legacy-2d-ac1032.dwg` is an original MIT-licensed drawing authored with ACadSharp 3.8.35.
SHA-256: `7ea1266bacc33f106eb19515ab6e84b7ab5d2afda1813a178db8a2c185328995`.
Two plain polylines store explicit flags 129 and 128, tilted and inverted planes,
signed thicknesses, unequal default widths, an equal-width vertex, a tapered bulged vertex and explicit zero widths.
Regenerate using the pinned disposable console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (bool closed in new[] { true, false })
{
    var p = new Polyline2D { Normal = closed ? new XYZ(0,.6,.8) : new XYZ(0,0,-1), Thickness = closed ? 2.5 : -1.5, Elevation = 5,
        Flags = (closed ? PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM : PolylineFlags.Default) | PolylineFlags.ContinuousLinetypePattern,
        StartWidth = .75, EndWidth = 1.25 };
    p.Vertices.Add(new Vertex2D { Location = new XYZ(1,2,0), StartWidth = .5, EndWidth = .5 });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4,2,0), Bulge = .25, StartWidth = .125, EndWidth = .875 });
    p.Vertices.Add(new Vertex2D { Location = new XYZ(4,3,0), StartWidth = 0, EndWidth = 0 });
    drawing.Entities.Add(p);
}
DwgWriter.Write("plain-legacy-2d-ac1032.dwg", drawing);
```

Independent DWG readback confirms all stored fields. Independent DXF readback
confirms world vertices, header and vertex widths, bulges, flags and thickness.

### Lightweight polyline continuous linetype generation

`lw-plinegen-ac1032.dwg` is an original MIT-licensed drawing authored with ACadSharp 3.8.35.
SHA-256: `6009ad37f5aef900d92991e2bdd99717352797259b2c69bddc190880fe1aab2c`.
Its four three-vertex LWPOLYLINEs carry DXF flags 0, 1, 128 and 129 and a middle-vertex bulge of 0.25.
Regenerate with the pinned console project:

```csharp
using System;
using System.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
var drawing = new CadDocument(ACadVersion.AC1032);
foreach (int flags in new[] {0, 1, 128, 129})
{
    var p = new LwPolyline { Flags = (LwPolylineFlags)flags };
    p.Vertices.Add(new LwPolyline.Vertex(flags, 0));
    p.Vertices.Add(new LwPolyline.Vertex(flags + 2, 1) { Bulge = .25 });
    p.Vertices.Add(new LwPolyline.Vertex(flags + 3, 3));
    drawing.Entities.Add(p);
}
DwgWriter.Write("lw-plinegen-ac1032.dwg", drawing);
```

The independent reader confirms all four flags and vertex counts.

### POINT display rotation

`point-rotation-ac1032.dwg` is an original MIT-licensed drawing, authored with ACadSharp 3.8.35.
SHA-256: `a6ea5fa863001e372926b4fb9eae4710773e73e173726bcb2982e044e87558f1`.

The three points have default, positive, and negative authored display rotations, with different extrusion directions and thicknesses. A LINE is the non-point control. The independent DWG reader returned radians π/6, −π/4 and 0, while the corresponding DXF group 50 values are 30°, 315° and 0°. Regenerate with the pinned console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var d = new CadDocument(ACadVersion.AC1032);
d.Entities.Add(new Point { Location = new XYZ(3, 4, 5), Rotation = Math.PI / 6, Thickness = 1.25, Normal = new XYZ(0.6, 0, 0.8) });
d.Entities.Add(new Point { Location = new XYZ(13, 4, 5), Rotation = -Math.PI / 4, Thickness = -3.5, Normal = new XYZ(0, 0, -1) });
d.Entities.Add(new Point { Location = new XYZ(23, 4, 5) });
d.Entities.Add(new Line { StartPoint = new XYZ(30, 2, 3), EndPoint = new XYZ(34, 6, 8) });
DwgWriter.Write("point-rotation-ac1032.dwg", d);
```

### Per-entity linetype scale

`entity-linetype-scale-ac1032.dwg` is an original MIT-licensed drawing authored with
ACadSharp 3.8.35. SHA-256: `23735c351496d0358f06940eabb0060997b63abc45d27972187f8f1cc6bddd96`.

The four model-space entities have scales 0.125, 3.5, 2.25 and the default 1.
The polyline uses legacy 2D vertices to check that its assembled header retains its common scale.
Regenerate with the pinned console project:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
var d = new CadDocument(ACadVersion.AC1032);
d.Entities.Add(new Line { StartPoint = new XYZ(1,2,3), EndPoint = new XYZ(4,6,8), LineTypeScale = 0.125 });
d.Entities.Add(new Circle { Center = new XYZ(10,2,3), Radius = 2, LineTypeScale = 3.5 });
var p = new Polyline2D { Elevation = 5, LineTypeScale = 2.25 };
p.Vertices.Add(new Vertex2D { Location = new XYZ(20,2,0) });
p.Vertices.Add(new Vertex2D { Location = new XYZ(23,6,0) });
p.Vertices.Add(new Vertex2D { Location = new XYZ(26,2,0) });
d.Entities.Add(p);
d.Entities.Add(new Line { StartPoint = new XYZ(30,2,3), EndPoint = new XYZ(34,6,8) });
DwgWriter.Write("entity-linetype-scale-ac1032.dwg", d);
```

The independent readback confirms these scale values. No custom linetype
pattern is required for this metadata-only fixture.


### Plain MTEXT DXF subset

`mtext-dxf-subset-ac1032.dwg` (AC1032; SHA-256
`570e41d1b0014d356ee9334b4242dd3faa0c71e76b6f36d2cc3716e1bf3fded0`)
was authored from scratch using ezdxf 1.4.5 and ACadSharp 3.8.35 and is MIT-licensed.
It contains six MTEXT records and a LINE from (0,0,0) to (4,6,8). Four labels test
Cyrillic text and paragraph breaks, a tilted baseline with a nonzero Z component,
an inverted normal, and a vertical plane. The two remaining labels contain an inline
height command (unsupported) and 250 ASCII characters (a full DXF text chunk).
All labels have insertion Y=20, Z=3, left-to-right drawing direction, exact line spacing,
and these independently read-back values:

| Label | X | Height | Reference width | Attachment | Spacing factor | Baseline | Normal |
| --- | ---: | ---: | ---: | ---: | ---: | --- | --- |
| Cyrillic | 1 | 2 | 42 | 5 | .75 | (.6,.8,0) | (0,0,1) |
| TILTED | 51 | 2.5 | 27 | 9 | 1.25 | (0,.8,-.6) | (0,.6,.8) |
| MIRRORED | 101 | 3 | 0 | 3 | 2 | (1,0,0) | (0,0,-1) |
| EDGE | 151 | 3.5 | 21 | 7 | 1 | (0,0,1) | (0,1,0) |
| Formatted | 201 | 4 | 0 | 1 | 1 | (1,0,0) | (0,0,1) |
| Long | 251 | 4.5 | 0 | 1 | 1 | (1,0,0) | (0,0,1) |

Create the source DXF with `ezdxf.new("R2018")`, set `$DIMSTYLE` to `Standard`,
use `modelspace().add_mtext` with the columns above as DXF attributes, and the contents
`Привет мир\PВторая строка`, `TILTED\P\PSECOND`, `MIRRORED`, `EDGE`,
`Formatted\H2x;word` and `"X" * 250`. Convert to DWG with `DwgWriter.Write(path, DxfReader.Read(dxfPath))`.

### MTEXT paragraph layout settings

`mtext-layout-ac1032.dwg` (AC1032; SHA-256
`633590bd485956aa60a60b11687b2e3e14f4eafd35aff45527186e6f2b43b7c7`)
was authored from scratch with ACadSharp 3.8.35 and is distributed under the repository MIT licence.
It contains four two-line MTEXT labels at X = 1, 41, 81 and 121, Y = 20, Z = 3.
Their stored direction, line-spacing style and factor respectively are DEFAULT (1, 1, 1),
COMPACT (1, 2, 0.75), VERTICAL (3, 2, 1.5) and STYLE (5, 1, 2.25).
A plain LINE serves as a control. The authored values were independently read back by
ACadSharp and checked against the corresponding DXF groups 72, 73 and 44.


### Exact horizontal MTEXT line spacing

`mtext-exact-spacing-ac1032.dwg` (AC1032; SHA-256
`94e85b9b54341d8384f66eef2d087480c37050eefc471bb87b19508c0ac862df`)
was authored from scratch with ACadSharp 3.8.35 and is distributed under the repository MIT licence.
It contains three horizontal exact-spacing MTEXT labels of height 6, at X = 1, 51
and 101, Y = 20, Z = 3; the factors are 1, 2 and 3. The last contains an empty
middle row. Independent readback confirms these layout values.


### DXF editing defaults

`editing-defaults-ac1032.dwg` is an original MIT-licensed drawing authored with ezdxf 1.4.5
and saved to DWG using ACadSharp 3.8.35. SHA-256:
`2471174f1f014b473feedc2961b095403ed1ac32514e325eb528e7c72b4533ac`.
It contains a line with an explicit scale of 1.5 and a text entity of height 2.5,
distinct from the drawing's current defaults. Regenerate the DXF:

```python
import ezdxf

doc = ezdxf.new("R2018")
doc.header["$DIMSTYLE"] = "Standard"
doc.header["$LTSCALE"] = 2.75
doc.header["$CELTSCALE"] = 0.375
doc.header["$TEXTSIZE"] = 7.125
doc.header["$CELTYPE"] = "BYBLOCK"
doc.modelspace().add_line((1, 2, 3), (4, 6, 8), dxfattribs={"ltscale": 1.5, "color": 3})
doc.modelspace().add_text("Existing label", dxfattribs={"insert": (10, 20, 0), "height": 2.5})
doc.saveas("editing-defaults.dxf")
```

Then use `DwgWriter.Write("editing-defaults-ac1032.dwg", DxfReader.Read("editing-defaults.dxf"))`.
Independent DWG readback confirms the four header settings and the two entity values.


### Model-space drawing insertion base

`model-insbase-ac1032.dwg` is an original MIT-licensed drawing authored with ezdxf 1.4.5
and saved to DWG with ACadSharp 3.8.35. Its SHA-256 is
`a74e4a1f806f335a0167989b29afb8da1f4f98f05ca1f2c0b293f6471629196f`.
The model-space insertion base is (11.25, −7.5, 3.125), with millimetre insertion units.
A line starts at that anchor and ends at (13.25, −4.5, 7.125). To regenerate the source DXF:

```python
import ezdxf

doc = ezdxf.new("R2018")
doc.header["$DIMSTYLE"] = "Standard"
doc.header["$INSBASE"] = (11.25, -7.5, 3.125)
doc.header["$INSUNITS"] = 4
doc.modelspace().add_line((11.25, -7.5, 3.125), (13.25, -4.5, 7.125))
doc.saveas("model-insbase.dxf")
```

Then use `DwgWriter.Write("model-insbase-ac1032.dwg", DxfReader.Read("model-insbase.dxf"))`.
The DXF regression checks the original header anchor and unchanged WCS line endpoints;
an independent DWG-to-DXF readback confirms both.


### Drawing editing settings

`drawing-edit-settings-ac1032.dwg` (SHA-256
`932fb67f21e9d90200f0fe775ce5bde5c2df929d3ffb77f99dfd8585f87c5612`) is an original
MIT-licensed sample authored with ezdxf 1.4.5 and saved as DWG with ACadSharp 3.8.35.
It has inch insertion units, architectural display with precision 3, angular radians
with precision 5, and current layer `Active_Čelik` with no entities on that layer.
A LINE and ARC on layer `Čelik` serve as geometry controls. To regenerate the source:

```python
import ezdxf

doc = ezdxf.new("R2018")
doc.header["$DIMSTYLE"] = "Standard"
doc.header["$INSUNITS"] = 1
doc.header["$LUNITS"] = 4
doc.header["$LUPREC"] = 3
doc.header["$AUNITS"] = 3
doc.header["$AUPREC"] = 5
doc.layers.new("Čelik", dxfattribs={"color": 3})
doc.layers.new("Active_Čelik", dxfattribs={"color": 5})
doc.header["$CLAYER"] = "Active_Čelik"
doc.modelspace().add_line((11.25, -7.5, 3.125), (13.25, -4.5, 7.125), dxfattribs={"layer": "Čelik"})
doc.modelspace().add_arc((1, 2, 3), 4, 15, 70, dxfattribs={"layer": "Čelik"})
doc.saveas("source.dxf")
```

Then use `DwgWriter.Write("drawing-edit-settings-ac1032.dwg", DxfReader.Read("source.dxf"))`.
The corresponding independent DWG-to-DXF readback confirms the six header values
and both entity types; the DXF regression verifies the exported settings, layer and geometry.


### Model-space drawing limits

`model-limits-ac1032.dwg` (SHA-256
`c8a0e6163e13bc29cfa3fc9b7b61f275ea438d140ef40376292b10243de353d7`) and
`model-limits-ac1024.dwg` (SHA-256
`078dc50ce8f9464a52e784fa2990e15e5d2c3d5c4b7ca718214b284be1999248`) are original
MIT-licensed fixtures authored in ezdxf 1.4.5 and saved/read by ACadSharp 3.8.35.
They have model limits (-12.5, -7.25) to (123.75, 56.5), paper limits (-2, -3) to (20, 30),
and opposite model/paper check flags. A LINE deliberately extends outside the model limits;
the CIRCLE lies inside. Regenerate the authored DXF files:

```python
import ezdxf

for version in ["R2018", "R2010"]:
    doc = ezdxf.new(version)
    doc.header["$DIMSTYLE"] = "Standard"
    doc.header["$INSUNITS"] = 4
    doc.header["$LIMCHECK"] = int(version == "R2018")
    doc.header["$PLIMCHECK"] = int(version == "R2010")
    doc.modelspace().reset_limits((-12.5, -7.25), (123.75, 56.5))
    doc.layout().reset_limits((-2, -3), (20, 30))
    doc.modelspace().add_line((-20, 1, 3), (150, 6, 8), dxfattribs={"lineweight": 13})
    doc.modelspace().add_circle((10, 20, 0), 4)
    doc.saveas(f"{version}-limits.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))` for each file.
Independent DWG readback confirms both rectangles and check flags through ACadSharp's public header API.
The regression checks that only model-space limits and the correct model flag reach DXF,
and the LINE endpoints and lineweight remain unchanged.


### Polyline width and thickness editing defaults

`polyline-edit-defaults-ac1024.dwg` (SHA-256
`6122aae12e942b21ce5fd82bf5b36e3e6789fd083445ec0bfd218cd8131ed5ce`) and
`polyline-edit-defaults-ac1032.dwg` (SHA-256
`d9b40e17795017611cdf96ee50b04444ca1e35298a70827b0bf3b8dc93c5e5d2`) are original
MIT-licensed fixtures authored with ezdxf 1.4.5 and saved/read using ACadSharp 3.8.35.
They have distinct positive and negative drawing thickness defaults and positive polyline width
defaults, different from the existing entities' thickness and widths. Regenerate the source DXF:

```python
import ezdxf

for version, thickness, width in [("R2010", 3.25, 5.5), ("R2018", -2.75, 4.125)]:
    d = ezdxf.new(version)
    d.header["$DIMSTYLE"] = "Standard"
    d.header["$THICKNESS"] = thickness
    d.header["$PLINEWID"] = width
    d.header["$INSUNITS"] = 4
    m = d.modelspace()
    m.add_line((1, 2, 3), (4, 6, 8), dxfattribs={"thickness": 1.25})
    m.add_lwpolyline([(2, 3), (8, 10)], dxfattribs={"const_width": 0.75, "thickness": -0.5})
    m.add_lwpolyline([(20, 30), (80, 100)])
    d.saveas(f"{version}-defaults.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))` for each source.
The independent DWG readback verifies both header defaults through the public API.
The regression verifies the DXF settings and the original per-entity values, including zero defaults.

### Angular direction, text mirroring and polyline generation settings

`editing-flags-ac1024.dwg` (SHA-256
`7c80db7a7c35b2676630c918e14087cd361f868990407b7699d1d6a77e317b49`) and
`editing-flags-ac1032.dwg` (SHA-256
`550e7b5da1337010fda076629c3b8c501cc30fa2f269fcbc5079aed7979dc316`) are original
MIT-licensed fixtures authored with ezdxf 1.4.5 and saved/read using ACadSharp 3.8.35.
They use opposite drawing settings and retain a polyline whose own generation flag is opposite
to the drawing default. Regenerate the source DXF:

```python
import ezdxf

for version, direction, mirror, generation in [("R2010", 1, 0, 1), ("R2018", 0, 1, 0)]:
    d = ezdxf.new(version)
    d.header["$DIMSTYLE"] = "Standard"
    d.header["$ANGBASE"] = 0
    d.header["$ANGDIR"] = direction
    d.header["$MIRRTEXT"] = mirror
    d.header["$PLINEGEN"] = generation
    d.header["$INSUNITS"] = 4
    m = d.modelspace()
    m.add_arc((4, 5, 0), 3, 17, 98)
    m.add_line((1, 2, 3), (4, 5, 6))
    m.add_lwpolyline([(0, 0), (1, 2), (3, 4)], dxfattribs={"flags": 0 if generation else 128})
    m.add_text("Existing text", dxfattribs={"insert": (5, 6, 0), "rotation": 25, "height": 1.5})
    d.saveas(f"{version}-angles.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))` for each source.
Independent readback verifies all three flags through the public header API; existing arc angles,
text placement and polyline flags are independent of the drawing settings.

### Orthogonal input and display flags

`display-flags-ac1024.dwg` (SHA-256
`c5d937c21c2b06018ca8bc8cec99785c827c456fdb59d7f07582a0992670c4ec`) and
`display-flags-ac1032.dwg` (SHA-256
`38a3d6eebc27515db36e2caef0f5fc5f459ad16f91cdccf99210d94f569c77f6`) are original
MIT-licensed fixtures authored with ezdxf 1.4.5 and saved/read using ACadSharp 3.8.35.
They use opposite stored header flags and the same geometry. Regenerate the source DXF:

```python
import ezdxf

for version, ortho, fill, qtext, pslt in [("R2010", 1, 0, 1, 0), ("R2018", 0, 1, 0, 1)]:
    d = ezdxf.new(version)
    for key, value in {"$DIMSTYLE": "Standard", "$ORTHOMODE": ortho, "$FILLMODE": fill,
                       "$QTEXTMODE": qtext, "$PSLTSCALE": pslt, "$INSUNITS": 4}.items():
        d.header[key] = value
    m = d.modelspace()
    m.add_line((1, 2, 3), (5, 6, 7))
    m.add_solid([(1, 1), (2, 1), (1, 3), (2, 3)])
    m.add_lwpolyline([(0, 0, .3, .8), (1, 2, .8, 1.5), (3, 4, 1.5, .3)], format="xyse")
    m.add_text("Display settings", dxfattribs={"insert": (5, 6, 0), "rotation": 25, "height": 1.5})
    d.saveas(f"{version}-flags.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))` for each source.
Independent DWG readback verifies the stored header values; entity vertices, widths, and text
placement remain independent of these settings.

### Trace, sketch, fillet and chamfer length defaults

`length-defaults-ac1024.dwg` (SHA-256
`359bcfd9c5869599decb4c5e427f7383837a0bd65f28b177f51297589a65d2f9`) and
`length-defaults-ac1032.dwg` (SHA-256
`051a66487e23e8146797dea573d641c60b9bb0679861593513502aec7f3a9234`) are original
MIT-licensed fixtures authored with ezdxf 1.4.5 and saved/read using ACadSharp 3.8.35.
They contain different positive and zero editing lengths with identical geometry. Regenerate the source DXF:

```python
import ezdxf

keys = ["$TRACEWID", "$SKETCHINC", "$FILLETRAD", "$CHAMFERA", "$CHAMFERB", "$CHAMFERC"]
for version, values in [("R2010", (1.25, .125, 2.5, 3.75, 4.125, 5.5)),
                        ("R2018", (2.25, .75, 0., 0., 1.5, 0.))]:
    d = ezdxf.new(version)
    for key, value in {"$DIMSTYLE": "Standard", "$INSUNITS": 4, "$CHAMFERD": 0.,
                       **dict(zip(keys, values))}.items():
        d.header[key] = value
    m = d.modelspace()
    m.add_line((1, 2, 3), (4, 6, 8))
    m.add_arc((5, 8, 0), 1.5, 15, 100)
    m.add_solid([(0, 0), (1, 0), (0, 2), (1, 2)])
    m.add_lwpolyline([(0, 0, 0), (1, 2, .25), (3, 4, 0)], format="xyb")
    d.saveas(f"{version}-defaults.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))` for each source.
The independent DWG readback verifies all six lengths through the public header API.
The regression also checks that the existing line, arc, solid and bulged polyline remain unchanged.

### Long plain MTEXT DXF chunks

`mtext-long-ac1032.dwg` (SHA-256
`0157e558b6d093e7456eae9c49eeca67fd7366030ddf48e38426017757233ac1`)
is an original MIT-licensed fixture made with ezdxf 1.4.5 and ACadSharp 3.8.35.
It covers exact chunk boundaries, a paragraph token crossing a boundary, Cyrillic
and supplementary Unicode characters. Reproduce the source DXF:

```python
import ezdxf

d = ezdxf.new("R2018")
d.header["$DIMSTYLE"] = "Standard"
m = d.modelspace()
texts = ["A"*249, "B"*250, "C"*251, "D"*500, "E"*249 + r"\P" + "F"*249,
         "Я"*250, "Ю"*251, "Ж"*249 + "🙂" + "Z"*5, "🙂"*250]
for i, text in enumerate(texts):
    m.add_mtext(text, dxfattribs={"insert": (i*100, 10, 0),
        "char_height": 2, "width": 35, "line_spacing_style": 2,
        "line_spacing_factor": 1})
m.add_line((0, 0, 0), (4, 6, 8))
d.saveas("source.dxf")
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))`.
All nine paragraphs were independently read back from DWG and the exported DXF.

### Literal MTEXT DXF escapes

`mtext-literal-escapes-ac1032.dwg` (SHA-256
`756f999f2039969f04fabf19672ce4fdf35236c18117780939028ae17db6a462`)
is an original MIT-licensed drawing generated with ezdxf 1.4.5 and ACadSharp 3.8.35.
It includes literal escapes spanning chunk boundaries, a 2,049-scalar string with a
supplementary character, and unsupported formatting controls as negative cases.
Reproduce its source DXF:

```python
import ezdxf
cases=[
 ('path',r'C:\\work\\model'),
 ('braces',r'\{Кириллица\}'),
 ('nbsp',r'A\~B'),
 ('literal-paragraph',r'\\P\Pnext'),
 ('brace-chunk','A'*249+r'\{B\}'),
 ('slash-chunk','Б'*249+r'\\P'),
 ('nbsp-chunk','Я'*249+r'\~🙂'),
 ('long-string','Ж'*2046+r'\\'+'🙂'),
 ('terminal-slash',r'end\\'),
 ('control-plain','plain'),
 ('rich',r'Formatted\H2x;word'),
 ('group','{group}'),
 ('unsupported-break',r'column\Xnext'),
 ('field',r'%<field>%'),
 ('percent',r'%%d'),
 ('dangling','end\\'),
]
d=ezdxf.new('R2018');d.header['$DIMSTYLE']='Standard';m=d.modelspace()
for i,(name,text) in enumerate(cases):m.add_mtext(text,dxfattribs={'insert':(100*i,10,0),'char_height':2,'width':35,'line_spacing_style':2,'line_spacing_factor':1})
m.add_line((0,0,0),(4,6,8));d.saveas('source.dxf')
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))`. Six unsupported strings remain
excluded; the other ten paragraphs and the line are independently verified after DXF readback.

### Underline and overline MTEXT DXF

`mtext-decorations-ac1032.dwg` (SHA-256 `bd9100c9b5476df291c79d97d29146e7a22ce3113e14491919a9a82581479beb`) is an original MIT-licensed
fixture generated with ezdxf 1.4.5 and ACadSharp 3.8.35. It includes combinations of underline
and overline, chunk boundaries, 2,047 and 2,048 UTF-16 code units, supplementary Unicode
and six unsupported strings. Reproduce the source DXF:

```python
import ezdxf
cases=[
 ('underline',r'Before \LU\l after'),
 ('overline',r'Before \OO\o after'),
 ('both',r'\Lunder \Oboth\l over\o plain'),
 ('paragraph',r'\Lfirst\Psecond\l'),
 ('end-active',r'Before \Lto end'),
 ('literal',r'\{literal \\L\} \OКириллица\o'),
 ('start-boundary','A'*249+r'\LB\l'),
 ('stop-boundary',r'\O'+'Б'*247+r'\o🙂'),
 ('length-2047',r'\L'+'A'*2043+r'\l'),
 ('length-2048',r'\O'+'Б'*2042+'🙂'+r'\o'),
 ('long-unicode',r'\L'+'Ж'*2046+'🙂'+r'\l'),
 ('plain','plain'),
 ('strike',r'\Kstrike\k'),
 ('font-size',r'\Lunder\l\H2x;size'),
 ('brace-group',r'{\Lgroup\l}'),
 ('field',r'\O%<field>%\o'),
 ('percent',r'\L%%d\l'),
 ('dangling','end\\'),
]
d=ezdxf.new("R2018")
d.header['$DIMSTYLE']='Standard'
m=d.modelspace()
for i,(name,text) in enumerate(cases):
 m.add_mtext(text,dxfattribs={'insert':(100*i,10,0),'char_height':2,'width':35,'line_spacing_style':2,'line_spacing_factor':1})
m.add_line((0,0,0),(4,6,8))
d.saveas('source.dxf')
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))`. All 18 source strings were
independently verified on readback; the twelve supported labels and one line are retained
in the exported DXF. Strike-through is intentionally excluded because the output version is R2007.

### Layer, linetype and text style tables

| Drawing | SHA-256 |
| --- | --- |
| `symbol-tables-ac1018.dwg` | `a4ac482ec0b2de304f052956555c232b8ddda48a17dcdce030584f8cfecb064f` |
| `symbol-tables-ac1024.dwg` | `57f98b65470c0524305f063de2422db7fb0485cb7926031262102d828b684650` |
| `symbol-tables-ac1027.dwg` | `e18047b427e0775b176116ee525e015ef39c375e90849e120b2831283f8521bd` |
| `symbol-tables-ac1032.dwg` | `5208caedc3108133e485906fe51cda379b8c88ebdcd57cb54c7f4331cb4fe166` |

These original MIT-licensed drawings were created from scratch with ACadSharp 3.8.35. Layer `Pipes` uses a
linetype with embedded text and a shape, each drawn with its own text style; layer `Hidden` uses a plain dashed
linetype and is frozen, locked and not plotted. Two entities have an explicit linetype. The project setup is
the one described for the primitives; the recipe is:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    var notes = new TextStyle("Notes")
    {
        Filename = "arial.ttf", Height = 2.5, Width = 0.8, ObliqueAngle = 0.25, LastHeight = 3.5,
        MirrorFlag = TextMirrorFlag.Backward, Flags = StyleFlags.VerticalText,
    };
    var symbols = new TextStyle("Symbols") { Filename = "ltypeshp.shx", BigFontFilename = "bigfont.shx" };
    drawing.TextStyles.Add(notes);
    drawing.TextStyles.Add(symbols);

    var dashed = new LineType("Dashed_Test") { Description = "Dash and gap" };
    dashed.AddSegment(new LineType.Segment { Length = 1.5 });
    dashed.AddSegment(new LineType.Segment { Length = -0.75 });
    dashed.AddSegment(new LineType.Segment { Length = 0 });
    dashed.AddSegment(new LineType.Segment { Length = -0.25 });
    drawing.LineTypes.Add(dashed);

    var gas = new LineType("Gas_Test") { Description = "Gas line" };
    gas.AddSegment(new LineType.Segment { Length = 12 });
    gas.AddSegment(new LineType.Segment
    {
        Length = -5, Text = "GAS", Style = notes, Flags = LineTypeShapeFlags.Text,
        Offset = new XY(-2.5, -1.25), Scale = 2, Rotation = 0.5,
    });
    gas.AddSegment(new LineType.Segment
    {
        Length = -3, ShapeNumber = 132, Style = symbols, Flags = LineTypeShapeFlags.Shape | LineTypeShapeFlags.RotationIsAbsolute,
        Offset = new XY(0.5, 0.125), Scale = 1.5, Rotation = 0.75,
    });
    drawing.LineTypes.Add(gas);

    var pipes = new Layer("Pipes") { Color = new Color(3), LineType = gas, LineWeight = LineWeightType.W50 };
    var hidden = new Layer("Hidden") { Color = new Color(5), LineType = dashed, Flags = LayerFlags.Frozen | LayerFlags.Locked, PlotFlag = false };
    drawing.Layers.Add(pipes);
    drawing.Layers.Add(hidden);

    drawing.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(50, 0, 0)) { Layer = pipes });
    drawing.Entities.Add(new Line(new XYZ(0, 10, 0), new XYZ(50, 10, 0)) { Layer = hidden, LineType = gas });
    drawing.Entities.Add(new Circle(new XYZ(25, 25, 0), 5) { LineType = dashed });
    DwgWriter.Write($"symbol-tables-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

The writer stores the STYLE control object where other writers store the null external reference of a STYLE
record, does not set the shape-file flag, and like the R2004 primitives gives a malformed `AcDb:AppInfo`
string in the AC1018 file.

### Leaders and multileaders

| Drawing | SHA-256 |
| --- | --- |
| `leaders-ac1015.dwg` | `00f991c5fc3c649041801f34f846768f8c61d2451c03d053f602ac9dda56cc38` |
| `leaders-ac1018.dwg` | `1743244ec78388f5b74c90e795149069bc7035522c2f8d39761502fe470f8ade` |
| `leaders-ac1024.dwg` | `f296e12b1dcb8ea2724e83b25d2575a14fdf1626c82ac1fa374df88fce47fee0` |
| `leaders-ac1027.dwg` | `9172a5f0c9bf903de522fe44466ec90ba35a4a8945f87299d952334a3321ff07` |
| `leaders-ac1032.dwg` | `484a2b295d75640fe85aca3137e1d38c5670f3405d4c0b82ec9205c3202a6c26` |

These original MIT-licensed drawings were created from scratch with ACadSharp 3.8.35. Each has a LEADER without
annotation, a MULTILEADER with text and leaders on two sides, and a MULTILEADER with a block and one attribute value.
The writer stores the MULTILEADER class with the item class ID of an object (499), and the AC1018 file has the
malformed `AcDb:AppInfo` string described for the primitives. The project setup is the one described there; the
recipe is:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using Context = ACadSharp.Objects.MultiLeaderObjectContextData;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    var leader = new Leader
    {
        CreationType = LeaderCreationType.CreatedWithoutAnnotation,
        PathType = LeaderPathType.Spline, ArrowHeadEnabled = true, HookLineDirection = HookLineDirection.Same,
        HorizontalDirection = new XYZ(0, 1, 0), BlockOffset = new XYZ(0.5, 0.25, 0),
        AnnotationOffset = new XYZ(1.5, -0.5, 0), TextHeight = 2.75, TextWidth = 18.5,
    };
    leader.Vertices.Add(new XYZ(10, 20, 0));
    leader.Vertices.Add(new XYZ(20, 40, 0));
    leader.Vertices.Add(new XYZ(29, 40, 0));
    drawing.Entities.Add(leader);

    var marker = new BlockRecord("Marker");
    marker.Entities.Add(new Circle(new XYZ(0, 0, 0), 2));
    var number = new AttributeDefinition { Tag = "NUMBER", Prompt = "Number", Value = "0", Height = 1.5 };
    marker.Entities.Add(number);
    drawing.BlockRecords.Add(marker);

    var text = new MultiLeader
    {
        ContentType = LeaderContentType.MText, PathType = MultiLeaderPathType.StraightLineSegments,
        PropertyOverrideFlags = MultiLeaderPropertyOverrideFlags.LineColor | MultiLeaderPropertyOverrideFlags.TextHeight,
        LineColor = new Color(3), LeaderLineWeight = LineWeightType.W35, EnableLanding = true, EnableDogleg = true,
        LandingDistance = 4.5, ArrowheadSize = 1.25, ScaleFactor = 2, TextFrame = true,
    };
    var content = text.ContextData;
    content.ScaleFactor = 2;
    content.ContentBasePoint = new XYZ(60, 50, 0);
    content.TextHeight = 3.5;
    content.ArrowheadSize = 2.5;
    content.LandingGap = 0.75;
    content.BaseDirection = new XYZ(1, 0, 0);
    content.BaseVertical = new XYZ(0, 1, 0);
    content.HasTextContents = true;
    content.TextLabel = "Pump {\\C1;P-1}\\PDN 50";
    content.TextNormal = new XYZ(0, 0, 1);
    content.TextLocation = new XYZ(61, 52, 0);
    content.Direction = new XYZ(1, 0, 0);
    content.TextRotation = 0.125;
    content.BoundaryWidth = 24;
    content.BoundaryHeight = 8;
    content.LineSpacingFactor = 1.1;
    content.LineSpacing = LineSpacingStyle.Exactly;
    var left = new Context.LeaderRoot
    {
        ContentValid = true, ConnectionPoint = new XYZ(55, 50, 0), Direction = new XYZ(1, 0, 0), LandingDistance = 9,
    };
    left.Lines.Add(Line(0, new XYZ(40, 10, 0), new XYZ(45, 30, 0)));
    left.Lines.Add(Line(1, new XYZ(35, 60, 0)));
    var right = new Context.LeaderRoot
    {
        ContentValid = true, ConnectionPoint = new XYZ(90, 50, 0), Direction = new XYZ(-1, 0, 0), LeaderIndex = 1, LandingDistance = 7,
    };
    right.Lines.Add(Line(2, new XYZ(110, 20, 0)));
    content.LeaderRoots.Add(left);
    content.LeaderRoots.Add(right);
    drawing.Entities.Add(text);

    var block = new MultiLeader
    {
        ContentType = LeaderContentType.Block, PathType = MultiLeaderPathType.Spline, BlockContent = marker,
        BlockContentScale = new XYZ(2, 3, 4), BlockContentRotation = 0.5, ArrowheadSize = 1.75,
    };
    block.BlockAttributes.Add(new MultiLeader.BlockAttribute { AttributeDefinition = number, Text = "17", Index = 1, Width = 6.5 });
    content = block.ContextData;
    content.HasContentsBlock = true;
    content.BlockContent = marker;
    content.BlockContentNormal = new XYZ(0, 0, 1);
    content.BlockContentLocation = new XYZ(150, 50, 0);
    content.BlockContentScale = new XYZ(2, 3, 4);
    content.BlockContentRotation = 0.5;
    var root = new Context.LeaderRoot
    {
        ContentValid = true, ConnectionPoint = new XYZ(140, 50, 0), Direction = new XYZ(1, 0, 0), LandingDistance = 5,
    };
    root.Lines.Add(Line(0, new XYZ(120, 10, 0), new XYZ(130, 30, 0)));
    content.LeaderRoots.Add(root);
    drawing.Entities.Add(block);
    DwgWriter.Write($"leaders-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}

static Context.LeaderLine Line(int index, params XYZ[] points)
{
    var line = new Context.LeaderLine { Index = index };
    foreach (var point in points)
    {
        line.Points.Add(point);
    }

    return line;
}
```

### Dimension variants

| Drawing | SHA-256 |
| --- | --- |
| `dimensions-ac1018.dwg` | `a0dbfcff26c740b2b93254a84f8db257808d20721c8d6b1eeabd0d9cc2d445b9` |
| `dimensions-ac1024.dwg` | `3851c3f5bdce465cd12555989db7f817ff43afb00f6b09164cbad90d65204253` |
| `dimensions-ac1027.dwg` | `119859dd1df3dd78d61be79a91b0a16a5d1814b07725bb7d1759522b2d9adcdc` |
| `dimensions-ac1032.dwg` | `3baf40f1321346cb761626b08594f790a26335e083ddeb8f229dd626b34b450e` |

These original MIT-licensed drawings were created from scratch with ACadSharp 3.8.35. Each holds one dimension of
every decoded variant: ordinate, linear, aligned, 3-point angular, 2-line angular, radius, diameter and arc length.
The authored values differ per field and per dimension, and the block of dimension n holds one line at x = n.
The dimensions are not geometrically meaningful; the writer computes the stored measurement. The project setup is
the one described for the primitives; the recipe is:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    var style = new DimensionStyle("Sizes");
    drawing.DimensionStyles.Add(style);
    int n = 0;

    void Add(Dimension dimension)
    {
        n++;
        var block = new BlockRecord($"*D{n}");
        block.Entities.Add(new Line(new XYZ(n, 0, 0), new XYZ(n, n, 0)));
        drawing.BlockRecords.Add(block);
        dimension.Block = block;
        dimension.Style = style;
        dimension.Text = $"size {n}";
        dimension.TextMiddlePoint = new XYZ(100 + n, 200 + n, 0.5);
        dimension.InsertionPoint = new XYZ(300 + n, 400 + n, 0.5);
        dimension.TextRotation = 0.125 * n;
        dimension.HorizontalDirection = 0.0625 * n;
        dimension.AttachmentPoint = (AttachmentPointType)n;
        dimension.LineSpacingStyle = LineSpacingStyleType.Exact;
        dimension.LineSpacingFactor = 1 + 0.25 * n;
        dimension.FlipArrow1 = n % 2 == 1;
        dimension.FlipArrow2 = n % 2 == 0;
        drawing.Entities.Add(dimension);
    }

    Add(new DimensionOrdinate { DefinitionPoint = new(1, 2, 3), FeatureLocation = new(4, 5, 6), LeaderEndpoint = new(7, 8, 9), IsOrdinateTypeX = true });
    Add(new DimensionLinear { FirstPoint = new(11, 12, 13), SecondPoint = new(14, 15, 16), DefinitionPoint = new(17, 18, 19), ExtLineRotation = 0.5, Rotation = 0.75 });
    Add(new DimensionAligned { FirstPoint = new(21, 22, 23), SecondPoint = new(24, 25, 26), DefinitionPoint = new(27, 28, 29), ExtLineRotation = 0.625 });
    Add(new DimensionAngular3Pt { DefinitionPoint = new(31, 32, 33), FirstPoint = new(34, 35, 36), SecondPoint = new(37, 38, 39), AngleVertex = new(30, 31, 30) });
    Add(new DimensionAngular2Line { DimensionArc = new(41, 42, 0.5), FirstPoint = new(43, 44, 45), SecondPoint = new(46, 47, 48), AngleVertex = new(49, 50, 51), DefinitionPoint = new(52, 54, 53) });
    Add(new DimensionRadius { DefinitionPoint = new(61, 62, 63), AngleVertex = new(64, 65, 66), LeaderLength = 2.5 });
    Add(new DimensionDiameter { AngleVertex = new(71, 72, 73), DefinitionPoint = new(74, 75, 76), LeaderLength = 3.5 });
    Add(new DimensionArc
    {
        DefinitionPoint = new(81, 82, 83), FirstPoint = new(84, 85, 86), SecondPoint = new(87, 88, 89), Center = new(90, 91, 92),
        IsPartial = true, StartAngle = 0.375, EndAngle = 1.375, HasLeader = true, LeaderPoint1 = new(93, 94, 95), LeaderPoint2 = new(96, 97, 98),
    });
    DwgWriter.Write($"dimensions-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

Like the other R2004 drawings of this writer, the AC1018 file has a malformed `AcDb:AppInfo` string.

### Hatch boundaries

| Drawing | SHA-256 |
| --- | --- |
| `hatches-ac1018.dwg` | `171ee3025d647d00256cd61640956f762be7adb6c5033ae630d566fe40d7d7f8` |
| `hatches-ac1024.dwg` | `5107814e7b69110b15e4f2e6b2cf2b3e41952ba0cd31bfe73b5d7e77a27fb7fb` |
| `hatches-ac1027.dwg` | `84e612de1ab974a2a912f896942f51d628c7e3187772dcbc1b03d3dd8e1dfe19` |
| `hatches-ac1032.dwg` | `a31e8800785ba519529e7dc180978891ef7656d6b2cc86ad2d9d12c25cd22c51` |

These original MIT-licensed drawings were created from scratch with ACadSharp 3.8.35. The first hatch is associative
and has two pattern lines with different values in every field, and three paths made of lines, arcs, an elliptical arc and
splines; the elliptical arc and one arc run clockwise. The second is a solid fill in a tilted plane with three nested
polyline paths, the outer one with bulges. A LINE, an ARC and a CIRCLE are the boundary entities of the first hatch. The
project setup is the one described for the primitives; the recipe is:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using Path = ACadSharp.Entities.Hatch.BoundaryPath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1024, ACadVersion.AC1027, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);
    var line = new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0));
    var arc = new Arc(new XYZ(10, 5, 0), 5, -Math.PI / 2, Math.PI / 2);
    var circle = new Circle(new XYZ(20, 20, 0), 3);
    drawing.Entities.Add(line);
    drawing.Entities.Add(arc);
    drawing.Entities.Add(circle);

    var edges = new Hatch
    {
        IsSolid = false, IsAssociative = true, IsDouble = true, Elevation = 1.5, PixelSize = 0.0625,
        Style = HatchStyleType.Outer, PatternType = HatchPatternType.Custom, PatternAngle = 0.375, PatternScale = 2.5,
        SeedPoints = [new XY(1, 5), new XY(3, 4)],
    };
    edges.Pattern = new HatchPattern("Lines_Test");
    edges.Pattern.Lines.Add(new HatchPattern.Line { Angle = 0.5, BasePoint = new XY(1.25, 2.25), Offset = new XY(-3.25, 4.25), DashLengths = [1.5, -0.5, 0, -0.75] });
    edges.Pattern.Lines.Add(new HatchPattern.Line { Angle = 0.625, BasePoint = new XY(5.25, 6.25), Offset = new XY(7.25, -8.25) });

    var outline = new Path { Flags = BoundaryPathFlags.External | BoundaryPathFlags.Derived };
    outline.Edges.Add(new Path.Line { Start = new XY(0, 0), End = new XY(10, 0) });
    outline.Edges.Add(new Path.Arc { Center = new XY(10, 5), Radius = 5, StartAngle = -Math.PI / 2, EndAngle = Math.PI / 2, CounterClockWise = true });
    outline.Edges.Add(new Path.Line { Start = new XY(10, 10), End = new XY(0, 10) });
    outline.Edges.Add(new Path.Ellipse { Center = new XY(0, 5), MajorAxisEndPoint = new XY(0, 5), RadiusRatio = 0.25, StartAngle = 0, EndAngle = Math.PI, CounterClockWise = false });
    outline.Entities.Add(line);
    outline.Entities.Add(arc);
    edges.Paths.Add(outline);

    var island = new Path { Flags = BoundaryPathFlags.Outermost };
    var spline = new Path.Spline { Degree = 2, StartTangent = new XY(0.25, 0.5), EndTangent = new XY(0.75, -0.5) };
    spline.Knots.AddRange([0, 0, 0, 1, 1, 1]);
    spline.ControlPoints.AddRange([new XYZ(4, 4, 1), new XYZ(6, 8, 1), new XYZ(8, 4, 1)]);
    spline.FitPoints.AddRange([new XY(4, 4), new XY(6, 6), new XY(8, 4)]);
    island.Edges.Add(spline);
    island.Edges.Add(new Path.Line { Start = new XY(8, 4), End = new XY(4, 4) });
    edges.Paths.Add(island);

    var rational = new Path();
    var weighted = new Path.Spline { Degree = 2, IsRational = true, IsPeriodic = true };
    weighted.Knots.AddRange([0, 0, 0, 2, 2, 2]);
    weighted.ControlPoints.AddRange([new XYZ(5, 2, 1), new XYZ(6, 3, 0.5), new XYZ(7, 2, 2)]);
    rational.Edges.Add(weighted);
    rational.Edges.Add(new Path.Arc { Center = new XY(6, 2), Radius = 1, StartAngle = 0, EndAngle = Math.PI, CounterClockWise = false });
    rational.Entities.Add(circle);
    edges.Paths.Add(rational);
    drawing.Entities.Add(edges);

    var nested = new Hatch { IsSolid = true, Pattern = HatchPattern.Solid, Normal = new XYZ(0, 0.6, 0.8), Elevation = 2.5, SeedPoints = [new XY(21, 1)] };
    foreach (var (min, max, bulge, flags) in new[] { (20d, 40d, 0.5, BoundaryPathFlags.External), (24d, 36d, 0d, BoundaryPathFlags.Outermost), (28d, 32d, 0d, BoundaryPathFlags.Default) })
    {
        var polyline = new Path.Polyline { IsClosed = true };
        polyline.Vertices.AddRange([new XYZ(min, min, bulge), new XYZ(max, min, 0), new XYZ(max, max, -bulge / 2), new XYZ(min, max, 0)]);
        var path = new Path { Flags = flags | BoundaryPathFlags.Polyline };
        path.Edges.Add(polyline);
        nested.Paths.Add(path);
    }

    drawing.Entities.Add(nested);
    DwgWriter.Write($"hatches-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

The AC1018 drawing does not store the fit points. Like the other R2004 drawings of this writer, it has a malformed
`AcDb:AppInfo` string.

### Indexed colour MTEXT DXF

`mtext-indexed-colours-ac1032.dwg` (SHA-256 `4ae217f824cbb57f2f0e61eacfc6b823dfda3556b71503f8a08c64c787566481`) is an original MIT-licensed drawing
generated with ezdxf 1.4.5 and ACadSharp 3.8.35. It covers indexed colours 0–256,
mixed line decorations, Unicode, and commands spanning DXF chunk and DWG object-length boundaries.
The malformed or unsupported controls remain excluded. Reproduce the source DXF:

```python
import ezdxf
cases=[
 ('palette',r'\C0;block \C256;layer \C1;red \C255;white'),
 ('leading-zero',r'Before \C007;white \C42;next'),
 ('mixed',r'\L\C3;green\l\P\O\C5;blue\o'),
 ('literal',r'\{literal \\C257;\} \C2;Кириллица'),
 ('adjacent',r'\C1;\C2;yellow'),
 ('chunk-start','A'*249+r'\C4;cyan'),
 ('chunk-end',r'\C2;'+'Б'*244+r'\C255;🙂'),
 ('length-2047',r'\C1;'+'A'*2043),
 ('length-2048',r'\C2;'+'Б'*2042+'🙂'),
 ('long-unicode',r'\C255;'+'Ж'*2046+'🙂'+r'\C0;end'),
 ('plain','plain'),
 ('range',r'\C257;bad'),
 ('missing-semicolon',r'\C1missing'),
 ('empty',r'\C;bad'),
 ('negative',r'\C-1;bad'),
 ('signed',r'\C+1;bad'),
 ('long-number',r'\C0001;bad'),
 ('non-digit',r'\C1x;bad'),
 ('rgb',r'\c255;rgb'),
 ('group',r'{\C1;red}'),
 ('other-command',r'\C1;red\H2x;size'),
 ('late-invalid','A'*600+r'\C256;ok\C257;bad'),
]
d=ezdxf.new("R2018")
d.header['$DIMSTYLE']='Standard'
m=d.modelspace()
for i,(name,text) in enumerate(cases):
 m.add_mtext(text,dxfattribs={'insert':(100*i,10,0),'char_height':2,'width':35,'line_spacing_style':2,'line_spacing_factor':1})
m.add_line((0,0,0),(4,6,8))
d.saveas('source.dxf')
```

Then use `DwgWriter.Write(path, DxfReader.Read(source))`. The 22 source strings
were independently read back; 12 supported labels (including the `rgb` case with a true-colour command)
and one line are retained.

### Polylines and polyline meshes

The `polylines-*` drawings are original MIT-licensed drawings generated with ACadSharp 3.8.35.

| Drawing | DWG release | SHA-256 of the committed file |
| --- | --- | --- |
| `polylines-ac1015.dwg` | AC1015 (2000) | `4177cdfa2dfe721e4c1d50244cb5b29a1585c58f5ddf32d2f2796f156390fe02` |
| `polylines-ac1018.dwg` | AC1018 (2004) | `16b816a9ec184c3de836f9422f2aa32ed9baf33c2736c037f813b79d42086387` |
| `polylines-ac1032.dwg` | AC1032 (2018) | `801045947ce0fc3f979a532fcb1c15360c39eea8ea365a73a633d3df0d4ffbfa` |

Model space holds one LWPOLYLINE, 2D POLYLINE, 3D POLYLINE, polyface mesh and polygon mesh. The R2000 drawing has no
polyface mesh: ACadSharp 3.8.35 writes next-entity links that do not lead from the first vertex of an R2000 polyface
mesh to its last face. To regenerate it, add `ACadVersion.AC1015` to the releases of this recipe and leave the polyface
mesh out for that release:

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;

foreach (var version in new[] { ACadVersion.AC1018, ACadVersion.AC1032 })
{
    var drawing = new CadDocument(version);

    var light = new LwPolyline { Elevation = 5, Thickness = 0.5, IsClosed = true };
    light.Vertices.Add(new LwPolyline.Vertex(new XY(1, 2)) { Bulge = 0.25, StartWidth = 0.1, EndWidth = 0.2 });
    light.Vertices.Add(new LwPolyline.Vertex(new XY(11, 3)) { Bulge = -0.5, StartWidth = 0.3, EndWidth = 0.4 });
    light.Vertices.Add(new LwPolyline.Vertex(new XY(12, 14)) { StartWidth = 0.5, EndWidth = 0.6 });
    drawing.Entities.Add(light);

    var flat = new Polyline2D { Elevation = 6 };
    flat.Vertices.Add(new Vertex2D(new XY(21, 2)) { Bulge = 0.75, StartWidth = 0.7, EndWidth = 0.8 });
    flat.Vertices.Add(new Vertex2D(new XY(31, 4)) { StartWidth = 0.9, EndWidth = 1.1 });
    drawing.Entities.Add(flat);

    var spatial = new Polyline3D { IsClosed = true };
    spatial.Vertices.Add(new Vertex3D(new XYZ(41, 1, 2)));
    spatial.Vertices.Add(new Vertex3D(new XYZ(51, 3, 4)));
    spatial.Vertices.Add(new Vertex3D(new XYZ(52, 13, 5)));
    drawing.Entities.Add(spatial);

    // A pyramid: a four-sided base with one hidden edge, and two triangles.
    var polyface = new PolyfaceMesh();
    foreach (var point in new[] { new XYZ(61, 1, 0), new XYZ(71, 2, 0), new XYZ(72, 12, 0), new XYZ(62, 11, 0), new XYZ(66, 6, 8) })
    {
        polyface.Vertices.Add(new VertexFaceMesh(point));
    }

    polyface.Faces.Add(new VertexFaceRecord { Index1 = 1, Index2 = -2, Index3 = 3, Index4 = 4 });
    polyface.Faces.Add(new VertexFaceRecord { Index1 = 1, Index2 = 2, Index3 = 5 });
    polyface.Faces.Add(new VertexFaceRecord { Index1 = 2, Index2 = 3, Index3 = 5 });
    drawing.Entities.Add(polyface);

    var polygon = new PolygonMesh { IsClosed = true, MVertexCount = 3, NVertexCount = 2, MSmoothSurfaceDensity = 7, NSmoothSurfaceDensity = 9 };
    for (int m = 0; m < 3; m++)
    {
        for (int n = 0; n < 2; n++)
        {
            polygon.Vertices.Add(new PolygonMeshVertex(new XYZ(81 + 10 * m, 1 + 5 * n, m + 0.5 * n)) { Flags = VertexFlags.PolygonMesh3D });
        }
    }

    drawing.Entities.Add(polygon);
    DwgWriter.Write($"polylines-{version.ToString().ToLowerInvariant()}.dwg", drawing);
}
```

The AC1018 file has the malformed `AcDb:AppInfo` string of the other R2004 fixtures.

## AutoCAD 2007 drawings (`ac1021/`)

Three AC1021 drawings for #29. They have a folder of their own because they come from AutoCAD,
while the drawings directly in `test-files/public` are written for the tests.

**Origin and licence:** modified copies of drawings that their authors released under CC0 1.0 (public domain).

| Drawing | Source (repository at commit) and file there | Saved by | SHA-256 of the committed file |
| --- | --- | --- | --- |
| `basic-entities-ac1021.dwg` | [Matleyx78/dxf-test-file@7cd064d](https://github.com/Matleyx78/dxf-test-file/tree/7cd064d895fde1495c45154ebf55c6ee12145e64), `dwg/dwg-versioni-rifiutate-2007.dwg` | AutoCAD R.47.0.0 | `59d422cc4a506bdfad7d2082331a9da64c9456edf6a2162c471a5ecf0171c717` |
| `floor-plan-ac1021.dwg` | [005SNN/omd-test-drawings@5f87134](https://github.com/005SNN/omd-test-drawings/tree/5f87134a0989ece1da587f134b53192d146ed7b1), `omd-plan-2007.dwg` | AutoCAD LT 2027 for Mac | `fff2c982a2953f4eefc59975c5c206b85e9360df418dcdc14094d8161bcaf5b0` |
| `blocks-hatches-ac1021.dwg` | the same repository, `basics-2007.dwg` | AutoCAD LT 2027 for Mac | `dfbd0dbde722925f7cc138cdad8fab5f8c136afd50a94f04b100a4c7d6e8cc1e` |

**Changes to the source files:** the personal metadata that AutoCAD had stored is overwritten with neutral text of
the same length. The "last saved by" name is `fixture`, padded with `_` where the original was longer. Where a drawing
stored a save path or a plot configuration path, its folders are replaced in the same way. The checksums covering
these bytes are recomputed, and a changed page of the object section is compressed again. Entities, tables, layouts,
header variables and the preview image read the same as in the source files. The changed copies have not been opened
in AutoCAD.

**Where the expected values come from:** none was captured from DwgIO.

- Entities, handles, layers, strings and header variables: AutoCAD's DXF export of the same drawing, which
  lies next to each source file under the same name with `.dxf`. The DXF files are not committed
  (SHA-256 in table order: `0845e589493c273c170331f99becfb4996461eac973bf16c38352df53c0d6441`,
  `1063fc204efb368d7365f3c889d5863c88a7464093f2528da758f1e923f6f696`,
  `9a9c512299c8d556cfbf24938c5227e2b7d211c5ab55cf9883ca34e5b6036365`). ACadSharp 3.8.35 reads the same
  entity values from the DWG files.
- Section catalog, stored class table, version GUID, and the dates and strings of `AcDb:SummaryInfo`,
  `AcDb:AppInfo` and `AcDb:Template`: ACadSharp 3.8.35 (MIT). The DXF export is a separate save, so its
  `$VERSIONGUID` differs for the two 005SNN drawings and its class list is shorter (10, 17 and 16 classes).
  The dates agree with `$TDUCREATE` and, within a minute, `$TDUUPDATE`.

**Contents** (millimetre drawings, code page ANSI_1252):

- `basic-entities-ac1021.dwg`: layers `0`, `EB-VERO` (true colour #AD2943), `EB-ACI` (94) and `EB-NASCOSTO`
  (211); linetypes `Continuous`, `CENTER`, `DASHED` and `HIDDEN2`. Model space: 3 LINE, 2 CIRCLE, 2 ARC,
  2 LWPOLYLINE (one with tapered widths and an arc segment, one closed with constant width), TEXT
  `Entita base T1` and MTEXT `Entita base M1`.
- `floor-plan-ac1021.dwg`: layers `0`, `A-WALL`, `A-DIMS`, `A-VPORT` and `Defpoints`. Model space: a closed
  LWPOLYLINE, 3 LINE, CIRCLE, SOLID and 8 DIMENSION (3 linear, aligned, radius, diameter, angular, ordinate).
  Their anonymous blocks `*D0` to `*D7` hold the MTEXT `10000`, `6000`, `4000`, `3605,55`, `R1000`,
  `∅2000` (U+2205), `27\U+00B0` and `6000`. An ISO A3 layout has three viewports.
- `blocks-hatches-ac1021.dwg`: blocks `PLAIN` and `TAGGED` (ATTDEF `MARK`, prompt `Mark`, default `A1`).
  Model space: 3 INSERT (one scaled by 2 and turned 30°, one with ATTRIB `MARK` = `B7`), 5 LWPOLYLINE,
  2 HATCH (`ANSI31`, `SOLID`), a linear (60) and an aligned (67.082) DIMENSION, TEXT `BASIC TEXT 2004` and
  MTEXT `BASIC MTEXT`.

**Metadata:** title, subject, author, keywords, comments, revision number and hyperlink base are empty, there
are no custom properties, and the template description is empty with `$MEASUREMENT` 1.

| | `basic-entities` | `floor-plan` | `blocks-hatches` |
| --- | --- | --- | --- |
| Last saved by | `fixture___` | `fixture` | `fixture` |
| Created (UTC) | 2026-11-12 17:43:24 | 2026-11-20 06:31:19 | 2026-11-29 17:40:36 |
| Modified (UTC) | 2026-11-29 21:51:10 | 2026-11-25 20:11:12 | 2026-11-29 17:43:36 |
| AppInfo product and build | AutoCAD R.47.0.0(x64) | AutoCAD LT X.60.M.171(x64) | AutoCAD LT X.60.M.171(x64) |
| Stored classes | 10 | 19 | 18 |
| Fingerprint GUID | `{9D57E4BE-D8DF-784D-92D3-D0F7553C2EB5}` | `{AEEB0712-6C5E-2040-869E-DE74C28F177E}` | `{5DE9057D-6213-7B4C-93C2-BD538DF6D1A2}` |
| Version GUID | `{85C5ED5F-B20B-E043-BC9A-B36E433E808A}` | `{3CBCFA1B-3881-BC41-ACF8-0DA241E55A79}` | `{5C6CD26A-74D0-F74A-90E2-D3BE11F72C9A}` |

**Sections**, as data size in bytes / number of pages. `AcDb:AcDbObjects` uses pages of at most 63,488 bytes,
so it spans several. The page encoding is 1 (sequential) or 4 (interleaved).

| Section | Encoding | `basic-entities` | `floor-plan` | `blocks-hatches` |
| --- | --- | --- | --- | --- |
| `AcDb:XrefManifest` | 4 | absent | 342 / 1 | 342 / 1 |
| `AcDb:AppInfoHistory` | 1 | 1,582 / 1 | 1,522 / 1 | 1,522 / 1 |
| `AcDb:AppInfo` | 1 | 780 / 1 | 752 / 1 | 752 / 1 |
| `AcDb:Preview` | 1 | 38,319 / 1 | 183,471 / 1 | 186,031 / 1 |
| `AcDb:SummaryInfo` | 1 | 86 / 1 | 80 / 1 | 80 / 1 |
| `AcDb:RevHistory` | 4 | 16 / 1 | 16 / 1 | 16 / 1 |
| `AcDb:AcDbObjects` | 4 | 192,041 / 3 | 226,061 / 4 | 221,630 / 4 |
| `AcDb:ObjFreeSpace` | 4 | 53 / 1 | 53 / 1 | 53 / 1 |
| `AcDb:Template` | 4 | 6 / 1 | 6 / 1 | 6 / 1 |
| `AcDb:Handles` | 4 | 725 / 1 | 1,058 / 1 | 832 / 1 |
| `AcDb:Classes` | 4 | 1,136 / 1 | 2,256 / 1 | 1,967 / 1 |
| `AcDb:AuxHeader` | 4 | 123 / 1 | 123 / 1 | 123 / 1 |
| `AcDb:Header` | 4 | 832 / 1 | 825 / 1 | 808 / 1 |

**Not covered:** non-empty summary strings or custom properties, and text outside ASCII other than U+2205
(no Cyrillic or CJK, no non-ASCII layer or block names).

`Ac1021FixtureTests` holds these values; `Ac1021EndToEndTests` runs the exports and damages copies of the drawings.
