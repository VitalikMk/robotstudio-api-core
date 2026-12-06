using System.IO;
using System.Security.Cryptography;

namespace RobotStudioApiCore;

internal static class StationFileHash
{
    internal static string Compute(string path)
    {
        // RobotStudio keeps the active station open for writing while allowing readers.
        // File.OpenRead's FileShare.Read conflicts with that existing write handle.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
