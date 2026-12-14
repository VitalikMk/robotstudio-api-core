# Controller provisioning boundary

Automated From Layout creation is not implemented. Inspection of the installed
RobotStudio 2026.3 SDK and ABB's published API reference did not establish a
supported public operation that creates a controller system from a selected
RobotWare package and a station robot. This is a capability gap, not an assertion
that ABB can never offer such an interface.

The public [VirtualController API](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.VirtualController.html)
has a constructor taking an **existing system directory**, read-only
`SystemState` and `MappingState`, and `StartAsync` overloads that can accept
mechanisms to map. These do not create a RobotWare system from layout. The
[SDK assembly list](https://developercenter.robotstudio.com/api/robotstudio/articles/Introduction/Installation.html)
identifies the documented RobotStudio SDK surface. CLR-public symbols in
internal RobotStudio namespaces or installed `SystemBuilder` and
`InstallationEditorSDK` binaries are insufficient evidence of a supported
external provisioning interface. No dependency on these binaries, reflection
invocation, internal service or wizard automation is added to the API.

## Discovery before planning a build

`GET /api/status` exposes `controllerProvisioningVersion: 0` and
`controllerProvisioningState: "UnavailableNoSupportedSystemCreation"`, including
when no station is open. Version 0 means this API cannot create an independent
controller system. The state describes this implementation's capability gap,
not an ABB-wide impossibility or a missing RobotWare package. An older add-in
that omits these fields has unknown provisioning capability; clients must not
interpret absence as support. Neither installing RobotWare nor opening a station
changes this capability. There is no controller-creation POST route. The separate
registration operation below references a prepared system. The station builder
does not create, copy, register or start VC systems. Clients must stop a plan
requiring independent provisioning before any
build POST, retaining that unmet prerequisite for the caller.

`GET /api/library/robotware` lists installed package candidates, not compatibility
or controller creation. `GET /api/controllers` reports existing station controller
identity, mapping state and unit object IDs; `/api/controllers/state` separately
observes RAPID/motors. See the [inventory contract](tools-and-controller-state.md#get-apicontrollers).
Controller and robot presence alone do not prove a valid mapping or stopped RAPID.

A future prepared-system workflow must identify a trusted, already-created system
by its system GUID and directory before registration. A station `controllerId`
identifies the station wrapper; it is not that system GUID. Distinct station files
or wrapper IDs do not establish independent controller systems. Matching nonempty
system GUIDs or matching directory paths indicate shared identity/references and
must be investigated before any clone or startup. Different values alone also do
not prove independence: system dependencies, copying semantics and final native
identity still need verification. No directory-copy workaround is implemented.

## GET /api/controllers/prepared/{sourceDirectory}

Filesystem-only preflight for one explicitly named prepared RW6 input. It is
available without an active station and uses the same bounded descriptor/layout
validator as registration. It does not enumerate systems, call an ABB SDK method,
create directories, register a wrapper or start a controller. Status exposes
`preparedControllerInspectionVersion: 2`; absence means unknown support.
The original route selects `sourceLocation: "api-core"` only, with no fallback.
`GET /api/controllers/prepared/robotstudio/{sourceDirectory}` explicitly selects
the second root described below and requires inspection capability 2.

The source name and input root follow the registration rules below. A successful
response contains `sourceLocation`, `sourceDirectory`, `name`, `expectedSystemId`,
`declaredRobotWareVersion`, `expectedDescriptorSha256`,
`identityVerification: "DescriptorOnly"`, and false flags `independenceVerified`,
`bootabilityVerified`, `robotCompatibilityVerified`, `systemCreated` and
`startupRequested`. The GUID and uppercase SHA-256 are read from the same open
descriptor; no raw XML, license or controller program is returned. The descriptor
handle is released before returning. GET cannot reserve a system or establish
exclusive use. Registration reopens the input and verifies the retained GUID/hash;
changes between inspection and POST can therefore reject the original intent.

Authentication/host/origin policy is unchanged. For a valid source name, missing,
inaccessible, linked, malformed or unsupported input returns 409 with a generic
prepared-input error. Invalid source route names return 404; non-GET methods on a
valid inspection route return 405. A 200 response is descriptor/layout validation,
not native acceptance or evidence of an independent, bootable system.

```powershell
Import-Module ./scripts/RobotStudioApi.psm1
$preparedSystem = Get-RsApiResource -Route '/api/controllers/prepared/robotstudio/ApiCoreIRB120-example'
# After checking dedicated/unused input and the intended station, copy only
# sourceLocation, sourceDirectory, expectedSystemId and expectedDescriptorSha256 into the retained
# add-existing intent alongside the exact stationId and expectedStationFile.
```

Offline checks exercise shared inspection/registration validation, route policy,
hash changes between calls and handle release. Scoped independent native HTTP
acceptance on `2328293` passed for the dedicated Documents fixture below, including
one real Cloud Files ancestor and the three documented negative GET cases.
Other reparse tags and hydration rejection remain unvalidated. Registration has
the separate limited acceptance described below.

## Preparing a native input

For the initial independent fixture, the December 14 filesystem review found
`ABB.RobotWare-6.16.3007` (manifest display version `6.16.03`) and
`ABB.RobotWare-8.2.1` in the user's ABB distribution packages. The selected initial
scenario is a single **IRB 120, 3 kg / 0.58 m, IRC5, RobotWare 6.16.3007** with no
external axes. The installed `ABB.RobotStudio.Models.IRB120-1.1` package contains
`IRB120_3_58_G_01.rslib`; its `ControllerTemplates.xml` declares the IRB120 model
and RobotWare feature `abb.robotics.robotware.robots.irb120.3-0_58` in the group
with `maxVer="7.0"`. This is selection evidence, not boot/mapping acceptance.
Recheck installed versions when preparing the fixture. RW8 is outside the current
registration contract and is not substituted merely because it is newer.

A separately authorized tester must create a **new virtual RW6 system** using
ABB Installation Manager 6, beneath the explicitly selected supported root with
a fresh name such as `ApiCoreIRB120-<random suffix>`. The `robotstudio` location
accepts the default Documents root observed in the native report without moving
the system or changing Installation Manager global preferences.
Do not copy an old directory/backup, reuse a historical controller, edit system
XML by hand or prepare a physical controller. Preparation and its authorization
must be recorded separately from API registration. If the supported preparation
workflow requires starting a VC, stop before that step until its startup/stop
scenario is agreed. No VC startup, mapping or native preparation was performed
by the source-development session.

After preparation, record creation provenance and confirmation that the input is
dedicated and unused, then run the GET preflight before creating a test station.
Inspect the returned GUID/version/hash and retain them in the exact registration
intent. The existing registration acceptance still checks a wrapper reference
only; creating the input with Installation Manager is not automated provisioning
by API Core. Full point-3 completion still requires supported system creation,
an agreed startup/mapping scenario, and independent native verification.

## POST /api/controllers/add-existing

Experimental implementation with **scoped positive native registration acceptance**.
Registers one
station wrapper referencing a trusted existing RobotWare 6 system, using public
`VirtualController(systemPath)` and `station.VirtualControllers.Add(...)`.
Status exposes `controllerRegistrationVersion: 2` and
`controllerRegistrationState: "ExistingRw6ReferencePendingNativeAcceptance"`.
Provisioning version stays 0; missing registration fields are not support.
The static pending-acceptance state remains conservative: the single positive
fixture below does not accept all guards, replay, startup or persistence.
No system creation/copy, startup, mechanism mapping, PC SDK connection, data sync
or station save is performed. Builder integration is not included.

The original fields are required (identity/hash placeholders are synthetic).
Optional `sourceLocation` defaults to `"api-core"` when omitted; null is invalid:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","sourceDirectory":"FixtureA","expectedSystemId":"11111111-2222-3333-4444-555555555555","expectedDescriptorSha256":"<64 hexadecimal characters>"}
```

Exactly two source locations are supported:

| `sourceLocation` | Existing input root | Source-name restriction |
| --- | --- | --- |
| `api-core` (default) | `%LOCALAPPDATA%\RobotStudioApiCore\ControllerSystems` | Original name rules below |
| `robotstudio` | `<Documents>\RobotStudio\Virtual Controllers` | Original rules plus exact case-sensitive `ApiCore` prefix |

`<Documents>` is the current user's Windows MyDocuments known folder, including
local OneDrive redirection; it is not guessed from a username or OneDrive env var.
The `robotstudio` option requires registration capability 2. Arbitrary paths,
custom Installation Manager preferences and network known folders are unsupported.
Roots are never searched or automatically substituted. The additional name prefix
limits selection in the shared Documents root; it does not prove API ownership.
The API never populates either root. The caller must provide an independently
prepared, unused system; filesystem inspection cannot establish whether another
process uses it. Directory copying is not a supported preparation procedure.
Do not move, copy or repurpose historical tester systems as inputs.

`sourceDirectory` is 1–64 ASCII letters/digits/underscore/hyphen, starting with a
letter; paths, traversal, device names and protected `ST_Palletizing_80*` names
are rejected. `expectedSystemId` is a nonzero GUID; the 64 case-insensitive hex
hash pins exact `RW6system.xml` bytes. Station/file limits are 128/1024 characters;
file must be a nonempty string. Unknown/duplicate fields, nulls and start/mapping
options are rejected; normal 1–4096 byte JSON/media-type limits apply.

At execution, the directory, `RW6system.xml`, `system.xml`, `HOME` and `SYSPAR`
must exist, without links/junctions in their inspected paths. The `api-core`
location continues to reject all reparse points. Only the `robotstudio` location
allows the exact Windows Cloud Files tag family (`IO_REPARSE_TAG_CLOUD` through
`CLOUD_F`, mask `0xFFFF0FFF`). Symlinks, mount points and unknown tags remain
rejected. Win32 metadata is read using FindFirstFileW without reading reparse
payloads; files reporting Offline, RecallOnOpen or RecallOnDataAccess are rejected
before descriptor content reads. No hydration, pinning or sync control is requested.
These are bounded observations, not protection against the input owner, cloud
sync or concurrent external replacement. See Microsoft's [reparse tag specification](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-fscc/c8e77b37-3909-4fe6-a4ea-2b9d423b1ee4).

The descriptor is
at most 1 MiB, parsed with DTD/external resolution disabled, and kept open without
write/delete sharing through registration. It must have an unnamespaced `system`
root with matching `id`, a nonempty name up to 64 characters without controls or
the protected prefix, and exactly one `applications/application` named
`RobotWare` with a parseable major-6 version. This observed RW6 format is a narrow
input contract, not certification of bootability, robot compatibility, options,
dependencies or licensing. RW7/8 and other formats are unsupported. License-key
files and controller configuration/program contents are not read or returned.
The entire directory is not hashed/locked; this user-managed input root is not a
sandbox against its owner or concurrent external changes.

Registration requires exactly one open project: the clean writable active saved
station matching identity and expected file, scoped to existing API TestStations
policy. It must contain no VC or transient graphics, with inactive simulator and
time=0. Existing static Part attachments are allowed and untouched. Conflicting
preconditions or missing/mismatched inputs fail before wrapper construction.

Use [protocol-2 jobs](jobs.md), retaining exact JSON/header UUID N before POST.
Admission returns 202. A done result contains `stationId`, `controllerId`, `name`,
raw `systemId`/`systemPath`, `systemState`, `mappingState`, `declaredSystemId`,
`declaredRobotWareVersion`, `descriptorSha256`, `sourceLocation`, `identityVerification: "DescriptorOnly"`,
`registered:true`, `systemCreated:false`, `startupRequested:false`,
`mappingRequested:false`, `saved:false`, `stationDirty`. The descriptor GUID is
separate from the SDK identity: an unstarted wrapper can have null/empty systemId,
no tasks and no mechanical units. Registration verifies empty collections and
unchanged constructor state/mapping/path, not controller execution/motor state.
Wrapper attributes record `RobotStudioApiCore.PreparedControllerSchema` (string
`1`), `RobotStudioApiCore.PreparedSystemId` and
`RobotStudioApiCore.PreparedDescriptorSha256`. These are unsaved station metadata,
not evidence of persistence or ownership of the external system.

Construction/registration have separate durable checkpoints. Any failure after
construction is uncertain; partial state is preserved without Undo/remove/stop
cleanup (SDK removal can stop a controller). Inspect the same job/state and
inventory, never retry with a new ID. Successful same-ID replay returns the
retained job without re-reading files or registering again, even if input changes.
The new field participates in the existing exact route/body fingerprint. Never
edit an old retained intent to change its location or add an explicit default;
omitted and explicit defaults are different request bytes. Old payloads and the
original GET route retain their `api-core` meaning. Version-1 registration and
inspection reject/omit the new selection; clients must gate it on capability 2
and tolerate the additive `sourceLocation` response field when using version 2.

The station is left unsaved. Existing save/copy routes still require verified
controller execution state and can reject this unstarted wrapper. Do not weaken
those guards, auto-start to satisfy them or reopen a station with this reference
without a separately agreed startup/stop scenario. Startup, native identity,
mapping, persistence/reopen and independent-system verification are later stages.

## Investigation scope

The December 11 source-only review reconfirmed the documented constructor and
startup boundary against the public reference and installed RobotStudio 2026.3
SDK. The installation also contains `RobInstallManagerAPI.dll` and Installation
Manager Python services. These are implementation artifacts, not established
external provisioning contracts. They were not invoked or added as dependencies.
No controller system was created, copied, registered or started during this work.
Earlier station-builder acceptance does not cover these status/inventory fields.

December 12 metadata/IL review of installed `26.3.11844.1` found that the public
constructor stores the directory and both identity getters read fields. Add
invokes the host registration service; the inspected chain creates bookkeeping
and simulation-helper subscriptions without calling StartAsync. Private methods
were not invoked. Host event subscribers and actual native behavior still need
acceptance; static analysis alone does not prove registration has no side effects.

## Native acceptance scope

The December 11 independent report for `7a7a54e` passed the empty-host branch:
the loaded development DLL version/hash were verified, status exposed the exact
provisioning version/state above, and two controller-inventory GETs returned 409
with `No active station`. Projects stayed empty, station identity/file/dirty
stayed null and simulation stayed Init/time=0. No POST or controller operation
was issued. The previous saved builder station retained its file hash across
the tester's single deployment restart. This is historical reported evidence,
not an observation of the current host.

In that run, an active controller-free station on `7a7a54e` was NOT RUN; that baseline was
observed only on the previous `2915b38` DLL. Nonempty `systemId`/`systemPath`, their
agreement with controller identity, preservation of existing inventory fields
and native getter side effects remain NOT RUN. The empty-host success does not
exercise either getter or establish their read-only behavior on an existing VC.
Provisioning, independent systems, RobotWare compatibility, VC registration,
startup/mapping and simulation remain unvalidated. The full report and preserved
evidence are outside the repository in `test_core_api`, starting with
`report-controller-discovery-independent-2026-12-11-7a7a54e.md`.

The December 12 report for `96d6e93` also passed only empty-host GET checks:
development DLL version/hash, registration version/state, provisioning version 0,
controller-inventory HTTP 409, empty projects and Init/time=0 were confirmed.
The tester performed one deployment and one host-only launch after finding the
host already absent; no host close/restart was performed. Preservation evidence
covered the saved builder/static-attachment station file hashes, not unobservable
prior unsaved editor buffers.

In that December 12 run, positive registration was **BLOCKED / NOT RUN**. The input root
`%LOCALAPPDATA%\RobotStudioApiCore\ControllerSystems` was absent and no dedicated,
independently prepared unused RW6 system was supplied. There were zero POSTs,
no new station, intent, job or wrapper, and no constructor/Add/replay execution.
No product failures were found in the exercised branch; this does not accept
registration, establish SDK side effects or authorize system preparation/startup.
The missing prepared input and its dedicated/unused basis were subsequently
supplied by the December 14 preparation below; positive registration is still
NOT RUN. Repeating empty-host checks cannot replace it. The preserved earlier report
is `test_core_api/report-prepared-controller-independent-2026-12-12-96d6e93.md`,
outside the repository.

### Documents input and GET acceptance on December 14

Independent report `report-controller-input-documents-independent-2026-12-14-2328293.md`
passed the approved preparation and GET-only scenario on one installation. The
same reserved draft was created once from scratch through Installation Manager 6
using installed RW6 6.16.3007 and standard IRB120, with no external axes, copied
system, backup or global preference change. Input identity is descriptor-only:

| Field | Reported value |
| --- | --- |
| sourceLocation | `robotstudio` |
| sourceDirectory/name | `ApiCoreIRB120-8ba741a3` |
| Descriptor GUID | `740e73d3-d5d4-4de8-b131-b0afc004e484` |
| Declared RobotWare version | `6.16.3007` |
| RW6system.xml SHA-256 | `7A51FDA57A206E91B042E69FE97271D7212B179CB238CCA211090087DBCA3798` |

The loaded development DLL matched `2328293018ac8465f1d1b0373e0c0c188c895892`,
file SHA-256 `C94DABE9166C7B8F1FE038C30070354FA16705429132B3DCC9D07E4F82213786`.
Two positive GETs agreed with the independent bounded descriptor reader. The
original API-root route returned 409 without fallback; one absent Documents name
returned 409 without directory creation; an ineligible historical name returned
404. The Documents ancestor's actual Cloud Files tag was `0x9000601A`; required
files were local without offline/recall flags. No pin/hydrate/sync was requested.

Projects remained empty, station identity/file/dirty null and simulator Init/time=0
across the GET checks. POST=0; no wrapper, station or new mutation job was created.
Input identity/hash/layout and protected saved station hashes were preserved.
The dedicated/unused basis is the observed fresh creation and absence of tester
registration/startup, not a guarantee of external exclusive use or independence.
Constructor/Add, native controller identity, startup/mapping, bootability,
persistence/reopen, other Cloud Files tags and native rejection branches remain
NOT RUN. Neither this fixture nor the GET response establishes provisioning.

The tester reported Manager and host closed, actual original AutoLoad=true
restored, the full original Options hash matched and restorationPending=false;
no post-restoration launch occurred. These are historical final observations.
Reports and evidence remain outside the repository. Recheck the retained input
before use; do not recreate or copy it merely to continue registration acceptance.

### Registration attempt stopped before Add

The December 14 report `report-prepared-registration-independent-2026-12-14-2328293.md`
did not exercise registration. One create-test POST, ID
`0e97c30c45d14de7b14baf0c7a85e2cc`, completed done/verified/nonuncertain with a
saved clean empty station. Its first subsequent GET job/state observed dirty=true
on the same station/file, with the original saved hash unchanged. The cause was
not isolated; neither a particular getter nor a deferred host event is proven.
No registration ID/intent, second POST or wrapper was created. Original job
completion evidence remained unchanged; later dirty state is not a reason to
replay creation or rewrite that record.

The report left the own controller-free station
`{7521d82d-93be-44f2-9330-2895ec0d8bfe}` open and dirty, Ready/time=0, root objects=0.
Its original saved-file hash was
`C4183257F6647CA34B3E0989AD0C38B07762232F94CE972B96B83A773317CC65`.
The retained RW6 input stayed unchanged. Temporary legacy AutoLoad=false remained
in effect with original=true and restorationPending=true; the full settings file
also changed after launch, so restoration must preserve current unrelated bytes.
These are historical observations requiring fresh checks before any lifecycle.

Source reconciliation now avoids GetAllObjects when there are no recorded object
IDs. The continuation below passed the bounded clean-read sequence on a reopened
checkpoint, not a cold-create/root-cause check. The original dirty model was
preserved through one guarded Save As before updating the DLL; the original
empty file and create job were retained. Registration still requires a clean
station and the pinned input. Do not waive that guard, reset dirty or discard
changes to work around a failed prerequisite.

### Scoped positive registration acceptance on December 14

Independent report `report-registration-resume-independent-2026-12-14-7e0206b.md`
passed one preserving Save As and the first registration of the retained input,
with two new POSTs and no replay/retry. Loaded development DLL version matched
`7e0206b026751c21b46631f6d8292d06bee169d8`, file SHA-256
`F9C6A8C34A91EF2A1716BCE906E9299428D86B1FCB76AC7F0B3D8F4B70D21B89`.

Save As job `19eed958f18148fe9bf6c1606c1b5ffa` preserved the previous unsaved model
in a new `API_Core_Test_RegistrationDirtyCheckpoint.rsstn` under its request
directory. The same station ID survived ordinary controller-free CLI reopening.
The saved checkpoint SHA-256 was
`05D5956C5F3AB22FE03D702E6617AC0E0781EADEBBBEC3DBB96E72DA0167C931`;
the original saved create file retained its earlier hash. On the updated DLL,
GET original job, job/state, projects, objects and controllers each left the
reopened station clean, with status checked immediately after each. No unexpected
dirty interval was observed. This does not establish the original dirty cause,
accept cold creation, or validate every getter branch.

Registration job `972ae6bd21cd48b9a11a6f9c4760dafc` then completed
done/verified/nonuncertain with the checkpoint as expectedStationFile and the
pinned Documents input above. It created exactly one wrapper
`{9d1c638d-8fd1-4191-a219-6b3ac9ce3046}` in station
`{7521d82d-93be-44f2-9330-2895ec0d8bfe}`. Two independent controller GETs agreed:
raw systemId=null, systemState=Stopped, mappingState=Unmapped, mechanicalUnits=[].
The returned declared GUID/version/hash and path matched the pinned descriptor.
The SDK postcheck verified empty tasks; independent HTTP inventory does not expose
task count, and no separate PC SDK task measurement was made. Raw Stopped does not
mean confirmed RAPID Stopped/MotorsOff. A GET-only Receive returned the unchanged
successful job; successful HTTP replay and negative registration guards were NOT RUN.

The expected dirty=true followed registration. No system creation/startup/mapping
was requested. Input descriptor/layout and both saved station files stayed
unchanged. The checkpoint remains the controller-free PRE-registration file;
the wrapper is UNSAVED and exists only in the live model. It must not be expected
to survive a close/reopen or be recreated by replaying the successful job. The
input is now referenced by this wrapper and must not be treated as unused for a
second scene. No restart, removal or save follows automatically from this report.

Reported final state: one writable project, one unsaved wrapper, root geometry/
transients=0, Ready/time=0, host open, legacy AutoLoad=false with actual original
value=true and restorationPending=true. Settings were not written in this
continuation; unrelated bytes changed across host phases. Preserve the current
model and restore only the original property in current bytes during a safe
closed-host lifecycle. Current save guards can reject the unstarted wrapper;
do not bypass them or start a VC merely to save. All observations are historical
and require fresh checks. Bootability, populated native SystemId, mapping,
independence, persisted wrapper/reopen and automated provisioning remain NOT RUN.

## Implementation prerequisites

The December 14 final `5bfc3ba` report stopped at **BLOCKED_OUTPUT_PATH** before
adding products or Apply: Installation Manager bound the single preserved draft
`ApiCoreIRB120-8ba741a3` to its Documents root, not ControllerSystems. No input,
deployment or native prepared GET acceptance resulted; POST=0 and settings stayed
unchanged. The report left Manager on Products and an empty host on the earlier
`e370c3f` DLL; that is historical evidence, not current process ownership/state.
The version-2 source-location extension addressed this observed root mismatch;
the subsequent report above accepted the scoped preparation/GET scenario and
completed that same draft. The blocked run remains separate historical evidence,
not an uncertain API mutation to retry.
Evidence: `test_core_api/report-controller-input-independent-2026-12-14-5bfc3ba-final.md`.

A future creation implementation needs ABB's supported provisioning interface
and RobotWare-family/version constraints first. Its contract must distinguish
system creation, controller startup and mechanism mapping; bound readiness waits;
expose partial results and uncertain outcomes; verify the selected robot/task
mapping; and require an agreed startup/stop scenario. A visible From Layout
wizard does not meet those requirements. Station copying also does not provision
or duplicate the controller systems referenced by the station.
