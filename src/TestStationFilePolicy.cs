using System.IO;

namespace RobotStudioApiCore;

internal static class TestStationFilePolicy
{
    internal static string Validate(string testRoot, string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(testRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var filename = Path.GetFileName(full);
        if (!Path.IsPathFullyQualified(path) || full.StartsWith(@"\\", StringComparison.Ordinal) ||
            !full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !filename.StartsWith("API_Core_Test_", StringComparison.Ordinal) ||
            !filename.EndsWith(".rsstn", StringComparison.OrdinalIgnoreCase) ||
            filename[..^6].Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) ||
            (OperatingSystem.IsWindows() && full[Path.GetPathRoot(full)!.Length..].Contains(':')))
            throw new ArgumentException("Invalid test station path");
        // Include existing ancestors above testRoot: an allowed-looking prefix is insufficient for junctions.
        for (string? current = full; current != null; current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Test station path contains a link or junction");
        }
        return full;
    }
}
