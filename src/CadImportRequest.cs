using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record CadImportRequest(string StationId, string? ExpectedStationFile, string Name,
    string SourceFile, string ExpectedSha256, double ScaleFactor, double[] Translation, double[] Rotation)
{
    internal static CadImportRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        string[] fields = ["stationId", "expectedStationFile", "name", "sourceFile", "expectedSha256",
            "scaleFactor", "coordinateSystem", "translation", "rotation"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
            if (!fields.Contains(field.Name) || !seen.Add(field.Name)) throw new FormatException();
        if (!seen.SetEquals(fields)) throw new FormatException();
        string Text(string key, int max)
        {
            var value = root.GetProperty(key);
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()) ||
                value.GetString()!.Length > max) throw new FormatException();
            return value.GetString()!;
        }
        static double Number(JsonElement value, double min, double max)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var n) ||
                !double.IsFinite(n) || n < min || n > max) throw new FormatException();
            return n;
        }
        double[] Vector(string key)
        {
            var value = root.GetProperty(key);
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3) throw new FormatException();
            return value.EnumerateArray().Select(v => Number(v, -10000, 10000)).ToArray();
        }
        var source = Text("sourceFile", 84);
        if (!CadImportFile.IsSourceName(source) || Text("coordinateSystem", 16) != "world") throw new FormatException();
        var hash = Text("expectedSha256", 64);
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c))) throw new FormatException();
        var expectedFile = root.GetProperty("expectedStationFile").ValueKind == JsonValueKind.Null
            ? null : Text("expectedStationFile", 1024);
        return new(Text("stationId", 128), expectedFile, Text("name", 128), source, hash.ToUpperInvariant(),
            Number(root.GetProperty("scaleFactor"), 0.000001, 1000000), Vector("translation"), Vector("rotation"));
    }
}
