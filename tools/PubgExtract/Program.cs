using System.Text;
using CUE4Parse;
using CUE4Parse.Compression;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Localization;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Exporters;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Sounds;
using Newtonsoft.Json;
using Serilog;
using Serilog.Sinks.SystemConsole.Themes;

namespace PubgExtract;

public static class Program
{
    private static readonly string[] ExportFolders =
    {
        "Textures",
        "Models",
        "Audio",
        "Properties",
        "RawData",
    };

    public static async Task<int> Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: pubgextract <pak-dir-or-file> <output-dir> <mode>");
            Console.Error.WriteLine("  mode: textures | models | audio | properties | all");
            return 2;
        }

        var input = args[0];
        var outputDir = args[1];
        var mode = args[2].ToLowerInvariant();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.Console(theme: AnsiConsoleTheme.Code)
            .CreateLogger();
        CUE4ParseLog.UseLogger(Log.Logger);

        await ZlibHelper.InitializeAsync();

        var version = new VersionContainer(EGame.GAME_PUBGMobile, ETexturePlatform.DesktopMobile);
        DefaultFileProvider provider;
        if (File.Exists(input))
        {
            provider = new DefaultFileProvider(Path.GetDirectoryName(input)!, SearchOption.TopDirectoryOnly, true, version);
        }
        else
        {
            provider = new DefaultFileProvider(input, SearchOption.AllDirectories, true, version);
        }

        provider.Initialize();
        provider.PostMount();

        Console.WriteLine($"provider files: {provider.Files.Count}");

        if (mode == "locres")
        {
            return ExportLocalization(provider, outputDir);
        }

        if (mode == "worldprobe")
        {
            return ProbeWorld(provider);
        }

        if (mode == "mapscene")
        {
            return ExportMapScene(provider, outputDir);
        }

        var packages = provider.Files.Values
            .Where(f => f.IsUePackage)
            .ToList();

        var filter = Environment.GetEnvironmentVariable("PUBG_FILTER");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            packages = packages
                .Where(f => f.Path.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("PUBG_LIMIT"), out var limit) && limit > 0)
        {
            packages = packages.Take(limit).ToList();
        }

        Console.WriteLine($"ue packages: {packages.Count}");

        var rootDir = Path.GetFullPath(outputDir);
        var options = new ExportOptions(
            meshFormat: EMeshFormat.Gltf2,
            texturePlatform: ETexturePlatform.DesktopMobile,
            textureFormat: ETextureFormat.Png,
            exportMaterials: true)
        {
            Directories = new ExportDirectories
            {
                RawDataDirectory = Path.Combine(rootDir, "RawData"),
                PropertiesDirectory = Path.Combine(rootDir, "Properties"),
                TextureDirectory = Path.Combine(rootDir, "Textures"),
                AudioDirectory = Path.Combine(rootDir, "Audio"),
                ModelDirectory = Path.Combine(rootDir, "Models"),
            },
        };

        var doTextures = mode is "textures" or "all";
        var doModels = mode is "models" or "all";
        var doAudio = mode is "audio" or "all";
        var doProperties = mode is "properties" or "all";

        var counters = new Counters();
        var exported = 0;
        var batchSize = 64;

        for (var offset = 0; offset < packages.Count; offset += batchSize)
        {
            var session = new ExportSession
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1),
            };

            foreach (var pkg in packages.Skip(offset).Take(batchSize))
            {
                try
                {
                    var package = provider.LoadPackage(pkg);
                    foreach (var export in package.GetExports())
                    {
                        switch (export)
                        {
                            case UTexture texture when doTextures:
                                counters.Textures++;
                                session.Add(texture);
                                break;
                            case USoundWave sound when doAudio:
                                counters.Sounds++;
                                ExportSound(sound, pkg, outputDir);
                                break;
                            case USkeletalMesh skinned when doModels:
                                counters.SkeletalMeshes++;
                                session.Add(skinned);
                                break;
                            case UStaticMesh staticMesh when doModels:
                                counters.StaticMeshes++;
                                session.Add(staticMesh);
                                break;
                            case UAnimSequence anim when doModels:
                                counters.Animations++;
                                session.Add(anim);
                                break;
                            case USkeleton skeleton when doModels:
                                counters.Skeletons++;
                                session.Add(skeleton);
                                break;
                            default:
                                if (doProperties)
                                {
                                    counters.Properties++;
                                    session.Add(new JsonPropertiesExporter(export));
                                }
                                break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    counters.Failed++;
                    Log.Debug("skip {Path}: {Error}", pkg.Name, ex.Message);
                }
            }

            var results = await session.RunAsync(outputDir, options);
            exported += results.Count;
            Console.WriteLine($"batch {offset / batchSize + 1}: exported {results.Count} items");
        }

        Console.WriteLine($"queued: textures={counters.Textures} sounds={counters.Sounds} " +
                          $"skeletal={counters.SkeletalMeshes} static={counters.StaticMeshes} " +
                          $"anim={counters.Animations} skeleton={counters.Skeletons} props={counters.Properties}");

        Console.WriteLine($"total exported: {exported}");
        Console.WriteLine($"failed packages: {counters.Failed}");
        return 0;
    }

    private static int ExportLocalization(DefaultFileProvider provider, string outputDir)
    {
        var root = Path.GetFullPath(outputDir);
        var count = 0;
        var failed = 0;
        foreach (var file in provider.Files.Values)
        {
            var ext = Path.GetExtension(file.Path).ToLowerInvariant();
            if (ext is not (".locres" or ".locmeta"))
                continue;

            try
            {
                if (!file.TryCreateReader(out var archive))
                    continue;

                using (archive)
                {
                    object resource = ext == ".locres"
                        ? new FTextLocalizationResource(archive)
                        : new FTextLocalizationMetaDataResource(archive);
                    var target = Path.Combine(root, "Localization", file.Path + ".json");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllText(target, JsonConvert.SerializeObject(resource, Formatting.Indented));
                    count++;
                }
            }
            catch (Exception ex)
            {
                failed++;
                Log.Warning("localization failed {Path}: {Error}", file.Path, ex.Message);
            }
        }

        Console.WriteLine($"localization exported: {count}, failed: {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static int ProbeWorld(DefaultFileProvider provider)
    {
        var filter = Environment.GetEnvironmentVariable("PUBG_FILTER") ?? "PUBG_Forest/PUBG_Forest.umap";
        var file = provider.Files.Values.FirstOrDefault(f =>
            f.Path.Contains(filter, StringComparison.OrdinalIgnoreCase));
        if (file is null)
        {
            Console.Error.WriteLine($"map not found: {filter}");
            foreach (var candidate in provider.Files.Values
                         .Where(f => f.Path.Contains("PUBG_Forest", StringComparison.OrdinalIgnoreCase) &&
                                     f.Path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                         .Take(20))
                Console.Error.WriteLine($"candidate: {candidate.Path}");
            return 2;
        }

        Console.WriteLine($"world: {file.Path}");
        var package = provider.LoadPackage(file);
        var world = package.GetExports().OfType<UWorld>().FirstOrDefault();
        if (world is null)
        {
            Console.Error.WriteLine($"no UWorld export in {file.Path}");
            Console.Error.WriteLine(string.Join(", ", package.GetExports().Select(e => e.ExportType).Distinct()));
            return 3;
        }

        using var dto = new WorldDto(world);
        Console.WriteLine($"actors={dto.Actors.Count} streaming={dto.StreamingLevels.Count}");

        if (world.WorldComposition?.Load<UWorldComposition>() is { } composition)
        {
            Console.WriteLine($"world_composition tiles={composition.Tiles.Length} root={composition.WorldRoot}");
            foreach (var tile in composition.Tiles.Take(20))
            {
                Console.WriteLine($"tile {tile.PackageName.Text} pos={tile.Info.Position} boundsMin={tile.Info.Bounds.Min} boundsMax={tile.Info.Bounds.Max} layer={tile.Info.Layer.Name}");
            }
        }
        else
        {
            Console.WriteLine("world_composition: none");
        }

        foreach (var actor in dto.Actors.Take(30))
        {
            Console.WriteLine($"actor {actor.Name} type={actor.GetType().Name} root={actor.RootComponent?.GetType().Name}");
            if (actor.RootComponent is { } root)
                Console.WriteLine($"  root transform T={root.Transform.Translation} R={root.Transform.Rotation} S={root.Transform.Scale3D}");
            Walk(actor.RootComponent, "  ");
        }

        return 0;

        static void Walk(SceneComponentDto component, string indent)
        {
            if (component is null) return;
            if (component is MeshComponentDto mesh)
            {
                var meshObject = mesh.MeshPtr.Load();
                var resolved = mesh.MeshPtr.ResolvedObject;
                Console.WriteLine($"{indent}mesh component={component.Name} ptr={mesh.MeshPtr.Name} resolved={resolved?.GetPathName()} package={resolved?.Package?.Name} obj={meshObject?.GetPathName()} owner={meshObject?.Owner?.Name}");
            }
            foreach (var child in component.Children)
                Walk(child, indent + "  ");
        }
    }

    private static int ExportMapScene(DefaultFileProvider provider, string outputDir)
    {
        var mapFilter = Environment.GetEnvironmentVariable("PUBG_MAP") ?? "Maps/PUBG_Forest/";
        var meshRoot = Environment.GetEnvironmentVariable("PUBG_MESHROOT")
            ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputDir)) ?? ".", "03_Models_GLTF");

        Console.WriteLine($"map filter: {mapFilter}");
        Console.WriteLine($"mesh root:  {meshRoot}");

        var scene = MapSceneExporter.Export(provider, mapFilter, meshRoot);

        var root = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(root);

        var payload = new
        {
            generator = "PubgExtract / CUE4Parse",
            map = mapFilter,
            unitScale = 0.01,
            tiles = scene.Tiles,
            meshes = scene.Meshes,
            missingMeshes = scene.MissingMeshes.OrderBy(x => x).ToArray(),
            instances = scene.Instances,
        };

        var jsonPath = Path.Combine(root, "scene.json");
        File.WriteAllText(jsonPath, JsonConvert.SerializeObject(payload, Formatting.None));

        Console.WriteLine($"tiles={scene.Tiles.Count} meshes={scene.Meshes.Count} instances={scene.Instances.Count} missing={scene.MissingMeshes.Count}");
        Console.WriteLine($"wrote {jsonPath} ({new FileInfo(jsonPath).Length} bytes)");
        return 0;
    }

    private static void ExportSound(USoundWave sound, CUE4Parse.FileProvider.Objects.GameFile pkg, string outputDir)
    {
        try
        {
            sound.Decode(true, out var format, out var data);
            if (data is null || data.Length == 0) return;
            var name = sound.Name + "." + format.ToString().ToLowerInvariant();
            var rel = Path.Combine("Audio", pkg.Path);
            var target = Path.Combine(outputDir, rel, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, data);
        }
        catch (Exception ex)
        {
            Log.Debug("sound decode failed {Name}: {Error}", sound.Name, ex.Message);
        }
    }

    private sealed class Counters
    {
        public int Textures;
        public int Sounds;
        public int SkeletalMeshes;
        public int StaticMeshes;
        public int Animations;
        public int Skeletons;
        public int Properties;
        public int Failed;
    }
}
