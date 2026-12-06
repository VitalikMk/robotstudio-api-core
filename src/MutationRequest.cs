using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record MutationRequest(string RequestId, string Route, string Json, SceneRequest? Scene = null,
    RobotImportRequest? Robot = null, SimulationRequest? Simulation = null, StationLifecycleRequest? Lifecycle = null)
{
    internal static bool IsId(string? id) => id != null && Guid.TryParseExact(id, "N", out _) && id == id.ToLowerInvariant();
    internal static MutationRequest Parse(string route, string json, string? header)
    {
        string? bodyId = null;
        SceneRequest? scene = null;
        RobotImportRequest? robot = null;
        SimulationRequest? simulation = null;
        StationLifecycleRequest? lifecycle = null;
        if (route == "/api/robots") bodyId = (robot = RobotImportRequest.Parse(json)).RequestId;
        else if (route is "/api/simulation/start" or "/api/simulation/stop") bodyId = (simulation = SimulationRequest.Parse(json)).RequestId;
        else if (StationLifecycleRequest.IsRoute(route)) bodyId = (lifecycle = StationLifecycleRequest.Parse(route, json)).RequestId;
        else if (route == "/api/station/create-test")
        { if (json.Length != 0) throw new FormatException("Test station creation requires an empty body"); }
        else scene = SceneRequestParser.Parse(route, json);
        var id = bodyId ?? header;
        if (!IsId(id) || (header != null && header != id)) throw new FormatException("Expected a matching request ID");
        return new(id!, route, json, scene, robot, simulation, lifecycle);
    }
}
