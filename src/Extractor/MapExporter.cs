using System.Numerics;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Component.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Options;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.PhysicsEngine;
using CUE4Parse.UE4.Objects.UObject;

namespace ValorantMapExtractor;

public sealed class MapExporter(GameAssets assets)
{
    public void Extract(string map, string output, bool allLevels = false)
    {
        var path = assets.FindMap(map); var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        var rules = new CollisionRules(assets.EngineConfig());
        using var visual = new GlbWriter(); using var player = new GlbWriter(); using var projectile = new GlbWriter();
        var materials = new Materials(visual);
        var visualMeshes = new Dictionary<string, int>();
        var collisionMeshes = new Dictionary<string, CollisionPart[]>();
        var playerMeshes = new Dictionary<string, int>(); var projectileMeshes = new Dictionary<string, int>();
        int components = 0, instances = 0, hidden = 0, noCollision = 0, excluded = 0; var levels = new List<string>(); var failures = new List<string>();
        foreach (var level in assets.Levels(path, allLevels))
        {
            levels.Add(level.Path); Console.WriteLine($"Reading {level.Path}");
            foreach (var component in level.Objects.OfType<UPrimitiveComponent>())
            {
                var componentPath = component.GetPathName();
                if (Excluded(componentPath))
                {
                    // Doors export in their serialized closed state and spawn barriers still
                    // stand; neither exists during a round, so both are dropped entirely.
                    excluded++; continue;
                }
                if (component is not (UStaticMeshComponent or UBrushComponent or USkeletalMeshComponent or UShapeComponent))
                {
                    // Explicitly exclude effects and editor annotations, never unknown geometry.
                    if (component.GetType().Name is "UParticleSystemComponent" or "UArrowComponent" or "UBillboardComponent" or "UTextRenderComponent" or "UDrawSphereComponent" or "USplineComponent") continue;
                    var message = $"Unsupported primitive {component.ExportType}: {component.GetPathName()}";
                    failures.Add(message); Console.Error.WriteLine(message);
                    continue;
                }
                try
                {
                    components++;
                    var actor = component.Outer?.Load();
                    var isHidden = Properties.Get(component, "bHiddenInGame", false) || !Properties.Get(component, "bVisible", true) || !Properties.Get(component, "bRenderInMainPass", true) || Properties.Get(component, "bRenderInTargetViewMode", false) || (actor != null && Properties.Get(actor, "bHidden", false));
                    var collisionEnabled = actor == null || Properties.Get(actor, "bActorEnableCollision", true);
                    var world = Properties.World(component) * level.Transform;
                    if (component is UStaticMeshComponent sm)
                    {
                        if (component.ExportType.Contains("SplineMesh")) throw new NotSupportedException("Spline deformation is not yet supported.");
                        var reference = sm.GetStaticMesh();
                        if (reference.IsNull) continue;
                        var mesh = sm.GetLoadedStaticMesh() ?? throw new InvalidDataException("Missing referenced static mesh.");
                        var body = mesh.BodySetup.IsNull ? null : mesh.BodySetup.Load<UBodySetup>() ?? throw new InvalidDataException("Missing mesh body setup.");
                        var transforms = component is UInstancedStaticMeshComponent ism
                            ? (ism.PerInstanceSMData ?? throw new InvalidDataException("Instanced mesh has no instance array.")).Select(i => Coordinates.Matrix(i.TransformData) * world).ToArray()
                            : [world];
                        if (transforms.Length == 0) continue;
                        int visualIndex = -1;
                        if (!isHidden)
                        {
                            var overrides = Properties.Get<FPackageIndex[]?>(component, "OverrideMaterials");
                            var key = mesh.GetPathName() + "|" + string.Join('|', overrides?.Select(r => r.ResolvedObject?.GetPathName()) ?? []);
                            if (sm.LODData.Any(l => l.OverrideVertexColors != null)) key += "|" + sm.GetPathName();
                            if (!visualMeshes.TryGetValue(key, out visualIndex)) visualMeshes[key] = visualIndex = VisualMesh(visual, materials, mesh, overrides, sm);
                        }
                        else hidden++;
                        foreach (var transform in transforms)
                        {
                            instances++; var label = component.GetPathName() + "#" + instances;
                            var matrix = Coordinates.ToGltf(transform);
                            if (visualIndex >= 0) visual.AddNode(label, visualIndex, matrix);
                            if (collisionEnabled && body != null) AddCollision(body, component, transform, label, mesh);
                        }
                    }
                    else if (component is UBrushComponent brush && collisionEnabled)
                    {
                        var body = brush.GetBodySetup(); if (body != null) AddCollision(body, component, world, component.GetPathName());
                    }
                    else if (component is USkeletalMeshComponent skeletal)
                    {
                        var reference = skeletal.GetSkeletalMesh(); if (reference.IsNull) continue;
                        var mesh = reference.Load<USkinnedAsset>() ?? throw new InvalidDataException("Missing skeletal mesh.");
                        using var dto = new SkeletalMeshDto(mesh, EMeshQuality.Highest, exportMorphTarget: false);
                        if (!isHidden)
                        {
                            var key = mesh.GetPathName() + "|reference-pose";
                            if (!visualMeshes.TryGetValue(key, out var index)) visualMeshes[key] = index = SkeletalVisual(visual, materials, dto);
                            visual.AddNode(component.GetPathName(), index, Coordinates.ToGltf(world), new { pose = "reference" }); instances++;
                        }
                        var physicsRef = Properties.Get<FPackageIndex?>(component, "PhysicsAssetOverride") ?? mesh.PhysicsAsset;
                        if (collisionEnabled && physicsRef is { IsNull: false })
                        {
                            var physics = physicsRef.Load<UPhysicsAsset>() ?? throw new InvalidDataException("Missing skeletal physics asset.");
                            var poses = new Matrix4x4[dto.Bones.Length];
                            for (int i = 0; i < poses.Length; i++) poses[i] = Coordinates.Matrix(dto.Bones[i].Transform) * (dto.Bones[i].ParentIndex >= 0 ? poses[dto.Bones[i].ParentIndex] : Matrix4x4.Identity);
                            foreach (var bodyRef in physics.SkeletalBodySetups)
                            {
                                var body = bodyRef.Load<USkeletalBodySetup>() ?? throw new InvalidDataException("Missing skeletal body.");
                                var bone = Array.FindIndex(dto.Bones, b => b.Name == body.BoneName.Text);
                                if (bone < 0) throw new InvalidDataException("Collision bone not in reference skeleton.");
                                AddCollision(body, component, poses[bone] * world, component.GetPathName() + "/" + body.BoneName.Text);
                            }
                        }
                    }
                    else if (component is UShapeComponent)
                    {
                        if (!collisionEnabled) continue;
                        bool pawn = rules.Blocks(component, null, "Pawn"), projectileBlocks = rules.Blocks(component, null, "Level");
                        if (!pawn && !projectileBlocks) continue;
                        CollisionPart part;
                        if (component is UBoxComponent) part = CollisionGeometry.Box(Coordinates.Vector(Properties.Get(component, "BoxExtent", new CUE4Parse.UE4.Objects.Core.Math.FVector(32))));
                        else if (component is UCapsuleComponent)
                        {
                            var radius = Properties.Get(component, "CapsuleRadius", 22f); var half = Properties.Get(component, "CapsuleHalfHeight", 44f);
                            part = CollisionGeometry.Capsule(radius, Math.Max(0, 2 * (half - radius)), Matrix4x4.Identity);
                        }
                        else if (component is USphereComponent) part = CollisionGeometry.Capsule(Properties.Get(component, "SphereRadius", 32f), 0, Matrix4x4.Identity);
                        else throw new NotSupportedException($"Unsupported blocking shape {component.ExportType}.");
                        AddParts([part], component.GetPathName(), world, component.GetPathName(), pawn, projectileBlocks);
                    }
                }
                catch (Exception e)
                {
                    var message = $"{component.GetPathName()}: {e.Message}"; failures.Add(message); Console.Error.WriteLine("UNSUPPORTED " + message);
                }
            }
        }
        if (failures.Count > 0) throw new InvalidDataException($"Extraction incomplete: {failures.Count} component errors. No final GLBs were written. First: {failures[0]}");
        if (visual.NodeCount == 0 || player.NodeCount == 0 || projectile.NodeCount == 0) throw new InvalidDataException("One or more output scenes are empty; refusing incomplete export.");
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        var staging = Path.Combine(output, ".extract-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(staging);
        var evidence = new { map = path, levels, components, instances, hiddenComponents = hidden, noSimpleShapes = noCollision, coordinateSystem = "right-handed Y-up metres", levelSelection = allLevels ? "all referenced, including mutually exclusive modes" : "always-loaded + game-defined BombMode", state = "serialized initial state; skeletal reference pose; runtime scripts not executed", collisionQuery = "simple; respects UseComplexAsSimple", materialTranslation = "basic diffuse/color; Unreal shaders, decals and lighting are not reproduced" };
        var outputs = new[] { ($"{name}_visual.glb", visual), ($"{name}_player_collision.glb", player), ($"{name}_projectile_collision.glb", projectile) };
        foreach (var (file, writer) in outputs)
        {
            var target = Path.Combine(staging, file); writer.Save(target, evidence);
            _ = SharpGLTF.Schema2.ModelRoot.Load(target, new SharpGLTF.Schema2.ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.Strict });
        }
        foreach (var (file, _) in outputs) File.Move(Path.Combine(staging, file), Path.Combine(output, file), true);
        Directory.Delete(staging); // This uniquely-created directory is now empty.
        Console.WriteLine($"Exported {levels.Count} levels, {instances} mesh instances, {visual.TextureCount} textures. Visual {visual.NodeCount}, player {player.NodeCount}, projectile {projectile.NodeCount} nodes. Excluded {excluded} door/barrier components.");

        static bool Excluded(string path) =>
            path.Contains("DomeSpawnMarker", StringComparison.OrdinalIgnoreCase) ||
            (path.Contains("WindowShield", StringComparison.OrdinalIgnoreCase) && path.Contains("DoorPiece", StringComparison.OrdinalIgnoreCase));

        void AddCollision(UBodySetup body, UPrimitiveComponent component, Matrix4x4 transform, string label, UStaticMesh? sourceMesh = null)
        {
            // The installed game's dedicated projectile blocking components block the Level
            // trace channel (not the Projectile object channel). Do not classify by filename.
            bool pawn = rules.Blocks(component, body, "Pawn"), level = rules.Blocks(component, body, "Level");
            if (!pawn && !level) return;
            var key = body.GetPathName();
            if (!collisionMeshes.TryGetValue(key, out var parts)) collisionMeshes[key] = parts = CollisionGeometry.Extract(body, rules.DefaultComplexity, sourceMesh);
            if (parts.Length == 0) { noCollision++; return; }
            AddParts(parts, key, transform, label, pawn, level);
        }
        void AddParts(CollisionPart[] parts, string key, Matrix4x4 transform, string label, bool pawn, bool level)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i]; var partKey = key + "#" + i;
                if (pawn) Add(player, playerMeshes, "Pawn"); if (level) Add(projectile, projectileMeshes, "Level");
                void Add(GlbWriter writer, Dictionary<string, int> cache, string channel)
                {
                    if (!cache.TryGetValue(partKey, out var index)) cache[partKey] = index = writer.AddMesh(partKey, Coordinates.Convert(part.Geometry, Matrix4x4.Identity));
                    writer.AddNode(label + "/" + i, index, Coordinates.ToGltf(transform), new { sourceBody = key, shape = part.Kind, queryChannel = channel, primitive = part.Parameters });
                }
            }
        }
    }
    private static int VisualMesh(GlbWriter writer, Materials materials, UStaticMesh mesh, FPackageIndex[]? overrides, UStaticMeshComponent component)
    {
        var lod = mesh.RenderData?.LODs?.FirstOrDefault(l => !l.SkipLod) ?? throw new InvalidDataException($"No readable mesh LOD: {mesh.GetPathName()}.");
        var positions = lod.PositionVertexBuffer!.Verts.Select(Coordinates.Vector).ToArray();
        var indices = (lod.IndexBuffer?.Buffer ?? throw new InvalidDataException("Missing visual index buffer.")).Select(i => checked((int)i)).ToArray();
        // Unreal render indices face clockwise relative to their stored vertex normals.
        var geometry = Coordinates.Convert(new(positions, indices), Matrix4x4.Identity, sourceClockwise: true);
        var normals = lod.VertexBuffer!.UV.Select(v => Vector3.Normalize(Coordinates.Direction(new(v.Normal[2].X, v.Normal[2].Y, v.Normal[2].Z)))).ToArray();
        var uv = lod.VertexBuffer.UV.Select(v => v.UV.Length > 0 ? new Vector2(v.UV[0].U, v.UV[0].V) : Vector2.Zero).ToArray();
        var sections = lod.Sections.Select(s =>
        {
            var reference = overrides != null && s.MaterialIndex < overrides.Length && !overrides[s.MaterialIndex].IsNull ? overrides[s.MaterialIndex] : s.MaterialIndex < mesh.Materials.Length ? mesh.Materials[s.MaterialIndex] : null;
            return (s.FirstIndex, checked(s.NumTriangles * 3), materials.Add(reference));
        }).Where(s => s.Item2 > 0).ToArray();
        var lodIndex = Array.IndexOf(mesh.RenderData!.LODs, lod);
        var colors = (lodIndex < component.LODData.Length ? component.LODData[lodIndex].OverrideVertexColors : null)?.Data ?? lod.ColorVertexBuffer?.Data;
        var vertexColors = colors is { Length: > 0 } ? colors.Select(c => new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 1)).ToArray() : null;
        return writer.AddMesh(mesh.GetPathName(), geometry, normals, uv, sections, vertexColors, materials.UsesVertexColors);
    }
    private static int SkeletalVisual(GlbWriter writer, Materials materials, SkeletalMeshDto mesh)
    {
        var lod = mesh.LODs.FirstOrDefault() ?? throw new InvalidDataException("Skeletal mesh has no usable LOD.");
        var geometry = Coordinates.Convert(new(lod.Vertices.Select(v => Coordinates.Vector(v.Position)).ToArray(), lod.Indices.Select(i => checked((int)i)).ToArray()), Matrix4x4.Identity, sourceClockwise: true);
        var normals = lod.Vertices.Select(v => Vector3.Normalize(Coordinates.Direction(new(v.Normal.X, v.Normal.Y, v.Normal.Z)))).ToArray();
        var uv = lod.Vertices.Select(v => new Vector2(v.Uv.U, v.Uv.V)).ToArray();
        var sections = lod.Sections.Select(s => (s.FirstIndex, s.NumFaces * 3, materials.Add(mesh.Materials[s.MaterialIndex].Material))).ToArray();
        return writer.AddMesh("Skeletal reference pose", geometry, normals, uv, sections);
    }
}

