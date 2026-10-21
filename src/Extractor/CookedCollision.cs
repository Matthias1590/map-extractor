using System.Numerics;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Chaos;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;

namespace ValorantMapExtractor;

// The UE5.3 Chaos cook layout used by GAME_Valorant. PhysXPC is the container
// label in this game; the payload is Chaos, not a PhysX triangle mesh.
public static class CookedCollision
{
    public static Geometry[] Read(byte[] data, IPackage? owner = null)
    {
        using var bytes = new FByteArchive("CookedCollision", data, new VersionContainer(EGame.GAME_Valorant));
        using var asset = new FAssetArchive(bytes, owner);
        using var ar = new FChaosArchive(asset);
        if (ar.Read<int>() != 4) throw new NotSupportedException("Unsupported Chaos cook precision; expected 32-bit.");
        // Let CUE4Parse consume the cooked convexes, preserving the shared pointer table.
        var convexCount = Count(ar, "convexes", 100000);
        for (int i = 0; i < convexCount; i++) _ = ar.ReadPtr<FConvex>() ?? throw new InvalidDataException("Null cooked convex.");
        var triangleCount = Count(ar, "triangle meshes", 100000);
        var result = new Geometry[triangleCount];
        for (int i = 0; i < triangleCount; i++)
            result[i] = (ar.ReadPtr<TriangleMesh>() ?? throw new InvalidDataException("Null cooked triangle mesh.")).Geometry;
        SkipArray(ar, 4, "UV indices");
        SkipArray(ar, 12, "UV positions");
        var channels = Count(ar, "UV channels", 64);
        for (int i = 0; i < channels; i++) SkipArray(ar, 8, "UV coordinates");
        SkipArray(ar, 4, "face remap");
        if (ar.Position != ar.Length) throw new NotSupportedException($"Unrecognized cook suffix: {ar.Length - ar.Position} bytes.");
        return result;
    }
    internal static int Count(FChaosArchive ar, string field, int max = 20_000_000)
    {
        var n = ar.Read<int>();
        if (n < 0 || n > max) throw new InvalidDataException($"Invalid {field} count: {n}.");
        return n;
    }
    internal static void SkipArray(FChaosArchive ar, int stride, string field)
    {
        var n = Count(ar, field); var size = checked((long)n * stride);
        if (size > ar.Length - ar.Position) throw new InvalidDataException($"Truncated {field}.");
        ar.Position += size;
    }
    private sealed class TriangleMesh : IChaosClass
    {
        public Geometry Geometry = null!;
        public static IChaosClass SerializationFactory(FChaosArchive ar)
        {
            if (ar.Read<byte>() != 11) throw new NotSupportedException("Expected Chaos triangle implicit type 11.");
            return new TriangleMesh();
        }
        public void Serialize(FChaosArchive ar)
        {
            var convex = ar.ReadBoolean(); _ = ar.ReadBoolean();
            if (convex || ar.Read<byte>() != 11) throw new InvalidDataException("Invalid Chaos triangle flags.");
            if (!ar.ReadBoolean()) throw new InvalidDataException("Cooked triangle positions absent.");
            var n = Count(ar, "vertices");
            if ((long)n * 12 > ar.Length - ar.Position) throw new InvalidDataException("Truncated triangle vertices.");
            var vertices = new Vector3[n];
            for (int i = 0; i < n; i++) vertices[i] = new(ar.Read<float>(), ar.Read<float>(), ar.Read<float>());
            var large = ar.ReadBoolean(); var triangles = Count(ar, "triangles");
            var indices = new int[checked(triangles * 3)];
            if ((long)indices.Length * (large ? 4 : 2) > ar.Length - ar.Position) throw new InvalidDataException("Truncated triangle indices.");
            for (int i = 0; i < indices.Length; i++) indices[i] = large ? ar.Read<int>() : ar.Read<ushort>();
            var min = new Vector3(ar.Read<float>(), ar.Read<float>(), ar.Read<float>());
            var max = new Vector3(ar.Read<float>(), ar.Read<float>(), ar.Read<float>());
            Geometry = new(vertices, indices); Geometry.Validate();
            foreach (var i in indices)
                if (vertices[i].X < min.X - .1f || vertices[i].Y < min.Y - .1f || vertices[i].Z < min.Z - .1f || vertices[i].X > max.X + .1f || vertices[i].Y > max.Y + .1f || vertices[i].Z > max.Z + .1f)
                    throw new InvalidDataException("Cooked vertices disagree with stored collision bounds.");
            SkipArray(ar, 64, "BVH nodes");
            SkipArray(ar, 24, "face bounds");
            SkipArray(ar, 2, "material indices");
            SkipArray(ar, 4, "external face indices");
            SkipArray(ar, 4, "external vertex indices");
        }
    }
}
