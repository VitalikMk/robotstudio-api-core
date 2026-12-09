using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record StationLifecycleRequest(string RequestId, string? StationId, string? ExpectedStationFile,
    string? Name, string? StationFile, string? ExpectedSha256, bool ReadOnly = false, bool InitializeHost = false)
{
    internal static bool IsRoute(string route) => route is "/api/station/copy" or "/api/station/save-as" or "/api/station/open";

    internal static StationLifecycleRequest Parse(string route, string json)
    {
        if (!IsRoute(route)) throw new FormatException();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException();
        var opening = route == "/api/station/open";
        string[] allowed = opening
            ? ["requestId", "stationFile", "expectedSha256", "acknowledgeControllerStartup", "readOnly", "initializeHost"]
            : ["requestId", "stationId", "expectedStationFile", "name"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
            if (!allowed.Contains(p.Name) || !seen.Add(p.Name)) throw new FormatException();
        string Text(string name, int maximum)
        {
            if (!root.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > maximum) throw new FormatException();
            return item.GetString()!;
        }
        var id = Text("requestId", 32);
        if (!Guid.TryParseExact(id, "N", out _) || id != id.ToLowerInvariant()) throw new FormatException();
        if (opening)
        {
            var hash = Text("expectedSha256", 64);
            if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) ||
                !root.TryGetProperty("acknowledgeControllerStartup", out var consent) || consent.ValueKind != JsonValueKind.True)
                throw new FormatException();
            bool OptionalBoolean(string name)
            {
                if (!root.TryGetProperty(name, out var mode)) return false;
                if (mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new FormatException();
                return mode.GetBoolean();
            }
            return new(id, null, null, null, Text("stationFile", 1024), hash.ToUpperInvariant(),
                OptionalBoolean("readOnly"), OptionalBoolean("initializeHost"));
        }
        var station = Text("stationId", 128);
        if (!root.TryGetProperty("expectedStationFile", out var file)) throw new FormatException();
        var expectedFile = file.ValueKind == JsonValueKind.Null ? null : Text("expectedStationFile", 1024);
        var name = Text("name", 48);
        if (name.Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')))
            throw new FormatException();
        return new(id, station, expectedFile, name, null, null);
    }

    internal static string Fingerprint(string route, string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(route + "\n" + json)));
}
