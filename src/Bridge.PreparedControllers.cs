using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using System.Xml;
using VirtualController = ABB.Robotics.RobotStudio.Stations.VirtualController;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static string PreparedControllerRoot(string location) => PreparedControllerSource.Root(location,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    // Filesystem-only preflight: usable with no station, constructor, host registration or PC SDK connection.
    private static object InspectPreparedController(string sourceLocation, string sourceDirectory)
    {
        using var source = PreparedControllerFile.Inspect(PreparedControllerRoot(sourceLocation), sourceDirectory,
            allowCloudEntries: sourceLocation == PreparedControllerSource.RobotStudio);
        return new { sourceLocation, sourceDirectory, name = source.Name, expectedSystemId = source.SystemId.ToString("D"),
            declaredRobotWareVersion = source.RobotWareVersion, expectedDescriptorSha256 = source.DescriptorSha256,
            identityVerification = "DescriptorOnly", independenceVerified = false, bootabilityVerified = false,
            robotCompatibilityVerified = false, systemCreated = false, startupRequested = false };
    }

    private static object AddPreparedController(Station station, PreparedControllerRequest request)
    {
        RequireEditableStation(station, request.StationId);
        RequireStationFile(station, request.StationId, request.ExpectedStationFile);
        RequireInactiveSimulator();
        RequireLocalTestPath(request.ExpectedStationFile);
        if (station.ReadOnly || station.IsDirty || Simulator.CurrentTime != 0 || Project.OpenProjects.Count != 1 ||
            !Project.OpenProjects.Contains(station) || station.VirtualControllers.Count != 0 ||
            station.GetAllObjects().OfType<GraphicComponent>().Any(x => x.IsTransient))
            throw new SceneConflictException("Prepared controller registration requires one clean writable controller-free test station and time zero");
        PreparedControllerFile source;
        try { source = PreparedControllerFile.Open(PreparedControllerRoot(request.SourceLocation), request.SourceDirectory,
            request.ExpectedSystemId, request.ExpectedDescriptorSha256, allowCloudEntries: request.SourceLocation == PreparedControllerSource.RobotStudio); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or XmlException)
        { throw new SceneConflictException("Prepared RW6 system directory, descriptor GUID and SHA-256 must match; inspect the retained source"); }
        using (source)
        {
            // The public constructor retains a path; Add registers a host wrapper. No startup or mapping call.
            // Registration is not an Undo transaction: removing a partial wrapper can stop a controller.
            MutationStage("construct-prepared-controller", true);
            var controller = new VirtualController(source.DirectoryPath) { Name = source.Name };
            var initialState = controller.SystemState;
            var initialMapping = controller.MappingState;
            if (!string.IsNullOrEmpty(controller.SystemId))
                throw new InvalidOperationException("Unexpected initialized controller; registration outcome must be inspected");
            controller.Attributes.Add("RobotStudioApiCore.PreparedControllerSchema", "1");
            controller.Attributes.Add("RobotStudioApiCore.PreparedSystemId", source.SystemId.ToString("D"));
            controller.Attributes.Add("RobotStudioApiCore.PreparedDescriptorSha256", request.ExpectedDescriptorSha256);
            MutationStage("register-prepared-controller", true);
            station.VirtualControllers.Add(controller);
            MutationStage("verify-prepared-controller");
            RequireInactiveSimulator();
            if (!ReferenceEquals(Station.ActiveStation, station) || station.ReadOnly || !station.IsDirty ||
                Project.OpenProjects.Count != 1 || !Project.OpenProjects.Contains(station) || station.VirtualControllers.Count != 1 ||
                !ReferenceEquals(station.VirtualControllers.Single(), controller) || !ReferenceEquals(controller.Parent, station) ||
                controller.SystemState != initialState || controller.MappingState != initialMapping ||
                !string.IsNullOrEmpty(controller.SystemId) || controller.MechanicalUnits.Count != 0 || controller.Tasks.Count != 0 ||
                !string.Equals(controller.SystemPath, source.DirectoryPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(station.FileInfo?.FullName, request.ExpectedStationFile, StringComparison.OrdinalIgnoreCase) || Simulator.CurrentTime != 0)
                throw new InvalidOperationException("Prepared controller registration outcome must be inspected");
            return new { stationId = station.UniqueId, controllerId = controller.UniqueId, name = controller.Name,
                systemId = controller.SystemId, systemPath = controller.SystemPath, systemState = controller.SystemState.ToString(),
                mappingState = controller.MappingState.ToString(), declaredSystemId = source.SystemId.ToString("D"),
                declaredRobotWareVersion = source.RobotWareVersion, descriptorSha256 = request.ExpectedDescriptorSha256,
                sourceLocation = request.SourceLocation, identityVerification = "DescriptorOnly", registered = true, systemCreated = false,
                startupRequested = false, mappingRequested = false, saved = false, stationDirty = station.IsDirty };
        }
    }
}
