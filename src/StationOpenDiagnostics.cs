using System.IO;
using System.Text.Json;

namespace RobotStudioApiCore;

internal static class StationOpenDiagnostics
{
    // Local diagnostics only: exception types/HResults/stacks, never messages,
    // request bodies, tokens or headers. Failure to log does not mask the SDK error.
    internal static bool TryWrite(string directory, string requestId, Exception exception)
    {
        if (!Guid.TryParseExact(requestId, "N", out _) || requestId != requestId.ToLowerInvariant()) return false;
        try
        {
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
            var chain = new List<object>();
            for (Exception? current = exception; current != null && chain.Count < 8; current = current.InnerException)
            {
                var stack = current.StackTrace;
                if (stack?.Length > 12000) stack = stack[..12000];
                chain.Add(new { exceptionType = current.GetType().FullName, hResult = current.HResult, stackTrace = stack });
            }
            using var stream = new FileStream(Path.Combine(directory, requestId + ".failure.json"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, new { requestId, timestampUtc = DateTimeOffset.UtcNow, exceptions = chain });
            stream.Flush(true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
