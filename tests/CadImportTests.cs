using System.Security.Cryptography;
using System.Text.Json;
using RobotStudioApiCore;

internal static class CadImportTests
{
    internal static void Run()
    {
        const string id = "00112233445566778899aabbccddeeff";
        var hash = new string('A', 64);
        var json = """
            {"stationId":"s","expectedStationFile":null,"name":"Imported","sourceFile":"fixture.sat","expectedSha256":"HASH","scaleFactor":1,"coordinateSystem":"world","translation":[0.5,0,0.1],"rotation":[0,0,1.5707963267948966]}
            """.Replace("HASH", hash);
        var request = MutationRequest.Parse("/api/parts/import-cad", json, id);
        if (request.Scene?.Cad is not { ScaleFactor: 1, SourceFile: "fixture.sat", ExpectedStationFile: null } cad ||
            cad.Translation[0] != 0.5 || cad.ExpectedSha256 != hash || request.RequestId != id)
            throw new Exception("CAD mutation request lost contract fields");
        CadImportRequest.Parse(json.Replace("null", JsonSerializer.Serialize(@"C:\stations\test.rsstn")));
        foreach (var bad in new[] {
            "[]", "{}", json.Replace("\"name\":", "\"name\":\"duplicate\",\"name\":"),
            json.Replace("\"coordinateSystem\":\"world\",", ""), json.Replace("\"world\"", "\"workobject\""),
            json.Replace("\"scaleFactor\":1", "\"scaleFactor\":0"), json.Replace("\"scaleFactor\":1", "\"scaleFactor\":1e999"),
            json.Replace("\"scaleFactor\":1", "\"scaleFactor\":1000001"), json.Replace("[0.5,0,0.1]", "[0.5,0]"),
            json.Replace("[0.5,0,0.1]", "[10001,0,0]"), json.Replace("[0.5,0,0.1]", "[0,0,null]"),
            json.Replace(hash, "short"), json.Replace(hash, new string('G', 64)), json.Replace("null", "false"),
            json.Replace("\"name\":\"Imported\"", "\"name\":null"), json.Replace("\"name\":\"Imported\"", "\"name\":\"\""),
            json.Replace("\"name\":\"Imported\"", "\"name\":\"Imported\",\"requestId\":\"" + id + "\""),
            json.Replace("\"expectedStationFile\":null,", "") })
            Reject(() => CadImportRequest.Parse(bad));
        foreach (var name in new[] { "../fixture.sat", @"sub\fixture.sat", "/fixture.sat", @"C:\fixture.sat", "fixture.sat:stream",
            "fixture.rslib", "fixture.rsxml", "fixture.step", "fixture.sat.exe", "fixture..sat", ".sat", "NUL.sat", "com1.SAT", "LPT9.sat", "fixture .sat" })
        {
            if (CadImportFile.IsSourceName(name)) throw new Exception("Unsafe CAD source name accepted");
            Reject(() => CadImportRequest.Parse(json.Replace("fixture.sat", name.Replace("\\", "\\\\"))));
        }
        foreach (var name in new[] { "fixture.sat", "CAD_fixture-2.SAT", new string('a', 80) + ".sat" })
            if (!CadImportFile.IsSourceName(name)) throw new Exception("Valid CAD source name rejected");
        Reject(() => MutationRequest.Parse("/api/parts/import-cad", json, null));
        if (RequestPolicy.Check("POST", "/api/parts/import-cad", "127.0.0.1:8766", null, "t", "t") != 200 ||
            RequestPolicy.Check("POST", "/api/parts/import-cad", "127.0.0.1:8766", null, null, "t") != 401 ||
            RequestPolicy.Check("POST", "/api/parts/import-cad", "127.0.0.1:8766", "http://example.test", "t", "t") != 403 ||
            RequestPolicy.Check("GET", "/api/parts/import-cad", "127.0.0.1:8766", null, "t", "t") != 405)
            throw new Exception("CAD route policy failed");

        var root = Path.Combine(Path.GetTempPath(), "api-core-cad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "fixture.sat");
        try
        {
            // Policy bytes, not a purported valid ACIS fixture: offline tests do not invoke ABB.
            byte[] content = [1, 2, 3, 4];
            File.WriteAllBytes(path, content);
            var actualHash = Convert.ToHexString(SHA256.HashData(content));
            using (var locked = CadImportFile.OpenVerified(root, "fixture.sat", actualHash.ToLowerInvariant()))
            {
                if (locked.Position != 0 || locked.Length != content.Length || locked.ReadByte() != 1)
                    throw new Exception("CAD policy did not return the verified file");
                using var sdkReader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (OperatingSystem.IsWindows())
                {
                    RejectIo(() => { using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); });
                    RejectIo(() => File.Delete(path));
                }
            }
            RejectArgument(() => { using var ignored = CadImportFile.OpenVerified(root, "fixture.sat", hash); });
            RejectArgument(() => { using var ignored = CadImportFile.OpenVerified(root, "../fixture.sat", actualHash); });
            RejectIo(() => { using var ignored = CadImportFile.OpenVerified(root, "missing.sat", actualHash); });
            using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                if (OperatingSystem.IsWindows())
                    RejectIo(() => { using var ignored = CadImportFile.OpenVerified(root, "fixture.sat", actualHash); });
            File.WriteAllBytes(path, []);
            RejectArgument(() => { using var ignored = CadImportFile.OpenVerified(root, "fixture.sat", actualHash); });
            using (var oversized = new FileStream(path, FileMode.Open, FileAccess.Write)) oversized.SetLength(CadImportFile.MaximumBytes + 1);
            RejectArgument(() => { using var ignored = CadImportFile.OpenVerified(root, "fixture.sat", actualHash); });
            if (OperatingSystem.IsWindows())
            {
                // Junction creation needs no developer mode/admin. Do not write through the link.
                var link = Path.Combine(root, "junction");
                var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var arg in new[] { "/c", "mklink", "/J", link, root }) start.ArgumentList.Add(arg);
                using var process = System.Diagnostics.Process.Start(start)!;
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("Cannot prepare CAD junction rejection test");
                try
                {
                    RejectArgument(() => { using var ignored = CadImportFile.OpenVerified(link, "fixture.sat", actualHash); });
                    RejectArgument(() => StationOpenFilePolicy.Validate(Path.Combine(link, "Ordinary station.rsstn")));
                }
                finally { Directory.Delete(link); }
            }
        }
        finally { File.Delete(path); Directory.Delete(root); }
        Console.WriteLine("Passed CAD strict contract/admission, file scope/hash/size, writer locks and junction rejection (Windows).");
    }

    private static void Reject(Action action) { try { action(); } catch (FormatException) { return; } throw new Exception("Invalid CAD request accepted"); }
    private static void RejectArgument(Action action) { try { action(); } catch (ArgumentException) { return; } throw new Exception("Invalid CAD file policy accepted"); }
    private static void RejectIo(Action action) { try { action(); } catch (IOException) { return; } throw new Exception("CAD file access conflict not rejected"); }
}
