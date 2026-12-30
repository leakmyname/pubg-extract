using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

if (args.Length >= 3 && args[0] == "batch")
{
    var sourceRoot = Path.GetFullPath(args[1]);
    var outputRoot = Path.GetFullPath(args[2]);
    Directory.CreateDirectory(outputRoot);

    var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
        .Where(path =>
        {
            var ext = Path.GetExtension(path);
            return ext.Equals(".uasset", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".umap", StringComparison.OrdinalIgnoreCase);
        })
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    var errors = new ConcurrentQueue<string>();
    var completed = 0;
    var total = files.Length;
    Console.WriteLine($"converting {total} packages from {sourceRoot}");

    Parallel.ForEach(
        files,
        new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
        file =>
        {
            try
            {
                var asset = new UAsset(file, EngineVersion.VER_UE4_18);
                var relative = Path.GetRelativePath(sourceRoot, file);
                var target = Path.Combine(outputRoot, relative + ".json");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, asset.SerializeJson(true));
            }
            catch (Exception ex)
            {
                errors.Enqueue($"{file}\t{ex.GetType().Name}\t{ex.Message}");
            }
            finally
            {
                var done = Interlocked.Increment(ref completed);
                if (done % 100 == 0 || done == total)
                    Console.WriteLine($"progress {done}/{total}, failed {errors.Count}");
            }
        });

    File.WriteAllLines(Path.Combine(outputRoot, "_conversion_errors.tsv"), errors);
    Console.WriteLine($"complete: {total - errors.Count}/{total}; failed: {errors.Count}");
    return errors.Count == 0 ? 0 : 1;
}

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: uassettool <input.uasset|input.umap> <output.json>");
    Console.Error.WriteLine("       uassettool batch <source-dir> <output-dir>");
    return 2;
}

var asset = new UAsset(args[0], EngineVersion.VER_UE4_18);
File.WriteAllText(args[1], asset.SerializeJson(true));
Console.WriteLine($"wrote {args[1]}");
return 0;
