using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Dto;

namespace PubgExtract;

/// <summary>
/// Walks every tile world of the map and records the static mesh instances with their
/// world transforms, so a browser can rebuild the scene from the exported glTF files.
/// </summary>
public static class MapSceneExporter
{
    private const float UnitScale = 0.01f; // UE cm -> glTF metres, same as CUE4Parse

    public sealed class Instance
    {
        public string Mesh = "";
        public string Tile = "";
        public float[] Position = [0, 0, 0];
        public float[] Rotation = [0, 0, 0, 1];
        public float[] Scale = [1, 1, 1];
    }

    public sealed class Scene
    {
        public List<Instance> Instances = [];
        public Dictionary<string, string> Meshes = new();
        public List<string> Tiles = [];
        public HashSet<string> MissingMeshes = [];
    }

    public static Scene Export(DefaultFileProvider provider, string mapFilter, string meshRoot)
    {
        var scene = new Scene();
        var meshRootFull = Path.GetFullPath(meshRoot);

        var worlds = provider.Files.Values
            .Where(f => f.Path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) &&
                        f.Path.Contains(mapFilter, StringComparison.OrdinalIgnoreCase) &&
                        IsIslandMapLevel(Path.GetFileNameWithoutExtension(f.Path)))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ToList();

        foreach (var file in worlds)
        {
            var tileName = Path.GetFileNameWithoutExtension(file.Path);
            var tileId = tileName == "PUBG_Forest" ? "main" : tileName;
            var match = System.Text.RegularExpressions.Regex.Match(tileName, @"x(\d+)_y(\d+)");
            if (match.Success)
                tileId = $"{match.Groups[1].Value}_{match.Groups[2].Value}";

            try
            {
                var package = provider.LoadPackage(file);
                var world = package.GetExports().OfType<UWorld>().FirstOrDefault();
                if (world is null) continue;

                using var dto = new WorldDto(world);
                if (!scene.Tiles.Contains(tileId))
                    scene.Tiles.Add(tileId);

                foreach (var actor in dto.Actors)
                {
                    if (actor.RootComponent is not SceneComponentDto root) continue;
                    Collect(root, FTransform.Identity, tileId, scene, meshRootFull, provider);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"tile {tileName} failed: {ex.Message}");
            }
        }

        return scene;
    }

    private static bool IsIslandMapLevel(string name)
    {
        if (name.Equals("PUBG_Forest", StringComparison.OrdinalIgnoreCase))
            return true;

        return System.Text.RegularExpressions.Regex.IsMatch(name, @"^PUBG_Forest_x\d+_y\d+$");
    }

    private static void Collect(SceneComponentDto component, FTransform parentWorld, string tileId, Scene scene,
        string meshRoot, DefaultFileProvider provider)
    {
        // CUE4Parse's operator gives the child-to-world transform when called as
        // child.Transform * parentWorld.
        var componentWorld = component.Transform * parentWorld;

        switch (component)
        {
            case InstancedStaticMeshComponentDto ism:
                AddMeshInstances(ism.MeshPtr, ism.Transforms, componentWorld, tileId, scene, meshRoot, provider);
                break;
            case MeshComponentDto mesh:
                AddMeshInstances(mesh.MeshPtr, [FTransform.Identity], componentWorld, tileId, scene, meshRoot, provider);
                break;
        }

        foreach (var child in component.Children)
            Collect(child, componentWorld, tileId, scene, meshRoot, provider);
    }

    private static void AddMeshInstances(FPackageIndex meshPtr, FTransform[] transforms,
        FTransform componentTransform, string tileId, Scene scene, string meshRoot, DefaultFileProvider provider)
    {
        if (meshPtr.IsNull) return;

        var resolved = meshPtr.ResolvedObject;
        if (resolved is null) return;

        // Use the object path, e.g. /Game/Arts_Scenes/Meshs/Objects/Balcony_Stairs.Balcony_Stairs
        var objectPath = resolved.GetPathName();
        var lastDot = objectPath.LastIndexOf('.');
        if (lastDot > 0)
            objectPath = objectPath[..lastDot];

        if (!objectPath.StartsWith("/Game/", StringComparison.Ordinal))
            return;

        // /Game/... maps onto ShadowTrackerExtra/Content/...
        var relative = "ShadowTrackerExtra/Content" + objectPath["/Game".Length..];
        var glbRelative = relative + ".glb";

        var glbPath = Path.Combine(meshRoot, glbRelative);
        if (!File.Exists(glbPath))
        {
            scene.MissingMeshes.Add(glbRelative);
            return;
        }

        scene.Meshes[glbRelative] = resolved!.Name.Text;

        foreach (var transform in transforms)
        {
            // component transform is relative to the actor root, instance transform relative to the component
            var world = transform * componentTransform;
            var t = world.Translation;
            var r = world.Rotation;
            var s = world.Scale3D;

            scene.Instances.Add(new Instance
            {
                Mesh = glbRelative,
                Tile = tileId,
                // matches CUE4Parse's glTF writer: SwapYZ(v) = (X, Z, Y)
                Position = [(float)(t.X * UnitScale), (float)(t.Z * UnitScale), (float)(t.Y * UnitScale)],
                Rotation = [(float)r.X, (float)r.Z, (float)r.Y, (float)-r.W],
                Scale = [(float)s.X, (float)s.Z, (float)s.Y],
            });
        }
    }
}
