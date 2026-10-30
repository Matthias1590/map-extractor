using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using Newtonsoft.Json.Linq;

namespace ValorantMapExtractor;

public sealed class CollisionRules
{
    private sealed record Profile(string Enabled, Dictionary<string, string> Responses);
    private readonly Dictionary<string, Profile> profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> defaults = new(StringComparer.OrdinalIgnoreCase);
    public string DefaultComplexity { get; private set; } = "";
    private static string Field(string text, string name, string fallback = "")
    {
        var match = Regex.Match(text, $"(?:^|[,(]){Regex.Escape(name)}=(?:\"([^\"]*)\"|([^,()]*))");
        return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value) : fallback;
    }
    private static IEnumerable<(string Channel, string Response)> Responses(string text)
    {
        foreach (Match match in Regex.Matches(text, @"\(Channel=""?[^,()""]+""?(?:,Response=[^,()]+)?\)"))
            yield return (Field(match.Value, "Channel"), Field(match.Value, "Response", "ECR_Block"));
    }
    public CollisionRules(string config)
    {
        foreach (var raw in config.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("DefaultShapeComplexity=")) DefaultComplexity = line.Split('=')[1];
            if (line.StartsWith("+DefaultChannelResponses=")) defaults[Field(line, "Name")] = Field(line, "DefaultResponse");
            if (line.StartsWith("+Profiles=")) profiles[Field(line, "Name")] = new(Field(line, "CollisionEnabled"), Responses(line).ToDictionary(x => x.Channel, x => x.Response, StringComparer.OrdinalIgnoreCase));
            if (line.StartsWith("+EditProfiles="))
            {
                var name = Field(line, "Name");
                if (!profiles.TryGetValue(name, out var p)) throw new InvalidDataException($"Missing base collision profile {name}.");
                foreach (var (channel, response) in Responses(line)) p.Responses[channel] = response;
            }
        }
        if (DefaultComplexity == "" || profiles.Count == 0) throw new InvalidDataException("Collision configuration is incomplete.");
    }
    public bool Blocks(UPrimitiveComponent component, UBodySetup? body, string channel)
    {
        // Static-world prototype policy: ignore the game's movable blocking-volume
        // actors. This is intentional simplification, not recovered runtime state.
        // Do not discard every movable mesh (ordinary props may use that mobility).
        if (component.Outer?.Load()?.ExportType is "BP_BlockingVolumeMoveable_C" or "SpawnBarrierProjectile_C" or "SoundBarrier_C")
            return false;
        // These native volume classes use brushes to describe audio/navigation/lighting regions,
        // not physical obstacles. Their cooked instances can omit the native collision
        // defaults; falling back to BlockAll creates invisible walls across passages.
        // Match owner types, never map/sublevel or instance names: real blocking
        // volumes may coexist in the same sublevel.
        if (component is UBrushComponent && component.Outer?.Load()?.ExportType is
            "AkAcousticPortal" or "AkSpatialAudioVolume" or "NavMeshBoundsVolume" or
            "NavModifierVolume" or "LightmassCharacterIndirectDetailVolume" or
            "LightmassImportanceVolume" or "PrecomputedVisibilityVolume" or
            "PostProcessVolume" or "FogIntensityVolume")
            return false;
        // Component values override template values; body defaults establish the mesh's settings.
        var state = body != null ? Properties.Struct(body, "DefaultInstance") : new JObject();
        state.Merge(Properties.Struct(component, "BodyInstance"), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
        var profileName = state.Value<string>("CollisionProfileName") ?? (component is UShapeComponent ? "OverlapAllDynamic" : "BlockAll");
        var enabled = "QueryAndPhysics";
        var response = defaults.GetValueOrDefault(channel, "ECR_Block");
        if (profileName is not ("Custom" or "None" or ""))
        {
            if (!profiles.TryGetValue(profileName, out var profile)) throw new NotSupportedException($"Unknown collision profile '{profileName}'.");
            enabled = profile.Enabled; response = profile.Responses.GetValueOrDefault(channel, response);
        }
        enabled = state.Value<string>("CollisionEnabled") ?? enabled;
        if (enabled.EndsWith("NoCollision") || enabled.EndsWith("PhysicsOnly")) return false;
        if (state["CollisionResponses"]?["ResponseArray"] is JArray array)
            foreach (var entry in array)
                if (entry.Value<string>("Channel") == channel) response = entry.Value<string>("Response") ?? "ECR_Block";
        return response.EndsWith("ECR_Block", StringComparison.Ordinal);
    }
}
