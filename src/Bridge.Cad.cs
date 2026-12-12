using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;
using System.IO;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static readonly string CadImportRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobotStudioApiCore", "CadImports");

    private static void RequireCadImportStation(Station station, CadImportRequest request)
    {
        if (!ReferenceEquals(Station.ActiveStation, station) || SynchronizationContext.Current == null || Station.IsLoading ||
            station.ReadOnly || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0 ||
            !string.Equals(station.FileInfo?.FullName, request.ExpectedStationFile, StringComparison.OrdinalIgnoreCase))
            throw new SceneConflictException("CAD import requires the same editable station file, no controllers/attachments and a ready UI context");
        RequireEditableStation(station, request.StationId);
        if (station.GraphicComponents.Any(c => string.Equals(c.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
            throw new SceneConflictException("Part name is already used at station root");
    }

    private static async Task<object> ImportCad(Station station, CadImportRequest request)
    {
        RequireCadImportStation(station, request);
        FileStream source;
        try { source = CadImportFile.OpenVerified(CadImportRoot, request.SourceFile, request.ExpectedSha256); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { throw new SceneConflictException("CAD input unavailable, outside file policy, oversized or SHA-256 mismatch; inspect the local CadImports file"); }
        using (source)
        {
            MutationStage("load-cad-part", true);
            // Public, geometry-only Part loader, never library/RSXML/SmartComponent loading.
            // OnTick remains busy across await: no other API model operation can interleave.
            // Do not time out and release the worker while native import may still be running.
            var part = await Part.LoadAsync(source.Name);
            RequireCadImportStation(station, request);
            if (part == null || !part.HasGeometry || part.Parent != null)
                throw new InvalidOperationException("CAD loader did not return detached part geometry");
            MutationStage("begin-cad-placement-undo", true);
            Project.UndoContext.BeginUndoStep("RobotStudio API Core: import CAD part");
            try
            {
                MutationStage("scale-cad-part", true);
                if (request.ScaleFactor != 1) part.Scale(request.ScaleFactor);
                part.Name = request.Name;
                MutationStage("attach-cad-part", true);
                station.GraphicComponents.Add(part);
                MutationStage("place-cad-part", true);
                part.Transform.GlobalMatrix = new Matrix4(new Vector3(request.Translation), new Vector3(request.Rotation));
                MarkPartCreation(station, part);
                MutationStage("verify-cad-part");
                if (!part.HasGeometry || !station.GraphicComponents.Contains(part))
                    throw new InvalidOperationException("Imported geometry is not present at station root");
                var local = CadBounds(part, false);
                var world = CadBounds(part, true);
                return new { stationId = station.UniqueId, objectId = part.UniqueId, name = part.Name,
                    sourceFile = request.SourceFile, sha256 = request.ExpectedSha256, sourceBytes = source.Length,
                    scaleFactor = request.ScaleFactor, geometryUnits = "SDK file conversion followed by scaleFactor",
                    units = new { translation = "m", angles = "rad", bounds = "m" },
                    pose = CoordinateSnapshot(part.Transform.GlobalMatrix, "world"),
                    bounds = new { local, world }, saved = false };
            }
            catch
            {
                Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback);
                throw;
            }
            finally { Project.UndoContext.EndUndoStep(); }
        }
    }

    private static object CadBounds(Part part, bool global)
    {
        var box = part.GetBoundingBox(global);
        double[] min = [box.min.x, box.min.y, box.min.z], max = [box.max.x, box.max.y, box.max.z];
        if (min.Concat(max).Any(x => !double.IsFinite(x) || System.Math.Abs(x) > 10000) ||
            Enumerable.Range(0, 3).Any(i => max[i] < min[i]) || !Enumerable.Range(0, 3).Any(i => max[i] > min[i]))
            throw new InvalidOperationException("CAD bounds are empty, invalid or exceed 10000 metres");
        return new { min, max, units = "m", coordinateSystem = global ? "world" : "part" };
    }
}
