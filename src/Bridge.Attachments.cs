using ABB.Robotics.Math;
using ABB.Robotics.RobotStudio;
using ABB.Robotics.RobotStudio.Stations;

namespace RobotStudioApiCore;

public static partial class Bridge
{
    private const string StaticAttachmentKey = "RobotStudioApiCore.StaticAttachmentSchema";
    private sealed record StaticLink(string Id, Part Parent, Part Child, Matrix4 Offset);

    private static bool IsStaticAttachment(Attachment attachment) =>
        attachment.Attributes.TryGetValue<string>(StaticAttachmentKey, out var value) && value == "1";

    private static object AttachmentSnapshot(Attachment attachment) => new {
        attachmentId = attachment.UniqueId, parentId = attachment.AttachmentParent?.UniqueId,
        childId = attachment.AttachmentChild?.UniqueId, apiManaged = IsStaticAttachment(attachment),
        offset = CoordinateSnapshot(attachment.Offset, "attachmentParent")
    };

    private static object ReadAttachments(Station station)
    {
        if (station.Attachments.Count > 1024) throw new SceneConflictException("Attachment inventory exceeds 1024 entries");
        return new { stationId = station.UniqueId, stationFile = station.FileInfo?.FullName,
            units = new { translation = "m", angles = "rad" },
            attachments = station.Attachments.Select(AttachmentSnapshot).ToArray(), timestampUtc = DateTimeOffset.UtcNow };
    }

    private static void RequireStaticAttachmentStation(Station station, string stationId, string? expectedFile)
    {
        RequireStationFile(station, stationId, expectedFile);
        RequireEditableStation(station, stationId);
        if (station.ReadOnly || station.VirtualControllers.Count != 0 || Simulator.CurrentTime != 0 ||
            station.GetAllObjects().OfType<GraphicComponent>().Any(x => x.IsTransient))
            throw new SceneConflictException("Static attachments require a writable controller-free station at time zero without transient objects");
    }

    private static Part FindStaticPart(Station station, Guid id)
    {
        var part = station.GraphicComponents.OfType<Part>().SingleOrDefault(p => Guid.Parse(p.UniqueId) == id);
        if (part == null || part.GetType() != typeof(Part) || part.Library != null || part.IsTransient || !part.HasGeometry)
            throw new SceneConflictException("Attachment endpoints must be independent permanent root CAD Parts");
        RequireRigid(part.Transform.GlobalMatrix);
        return part;
    }

    private static void RequireRigid(Matrix4 matrix)
    {
        if (matrix.Elements.Any(x => !double.IsFinite(x))) throw new SceneConflictException("Nonfinite object/attachment transform");
        matrix.CheckRigid();
    }

    private static void VerifyMatrix(Matrix4 actual, Matrix4 expected)
    {
        if (actual.Elements.Zip(expected.Elements).Any(p => !double.IsFinite(p.First) || !double.IsFinite(p.Second) || Math.Abs(p.First - p.Second) > 1e-7))
            throw new InvalidOperationException("Actual object/attachment transform differs from expected transform");
    }

    private static HashSet<Guid> StaticDescendants(Guid root, IEnumerable<(Guid Parent, Guid Child)> edges)
    {
        try { return StaticAttachmentGraph.Descendants(root, edges); }
        catch (ArgumentException ex) { throw new SceneConflictException(ex.Message); }
    }

    private static (Guid Parent, Guid Child) LinkEdge(StaticLink link) => (Guid.Parse(link.Parent.UniqueId), Guid.Parse(link.Child.UniqueId));

    private static StaticLink[] ReadStaticLinks(Station station)
    {
        if (station.Attachments.Count > 64) throw new SceneConflictException("At most 64 static attachments are supported");
        var links = station.Attachments.Select(a => {
            if (!IsStaticAttachment(a) || a.AttachmentParent == null || a.AttachmentChild == null)
                throw new SceneConflictException("Only API-managed static Part attachments may be present");
            var parent = FindStaticPart(station, Guid.Parse(a.AttachmentParent.UniqueId));
            var child = FindStaticPart(station, Guid.Parse(a.AttachmentChild.UniqueId));
            var offset = a.Offset;
            RequireRigid(offset);
            return new StaticLink(a.UniqueId, parent, child, offset);
        }).ToArray();
        StaticDescendants(Guid.Empty, links.Select(LinkEdge));
        return links;
    }

    private static Dictionary<Guid, (Part Part, Matrix4 World)> CaptureStaticPoses(StaticLink[] links, params Part[] extra) =>
        links.SelectMany(x => new[] { x.Parent, x.Child }).Concat(extra).DistinctBy(x => x.UniqueId)
            .ToDictionary(x => Guid.Parse(x.UniqueId), x => (x, x.Transform.GlobalMatrix));

    private static void VerifyStaticPoses(Dictionary<Guid, (Part Part, Matrix4 World)> before, HashSet<Guid> moved, Matrix4 delta)
    {
        foreach (var (id, value) in before)
            VerifyMatrix(value.Part.Transform.GlobalMatrix, moved.Contains(id) ? delta * value.World : value.World);
    }

    private static void VerifyStaticLinks(StaticLink[] before, StaticLink[] after, int expectedCount, string? removedId = null)
    {
        if (after.Length != expectedCount || after.Any(x => x.Id == removedId))
            throw new InvalidOperationException("Unexpected attachment inventory after operation");
        foreach (var previous in before.Where(x => x.Id != removedId))
        {
            var current = after.SingleOrDefault(x => x.Id == previous.Id);
            if (current == null || current.Parent.UniqueId != previous.Parent.UniqueId || current.Child.UniqueId != previous.Child.UniqueId)
                throw new InvalidOperationException("An existing attachment changed identity/endpoints");
            VerifyMatrix(current.Offset, previous.Offset);
        }
    }

    private static object ChangeStaticAttachment(Station station, string route, AttachmentRequest request)
    {
        RequireStaticAttachmentStation(station, request.StationId, request.ExpectedStationFile);
        var before = ReadStaticLinks(station);
        bool detach = route == "/api/attachments/detach";
        var existing = detach ? before.SingleOrDefault(x => Guid.Parse(x.Id) == request.AttachmentId)
            ?? throw new SceneConflictException("API-managed static attachment not found") : null;
        var parent = existing?.Parent ?? FindStaticPart(station, request.ParentId!.Value);
        var child = existing?.Child ?? FindStaticPart(station, request.ChildId!.Value);
        var childId = Guid.Parse(child.UniqueId);
        var edges = before.Select(LinkEdge).ToArray();
        if (!detach)
        {
            StaticDescendants(childId, edges.Append((Guid.Parse(parent.UniqueId), childId)));
            if (!parent.CanAttachChild(child)) throw new SceneConflictException("SDK rejected the requested attachment endpoints");
        }
        var moved = StaticDescendants(childId, edges);
        var poses = CaptureStaticPoses(before, parent, child);
        var childWorld = child.Transform.GlobalMatrix;
        var offset = request.Offset == null ? Matrix4.Identity : PoseMatrix(request.Offset);
        var expectedWorld = detach || request.Mode == "keepWorld" ? childWorld : parent.Transform.GlobalMatrix * offset;
        var delta = expectedWorld * childWorld.InverseRigid();
        MutationStage("begin-static-attachment-undo", true);
        Project.UndoContext.BeginUndoStep("RobotStudio API Core: static Part attachment");
        try
        {
            MutationStage(detach ? "detach-static-part" : "attach-static-part", true);
            string attachmentId;
            if (detach)
            {
                attachmentId = existing!.Id;
                if (!parent.Detach(child)) throw new InvalidOperationException("SDK could not detach the Part");
                // SDK Detach may restore a mounted child's original pose. The API
                // explicitly preserves its current World pose, including its subtree.
                child.Transform.GlobalMatrix = childWorld;
            }
            else
            {
                if (!parent.Attach(child, request.Mode == "mount", offset)) throw new InvalidOperationException("SDK could not attach the Part");
                var attachment = station.Attachments.Single(a => a.AttachmentParent?.UniqueId == parent.UniqueId && a.AttachmentChild?.UniqueId == child.UniqueId);
                attachmentId = attachment.UniqueId;
                attachment.Attributes.Add(StaticAttachmentKey, "1");
            }
            MutationStage("verify-static-attachment");
            RequireStationFile(station, request.StationId, request.ExpectedStationFile);
            var after = ReadStaticLinks(station);
            VerifyStaticLinks(before, after, before.Length + (detach ? -1 : 1), detach ? attachmentId : null);
            VerifyStaticPoses(poses, moved, delta);
            return new { stationId = station.UniqueId, stationFile = station.FileInfo?.FullName, attachmentId,
                parentId = parent.UniqueId, childId = child.UniqueId, operation = detach ? "detach" : "attach",
                mode = detach ? "keepWorld" : request.Mode, childPose = CoordinateSnapshot(child.Transform.GlobalMatrix, "world"),
                attachment = detach ? null : AttachmentSnapshot(station.Attachments.Single(a => a.UniqueId == attachmentId)),
                affectedObjectIds = moved.OrderBy(x => x).Select(x => x.ToString("B")).ToArray(), saved = false };
        }
        catch { Project.UndoContext.CancelUndoStep(CancelUndoStepType.Rollback); throw; }
        finally { Project.UndoContext.EndUndoStep(); }
    }
}
