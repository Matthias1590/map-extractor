using System.Numerics;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;

namespace ValorantMapExtractor;

public sealed record CollisionPart(Geometry Geometry, string Kind, object? Parameters = null);
public static class CollisionGeometry
{
    public static CollisionPart[] Extract(UBodySetup body, string defaultComplexity, UStaticMesh? sourceMesh = null)
    {
        var flag = body.GetOrDefault("CollisionTraceFlag", new FName("None")).Text.Split("::").Last();
        if (flag is "None" or "CTF_UseDefault" or "") flag = defaultComplexity;
        if (flag == "CTF_UseComplexAsSimple")
        {
            // An intentionally non-colliding render mesh can still retain an old body
            // setup and complexity flag. Check the collision LOD's section settings.
            var mesh = sourceMesh ?? body.Outer?.Load() as UStaticMesh;
            var lods = mesh?.RenderData?.LODs;
            var collisionLod = lods != null && lods.Length > 0 ? lods[Math.Clamp(mesh!.LODForCollision, 0, lods.Length - 1)] : null;
            var noCollisionSections = collisionLod is { Sections.Length: > 0 } && collisionLod.Sections.All(s => !s.bEnableCollision);
            var formats = body.CookedFormatData?.Formats;
            if (formats == null || formats.Count == 0)
            {
                if (noCollisionSections) return [];
                throw new InvalidDataException($"Missing original complex collision: {body.GetPathName()}.");
            }
            if (formats.Count != 1) throw new NotSupportedException("Multiple cooked physics formats require explicit selection.");
            var data = formats.Single().Value.Data ?? throw new InvalidDataException("Missing cooked collision payload.");
            var meshes = CookedCollision.Read(data, body.Owner);
            if (meshes.Length == 0 && !noCollisionSections) throw new InvalidDataException("Complex-as-simple body has no cooked triangle mesh despite enabled collision sections.");
            return meshes.Select(g => new CollisionPart(g, "original-cooked-triangle-mesh")).ToArray();
        }
        if (flag is not ("CTF_UseSimpleAndComplex" or "CTF_UseSimpleAsComplex")) throw new NotSupportedException($"Unsupported collision complexity '{flag}'.");
        var ag = body.AggGeom; if (ag == null) return [];
        if (ag.TaperedCapsuleElems.Length > 0) throw new NotSupportedException("Tapered capsule collision is not implemented.");
        var parts = new List<CollisionPart>();
        foreach (var box in ag.BoxElems.Where(QueryEnabled))
        {
            var matrix = Coordinates.Matrix(new FTransform(box.Rotation, box.Center, FVector.OneVector));
            var vertices = new List<Vector3>();
            for (int z = -1; z <= 1; z += 2) for (int y = -1; y <= 1; y += 2) for (int x = -1; x <= 1; x += 2)
                vertices.Add(Vector3.Transform(new(x * box.X / 2, y * box.Y / 2, z * box.Z / 2), matrix));
            int[] indices = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
            parts.Add(new(new(vertices.ToArray(), indices), "original-box"));
        }
        foreach (var convex in ag.ConvexElems.Where(QueryEnabled))
        {
            if (convex.IndexData.Length == 0) throw new NotSupportedException("Original convex topology missing; refusing to infer a replacement hull.");
            var transform = Coordinates.Matrix(convex.Transform);
            var geometry = OrientConvex(new Geometry(convex.VertexData.Select(p => Vector3.Transform(Coordinates.Vector(p), transform)).ToArray(), (int[])convex.IndexData.Clone()));
            geometry.Validate(); parts.Add(new(geometry, "original-convex"));
        }
        foreach (var sphere in ag.SphereElems.Where(QueryEnabled))
            parts.Add(Capsule(sphere.Radius, 0, Coordinates.Matrix(new FTransform(FRotator.ZeroRotator, sphere.Center, FVector.OneVector))));
        foreach (var capsule in ag.SphylElems.Where(QueryEnabled))
            parts.Add(Capsule(capsule.Radius, capsule.Length, Coordinates.Matrix(new FTransform(capsule.Rotation, capsule.Center, FVector.OneVector))));
        return parts.ToArray();
    }
    private static bool QueryEnabled(FKShapeElem s) => s.CollisionEnabled is ECollisionEnabled.QueryOnly or ECollisionEnabled.QueryAndPhysics;
    public static Geometry OrientConvex(Geometry geometry)
    {
        // A convex body is a solid. Keep every original face, orienting it outward
        // after its element transform (which can reflect the hull).
        geometry.Validate();
        var center = geometry.Positions.Aggregate(Vector3.Zero, (sum, p) => sum + p) / geometry.Positions.Length;
        var indices = (int[])geometry.Indices.Clone();
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = geometry.Positions[indices[i]]; var b = geometry.Positions[indices[i + 1]]; var c = geometry.Positions[indices[i + 2]];
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), a - center) < 0) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }
        return new(geometry.Positions, indices);
    }
    public static CollisionPart Box(Vector3 extent)
    {
        if (extent.X <= 0 || extent.Y <= 0 || extent.Z <= 0) throw new InvalidDataException("Invalid box extent.");
        var vertices = new List<Vector3>();
        for (int z = -1; z <= 1; z += 2) for (int y = -1; y <= 1; y += 2) for (int x = -1; x <= 1; x += 2) vertices.Add(new(x * extent.X, y * extent.Y, z * extent.Z));
        return new(new(vertices.ToArray(), [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5]), "original-box-component");
    }
    public static CollisionPart Capsule(float radius, float length, Matrix4x4 transform)
    {
        if (radius <= 0 || length < 0) throw new InvalidDataException("Invalid primitive radius or length.");
        // Triangulation is only an interchange representation. Preserve analytical dimensions
        // in extras so a consumer can recreate the exact original primitive.
        const float maxChordErrorCm = .1f;
        var segments = Math.Max(16, (int)Math.Ceiling(Math.PI / Math.Acos(Math.Max(-1, 1 - maxChordErrorCm / radius))));
        segments += segments % 2;
        if (segments > 2048) throw new NotSupportedException("Primitive too large for the promised tessellation tolerance.");
        var hemisphereRings = (segments + 3) / 4;
        var points = new List<Vector3>(); var indices = new List<int>();
        for (int hemisphere = 0; hemisphere < 2; hemisphere++) for (int r = 0; r <= hemisphereRings; r++)
        {
            if (length == 0 && hemisphere == 1 && r == 0) continue;
            var latitude = (hemisphere - 1) * MathF.PI / 2 + (MathF.PI / 2) * r / hemisphereRings;
            var z = radius * MathF.Sin(latitude) + (hemisphere == 0 ? -length / 2 : length / 2);
            for (int s = 0; s < segments; s++)
            {
                var angle = 2 * MathF.PI * s / segments;
                points.Add(Vector3.Transform(new(radius * MathF.Cos(latitude) * MathF.Cos(angle), radius * MathF.Cos(latitude) * MathF.Sin(angle), z), transform));
            }
        }
        var rings = points.Count / segments;
        for (int r = 0; r < rings - 1; r++) for (int s = 0; s < segments; s++)
        {
            int a = r * segments + s, b = r * segments + (s + 1) % segments, c = a + segments, d = b + segments;
            indices.AddRange([a, b, c, b, d, c]);
        }
        return new(new(points.ToArray(), indices.ToArray()), length == 0 ? "original-sphere-tessellated" : "original-capsule-tessellated", new { radiusCm = radius, cylinderLengthCm = length, maxChordErrorCm, localMatrix = new[] { transform.M11, transform.M12, transform.M13, transform.M14, transform.M21, transform.M22, transform.M23, transform.M24, transform.M31, transform.M32, transform.M33, transform.M34, transform.M41, transform.M42, transform.M43, transform.M44 } });
    }
}

