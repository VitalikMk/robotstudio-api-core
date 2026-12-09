using System.Text.Json;

namespace RobotStudioApiCore;

internal static class ModelRequestJson
{
    internal static void Fields(JsonElement root, params string[] fields)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
            if (!fields.Contains(field.Name) || !seen.Add(field.Name)) throw new FormatException();
        if (!seen.SetEquals(fields)) throw new FormatException();
    }
    internal static string Text(JsonElement root, string key, int max = 128)
    {
        if (!root.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > max) throw new FormatException();
        return item.GetString()!;
    }
    internal static Guid Id(JsonElement root, string key) => Guid.TryParse(Text(root, key, 38), out var id) ? id : throw new FormatException();
    internal static string? ExpectedFile(JsonElement root) => root.GetProperty("expectedStationFile").ValueKind == JsonValueKind.Null
        ? null : Text(root, "expectedStationFile", 1024);
    internal static double[] Vector(JsonElement root, string key)
    {
        var value = root.GetProperty(key);
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3) throw new FormatException();
        return value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var n) &&
            double.IsFinite(n) && Math.Abs(n) <= 10000 ? n : throw new FormatException()).ToArray();
    }
    internal static CoordinatePose Pose(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var reference = Text(root, "reference", 16);
        if (reference is not ("world" or "frame")) throw new FormatException();
        Fields(root, reference == "world" ? ["reference", "translation", "rotation"] : ["reference", "frameId", "translation", "rotation"]);
        return new(reference, reference == "frame" ? Id(root, "frameId") : null, Vector(root, "translation"), Vector(root, "rotation"));
    }
}

internal sealed record PlacementRequest(string StationId, string? ExpectedStationFile, Guid ObjectId, CoordinatePose Pose, bool MoveAttachedChildren = false)
{
    internal static PlacementRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var optedIn = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("moveAttachedChildren", out _);
        ModelRequestJson.Fields(root, optedIn ? ["stationId", "expectedStationFile", "objectId", "pose", "moveAttachedChildren"]
            : ["stationId", "expectedStationFile", "objectId", "pose"]);
        if (optedIn && root.GetProperty("moveAttachedChildren").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new FormatException();
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.ExpectedFile(root),
            ModelRequestJson.Id(root, "objectId"), ModelRequestJson.Pose(root.GetProperty("pose")), optedIn && root.GetProperty("moveAttachedChildren").GetBoolean());
    }
}

internal sealed record AttachmentRequest(string StationId, string? ExpectedStationFile, Guid? ParentId = null,
    Guid? ChildId = null, string? Mode = null, CoordinatePose? Offset = null, Guid? AttachmentId = null)
{
    internal static AttachmentRequest Parse(string route, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        if (route == "/api/attachments/detach")
        {
            ModelRequestJson.Fields(root, "stationId", "expectedStationFile", "attachmentId");
            return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.ExpectedFile(root),
                AttachmentId: ModelRequestJson.Id(root, "attachmentId"));
        }
        if (route != "/api/attachments") throw new FormatException();
        var mode = ModelRequestJson.Text(root, "mode", 16);
        if (mode is not ("keepWorld" or "mount")) throw new FormatException();
        ModelRequestJson.Fields(root, mode == "mount" ? ["stationId", "expectedStationFile", "parentId", "childId", "mode", "offset"]
            : ["stationId", "expectedStationFile", "parentId", "childId", "mode"]);
        var parent = ModelRequestJson.Id(root, "parentId");
        var child = ModelRequestJson.Id(root, "childId");
        if (parent == child) throw new FormatException();
        CoordinatePose? offset = null;
        if (mode == "mount")
        {
            var value = root.GetProperty("offset");
            ModelRequestJson.Fields(value, "translation", "rotation");
            offset = new("attachmentParent", null, ModelRequestJson.Vector(value, "translation"), ModelRequestJson.Vector(value, "rotation"));
        }
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.ExpectedFile(root), parent, child, mode, offset);
    }
}

internal static class StaticAttachmentGraph
{
    // A forest: one parent per child, no cycles, bounded work even for corrupt input.
    internal static HashSet<Guid> Descendants(Guid root, IEnumerable<(Guid Parent, Guid Child)> source)
    {
        var edges = source.Take(65).ToArray();
        if (edges.Length > 64) throw new ArgumentException("At most 64 static attachments are supported");
        var parents = new Dictionary<Guid, Guid>();
        foreach (var (parent, child) in edges)
            if (parent == child || !parents.TryAdd(child, parent)) throw new ArgumentException("Attachment child must have one distinct parent");
        foreach (var child in parents.Keys)
        {
            var seen = new HashSet<Guid> { child };
            var current = child;
            while (parents.TryGetValue(current, out current))
                if (!seen.Add(current)) throw new ArgumentException("Attachment cycles are unsupported");
        }
        var result = new HashSet<Guid> { root };
        bool changed;
        do
        {
            changed = false;
            foreach (var (parent, child) in edges)
                if (result.Contains(parent)) changed |= result.Add(child);
        } while (changed);
        return result;
    }
}

internal sealed record ReachabilityRequest(string StationId, string? ExpectedStationFile, Guid RobotId, Guid TaskId,
    Guid TargetId, Guid ToolId, Guid WorkObjectId, bool IncludeTurns)
{
    internal static ReachabilityRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        ModelRequestJson.Fields(root, "stationId", "expectedStationFile", "robotId", "taskId", "targetId", "toolId", "workobjectId", "includeTurns");
        var turns = root.GetProperty("includeTurns");
        if (turns.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new FormatException();
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.ExpectedFile(root),
            ModelRequestJson.Id(root, "robotId"), ModelRequestJson.Id(root, "taskId"), ModelRequestJson.Id(root, "targetId"),
            ModelRequestJson.Id(root, "toolId"), ModelRequestJson.Id(root, "workobjectId"), turns.GetBoolean());
    }
}
