# One-target reachability without motion

`POST /api/targets/reachability` requests a bounded-scope computational job for
one existing station target, using an explicitly identified robot, task, TCP tool
and workobject. It uses [protocol 2](jobs.md): header X-RobotStudio-Request-Id,
strict JSON (1–4096 bytes), 202/jobId, then poll for done/failed. All fields required:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile, or null>","robotId":"<robot GUID>","taskId":"<motion task GUID>","targetId":"<target GUID>","toolId":"<tool GUID>","workobjectId":"<workobject GUID>","includeTurns":false}
```

Discover IDs through controllers, targets, tools and workobjects GETs. Station ID
and file must still match. Robot/task mapping must be unique; target and tool must
belong to that task. workobjectId must equal the target's existing workobject.
This initial scope supports fixed programmed workobjects and robot-held tools;
robot-held/moving workobjects and stationary tools fail explicitly. includeTurns
is a required boolean: false returns base configurations, true also includes turns.
GUID fields accept conventional GUID forms up to 38 characters. Unknown/duplicate
or invalid fields return 400 before admission.

Requires an inactive simulator and an already available station virtual controller
confirmed RAPID Stopped/MotorsOff before and after each SDK await. Unavailable
controller/mapping is a failed job, never inferred as unreachable. It never starts
a controller, loads a system, runs RAPID, moves/commits joints, sets target
configuration, changes active selections, synchronizes or saves the station.

The worker calls public CanReachAsync(RsRobTarget,RsWorkObject,RsToolData) followed
by GetAllConfigurationsAsync(RsTarget,RsToolData,bool). It does not manually convert
World to robot base coordinates. SDK failures, disagreement between reachable and
returned configurations, or changing station/task/target/tool/workobject/model
joints discard the result as a failed job. Inputs are compared across awaits,
including configuration status and data. External edits are not rolled back.
No native computation timeout is imposed; releasing the serialized worker while
the SDK is still running would permit overlapping model operations. HTTP timeouts
do not cancel the job; job polling remains independent of the model queue.

A done result contains stationId/stationFile, robotId/taskId/targetId/toolId/
workobjectId, includeTurns, reachable, configurations and jointTypes. Each
configuration contains the SDK `configuration` integer array (cf1,cf4,cf6,cfx) and
`jointValues` in SDK model units: rotary radians, linear metres. Also included:
World targetPose, flange-relative toolTcp, timestampUtc,
`modelJointsUnchanged:true,targetConfigurationApplied:false,modelModified:false`,
`collisionChecked:false,trajectoryChecked:false`. No configuration is chosen or
applied. Empty configurations with reachable=false is a successful negative result;
failed/unavailable computation is a different outcome.

This is kinematic reachability of one pose with the selected TCP/workobject, not
collision-free access, safe motion, or path validation. Testing targets in path
order and trajectory collision checking remain separate stages. Results in the
journal are historical observations; exact replay does not recompute against a
later model. A deliberate fresh analysis needs a new intent/ID after inspecting
current state. HTTP/diagnostic/recovery behavior is unchanged.

Offline tests cover request/schema/admission boundaries; the build checks the
public SDK signatures. Positive solver behavior requires a suitable already
prepared Stopped/MotorsOff controller session and is not established by those tests.
No VC startup permission is implied by implementing or querying this route.
The live controller-free rejection was checked: 202 followed by failed/false at
preconditions for unavailable robot/task mapping. No solver call, controller
creation/startup or motion was issued. Positive reachable/unreachable solutions
and configuration enumeration still require that prepared controller scenario.

Reference: [ABB Mechanism SDK](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.Mechanism.html).
