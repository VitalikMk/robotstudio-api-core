using ABB.Robotics.RobotStudio.Stations;
using System.Text.Json;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static async Task<object> CheckReachability(Station station, ReachabilityRequest request)
    {
        RequireStationFile(station, request.StationId, request.ExpectedStationFile);
        RequireInactiveSimulator();
        var task = FindRobotTask(station, request.RobotId, request.TaskId);
        RequireStoppedController(task, "Reachability query");
        var target = task.Targets.SingleOrDefault(x => Guid.Parse(x.UniqueId) == request.TargetId)
            ?? throw new SceneConflictException("Target not found in selected task");
        var tool = TaskTools(task).SingleOrDefault(x => Guid.Parse(x.UniqueId) == request.ToolId)
            ?? throw new SceneConflictException("Tool not found in selected task");
        if (Guid.Parse(target.WorkObject.UniqueId) != request.WorkObjectId || !TaskWorkObjects(task).Contains(target.WorkObject) ||
            target.WorkObject.RobotHold || !target.WorkObject.UserFrameProgrammed || !tool.RobotHold)
            throw new SceneConflictException("Select the target's fixed programmed workobject and a robot-held tool");
        var robot = task.Mechanism;
        string Evidence() => JsonSerializer.Serialize(new {
            joints = robot.GetJointValues(), robotPose = CoordinateSnapshot(robot.Transform.GlobalMatrix, "world"),
            target = TargetSnapshot(task, target), tool = ToolSnapshot(station, task, tool),
            workobject = WorkObjectSnapshot(task, target.WorkObject), configuration = target.RobTarget.ConfigurationData,
            targetStatus = target.RobTarget.ConfigurationStatus.ToString() }, new JsonSerializerOptions { IncludeFields = true });
        var before = Evidence();
        void VerifyUnchanged()
        {
            RequireStationFile(station, request.StationId, request.ExpectedStationFile);
            RequireInactiveSimulator();
            if (!ReferenceEquals(FindRobotTask(station, request.RobotId, request.TaskId), task) ||
                !task.Targets.Contains(target) || !TaskTools(task).Contains(tool) || Evidence() != before)
                throw new SceneConflictException("Query inputs/model joints changed during computation; discard result and inspect current model");
            RequireStoppedController(task, "Reachability query");
        }
        MutationStage("calculate-target-reachability");
        // These public overloads take station target/workobject/tool, without manual base conversion.
        // Never set/commit joints, target configuration, active tool/workobject or synchronize RAPID.
        var reachable = await robot.CanReachAsync(target.RobTarget, target.WorkObject, tool);
        VerifyUnchanged();
        MutationStage("enumerate-target-configurations");
        var configurations = await robot.GetAllConfigurationsAsync(target, tool, request.IncludeTurns);
        VerifyUnchanged();
        if (configurations == null || reachable != (configurations.Length > 0))
            throw new SceneConflictException("SDK reachability and configuration results disagree; no result inferred");
        return new { stationId = station.UniqueId, stationFile = station.FileInfo?.FullName,
            robotId = robot.UniqueId, taskId = task.UniqueId, targetId = target.UniqueId, toolId = tool.UniqueId,
            workobjectId = target.WorkObject.UniqueId, includeTurns = request.IncludeTurns, reachable,
            configurations = configurations.Select(c => new { configuration = c.GetConfigurationData(), jointValues = c.GetJointValues() }).ToArray(),
            jointTypes = robot.GetJointTypes().Select(x => x.ToString()).ToArray(),
            targetPose = CoordinateSnapshot(target.Transform.GlobalMatrix, "world"),
            toolTcp = CoordinateSnapshot(tool.Frame.Matrix, "flange"),
            modelJointsUnchanged = true, targetConfigurationApplied = false, collisionChecked = false,
            trajectoryChecked = false, modelModified = false, timestampUtc = DateTimeOffset.UtcNow };
    }
}
