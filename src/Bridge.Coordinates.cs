using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static Matrix4 PoseMatrix(CoordinatePose pose) => new(new Vector3(pose.Translation), new Vector3(pose.Rotation));

    private static Matrix4 ResolveWorldPose(Station station, CoordinatePose pose)
    {
        var local = PoseMatrix(pose);
        if (pose.Reference == "world") return local;
        var frames = station.GetAllObjects().OfType<Frame>().Where(x => Guid.Parse(x.UniqueId) == pose.FrameId).ToArray();
        if (frames.Length != 1) throw new SceneConflictException("Reference frame must resolve uniquely in the active station");
        return frames[0].Transform.GlobalMatrix * local;
    }

    private static object CoordinateSnapshot(Matrix4 matrix, string reference)
    {
        var euler = matrix.EulerZYX;
        return new { reference, translation = new[] { matrix.t.x, matrix.t.y, matrix.t.z }, rotation = new[] { euler.x, euler.y, euler.z } };
    }

    private static void RequireAllControllersStoppedOff(Station station)
    {
        foreach (var controller in station.VirtualControllers)
        {
            var observed = ObserveController(controller);
            if (!observed.Available || observed.Rapid != "Stopped" || observed.MotorsOn != false)
                throw new SceneConflictException("Coordinate editing requires confirmed stopped RAPID and MotorsOff for every station controller");
        }
    }

    private static object ReadFrames(Station station) => new
    {
        stationId = station.UniqueId.ToString(), units = new { translation = "m", angles = "rad" },
        frames = station.GetAllObjects().OfType<Frame>().Select(frame => new
        {
            frameId = frame.UniqueId.ToString(), name = frame.Name, parentId = frame.Parent?.UniqueId.ToString(),
            pose = CoordinateSnapshot(frame.Transform.GlobalMatrix, "world")
        }).ToArray()
    };

    private static object CreateFrame(Station station, CoordinateRequest request)
    {
        RequireEditableStation(station, request.StationId);
        RequireAllControllersStoppedOff(station);
        if (station.GetAllObjects().OfType<Frame>().Any(x => string.Equals(x.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Frame name already exists");
        var world = ResolveWorldPose(station, request.Pose!);
        MutationStage("begin-model-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create frame");
        try
        {
            var frame = new Frame { Name = request.Name, Visible = true, ShowName = true };
            station.Frames.Add(frame);
            frame.Transform.GlobalMatrix = world;
            return new { stationId = request.StationId, frameId = frame.UniqueId.ToString(), name = frame.Name,
                pose = CoordinateSnapshot(frame.Transform.GlobalMatrix, "world"), saved = false };
        }
        catch { Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback); throw; }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static IEnumerable<RsWorkObject> TaskWorkObjects(RsTask task) => task.DataDeclarations.OfType<RsWorkObject>()
        .Concat(task.ActiveWorkObject is { } active ? [active] : Array.Empty<RsWorkObject>()).DistinctBy(x => x.UniqueId);

    private static object WorkObjectSnapshot(RsTask task, RsWorkObject workobject) => new
    {
        workobjectId = workobject.UniqueId.ToString(), name = workobject.Name, taskId = task.UniqueId.ToString(),
        robotId = task.Mechanism?.UniqueId.ToString(), robotHold = workobject.RobotHold,
        userFrameProgrammed = workobject.UserFrameProgrammed, synchronize = workobject.Synchronize,
        userFrame = CoordinateSnapshot(workobject.UserFrame.GlobalMatrix, "world"),
        objectFrame = CoordinateSnapshot(workobject.ObjectFrame.Matrix, "user"),
        worldObjectFrame = CoordinateSnapshot(workobject.ObjectFrame.GlobalMatrix, "world")
    };

    private static object ReadWorkObjects(Station station) => new
    {
        stationId = station.UniqueId.ToString(), units = new { translation = "m", angles = "rad" },
        workobjects = station.VirtualControllers.SelectMany(c => c.Tasks)
            .SelectMany(task => TaskWorkObjects(task).Select(wobj => WorkObjectSnapshot(task, wobj))).ToArray()
    };

    private static object CreateWorkObject(Station station, CoordinateRequest request)
    {
        RequireEditableStation(station, request.StationId);
        var task = FindRobotTask(station, request.RobotId!.Value, request.TaskId!.Value);
        RequireStoppedController(task, "Workobject creation");
        if (!task.IsValidRapidNameInTaskScope(request.Name) ||
            task.DataDeclarations.Any(x => string.Equals(x.Name, request.Name, StringComparison.OrdinalIgnoreCase)) ||
            task.PathProcedures.Any(x => string.Equals(x.Name, request.Name, StringComparison.OrdinalIgnoreCase)) ||
            TaskWorkObjects(task).Any(x => string.Equals(x.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Workobject name is invalid or already used in the task");
        var userWorld = ResolveWorldPose(station, request.UserFrame!);
        MutationStage("begin-model-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create workobject");
        try
        {
            var workobject = new RsWorkObject { Name = request.Name, RobotHold = false, UserFrameProgrammed = true,
                Synchronize = false, Visible = true, ShowName = true };
            task.DataDeclarations.Add(workobject);
            workobject.UserFrame.GlobalMatrix = userWorld;
            workobject.ObjectFrame.Matrix = PoseMatrix(request.ObjectFrame!);
            return new { stationId = request.StationId, workobject = WorkObjectSnapshot(task, workobject), saved = false };
        }
        catch { Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback); throw; }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
