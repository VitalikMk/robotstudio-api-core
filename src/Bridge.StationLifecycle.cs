using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static string TestStationRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RobotStudioApiCore", "TestStations");

    private static object ReadProjects() => new
    {
        activeProjectId = Project.ActiveProject?.UniqueId.ToString(),
        testStationDirectory = TestStationRoot,
        simulationState = Simulator.State.ToString(), simulationTimeMilliseconds = Simulator.CurrentTime,
        projects = Project.OpenProjects.Select(project =>
        {
            var station = project as Station;
            var blockers = new List<string>();
            if (project.IsDirty) blockers.Add("UnsavedProjectChanges");
            if (project.FileInfo == null) blockers.Add("ProjectHasNoSavedFile");
            if (station == null) blockers.Add("NonStationProjectNotInspected");
            if (station?.VirtualControllers.Count > 0) blockers.Add("ControllerDataNotVerified");
            int? transientCount = station?.GetAllObjects().OfType<GraphicComponent>().Count(x => x.IsTransient);
            if (transientCount > 0) blockers.Add("TransientObjects");
            if (Simulator.State is not (SimulationState.Init or SimulationState.Ready or SimulationState.Stopped))
                blockers.Add("SimulatorActive");
            if (Simulator.CurrentTime != 0) blockers.Add("SimulationResultsMayExist");
            // Project.IsDirty does not cover every document/editor buffer or controller data.
            blockers.Add("EditorBuffersNotVerified");
            return new
            {
                projectId = project.UniqueId.ToString(), name = project.Name,
                projectType = project.GetType().Name, projectFile = project.FileInfo?.FullName,
                isActive = ReferenceEquals(Project.ActiveProject, project), isDirty = project.IsDirty,
                readOnly = project.ReadOnly, stationId = station?.UniqueId.ToString(),
                controllerCount = station?.VirtualControllers.Count, transientObjectCount = transientCount,
                controllerDataStatus = station?.VirtualControllers.Count == 0 ? "NotApplicable" : "Unknown",
                closeAssessment = "RequiresManualReview", closeBlockers = blockers.ToArray()
            };
        }).ToArray(),
        closesProjects = false, editorBuffersVerified = false, controllerDataVerified = false,
        timestampUtc = DateTimeOffset.UtcNow
    };

    private static async Task HandleStationLifecycle(HttpListenerContext context, string route)
    {
        var http = context.Request;
        if (http.ContentLength64 <= 0 || http.ContentLength64 > 4096 ||
            !string.Equals(http.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        { await Reply(context, 400, new { error = "Expected application/json body of 1 to 4096 bytes" }); return; }
        StationLifecycleRequest request;
        string json;
        try
        {
            using var reader = new StreamReader(http.InputStream, Encoding.UTF8, false);
            json = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
            request = StationLifecycleRequest.Parse(route, json);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or TimeoutException)
        { await Reply(context, 400, new { error = "Invalid station lifecycle request" }); return; }
        var fingerprint = StationLifecycleRequest.Fingerprint(route, json);
        var existing = Jobs.Existing(request.RequestId, fingerprint);
        if (existing != null)
        {
            if (existing == JobAdmission.Existing) await Reply(context, 202, new { jobId = request.RequestId });
            else await Reply(context, 409, new { error = "Request ID reused with different operation or body" });
            return;
        }
        if (Interlocked.Increment(ref pending) > QueueLimit)
        {
            Interlocked.Decrement(ref pending);
            await Reply(context, 503, new { error = "Queue full" }); return;
        }
        var admission = Jobs.Admit(request.RequestId, fingerprint, DateTimeOffset.UtcNow);
        if (admission != JobAdmission.Created)
        {
            Interlocked.Decrement(ref pending);
            if (admission == JobAdmission.Existing) await Reply(context, 202, new { jobId = request.RequestId });
            else await Reply(context, admission == JobAdmission.Conflict ? 409 : 503,
                new { error = admission == JobAdmission.Conflict ? "Request ID reused with different operation or body" : "Job capacity full" });
            return;
        }
        Queue.Enqueue((route, new SceneRequest("", null, null, null, null, null, Lifecycle: request), null, null, null, null));
        await Reply(context, 202, new { jobId = request.RequestId });
    }

    private static async Task RunStationLifecycle(string route, StationLifecycleRequest request)
    {
        Jobs.Start(request.RequestId);
        bool invoked = false;
        try
        {
            object result = route == "/api/station/open"
                ? await OpenStation(request, () => invoked = true)
                : SaveStationToNewFile(route, request, () => invoked = true);
            Jobs.Finish(request.RequestId, result, null, false, DateTimeOffset.UtcNow);
        }
        catch (SceneConflictException ex) when (!invoked)
        { Jobs.Finish(request.RequestId, null, ex.Message, false, DateTimeOffset.UtcNow); }
        catch
        {
            Jobs.Finish(request.RequestId, null, invoked
                ? "Station lifecycle operation may have taken effect; inspect projects and test files before retry"
                : "Station lifecycle preconditions or file access failed; inspect projects and test files",
                invoked, DateTimeOffset.UtcNow);
        }
    }

    private static void RequireInactiveSimulator()
    {
        if (Simulator.State is not (SimulationState.Init or SimulationState.Ready or SimulationState.Stopped))
            throw new SceneConflictException("Station lifecycle requires an inactive simulator");
    }

    private static object SaveStationToNewFile(string route, StationLifecycleRequest request, Action markInvoked)
    {
        var station = Station.ActiveStation ?? throw new SceneConflictException("No active station");
        RequireEditableStation(station, request.StationId!);
        if (!string.Equals(station.FileInfo?.FullName, request.ExpectedStationFile, StringComparison.OrdinalIgnoreCase))
            throw new SceneConflictException("Active station file changed; refresh projects and status");
        foreach (var controller in station.VirtualControllers)
        {
            var state = ObserveController(controller);
            if (!state.Available || state.Rapid != "Stopped" || state.MotorsOn != false)
                throw new SceneConflictException("Station lifecycle requires confirmed stopped RAPID and MotorsOff for every station controller");
        }
        var originalFile = station.FileInfo?.FullName;
        var originalDirty = station.IsDirty;
        // A request-owned directory also prevents an expired job from overwriting its prior result.
        var directory = Path.Combine(TestStationRoot, request.RequestId);
        var destination = Path.Combine(directory, "API_Core_Test_" + request.Name + ".rsstn");
        RequireLocalTestPath(destination);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new SceneConflictException("Request destination already exists; inspect test files before using a new request ID");
        markInvoked();
        Directory.CreateDirectory(directory);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination exists");
        if (route == "/api/station/copy") station.SaveCopyAs(destination, false);
        else station.SaveAs(destination);
        if (!ReferenceEquals(Station.ActiveStation, station) || !File.Exists(destination))
            throw new InvalidOperationException("Station save outcome must be inspected");
        if (route == "/api/station/copy")
        {
            if (!string.Equals(station.FileInfo?.FullName, originalFile, StringComparison.OrdinalIgnoreCase) || station.IsDirty != originalDirty)
                throw new InvalidOperationException("Copy changed source state");
        }
        else if (!string.Equals(station.FileInfo?.FullName, destination, StringComparison.OrdinalIgnoreCase) || station.IsDirty)
            throw new InvalidOperationException("Save As did not update station file");
        return new
        {
            stationId = station.UniqueId.ToString(), operation = route, stationFile = destination,
            sha256 = HashStationFile(destination), activeStationFile = station.FileInfo?.FullName,
            stationDirty = station.IsDirty, sourceWasDirty = originalDirty, saved = true,
            controllerCount = station.VirtualControllers.Count,
            objectIdsRegenerated = false, controllerSystemsCopied = false, controllerDataSaved = false
        };
    }

    private static async Task<object> OpenStation(StationLifecycleRequest request, Action markInvoked)
    {
        RequireInactiveSimulator();
        if (Project.OpenProjects.Count != 0 || Project.ActiveProject != null || Simulator.CurrentTime != 0)
            throw new SceneConflictException("Opening requires no open projects and no simulation time to preserve");
        var path = RequireLocalTestPath(request.StationFile!);
        if (!File.Exists(path) || !string.Equals(HashStationFile(path), request.ExpectedSha256, StringComparison.Ordinal))
            throw new SceneConflictException("Expected test station file and SHA-256 must match");
        if (SynchronizationContext.Current == null) throw new InvalidOperationException("Missing UI context");
        markInvoked();
        // Do not call VirtualController.StartAsync or any program/motor command.
        // Host/controller startup effects still require the caller's agreed scenario.
        var station = await Station.LoadAsync(path, false);
        if (Project.OpenProjects.Count != 1 || !Project.OpenProjects.Contains(station))
            throw new InvalidOperationException("Open project set changed during load");
        Project.ActiveProject = station;
        OpenTestStationView(station);
        return new
        {
            stationId = station.UniqueId.ToString(), stationFile = station.FileInfo?.FullName,
            stationDirty = station.IsDirty, opened = true, controllerStartupAcknowledged = true,
            controllers = ReadControllerStates(station), simulationState = Simulator.State.ToString(),
            mappings = station.VirtualControllers.Select(controller => new
            {
                controllerId = controller.UniqueId.ToString(), mappingState = controller.MappingState.ToString(),
                systemState = controller.SystemState.ToString(),
                mechanicalUnits = controller.MechanicalUnits.Select(unit => new
                { name = unit.Name, robotId = unit.Mechanism?.UniqueId.ToString() }).ToArray()
            }).ToArray(),
            note = "Inspect mapping, RAPID and motors before any edit; loading is not proof of stopped/off state"
        };
    }

    private static string HashStationFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string RequireLocalTestPath(string path)
    {
        try { return TestStationFilePolicy.Validate(TestStationRoot, path); }
        catch (ArgumentException) { throw new SceneConflictException("Use a local API_Core_Test_ .rsstn beneath the API test station directory, without links or streams"); }
    }
}
