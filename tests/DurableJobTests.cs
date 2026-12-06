using System.Text.Json;
using RobotStudioApiCore;

internal static class DurableJobTests
{
    internal static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "robotstudio-api-jobs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var done = Guid.NewGuid().ToString("N");
        var queued = Guid.NewGuid().ToString("N");
        var running = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        try
        {
            using (var first = new JobStore(4, TimeSpan.FromHours(1), root))
            {
                if (!first.IsDurable || first.Admit(done, "fp", now, "/api/parts/primitive", "{}") != JobAdmission.Created)
                    throw new Exception("Durable admission failed");
                first.Start(done);
                first.Checkpoint(done, "geometry", new { stationId = "station" });
                first.Finish(done, new { objectId = "part", saved = false }, null, false, now);
                first.Admit(queued, "queued", now);
                first.Admit(running, "running", now);
                first.Start(running);
                first.Checkpoint(running, "save-created-station", new { stationId = "partial" });
                using var secondOwner = new JobStore(4, TimeSpan.FromHours(1), root);
                if (secondOwner.PersistenceError == null || secondOwner.Admit(Guid.NewGuid().ToString("N"), "blocked", now) != JobAdmission.Unavailable)
                    throw new Exception("Concurrent journal ownership was not rejected");
            }
            using (var restored = new JobStore(4, TimeSpan.FromHours(1), root))
            {
                var result = restored.Get(done)!;
                if (!restored.IsDurable || result.Status != "done" || result.OutcomeUncertain ||
                    ((JsonElement)result.Result!).GetProperty("objectId").GetString() != "part" || result.Route != "/api/parts/primitive" ||
                    result.Request != "{}" || restored.Admit(done, "fp", now.AddYears(1)) != JobAdmission.Existing ||
                    restored.Admit(done, "other-route-or-body", now) != JobAdmission.Conflict)
                    throw new Exception("Completed result or durable replay was lost");
                if (restored.Get(queued) is not { Status: "failed", Recovered: true, OutcomeUncertain: false } ||
                    restored.Get(running) is not { Status: "failed", Recovered: true, OutcomeUncertain: true, Stage: "save-created-station" })
                    throw new Exception("Interrupted work was not conservatively recovered");
                var blocked = Guid.NewGuid().ToString("N");
                restored.Admit(blocked, "blocked", now);
                // Force the durable running checkpoint to fail before a simulated SDK effect.
                var blocker = Path.Combine(root, blocked + ".tmp");
                Directory.CreateDirectory(blocker);
                int effects = 0;
                try { restored.Start(blocked); effects++; }
                catch (IOException) { }
                if (effects != 0 || restored.PersistenceError == null ||
                    restored.Admit(Guid.NewGuid().ToString("N"), "another", now) != JobAdmission.Unavailable)
                    throw new Exception("Persistence failure allowed a side effect");
                Directory.Delete(blocker);
            }
            File.WriteAllText(Path.Combine(root, "broken.json"), "{");
            using var broken = new JobStore(5, TimeSpan.FromHours(1), root);
            if (broken.PersistenceError == null || broken.Admit(Guid.NewGuid().ToString("N"), "new", now) != JobAdmission.Unavailable)
                throw new Exception("Corrupt journal was silently reset");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }

        const string id = "00112233445566778899aabbccddeeff";
        if (MutationRequest.Parse("/api/station/create-test", "", id).RequestId != id)
            throw new Exception("Cold creation request ID rejected");
        var scene = "{\"stationId\":\"s\",\"objectId\":\"p\"}";
        if (MutationRequest.Parse("/api/parts/delete", scene, id).RequestId != id)
            throw new Exception("Scene request ID rejected");
        foreach (var invalid in new Action[] {
            () => MutationRequest.Parse("/api/parts/delete", scene, null),
            () => MutationRequest.Parse("/api/parts/delete", scene, id.ToUpperInvariant()),
            () => MutationRequest.Parse("/api/station/create-test", "{}", id),
            () => MutationRequest.Parse("/api/simulation/stop", "{\"requestId\":\"" + id + "\",\"stationId\":\"s\"}", Guid.NewGuid().ToString("N")) })
        {
            try { invalid(); throw new Exception("Invalid mutation envelope accepted"); }
            catch (FormatException) { }
        }
        if (!RequestPolicy.IsJobStateRoute("/api/jobs/" + id + "/state") || RequestPolicy.IsJobStateRoute("/api/jobs/invalid/state") ||
            RequestPolicy.Check("POST", "/api/jobs/" + id + "/state", "127.0.0.1:8766", null, "t", "t") != 405)
            throw new Exception("Job-state route policy failed");
        Console.WriteLine("Passed durable journal recovery, replay, ownership, failure-before-effect and mutation envelope cases.");
    }
}
