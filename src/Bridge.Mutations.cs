using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Environment;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    // Accessed only from the serialized UI worker, including its captured async continuations.
    private static MutationRequest? executingMutation;
    private static bool mutationInvoked;

    private static object JobRepresentation(JobSnapshot job) => new {
        jobId = job.JobId, status = job.Status, result = job.Result, error = job.Error,
        outcomeUncertain = job.OutcomeUncertain, operation = job.Route, stage = job.Stage,
        observation = job.Observation, recovered = job.Recovered,
        diagnostic = job.ExceptionType == null ? null : new { exceptionType = job.ExceptionType, hResult = job.HResult },
        journalAvailable = Jobs.PersistenceError == null, durable = Jobs.IsDurable
    };

    private static async Task HandleMutation(HttpListenerContext context, string route)
    {
        var http = context.Request;
        bool empty = route == "/api/station/create-test";
        if (empty ? http.HasEntityBody : http.ContentLength64 <= 0 || http.ContentLength64 > 4096 ||
            !string.Equals(http.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        { await Reply(context, 400, new { error = empty ? "Expected an empty body" : "Expected application/json body of 1 to 4096 bytes" }); return; }
        MutationRequest request;
        try
        {
            using var reader = new StreamReader(http.InputStream, Encoding.UTF8, false);
            var json = empty ? "" : await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
            request = MutationRequest.Parse(route, json, http.Headers["X-RobotStudio-Request-Id"]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or TimeoutException)
        { await Reply(context, 400, new { error = "Invalid mutation request or request ID; see docs/jobs.md" }); return; }
        var fingerprint = StationLifecycleRequest.Fingerprint(route, request.Json);
        var existing = Jobs.Existing(request.RequestId, fingerprint);
        if (existing != null)
        {
            await Reply(context, existing == JobAdmission.Existing ? 202 : 409,
                existing == JobAdmission.Existing ? new { jobId = request.RequestId } : (object)new { error = "Request ID reused with different operation or body" });
            return;
        }
        if (Interlocked.Increment(ref pending) > QueueLimit)
        { Interlocked.Decrement(ref pending); await Reply(context, 503, new { error = "Queue full" }); return; }
        var admission = Jobs.Admit(request.RequestId, fingerprint, DateTimeOffset.UtcNow, route, request.Json);
        if (admission != JobAdmission.Created)
        {
            Interlocked.Decrement(ref pending);
            await Reply(context, admission == JobAdmission.Existing ? 202 : admission == JobAdmission.Conflict ? 409 : 503,
                admission == JobAdmission.Existing ? new { jobId = request.RequestId } : (object)new {
                    error = admission == JobAdmission.Conflict ? "Request ID reused with different operation or body"
                        : admission == JobAdmission.Full ? "Job journal capacity full; retained IDs must not be discarded for retries"
                        : "Job journal unavailable; no mutation admitted" });
            return;
        }
        Queue.Enqueue(new(route, Mutation: request));
        context.Response.Headers["Location"] = "/api/jobs/" + request.RequestId;
        await Reply(context, 202, new { jobId = request.RequestId });
    }

    private static void MutationStage(string stage, bool invokesMutation = false)
    {
        if (executingMutation == null) return;
        // A failed checkpoint must prevent the next side effect.
        Jobs.Checkpoint(executingMutation.RequestId, stage, ObserveMutation());
        mutationInvoked |= invokesMutation;
    }

    private static object ObserveMutation()
    {
        try
        {
            var station = Station.ActiveStation;
            return new { available = true, stationId = station?.UniqueId.ToString(), stationFile = station?.FileInfo?.FullName,
                stationDirty = station?.IsDirty, controllerCount = station?.VirtualControllers.Count,
                projectIds = Project.OpenProjects.Select(x => x.UniqueId.ToString()).ToArray(),
                simulationState = Simulator.State.ToString(), simulationTimeMilliseconds = Simulator.CurrentTime,
                // Root objects are useful even when geometry construction later rolls back.
                objects = station?.GraphicComponents.Take(256).Select(x => new { objectId = x.UniqueId.ToString(), name = x.Name }).ToArray(),
                objectsTruncated = station?.GraphicComponents.Count > 256 };
        }
        catch { return new { available = false }; }
    }

    private static async Task RunMutation(MutationRequest request)
    {
        executingMutation = request;
        mutationInvoked = false;
        try
        {
            Jobs.Start(request.RequestId);
            MutationStage("preconditions");
            object result;
            if (request.Route == "/api/station/create-test") result = await CreateTestStation(request.RequestId);
            else if (request.Lifecycle is { } lifecycle)
                result = request.Route == "/api/station/open"
                    ? await OpenStation(lifecycle, () => MutationStage("load-station", true))
                    : SaveStationToNewFile(request.Route, lifecycle, () => MutationStage("reserve-destination", true));
            else if (request.Robot is { } robot)
            {
                var model = RobotCatalog.Find(PackageRoot).SingleOrDefault(x => x.Model == robot.Model)
                    ?? throw new SceneConflictException("Robot model not found");
                result = await ImportRobot(robot, model.LibraryFile, () => MutationStage("import-robot", true));
            }
            else if (request.Simulation is { } simulation)
            {
                var station = Station.ActiveStation;
                if (station == null || station.UniqueId.ToString() != simulation.StationId || SynchronizationContext.Current == null ||
                    !SimulationRequest.IsAllowed(request.Route, Simulator.State.ToString()))
                    throw new SceneConflictException("Simulation preconditions failed");
                MutationStage("invoke-simulator", true);
                if (request.Route == "/api/simulation/start") await Simulator.StartAsync();
                else await Simulator.StopAsync();
                if (!ReferenceEquals(Station.ActiveStation, station)) throw new InvalidOperationException("Active station changed during simulation operation");
                result = new { stationId = simulation.StationId, operation = request.Route,
                    state = Simulator.State.ToString(), timeMilliseconds = Simulator.CurrentTime };
            }
            else
            {
                var station = Station.ActiveStation ?? throw new SceneConflictException("No active station");
                var scene = request.Scene ?? throw new InvalidOperationException("Missing validated request");
                result = request.Route switch {
                    "/api/controllers/add-existing" => AddPreparedController(station, scene.PreparedController!),
                    "/api/attachments" or "/api/attachments/detach" => ChangeStaticAttachment(station, request.Route, scene.Attachment!),
                    "/api/objects/place" => PlaceObject(station, scene.Placement!),
                    "/api/objects/delete" => DeleteCreatedPart(station, scene.Deletion!),
                    "/api/targets/reachability" => await CheckReachability(station, scene.Reachability!),
                    "/api/parts/import-cad" => await ImportCad(station, scene.Cad!),
                    "/api/parts/primitive" => CreatePrimitive(station, scene.Primitive!),
                    "/api/parts/box" or "/api/parts/move" or "/api/parts/delete" => EditPart(station, request.Route, scene),
                    "/api/targets" => CreateTarget(station, scene),
                    "/api/paths" => CreatePath(station, scene.Path!),
                    "/api/tools" => CreateTool(station, scene.Tool!),
                    "/api/grippers" => await CreateGripper(station, scene.Gripper!),
                    "/api/frames" => CreateFrame(station, scene.Coordinate!),
                    "/api/workobjects" => CreateWorkObject(station, scene.Coordinate!),
                    "/api/station/save" => SaveStation(station, scene.Save!),
                    _ => throw new InvalidOperationException("Unknown validated mutation")
                };
            }
            MutationStage("verified");
            Jobs.Finish(request.RequestId, result, null, false, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            try
            {
                // Preserve the failing stage while recording the state after rollback/partial execution.
                Jobs.Checkpoint(request.RequestId, Jobs.Get(request.RequestId)!.Stage, ObserveMutation());
                Jobs.Finish(request.RequestId, null,
                    ex is SceneConflictException && !mutationInvoked ? ex.Message
                    : "Operation failed at recorded stage; inspect job state and actual model before using a new request ID",
                    mutationInvoked, DateTimeOffset.UtcNow, ex.GetBaseException().GetType().FullName, ex.GetBaseException().HResult);
            }
            catch (IOException) { /* JobStore exposes the persistence failure and disables further writes. */ }
        }
        finally { executingMutation = null; mutationInvoked = false; }
    }

    private static async Task<object> CreateTestStation(string requestId)
    {
        RequireInactiveSimulator();
        if (Project.OpenProjects.Count != 0 || Project.ActiveProject != null || Simulator.CurrentTime != 0)
            throw new SceneConflictException("Test station requires no open projects and no simulation time to preserve");
        const string commandId = "FileNewStation";
        if (!UIEnvironment.CommandBarControls.Contains(commandId) ||
            UIEnvironment.CommandBarControls[commandId] is not CommandBarButton command || !command.IsEnabled)
            throw new SceneConflictException("RobotStudio empty-station command is unavailable or disabled");
        var directory = Path.Combine(TestStationRoot, requestId);
        var path = Path.Combine(directory, "API_Core_Test_" + requestId + ".rsstn");
        RequireLocalTestPath(path);
        if (Directory.Exists(directory) || File.Exists(directory)) throw new SceneConflictException("Request destination already exists; inspect it before using a new request ID");
        MutationStage("reserve-destination", true);
        Directory.CreateDirectory(directory);
        MutationStage("host-create-empty-station", true);
        // Public SDK command dispatch lets RobotStudio initialize its own station services.
        // This fixed command creates an empty station; never dispatch From Layout here.
        await command.ExecuteAsync(ExecuteCommandReason.Programmatic);
        MutationStage("wait-host-station-ready");
        // ExecuteAsync awaits dispatch, not the host's deferred project creation.
        // Wait for that SAME command while the UI processes its continuations.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(45);
        while (Station.ActiveStation == null || Station.IsLoading || Station.ActiveStation.FileInfo == null ||
            Simulator.State != SimulationState.Ready)
        {
            if (Project.OpenProjects.Count > 1 || DateTimeOffset.UtcNow >= deadline)
                throw new InvalidOperationException("Host station readiness was not confirmed within the bounded wait");
            await Task.Delay(100);
        }
        MutationStage("verify-empty-station");
        var station = Station.ActiveStation;
        if (station == null || Project.OpenProjects.Count != 1 || !Project.OpenProjects.Contains(station) ||
            station.VirtualControllers.Count != 0 || station.GraphicComponents.Count != 0 || station.ReadOnly)
            throw new InvalidOperationException("Host did not create exactly one empty editable station");
        var hostCreatedFile = station.FileInfo?.FullName;
        MutationStage("save-created-station", true);
        station.SaveAs(path);
        MutationStage("verify-created-station");
        if (!ReferenceEquals(Station.ActiveStation, station) || station.IsDirty || !File.Exists(path) ||
            !string.Equals(station.FileInfo?.FullName, path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Created station save must be inspected");
        MutationStage("hash-created-station");
        return new { station = station.Name, stationId = station.UniqueId.ToString(), stationFile = path,
            created = true, saved = true, stationDirty = station.IsDirty, controllerCount = 0,
            sha256 = StationFileHash.Compute(path), simulationState = Simulator.State.ToString(),
            creationMethod = "RobotStudio.FileNewStation", hostCreatedFile,
            note = "Empty station; the host initially creates a project in its configured user project directory. No virtual controller or motion created." };
    }
}
