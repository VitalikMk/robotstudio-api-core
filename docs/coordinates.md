# Workobjects and coordinate frames

`GET/POST /api/frames` inspects modelling frames and creates visible root frames.
`GET/POST /api/workobjects` inspects motion-task workobjects and creates fixed,
robot-not-held, unsynchronized workobjects in the station model. Neither route
changes the active tool/workobject, controller data, joints or RAPID.

Translations are metres; rotations are Euler ZYX `[x,y,z]` radians, using the same
ABB `Matrix4(translation, rotation)` convention as target creation. Poses describe
the named object's axes in the explicitly named reference system. References are
case-sensitive. No degrees, RAPID millimetres, quaternions or implicit frame IDs.

## Frames

```json
{"stationId":"<status.stationId>","name":"FixtureFrame","pose":{"reference":"world","translation":[0.5,0.2,0.1],"rotation":[0,0,1.5707963267948966]}}
```

Alternatively `pose.reference: "frame"` requires `pose.frameId`, a GUID resolving
to exactly one existing modelling Frame in the active station. Then the input
pose is relative to that frame. `frameId` is forbidden for `world` reference.
The new frame is stored at the station root: the reference is evaluated once to
construct its world pose, not a persistent parent relationship or attachment.

Creation requires an exact active station ID, unprotected station, inactive
simulator, and every station controller confirmed RAPID Stopped/MotorsOff.
Frame names must be unique case-insensitively among station modelling frames.

`GET` returns `{stationId,units,frames}`. Each frame has `frameId`, `name`,
`parentId` (nullable), and `pose: {reference:"world",translation,rotation}`.
This includes existing modelling frames, not workobject/tool/target transforms.
`POST` returns `{stationId,frameId,name,pose,saved:false}`.

## Fixed workobjects

```json
{"stationId":"<status.stationId>","robotId":"<mapped robot GUID>","taskId":"<motion task GUID>","name":"FixtureWobj","userFrame":{"reference":"world","translation":[0.5,0.2,0.1],"rotation":[0,0,1.5707963267948966]},"objectFrame":{"reference":"user","translation":[0.1,0,0],"rotation":[0,0,0]}}
```

`userFrame` accepts `world`, or `frame` with a required `frameId` as above.
`objectFrame.reference` must be `user`, without `frameId`: it is always relative
to the new user frame. Both poses are required, even for identity transforms.
Workobject creation requires an unprotected matching active station, inactive
simulator, one mapped robot motion task matching both IDs, and that controller
confirmed RAPID Stopped/MotorsOff. Name must be valid and unused in the task's
RAPID scope. Robot-held objects, positioner-linked user frames, calibration and
controller synchronization are not supported by this creation route.

The bridge adds `RsWorkObject` to task declarations, sets
`UserFrameProgrammed=true`, `RobotHold=false`, `Synchronize=false`, then sets
`UserFrame.GlobalMatrix` and `ObjectFrame.Matrix`. SDK global transforms account
for their containing task; the API does not assume that task World equals
station World or manually add a base-frame translation.

`GET` returns `{stationId,units,workobjects}` for station motion tasks, including
the active workobject if absent from declarations, deduplicated by SDK ID in each
task. Each entry has `workobjectId`, `name`, `taskId`, `robotId` (nullable),
`robotHold`, `userFrameProgrammed`, `synchronize`, `userFrame` (world pose),
`objectFrame` (relative to user), and `worldObjectFrame` (world pose).
Reads may include held/moving workobjects; the poses are model snapshots, not
verified controller state. `POST` returns `{stationId,workobject,saved:false}`.

For the example above, a fixed object frame should have world origin
`[0.5,0.3,0.1]`: the user frame rotates its local X offset into world Y.

## Targets relative to a workobject

Existing `POST /api/targets` gains optional
`coordinateSystem: "world" | "workobject"`; omission retains `world` semantics.
Null, other values and duplicate fields are rejected. `workobject` still selects
one fixed workobject by name in the mapped robot task, defaulting to `wobj0`.

```json
{"stationId":"<status.stationId>","robotId":"<mapped robot GUID>","name":"FixturePoint","workobject":"FixtureWobj","coordinateSystem":"workobject","translation":[0,0.02,0],"rotation":[0,0,0]}
```

This stores the target using the selected object's world transform multiplied by
the requested local pose. With the example workobject its world translation is
`[0.48,0.3,0.1]`; orientation follows the rotated workobject. Existing target
responses and GET remain world poses, with the original field names. Creation
still leaves configuration Undefined and does not check IK or collisions.
Protected station editing is now rejected for target creation too.

## Validation and failures

POST JSON must be 1–4096 bytes. All shown fields are required unless explicitly
optional; unknown/duplicate fields, nulls and incompatible pose references fail
with 400. Each vector must contain exactly three finite numbers with absolute
value at most 10000. Station IDs are nonempty strings up to 128 characters;
GUID fields allow conventional GUID forms up to 38 characters. Frame names are
nonempty strings up to 128 characters; workobject names up to 32. No pagination:
GET returns the full current SDK enumeration without stable ordering.

Success is HTTP 200. No active station, stale IDs, protected station, active
simulator, unknown/running controller, unavailable reference, or duplicate/invalid
SDK name gives 409. Existing token/host/origin policy gives 401/403; unsupported
methods 405; queue capacity or timeout 503; unexpected SDK failures 500. Errors
use `{error:string}`. Each creation is one Undo step with rollback on failure;
nothing is saved automatically. There is no request ID/replay cache for these
routes. After a lost response/timeout, read back names, IDs and poses before
retrying. The UI queue serializes API requests, not manual edits. Save separately.

These are opt-in routes. Target requests without the new field retain world
interpretation; existing target response shapes are unchanged. Strict clients
should adopt the new request field deliberately. Workobject names alone can be
ambiguous across tasks: preserve robot/task/workobject IDs from discovery.

Public SDK references: [Frame](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Frame.html),
[RsWorkObject](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.RsWorkObject.html),
[Transform](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Transform.html).
