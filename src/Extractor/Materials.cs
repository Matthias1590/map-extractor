using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Textures;
using CUE4Parse_Conversion.Options;

namespace ValorantMapExtractor;

public sealed class Materials(GlbWriter writer)
{
    private readonly Dictionary<string, int> materials = [];
    private readonly Dictionary<string, int> textures = [];
    private readonly HashSet<int> vertexColorMaterials = [];
    public bool UsesVertexColors(int index) => vertexColorMaterials.Contains(index);
    public int Add(FPackageIndex? reference)
    {
        if (reference == null || reference.IsNull) return Default();
        var material = reference.Load<UMaterialInterface>() ?? throw new InvalidDataException($"Unable to load material {reference}.");
        var path = material.GetPathName(); if (materials.TryGetValue(path, out var existing)) return existing;
        var parameters = new CMaterialParams(); material.GetParams(parameters);
        int? textureId = null;
        if (parameters.Diffuse is { IsNull: false })
        {
            var texture = parameters.Diffuse.Load<UTexture>() ?? throw new InvalidDataException($"Missing diffuse texture for {path}.");
            var texturePath = texture.GetPathName();
            if (!textures.TryGetValue(texturePath, out var index))
            {
                TextureDecoder.UseAssetRipperTextureDecoder = true;
                var decoded = texture.Decode() ?? throw new InvalidDataException($"Texture decoding failed: {texturePath}.");
                var png = decoded.Encode(ETextureFormat.Png, false, out _);
                textures[texturePath] = index = writer.AddImage(texture.Name, png);
            }
            textureId = index;
        }
        var color = parameters.DiffuseColor;
        float[] factor = color is { } c ? [Math.Clamp(c.R, 0, 1), Math.Clamp(c.G, 0, 1), Math.Clamp(c.B, 0, 1), Math.Clamp(c.A, 0, 1)] : [1, 1, 1, 1];
        var result = writer.AddMaterial(material.Name, factor, textureId, parameters.IsTransparent, Properties.Get(material, "TwoSided", false));
        for (UMaterialInterface? current = material; current is UMaterialInstance instance; current = instance.Parent?.Load<UMaterialInterface>())
        {
            var parameter = instance.StaticParameters?.StaticSwitchParameters.FirstOrDefault(p => p.ParameterInfo?.Name.Text == "Use Vertex Color" && p.bOverride);
            if (parameter != null) { if (parameter.Value) vertexColorMaterials.Add(result); break; }
        }
        return materials[path] = result;
    }
    private int Default()
    {
        if (!materials.TryGetValue("__default", out var index)) materials["__default"] = index = writer.AddMaterial("Unassigned material", [1, 1, 1, 1], null);
        return index;
    }
}
