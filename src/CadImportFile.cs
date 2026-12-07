using System.IO;
using System.Security.Cryptography;

namespace RobotStudioApiCore;

internal static class CadImportFile
{
    internal const long MaximumBytes = 32 * 1024 * 1024;

    internal static bool IsSourceName(string name)
    {
        if (name.Length is < 5 or > 84 || !name.EndsWith(".sat", StringComparison.OrdinalIgnoreCase)) return false;
        var stem = name[..^4];
        if (stem.Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'))) return false;
        var upper = stem.ToUpperInvariant();
        return upper is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) &&
                upper[3] is >= '0' and <= '9');
    }

    // Keep this handle alive until the SDK has finished reading: no write/delete sharing.
    // The local input folder is user-managed; this is not a sandbox against its owner.
    internal static FileStream OpenVerified(string root, string sourceFile, string expectedHash)
    {
        if (!IsSourceName(sourceFile)) throw new ArgumentException("Invalid CAD source name");
        var fullRoot = Path.GetFullPath(root);
        if (!Path.IsPathFullyQualified(root) || fullRoot.StartsWith(@"\\", StringComparison.Ordinal) ||
            (OperatingSystem.IsWindows() && fullRoot[Path.GetPathRoot(fullRoot)!.Length..].Contains(':')))
            throw new ArgumentException("CAD input root must be a local directory");
        var path = Path.Combine(fullRoot, sourceFile);
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("CAD input contains a link or junction");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > MaximumBytes) throw new ArgumentException("CAD input must be 1 to 33554432 bytes");
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("CAD input SHA-256 does not match");
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }
}
