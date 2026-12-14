using System.IO;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace RobotStudioApiCore;

// Descriptor identity only. This does not certify a complete, independent or bootable system.
internal sealed class PreparedControllerFile : IDisposable
{
    internal const int MaximumBytes = 1024 * 1024;
    private readonly FileStream descriptor;
    internal string DirectoryPath { get; }
    internal string Name { get; }
    internal Guid SystemId { get; }
    internal string RobotWareVersion { get; }
    internal string DescriptorSha256 { get; }
    private PreparedControllerFile(FileStream descriptor, string directory, string name, Guid id, string version, string hash)
    { this.descriptor = descriptor; DirectoryPath = directory; Name = name; SystemId = id; RobotWareVersion = version; DescriptorSha256 = hash; }

    internal static bool IsSourceName(string name) => name.Length is >= 1 and <= 64 &&
        (name[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z') &&
        name.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-') &&
        !name.StartsWith("ST_Palletizing_80", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "CON", "PRN", "AUX", "NUL" }.Contains(name, StringComparer.OrdinalIgnoreCase) &&
        !(name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && name[3] is >= '0' and <= '9');

    internal static PreparedControllerFile Open(string root, string source, Guid expectedId, string expectedHash)
    {
        if (expectedId == Guid.Empty || string.IsNullOrEmpty(expectedHash) || expectedHash.Length != 64 ||
            expectedHash.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("Invalid prepared system identity");
        return Read(root, source, expectedId, expectedHash);
    }

    internal static PreparedControllerFile Inspect(string root, string source) => Read(root, source, null, null);

    private static PreparedControllerFile Read(string root, string source, Guid? expectedId, string? expectedHash)
    {
        if (!IsSourceName(source)) throw new ArgumentException("Invalid prepared system source name");
        var fullRoot = Path.GetFullPath(root);
        if (!Path.IsPathFullyQualified(root) || fullRoot.StartsWith(@"\", StringComparison.Ordinal) ||
            (OperatingSystem.IsWindows() && (Path.GetPathRoot(fullRoot)!.Length != 3 || fullRoot[3..].Contains(':'))))
            throw new ArgumentException("Prepared system root must be a local directory");
        var directory = Path.Combine(fullRoot, source);
        static void NoLinks(string path)
        {
            for (string? current = path; current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Prepared system path contains a link or junction");
        }
        NoLinks(directory);
        // Only these descriptors/directories are inspected; do not enumerate license keys or controller data.
        foreach (var child in new[] { "RW6system.xml", "system.xml", "HOME", "SYSPAR" }) NoLinks(Path.Combine(directory, child));
        if (!Directory.Exists(Path.Combine(directory, "HOME")) || !Directory.Exists(Path.Combine(directory, "SYSPAR")) ||
            !File.Exists(Path.Combine(directory, "system.xml"))) throw new ArgumentException("Prepared RW6 system layout is incomplete");
        var stream = new FileStream(Path.Combine(directory, "RW6system.xml"), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > MaximumBytes) throw new ArgumentException("Prepared system descriptor exceeds limit");
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            if (expectedHash != null && !string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Prepared system descriptor SHA-256 does not match");
            stream.Position = 0;
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = MaximumBytes, CloseInput = false });
            var xml = XDocument.Load(reader);
            var node = xml.Root;
            if (node?.Name != "system" || !Guid.TryParse((string?)node.Attribute("id"), out var id) || id == Guid.Empty ||
                (expectedId != null && id != expectedId))
                throw new ArgumentException("Expected RW6 descriptor system GUID must match");
            var name = (string?)node.Attribute("name");
            var apps = node.Elements("applications").Elements("application").ToArray();
            var robotWare = apps.Where(x => (string?)x.Attribute("name") == "RobotWare").ToArray();
            var version = robotWare.Length == 1 ? (string?)robotWare[0].Attribute("version") : null;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl) ||
                name.StartsWith("ST_Palletizing_80", StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse(version, out var parsedVersion) || parsedVersion.Major != 6)
                throw new ArgumentException("Expected one declared RobotWare 6 version and a valid system name");
            return new(stream, directory, name, id, version!, hash);
        }
        catch { stream.Dispose(); throw; }
    }

    public void Dispose() => descriptor.Dispose();
}
