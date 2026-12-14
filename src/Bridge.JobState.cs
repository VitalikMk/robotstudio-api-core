using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;
using System.Text.Json;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    // Read-only evidence. Matching names, copied station IDs, or a later save do not prove
    // an interrupted operation completed. Never change a job's outcome or resume its work here.
    private static object ReadJobState(string id)
    {
        var job = Jobs.Get(id) ?? throw new SceneConflictException("Job not found");
        var result = JsonSerializer.SerializeToElement(job.Result);
        var observation = JsonSerializer.SerializeToElement(job.Observation);
        var request = string.IsNullOrEmpty(job.Request) ? JsonSerializer.SerializeToElement((object?)null) : JsonSerializer.Deserialize<JsonElement>(job.Request);
        static string? Text(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object &&
            node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var stationId = Text(request, "stationId") ?? Text(result, "stationId") ?? Text(observation, "stationId");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Collect(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var p in node.EnumerateObject())
                {
                    if (p.Name is "objectId" or "targetId" or "pathId" or "toolId" or "bodyId" or "frameId" or "workobjectId" or "gripperId")
                    { if (p.Value.ValueKind == JsonValueKind.String) ids.Add(p.Value.GetString()!); }
                    else Collect(p.Value);
                }
            else if (node.ValueKind == JsonValueKind.Array) foreach (var child in node.EnumerateArray()) Collect(child);
        }
        Collect(result);
        Collect(request);
        Collect(observation);
        var station = Station.ActiveStation;
        var sameStation = stationId == null ? (bool?)null : station?.UniqueId.ToString() == stationId;
        // Jobs such as create-test have no object IDs to resolve. Avoid touching the
        // SDK object graph when the response cannot use it; this read is not a model refresh.
        var all = sameStation == true && ids.Count != 0
            ? station!.GetAllObjects().ToDictionary(x => x.UniqueId, StringComparer.OrdinalIgnoreCase) : null;
        var objects = ids.OrderBy(x => x, StringComparer.Ordinal).Select(objectId => {
            ProjectObject? obj = null;
            bool? present = all == null ? null : all.TryGetValue(objectId, out obj);
            var pose = obj switch { GraphicComponent component => component.Transform.GlobalMatrix,
                Frame frame => frame.Transform.GlobalMatrix, RsTarget target => target.Transform.GlobalMatrix, _ => (ABB.Robotics.Math.Matrix4?)null };
            return new { objectId, present, name = obj?.Name, type = obj?.GetType().Name,
                parentId = obj?.Parent?.UniqueId, hasGeometry = (obj as Part)?.HasGeometry,
                pose = pose.HasValue ? CoordinateSnapshot(pose.Value, "world") : null };
        }).ToArray();
        string? recordedFile = Text(result, "stationFile");
        if (recordedFile == null && job.Route == "/api/station/open") recordedFile = Text(request, "stationFile");
        if (recordedFile == null && job.Route is "/api/station/create-test" or "/api/station/save-as" or "/api/station/copy")
        {
            var name = job.Route == "/api/station/create-test" ? id : Text(request, "name");
            if (name != null) recordedFile = Path.Combine(TestStationRoot, id, "API_Core_Test_" + name + ".rsstn");
        }
        object? fileEvidence = null;
        if (recordedFile != null)
        {
            try {
                var path = job.Route == "/api/station/open" ? RequireStationOpenPath(recordedFile) : RequireLocalTestPath(recordedFile);
                bool exists = File.Exists(path);
                var hash = exists ? StationFileHash.Compute(path) : null;
                var expected = Text(result, "sha256") ?? (job.Route == "/api/station/open" ? Text(request, "expectedSha256")?.ToUpperInvariant() : null);
                fileEvidence = new { path, exists, sha256 = hash, matchesRecordedHash = expected == null ? (bool?)null : hash == expected };
            }
            catch { fileEvidence = new { available = false, reason = "Recorded station file is outside its operation scope or cannot be read" }; }
        }
        return new { job = JobRepresentation(job), expectedStationId = stationId, activeStationMatches = sameStation,
            observation = ObserveMutation(), objects, file = fileEvidence, timestampUtc = DateTimeOffset.UtcNow,
            completionFromModel = "NotInferred", note = "Read-only evidence; station copies preserve IDs. Job completion does not prove the model is saved or unchanged." };
    }
}
