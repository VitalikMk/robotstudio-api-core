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
        var optedPlacement = json.Replace("\"pose\":", "\"moveAttachedChildren\":true,\"pose\":");
        if (PlacementRequest.Parse(json).MoveAttachedChildren || !PlacementRequest.Parse(optedPlacement).MoveAttachedChildren ||
            PlacementRequest.Parse(optedPlacement.Replace("true", "false")).MoveAttachedChildren)
            throw new Exception("Placement attachment opt-in lost");
        foreach (var invalid in new[] { "null", "0", "\"true\"" })
            Reject(() => PlacementRequest.Parse(optedPlacement.Replace("true", invalid)));
        Reject(() => PlacementRequest.Parse(optedPlacement.Replace("\"moveAttachedChildren\":true", "\"moveAttachedChildren\":true,\"moveAttachedChildren\":false")));

        var childId = "11111111-2222-3333-4444-555555555555";
        var attach = """{"stationId":"s","expectedStationFile":null,"parentId":"PARENT","childId":"CHILD","mode":"keepWorld"}"""
            .Replace("PARENT", d).Replace("CHILD", childId);
        var mount = attach.Replace("\"keepWorld\"", "\"mount\",\"offset\":{\"translation\":[0.1,0,0.2],\"rotation\":[0,0,1.57]}");
        var detach = """{"stationId":"s","expectedStationFile":null,"attachmentId":"ID"}""".Replace("ID", d);
        if (AttachmentRequest.Parse("/api/attachments", attach).Offset != null ||
            AttachmentRequest.Parse("/api/attachments", mount).Offset?.Translation[2] != 0.2 ||
            AttachmentRequest.Parse("/api/attachments/detach", detach).AttachmentId != Guid.Parse(d))
            throw new Exception("Attachment request lost fields");
        foreach (var (route, valid) in new[] { ("/api/attachments", attach), ("/api/attachments", mount), ("/api/attachments/detach", detach) })
        {
            MutationRequest.Parse(route, valid, id);
            Reject(() => MutationRequest.Parse(route, valid, null));
            Reject(() => MutationRequest.Parse(route, valid, id.ToUpperInvariant()));
            if (RequestPolicy.Check("POST", route, "127.0.0.1:8766", null, "t", "t") != 200 ||
                RequestPolicy.Check("POST", route, "127.0.0.1:8766", null, null, "t") != 401 ||
                RequestPolicy.Check("POST", route, "127.0.0.1:8766", "http://example.test", "t", "t") != 403 ||
                RequestPolicy.Check("DELETE", route, "127.0.0.1:8766", null, "t", "t") != 405)
                throw new Exception("Attachment method/auth policy failed");
            foreach (var invalid in new[] { "[]", "{}", valid.Replace("\"stationId\":", "\"stationId\":\"duplicate\",\"stationId\":"),
                valid.Replace("\"expectedStationFile\":null,", ""), valid.Replace(d, "invalid"),
                valid.Replace("null", "false"), valid.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"unknown\":true") })
                Reject(() => MutationRequest.Parse(route, invalid, id));
        }
        if (RequestPolicy.Check("GET", "/api/attachments", "127.0.0.1:8766", null, "t", "t") != 200 ||
            RequestPolicy.Check("GET", "/api/attachments/detach", "127.0.0.1:8766", null, "t", "t") != 405)
            throw new Exception("Attachment inventory method policy failed");
        foreach (var invalid in new[] { attach.Replace(childId, d), attach.Replace("keepWorld", "unknown"), attach.Replace("keepWorld", "mount"),
            mount.Replace("mount", "keepWorld"), mount.Replace("[0.1,0,0.2]", "[0,0]"), mount.Replace("[0.1,0,0.2]", "[true,0,0]"),
            mount.Replace("[0.1,0,0.2]", "[1e999,0,0]"), mount.Replace("[0.1,0,0.2]", "[10001,0,0]"),
            mount.Replace("\"rotation\":", "\"rotation\":[0,0,0],\"rotation\":") })
            Reject(() => AttachmentRequest.Parse("/api/attachments", invalid));

        var a = Guid.Parse(d); var b = Guid.Parse(childId); var c = Guid.NewGuid(); var other = Guid.NewGuid();
        (Guid Parent, Guid Child)[] forest = [(a, b), (b, c), (other, Guid.NewGuid())];
        if (!StaticAttachmentGraph.Descendants(a, forest).SetEquals([a, b, c]) ||
            !StaticAttachmentGraph.Descendants(b, forest).SetEquals([b, c]))
            throw new Exception("Attachment subtree included an unrelated component or lost a descendant");
        foreach (var invalid in new[] { new[] { (a, a) }, new[] { (a, b), (other, b) }, new[] { (a, b), (b, a) },
            new[] { (a, b), (b, c), (c, a) }, Enumerable.Range(0, 65).Select(_ => (Guid.NewGuid(), Guid.NewGuid())).ToArray() })
        {
            try { StaticAttachmentGraph.Descendants(a, invalid); }
            catch (ArgumentException) { continue; }
            throw new Exception("Invalid static attachment graph accepted");
        }
        Console.WriteLine("Passed object routing/auth, placement/reachability, static attachment schemas and bounded forest/subtree checks. Native attachment behavior is not exercised.");
    }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is FormatException or JsonException) { return; }
        throw new Exception("Invalid object operation accepted");
    }
}
