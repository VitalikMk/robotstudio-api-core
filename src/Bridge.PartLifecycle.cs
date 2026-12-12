using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private const string PartProvenancePrefix = "RobotStudioApiCore.PartCreation.";

    private static PartProvenance? ReadPartProvenance(Station station, Part part)
    {
        string? Read(string key) => part.Attributes.TryGetValue<string>(PartProvenancePrefix + key, out var value) ? value : null;
        return PartProvenance.Read(Read("Schema"), Read("StationId"), Read("ObjectId"), Read("RequestId"),
            Read("Route"), station.UniqueId, Guid.Parse(part.UniqueId));
    }

    private static object? PartProvenanceSnapshot(Station station, Part part) => ReadPartProvenance(station, part) is { } provenance
        ? new { version = 1, creationRequestId = provenance.CreationRequestId, creationRoute = provenance.CreationRoute } : null;

    private static void MarkPartCreation(Station station, Part part)
    {
        var request = executingMutation ?? throw new InvalidOperationException("Missing creation request context");
        if (PartProvenance.Read("1", station.UniqueId, part.UniqueId, request.RequestId, request.Route,
            station.UniqueId, Guid.Parse(part.UniqueId)) == null)
            throw new InvalidOperationException("Unsupported Part creation provenance");
        part.Attributes.Add(PartProvenancePrefix + "Schema", "1");
        part.Attributes.Add(PartProvenancePrefix + "StationId", station.UniqueId);
        part.Attributes.Add(PartProvenancePrefix + "ObjectId", part.UniqueId);
        part.Attributes.Add(PartProvenancePrefix + "RequestId", request.RequestId);
        part.Attributes.Add(PartProvenancePrefix + "Route", request.Route);
    }

    private static object DeleteCreatedPart(Station station, PartDeletionRequest request)
    {
        RequireStaticAttachmentStation(station, request.StationId, request.ExpectedStationFile);
        var all = station.GetAllObjects().ToArray();
        if (all.Any(x => x is SmartComponent or PhysicsConstraint or CollisionSet))
            throw new SceneConflictException("Part deletion requires a station without SmartComponents, physics constraints or collision sets");
        var part = FindStaticPart(station, request.ObjectId);
        var provenance = ReadPartProvenance(station, part);
        if (provenance == null || provenance.CreationRequestId != request.CreationRequestId)
            throw new SceneConflictException("Part must retain matching API creation provenance for this station, object and request");
        if (!provenance.MatchesCompletedCreation(Jobs.Get(request.CreationRequestId), station.UniqueId, request.ObjectId))
            throw new SceneConflictException("Original Part creation must have a retained done job without uncertainty matching this station and object");
        // GetAllObjects enumerates model objects, excluding CAD Body/Face leaves.
        if (all.Any(x => ReferenceEquals(x.Parent, part)))
            throw new SceneConflictException("Part deletion does not remove child model objects");
        var links = ReadStaticLinks(station);
        if (links.Any(x => Guid.Parse(x.Parent.UniqueId) == request.ObjectId || Guid.Parse(x.Child.UniqueId) == request.ObjectId))
            throw new SceneConflictException("Detach the selected Part's incoming and outgoing static attachments before deleting it");
        var remaining = all.Where(x => Guid.Parse(x.UniqueId) != request.ObjectId)
            .ToDictionary(x => Guid.Parse(x.UniqueId), x => x.Parent?.UniqueId);
        var witnesses = new List<(ProjectObject Object, Matrix4 World)>();
        foreach (var obj in all.Where(x => !ReferenceEquals(x, part)))
            if (ObjectTransform(obj) is { } transform) witnesses.Add((obj, transform.GlobalMatrix));
        var id = part.UniqueId;
        MutationStage("begin-part-delete-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: delete created Part");
        try
        {
            MutationStage("remove-created-part", true);
            if (!station.GraphicComponents.Remove(part, true)) throw new InvalidOperationException("Created Part could not be removed");
            MutationStage("verify-part-deletion");
            RequireStaticAttachmentStation(station, request.StationId, request.ExpectedStationFile);
            var after = station.GetAllObjects().ToArray();
            if (!station.IsDirty || after.Length != remaining.Count ||
                after.Any(x => !remaining.TryGetValue(Guid.Parse(x.UniqueId), out var parent) || parent != x.Parent?.UniqueId))
                throw new InvalidOperationException("Unexpected object inventory after Part deletion");
            VerifyStaticLinks(links, ReadStaticLinks(station), links.Length);
            foreach (var witness in witnesses)
            {
                var transform = ObjectTransform(witness.Object) ?? throw new InvalidOperationException("An existing object lost its transform");
                VerifyMatrix(transform.GlobalMatrix, witness.World);
            }
            ManagedParts.Remove(id);
            return new { stationId = station.UniqueId, stationFile = station.FileInfo?.FullName, objectId = id,
                creationRequestId = provenance.CreationRequestId, operation = "delete", deleted = true, saved = false };
        }
        catch { Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback); throw; }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
