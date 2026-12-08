using System.IO;

namespace RobotStudioApiCore;

// Opening a caller-selected existing station is distinct from reserving an API
// output file. No fixed directory or API_Core_Test_ filename prefix is required.
internal static class StationOpenFilePolicy
{
    internal static string Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new ArgumentException("Expected an absolute local station path");
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || !full.EndsWith(".rsstn", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(full).StartsWith("ST_Palletizing_80", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Unsupported or protected station file");
        if (OperatingSystem.IsWindows())
        {
            if (root.Length != 3 || root[1] != ':' || full[root.Length..].Contains(':'))
                throw new ArgumentException("Device, network and stream paths are unsupported");
            foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (segment.Length == 0 || segment.EndsWith(' ') || segment.EndsWith('.') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new ArgumentException("Ambiguous station path component");
                var name = segment.Split('.')[0].TrimEnd(' ');
                if (name.Equals("CON", StringComparison.OrdinalIgnoreCase) || name.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("AUX", StringComparison.OrdinalIgnoreCase) || name.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                    (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                    (name[3] is >= '1' and <= '9' or '\u00b9' or '\u00b2' or '\u00b3')))
                    throw new ArgumentException("Device name in station path");
            }
        }
        for (string? current = full; current != null; current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Station path contains a link or junction");
        }
        return full;
    }
}
