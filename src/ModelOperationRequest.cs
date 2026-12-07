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
    internal static CoordinatePose Pose(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var reference = Text(root, "reference", 16);
        if (reference is not ("world" or "frame")) throw new FormatException();
        Fields(root, reference == "world" ? ["reference", "translation", "rotation"] : ["reference", "frameId", "translation", "rotation"]);
        double[] Vector(string key)
        {
            var value = root.GetProperty(key);
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3) throw new FormatException();
            return value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var n) &&
                double.IsFinite(n) && Math.Abs(n) <= 10000 ? n : throw new FormatException()).ToArray();
        }
        return new(reference, reference == "frame" ? Id(root, "frameId") : null, Vector("translation"), Vector("rotation"));
    }
}

internal sealed record PlacementRequest(string StationId, string? ExpectedStationFile, Guid ObjectId, CoordinatePose Pose)
{
    internal static PlacementRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        ModelRequestJson.Fields(root, "stationId", "expectedStationFile", "objectId", "pose");
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.ExpectedFile(root),
            ModelRequestJson.Id(root, "objectId"), ModelRequestJson.Pose(root.GetProperty("pose")));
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
