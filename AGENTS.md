# AGENTS.md — DwgIO

Read [CONTRIBUTING.md](CONTRIBUTING.md), [README.md](README.md) and the relevant project documentation first. These instructions supplement them; keep changes focused and follow existing code conventions.

## Project boundaries

- `src/DwgIO`: the managed DWG reader, native model and decoded drawing JSON. Do not introduce vendor SDKs or platform-specific dependencies. Collect reader diagnostics in `DwgDocument.Diagnostics`; the library does not write to the console.
- `src/DwgIO.Scene.Adapter`: conversion to IOScene using the public DwgIO API. Preserve handles as source IDs and convert coordinates to metres according to the selected drawing unit.
- `src/DwgIO.Scene`: existing scene API and compatibility exporters (OBJ, GLB, SVG and 3D HTML). `src/DwgIO.Cli` owns command-line behavior, including the 2D HTML viewer; writers own output replacement and export diagnostics.
- `tests/DwgIO.Tests`: regression tests. Update the README or relevant docs when supported functionality or limitations change.

## Build and validation

Use the SDK selected in `global.json` and install both .NET 8 and .NET 10 runtimes. From the repository root:

```sh
dotnet restore DwgIO.slnx
dotnet build DwgIO.slnx -c Release --no-restore
dotnet test DwgIO.slnx -c Release --no-build
```

Run focused tests during development; validate behavior changes for both target frameworks (the solution test command runs both). Keep warnings as errors; preserve nullability, formatting and XML documentation on public APIs. CI covers Windows, Linux and macOS. For changes affecting native/scene boundaries, also run the native-core compile checks in a separate artifact directory:

```sh
dotnet build src/DwgIO/DwgIO.csproj -c Release -p:BuildNativeCoreOnly=true --artifacts-path ./artifacts/native-core-check
dotnet build src/DwgIO.Scene.Adapter/DwgIO.Scene.Adapter.csproj -c Release -p:BuildNativeCoreOnly=true --artifacts-path ./artifacts/native-core-check
dotnet build src/DwgIO.Scene/DwgIO.Scene.csproj -c Release -p:BuildNativeCoreOnly=true --artifacts-path ./artifacts/native-core-check
```

For parsing or export changes, keep before/after outputs for the same input drawings outside the repo. Compare JSON and `dwgio inspect`, and affected geometry/export formats; explain intended differences. Test observable geometry, units, identity and warnings, not just success or nonempty output. Do not start from unsupported or unexplained assumptions.

## Clean-room development and fixtures

Write original code grounded in observed DWG data and documented format facts. Do not copy code/text from other implementations or use vendor code, SDK internals, headers, binaries or leaked/decompiled source. Use synthetic test inputs, or committed fixtures in `test-files/public` that satisfy its origin and license rules. Keep private drawings out of version control; `DWGIO_TEST_FILES` (or local `test_files`) enables optional tests. See [fixture policy](docs/test-fixtures.md). Do not disclose private filenames, paths, sizes, attributes, customer details or personal data.

## Pull requests

Add regression tests for behavior changes and note commands, results, skipped checks, and before/after comparisons in the PR. Use small, reviewable diffs and imperative commit messages. Do not merge, tag or publish a release without maintainer authorization.
