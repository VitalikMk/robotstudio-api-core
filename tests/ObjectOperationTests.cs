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
        var deletion = """{"stationId":"s","expectedStationFile":"C:\\test\\a.rsstn","objectId":"ID","creationRequestId":"CREATION"}"""
            .Replace("ID", d).Replace("CREATION", id);
        var deleted = MutationRequest.Parse("/api/objects/delete", deletion, childId.Replace("-", "")).Scene!.Deletion!;
        if (deleted.CreationRequestId != id || deleted.ObjectId != a) throw new Exception("Part deletion lost its creation identity");
        foreach (var invalid in new[] { "{}", "[]", deletion.Replace(d, Guid.Empty.ToString()), deletion.Replace(id, id.ToUpperInvariant()),
            deletion.Replace("\"stationId\":", "\"stationId\":\"other\",\"stationId\":"),
            deletion.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"cascade\":true"),
            deletion.Replace("\"creationRequestId\":\"" + id + "\"", "\"creationRequestId\":null"),
            deletion.Replace("\"creationRequestId\":\"" + id + "\"", "\"creationRequestId\":\"" + d + "\""),
            deletion.Replace("\"expectedStationFile\":\"C:\\\\test\\\\a.rsstn\"", "\"expectedStationFile\":null"),
            deletion.Replace(",\"creationRequestId\":\"" + id + "\"", "") })
            Reject(() => MutationRequest.Parse("/api/objects/delete", invalid, id));
        Reject(() => MutationRequest.Parse("/api/objects/delete", deletion, null));
        foreach (var (method, origin, supplied, expected) in new[] {
            ("POST", (string?)null, "t", 200), ("GET", null, "t", 405), ("DELETE", null, "t", 405),
            ("POST", "http://example.test", "t", 403), ("POST", null, "bad", 401) })
            if (RequestPolicy.Check(method, "/api/objects/delete", "127.0.0.1:8766", origin, supplied, "t") != expected)
                throw new Exception("Part deletion method/auth policy failed");

        var sourceStation = Guid.NewGuid().ToString("B");
        foreach (var route in new[] { "/api/parts/box", "/api/parts/primitive", "/api/parts/import-cad" })
            if (PartProvenance.Read("1", sourceStation, d, id, route, sourceStation.ToUpperInvariant(), a) is not { CreationRequestId: var creator } || creator != id)
                throw new Exception("Supported creation provenance rejected");
        (string? Schema, string Station, string Object, string Request, string Route)[] badMarkers = [
            (null, sourceStation, d, id, "/api/parts/box"),
            ("2", sourceStation, d, id, "/api/parts/box"), ("1", Guid.NewGuid().ToString(), d, id, "/api/parts/box"),
            ("1", sourceStation, childId, id, "/api/parts/box"), ("1", sourceStation, "invalid", id, "/api/parts/box"),
            ("1", sourceStation, d, id.ToUpperInvariant(), "/api/parts/box"), ("1", sourceStation, d, d, "/api/parts/box"),
            ("1", sourceStation, d, id, "/api/tools"), ("1", sourceStation, d, id, "manual") ];
        foreach (var marker in badMarkers)
            if (PartProvenance.Read(marker.Schema, marker.Station, marker.Object, marker.Request, marker.Route, sourceStation, a) != null)
                throw new Exception("Foreign, copied or malformed Part provenance accepted");
        var validProvenance = new PartProvenance(id, "/api/parts/box");
        var creatorJob = new JobSnapshot(id, "done", new { stationId = sourceStation, objectId = d }, null, false, "/api/parts/box");
        if (!validProvenance.MatchesCompletedCreation(creatorJob, sourceStation, a) ||
            !validProvenance.MatchesCompletedCreation(creatorJob with { Result = JsonSerializer.SerializeToElement(creatorJob.Result) }, sourceStation, a))
            throw new Exception("Original or deserialized completed creation evidence rejected");
        foreach (var invalid in new JobSnapshot?[] { null, creatorJob with { Status = "failed" }, creatorJob with { Status = "running" },
            creatorJob with { OutcomeUncertain = true }, creatorJob with { JobId = childId.Replace("-", "") },
            creatorJob with { Route = "/api/tools" }, creatorJob with { Result = null }, creatorJob with { Result = "not-a-result" },
            creatorJob with { Result = new { stationId = Guid.NewGuid(), objectId = d } },
            creatorJob with { Result = new { stationId = sourceStation, objectId = childId } } })
            if (validProvenance.MatchesCompletedCreation(invalid, sourceStation, a))
                throw new Exception("Missing, failed, uncertain or foreign creation evidence accepted for deletion");
        Console.WriteLine("Passed object routing/auth, placement/reachability, static attachment schemas/forests, Part deletion schema and provenance identity checks. Native SDK behavior is not exercised.");
    }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is FormatException or JsonException) { return; }
        throw new Exception("Invalid object operation accepted");
    }
}
