using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Orbit.Contracts.Profiler;
using Orbit.Contracts.Workloads;

namespace Orbit.Domain.Profiler;

public record ScannedFile(string RelativePath, long SizeBytes);

public record ProjectScanInput(
    string ProjectName,
    string SourceType,
    string SourceTarget,
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyDictionary<string, string> ManifestContents);

/// <summary>
/// Pure, deterministic project analysis: turns a file inventory plus manifest text into a computational profile
/// with per-component optimization factors. No I/O and no load is ever generated.
/// </summary>
public static class ProjectProfiler
{
    public const string Gpu = "gpu_graphics";
    public const string Ai = "ai_ml";
    public const string Media = "media_bandwidth";
    public const string Mem = "memory_data";
    public const string Compute = "compute_runtime";

    private const double BytesPerMb = 1024.0 * 1024.0;
    private const long LargeImageBytes = 250 * 1024;

    private static readonly string[] Categories = [Gpu, Ai, Media, Mem, Compute];

    private static readonly Dictionary<string, string> ExtensionCategory = BuildExtensions();

    private static readonly Dictionary<string, string[]> Keywords = new()
    {
        [Gpu] = ["three", "@react-three", "babylonjs", "webgl", "unity", "unreal", "vulkan"],
        [Ai] = ["torch", "transformers", "diffusers", "tensorflow", "onnxruntime", "vllm", "llama", "scikit-learn", "xgboost", "cuda"],
        [Media] = ["ffmpeg", "opencv", "sharp", "pillow", "gstreamer"],
        [Mem] = ["pandas", "polars", "pyspark", "redis", "postgres", "elasticsearch", "duckdb"],
        [Compute] = ["aspnetcore", "fastapi", "express", "next", "vite", "react", "docker"],
    };

    private static readonly HashSet<string> AiHeavyKeywords = new(StringComparer.Ordinal)
    {
        "torch", "transformers", "diffusers", "cuda", "vllm"
    };

    private static readonly Dictionary<string, Regex> KeywordRegex = Keywords.Values
        .SelectMany(k => k)
        .Distinct()
        .ToDictionary(
            k => k,
            k => new Regex($@"(?<![a-z0-9]){Regex.Escape(k)}(?![a-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant));

    private static readonly Dictionary<string, string> LanguageByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#", [".ts"] = "TypeScript", [".tsx"] = "TypeScript", [".js"] = "JavaScript", [".py"] = "Python",
        [".go"] = "Go", [".rs"] = "Rust", [".java"] = "Java", [".cpp"] = "C++",
    };

    private sealed class Bucket
    {
        public int Files;
        public double Mb;
        public ScannedFile? Largest;
        public List<string> Hits = [];
    }

    public static ComputationalProfileDto Analyze(ProjectScanInput input)
    {
        var buckets = Categories.ToDictionary(c => c, _ => new Bucket());
        var languages = new List<string>();

        foreach (var file in input.Files)
        {
            var ext = Path.GetExtension(file.RelativePath);
            if (LanguageByExtension.TryGetValue(ext, out var language) && !languages.Contains(language))
                languages.Add(language);

            var category = Categorize(ext, file.SizeBytes);
            if (category is null) continue;

            var bucket = buckets[category];
            bucket.Files++;
            bucket.Mb += file.SizeBytes / BytesPerMb;
            if (bucket.Largest is null || file.SizeBytes > bucket.Largest.SizeBytes) bucket.Largest = file;
        }

        var manifestText = BuildManifestText(input.ManifestContents);
        foreach (var category in Categories)
        {
            foreach (var keyword in Keywords[category])
            {
                if (KeywordRegex[keyword].IsMatch(manifestText)) buckets[category].Hits.Add(keyword);
            }
        }

        var gpu = buckets[Gpu];
        var ai = buckets[Ai];
        var media = buckets[Media];
        var mem = buckets[Mem];
        var code = buckets[Compute];

        var aiHeavyKeyword = ai.Hits.Any(AiHeavyKeywords.Contains);
        var hasMlWeights = ai.Files > 0;

        // --- Optimization factors ------------------------------------------------------------------------------
        var scores = new Dictionary<string, double>
        {
            [Gpu] = gpu.Files + gpu.Hits.Count == 0 ? 0 : gpu.Mb * 1.6 + gpu.Files * 3.0 + gpu.Hits.Count * 10.0,
            [Ai] = ai.Files + ai.Hits.Count == 0 ? 0 : ai.Mb * 0.35 + ai.Files * 6.0 + ai.Hits.Count * 12.0,
            [Media] = media.Files + media.Hits.Count == 0 ? 0 : media.Mb * 0.5 + media.Files * 2.0 + media.Hits.Count * 8.0,
            [Mem] = mem.Files + mem.Hits.Count == 0 ? 0 : mem.Mb * 0.25 + mem.Files * 2.0 + mem.Hits.Count * 8.0,
            [Compute] = code.Files + code.Hits.Count == 0 ? 0 : code.Files * 0.4 + code.Mb * 0.5 + code.Hits.Count * 3.0,
        };
        var factors = BuildFactors(scores, buckets);

        // --- Derived requirements ------------------------------------------------------------------------------
        var gpuKeywordHits = gpu.Hits.Count;
        var requiresGpu = gpu.Mb > 5.0
            || (gpuKeywordHits > 0 && (gpu.Mb > 0.5 || media.Mb > 50.0))
            || hasMlWeights
            || aiHeavyKeyword;

        var vram3d = gpu.Files + gpuKeywordHits > 0 ? gpu.Mb * 12.0 + (gpuKeywordHits > 0 ? 512.0 : 0.0) : 0.0;
        var vramAi = hasMlWeights ? ai.Mb * 1.3 : aiHeavyKeyword ? 3072.0 : 0.0;
        var vramMb = requiresGpu ? (long)Math.Clamp(RoundUp(vram3d + vramAi, 512), 2048, 24576) : 0L;

        var aiInference = hasMlWeights || aiHeavyKeyword;
        var exclusiveGpu = vramMb >= 4096 || ai.Mb >= 500.0;

        var cores = 1
            + (requiresGpu ? 1 : 0)
            + (media.Mb > 100 ? 2 : media.Mb > 10 ? 1 : 0)
            + (code.Files > 200 ? 1 : 0) + (code.Files > 1000 ? 1 : 0)
            + (mem.Mb > 100 ? 1 : 0)
            + (aiInference ? 1 : 0);
        var minCores = Math.Clamp(cores, 1, 8);

        var ramEstimate = 256.0 + code.Files * 0.5 + mem.Mb * 3.0 + ai.Mb * 1.25 + gpu.Mb * 6.0 + media.Mb * 1.5
            + mem.Hits.Count * 256.0;
        var minRamMb = (long)Math.Clamp(RoundUp(ramEstimate, 256), 256, 16384);

        var baseLatency = Math.Clamp(
            Math.Round(12.0 + gpu.Mb * 0.9 + media.Mb * 0.6 + (hasMlWeights ? 60.0 + ai.Mb * 0.02 : aiHeavyKeyword ? 40.0 : 0.0)
                + mem.Mb * 0.15 + code.Files * 0.01, 1), 5.0, 2500.0);

        var cpuCost = Math.Round(2.0 + gpu.Mb * 0.10 + media.Mb * 0.12
            + (hasMlWeights ? 18.0 + ai.Mb * 0.005 : aiHeavyKeyword ? 12.0 : 0.0) + mem.Mb * 0.03 + code.Files * 0.004, 2);

        var payloadKb = Math.Round(8.0 + gpu.Mb * 6.0 + media.Mb * 6.0 + mem.Mb * 1.5 + (aiInference ? 24.0 : 0.0), 1);

        var ramPerUser = Math.Round(2.0 + gpu.Mb * 1.2 + media.Mb * 0.8 + (hasMlWeights ? 64.0 : aiHeavyKeyword ? 32.0 : 0.0)
            + mem.Mb * 0.4, 1);

        var exponent = 1.05
            + (requiresGpu ? 0.18 : 0.0)
            + (vramMb >= 4096 ? 0.12 : 0.0)
            + Math.Min(0.2, gpu.Mb / 200.0)
            + (hasMlWeights ? 0.25 : aiHeavyKeyword ? 0.12 : 0.0)
            + Math.Min(0.12, media.Mb / 1000.0)
            + Math.Min(0.1, mem.Mb / 2000.0);
        exponent = Math.Round(Math.Clamp(exponent, 1.05, 1.85), 2);
        var scalingClass = exponent < 1.2 ? "Linear" : exponent < 1.5 ? "Superlinear" : "Exponential";

        var cpuLimit = minCores * 1000.0 * 0.85 / Math.Max(0.1, cpuCost);
        var bandwidthLimit = 125000.0 * 0.85 / Math.Max(1.0, payloadKb);
        var maxRps = Math.Min(cpuLimit, bandwidthLimit);
        if (requiresGpu) maxRps = Math.Min(maxRps, 1400.0 / Math.Max(0.1, cpuCost * 0.85) * 0.85);
        maxRps = Math.Round(Math.Max(1.0, maxRps), 1);

        var capabilities = new List<string>();
        if (requiresGpu) capabilities.Add("gpu.cuda");
        if (minRamMb >= 4096) capabilities.Add("memory.tier");
        if (mem.Mb >= 100.0 || media.Mb >= 100.0) capabilities.Add("storage.high_throughput");

        var stack = Categories.SelectMany(c => buckets[c].Hits).Distinct().Concat(languages).ToList();
        var totalAssetMb = Math.Round(gpu.Mb + ai.Mb + media.Mb + mem.Mb, 1);

        var workload = new CreateWorkloadRequest(
            Name: Slugify(input.ProjectName),
            Runtime: "process",
            Artifact: "orbit-demo-workload",
            Arguments: null,
            HealthPath: "/health",
            Replicas: 1,
            MinCpuCores: minCores,
            MinRamMb: minRamMb,
            RequiredCapabilities: [.. capabilities],
            ExclusiveGpu: exclusiveGpu,
            PreferLowLoad: true,
            PreferLowRtt: true,
            SchedulingStrategy: "ResourceAware");

        return new ComputationalProfileDto(
            ProfileId: $"prof-{Guid.NewGuid():N}"[..17],
            ProjectName: input.ProjectName,
            SourceType: input.SourceType,
            SourceTarget: input.SourceTarget,
            FilesScanned: input.Files.Count,
            TotalAssetMb: totalAssetMb,
            DetectedStack: stack,
            RecommendedMinCpuCores: minCores,
            RecommendedMinRamMb: minRamMb,
            RecommendedMinVramMb: vramMb,
            RequiresGpu: requiresGpu,
            ExclusiveGpu: exclusiveGpu,
            RequiredCapabilities: capabilities,
            BaseLatencyMs: baseLatency,
            CpuCostMsPerRequest: cpuCost,
            PayloadKbPerRequest: payloadKb,
            RamPerConcurrentUserMb: ramPerUser,
            ScalingExponent: exponent,
            ScalingClass: scalingClass,
            EstimatedMaxRpsSingleNode: maxRps,
            OptimizationFactors: factors,
            SuggestedWorkload: workload);
    }

    private static List<OptimizationFactorDto> BuildFactors(
        Dictionary<string, double> scores, Dictionary<string, Bucket> buckets)
    {
        var active = scores.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).ToList();
        if (active.Count == 0) return [];

        var total = active.Sum(kv => kv.Value);
        var impacts = active.Select(kv => Math.Round(kv.Value / total * 100.0, 1)).ToList();
        impacts[0] = Math.Round(100.0 - impacts.Skip(1).Sum(), 1);

        var result = new List<OptimizationFactorDto>();
        for (var i = 0; i < active.Count; i++)
        {
            var category = active[i].Key;
            var impact = impacts[i];
            var (name, fix, reduction) = Describe(category);
            var severity = impact >= 40 ? "Critical" : impact >= 25 ? "High" : impact >= 12 ? "Medium" : "Low";
            result.Add(new OptimizationFactorDto(
                name, category, impact, severity, Evidence(buckets[category]), fix, Math.Round(impact * reduction, 1)));
        }

        // Rounding can reorder equal impacts; keep the list sorted descending.
        return result.OrderByDescending(f => f.ImpactPercent).ToList();
    }

    private static (string Name, string Fix, double Reduction) Describe(string category) => category switch
    {
        Gpu => ("3D Assets & Shaders",
            "Compress meshes with Draco/Meshopt, transcode textures to KTX2/Basis, bake LODs and use instancing; stream assets progressively.",
            0.55),
        Ai => ("AI Model Weights & Frameworks",
            "Quantize to FP16/INT8 (or GGUF), batch requests dynamically, keep warm model pools and export to ONNX/TensorRT.",
            0.50),
        Media => ("Video / Heavy Textures / Audio",
            "Serve AVIF/WebP via a CDN with responsive sizes, use hardware encode (NVENC/QSV) and adaptive-bitrate streaming.",
            0.45),
        Mem => ("Datasets & In-Memory Stores",
            "Stream with columnar projections and predicate pushdown, memory-map datasets, index hot keys and cap cache sizes.",
            0.40),
        _ => ("Application & API Logic",
            "Use async I/O with connection pooling, cache hot responses and trim bundle/startup cost.",
            0.30),
    };

    private static string Evidence(Bucket bucket)
    {
        var sb = new StringBuilder();
        if (bucket.Files > 0 && bucket.Largest is not null)
        {
            sb.Append(bucket.Files).Append(" file(s), ").Append(F(bucket.Mb)).Append(" MB; largest: ")
              .Append(bucket.Largest.RelativePath).Append(" (").Append(F(bucket.Largest.SizeBytes / BytesPerMb)).Append(" MB)");
        }
        else
        {
            sb.Append("No matching files");
        }
        if (bucket.Hits.Count > 0) sb.Append("; dependencies: ").Append(string.Join(", ", bucket.Hits));
        return sb.ToString();
    }

    private static string F(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string? Categorize(string extension, long sizeBytes)
    {
        var ext = extension.ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg") return sizeBytes > LargeImageBytes ? Media : null;
        return ExtensionCategory.TryGetValue(ext, out var category) ? category : null;
    }

    private static string BuildManifestText(IReadOnlyDictionary<string, string> manifests)
    {
        var sb = new StringBuilder();
        foreach (var (path, content) in manifests)
        {
            var name = Path.GetFileName(path);
            sb.Append(' ').Append(content.ToLowerInvariant()).Append('\n');
            // Names and SDK markers that carry stack information without containing the keyword verbatim.
            if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase)) sb.Append(" docker \n");
            if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
                content.Contains("Sdk.Web", StringComparison.OrdinalIgnoreCase)) sb.Append(" aspnetcore \n");
        }
        return sb.ToString();
    }

    private static double RoundUp(double value, double step) => Math.Ceiling(value / step) * step;

    private static string Slugify(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > 48) slug = slug[..48].Trim('-');
        return slug.Length == 0 ? "project" : slug;
    }

    private static Dictionary<string, string> BuildExtensions()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string category, params string[] extensions)
        {
            foreach (var e in extensions) map[e] = category;
        }

        Add(Gpu, ".glb", ".gltf", ".fbx", ".obj", ".blend", ".stl", ".hdr", ".exr", ".usd", ".usdz");
        Add(Ai, ".onnx", ".pt", ".pth", ".safetensors", ".gguf", ".ckpt", ".h5", ".tflite", ".pb");
        Add(Media, ".mp4", ".mov", ".mkv", ".avi", ".webm", ".wav", ".tga", ".bmp", ".psd", ".tiff");
        Add(Mem, ".parquet", ".csv", ".db", ".sqlite", ".sql", ".arrow", ".feather", ".ndjson");
        Add(Compute, ".cs", ".ts", ".tsx", ".js", ".py", ".go", ".rs", ".java", ".cpp");
        return map;
    }
}
