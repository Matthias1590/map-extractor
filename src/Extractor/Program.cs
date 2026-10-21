using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.Compression;
using Serilog;
using ValorantMapExtractor;

try
{
    var command = args.FirstOrDefault() ?? "help";
    var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    string[] known = ["--cache", "--game-dir", "--map", "--output", "--mappings", "--oodle", "--aes-file", "--all-levels"];
    for (int i = 1; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--")) throw new ArgumentException($"Unexpected argument {args[i]}.");
        if (!known.Contains(args[i], StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"Unknown option {args[i]}.");
        if (args[i] == "--all-levels") { options[args[i]] = "true"; continue; }
        if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {args[i]}.");
        if (!options.TryAdd(args[i], args[++i])) throw new ArgumentException("Duplicate option.");
    }
    string Value(string key, string fallback) => options.GetValueOrDefault(key, fallback);
    string Required(string key) => options.GetValueOrDefault(key) ?? throw new ArgumentException($"Required option: {key}.");
    var cache = Path.GetFullPath(Value("--cache", ".cache"));
    if (command is "help" or "--help" or "-h")
    {
        Console.WriteLine("""
        VALORANT Map Extractor (experimental; validates against local game data)
          prepare [--cache .cache]
          list-maps --game-dir PATH [--cache .cache]
          extract --game-dir PATH --map Ascent --output output [--all-levels]
        Optional local inputs: --mappings FILE --oodle DLL --aes-file FILE
        prepare downloads the mapping and public archive key from FModel's configured
        community source, and the decompressor used by CUE4Parse. Extraction is local.
        Collision exports use Pawn and Level query responses, respectively.
        Default levels: always-loaded + game-defined BombMode. --all-levels also
        includes mutually exclusive modes and is intended for inspection only.
        """); return 0;
    }
    if (command == "prepare")
    {
        Directory.CreateDirectory(cache); using var http = new HttpClient();
        using var mapping = JsonDocument.Parse(await http.GetStringAsync("https://uedb.dev/svc/api/v1/valorant/mappings"));
        var url = mapping.RootElement.GetProperty("mappings").GetProperty("ZStandard").GetString()!;
        var bytes = await http.GetByteArrayAsync(url); await File.WriteAllBytesAsync(Path.Combine(cache, "valorant.usmap"), bytes);
        using var aes = JsonDocument.Parse(await http.GetStringAsync("https://uedb.dev/svc/api/v1/valorant/aes"));
        var key = aes.RootElement.GetProperty("mainKey").GetString();
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("Key source returned no main key.");
        await File.WriteAllTextAsync(Path.Combine(cache, "archive.key"), key);
        OodleHelper.Initialize(Path.Combine(cache, "oo2core_9_win64.dll"));
        var version = mapping.RootElement.GetProperty("version").GetString();
        Console.WriteLine($"Prepared {version}; mapping SHA256 {Convert.ToHexString(SHA256.HashData(bytes))}. Keys are stored locally, never printed."); return 0;
    }
    if (command is not ("list-maps" or "extract")) throw new ArgumentException($"Unknown command '{command}'.");
    Log.Logger = new LoggerConfiguration().MinimumLevel.Warning().WriteTo.Console().CreateLogger();
    var keyFile = Value("--aes-file", Path.Combine(cache, "archive.key"));
    using var assets = new GameAssets(Required("--game-dir"), Value("--mappings", Path.Combine(cache, "valorant.usmap")), Value("--oodle", Path.Combine(cache, "oo2core_9_win64.dll")), File.Exists(keyFile) ? File.ReadAllText(keyFile).Trim() : null);
    if (command == "list-maps") foreach (var map in assets.MapCandidates()) Console.WriteLine($"{Path.GetFileNameWithoutExtension(map)}\t{map}");
    else new MapExporter(assets).Extract(Required("--map"), Value("--output", "output"), options.ContainsKey("--all-levels"));
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"ERROR: {e.Message}"); return 1;
}
