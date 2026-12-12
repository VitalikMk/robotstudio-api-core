# Object inspection

`GET /api/objects/{id}` reads a ProjectObject in the active station by SDK GUID.
Use IDs from `GET /api/objects`, frames/targets lists or a saved external inventory.
No job ID or import receipt is needed, including after reopening the station.
The lookup uses Station.GetAllObjects: geometry leaves below Part (bodies/faces)
are not included. GUID D, N and braced forms (including URL-encoded braces) are accepted. Names
are not identifiers. The existing object-list response remains unchanged.

The 200 response contains `stationId`, `stationFile`, `objectId`, `name`, SDK
`type`, nullable `parentId`, `units:{translation:m,angles:rad,bounds:m}`, and
`timestampUtc`. Copies preserve IDs: check stationFile as well as stationId.

`pose.local` is `{reference:parent,translation,rotation}` and `pose.world` is the
same shape with `reference:world`. They are SDK Transform.Matrix/GlobalMatrix,
not inferred from an import receipt or name. Euler ZYX `[x,y,z]` is radians.
GraphicComponent, modelling Frame and RsTarget expose pose; other project object
types return `pose:null`. For RsTarget, the local pose is labeled `reference:workobject`:
its SDK reference frame differs from the structural parent (the task).

For Part, `hasGeometry` is the SDK CAD geometry flag. `bounds.local` and
`bounds.world` each return `{available:true,min,max,units:m,coordinateSystem}`
from GetBoundingBox(false/true). These are axis-aligned bounds, not solid validity,
clearance or reachability evidence. Invalid/empty SDK bounds or a query failure
give `{available:false,reason}` independently for each frame. Zero-size finite
bounds are returned as observed. Mesh-only parts can have hasGeometry=false.
Other object types return `hasGeometry:null,bounds:null`. Reading geometry never
loads a source CAD file, opens a station, writes a model or updates a job.

## CAD primitive properties

**Current status: disabled pending read-only validation.** Independent acceptance
of 01c6502 observed stationDirty false -> true during GET, and SupportA Volume
differed by 30.15 ppm from the analytic value. The exact getter/cause was not
isolated. The updated add-in advertises `primitiveInspectionVersion:0` and
`primitiveInspectionState:DisabledPendingReadOnlyValidation`; Part `primitive`
returns `{available:false,reason:DisabledPendingReadOnlyValidation}` without
reading Body count/type/volume/area/transform. Non-Part returns null. No dirty
flag is reset and no automatic save is issued. This mitigates the unaccepted
getter path; removal of the dirty observation still needs a controlled live check.

The following describes the suspended 01c6502 reader, not current availability:

The updated `GET /api/status` advertises `primitiveInspectionVersion:1`.
`GET /api/objects/{id}` additionally returns `primitive` for Part, null for other
types. This is independent of the existing `bounds` and `hasGeometry` fields.
It reads public `Body.PrimitiveType`, `Volume`, `SurfaceArea` and `Transform.Matrix`,
without generating geometry, calling body repair/check operations or changing
rendering quality.

For exactly one supported known Body, `primitive` is
`{available:true,bodyCount:1,bodyId,kind,volume,surfaceArea,pose,units}`.
`kind` is `box`, `cylinder` or `sphere`. `pose` is the body's pose relative to
the Part (`reference:part`, metres/Euler ZYX radians). Units explicitly identify
`volume:m3`, `surfaceArea:m2`, `translation:m`, `angles:rad`. Properties must be
finite and volume/area positive. No component mapping of SDK `PrimitiveSize` or
cause of graphical AABB approximation is inferred.

Otherwise `primitive.available:false` has a bounded reason:
`ExpectedSingleBody`, `UnknownOrUnsupportedPrimitive`, `InvalidPhysicalProperties`
or `PrimitivePropertiesUnavailable`, with bodyCount when observed. Imported or
modified CAD can have Unknown primitive type; an old saved station is not assumed
to preserve the primitive classification without a fresh read. Failures here do
not suppress the independently read bounds. The single-body restriction bounds
the work; this is not a mass-property aggregation route for arbitrary assemblies.

These are additive GET fields; strict response decoders need to allow/adopt them.
The [Body reference](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Body.html)
documents these properties and Unknown for imported/modified bodies. This reader
requires deployment of the new add-in; protocol-2 mutation contracts and request
bodies are unchanged. The [builder](station-builder.md) uses CAD type/volume/area
to check curved primitives separately from their observed graphical bounds.

Missing object in the active station gives 404; no active station gives 409.
Malformed IDs/routes give 404; a valid route with a non-GET method gives 405.
Auth/Host/Origin checks and the bounded serialized UI queue are unchanged.
No read is admitted as a persistent job. Reads may fail/queue behind native work;
manual edits and simulator motion can change the next snapshot.

## Part provenance and guarded deletion

**Scoped independent native acceptance passed for boxes after host CLI reopen**
on December 12; see the evidence and exclusions below. Status exposes
`partDeletionVersion:1`. Newly executed `/api/parts/box`, `/api/parts/primitive`
and `/api/parts/import-cad` creations write Part attributes within their existing
Undo step. Inputs, creation results and old job replay remain unchanged. Markers
are not added to historical Parts or adopted from the session registry. Tools,
grippers, frames, robots and manually created Parts are not marked by this feature.
The [SDK attribute contract](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.ProjectObject.html)
supports persistence on model objects. These markers survived native save/reopen
for primitive and legacy boxes in the accepted scenario; CAD-import markers remain
unvalidated.

`GET /api/objects/{id}` adds nullable `provenance`. A matching Part marker returns
`{version:1,creationRequestId,creationRoute}`; absent/unknown/malformed markers,
different stored station/object IDs and non-Parts return null. Read uses attributes,
not CAD Body getters or the session registry. Strict response decoders need to
allow the additive field. Provenance describes origin, not current shape/pose,
successful creation, deletion eligibility or exclusive ownership of copied IDs.

Marker keys are `RobotStudioApiCore.PartCreation.` followed by `Schema` (string
`1`), `StationId`, `ObjectId`, `RequestId` and `Route`. Station/object GUIDs must
match the current objects; the request ID must be lowercase UUID N and the route
one of the three creators above. Copying attributes to a different object does
not confer eligibility. Station copies can preserve both IDs and markers; verify
the exact current file. These user-editable attributes are not a security boundary
against the station owner. GET does not repair or backfill invalid metadata.

`POST /api/objects/delete` uses [protocol-2 jobs](jobs.md) and a new retained
header request ID distinct from the original creation ID. All body fields are
required:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","objectId":"<Part GUID>","creationRequestId":"<original creation job UUID N>"}
```

Station/file strings are nonempty, at most 128/1024 characters; file is not null.
objectId is a nonzero GUID; creationRequestId is exactly 32 lowercase hex
characters in UUID N form. Unknown/duplicate fields, nulls and cascade/force
options are rejected. Normal JSON/media-type/body-size/auth/queue rules apply.
Parse failures return 400 before admission; state/ownership conflicts become
failed jobs with outcomeUncertain=false when rejected before mutation.

Requires the same active nonloading writable unprotected station ID/file,
inactive simulator, time=0, no controllers or transient objects. The exact Part
must be permanent geometry at station root, nonlibrary, with matching provenance.
The original creation job must still exist, be done without uncertainty, match
the recorded creator route and identify this same station and Part in its result.
Missing, failed, uncertain or foreign creation evidence is rejected, including
after reopening or moving a station to another journal environment.

The Part must have no child model objects or incoming/outgoing attachments.
Explicitly detach its own links first. Unrelated API static Part attachments
are allowed within the existing 64-link forest contract. Foreign attachments,
SmartComponents, physics constraints and collision sets are rejected. There is
no chain deletion, orphan cleanup or geometry-definition deletion call.

One Undo step removes only the selected root component through public collection
Remove. Before completion, remaining model IDs/parents, transformable object poses, static
link identities/endpoints/offsets and linked Part poses must remain unchanged
(existing 1e-7 matrix tolerance). SDK/verification failure attempts rollback and
remains uncertain even if rollback appears successful. Inspect the same job/state
and actual inventory; never use a new ID to retry or clean up uncertain work.

Done result: `{stationId,stationFile,objectId,creationRequestId,operation:delete,
deleted:true,saved:false}`. Save separately. Missing objects fail new deletion
requests; successful same-ID replay returns the retained result without another
lookup/removal. Undo does not reset IDs or jobs. Original creation jobs, builder
plans/results, CAD input files and journals are not rewritten or deleted. A saved
builder result can consequently fail VerifyOnly after intentional removal; no
automatic recreation/reconciliation is introduced. Existing `/api/parts/move`
and `/api/parts/delete` keep their session-only contracts.

### Native evidence: December 12, e370c3f

The initial independent run stopped before any deletion request. It observed matching
provenance on two primitive boxes and one legacy box, then saved and reopened the
new controller-free station through ordinary host CLI startup. Station/object IDs,
creator IDs/routes, parents, poses, bounds, the unrelated B-to-C static link and
the saved file hash persisted; the GET sequence remained clean. All six creation,
attachment and save jobs remained done/nonuncertain with unchanged receipts.

After reopen, process inventory contained both the correct
`RobotStudioApiCoreDevelopment.dll` and the legacy project
`RobotStudioApiDevelopment.dll`. Only Core had been observed immediately after
the initial host-only launch. The legacy manifest still had `autoLoad=false`;
its load time, activation and influence were not established. Therefore the
provenance/save/reopen observations have limited isolation and are not a complete
independent acceptance. There is no evidence of a deletion defect: the two
negative deletion cases, positive removal, post-delete save/404 and HTTP replay
were all NOT RUN in that initial run. At that stop, all three test Parts remained
saved, including A DeleteCandidate.

Acceptance was subsequently resumed on that same saved station with temporary
isolation, as described below. Preserve original intents/jobs and all evidence;
do not rerun the used phase scripts. The AgX `cfg/settings.cfg` diagnostic was
also preserved; its cause and simulator impact remain uninvestigated.
This is historical reported state, not a
fresh host observation. The report and evidence remain outside this repository:
`test_core_api/report-part-deletion-independent-2026-12-12-e370c3f.md`.

Follow-up read-only diagnosis found Boolean user option
`GeneralAddins.RobotStudioApiDevelopment.AutoLoad=true` in
`%LOCALAPPDATA%\ABB\RobotStudio\Options2026.xml`, under the `RobotStudio` section,
while the legacy manifest remained `autoLoad=false`. At that stage this was a
concrete loader input and a leading explanation, not a proven override or root
cause. HTTP.sys also showed active request queues for both known ports 8765/8766 attached to the
host PID; TCP ownership by System/PID 4 did not mean the listeners were absent.
No settings, manifests, packages, model or jobs were changed and no restart was
performed during diagnosis. The single-Boolean controlled change was subsequently
approved and executed for one test launch, with restoration after host exit.
Diagnosis report:
`test_core_api/report-api-loading-readonly-2026-12-12-e370c3f.md`.

### Accepted isolation and resumed deletion

The independent follow-up used Core `1.0.0+e370c3f984057ba9d290b8e031725afee03849d7`
(loaded-path file SHA-256
`510BFD421150642BB89BFB0AE229BADC7948B619D5CA46203F05F4F9FBE9966F`).
After normal host exit, the tester changed only the legacy user's AutoLoad value
from true to false, then opened the existing saved station through one ordinary
host CLI launch. Only Core was loaded; the legacy port 8765 HTTP.sys queue was
absent for the new host PID. Modules and queues were checked before/after each
POST. This supports the flag's influence in this environment, not a general
loader-precedence or controller-independence guarantee.

The original station, A/B/C identities and provenance, poses/bounds, B-to-C link,
saved hash and six successful job receipts matched after reopen. Two independent
negative requests rejected linked B with its own creator and A with C's creator:
both failed before mutation without uncertainty, leaving the station clean.
Deleting A with A's original creator completed as verified/nonuncertain, returned
`deleted:true,saved:false`, made A return 404 and left the station dirty. Remaining
B/C identities, parents, provenance, poses/bounds and the original link were
unchanged; maximum witness matrix delta was zero against the 1e-7 tolerance.

Explicit save completed clean. GET-only Receive returned the retained deletion
job without POST; one deliberate exact-ID/body HTTP replay returned that same
result without another deletion or file change. The run used four new intents
and five POST attempts including replay; no historical POST was repeated. All
six original jobs remained unchanged. The saved B/C station hash was
`1AB1545052BFE906B27355948B59211E964C068FCD6A37C0898C23E5574C6A17`, unchanged
through replay and final host exit. Post-deletion file reopening was NOT RUN:
the final saved composition is supported by the last live snapshot plus matching
saved-file hashes, not a further model reload.

After normal final exit, the tester restored only AutoLoad to its original true
value. Encoding/BOM and all bytes outside the property were preserved; the final
options file hash matched the original. Known package/manifests/DLL hashes and
historical station file hashes matched. Reported final state: host closed,
restorationPending=false. No post-restoration launch was performed. These are
historical observations, not current host checks or a permanent isolation setup.

Coverage is limited to the existing controller-free box station, those two
negative cases, deletion/save, GET reconciliation and one successful replay.
CAD-import deletion, curved shapes, other guard branches, automatic builder
reconciliation, cold SDK opening and controller/motion behavior remain NOT RUN.
The AgX startup diagnostic recurred; its cause and impact remain unresolved.
Report and retained intents/receipts remain outside the repository:
`test_core_api/report-isolation-resume-approved-2026-12-12-e370c3f.md`, evidence
directory `isolation-resume-approved-20261212-e370c3f-b7850826d51c4918b217af49550ee5fb`.

# One-time placement

`POST /api/objects/place` uses [protocol 2](jobs.md), including a header request ID,
strict JSON, 202 admission and persistent result polling. Example:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile, or null>","objectId":"<object GUID>","pose":{"reference":"world","translation":[0.6,0.2,0.1],"rotation":[0,0,0]}}
```

All fields are required; expectedStationFile is nullable. Use
`pose:{reference:frame,frameId:<GUID>,translation:[...],rotation:[...]}` for a pose
relative to an existing modelling Frame. World forbids frameId. Units and vectors
follow [coordinate frames](coordinates.md): metres/radians, three finite numbers
each with absolute value <=10000. GUID formats match the read route.

This operation accepts independent root CAD Parts (exact SDK Part type,
hasGeometry=true, not transient and not linked to a library), including imported
Parts retained across restart. It also accepts root modelling Frames, so reference
frames can be adjusted with the same explicit operation. Robot mechanisms/links,
child Parts, library roots and all other objects are rejected. The moved frame
cannot reference itself. No session-only box eligibility list is used or extended.

Requires matching active station ID AND file, writable/nonloading unprotected
station, inactive simulator and no station controllers/attachments. Missing/stale
objects, invalid references, unsupported types and other state failures complete
the admitted job as failed. Parse errors give 400 before admission.

World pose is resolved once, assigned in one Undo step, and read back. The done
result contains stationId, objectId, parentId, actual World pose,
`referenceEvaluatedOnce:true,bindingCreated:false,saved:false`. Parent IDs do not
change. Later moving the reference frame leaves the Part where it was placed.
Following a modelling frame, structural reparenting, geometry scaling and arbitrary
hierarchy edits are separate features. Static Part attachments are described below.
No active tool/workobject or controller data is changed. Save separately.

Post-invocation failures attempt Undo rollback and remain conservatively uncertain;
inspect the retained job and GET object before deciding another operation. The UI
queue serializes API work, not manual edits. Existing box move/delete retain their
session-only eligibility rules. These opt-in routes do not change existing payloads.

## Validation scope

On RobotStudio 26.3.11844.1, after ordinary host reopening of a saved controller-free
station, both persisted SAT Parts were found directly by objectId without consulting
their import job IDs. Parent/type/geometry and local/world poses/bounds matched the
saved 100 x 50 x 20 mm and 200 x 100 x 40 mm blocks (1e-8 m/rad tolerance).
Unknown object ID returned 404.

In a separate Save As copy, World placement and placement relative to a rotated
modelling frame passed. Moving that frame subsequently left the Part World pose
and parentId unchanged. Exact replay of the original relative placement after the
frame moved did not reevaluate it. Frame inspection returned null Part-only fields.
Explicit save completed with a clean station; the original station hash was unchanged.
Imported-Part Undo, nested parent transforms and appearance after reopening were
not checked in this pass. Cold SDK open is a separate known lifecycle limitation.

## Static Part attachments

`GET /api/attachments` returns `{stationId,stationFile,units,attachments,timestampUtc}`.
Each entry contains `attachmentId`, nullable `parentId`/`childId`, `apiManaged`, and
the SDK `offset` pose (`reference:attachmentParent`, metres/Euler ZYX radians).
This inventory includes foreign attachments; apiManaged identifies the persisted
Core static-attachment schema marker, not general ownership of either Part.
At most 1024 entries are returned; larger inventories fail with 409, without truncation.
No active station gives 409. GET never traverses Body CAD properties.

`POST /api/attachments` creates one persistent attachment using public `Part.Attach`:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","parentId":"<Part GUID>","childId":"<different Part GUID>","mode":"keepWorld"}
```

Mode is required. `keepWorld` preserves the child's current World pose; an offset
field is forbidden. `mount` places it at parent World pose times the supplied offset:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","parentId":"<Part GUID>","childId":"<different Part GUID>","mode":"mount","offset":{"translation":[0.1,0,0.2],"rotation":[0,0,1.5707963267948966]}}
```

The child's attached subtree follows the same rigid transform. Neither operation
changes robot axes. Structural `GET /api/objects/{id}.parentId` remains distinct
from an attachment's parentId; use the attachment inventory to inspect the binding.

`POST /api/attachments/detach` removes exactly one API-managed static attachment:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>","attachmentId":"<attachment GUID>"}
```

Detach preserves the child's **current** World pose and its subtree. The SDK can
restore a mounted child's original pose, so the handler explicitly restores the
captured World pose within the same Undo step. It does not delete geometry.

All fields shown are required. expectedStationFile may be null only for an unsaved
station; it must exactly match the actual path (case-insensitive). GUIDs accept the
same forms as placement. Offset vectors contain three finite numbers, absolute
value <=10000, in metres/radians. Unknown/duplicate fields, null required values,
unknown modes, self-attachment and incompatible offset fields return 400.
POST bodies are application/json, 1–4096 bytes, with a retained request ID under
[protocol 2](jobs.md). Exact replay returns the historical job without evaluating
current poses again; a changed route or body with that ID returns 409.

Mutations require the matching active, writable, nonloading, unprotected station,
inactive simulator at time zero, zero controllers and no transient graphic objects.
Endpoints must be exact independent root CAD Parts with geometry, without a library
link. Every existing attachment must be an API-managed static link between such
Parts. The entire graph must be a forest of at most 64 edges: one parent per child,
no self-links or cycles. Foreign bindings, flange links, mechanisms, Smart Components,
frames and structural reparenting are outside this first scope. A child already
attached elsewhere is rejected; no implicit detach/reparent is performed.
State/identity/graph conflicts complete an admitted job as failed without uncertainty
before mutation. Later SDK/verification failures attempt Undo rollback and remain
conservatively uncertain; preserve the ID and inspect actual state before proceeding.

A done result contains stationId/stationFile, attachmentId, parentId, childId,
operation (`attach`/`detach`), mode, childPose (World), attachment (null after detach),
affectedObjectIds (child plus descendants, GUID B form sorted by GUID) and saved:false.
The handler checks identities, existing links/offsets and affected/unaffected linked
Part poses at 1e-7 absolute matrix-element tolerance. Save separately. Returned
IDs and model snapshots do not establish native reopen acceptance.

### Explicitly moving an attached assembly

`POST /api/objects/place` accepts optional boolean `moveAttachedChildren`, default
false. Omitted/false keeps the previous attachment-free requirement. With true,
only an eligible root CAD Part without an incoming attachment may be placed, under
the same static station/graph guards above. The SDK moves its descendants; the
handler verifies the full subtree's expected World transforms, unchanged links
and offsets, and unchanged poses of unrelated linked Parts. Direct placement of
an attached child is rejected. Frames cannot use this opt-in.

The placement result adds `attachedChildrenMoved` (the explicit opt-in) and
`affectedObjectIds` (the placed object plus its descendants). `bindingCreated:false`
continues to mean placement creates no new attachment. All older request JSON and
IDs retain their exact fingerprints; the new field is never inserted into old intents.

This source change passed a Release build and the focused offline
`dotnet run --project ./tests/RobotStudioApiCore.Tests.csproj -- --object-operations`
group. Independent native acceptance of commit `43d73a0` passed on December 11,
2026, on one RobotStudio installation, using four new box Parts in a controller-free
test station. The ten-point scenario covered keepWorld and mount, a two-link
chain following translation/rotation, cycle/second-parent/placement guards, actual
HTTP replay and conflicting-ID rejection, ordinary host save/reopen with retained
IDs/markers/offsets, working links after reopen and detachment of both mounted and
keepWorld links while preserving current World poses. Repeated GET sequences
after save/reopen remained clean.
No API defect was reported in this scenario. The independent report is
`report-static-attachments-independent-2026-12-09-43d73a0.md`, retained outside the
repository in `test_core_api` with its original evidence.

This does not establish native coverage for foreign bindings, large graphs,
flange/robot attachments or imported CAD attachment endpoints. The
[station builder](station-builder.md#static-part-attachments) now orchestrates
keepWorld links. Its version-2 box-Part catalog scenario passed separate native
acceptance on `2915b38`, including VerifyOnly after host CLI reopen; see the linked
scope and startup diagnostic. This does not expand the endpoint coverage above.
`GET /api/status.staticAttachmentVersion:1` advertises the capability used by
its preflight; the 43d73a0 DLL predates this additional status field.
Primitive inspection remains disabled, and cold-opening
acceptance is separate. The reported final host state is historical, not a fresh
observation of the running application.

SDK references: [Part.Attach/Detach](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Part.html),
[persistent Attachment and Offset](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Attachment.html).
