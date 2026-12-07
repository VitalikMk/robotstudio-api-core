using System.Text.Json;
using RobotStudioApiCore;

internal static class ObjectOperationTests
{
    internal static void Run()
    {
        const string id = "00112233445566778899aabbccddeeff";
        const string d = "00112233-4455-6677-8899-aabbccddeeff";
        foreach (var suffix in new[] { id, d, "{" + d + "}", "%7B" + d.ToUpperInvariant() + "%7D" })
        {
            var route = "/api/objects/" + suffix;
            if (!RequestPolicy.IsObjectRoute(route) || RequestPolicy.Check("GET", route, "127.0.0.1:8766", null, "t", "t") != 200 ||
                RequestPolicy.Check("POST", route, "127.0.0.1:8766", null, "t", "t") != 405 ||
                RequestPolicy.Check("GET", route, "127.0.0.1:8766", "http://example.test", "t", "t") != 403 ||
                RequestPolicy.Check("GET", route, "127.0.0.1:8766", null, null, "t") != 401)
                throw new Exception("Object route policy failed");
        }
        foreach (var suffix in new[] { "", "bad", id + "/child", id + "/", "../status", id + "%2Fchild" })
            if (RequestPolicy.IsObjectRoute("/api/objects/" + suffix)) throw new Exception("Malformed object route accepted");
        var pose = """{"reference":"world","translation":[0.5,0,0.1],"rotation":[0,0,1.57]}""";
        var json = """{"stationId":"s","expectedStationFile":null,"objectId":"ID","pose":POSE}""".Replace("ID", d).Replace("POSE", pose);
        var relative = json.Replace("\"world\"", "\"frame\",\"frameId\":\"" + id + "\"");
        if (PlacementRequest.Parse(json).ObjectId != Guid.Parse(id) || PlacementRequest.Parse(relative).Pose.FrameId != Guid.Parse(id))
            throw new Exception("Placement request lost fields");
        var reach = """{"stationId":"s","expectedStationFile":null,"robotId":"ID","taskId":"ID","targetId":"ID","toolId":"ID","workobjectId":"ID","includeTurns":false}""".Replace("ID", d);
        if (ReachabilityRequest.Parse(reach).IncludeTurns || !ReachabilityRequest.Parse(reach.Replace("false", "true")).IncludeTurns)
            throw new Exception("Reachability options lost");
        foreach (var (route, valid) in new[] { ("/api/objects/place", json), ("/api/targets/reachability", reach) })
        {
            MutationRequest.Parse(route, valid, id);
            if (RequestPolicy.Check("POST", route, "127.0.0.1:8766", null, "t", "t") != 200 ||
                RequestPolicy.Check("GET", route, "127.0.0.1:8766", null, "t", "t") != 405)
                throw new Exception("Operation policy failed");
            Reject(() => MutationRequest.Parse(route, valid, null));
            foreach (var invalid in new[] { "{}", "[]", valid.Replace("\"stationId\":", "\"stationId\":\"duplicate\",\"stationId\":"),
                valid.Replace("\"expectedStationFile\":null,", ""), valid.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"unknown\":true"),
                valid.Replace(d, "not-an-id"), valid.Replace("null", "false") })
                Reject(() => MutationRequest.Parse(route, invalid, id));
        }
        foreach (var invalid in new[] { json.Replace("\"world\"", "\"user\""), json.Replace("[0.5,0,0.1]", "[0,0]"),
            json.Replace("[0.5,0,0.1]", "[1e999,0,0]"), json.Replace("[0.5,0,0.1]", "[10001,0,0]"),
            json.Replace("\"world\"", "\"world\",\"frameId\":\"" + id + "\""),
            relative.Replace(",\"frameId\":\"" + id + "\"", ""),
            json.Replace("\"rotation\":", "\"rotation\":[0,0,0],\"rotation\":") })
            Reject(() => PlacementRequest.Parse(invalid));
        foreach (var invalid in new[] { reach.Replace("false", "null"), reach.Replace("false", "0"), reach.Replace("false", "\"false\"") })
            Reject(() => ReachabilityRequest.Parse(invalid));
        Console.WriteLine("Passed object-ID routing/auth, placement world/frame and reachability strict request/admission cases.");
    }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is FormatException or JsonException) { return; }
        throw new Exception("Invalid object operation accepted");
    }
}
