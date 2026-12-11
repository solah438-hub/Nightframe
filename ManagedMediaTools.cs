using System.IO.Compression;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Nightframe;

internal sealed class ManagedMediaTools(string root)
{
    internal enum Tool { Downloader, Ffmpeg, Subtitles }
    private sealed record Release([property: JsonPropertyName("tag_name")] string Tag, Asset[] Assets);
    private sealed record Asset(string Name, string? Digest, long Size,
        [property: JsonPropertyName("browser_download_url")] string DownloadUrl);
    private sealed record PythonPackage(PythonPackageInfo Info);
    private sealed record PythonPackageInfo(string Version);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);
    private static readonly Tool[] Tools = Enum.GetValues<Tool>();
    private string Bin(Tool tool) => Path.Combine(root, Executable(tool)[..^4]);

    static ManagedMediaTools() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Nightframe-MediaTools/1.0");

    internal static string Executable(Tool tool) => tool switch
    {
        Tool.Downloader => "yt-dlp.exe",
        Tool.Ffmpeg => "ffmpeg.exe",
        Tool.Subtitles => "ffsubsync.exe",
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    internal string? Version(Tool tool)
    {
        var bin = Bin(tool);
        if (!File.Exists(Path.Combine(bin, Executable(tool))) ||
            (tool == Tool.Ffmpeg && !File.Exists(Path.Combine(bin, "ffprobe.exe")))) return null;
        try { return File.ReadAllText(Path.Combine(bin, "version.txt")).Trim(); }
        catch (IOException) { return null; }
    }

    internal void RegisterPath(bool publishUserPath = false)
    {
        var bins = Tools.Where(tool => Version(tool) is not null).Select(Bin).ToArray();
        if (bins.Length == 0) return;
        var processPath = Environment.GetEnvironmentVariable("PATH");
        var searchPath = MergePath(processPath, bins, prepend: true);
        if (searchPath != processPath) Environment.SetEnvironmentVariable("PATH", searchPath);
        if (!publishUserPath || !OperatingSystem.IsWindows()) return;
        using var environment = Registry.CurrentUser.CreateSubKey("Environment");
        var userPath = environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var updatedPath = MergePath(userPath, bins, prepend: false);
        if (updatedPath == userPath) return;
        var kind = userPath is null ? RegistryValueKind.ExpandString : environment.GetValueKind("Path");
        environment.SetValue("Path", updatedPath, kind);
        // Notify Explorer so new shells receive the updated environment.
        SendMessageTimeout((IntPtr)0xffff, 0x001A, UIntPtr.Zero, "Environment", 0x0002, 2000, out _);
    }

    internal async Task VerifyOnPathAsync(Tool tool, CancellationToken ct)
    {
        var expected = Bin(tool);
        foreach (var name in ToolExecutables(tool))
        {
            var found = MediaTools.Find("", name);
            if (!string.Equals(found, Path.Combine(expected, name), StringComparison.OrdinalIgnoreCase))
                throw new IOException($"{name} could not be found on Nightframe’s PATH.");
            await VerifyCommandAsync(found!, tool, ct);
        }
    }

    private static string[] ToolExecutables(Tool tool) =>
        tool == Tool.Ffmpeg ? ["ffmpeg.exe", "ffprobe.exe"] : [Executable(tool)];

    private static Task<(string Output, string Log)> VerifyCommandAsync(string executable, Tool tool, CancellationToken ct) =>
        MediaTools.RunAsync(executable, tool switch
        {
            Tool.Ffmpeg => ["-version"],
            Tool.Downloader => ["--ignore-config", "--version"],
            _ => ["--version"]
        }, ct);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
        string lParam, uint flags, uint timeout, out UIntPtr result);

    internal static string MergePath(string? path, string[] bins, bool prepend)
    {
        var entries = (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        string Key(string value) => Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')).TrimEnd('\\', '/');
        var keys = bins.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (prepend)
            return string.Join(Path.PathSeparator, bins.Concat(entries.Where(entry => !keys.Contains(Key(entry)))));
        var present = entries.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = bins.Where(bin => present.Add(Key(bin))).ToArray();
        if (missing.Length == 0) return path ?? "";
        return string.Join(Path.PathSeparator, new[] { (path ?? "").TrimEnd(Path.PathSeparator) }
            .Where(value => value.Length > 0).Concat(missing));
    }

    internal async Task<bool> UpdateAsync(Tool tool, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        // Prevent another Nightframe process from swapping a directory during this update.
        using var lease = new FileStream(Path.Combine(root, "install.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var active = Bin(tool);
        if (!Directory.Exists(active) && Directory.Exists(active + ".previous"))
            Directory.Move(active + ".previous", active);
        var stage = Path.Combine(root, ".stage-" + Guid.NewGuid().ToString("N"));
        var candidate = Path.Combine(stage, "bin");
        Directory.CreateDirectory(candidate);
        try
        {
            progress?.Report("Checking the latest version…");
            string version;
            if (tool == Tool.Subtitles)
            {
                var package = await Http.GetFromJsonAsync<PythonPackage>("https://pypi.org/pypi/ffsubsync/json", Json, ct);
                version = package?.Info.Version ?? throw new IOException("PyPI did not report a version.");
                if (Version(tool) == version) return false;
                await InstallSubtitlesAsync(version, stage, candidate, progress, ct);
            }
            else
            {
                var repository = tool == Tool.Downloader ? "yt-dlp/yt-dlp" : "GyanD/codexffmpeg";
                var release = await LatestAsync(repository, ct);
                version = release.Tag;
                if (Version(tool) == version) return false;
                var asset = tool == Tool.Downloader
                    ? release.Assets.SingleOrDefault(item => item.Name == "yt-dlp.exe")
                    : release.Assets.SingleOrDefault(item => item.Name.EndsWith("-essentials_build.zip", StringComparison.Ordinal));
                var download = Path.Combine(stage, tool == Tool.Downloader ? "yt-dlp.exe" : "ffmpeg.zip");
                progress?.Report("Downloading and verifying the Windows build…");
                await DownloadAsync(asset, repository, download, progress, ct);
                if (tool == Tool.Downloader) File.Move(download, Path.Combine(candidate, "yt-dlp.exe"));
                else await ExtractFilesAsync(download, candidate, ["ffmpeg.exe", "ffprobe.exe"], ct);
            }

            progress?.Report("Checking the installed commands…");
            foreach (var name in ToolExecutables(tool))
                await VerifyCommandAsync(Path.Combine(candidate, name), tool, ct);
            File.WriteAllText(Path.Combine(candidate, "version.txt"), version);
            ct.ThrowIfCancellationRequested();
            Publish(candidate, active);
            return true;
        }
        finally { TryClean(stage); }
    }

    private async Task InstallSubtitlesAsync(string version, string stage, string candidate,
        IProgress<string>? progress, CancellationToken ct)
    {
        var uvFolder = Path.Combine(root, "bootstrap");
        var uv = Path.Combine(uvFolder, "uv.exe");
        if (!File.Exists(uv))
        {
            const string repository = "astral-sh/uv";
            var release = await LatestAsync(repository, ct);
            var archive = Path.Combine(stage, "uv.zip");
            await DownloadAsync(release.Assets.SingleOrDefault(asset => asset.Name == "uv-x86_64-pc-windows-msvc.zip"),
                repository, archive, progress, ct);
            var verified = Directory.CreateDirectory(Path.Combine(stage, "uv")).FullName;
            await ExtractFilesAsync(archive, verified, ["uv.exe"], ct);
            await MediaTools.RunAsync(Path.Combine(verified, "uv.exe"), ["--version"], ct);
            Directory.CreateDirectory(uvFolder);
            File.Move(Path.Combine(verified, "uv.exe"), uv);
        }

        progress?.Report("Installing ffsubsync and its private Python runtime…");
        // A Windows uv launcher references its environment by absolute path. Keep the environment in place.
        var environment = Path.Combine(root, "subtitle-envs", Guid.NewGuid().ToString("N"));
        var variables = new Dictionary<string, string>
        {
            ["UV_PYTHON_INSTALL_DIR"] = Path.Combine(root, "python"),
            ["UV_TOOL_DIR"] = environment,
            ["UV_TOOL_BIN_DIR"] = candidate,
            ["UV_CACHE_DIR"] = Path.Combine(root, "uv-cache")
        };
        try
        {
            await MediaTools.RunAsync(uv, ["--no-config", "--no-progress", "tool", "install",
                "--python", "3.12", "--managed-python", "--default-index", "https://pypi.org/simple",
                $"ffsubsync=={version}"], ct, variables);
        }
        catch
        {
            TryClean(environment);
            throw;
        }
    }

    private static async Task<Release> LatestAsync(string repository, CancellationToken ct) =>
        await Http.GetFromJsonAsync<Release>($"https://api.github.com/repos/{repository}/releases/latest", Json, ct)
        ?? throw new IOException("GitHub did not return a release.");

    private static async Task DownloadAsync(Asset? asset, string repository, string destination,
        IProgress<string>? progress, CancellationToken ct)
    {
        if (asset?.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.Host != "github.com" || !url.AbsolutePath.StartsWith($"/{repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Windows release is missing a verifiable download.");
        if (asset.Size <= 0) throw new IOException("The Windows release does not report a valid download size.");
        try
        {
            await UpdateDownload.DownloadAsync(Http, url, asset.Size, digest[7..], destination, transfer =>
            {
                progress?.Report(transfer.Verifying ? "Verifying the published SHA-256 checksum…" :
                    $"Downloading {asset.Name} · {transfer.Received * 100d / asset.Size:0}%");
            }, ct);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The download did not match the published size or SHA-256 checksum.", ex);
        }
    }

    private static async Task ExtractFilesAsync(string archive, string destination, string[] files, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var name in files)
        {
            var entry = zip.Entries.SingleOrDefault(item => item.Name == name)
                ?? throw new IOException($"The Windows archive does not contain {name}.");
            await using var input = entry.Open();
            await using var output = File.Create(Path.Combine(destination, name));
            await input.CopyToAsync(output, ct);
        }
    }

    private static void Publish(string candidate, string active)
    {
        var backup = active + ".previous";
        TryClean(backup);
        if (Directory.Exists(active)) Directory.Move(active, backup);
        try { Directory.Move(candidate, active); }
        catch
        {
            if (Directory.Exists(backup)) Directory.Move(backup, active);
            throw;
        }
        TryClean(backup);
    }

    private static void TryClean(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
