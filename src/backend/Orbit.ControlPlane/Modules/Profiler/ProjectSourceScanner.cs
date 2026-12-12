using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Contracts.Profiler;
using Orbit.Domain.Profiler;

namespace Orbit.ControlPlane.Modules.Profiler;

/// <summary>Turns a preset, a local folder or a GitHub repository into a <see cref="ProjectScanInput"/>.</summary>
public sealed class ProjectSourceScanner
{
    private const int MaxLocalFiles = 4000;
    private const int MaxLocalManifests = 12;
    private const int MaxGitHubManifests = 6;
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxGitHubFiles = 50_000;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", "dist", ".venv", "__pycache__", ".vs"
    };

    private static readonly string[] ManifestNames =
        ["package.json", "requirements.txt", "pyproject.toml", "Dockerfile", "go.mod", "Cargo.toml"];

    private static readonly string[] GitHubManifestNames =
        ["package.json", "requirements.txt", "pyproject.toml", "Dockerfile", "go.mod"];

    private static readonly Regex GitHubTarget = new(
        @"^(?:https?://)?(?:www\.)?(?:github\.com/)?(?<owner>[A-Za-z0-9_.-]+)/(?<repo>[A-Za-z0-9_.-]+?)(?:\.git)?(?:/.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;

    public ProjectSourceScanner(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ORBIT-Profiler", "1.0"));
    }

    public List<ProfilerPresetSummaryDto> GetPresets() =>
        Presets.Select(p => new ProfilerPresetSummaryDto(p.Id, p.Name, p.Description, p.Highlights)).ToList();

    public async Task<(ProjectScanInput? Input, string? Error, int StatusCode)> ScanAsync(
        AnalyzeProjectRequest req, CancellationToken ct = default)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.SourceType) || string.IsNullOrWhiteSpace(req.Target))
            return (null, "SourceType and Target are required.", 400);

        var target = req.Target.Trim();
        return req.SourceType.Trim().ToLowerInvariant() switch
        {
            "preset" => ScanPreset(target, req.CustomName),
            "local" => ScanLocal(target, req.CustomName, ct),
            "github" => await ScanGitHubAsync(target, req.CustomName, ct),
            _ => (null, $"Unknown SourceType '{req.SourceType}'. Use 'github', 'local' or 'preset'.", 400),
        };
    }

    // ---------------------------------------------------------------- preset

    private static (ProjectScanInput?, string?, int) ScanPreset(string id, string? customName)
    {
        var preset = Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return (null, $"Unknown preset '{id}'. Available: {string.Join(", ", Presets.Select(p => p.Id))}.", 404);

        var input = preset.Build();
        if (!string.IsNullOrWhiteSpace(customName)) input = input with { ProjectName = customName.Trim() };
        return (input, null, 200);
    }

    // ----------------------------------------------------------------- local

    private static (ProjectScanInput?, string?, int) ScanLocal(string target, string? customName, CancellationToken ct)
    {
        string full;
        try { full = Path.GetFullPath(target); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, $"Invalid folder path: {ex.Message}", 400);
        }

        if (Path.GetPathRoot(full) == full)
            return (null, "Refusing to scan a filesystem root. Choose a project folder.", 400);
        if (!Path.IsPathRooted(target) && !Directory.Exists(full))
        {
            var parent = new DirectoryInfo(Directory.GetCurrentDirectory()).Parent;
            for (var i = 0; i < 6 && parent is not null; i++, parent = parent.Parent)
            {
                var candidate = Path.Combine(parent.FullName, target);
                if (!Directory.Exists(candidate)) continue;
                full = Path.GetFullPath(candidate);
                break;
            }
        }

        if (!Directory.Exists(full))
            return (null, $"Folder not found: '{full}'.", 404);

        var root = new DirectoryInfo(full);
        var files = new List<ScannedFile>();
        var manifests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);

        while (pending.Count > 0 && files.Count < MaxLocalFiles)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Pop();

            IEnumerable<FileSystemInfo> entries;
            try { entries = directory.EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }

            foreach (var entry in entries)
            {
                if (files.Count >= MaxLocalFiles) break;

                if (entry is DirectoryInfo sub)
                {
                    if (SkippedDirectories.Contains(sub.Name) || sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    pending.Push(sub);
                    continue;
                }

                if (entry is not FileInfo file) continue;
                var relative = Path.GetRelativePath(full, file.FullName).Replace('\\', '/');
                long size;
                try { size = file.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                files.Add(new ScannedFile(relative, size));

                if (manifests.Count < MaxLocalManifests && size <= MaxManifestBytes && IsManifest(file.Name))
                {
                    try { manifests[relative] = File.ReadAllText(file.FullName); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        var name = string.IsNullOrWhiteSpace(customName) ? root.Name : customName.Trim();
        return (new ProjectScanInput(name, "local", full, files, manifests), null, 200);
    }

    private static bool IsManifest(string fileName) =>
        ManifestNames.Contains(fileName, StringComparer.OrdinalIgnoreCase) ||
        fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- github

    private async Task<(ProjectScanInput?, string?, int)> ScanGitHubAsync(string target, string? customName, CancellationToken ct)
    {
        var match = GitHubTarget.Match(target);
        if (!match.Success)
            return (null, "Could not parse GitHub target. Use https://github.com/{owner}/{repo} or {owner}/{repo}.", 400);

        var owner = match.Groups["owner"].Value;
        var repo = match.Groups["repo"].Value;
        var slug = $"{owner}/{repo}";

        try
        {
            using var repoResponse = await GetApiAsync($"https://api.github.com/repos/{owner}/{repo}", ct);
            var repoError = ErrorFor(repoResponse, slug);
            if (repoError is not null) return (null, repoError.Value.Message, repoError.Value.Status);

            string branch;
            using (var doc = JsonDocument.Parse(await repoResponse.Content.ReadAsStringAsync(ct)))
            {
                branch = doc.RootElement.TryGetProperty("default_branch", out var b) && b.GetString() is { Length: > 0 } name
                    ? name
                    : "main";
            }

            using var treeResponse = await GetApiAsync(
                $"https://api.github.com/repos/{owner}/{repo}/git/trees/{Uri.EscapeDataString(branch)}?recursive=1", ct);
            var treeError = ErrorFor(treeResponse, slug);
            if (treeError is not null) return (null, treeError.Value.Message, treeError.Value.Status);

            var files = new List<ScannedFile>();
            using (var doc = JsonDocument.Parse(await treeResponse.Content.ReadAsStringAsync(ct)))
            {
                if (doc.RootElement.TryGetProperty("tree", out var tree))
                {
                    foreach (var item in tree.EnumerateArray())
                    {
                        if (files.Count >= MaxGitHubFiles) break;
                        if (item.GetProperty("type").GetString() != "blob") continue;
                        var path = item.GetProperty("path").GetString();
                        if (string.IsNullOrEmpty(path) || path.Split('/').Any(SkippedDirectories.Contains)) continue;
                        var size = item.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0L;
                        files.Add(new ScannedFile(path, size));
                    }
                }
            }

            var manifests = await FetchManifestsAsync(owner, repo, branch, files, ct);
            var projectName = string.IsNullOrWhiteSpace(customName) ? repo : customName.Trim();
            return (new ProjectScanInput(projectName, "github", $"https://github.com/{slug}", files, manifests), null, 200);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return (null, $"Could not reach GitHub for '{slug}': {ex.Message}. Check the network connection and try again, or scan a local folder.", 502);
        }
    }

    private async Task<Dictionary<string, string>> FetchManifestsAsync(
        string owner, string repo, string branch, List<ScannedFile> files, CancellationToken ct)
    {
        var manifests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();

        foreach (var name in GitHubManifestNames)
        {
            var path = files.Select(f => f.RelativePath)
                .Where(p => p.Split('/')[^1].Equals(name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Count(c => c == '/')).FirstOrDefault();
            if (path is not null) candidates.Add(path);
        }

        var csproj = files.Select(f => f.RelativePath)
            .Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Count(c => c == '/')).FirstOrDefault();
        if (csproj is not null) candidates.Add(csproj);

        foreach (var path in candidates.Take(MaxGitHubManifests))
        {
            var size = files.First(f => f.RelativePath == path).SizeBytes;
            if (size > MaxManifestBytes) continue;

            var url = $"https://raw.githubusercontent.com/{owner}/{repo}/{EscapePath(branch)}/{EscapePath(path)}";
            try
            {
                using var response = await _http.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode) continue; // Optional manifests may be missing.
                var text = await response.Content.ReadAsStringAsync(ct);
                manifests[path] = text.Length > MaxManifestBytes ? text[..MaxManifestBytes] : text;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Manifest fetch is best effort.
            }
        }

        return manifests;
    }

    private Task<HttpResponseMessage> GetApiAsync(string url, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return _http.SendAsync(request, ct);
    }

    private static (string Message, int Status)? ErrorFor(HttpResponseMessage response, string slug)
    {
        if (response.IsSuccessStatusCode) return null;
        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => ($"GitHub repository '{slug}' was not found, or it is private.", 404),
            HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
                ("GitHub API rate limit reached. Wait a few minutes and retry, or scan a local clone of the repository.", 502),
            _ => ($"GitHub returned {(int)response.StatusCode} for '{slug}'. Try again later or scan a local clone.", 502),
        };
    }

    private static string EscapePath(string path) =>
        string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    // --------------------------------------------------------------- presets

    private sealed record Preset(string Id, string Name, string Description, List<string> Highlights, Func<ProjectScanInput> Build);

    private static long Mb(double megabytes) => (long)(megabytes * 1024 * 1024);

    private static readonly IReadOnlyList<Preset> Presets =
    [
        new("3d-web-showcase",
            "3D WebGL Product Showcase",
            "Interactive 4K product configurator rendered in the browser with Three.js and React.",
            ["showroom_4k.glb (48 MB)", "4K PNG textures (64 MB)", "Three.js + React"],
            () => new ProjectScanInput(
                "3D WebGL Product Showcase", "preset", "3d-web-showcase",
                [
                    new("public/models/showroom_4k.glb", Mb(48)),
                    new("public/textures/albedo_4k.png", Mb(16)),
                    new("public/textures/normal_4k.png", Mb(16)),
                    new("public/textures/roughness_4k.png", Mb(16)),
                    new("public/textures/ambient_occlusion_4k.png", Mb(16)),
                    new("package.json", 1_400),
                    new("vite.config.ts", 600),
                    .. CodeFiles("src/components/Part", ".tsx", 36, 6_000),
                ],
                new Dictionary<string, string>
                {
                    ["package.json"] = """{"dependencies":{"three":"^0.170.0","@react-three/fiber":"^8.17.0","react":"^18.3.0"},"devDependencies":{"vite":"^5.4.0"}}"""
                })),

        new("llm-inference-api",
            "Multimodal Vision-LLM API",
            "FastAPI service serving a PyTorch vision-language model plus a ResNet classifier.",
            ["PyTorch + Transformers + FastAPI", "vision-llm-fp32.safetensors (3.8 GB)", "resnet50.onnx (98 MB)"],
            () => new ProjectScanInput(
                "Multimodal Vision-LLM API", "preset", "llm-inference-api",
                [
                    new("models/vision-llm-fp32.safetensors", Mb(3.8 * 1024)),
                    new("models/resnet50.onnx", Mb(98)),
                    new("requirements.txt", 300),
                    new("Dockerfile", 500),
                    .. CodeFiles("app/module_", ".py", 30, 4_500),
                ],
                new Dictionary<string, string>
                {
                    ["requirements.txt"] = "torch==2.4.0\ntransformers==4.44.0\nfastapi==0.112.0\nuvicorn\npillow\nnumpy\n",
                    ["Dockerfile"] = "FROM nvidia/cuda:12.1.0-runtime-ubuntu22.04\nCOPY . /app\nCMD [\"uvicorn\",\"app.main:app\"]\n"
                })),

        new("video-transcoder",
            "4K Video Transcoding Pipeline",
            "Batch and streaming transcoder built on FFmpeg and OpenCV.",
            ["FFmpeg + OpenCV", "420 MB raw .mov/.mp4 streams"],
            () => new ProjectScanInput(
                "4K Video Transcoding Pipeline", "preset", "video-transcoder",
                [
                    new("samples/raw_4k_a.mov", Mb(180)),
                    new("samples/raw_4k_b.mov", Mb(140)),
                    new("samples/live_stream.mp4", Mb(100)),
                    new("requirements.txt", 200),
                    .. CodeFiles("pipeline/stage_", ".py", 20, 5_000),
                ],
                new Dictionary<string, string>
                {
                    ["requirements.txt"] = "ffmpeg-python\nopencv-python\nnumpy\n"
                })),

        new("high-mem-analytics",
            "Real-Time Telemetry Analytics",
            "ASP.NET Core API aggregating large columnar telemetry datasets with Polars and Pandas.",
            ["Polars + Pandas + ASP.NET Core", "650 MB .parquet datasets"],
            () => new ProjectScanInput(
                "Real-Time Telemetry Analytics", "preset", "high-mem-analytics",
                [
                    new("data/telemetry_q1.parquet", Mb(130)),
                    new("data/telemetry_q2.parquet", Mb(130)),
                    new("data/telemetry_q3.parquet", Mb(130)),
                    new("data/telemetry_q4.parquet", Mb(130)),
                    new("data/telemetry_archive.parquet", Mb(130)),
                    new("Analytics.Api.csproj", 900),
                    new("requirements.txt", 100),
                    .. CodeFiles("src/Handlers/Handler", ".cs", 60, 5_000),
                ],
                new Dictionary<string, string>
                {
                    ["Analytics.Api.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>",
                    ["requirements.txt"] = "polars\npandas\n"
                })),
    ];

    private static IEnumerable<ScannedFile> CodeFiles(string prefix, string extension, int count, long size) =>
        Enumerable.Range(1, count).Select(i => new ScannedFile($"{prefix}{i}{extension}", size));
}
