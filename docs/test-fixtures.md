# DWG test fixtures

Most tests build their input in the test itself (cipher, decompression, checksums, bit reading, version detection,
handle map, object stream and metadata parsing) and run everywhere. The fixture tests need real drawings and by
default use the committed [public drawings](https://github.com/IOExtend/DwgIO/blob/main/test-files/public/README.md),
so they run without any setup, in CI on Windows, Linux and macOS. They cover R2004, R2010, R2013 and R2018 with both
purpose-written drawings and drawings saved by AutoCAD LT (CC0). An AutoCAD-saved R2007 drawing is committed too, for
the class table and stored header that can be read from that release. Private fixtures still belong in the ignored test
folder or outside the repository.

## Committed fixtures

The build copies the committed drawings to a dedicated subfolder of the test output, so they are found even when
`--artifacts-path` places the assembly outside the checkout. A missing committed drawing fails the tests that need it;
it is never a skip.

The checks in `DwgFixtureTests`, and the similar ones for annotation text and stream input, run once per supported
release (AC1018, AC1024, AC1027, AC1032). The `autocad-basics-ac10xx.dwg` drawing of that release must be present and
have what the check looks at, such as a preview or a summary section.

## Private drawings

The same per-release checks also take drawings from these folders, in addition to the committed ones:

- the folder named by the environment variable `DWGIO_TEST_FILES` (ignored when the folder does not exist);
- a folder `test_files` in the repository root (or in any parent of the test binary folder).

Every `*.dwg` file directly in such a folder or in one level of subfolders is used, whatever its name, under the
release its header names. Drawings of an unsupported version (AC1012 to AC1015, AC1021) are ignored. A private drawing
may lack an optional section; one that cannot be read, or a file that is not a drawing, fails the test and is named.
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
