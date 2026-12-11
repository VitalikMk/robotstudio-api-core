# Component catalog and anchor-based placement

The catalog is a local JSON file with reusable equipment definitions. It stores
geometry parameters, a description of the geometry origin, named local poses
(`anchors`), dimension provenance, and dependencies. The builder uses the catalog
for `version: 2` specifications; existing version 1 specifications and plans
continue to work.

Version-2 source specifications may also include top-level `attachments` between
expanded Part instance keys. The builder preserves final anchor-derived World
poses and then creates keepWorld links; anchors themselves remain one-time placement
references. See [static attachment specification and verification](station-builder.md#static-part-attachments).
The optional field is retained in the source/catalog build plan. Specifications
without it keep the same canonical expansion and retained request bodies.

An agent or user first selects a component from the catalog, then assigns its
instance a name and pose. Categories and tags help find suitable entries. The
script does not automatically select equipment from a phrase such as "a table in
front of the robot" or supply unspecified dimensions.

## Browse components

In PowerShell 7, from the repository root:

```powershell
Import-Module ./scripts/StationBuilder.psm1 -Force
$catalog = Get-RsComponentCatalog -Path ./docs/examples/components.json
$catalog.components

# Filter tables, or select one component by its exact ID.
Get-RsComponentCatalog -Path ./docs/examples/components.json -Category table -Tag placeholder
Get-RsComponentCatalog -Path ./docs/examples/components.json -Id product-block
```

These commands do not call RobotStudio or create a station. The response includes
the catalog SHA-256, metre/radian units, and selected entries with `geometry`,
`anchors`, `provenance`, and computed `dependencies.robotModels`/`dependencies.cadSources`.
Without filters, all entries are returned, up to 128, in file order. Filters and
IDs are case-sensitive. An unknown `Id` raises an error; other filters may return
an empty list.

## Prepare and execute a build

The supplied example uses a library IRB120, a rectangular table placeholder, and
a block on its top surface:

```powershell
./scripts/Build-Station.ps1 `
  -SpecificationPath ./docs/examples/catalog-station.json `
  -CatalogPath ./docs/examples/components.json `
  -RunDirectory D:/tuke_work/RoboStud/test_core_api/catalog-build-unique `
  -PrepareOnly
```

`RunDirectory` must be new and outside the repository. Preparation validates the
format, references, and coordinates without HTTP. Version 2 `build.json` retains
the exact source JSON, a full catalog snapshot, their SHA-256 hashes, the expanded
version 1 specification, and fixed step IDs. This records the dimensions and data
used for the build. The catalog is not read from disk again after preparation.

Only the plan directory is needed to execute a prepared plan:

```powershell
./scripts/Build-Station.ps1 `
  -RunDirectory D:/tuke_work/RoboStud/test_core_api/catalog-build-unique
```

Omit `-PrepareOnly` from the first command to prepare and execute in one invocation.
Before `mode:new`, there must be no open projects, a running protocol 2 API, and
the selected robot model installed. An isolated empty API test station can use
`existing-empty` with its exact ID and path. The builder does not close existing
work. Full requirements and recovery behavior are in the
[builder contract](station-builder.md).

Use explicit `-TokenPath` and `-CadDirectory` values for the actual host locations
if the sandbox redirects LOCALAPPDATA. The component catalog does not change
server-side import paths. Selected models and SAT files/hashes are checked before
the first POST. Resources for unused catalog entries do not need to be installed.

To resume after an interruption, reuse the same `RunDirectory` without
`SpecificationPath`/`CatalogPath`. Completed attempts are read by their original
IDs; an uncertain outcome stops the build. External specification and catalog
files may be absent: resuming requires the retained plan, journal, and resources
still needed by the selected build. Editing the catalog snapshot inconsistently
with the expanded plan causes rejection before any API write. SHA detects
accidental changes; it is not a signature protecting against the local file owner.

## Catalog format

Strict JSON, up to 256 KiB. Required fields: `version:1`,
`units:{translation:"m",angles:"rad"}`, and `components` (1–128 entries).
Unknown or duplicate fields, including case variants, are rejected.

Each entry contains:

- `id`: 1–64 characters, starting with a lowercase ASCII letter, followed by
  letters, digits, `.`, `_`, or `-`. IDs must be unique within the catalog.
- `description`, `origin`: nonempty text, up to 1024 characters each. `origin`
  describes the actual geometry origin; the catalog does not move or center CAD.
- `category`: `robot`, `table`, `fixture`, `tool`, `product`, or `other`.
- `tags`: up to 16 unique strings, 1–48 characters matching `[a-z][a-z0-9_-]*`.
- `geometry`: `kind` and the fields for an existing `box`, `cylinder`, `sphere`,
  `cad`, or `robot` type. Primitive dimensions follow the [contract](primitives.md).
  CAD requires `sourceFile`, `sha256`, `scaleFactor`, and `expectedLocalBounds`
  under the [SAT contract](cad-import.md). Robots require an exact `model` from
  the API. Instance fields `key`, `name`, `pose`, and `expectedWorldBounds` are
  not allowed here.
- `anchors`: up to 32 local poses `{id,translation:[x,y,z],rotation:[x,y,z]}`.
  Anchor IDs are 1–48 characters matching `[a-z][a-z0-9_-]*`, unique within an
  entry. Values must be finite, with absolute value <=10000; coordinates are in
  metres and Euler ZYX angles in radians. For CAD, these values apply after SDK
  conversion and `scaleFactor`, as do expected local bounds. The builder does
  not scale anchors again.
- `provenance:{status,reference}`: `status` is `declared` or `measured`;
  `reference` is nonempty text, up to 1024 characters, identifying the source
  of the dimensions or measurements.

`measured` is the entry author's claim, supported by the specified reference.
Reading the catalog does not perform measurements or validate that claim. Builds
still check actual poses and bounds; these checks do not measure robot geometry.
Verified SAT assets and measurement references can be added without code changes.

The supplied examples have `declared` status and synthetic dimensions.
`worktable-solid` is a solid box, not an assembly with legs. A `tool` entry creates
only static geometry: the category does not add tooldata, a TCP, attachment, or
gripping behavior. ABB files, CAD files, and component code are neither embedded
in the catalog nor downloaded.

## Instances and placement anchors

Version 2 specifications retain the usual `name`, `units`, `station`, and
`objects` fields. Use `kind:component` instead of a full geometry definition:

```json
{"key":"table","kind":"component","componentId":"worktable-solid","name":"Table",
 "pose":{"reference":"world","translation":[0.35,-0.3,0],"rotation":[0,0,0]}}
```

`key`, `kind`, `componentId`, and `pose` are required. A Part requires `name`;
a robot must not specify `name`. Parts may specify `expectedWorldBounds`.
Dimensions, source, scale, and model cannot be overridden through an instance;
select a different catalog entry instead. A plan may mix components with ordinary
version 1 objects/frames. Object count, name, and single-robot limits still apply.

To place an object relative to an anchor on an earlier component:

```json
{"key":"product","kind":"component","componentId":"product-block","name":"Product",
 "pose":{"reference":"anchor","object":"table","anchor":"top",
         "translation":[-0.05,-0.025,0],"rotation":[0,0,0]}}
```

The pose locates the **new object's origin** relative to the selected anchor's
local axes. The calculation is: source object's World transform × its local
anchor × the specified pose. In this example, the table's top is `[0.4,0.3,0.75]`,
so the block origin in World is `[0.7,-0.025,0.75]`. Both object poses are retained
in the expanded specification.

`object` must be the key of an earlier catalog instance, and `anchor` must be an
exact anchor ID from that entry. Cycles, forward references, and unknown anchors
are rejected. Ordinary `world`/`frame` poses continue to work. Anchor poses are
computed during preparation and expanded to World; SDK GUID references and extra
Frames are unnecessary. Moving the source later does not move the placed part.
The script does not automatically align the new object's own `mount` anchor
with the selected anchor.

## Results and verification after reopening

`result.json` and the verification response also include `catalogSha256`.
The `key -> GUID` bindings and actual poses/bounds remain unchanged. The catalog
feature itself does not require rebuilding the DLL or restarting RobotStudio.
For selected `sphere`/`cylinder` objects, the updated builder requires a DLL with
`primitiveInspectionVersion:1` to check CAD type/volume/area instead of a percentage
AABB tolerance; see the [acceptance criteria](station-builder.md).
After the failed 01c6502 acceptance, inspection is temporarily disabled
(capability=0), so cylinder/sphere builds stop before POST. The catalog and
box/CAD/frame scenarios remain available.

After opening the saved rsstn through the normal host workflow:

```powershell
./scripts/Build-Station.ps1 `
  -RunDirectory D:/tuke_work/RoboStud/test_core_api/catalog-build-unique -VerifyOnly
```

Completed `VerifyOnly` runs do not need the external catalog, source specification,
or CAD. Verification uses the retained snapshot, GUIDs, and actual GET responses;
it sends no POST and does not look up old jobs. Manual reopening is recorded
separately, as before. Anchor placement alone creates no persistent relationship;
the optional attachments field explicitly adds keepWorld links. No VCs, programs,
synchronization, motion or collision checking are added. Live acceptance is
separate from offline tests.

## Independent acceptance on December 8, 2026

On `9372e67`, the main v2 example with an IRB120, box table, and block passed live
assembly, direct GET checks using bindings, a read-only repeat, and normal host
reopening/VerifyOnly. External catalog and specification copies were renamed
before execution; the retained snapshot was used. An additional ordinary
Frame/CAD/anchor scenario verified nonplanar positions, rotation matrices, and
bounds by independent calculation. An unused entry with a missing model was not
required. Selected invalid model/SHA values were rejected before POST. Poses,
dimensions, and the file hash persisted after reopening the main example; no
persistent relationships or extra Frames were introduced.

That acceptance used the older `da43cd2` DLL and did not check the new CAD primitive
properties. A separate v1 main build remained incomplete at SupportA: its AABB
inward deviation of 1.51922% of the radius exceeded the former 1% policy. The new
CAD criterion requires separate deployment and live verification. Catalog
acceptance does not establish that this still-unverified feature works.

On December 11, `2915b38` additionally passed an independent version-2 build using
four catalog box instances, an anchor-derived pose and two keepWorld attachments,
including read-only repeat/VerifyOnly and persistence after host CLI reopen.
See [builder attachment acceptance](station-builder.md#static-part-attachments)
for the exact scope, unrun cases and the unresolved AgX startup diagnostic.
