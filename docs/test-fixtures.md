# DWG test fixtures

Most tests build their input in the test itself (cipher, decompression, checksums, bit reading, version detection,
handle map, object stream and metadata parsing) and run everywhere. The fixture tests need real drawings and by
default use the committed [public drawings](https://github.com/IOExtend/DwgIO/blob/main/test-files/public/README.md),
so they run without any setup, in CI on Windows, Linux and macOS. They cover R2004, R2010, R2013 and R2018 with both
purpose-written drawings and drawings saved by AutoCAD LT (CC0), and R2007 with drawings saved by AutoCAD, most of
them in `test-files/public/ac1021`. R13 has a US Forest Service drawing (public domain), R14 a purpose-written one and
R2000 a drawing saved by AutoCAD LT (CC0). Private fixtures still belong in the ignored test folder or outside the
repository.

## Committed fixtures

The build copies the committed drawings to a dedicated subfolder of the test output, so they are found even when
`--artifacts-path` places the assembly outside the checkout. A missing committed drawing fails the tests that need it;
it is never a skip.

The checks in `DwgFixtureTests`, and the similar ones for annotation text and stream input, run once per supported
release (AC1018, AC1021, AC1024, AC1027, AC1032). The `autocad-basics-ac10xx.dwg` drawing of that release must be present and
have what the check looks at, such as a preview or a summary section.

Entity data of R13 and R14 (AC1012 and AC1014) is not decoded reliably yet. Both releases take the checks of
the section map, header section, checksums, classes, object inventory, preview and stream input. The committed
legacy drawings also have focused checks for LINE geometry (endpoints, thickness and extrusion in the native model),
TEXT placement and content, and common entity fields such as layer, colour, visibility and linetype scale;
R14 additionally checks the stored CIRCLE centre, radius, thickness and extrusion.
The general per-release entity suite remains excluded for R13 and R14. R2000 (AC1015) also takes the entity
checks. None of the three takes the metadata tests, because their drawings have no summary or application information
sections. Their required drawings are `usfs-bar-graph-ac1012.dwg`,
`inventory-ac1014.dwg` (plus `text-ac1014.dwg` for TEXT) and `floor-plan-ac1015.dwg`, whose contents
`LegacyFixtureTests` checks one by one; for R2000 that includes the header variables and tables, and
`R2000FixtureTests` checks the entities.

## Private drawings

The same per-release checks also take drawings from these folders, in addition to the committed ones:

- the folder named by the environment variable `DWGIO_TEST_FILES` (ignored when the folder does not exist);
- a folder `test_files` in the repository root (or in any parent of the test binary folder).

Every `*.dwg` file directly in such a folder or in one level of subfolders is used, whatever its name, under the
release its header names. Optional R13 and R14 drawings are checked by the applicable non-entity tests; the
general entity suite leaves them out, except the DXF round trip, which compares the exported file with what was decoded.
A private drawing may lack an optional section; one that cannot be read, or a file that is not a drawing, fails the test and is named.
Private drawings can only add failures: they do not stand in for a committed one.

The AC1018 primitives, symbol table, block-reference, curve, leader, dimension, hatch and polyline fixtures contain a
malformed `AcDb:AppInfo` string from the pinned writer. The producer smoke test checks the expected diagnostic for those fixtures.

The two R2007 tests can additionally read LibreDWG's `example_2007.dwg`, which is not committed: set
`DWGIO_AC1021_CLASS_FIXTURE` or `DWGIO_AC1021_HEADER_FIXTURE` to its path. Without them the tests still run on the
committed R2007 drawing.

No test uses a fixed absolute path.

## Running with drawings

```sh
DWGIO_TEST_FILES=<folder> dotnet test
```

In PowerShell: `$env:DWGIO_TEST_FILES = '<folder>'; dotnet test`.

To list the result of each fixture test:

```sh
dotnet test --filter "Category=Fixtures" --logger "console;verbosity=normal"
```

Do not commit private drawings or put their file names, object counts or other details into tests,
comments or documentation.
