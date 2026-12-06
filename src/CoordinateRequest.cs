using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record CoordinatePose(string Reference, Guid? FrameId, double[] Translation, double[] Rotation);
internal sealed record CoordinateRequest(string StationId, string Name, Guid? RobotId, Guid? TaskId,
    CoordinatePose? Pose, CoordinatePose? UserFrame, CoordinatePose? ObjectFrame)
{
    internal static CoordinateRequest Parse(string route, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        bool workobject = route == "/api/workobjects";
        if (!workobject && route != "/api/frames") throw new FormatException();
        static void Fields(JsonElement element, params string[] allowed)
        {
            if (element.ValueKind != JsonValueKind.Object) throw new FormatException();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject())
                if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException();
        }
        static string Text(JsonElement element, string key, int max)
        {
            if (!element.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > max) throw new FormatException();
            return item.GetString()!;
        }
        static Guid Id(JsonElement element, string key) => Guid.TryParse(Text(element, key, 38), out var id) ? id : throw new FormatException();
        static double[] Vector(JsonElement element, string key)
        {
            if (!element.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 3)
                throw new FormatException();
            return item.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var n) &&
                double.IsFinite(n) && Math.Abs(n) <= 10000 ? n : throw new FormatException()).ToArray();
        }
        static CoordinatePose Pose(JsonElement element, bool relativeToUser)
        {
            Fields(element, "reference", "frameId", "translation", "rotation");
            var reference = Text(element, "reference", 16);
            if (relativeToUser ? reference != "user" : reference is not ("world" or "frame")) throw new FormatException();
            bool hasFrame = element.TryGetProperty("frameId", out _);
            if (hasFrame != (reference == "frame")) throw new FormatException();
            return new(reference, hasFrame ? Id(element, "frameId") : null, Vector(element, "translation"), Vector(element, "rotation"));
        }
        Fields(root, workobject ? ["stationId", "name", "robotId", "taskId", "userFrame", "objectFrame"] : ["stationId", "name", "pose"]);
        var name = Text(root, "name", workobject ? 32 : 128);
        var station = Text(root, "stationId", 128);
        if (workobject)
        {
            if (!root.TryGetProperty("userFrame", out var user) || !root.TryGetProperty("objectFrame", out var obj)) throw new FormatException();
            return new(station, name, Id(root, "robotId"), Id(root, "taskId"), null, Pose(user, false), Pose(obj, true));
        }
        if (!root.TryGetProperty("pose", out var pose)) throw new FormatException();
        return new(station, name, null, null, Pose(pose, false), null, null);
    }
}
