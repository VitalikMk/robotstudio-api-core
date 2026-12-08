using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private static ProjectObject FindObject(Station station, Guid id) =>
        station.GetAllObjects().SingleOrDefault(x => Guid.TryParse(x.UniqueId, out var found) && found == id)
        ?? throw new ObjectNotFoundException();

    private static Transform? ObjectTransform(ProjectObject obj) => obj switch {
        GraphicComponent c => c.Transform, Frame f => f.Transform, RsTarget t => t.Transform, _ => null
    };

    private static object ReadObject(Station station, Guid id)
    {
        var obj = FindObject(station, id);
        var transform = ObjectTransform(obj);
        return new { stationId = station.UniqueId, stationFile = station.FileInfo?.FullName,
            objectId = obj.UniqueId, name = obj.Name, type = obj.GetType().Name, parentId = obj.Parent?.UniqueId,
            units = new { translation = "m", angles = "rad", bounds = "m" },
            pose = transform == null ? null : new {
                local = CoordinateSnapshot(transform.Matrix, obj is RsTarget ? "workobject" : "parent"), world = CoordinateSnapshot(transform.GlobalMatrix, "world") },
            hasGeometry = (obj as Part)?.HasGeometry,
            bounds = obj is Part part ? new { local = ReadPartBounds(part, false), world = ReadPartBounds(part, true) } : null,
            primitive = obj is Part primitivePart ? ReadPrimitiveGeometry(primitivePart) : null,
            timestampUtc = DateTimeOffset.UtcNow };
    }

    private static void RequireStationFile(Station station, string stationId, string? expectedFile)
    {
        if (!ReferenceEquals(Station.ActiveStation, station) || Station.IsLoading ||
            station.UniqueId != stationId || !string.Equals(station.FileInfo?.FullName, expectedFile, StringComparison.OrdinalIgnoreCase))
            throw new SceneConflictException("Expected the same active station and file");
    }

    private static object PlaceObject(Station station, PlacementRequest request)
    {
        RequireStationFile(station, request.StationId, request.ExpectedStationFile);
        RequireEditableStation(station, request.StationId);
        if (station.ReadOnly || station.VirtualControllers.Count != 0 || station.Attachments.Count != 0)
            throw new SceneConflictException("Placement requires a writable controller-free station without attachments");
        var obj = station.GetAllObjects().SingleOrDefault(x => Guid.TryParse(x.UniqueId, out var id) && id == request.ObjectId)
            ?? throw new SceneConflictException("Placement object not found");
        // Explicit object ID replaces the old session-only box registry for this guarded operation.
        // Root-only excludes robot links, tools, library components and SmartComponent internals.
        bool partAllowed = obj.GetType() == typeof(Part) && obj is Part p && p.Library == null && !p.IsTransient &&
            p.HasGeometry && station.GraphicComponents.Contains(p);
        bool frameAllowed = obj is Frame frame && station.Frames.Contains(frame);
        if (!partAllowed && !frameAllowed)
            throw new SceneConflictException("Select an independent root CAD Part or root modelling Frame");
        if (request.Pose.FrameId == request.ObjectId) throw new SceneConflictException("Reference frame must differ from the moved object");
        var world = ResolveWorldPose(station, request.Pose);
        var transform = ObjectTransform(obj)!;
        MutationStage("begin-placement-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: place object");
        try
        {
            MutationStage("set-object-world-pose", true);
            transform.GlobalMatrix = world;
            MutationStage("verify-object-placement");
            return new { stationId = station.UniqueId, objectId = obj.UniqueId, parentId = obj.Parent?.UniqueId,
                pose = CoordinateSnapshot(transform.GlobalMatrix, "world"), referenceEvaluatedOnce = true,
                bindingCreated = false, saved = false };
        }
        catch { Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback); throw; }
        finally { Project.UndoContext.EndUndoStep(); }
    }

    private static object ReadPartBounds(Part part, bool world)
    {
        try
        {
            var box = part.GetBoundingBox(world);
            double[] min = [box.min.x, box.min.y, box.min.z], max = [box.max.x, box.max.y, box.max.z];
            if (min.Concat(max).Any(x => !double.IsFinite(x)) || Enumerable.Range(0, 3).Any(i => max[i] < min[i]))
                return new { available = false, reason = "EmptyOrInvalidBounds" };
            // Inspection must not impose the CAD creation size limit on existing models.
            return new { available = true, min, max, units = "m", coordinateSystem = world ? "world" : "part" };
        }
        catch { return new { available = false, reason = "BoundsUnavailable" }; }
    }

    private static object ReadPrimitiveGeometry(Part part)
    {
        try
        {
            if (part.Bodies.Count != 1)
                return new { available = false, reason = "ExpectedSingleBody", bodyCount = part.Bodies.Count };
            var body = part.Bodies[0];
            var kind = body.PrimitiveType switch {
                BodyPrimitiveType.Box => "box", BodyPrimitiveType.Cylinder => "cylinder",
                BodyPrimitiveType.Sphere => "sphere", _ => null
            };
            if (kind == null) return new { available = false, reason = "UnknownOrUnsupportedPrimitive", bodyCount = 1 };
            // Public CAD-body properties, independent of the Part's graphical AABB.
            // PrimitiveSize is intentionally not interpreted: its component mapping
            // across primitive kinds is not specified in the published reference.
            double volume = body.Volume, area = body.SurfaceArea;
            var matrix = body.Transform.Matrix;
            double[] values = [volume, area, matrix.t.x, matrix.t.y, matrix.t.z,
                matrix.EulerZYX.x, matrix.EulerZYX.y, matrix.EulerZYX.z];
            if (volume <= 0 || area <= 0 || values.Any(x => !double.IsFinite(x)))
                return new { available = false, reason = "InvalidPhysicalProperties", bodyCount = 1 };
            return new { available = true, bodyCount = 1, bodyId = body.UniqueId, kind, volume, surfaceArea = area,
                pose = CoordinateSnapshot(matrix, "part"),
                units = new { translation = "m", angles = "rad", volume = "m3", surfaceArea = "m2" } };
        }
        catch { return new { available = false, reason = "PrimitivePropertiesUnavailable" }; }
    }
}
