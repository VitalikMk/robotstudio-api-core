using System.Text.Json;

namespace RobotStudioApiCore;

internal sealed record PreparedControllerRequest(string StationId, string ExpectedStationFile,
    string SourceDirectory, Guid ExpectedSystemId, string ExpectedDescriptorSha256, string SourceLocation = PreparedControllerSource.ApiCore)
{
    internal static PreparedControllerRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var hasLocation = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("sourceLocation", out _);
        ModelRequestJson.Fields(root, hasLocation
            ? ["stationId", "expectedStationFile", "sourceDirectory", "expectedSystemId", "expectedDescriptorSha256", "sourceLocation"]
            : ["stationId", "expectedStationFile", "sourceDirectory", "expectedSystemId", "expectedDescriptorSha256"]);
        var location = hasLocation ? ModelRequestJson.Text(root, "sourceLocation", 16) : PreparedControllerSource.ApiCore;
        var source = ModelRequestJson.Text(root, "sourceDirectory", 64);
        var id = ModelRequestJson.Id(root, "expectedSystemId");
        var hash = ModelRequestJson.Text(root, "expectedDescriptorSha256", 64);
        if (!PreparedControllerSource.IsValid(location, source) || id == Guid.Empty ||
            hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c))) throw new FormatException();
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.Text(root, "expectedStationFile", 1024),
            source, id, hash.ToUpperInvariant(), location);
    }
}
