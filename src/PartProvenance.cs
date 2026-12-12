namespace RobotStudioApiCore;

internal sealed record PartProvenance(string CreationRequestId, string CreationRoute)
{
    internal bool MatchesCompletedCreation(JobSnapshot? job, string currentStation, Guid currentObject)
    {
        if (job == null || job.JobId != CreationRequestId || job.Status != "done" || job.OutcomeUncertain || job.Route != CreationRoute)
            return false;
        var result = System.Text.Json.JsonSerializer.SerializeToElement(job.Result);
        bool IsId(string key, Guid expected) => result.ValueKind == System.Text.Json.JsonValueKind.Object &&
            result.TryGetProperty(key, out var item) && item.ValueKind == System.Text.Json.JsonValueKind.String &&
            Guid.TryParse(item.GetString(), out var id) && id == expected;
        return Guid.TryParse(currentStation, out var station) && IsId("stationId", station) && IsId("objectId", currentObject);
    }

    internal static PartProvenance? Read(string? schema, string? station, string? objectId, string? requestId,
        string? route, string currentStation, Guid currentObject)
    {
        if (schema != "1" || !Guid.TryParse(station, out var stationId) || stationId == Guid.Empty ||
            !Guid.TryParse(currentStation, out var expectedStation) || stationId != expectedStation ||
            !Guid.TryParse(objectId, out var partId) || partId == Guid.Empty || partId != currentObject ||
            !MutationRequest.IsId(requestId) || route is not ("/api/parts/box" or "/api/parts/primitive" or "/api/parts/import-cad"))
            return null;
        return new(requestId!, route);
    }
}

internal sealed record PartDeletionRequest(string StationId, string ExpectedStationFile, Guid ObjectId, string CreationRequestId)
{
    internal static PartDeletionRequest Parse(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        ModelRequestJson.Fields(root, "stationId", "expectedStationFile", "objectId", "creationRequestId");
        var id = ModelRequestJson.Id(root, "objectId");
        var creation = ModelRequestJson.Text(root, "creationRequestId", 32);
        if (id == Guid.Empty || !MutationRequest.IsId(creation)) throw new FormatException();
        return new(ModelRequestJson.Text(root, "stationId"), ModelRequestJson.Text(root, "expectedStationFile", 1024), id, creation);
    }
}
