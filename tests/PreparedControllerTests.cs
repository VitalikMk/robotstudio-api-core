using System.Security.Cryptography;
using System.Text;
using System.Xml;
using RobotStudioApiCore;

internal static class PreparedControllerTests
{
    internal static void Run()
    {
        const string route = "/api/controllers/add-existing", requestId = "00112233445566778899aabbccddeeff";
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var json = """{"stationId":"s","expectedStationFile":"C:\\test\\API_Core_Test_a.rsstn","sourceDirectory":"FixtureA","expectedSystemId":"11111111-2222-3333-4444-555555555555","expectedDescriptorSha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""";
        var parsed = MutationRequest.Parse(route, json, requestId).Scene!.PreparedController!;
        if (parsed.ExpectedSystemId != id || parsed.ExpectedDescriptorSha256 != new string('A', 64) || parsed.SourceDirectory != "FixtureA")
            throw new Exception("Prepared controller request lost identity");
        foreach (var invalid in new[] { "{}", "[]", json.Replace("\"stationId\":", "\"stationId\":\"other\",\"stationId\":"),
            json.Replace("\"FixtureA\"", "\"../other\""), json.Replace("\"FixtureA\"", "\"CON\""),
            json.Replace("\"FixtureA\"", "\"LPT1\""), json.Replace("\"FixtureA\"", "\"ST_Palletizing_80Fixture\""),
            json.Replace("\"FixtureA\"", "\"C:\\\\path\""), json.Replace("\"FixtureA\"", "null"),
            json.Replace(id.ToString(), Guid.Empty.ToString()), json.Replace(id.ToString(), "invalid"),
            json.Replace(new string('a',64), new string('g',64)), json.Replace(new string('a',64), "abcd"),
            json.Replace("\"stationId\":\"s\"", "\"stationId\":\"s\",\"start\":true"),
            json.Replace("\"expectedStationFile\":\"C:\\\\test\\\\API_Core_Test_a.rsstn\"", "\"expectedStationFile\":null") })
            Reject(() => MutationRequest.Parse(route, invalid, requestId));
        Reject(() => MutationRequest.Parse(route, json, null));
        Reject(() => MutationRequest.Parse(route, json, requestId.ToUpperInvariant()));
        foreach (var (method, host, origin, token, expected) in new[] {
            ("POST", "127.0.0.1:8766", (string?)null, "t", 200), ("GET", "127.0.0.1:8766", null, "t", 405),
            ("DELETE", "127.0.0.1:8766", null, "t", 405), ("POST", "127.0.0.1:8766", null, "bad", 401),
            ("POST", "127.0.0.1:8766", "http://example.test", "t", 403), ("POST", "localhost:8766", null, "t", 403) })
            if (RequestPolicy.Check(method, route, host, origin, token, "t") != expected) throw new Exception("Prepared controller route policy failed");

        const string inspectionRoute = "/api/controllers/prepared/FixtureA";
        foreach (var (method, host, origin, token, expected) in new[] {
            ("GET", "127.0.0.1:8766", (string?)null, "t", 200), ("POST", "127.0.0.1:8766", null, "t", 405),
            ("DELETE", "127.0.0.1:8766", null, "t", 405), ("GET", "127.0.0.1:8766", null, "bad", 401),
            ("GET", "127.0.0.1:8766", "http://example.test", "t", 403), ("GET", "localhost:8766", null, "t", 403) })
            if (RequestPolicy.Check(method, inspectionRoute, host, origin, token, "t") != expected)
                throw new Exception("Prepared inspection route policy failed");
        foreach (var invalid in new[] { "", "../FixtureA", "FixtureA/other", "%2e%2e", "Fixture%41", "CON", "ST_Palletizing_80Fixture", new string('A',65) })
            if (RequestPolicy.Check("GET", RequestPolicy.PreparedControllerPrefix + invalid, "127.0.0.1:8766", null, "t", "t") != 404)
                throw new Exception("Invalid prepared inspection route accepted");

        var root = Path.Combine(Path.GetTempPath(), "api-core-prepared-controller-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "FixtureA");
        Directory.CreateDirectory(Path.Combine(directory, "HOME"));
        Directory.CreateDirectory(Path.Combine(directory, "SYSPAR"));
        File.WriteAllText(Path.Combine(directory, "system.xml"), "<SystemProperties />");
        var path = Path.Combine(directory, "RW6system.xml");
        var xml = $"<system id=\"{id}\" name=\"FixtureA\"><applications><application name=\"RobotWare\" version=\"6.16.3007\" /></applications></system>";
        string Write(string value) { File.WriteAllText(path, value, new UTF8Encoding(false)); return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); }
        try
        {
            var hash = Write(xml);
            using (var inspection = PreparedControllerFile.Inspect(root, "FixtureA"))
            {
                if (inspection.SystemId != id || inspection.Name != "FixtureA" || inspection.RobotWareVersion != "6.16.3007" ||
                    inspection.DescriptorSha256 != hash || File.ReadAllText(path) != xml)
                    throw new Exception("Prepared inspection changed the descriptor or returned incorrect registration inputs");
                if (OperatingSystem.IsWindows()) Reject(() => { using var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read); });
            }
            using (var unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Reject(() => PreparedControllerFile.Inspect(root, "AbsentSource").Dispose());
            if (Directory.Exists(Path.Combine(root, "AbsentSource"))) throw new Exception("Inspection created a missing system directory");
            using (var file = PreparedControllerFile.Open(root, "FixtureA", id, hash.ToLowerInvariant()))
            {
                if (file.SystemId != id || file.Name != "FixtureA" || file.RobotWareVersion != "6.16.3007" || file.DirectoryPath != directory)
                    throw new Exception("Prepared descriptor identity lost");
                // A verified descriptor must stay pinned against writes through registration.
                if (OperatingSystem.IsWindows()) Reject(() => { using var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read); });
            }
            Reject(() => PreparedControllerFile.Open(root, "FixtureA", id, new string('0',64)).Dispose());
            Reject(() => PreparedControllerFile.Open(root, "FixtureA", id, null!).Dispose());
            Reject(() => PreparedControllerFile.Open(root, "FixtureA", Guid.NewGuid(), hash).Dispose());
            Reject(() => PreparedControllerFile.Open(root, "../FixtureA", id, hash).Dispose());
            Reject(() => PreparedControllerFile.Open("relative-root", "FixtureA", id, hash).Dispose());
            var changedHash = Write(xml.Replace("6.16.3007", "6.16.3008"));
            using (var changed = PreparedControllerFile.Inspect(root, "FixtureA"))
                if (changed.DescriptorSha256 != changedHash) throw new Exception("Inspection returned stale descriptor hash");
            Reject(() => PreparedControllerFile.Open(root, "FixtureA", id, hash).Dispose());
            foreach (var invalid in new[] { "<system>", xml.Replace("system", "other"), xml.Replace("6.16.3007", "7.18.0"),
                xml.Replace(id.ToString(), Guid.Empty.ToString()),
                xml.Replace("<applications>", "<applications><application name=\"RobotWare\" version=\"6.0\"/>"),
                xml.Replace("FixtureA", "ST_Palletizing_80Fixture"), xml.Replace(" name=\"FixtureA\"", ""),
                xml.Replace("<system ", "<system xmlns=\"urn:unknown\" "), "<!DOCTYPE system [<!ENTITY x SYSTEM 'file:///unread'>]>" + xml,
                new string('x', PreparedControllerFile.MaximumBytes+1) })
            {
                var invalidHash = Write(invalid);
                Reject(() => PreparedControllerFile.Open(root, "FixtureA", id, invalidHash).Dispose());
                Reject(() => PreparedControllerFile.Inspect(root, "FixtureA").Dispose());
                // All rejected descriptors release their handle; never retain an accidental lock.
                using var unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            hash = Write(xml);
            Directory.Move(Path.Combine(directory, "HOME"), Path.Combine(directory, "NotHome"));
            Reject(() => PreparedControllerFile.Open(root, "FixtureA", id, hash).Dispose());
            Reject(() => PreparedControllerFile.Inspect(root, "FixtureA").Dispose());
        }
        finally
        {
            var cleanup = Path.GetFullPath(root);
            if (Path.GetDirectoryName(cleanup) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(cleanup).StartsWith("api-core-prepared-controller-", StringComparison.Ordinal))
                throw new InvalidOperationException("Refusing cleanup outside the test's temporary directory");
            Directory.Delete(cleanup, true);
        }
        Console.WriteLine("Passed prepared-controller request/inspection policies, shared descriptor validation, stale identity/hash rejection, RW6/XML scope and lock lifetime checks. No ABB SDK invoked.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or XmlException) { return; }
        throw new Exception("Invalid prepared controller input unexpectedly accepted");
    }
}
