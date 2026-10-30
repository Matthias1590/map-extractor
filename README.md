# VALORANT Map Extractor

An experimental, offline C# CLI that reads an installed VALORANT build and exports three aligned glTF 2 binary scenes:

- `ascent_visual.glb`: static meshes, instances and skeletal reference-pose geometry, with embedded diffuse textures and basic materials.
- `ascent_player_collision.glb`: original collision shapes blocking the game's `Pawn` channel.
- `ascent_projectile_collision.glb`: original collision shapes blocking the game's `Level` trace channel, including its dedicated projectile blockers.

It does not launch or modify VALORANT. Unreal Engine and Blender are not required. Game assets, mappings, archive keys and proprietary native libraries are not included in this repository.

## Install and run

Download `valorant-map-extractor-win-x64.zip` from [Releases](https://github.com/Matthias1590/map-extractor/releases). Extract the entire ZIP into a folder, then open PowerShell in that folder. The Windows x64 package includes the .NET runtime; you do not need Git, the SDK, or a separate .NET installation. Keep the accompanying files beside the executable.

```powershell
.\valorant-map-extractor.exe prepare
.\valorant-map-extractor.exe list-maps --game-dir 'C:\Riot Games\VALORANT\live'
.\valorant-map-extractor.exe extract --game-dir 'C:\Riot Games\VALORANT\live' --map Ascent --output output
```

`prepare` downloads a property-layout mapping (`valorant.usmap`), the community archive key (`archive.key`), and the Oodle decompression library into `.cache` in your current working directory. These let the extractor deserialize, decrypt, and decompress the installed game files. Run it once before extracting; extraction then works offline. Run it again after game updates to refresh the mapping and key. Parser changes may still require a newer extractor. It does not extract a map or update the executable. Use `--cache PATH` consistently if running from different folders.

## Build from source

Tested on Windows x64 with the .NET 10 SDK and Git. Run these commands in PowerShell:

```powershell
git clone https://github.com/Matthias1590/map-extractor.git
cd map-extractor
./setup.ps1
dotnet build src/Extractor -c Release -m:1 -p:CUE4PARSE_SKIP_NATIVE=true

$cli = 'src/Extractor/bin/Release/net10.0/valorant-map-extractor.dll'
dotnet $cli prepare
dotnet $cli list-maps --game-dir 'C:\Riot Games\VALORANT\live'
dotnet $cli extract --game-dir 'C:\Riot Games\VALORANT\live' --map Ascent --output output
```

`setup.ps1` clones CUE4Parse at the exact revision recorded in the script. It refuses to replace an existing checkout at another revision. `prepare` downloads the current community mapping and archive key from the same UEDB service configured by FModel, and initializes CUE4Parse's Oodle decompressor. These files stay in ignored `.cache/`. No network access is needed during extraction once prepared.

For existing local dependencies, use `--mappings FILE --oodle DLL --aes-file FILE`. `--cache PATH` changes the cache location. The game directory may also be the `Content/Paks` directory. Map discovery returns internal package names, including noncompetitive and support worlds; a full package path can resolve an ambiguous name.

Default sublevels are the always-loaded levels plus the world's game-defined `BombMode` set, for the standard competitive/unrated layout. `--all-levels` is a diagnostic option: it intentionally includes mutually exclusive modes, profiling and greybox content. No per-map transforms or level lists are hardcoded.

## Geometry and collision

All three files use right-handed Y-up coordinates in metres: `(UE X, UE Z, UE Y) / 100`. Mesh instances retain world transforms and share mesh buffers. Component attachment chains, streamed-level transforms, reflected transforms, material overrides and vertex color overrides are applied.

Collision comes from `UBodySetup`, not reconstructed visual geometry:

- For the static-world lineup prototype, collision owned by `BP_BlockingVolumeMoveable_C` or `SpawnBarrierProjectile_C` is intentionally omitted from both exports. This ignores dynamic blocker state, including the movable blockers used by doors. `SoundBarrier_C` audio-only geometry is also omitted from physical collision. Ordinary movable meshes and static blockers are retained; this policy does not imply that all movable blockers are doors.

- Brushes owned by `AkAcousticPortal`, `AkSpatialAudioVolume`, `NavMeshBoundsVolume`, `NavModifierVolume`, `LightmassCharacterIndirectDetailVolume`, `LightmassImportanceVolume`, `PrecomputedVisibilityVolume`, `PostProcessVolume`, and `FogIntensityVolume` describe nonphysical audio/navigation/rendering regions and are excluded from both collision exports. Their omitted native defaults must not be interpreted as `BlockAll`. Actual blocking volumes in those same sublevels are retained.

- Stored boxes and convex vertices/triangle topology are retained. Convex face winding is oriented outward after local transforms; faces are not rebuilt.
- `UseComplexAsSimple` uses the original cooked Chaos triangle payload. The focused decoder validates type flags, counts, index ranges, stored bounds and complete byte consumption. This build labels those payloads `PhysXPC`, despite their Chaos layout.
- Original spheres/capsules are triangulated for GLB interchange. Their analytical dimensions and local transform remain in small node extras. Tessellation uses a 0.1 cm angular chord budget in local space; scaling can increase world-space error. These are representations of stored primitives, not generated collision hulls.
- Profile defaults and component overrides come from the installed `DefaultEngine.ini` and serialized objects. The export uses simple queries while respecting complex-as-simple bodies. Intentionally disabled collision sections may have no cooked payload; unexplained missing complex collision fails extraction.

The projectile file uses `Level` because Ascent's explicit projectile blockers block that trace channel while ignoring the `Projectile` object channel. This does **not** establish every ability's runtime query behavior. Consumers must still implement query sidedness, shape sweeps, contact rules, physics and ability-specific behavior. The tool does not implement a simulator.

## Validation and limits

Real installed Ascent data was exercised with mapping `VALORANT_13.08` (SHA256 `5D97EE2942E623D2FBACD39C2214A413311B62AAD681D4B31049FF6BD48BCDC4`) and CUE4Parse revision `990d4d7d4e0340a75a14323436d55568f1415e00`.

The full audit parsed all 44 referenced levels and 1,568 unique body setups, including 978 complex-as-simple bodies. The normal BombMode export selects 32 levels. All three GLBs are loaded with SharpGLTF strict validation before final output files are replaced. Transform, winding, malformed collision and GLB round-trip tests use synthetic fixtures only. Browser rendering and ray checks are additional validation; successful serialization alone is not treated as proof of map accuracy.

Known boundaries:

- This is serialized map state, with skeletal meshes in reference pose. Blueprint execution, animation, destruction, doors changing state and runtime-spawned objects are not simulated.
- The visual export translates basic diffuse textures, colors and explicitly enabled vertex tints. Unreal shader graphs, material layer blending, world-aligned mapping, lightmaps, decals and particle effects are not reproduced. Effects represented as static meshes may look different. Special targeting-view geometry is excluded from the normal visual scene.
- Editor arrows, billboards, text annotations and draw-sphere helpers are excluded explicitly. Unknown primitive types, spline deformation, unsupported attachments, tapered capsules and missing referenced geometry produce errors. Other maps can expose unsupported types and have not received the same visual audit as Ascent.
- Native class defaults not present in cooked properties remain a compatibility boundary. Mapping/parser updates may be required after game updates; rerun `prepare`, verify its mapping version, and revalidate the output. Structural validation cannot prove that an unknown future serialization layout has unchanged semantics.
- CUE4Parse can emit warnings about lighting bytes and archive mount points. This exporter does not reproduce lighting. Errors in requested geometry prevent a successful export.

Do not interpret these files as verified parity with live game physics.

## Tests

```powershell
dotnet build tests/Extractor.Tests -c Release -m:1 -p:CUE4PARSE_SKIP_NATIVE=true
dotnet tests/Extractor.Tests/bin/Release/net10.0/Extractor.Tests.dll
```

CI runs the synthetic tests without a game installation. Integration validation requires a compatible local game installation and is not run in public CI.

## Publishing Windows releases

On GitHub, open Releases, create a release with a version tag (for example `v0.1.0`) targeting the desired commit, and publish it. The Windows release action checks out that tag, builds and tests the source, publishes a self-contained Windows x64 package, smoke-tests the unpacked executable, and attaches the ZIP plus `SHA256SUMS.txt` to that release. Prereleases also trigger the workflow; drafts do not. Wait for the action to finish before downloading. Game assets and prepared cache files are never packaged.

## Dependencies and research

[CUE4Parse](https://github.com/FabianFG/CUE4Parse) supplies package, mesh, texture and most physics parsing. Its conversion project supplies texture decoding and skeletal DTOs. SharpGLTF validates the output. The small GLB writer and focused cooked-triangle decoder are local code. Dependencies retain their own licenses. `Directory.Build.targets` updates the transitive Microsoft.Bcl.Memory dependency without modifying the pinned checkout. Upstream's pinned ImageSharp 3.1.12 produces NuGet advisory warnings; the export's PNG path uses Skia, but the transitive package remains present. Review dependency licensing and advisories for your deployment.

Research references: [FModel](https://github.com/4sval/FModel), [Uiana MapImporter](https://github.com/djhaled/Uiana-MapImporter), [UnrealAssetScout](https://github.com/AndrewSav/UnrealAssetScout), and [ValorantBrowser](https://github.com/Shreshth1x/ValorantBrowser). These informed investigation; their existence was not taken as proof of current collision support.

Keep exported game assets local. This repository contains only extractor code, tests and build configuration.
