using System.Text.Json;
using System.IO;

namespace RobotStudioApiCore;

internal sealed record JobSnapshot(string JobId, string Status, object? Result, string? Error, bool OutcomeUncertain,
    string Route = "", string Stage = "queued", object? Observation = null, bool Recovered = false,
    string? Request = null, string? ExceptionType = null, int? HResult = null);
internal enum JobAdmission { Created, Existing, Conflict, Full, Unavailable }

// Persist admission and running state BEFORE SDK calls. Never resume interrupted work.
// Durable IDs do not expire: capacity exhaustion rejects new writes rather than forgetting IDs.
internal sealed class JobStore : IDisposable
{
    private sealed record Entry(string Fingerprint, JobSnapshot Job, DateTimeOffset? Completed = null, int Version = 1);
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly int limit;
    private readonly TimeSpan retention;
    private readonly string? directory;
    private FileStream? owner;
    internal string? PersistenceError { get; private set; }
    internal bool IsDurable => directory != null && PersistenceError == null;

    internal JobStore(int limit, TimeSpan retention, string? directory = null)
    {
        this.limit = limit;
        this.retention = retention;
        this.directory = directory;
        if (directory == null) return;
        try
        {
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Journal is a link");
            owner = new FileStream(Path.Combine(directory, "owner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (entries.Count >= limit || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || new FileInfo(file).Length > 4 * 1024 * 1024)
                    throw new IOException("Invalid journal record");
                var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(file)) ?? throw new IOException("Invalid journal record");
                if (entry.Version != 1 || entry.Job == null || string.IsNullOrEmpty(entry.Fingerprint) || !MutationRequest.IsId(entry.Job.JobId) ||
                    Path.GetFileName(file) != entry.Job.JobId + ".json" ||
                    entry.Job.Status is not ("queued" or "running" or "done" or "failed")) throw new IOException("Invalid journal record");
                entries.Add(entry.Job.JobId, entry);
            }
            foreach (var pair in entries.ToArray())
            {
                if (pair.Value.Job.Status is not ("queued" or "running")) continue;
                var interrupted = pair.Value.Job.Status == "running";
                Save(pair.Key, pair.Value with { Job = pair.Value.Job with {
                    Status = "failed", Recovered = true, OutcomeUncertain = interrupted,
                    Error = interrupted ? "Process ended during operation; inspect recorded and actual state. Work was not resumed."
                        : "Process ended before execution. Work was not resumed." }, Completed = DateTimeOffset.UtcNow });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { PersistenceError = "Job journal unavailable; station mutations are disabled"; }
    }

    internal JobAdmission? Existing(string id, string fingerprint)
    {
        lock (gate) return entries.TryGetValue(id, out var e)
            ? e.Fingerprint == fingerprint ? JobAdmission.Existing : JobAdmission.Conflict : null;
    }

    internal JobAdmission Admit(string id, string fingerprint, DateTimeOffset now, string route = "", string? request = null)
    {
        lock (gate)
        {
            if (PersistenceError != null) return JobAdmission.Unavailable;
            if (directory == null)
                foreach (var old in entries.Where(x => x.Value.Completed is { } completed && now - completed >= retention).Select(x => x.Key).ToArray()) entries.Remove(old);
            if (entries.TryGetValue(id, out var existing)) return existing.Fingerprint == fingerprint ? JobAdmission.Existing : JobAdmission.Conflict;
            if (entries.Count >= limit) return JobAdmission.Full;
            if (directory != null && !MutationRequest.IsId(id)) throw new ArgumentException("Invalid job ID");
            try { Save(id, new(fingerprint, new(id, "queued", null, null, false, route, Request: request))); }
            catch (IOException) { return JobAdmission.Unavailable; }
            return JobAdmission.Created;
        }
    }
    internal void Start(string id) => Update(id, e => e with { Job = e.Job with { Status = "running", Stage = "preconditions" } });
    internal void Checkpoint(string id, string stage, object? observation = null) =>
        Update(id, e => e with { Job = e.Job with { Stage = stage, Observation = observation ?? e.Job.Observation } });
    internal void Finish(string id, object? result, string? error, bool uncertain, DateTimeOffset now,
        string? exceptionType = null, int? hResult = null) =>
        Update(id, e => e with { Job = e.Job with { Status = error == null ? "done" : "failed", Result = result,
            Error = error, OutcomeUncertain = uncertain, ExceptionType = exceptionType, HResult = hResult }, Completed = now });

    private void Update(string id, Func<Entry, Entry> update)
    {
        lock (gate)
        {
            var next = update(entries[id]);
            try { Save(id, next); }
            catch (IOException)
            {
                entries[id] = next with { Job = next.Job with { Status = "failed", OutcomeUncertain = true,
                    Error = "Journal write failed; inspect actual state. Further mutations are disabled." } };
                throw;
            }
        }
    }

    private void Save(string id, Entry entry)
    {
        if (PersistenceError != null) throw new IOException(PersistenceError);
        if (directory != null)
        {
            var temporary = Path.Combine(directory, id + ".tmp");
            try
            {
                var data = JsonSerializer.SerializeToUtf8Bytes(entry);
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                { stream.Write(data); stream.Flush(true); }
                File.Move(temporary, Path.Combine(directory, id + ".json"), true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PersistenceError = "Job journal unavailable; station mutations are disabled";
                throw new IOException(PersistenceError, ex);
            }
        }
        entries[id] = entry;
    }

    internal JobSnapshot? Get(string id) { lock (gate) return entries.TryGetValue(id, out var e) ? e.Job : null; }
    public void Dispose() => owner?.Dispose();
}
