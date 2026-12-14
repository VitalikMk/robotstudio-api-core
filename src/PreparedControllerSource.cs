using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RobotStudioApiCore;

// Two named roots, never a caller-provided path or an Installation Manager preference.
internal static class PreparedControllerSource
{
    internal const string ApiCore = "api-core", RobotStudio = "robotstudio";
    internal const string RoutePrefix = "/api/controllers/prepared/";

    internal static bool IsValid(string location, string source) => PreparedControllerFile.IsSourceName(source) &&
        (location == ApiCore || (location == RobotStudio && source.StartsWith("ApiCore", StringComparison.Ordinal)));

    internal static string Root(string location, string localAppData, string documents)
    {
        var parent = location switch { ApiCore => localAppData, RobotStudio => documents,
            _ => throw new ArgumentException("Unknown prepared system location") };
        if (string.IsNullOrWhiteSpace(parent) || !Path.IsPathFullyQualified(parent))
            throw new ArgumentException("Prepared system known folder is unavailable");
        return location == ApiCore ? Path.Combine(parent, "RobotStudioApiCore", "ControllerSystems")
            : Path.Combine(parent, "RobotStudio", "Virtual Controllers");
    }

    internal static bool TryParseRoute(string route, out string location, out string source)
    {
        location = ApiCore; source = "";
        if (!route.StartsWith(RoutePrefix, StringComparison.Ordinal)) return false;
        source = route[RoutePrefix.Length..];
        if (source.StartsWith(RobotStudio + "/", StringComparison.Ordinal))
        { location = RobotStudio; source = source[(RobotStudio.Length + 1)..]; }
        return IsValid(location, source);
    }

    // Cloud Files tags have no name-surrogate bit. Do not allow arbitrary non-surrogate tags.
    // https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-fscc/c8e77b37-3909-4fe6-a4ea-2b9d423b1ee4
    internal static bool IsCloudTag(uint tag) => (tag & 0xFFFF0FFFu) == 0x9000001Au;
    internal static bool RequiresHydration(uint attributes) => (attributes & (uint)FileAttributes.Directory) == 0 &&
        (attributes & (0x1000u | 0x40000u | 0x400000u)) != 0;

    internal static void RequirePath(string path, bool allowCloudEntries)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            var attributes = File.GetAttributes(current);
            if (allowCloudEntries && RequiresHydration((uint)attributes))
                throw new ArgumentException("Prepared system file requires cloud hydration");
            if ((attributes & FileAttributes.ReparsePoint) == 0) continue;
            if (!allowCloudEntries || !OperatingSystem.IsWindows())
                throw new ArgumentException("Prepared system path contains a link or unsupported reparse point");
            var data = ReadEntry(current);
            // Offline/recall flags on files mean a content read may require hydration.
            if (!IsCloudTag(data.ReparseTag) || RequiresHydration(data.Attributes))
                throw new ArgumentException("Prepared system path redirects or requires cloud hydration");
        }
    }

    internal static uint ReadReparseTag(string path) => ReadEntry(path).ReparseTag;

    private static FindData ReadEntry(string path)
    {
        using var handle = FindFirstFileW(path, out var data);
        if (handle.IsInvalid) throw new IOException("Prepared system file metadata is unavailable");
        return data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint SizeHigh, SizeLow, ReparseTag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
    }

    private sealed class FindHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern FindHandle FindFirstFileW(string name, out FindData data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
