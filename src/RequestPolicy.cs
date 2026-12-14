using System.Security.Cryptography;
using System.Text;

namespace RobotStudioApiCore;

// Pure request validation is shared with the offline test executable.
internal static class RequestPolicy
{
    internal static int Check(string method, string route, string? host, string? origin, string? supplied, string expected)
    {
        if (host != "127.0.0.1:8766" || origin != null) return 403;
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(supplied ?? ""), Encoding.UTF8.GetBytes(expected))) return 401;
        if (IsObjectRoute(route)) return method == "GET" ? 200 : 405;
        if (route == "/api/attachments") return method is "GET" or "POST" ? 200 : 405;
        if (route == "/api/attachments/detach") return method == "POST" ? 200 : 405;
        if (route is "/api/objects/place" or "/api/targets/reachability") return method == "POST" ? 200 : 405;
        if (route == "/api/objects/delete") return method == "POST" ? 200 : 405;
        if (route is "/api/targets" or "/api/paths" or "/api/tools" or "/api/grippers" or "/api/workobjects" or "/api/frames") return method is "GET" or "POST" ? 200 : 405;
        if (route is "/api/parts/primitive" or "/api/parts/import-cad") return method == "POST" ? 200 : 405;
        if (route == "/api/station/save") return method == "POST" ? 200 : 405;
        if (StationLifecycleRequest.IsRoute(route)) return method == "POST" ? 200 : 405;
        if (route == "/api/projects") return method == "GET" ? 200 : 405;
        if (route == "/api/controllers/state") return method == "GET" ? 200 : 405;
        if (route == "/api/controllers/add-existing") return method == "POST" ? 200 : 405;
        if (IsPreparedControllerRoute(route)) return method == "GET" ? 200 : 405;
        if (method == "GET" && route is "/api/status" or "/api/objects" or "/api/simulation" or "/api/controllers" or "/api/library/robotware") return 200;
        if (method == "GET" && (route == "/api/library/robots" || IsJobRoute(route) || IsJobStateRoute(route) || IsJointsRoute(route))) return 200;
        if (method == "POST" && route == "/api/robots") return 200;
        if (method == "POST" && route is "/api/simulation/start" or "/api/simulation/stop") return 200;
        if (method == "POST" && route == "/api/station/create-test") return 200;
        if (method == "POST" && route is "/api/parts/box" or "/api/parts/move" or "/api/parts/delete") return 200;
        if (route is "/api/status" or "/api/objects" or "/api/simulation" or "/api/simulation/start" or "/api/simulation/stop" or "/api/station/create-test" or "/api/parts/box" or "/api/parts/move" or "/api/parts/delete" or "/api/library/robots" or "/api/robots" or "/api/controllers" or "/api/library/robotware" || IsJobRoute(route) || IsJobStateRoute(route) || IsJointsRoute(route)) return 405;
        return 404;
    }

    internal static bool IsJobRoute(string route) => route.StartsWith("/api/jobs/", StringComparison.Ordinal) &&
        Guid.TryParseExact(route[10..], "N", out _) && route[10..] == route[10..].ToLowerInvariant();
    internal const string PreparedControllerPrefix = "/api/controllers/prepared/";
    internal static bool IsPreparedControllerRoute(string route) => route.StartsWith(PreparedControllerPrefix, StringComparison.Ordinal) &&
        PreparedControllerFile.IsSourceName(route[PreparedControllerPrefix.Length..]);
    internal static bool IsObjectRoute(string route) => route.StartsWith("/api/objects/", StringComparison.Ordinal) &&
        Guid.TryParse(Uri.UnescapeDataString(route[13..]), out _);
    internal static bool IsJobStateRoute(string route) => route.EndsWith("/state", StringComparison.Ordinal) && IsJobRoute(route[..^6]);
    internal static bool IsJointsRoute(string route)
    {
        const string prefix = "/api/robots/", suffix = "/joints";
        return route.StartsWith(prefix, StringComparison.Ordinal) && route.EndsWith(suffix, StringComparison.Ordinal) &&
            Guid.TryParse(Uri.UnescapeDataString(route[prefix.Length..^suffix.Length]), out _);
    }
}
