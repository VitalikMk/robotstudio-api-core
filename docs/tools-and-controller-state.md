# Tools and virtual controller state

API Core owns this HTTP contract. ABB's station model is the authority for tools
and attachments; the virtual controller is the authority for execution/motor state.
All routes retain localhost token, host/origin restrictions and UI-thread dispatch.
There is no physical controller discovery, mastership, controller write, program
load, synchronization, motor command or motion in these operations.

## GET /api/controllers

Returns 200 with `{stationId,controllers}` for the active station. Each controller
entry contains `controllerId`, `systemId`, `systemPath`, `name`, `systemState`,
`mappingState` and `mechanicalUnits`. Each mechanical unit contains `name` and
nullable `objectId`, the linked station mechanism ID. Controller and mechanism
object IDs are scoped to the station. `systemId` is the SDK's raw system GUID
string, while `systemPath` is its raw system-directory path. These two fields
were added after the initial inventory contract; strict response decoders need
to allow them. No path normalization or file traversal is performed. Consumers
must treat null, empty or invalid identity values as unknown, never invent a
system ID from `controllerId` or infer independence from a station copy.

Only existing station wrappers are enumerated, in complete SDK collection order
without pagination or filters. This read uses the RobotStudio station SDK and
does not connect via PC SDK, construct/register a wrapper or start a controller.
Enum names are raw SDK values; clients must allow unknown future names.
`systemState` and `mappingState` do not establish RAPID execution or motor state.
An empty list describes this station only. No active station returns 409;
unsupported methods return 405; existing authentication/queue errors apply,
unexpected read failure returns 500 and timeout returns 503. Reads are sequential
observations, not a cross-route snapshot. Provisioning capability is separately
reported by [status](controller-provisioning.md#discovery-before-planning-a-build).

## GET /api/controllers/state

Returns 200 with `{stationId,controllers}` for the active station. Each entry has
`controllerId` (station object ID), `systemId` (ABB controller system GUID),
`connectionStatus` (`Available` or `Unavailable`), `state`, `operatingMode`,
`rapidExecutionStatus`, nullable `motorsOn`, `tasks`, `error`, `timestampUtc`.
Tasks contain `name` and `executionStatus` from PC SDK. Values are raw ABB enum
names; consumers must allow unknown future names. All lists preserve SDK order,
are complete for that call and have no pagination or filters.

Reads connect by SystemId only to controllers already in the active station,
through `Controller.Connect(..., ConnectionType.RobotStudio)`. The connection must
report IsVirtual and the same SystemId. No independent/default-user logon is made.
Permission or connection failure returns Unavailable with null state/mode/RAPID/
motorsOn, empty tasks and a generic error. It never means stopped or motors off.
An empty controllers list means no controller belongs to this station, not that
there are no other controllers or projects on the computer.

`motorsOn` is true only for MotorsOn, false only for MotorsOff, and null for other
states (including stops/faults). Reads are sequential observations, not an atomic
snapshot or an interlock. `timestampUtc` is the response observation time, not a
controller event time. No cached fallback is used. Simulator Ready is independent
of RAPID Stopped and motor state. `/api/controllers` provides the separate station
inventory described above.
No active station returns 409. Unsupported method returns 405. Existing auth and
queue errors apply. Unexpected failures return 500; timeout returns 503.

## GET /api/tools

Returns 200 with `{stationId,units,tools}`. Lists RsToolData declarations and the
active tool, deduplicated by ID, from every station controller motion task. Each
entry has `toolId`, `name`, `taskId`, nullable `robotId`, `robotHold`, `synchronize`,
`tcp:{translation,rotation}`, `load:{mass,cog,axesOfMoment,inertia}`, nullable
`bodyId`, `attachmentIds`, `attachmentParentIds`. These last three fields describe
the API's saved body association and current attachments, not an inferred link
for pre-existing tools. Missing associations return null bodyId and empty arrays.
IDs are opaque station object GUIDs, scoped to the current station. SDK collection
order is preserved; no filtering, pagination or cross-call snapshot is provided.

TCP is expressed relative to the robot wrist/flange, not World. Translation and
CoG are metres; rotation is Euler ZYX `[x,y,z]` radians. Mass is kg; principal
inertia values are kg*m²; axesOfMoment is unit quaternion `[q1,q2,q3,q4]`, scalar
first, expressing the inertia axes in the tool's load reference. No active station
returns 409; other GET errors follow the state route above.

## POST /api/tools

Creates station tooldata and a simple box body attached at the flange. This is a
placeholder tool body, not a mechanical gripper model or gripping logic.
Requires application/json, 1–4096 bytes:

```json
{"stationId":"<status.stationId>","robotId":"<target.robotId>","taskId":"<target.taskId>","name":"ApiTool","tcp":{"translation":[0,0,0.12],"rotation":[0,0,0]},"bodySize":[0.04,0.04,0.1],"load":{"mass":0.5,"cog":[0,0,0.05],"axesOfMoment":[1,0,0,0],"inertia":[0,0,0]}}
```

The numeric example is synthetic test data, not a recommendation for a real tool.
Every field is required. Unknown/duplicate fields, nulls and nonfinite numbers are
rejected at every object level. Station ID is a nonempty string, maximum 128
characters; robotId/taskId are GUIDs; name is 1–32 characters and must be an
available RAPID name in the selected task. Vectors contain exactly 3 numbers
except axesOfMoment (4). Absolute TCP translation/CoG and bodySize are at most
10 m; body dimensions are strictly positive. Rotation absolute values are at most
10000 rad. Mass is >0 and <=10000 kg. Inertia values are 0–10000 kg*m² and obey
principal-moment triangle inequalities; zeros model a point mass. Quaternion
squared norm must be within 1e-6 of 1; it is not silently normalized. These are
input bounds, not robot payload approval or physical validation.

The station must match stationId, be outside protected ST_Palletizing_80 names/
files and have an inactive simulator (Init/Ready/Stopped). Robot/task must resolve
to one mapped virtual motion task. Robot must have exactly one empty flange.
PC SDK must confirm RAPID Stopped and MotorsOff on that virtual controller. Any
unknown state is rejected; this check does not authorize execution or establish a
safety-rated interlock. Existing part-edit restrictions are unchanged.

One Undo step creates RsToolData with RobotHold=true and Synchronize=false, a box
Part and its flange attachment. Body origin coincides with the flange; the box
extends along its positive local axes by bodySize. TCP is independent of box size.
Tooldata stores the associated body ID as a project attribute. The active tool,
existing tooldata, targets, controller data and robot axes are not changed.
SDK failure rolls the entire Undo step back. The station is not saved.

POST requires `X-RobotStudio-Request-Id` and uses [persistent jobs](jobs.md): 202,
then a done result `{stationId,tool,saved:false}`. Invalid bodies give HTTP 400;
station/task/name/flange/controller conflicts become failed jobs, without
uncertainty when rejected before mutation. SDK failures retain their stage and
possible effects. Inspect tools, objects and attachments for uncertain outcomes.
Undo/manual edits do not reset a request ID. No tool-edit/delete operation is added.

## Tool selection in paths

`POST /api/paths` now accepts optional `toolId`, a GUID from GET tools in the same
robot task. Omitted means unique tool0, preserving prior requests. Explicit null
or invalid GUID returns 400; absent/foreign-task/non-robot-held tool fails the admitted job.
Instructions use that tool's RAPID name. GET path instruction arguments expose
the actual Tool argument. Workobject resolution uses the public GetWObjArgument
SDK method. Other [path semantics](paths.md) remain unchanged. Clients that reject
unknown response fields must account for the new tool representations; existing
target representations are unchanged.

Public references: [tooldata/TCP example](https://developercenter.robotstudio.com/api/robotstudio/articles/How-To/Rapid/RsToolDataExample.html),
[flange attachment](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Mechanism.html),
[PC SDK](https://developercenter.robotstudio.com/api/pcsdk/).
