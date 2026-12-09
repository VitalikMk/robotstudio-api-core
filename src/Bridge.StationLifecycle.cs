using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;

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
        // Request-owned files remain protected even if journal data is lost outside the API.
        var directory = Path.Combine(TestStationRoot, request.RequestId);
        var destination = Path.Combine(directory, "API_Core_Test_" + request.Name + ".rsstn");
        RequireLocalTestPath(destination);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new SceneConflictException("Request destination already exists; inspect test files before using a new request ID");
        markInvoked();
        Directory.CreateDirectory(directory);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination exists");
        MutationStage(route == "/api/station/copy" ? "save-copy" : "save-as", true);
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
        MutationStage("hash-saved-file");
        return new
        {
            stationId = station.UniqueId.ToString(), operation = route, stationFile = destination,
            sha256 = StationFileHash.Compute(destination), activeStationFile = station.FileInfo?.FullName,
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
        var path = RequireStationOpenPath(request.StationFile!);
        if (!File.Exists(path) || !string.Equals(StationFileHash.Compute(path), request.ExpectedSha256, StringComparison.Ordinal))
            throw new SceneConflictException("Expected station file and SHA-256 must match");
        if (SynchronizationContext.Current == null) throw new InvalidOperationException("Missing UI context");
        // Do not call VirtualController.StartAsync or any program/motor command.
        // Host/controller startup effects still require the caller's agreed scenario.
        try
        {
            object? hostInitialization = null;
            if (request.InitializeHost)
            {
                hostInitialization = await InitializeHostForStationOpen(request.RequestId);
                // Host dispatch yielded to the UI. Recheck the input and empty host
                // before the single SDK load, even if initialization succeeded.
                RequireInactiveSimulator();
                if (Project.OpenProjects.Count != 0 || Project.ActiveProject != null || Simulator.CurrentTime != 0 ||
                    !string.Equals(RequireStationOpenPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(StationFileHash.Compute(path), request.ExpectedSha256, StringComparison.Ordinal))
                    throw new InvalidOperationException("Station open preconditions changed during host initialization");
            }
            markInvoked();
            var station = await Station.LoadAsync(path, request.ReadOnly);
            if (Station.IsLoading || !Project.OpenProjects.Contains(station) ||
                !string.Equals(station.FileInfo?.FullName, path, StringComparison.OrdinalIgnoreCase) ||
                (request.ReadOnly && !station.ReadOnly))
                throw new InvalidOperationException("Loaded station identity or requested read-only mode changed");
            // A saved robot station may legitimately load library projects. Accept
            // only actual library references from that station, never arbitrary work.
            var expectedProjects = new HashSet<Project>(ReferenceEqualityComparer.Instance) { station };
            foreach (var component in station.GetAllObjects().OfType<GraphicComponent>())
                if (component.Library is { } library) expectedProjects.Add(library);
            if (Project.OpenProjects.Any(p => !expectedProjects.Contains(p) || (!ReferenceEquals(p, station) && !p.ReadOnly)))
                throw new InvalidOperationException("Open project set changed during load");
            MutationStage("verify-loaded-station-file");
            if (!string.Equals(StationFileHash.Compute(path), request.ExpectedSha256, StringComparison.Ordinal))
                throw new InvalidOperationException("Station file changed during load");
            MutationStage("activate-loaded-station", true);
            Project.ActiveProject = station;
            MutationStage("open-loaded-station-view", true);
            OpenTestStationView(station);
            return new
            {
                stationId = station.UniqueId.ToString(), stationFile = station.FileInfo?.FullName,
                stationDirty = station.IsDirty, opened = true, controllerStartupAcknowledged = true,
                readOnly = station.ReadOnly, sha256 = request.ExpectedSha256,
                hostInitialization,
                openedProjectIds = Project.OpenProjects.Select(p => p.UniqueId).ToArray(),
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
        catch (Exception ex)
        {
            StationOpenDiagnostics.TryWrite(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RobotStudioApiCore", "Diagnostics", "StationOpen"), request.RequestId, ex);
            throw;
        }
    }

    private static async Task<object> InitializeHostForStationOpen(string requestId)
    {
        // Explicit opt-in only. Reuse the already supported cold-creation path;
        // never invoke private services, close pre-existing work, or retry a load.
        var creation = await CreateTestStation(requestId);
        var station = Station.ActiveStation;
        var expectedFile = Path.Combine(TestStationRoot, requestId, "API_Core_Test_" + requestId + ".rsstn");
        if (station == null || Station.IsLoading || Project.OpenProjects.Count != 1 ||
            !ReferenceEquals(Project.ActiveProject, station) || !Project.OpenProjects.Contains(station) ||
            !string.Equals(station.FileInfo?.FullName, expectedFile, StringComparison.OrdinalIgnoreCase) ||
            station.ReadOnly || station.IsDirty || station.VirtualControllers.Count != 0 ||
            station.GraphicComponents.Count != 0 || station.Attachments.Count != 0 ||
            Simulator.State != SimulationState.Ready || Simulator.CurrentTime != 0)
            throw new InvalidOperationException("Initialization station is not the unchanged empty station created by this request; left open");
        var stationId = station.UniqueId.ToString();
        MutationStage("close-initialization-station", true);
        // No await between the ownership/clean checks and Close (which does not save).
        station.Close();
        MutationStage("wait-initialization-station-closed");
        if (station.ClosingTask is { } closing) await closing.WaitAsync(TimeSpan.FromSeconds(15));
        MutationStage("verify-host-initialized");
        if (Station.IsLoading || Station.ActiveStation != null || Project.ActiveProject != null || Project.OpenProjects.Count != 0)
            throw new InvalidOperationException("Initialization station did not close completely; no input load attempted");
        return new { method = "RobotStudio.FileNewStation", stationId, stationFile = expectedFile,
            closed = true, filesPreserved = true, creation };
    }

    private static string RequireStationOpenPath(string path)
    {
        try { return StationOpenFilePolicy.Validate(path); }
        catch (ArgumentException) { throw new SceneConflictException("Use an absolute local unprotected .rsstn path, without links, devices or streams"); }
    }

    private static string RequireLocalTestPath(string path)
    {
        try { return TestStationFilePolicy.Validate(TestStationRoot, path); }
        catch (ArgumentException) { throw new SceneConflictException("Use a local API_Core_Test_ .rsstn beneath the API test station directory, without links or streams"); }
    }
}
