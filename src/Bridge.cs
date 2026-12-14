using ABB.Robotics.RobotStudio.Stations;
using ABB.Robotics.RobotStudio.Stations.Forms;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.Math;
using DocumentWindow = ABB.Robotics.RobotStudio.Environment.DocumentWindow;
using UIEnvironment = ABB.Robotics.RobotStudio.Environment.UIEnvironment;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

// ABB SDK operations execute on RobotStudio's UI thread, not on listener threads.
public static partial class Bridge
{
    private sealed class NoActiveStationException : Exception { }
    private sealed class ObjectNotFoundException : Exception { }
    private sealed class SceneConflictException(string message) : Exception(message) { }
    private const string Prefix = "http://127.0.0.1:8766/";
    private const int QueueLimit = 20;
    private sealed record WorkItem(string Route, TaskCompletionSource<object>? Result = null, MutationRequest? Mutation = null, string? StateJobId = null);
    private static readonly ConcurrentQueue<WorkItem> Queue = new();
    private static readonly JobStore Jobs = new(10000, TimeSpan.MaxValue, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobotStudioApiCore", "Jobs"));
    private static readonly string PackageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABB", "DistributionPackages2");
    private static readonly Dictionary<string, (Station Station, Part Part)> ManagedParts = new();
    private static System.Windows.Forms.Timer? timer;
    private static HttpListener? listener;
    private static string token = "";
    private static int pending;
    private static bool busy;
    private static readonly string TokenFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RobotStudioApiCore", "token.txt");

    public static void AddinMain()
    {
        if (listener != null) return;
        token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var server = new HttpListener();
        server.Prefixes.Add(Prefix);
        server.Start();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
            File.WriteAllText(TokenFile, token);
            timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += OnTick;
            timer.Start();
            listener = server;
            _ = Listen(server);
        }
        catch
        {
            server.Close();
            throw;
        }
    }

    private static async Task Listen(HttpListener server)
    {
        while (server.IsListening)
        {
            try { _ = Handle(await server.GetContextAsync()); }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    private static async Task Handle(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            string route = request.Url!.AbsolutePath;
            int policy = RequestPolicy.Check(request.HttpMethod, route, request.UserHostName,
                request.Headers["Origin"], request.Headers["X-RobotStudio-Token"], token);
            if (policy != 200) { await Reply(context, policy, new { error = "Request rejected" }); return; }
            if (RequestPolicy.IsJobRoute(route))
            {
                var job = Jobs.Get(route[10..]);
                if (job == null) await Reply(context, Jobs.PersistenceError == null ? 404 : 503, new { error = Jobs.PersistenceError ?? "Job not found" });
                else await Reply(context, 200, JobRepresentation(job));
                return;
            }
            if (route == "/api/library/robots")
            {
                try { await Reply(context, 200, new { models = RobotCatalog.Find(PackageRoot).Select(x => new { model = x.Model, package = x.Package }).ToArray(), scope = "per-user ABB IRB packages" }); }
                catch { await Reply(context, 500, new { error = "Robot catalog unavailable" }); }
                return;
            }
            if (route == "/api/library/robotware")
            {
                try
                {
                    var packages = RobotWareCatalog.Find(PackageRoot)
                        .Select(x => new { package = x.Package, packageVersion = x.PackageVersion }).ToArray();
                    await Reply(context, 200, new { packages, scope = "per-user ABB distribution packages" });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { await Reply(context, 500, new { error = "RobotWare catalog unavailable" }); }
                return;
            }
            if (request.HttpMethod == "POST")
            {
                await HandleMutation(context, route);
                return;
            }
            if (PreparedControllerSource.TryParseRoute(route, out var sourceLocation, out var sourceDirectory))
            {
                try { await Reply(context, 200, InspectPreparedController(sourceLocation, sourceDirectory)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
                { await Reply(context, 409, new { error = "Prepared RW6 input is missing, inaccessible or invalid; inspect the named source location and dedicated system" }); }
                return;
            }
            if (RequestPolicy.IsJobStateRoute(route) && Jobs.Get(route[10..^6]) == null)
            { await Reply(context, Jobs.PersistenceError == null ? 404 : 503, new { error = Jobs.PersistenceError ?? "Job not found" }); return; }
            if (Interlocked.Increment(ref pending) > QueueLimit)
            {
                Interlocked.Decrement(ref pending);
                await Reply(context, 503, new { error = "Queue full" });
                return;
            }
            var result = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue(new(route, result, StateJobId: RequestPolicy.IsJobStateRoute(route) ? route[10..^6] : null));
            try
            {
                var response = await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
                await Reply(context, 200, response);
            }
            catch (TimeoutException)
            {
                result.TrySetCanceled();
                await Reply(context, 503, new { error = "Request timed out; inspect actual state before any retry" });
            }
            catch (NoActiveStationException)
            { await Reply(context, 409, new { error = "No active station" }); }
            catch (ObjectNotFoundException)
            { await Reply(context, 404, new { error = "Object not found in active station" }); }
            catch (SceneConflictException ex)
            { await Reply(context, 409, new { error = ex.Message }); }
            catch { await Reply(context, 500, new { error = "Station read failed" }); }
        }
        catch { context.Response.Abort(); }
    }

    private static async void OnTick(object? sender, EventArgs e)
    {
        if (busy || !Queue.TryDequeue(out var item)) return;
        busy = true;
        try
        {
            if (item.Mutation is { } mutation)
            {
                await RunMutation(mutation);
                return;
            }
            if (item.Result!.Task.IsCanceled) return;
            if (item.StateJobId is { } stateId)
            {
                item.Result.TrySetResult(ReadJobState(stateId));
                return;
            }
            var station = Station.ActiveStation;
            if (item.Route == "/api/projects")
                item.Result.TrySetResult(ReadProjects());
            else if (item.Route == "/api/status")
                item.Result.TrySetResult(new { station = station?.Name, stationId = station?.UniqueId.ToString(), stationFile = station?.FileInfo?.FullName,
                    stationDirty = station?.IsDirty, simulationState = Simulator.State.ToString(),
                    assemblyPath = typeof(Bridge).Assembly.Location, mutationProtocolVersion = 2, staticAttachmentVersion = 1,
                    controllerProvisioningVersion = 0, controllerProvisioningState = "UnavailableNoSupportedSystemCreation", primitiveInspectionVersion = 0,
                    controllerRegistrationVersion = 2, controllerRegistrationState = "ExistingRw6ReferencePendingNativeAcceptance",
                    preparedControllerInspectionVersion = 2,
                    partDeletionVersion = 1,
                    primitiveInspectionState = "DisabledPendingReadOnlyValidation", stationOpenPathScope = "LocalAbsoluteRsstn",
                    journalAvailable = Jobs.PersistenceError == null, timestampUtc = DateTimeOffset.UtcNow });
            else if (item.Route == "/api/simulation")
                item.Result.TrySetResult(new { stationId = station?.UniqueId.ToString(), state = Simulator.State.ToString(),
                    timeMilliseconds = Simulator.CurrentTime, timestampUtc = DateTimeOffset.UtcNow });
            else if (item.Route == "/api/controllers")
            {
                if (station == null) throw new NoActiveStationException();
                var controllers = station.VirtualControllers.Select(controller => new
                {
                    controllerId = controller.UniqueId.ToString(),
                    systemId = controller.SystemId,
                    systemPath = controller.SystemPath,
                    name = controller.Name,
                    systemState = controller.SystemState.ToString(),
                    mappingState = controller.MappingState.ToString(),
                    mechanicalUnits = controller.MechanicalUnits.Select(unit => new
                    {
                        name = unit.Name,
                        objectId = unit.Mechanism?.UniqueId.ToString()
                    }).ToArray()
                }).ToArray();
                item.Result.TrySetResult(new { stationId = station.UniqueId.ToString(), controllers });
            }
            else if (item.Route == "/api/controllers/state")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadControllerStates(station));
            }
            else if (item.Route == "/api/grippers")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadGrippers(station));
            }
            else if (item.Route == "/api/attachments")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadAttachments(station));
            }
            else if (item.Route == "/api/tools")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadTools(station));
            }
            else if (item.Route == "/api/paths")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadPaths(station));
            }
            else if (item.Route is "/api/workobjects" or "/api/frames")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(item.Route == "/api/frames"
                    ? ReadFrames(station)
                    : ReadWorkObjects(station));
            }
            else if (item.Route == "/api/targets")
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadTargets(station));
            }
            else if (RequestPolicy.IsObjectRoute(item.Route))
            {
                if (station == null) throw new NoActiveStationException();
                item.Result.TrySetResult(ReadObject(station, Guid.Parse(Uri.UnescapeDataString(item.Route[13..]))));
            }
            else if (RequestPolicy.IsJointsRoute(item.Route))
            {
                if (station == null) throw new NoActiveStationException();
                var text = Uri.UnescapeDataString(item.Route[12..^7]);
                var id = Guid.Parse(text);
                var robot = station.GetAllObjects().OfType<Mechanism>().SingleOrDefault(x => Guid.TryParse(x.UniqueId.ToString(), out var found) && found == id && x.MechanismType == MechanismType.Robot);
                if (robot == null) throw new SceneConflictException("Robot not found in active station");
                item.Result.TrySetResult(new { stationId = station.UniqueId.ToString(), objectId = robot.UniqueId.ToString(), values = robot.GetJointValues(), jointTypes = robot.GetJointTypes().Select(x => x.ToString()).ToArray(), note = "Model joint values; rotational joints in radians, linear joints in metres; not controller execution state" });
            }
            else
            {
                if (station == null) throw new NoActiveStationException();
                var objects = station.GetAllObjects().OfType<GraphicComponent>().Select(o =>
                {
                    var m = o.Transform.GlobalMatrix;
                    return new { id = o.UniqueId.ToString(), name = o.Name, type = o.GetType().Name,
                        parent = o.Parent?.Name, visible = o.Visible, transient = o.IsTransient,
                        translation = new { x = m.t.x, y = m.t.y, z = m.t.z },
                        eulerZYX = new { x = m.EulerZYX.x, y = m.EulerZYX.y, z = m.EulerZYX.z } };
                }).ToArray();
                item.Result.TrySetResult(new { station = station.Name, stationId = station.UniqueId.ToString(),
                    units = new { translation = "m", angles = "rad" }, objects });
            }
        }
        catch (Exception ex) { item.Result?.TrySetException(ex); }
        finally { busy = false; Interlocked.Decrement(ref pending); }
    }

    private static async Task<object> ImportRobot(RobotImportRequest request, string library, Action markStarted)
    {
        var station = Station.ActiveStation;
        if (station == null || station.UniqueId.ToString() != request.StationId || SynchronizationContext.Current == null ||
            Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0)
            throw new InvalidOperationException("Unsafe station state");
        markStarted();
        var component = await station.GraphicComponents.AddLibraryComponentAsync(library);
        if (!ReferenceEquals(Station.ActiveStation, station) || Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") ||
            station.VirtualControllers.Count != 0 || station.Attachments.Count != 0 || component is not Mechanism robot || robot.MechanismType != MechanismType.Robot)
            throw new InvalidOperationException("Station or imported object changed");
        var t = request.Translation;
        var r = request.Rotation;
        robot.Transform.GlobalMatrix = new Matrix4(new Vector3(t[0], t[1], t[2]), new Vector3(r[0], r[1], r[2]));
        return new { stationId = request.StationId, objectId = robot.UniqueId.ToString(), model = request.Model, saved = false };
    }

    private static object ReadTargets(Station station)
    {
        var targets = station.VirtualControllers.SelectMany(controller => controller.Tasks)
            .SelectMany(task => task.Targets.Select(target => TargetSnapshot(task, target))).ToArray();
        return new { stationId = station.UniqueId.ToString(), units = new { translation = "m", angles = "rad" }, targets };
    }

    private static object TargetSnapshot(RsTask task, RsTarget target)
    {
        var pose = target.Transform.GlobalMatrix;
        var angles = pose.EulerZYX;
        return new
        {
            targetId = target.UniqueId.ToString(), target.Name,
            taskId = task.UniqueId.ToString(), robotId = task.Mechanism?.UniqueId.ToString(),
            workobject = target.WorkObject.Name,
            translation = new[] { pose.t.x, pose.t.y, pose.t.z },
            rotation = new[] { angles.x, angles.y, angles.z },
            configurationStatus = target.RobTarget.ConfigurationStatus.ToString()
        };
    }

    private static object CreateTarget(Station station, SceneRequest request)
    {
        RequireEditableStation(station, request.StationId);

        var robotId = Guid.Parse(request.ObjectId!);
        var tasks = station.VirtualControllers.Where(controller => controller.MappingState == ControllerMappingState.Mapped)
            .SelectMany(controller => controller.Tasks)
            .Where(task => task.Mechanism is { MechanismType: MechanismType.Robot } robot &&
                Guid.TryParse(robot.UniqueId.ToString(), out var id) && id == robotId).ToArray();
        if (tasks.Length != 1) throw new SceneConflictException("Robot must be mapped to exactly one virtual controller motion task");
        var task = tasks[0];
        var workobjects = task.DataDeclarations.OfType<RsWorkObject>()
            .Concat(task.ActiveWorkObject is { } active ? [active] : Array.Empty<RsWorkObject>())
            .Where(wobj => string.Equals(wobj.Name, request.WorkObject, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(wobj => wobj.UniqueId).ToArray();
        if (workobjects.Length != 1 || workobjects[0].RobotHold || !workobjects[0].UserFrameProgrammed)
            throw new SceneConflictException("Select a unique fixed workobject from the robot task");

        var name = request.Name!;
        if (!task.IsValidRapidNameInTaskScope(name) ||
            task.Targets.Any(target => string.Equals(target.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            task.DataDeclarations.Any(data => string.Equals(data.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Target name is invalid or already used in the task");

        MutationStage("begin-model-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: create target");
        try
        {
            var robTarget = new RsRobTarget { Name = name };
            task.DataDeclarations.Add(robTarget);
            var target = new RsTarget(workobjects[0], robTarget) { Name = name };
            task.Targets.Add(target);
            var translation = request.Translation!;
            var rotation = request.Rotation!;
            var pose = new Matrix4(
                new Vector3(translation[0], translation[1], translation[2]),
                new Vector3(rotation[0], rotation[1], rotation[2]));
            target.Transform.GlobalMatrix = request.TargetReference == "workobject" ? workobjects[0].ObjectFrame.GlobalMatrix * pose : pose;
            robTarget.ConfigurationStatus = ConfigurationStatus.Undefined;
            return new { stationId = request.StationId, target = TargetSnapshot(task, target), saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static void OpenTestStationView(Station station)
    {
        var view = new GraphicControl { RootObject = station, Camera = new Camera { LookFrom = new Vector3(3, 3, 3) } };
        var window = new DocumentWindow("RobotStudioApiCore.TestStation." + station.UniqueId, view, station.Name);
        EventHandler? stationClosed = null;
        stationClosed = (_, _) => window.Close();
        window.Closed += (_, _) => station.Closed -= stationClosed;
        station.Closed += stationClosed;
        try { UIEnvironment.Windows.Add(window); }
        catch
        {
            station.Closed -= stationClosed;
            window.Dispose();
            throw;
        }
    }

    private static object EditPart(Station station, string route, SceneRequest request)
    {
        RequireEditableStation(station, request.StationId);
        if (Simulator.State.ToString() is not ("Init" or "Ready" or "Stopped") || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0)
            throw new SceneConflictException("Scene edits require an inactive simulator and no virtual controllers or attachments");
        Part? part = null;
        if (route != "/api/parts/box")
        {
            if (!ManagedParts.TryGetValue(request.ObjectId!, out var entry) || !ReferenceEquals(entry.Station, station) ||
                !station.GraphicComponents.Contains(entry.Part))
                throw new SceneConflictException("Object is not an eligible part created during this add-in session");
            part = entry.Part;
        }
        MutationStage("begin-model-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: edit part");
        try
        {
            if (route == "/api/parts/box")
            {
                part = new Part { Name = request.Name! };
                station.GraphicComponents.Add(part);
                var s = request.Size!;
                part.Bodies.Add(Body.CreateSolidBox(Matrix4.Identity, new Vector3(s[0], s[1], s[2])));
                MarkPartCreation(station, part);
            }
            if (route != "/api/parts/delete")
            {
                var t = request.Translation!;
                var r = request.Rotation!;
                part!.Transform.GlobalMatrix = new Matrix4(new Vector3(t[0], t[1], t[2]), new Vector3(r[0], r[1], r[2]));
            }
            string id = part!.UniqueId.ToString();
            if (route == "/api/parts/delete")
            {
                if (!station.GraphicComponents.Remove(part, true)) throw new SceneConflictException("Part could not be removed");
                ManagedParts.Remove(id);
            }
            else if (route == "/api/parts/box") ManagedParts[id] = (station, part);
            return new { stationId = request.StationId, objectId = id, operation = route, saved = false };
        }
        catch
        {
            Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
            throw;
        }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static async Task Reply(HttpListenerContext context, int status, object body)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentLength64 = data.Length;
        await context.Response.OutputStream.WriteAsync(data);
        context.Response.Close();
    }
}
