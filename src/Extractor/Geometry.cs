using System.Numerics;
using CUE4Parse.UE4.Objects.Core.Math;

namespace ValorantMapExtractor;

public sealed record Geometry(Vector3[] Positions, int[] Indices)
{
    public void Validate()
    {
        if (Positions.Length == 0 || Indices.Length == 0 || Indices.Length % 3 != 0)
            throw new InvalidDataException("Empty or non-triangular geometry.");
        if (Positions.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)))
            throw new InvalidDataException("Non-finite vertex.");
        if (Indices.Any(i => i < 0 || i >= Positions.Length))
            throw new InvalidDataException("Triangle index outside vertex buffer.");
    }
}

public static class Coordinates
{
    // UE: centimetres, left-handed Z-up. glTF: metres, right-handed Y-up.
    public static Vector3 Position(Vector3 p) => new(p.X / 100, p.Z / 100, p.Y / 100);
    public static Vector3 Direction(Vector3 p) => new(p.X, p.Z, p.Y);
    public static Vector3 Vector(FVector p) => new(p.X, p.Y, p.Z);
    public static Matrix4x4 Matrix(FTransform t) =>
        Matrix4x4.CreateScale(Vector(t.Scale3D)) *
        Matrix4x4.CreateFromQuaternion(new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W)) *
        Matrix4x4.CreateTranslation(Vector(t.Translation));
    public static Matrix4x4 ToGltf(Matrix4x4 matrix)
    {
        var basis = new Matrix4x4(.01f, 0, 0, 0, 0, 0, .01f, 0, 0, .01f, 0, 0, 0, 0, 0, 1);
        Matrix4x4.Invert(basis, out var inverse);
        return inverse * matrix * basis;
    }
    public static Geometry Convert(Geometry geometry, Matrix4x4 transform, bool sourceClockwise = false)
    {
        var positions = geometry.Positions.Select(p => Position(Vector3.Transform(p, transform))).ToArray();
        var indices = (int[])geometry.Indices.Clone();
        if ((transform.GetDeterminant() > 0) != sourceClockwise)
            for (int i = 0; i < indices.Length; i += 3) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        var result = new Geometry(positions, indices); result.Validate(); return result;
    }
}
