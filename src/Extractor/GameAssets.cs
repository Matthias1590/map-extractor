using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json.Linq;
using System.Numerics;

namespace ValorantMapExtractor;

public sealed class GameAssets : IDisposable
{
    public DefaultFileProvider Provider { get; }
    public GameAssets(string gameDir, string mappings, string oodle, string? key)
    {
        var paks = Path.Combine(gameDir, "ShooterGame", "Content", "Paks");
        if (!Directory.Exists(paks)) paks = gameDir;
        if (!Directory.Exists(paks) || !Directory.EnumerateFiles(paks, "*.utoc").Any())
            throw new DirectoryNotFoundException("Specify the VALORANT live directory or its Content/Paks directory.");
        if (!File.Exists(mappings)) throw new FileNotFoundException("A compatible --mappings .usmap is required.", mappings);
        if (!File.Exists(oodle)) throw new FileNotFoundException("An Oodle library is required; run prepare first or supply --oodle.", oodle);
        OodleHelper.Initialize(Path.GetFullPath(oodle));
        Provider = new DefaultFileProvider(paks, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant));
        Provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mappings);
        Provider.Initialize(); Provider.Mount();
        if (key != null) Provider.SubmitKey(new FGuid(), new FAesKey(key));
        if (Provider.Files.Count == 0) throw new InvalidDataException("No assets mounted; check parser version and encryption key.");
    }
    public IEnumerable<string> MapCandidates() => Provider.Files.Values
        .Where(f => f.Path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
        .Select(f => f.Path.Replace('\\', '/'))
        .Where(p => p.Contains("/Maps/") && string.Equals(Path.GetFileNameWithoutExtension(p), Path.GetFileName(Path.GetDirectoryName(p)), StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.OrdinalIgnoreCase);
    public string FindMap(string name)
    {
        if (name.Contains('/')) return name;
        var matches = MapCandidates().Where(p => Path.GetFileNameWithoutExtension(p).Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0] : throw new ArgumentException($"Map '{name}' is not uniquely identified. Use list-maps and pass its package path.");
    }
    public IEnumerable<(string Path, Matrix4x4 Transform, UObject[] Objects)> Levels(string path, bool allLevels = false)
    {
        var stack = new Stack<(string, Matrix4x4, HashSet<string>)>(); stack.Push((path, Matrix4x4.Identity, new(StringComparer.OrdinalIgnoreCase)));
        while (stack.Count > 0)
        {
            var (next, transform, ancestors) = stack.Pop();
            var package = Provider.LoadPackage(next);
            if (ancestors.Contains(package.Name)) throw new InvalidDataException($"Cyclic streamed level: {package.Name}.");
            var lineage = new HashSet<string>(ancestors, StringComparer.OrdinalIgnoreCase) { package.Name };
            var objects = package.GetExports().ToArray();
            var world = objects.OfType<UWorld>().SingleOrDefault() ?? throw new InvalidDataException($"No world in {next}.");
            yield return (package.Name, transform, objects);
            var bombLevels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var settings in objects.Where(o => o.ExportType == "AresWorldSettings"))
                if (Properties.Json(settings)["GameModeSpecificSublevelsByKey"] is JArray modes)
                    foreach (var mode in modes.Where(m => m.Value<string>("SublevelKey")?.EndsWith("::BombMode") == true))
                        foreach (var sub in mode["Sublevels"] ?? new JArray())
                            bombLevels.Add(sub.Value<string>("AssetPathName")!.Split('.')[0]);
            foreach (var reference in world.StreamingLevels ?? [])
            {
                var streaming = reference.Load() ?? throw new InvalidDataException($"Missing streamed level reference in {next}.");
                var asset = streaming.Get<FSoftObjectPath>("WorldAsset").AssetPathName.Text.Split('.')[0];
                var always = streaming.ExportType == "LevelStreamingAlwaysLoaded";
                if (!allLevels && !always && !bombLevels.Contains(asset))
                {
                    Console.WriteLine($"Inactive streamed level: {asset}"); continue;
                }
                var levelTransform = streaming.GetOrDefault("LevelTransform", FTransform.Identity);
                stack.Push((asset, Coordinates.Matrix(levelTransform) * transform, lineage));
            }
        }
    }
    public string EngineConfig()
    {
        var file = Provider.Files.Values.SingleOrDefault(f => f.Path.Equals("ShooterGame/Config/DefaultEngine.ini", StringComparison.OrdinalIgnoreCase));
        return file != null ? System.Text.Encoding.UTF8.GetString(file.Read()) : throw new InvalidDataException("DefaultEngine.ini is unavailable. Supply a valid --aes-file or run prepare.");
    }
    public void Dispose() => Provider.Dispose();
}

public static class Properties
{
    private static readonly Dictionary<UObject, JObject> Cache = [];
    public static IEnumerable<UObject> Chain(UObject value)
    {
        var visited = new HashSet<UObject>();
        for (UObject? current = value; current != null; current = current.Template?.Load())
        {
            if (!visited.Add(current)) throw new InvalidDataException("Cyclic object template.");
            yield return current;
        }
    }
    public static T Get<T>(UObject value, string name, T fallback = default!)
    {
        foreach (var current in Chain(value)) if (current.TryGetValue<T>(out var result, name)) return result;
        return fallback;
    }
    public static JObject Json(UObject value)
    {
        if (Cache.TryGetValue(value, out var json)) return json;
        return Cache[value] = JObject.FromObject(value)["Properties"] as JObject ?? new JObject();
    }
    public static JObject Struct(UObject value, string name)
    {
        var result = new JObject();
        foreach (var current in Chain(value).Reverse())
            if (Json(current)[name] is JObject data) result.Merge(data, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
        return result;
    }
    public static Matrix4x4 World(USceneComponent component, HashSet<UObject>? chain = null)
    {
        chain ??= []; if (!chain.Add(component)) throw new InvalidDataException("Cyclic scene attachment.");
        var relative = new FTransform(Get(component, "RelativeRotation", FRotator.ZeroRotator), Get(component, "RelativeLocation", FVector.ZeroVector), Get(component, "RelativeScale3D", FVector.OneVector));
        var matrix = Coordinates.Matrix(relative);
        var reference = Get<FPackageIndex?>(component, "AttachParent");
        if (reference is { IsNull: false })
        {
            if (Get(component, "bAbsoluteLocation", false) || Get(component, "bAbsoluteRotation", false) || Get(component, "bAbsoluteScale", false))
                throw new NotSupportedException($"Absolute attachment flags need handling: {component.GetPathName()}.");
            var socket = Get(component, "AttachSocketName", new FName("None")).Text;
            if (socket is not ("None" or "")) throw new NotSupportedException($"Socket attachment '{socket}' needs handling.");
            var parent = reference.Load<USceneComponent>() ?? throw new InvalidDataException("Missing attachment parent.");
            matrix *= World(parent, chain);
        }
        chain.Remove(component); return matrix;
    }
}

