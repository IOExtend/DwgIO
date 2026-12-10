# R2004 test drawing

| Drawing | DWG release | SHA-256 of the committed file |
| --- | --- | --- |
| `primitives-ac1018.dwg` | AC1018 (2004) | `76d5225a611dedc4058e0a1387747b8eaefb8e4ecfe7e09985604bfbe1506efd` |

**Origin and licence:** Created from scratch with the recipe in [`../public/README.md`](../public/README.md),
with `ACadVersion.AC1018` in the version loop, by [ACadSharp 3.8.35](https://www.nuget.org/packages/ACadSharp/3.8.35)
(MIT). Distributed under [DwgIO's MIT licence](../../LICENSE). No vendor or third-party drawing is included.

**Contents:** the same four model-space entities on layer `0` as the public primitives drawings.

**Why it is kept apart from `../public`:** ACadSharp 3.8.35 writes the R2004 `AcDb:AppInfo` section with a wrong
string length (31 for the 15-character `AppInfoDataList`), so the generic AppInfo smoke check, which runs over every
drawing in the fixture folders, cannot parse it. This folder is not one of the fixture roots; the drawing is copied
into the test output and read only by `PublicDrawing_DecodesAuthoredPrimitives`, which checks the version and the
decoded entities.

An earlier R2004 candidate from the same writer did not decode because DwgIO skipped the R2000–R2007 object size
(ODA 20.1) that follows the type code of every object record.
