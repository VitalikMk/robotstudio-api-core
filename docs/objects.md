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
Persistent reparenting, following a frame, attachment, geometry scaling and
arbitrary hierarchy edits are separate features. No active tool/workobject or
controller data is changed. Save separately.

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
