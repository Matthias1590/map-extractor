using System.Numerics;
using System.Text;
using System.Text.Json;

namespace ValorantMapExtractor;

// A small glTF 2 writer: indexed primitives, shared meshes, node transforms,
// embedded PNG textures and metallic/roughness materials. No engine dependency.
public sealed class GlbWriter : IDisposable
{
    private readonly MemoryStream binary = new();
    private readonly List<object> views = [], accessors = [], meshes = [], nodes = [], materials = [], images = [], textures = [];
    public int NodeCount => nodes.Count;
    public int MeshCount => meshes.Count;
    public int TextureCount => textures.Count;
    public int AddImage(string name, byte[] png)
    {
        var view = View(png); images.Add(new { name, bufferView = view, mimeType = "image/png" });
        textures.Add(new { source = images.Count - 1, sampler = 0 }); return textures.Count - 1;
    }
    public int AddMaterial(string name, float[] color, int? texture, bool transparent = false, bool doubleSided = false)
    {
        var pbr = new Dictionary<string, object> { { "baseColorFactor", color }, { "metallicFactor", 0f }, { "roughnessFactor", 1f } };
        if (texture.HasValue) pbr["baseColorTexture"] = new { index = texture.Value };
        materials.Add(new { name, pbrMetallicRoughness = pbr, alphaMode = transparent ? "BLEND" : "OPAQUE", doubleSided });
        return materials.Count - 1;
    }
    public int AddMesh(string name, Geometry geometry, Vector3[]? normals = null, Vector2[]? uv = null, (int Start, int Count, int Material)[]? sections = null, Vector4[]? colors = null, Func<int, bool>? usesVertexColors = null)
    {
        geometry.Validate();
        var attributes = new Dictionary<string, int> { { "POSITION", Vectors(geometry.Positions, true) } };
        if (normals != null) attributes["NORMAL"] = Vectors(normals, false);
        if (uv != null)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var p in uv) { writer.Write(p.X); writer.Write(p.Y); }
            attributes["TEXCOORD_0"] = Accessor(View(stream.ToArray(), 34962), 5126, uv.Length, "VEC2");
        }
        var primitives = new List<object>();
        int? colorAccessor = null;
        if (colors != null)
        {
            if (colors.Length != geometry.Positions.Length) throw new InvalidDataException("Vertex color count does not match positions.");
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var c in colors) { writer.Write(c.X); writer.Write(c.Y); writer.Write(c.Z); writer.Write(c.W); }
            colorAccessor = Accessor(View(stream.ToArray(), 34962), 5126, colors.Length, "VEC4");
        }
        foreach (var section in sections ?? [(0, geometry.Indices.Length, -1)])
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var i in geometry.Indices.AsSpan(section.Start, section.Count)) writer.Write((uint)i);
            var sectionAttributes = new Dictionary<string, int>(attributes);
            if (colorAccessor.HasValue && usesVertexColors?.Invoke(section.Material) == true) sectionAttributes["COLOR_0"] = colorAccessor.Value;
            var primitive = new Dictionary<string, object> { { "attributes", sectionAttributes }, { "indices", Accessor(View(stream.ToArray(), 34963), 5125, section.Count, "SCALAR") }, { "mode", 4 } };
            if (section.Material >= 0) primitive["material"] = section.Material;
            primitives.Add(primitive);
        }
        meshes.Add(new { name, primitives }); return meshes.Count - 1;
    }
    public void AddNode(string name, int mesh, Matrix4x4 m, object? extras = null)
    {
        var values = new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
        if (values.Any(x => !float.IsFinite(x))) throw new InvalidDataException("Invalid node transform.");
        var node = new Dictionary<string, object> { { "name", name }, { "mesh", mesh }, { "matrix", values } };
        if (extras != null) node["extras"] = extras; nodes.Add(node);
    }
    private int View(byte[] data, int? target = null)
    {
        while (binary.Position % 4 != 0) binary.WriteByte(0);
        var view = new Dictionary<string, object> { { "buffer", 0 }, { "byteOffset", checked((int)binary.Position) }, { "byteLength", data.Length } };
        if (target.HasValue) view["target"] = target.Value; views.Add(view); binary.Write(data); return views.Count - 1;
    }
    private int Accessor(int view, int type, int count, string shape, float[]? min = null, float[]? max = null)
    {
        var accessor = new Dictionary<string, object> { { "bufferView", view }, { "componentType", type }, { "count", count }, { "type", shape } };
        if (min != null) accessor["min"] = min; if (max != null) accessor["max"] = max;
        accessors.Add(accessor); return accessors.Count - 1;
    }
    private int Vectors(Vector3[] values, bool bounds)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        var min = new Vector3(float.PositiveInfinity); var max = new Vector3(float.NegativeInfinity);
        foreach (var p in values) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return Accessor(View(stream.ToArray(), 34962), 5126, values.Length, "VEC3", bounds ? [min.X, min.Y, min.Z] : null, bounds ? [max.X, max.Y, max.Z] : null);
    }
    public void Save(string path, object evidence)
    {
        var root = new Dictionary<string, object>{
            {"asset",new{version="2.0",generator="valorant-map-extractor",extras=evidence}},
            {"scene",0},{"scenes",new[]{new{nodes=Enumerable.Range(0,nodes.Count).ToArray()}}},
            {"nodes",nodes},{"meshes",meshes},{"buffers",new[]{new{byteLength=binary.Length}}},{"bufferViews",views},{"accessors",accessors}};
        if (materials.Count > 0) root["materials"] = materials;
        if (images.Count > 0) { root["images"] = images; root["textures"] = textures; root["samplers"] = new[] { new { magFilter = 9729, minFilter = 9987, wrapS = 10497, wrapT = 10497 } }; }
        var json = JsonSerializer.SerializeToUtf8Bytes(root);
        var jsonLength = (json.Length + 3) & ~3; var binLength = (binary.Length + 3) & ~3L;
        var total = checked((uint)(12 + 8 + jsonLength + 8 + binLength));
        using var file = File.Create(path); using var output = new BinaryWriter(file, Encoding.UTF8, true);
        output.Write(0x46546C67u); output.Write(2u); output.Write(total);
        output.Write((uint)jsonLength); output.Write(0x4E4F534Au); output.Write(json);
        for (int i = json.Length; i < jsonLength; i++) output.Write((byte)32);
        output.Write((uint)binLength); output.Write(0x004E4942u); binary.Position = 0; binary.CopyTo(file);
        for (long i = binary.Length; i < binLength; i++) output.Write((byte)0);
    }
    public void Dispose() => binary.Dispose();
}
