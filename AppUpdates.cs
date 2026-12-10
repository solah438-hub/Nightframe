using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private static readonly Version AppVersion = new(typeof(MainWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]);
    private const string ReleaseRepository = "solah438-hub/Nightframe";
    private const string SetupAsset = "Nightframe-Setup-x64.exe";
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);
    private static readonly HttpClient ReleaseClient = new() { Timeout = TimeSpan.FromSeconds(25) };
    private sealed record NightframeRelease(Version Version, Uri Download, long Size, string Digest);
    private sealed record SavedUpdateCheck(DateTimeOffset CheckedAt, string? GitHubRelease);
    private SavedUpdateCheck updateCheckState = new(DateTimeOffset.MinValue, null);
    private string UpdateCheckFile => Path.Combine(stateDirectory, "update-check.json");
    private NightframeRelease? availableUpdate;
    private bool checkingUpdates, downloadingUpdate;
    private string updateStatus = "Check GitHub for the latest stable release.";
    private TextBlock? updateLabel;
    private Button? checkUpdateButton, installUpdateButton;
    private ProgressBar? updateProgress;

    private bool SetupManaged => File.Exists(Path.Combine(AppContext.BaseDirectory, ".nightframe-install"));

    private void AddUpdateSettings()
    {
        var panel = SettingsGroup("Nightframe updates", "Updates", "RefreshCw");
        panel.Children.Add(new TextBlock { Text = $"Installed version {AppVersion}" });
        updateLabel = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(updateLabel);
        updateProgress = new ProgressBar { Maximum = 100, Visibility = Visibility.Collapsed };
        panel.Children.Add(updateProgress);
        checkUpdateButton = new Button { Content = "Check for updates" };
        checkUpdateButton.Click += async (_, _) => await CheckForUpdatesAsync();
        panel.Children.Add(checkUpdateButton);
        installUpdateButton = new Button { Content = "Download and install" };
        installUpdateButton.Click += async (_, _) => await DownloadUpdateAsync();
        panel.Children.Add(installUpdateButton);
        panel.Children.Add(new HyperlinkButton { Content = "Nightframe releases", NavigateUri = new Uri($"https://github.com/{ReleaseRepository}/releases") });
        RenderUpdateState();
    }

    private void RenderUpdateState()
    {
        if (updateLabel is not null) updateLabel.Text = updateStatus;
        if (checkUpdateButton is not null) checkUpdateButton.IsEnabled = !checkingUpdates && !downloadingUpdate;
        if (installUpdateButton is not null)
        {
            installUpdateButton.Visibility = availableUpdate is not null && SetupManaged ? Visibility.Visible : Visibility.Collapsed;
            installUpdateButton.IsEnabled = !checkingUpdates && !downloadingUpdate;
        }
        if (updateProgress is not null) updateProgress.Visibility = downloadingUpdate ? Visibility.Visible : Visibility.Collapsed;
        var settingsName = availableUpdate is null ? "Settings" : $"Settings · Nightframe {availableUpdate.Version} available";
        ToolTipService.SetToolTip(SettingsButton, settingsName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SettingsButton, settingsName);
    }

    private void LoadUpdateCheck()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<SavedUpdateCheck>(File.ReadAllText(UpdateCheckFile));
            if (saved is null) return;
            updateCheckState = saved;
            if (saved.GitHubRelease is null) return;
            using var release = JsonDocument.Parse(saved.GitHubRelease);
            availableUpdate = ReadRelease(release.RootElement, AppVersion);
            updateStatus = ReleaseStatus();
            RenderUpdateState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) { }
    }

    private string ReleaseStatus() => availableUpdate is null ? "You’re on the latest version." : SetupManaged
        ? $"Nightframe {availableUpdate.Version} is available. Setup will reopen Nightframe when the update finishes."
        : $"Nightframe {availableUpdate.Version} is available. Use the release installer to update this development build.";

    private async Task CheckForUpdatesAsync(bool automatic = false)
    {
        if (checkingUpdates || downloadingUpdate) return;
        var now = DateTimeOffset.UtcNow;
        if (automatic && updateCheckState.CheckedAt <= now && now - updateCheckState.CheckedAt < UpdateCheckInterval) return;
        RemoveOldUpdateDownloads();
        updateCheckState = updateCheckState with { CheckedAt = now };
        checkingUpdates = true;
        updateStatus = "Checking GitHub for updates…";
        RenderUpdateState();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{ReleaseRepository}/releases/latest");
            request.Headers.UserAgent.ParseAdd($"Nightframe/{AppVersion}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await ReleaseClient.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                availableUpdate = null;
                updateCheckState = updateCheckState with { GitHubRelease = null };
                updateStatus = "GitHub has no published stable release.";
                return;
            }
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadAsStringAsync();
            using var release = JsonDocument.Parse(payload);
            availableUpdate = ReadRelease(release.RootElement, AppVersion);
            updateCheckState = updateCheckState with { GitHubRelease = payload };
            updateStatus = ReleaseStatus();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or IOException)
        {
            availableUpdate = null;
            updateStatus = ex is InvalidDataException ? "GitHub’s latest release is missing a verifiable Nightframe setup file."
                : "Couldn’t check GitHub for updates. Try again later.";
        }
        finally
        {
            try
            {
                var temporary = UpdateCheckFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(updateCheckState));
                File.Move(temporary, UpdateCheckFile, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            checkingUpdates = false;
            RenderUpdateState();
        }
    }

    private void RemoveOldUpdateDownloads()
    {
        var root = Path.Combine(stateDirectory, "Updates");
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (!Guid.TryParseExact(folder.Name, "N", out _) ||
                    (folder.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    folder.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)) continue;
                try
                {
                    File.Delete(Path.Combine(folder.FullName, SetupAsset));
                    folder.Delete();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static NightframeRelease? ReadRelease(JsonElement release, Version installed)
    {
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) || version.Build < 0 || version.Revision >= 0)
            throw new InvalidDataException();
        if (version <= installed || release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var expected = $"https://github.com/{ReleaseRepository}/releases/download/{tag}/{SetupAsset}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != SetupAsset || asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("browser_download_url").GetString() != expected || !asset.TryGetProperty("digest", out var digest)) continue;
            var hash = digest.GetString();
            var size = asset.GetProperty("size").GetInt64();
            if (hash is not null && hash.StartsWith("sha256:", StringComparison.Ordinal) && hash.Length == 71 &&
                hash[7..].All(Uri.IsHexDigit) && size is > 0 and <= 512 * 1024 * 1024)
                return new NightframeRelease(version, new Uri(expected), size, hash[7..]);
        }
        throw new InvalidDataException();
    }

    private async Task DownloadUpdateAsync()
    {
        if (checkingUpdates || downloadingUpdate || !SetupManaged || availableUpdate is not { } release) return;
        downloadingUpdate = true;
        updateStatus = $"Downloading Nightframe {release.Version}…";
        if (updateProgress is not null) updateProgress.Value = 0;
        RenderUpdateState();
        var directory = Path.Combine(stateDirectory, "Updates", Guid.NewGuid().ToString("N"));
        var setup = Path.Combine(directory, SetupAsset);
        var handedOff = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        try
        {
            Directory.CreateDirectory(directory);
            using var response = await ReleaseClient.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(setup, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                var buffer = new byte[128 * 1024];
                long written = 0;
                while (await input.ReadAsync(buffer, timeout.Token) is var count && count > 0)
                {
                    written += count;
                    if (written > release.Size) throw new InvalidDataException();
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                    digest.AppendData(buffer, 0, count);
                    if (updateProgress is not null) updateProgress.Value = 100d * written / release.Size;
                }
                if (written != release.Size || !Convert.ToHexString(digest.GetHashAndReset()).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
            }
            var start = new ProcessStartInfo(setup) { WorkingDirectory = directory };
            start.ArgumentList.Add("--update");
            start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            PersistCurrentPosition();
            using var updater = Process.Start(start) ?? throw new IOException();
            handedOff = true;
            Close();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            updateStatus = ex is InvalidDataException ? "The downloaded setup failed verification. Check for updates and try again."
                : "Couldn’t download or start the update. Try again or open the GitHub release.";
        }
        finally
        {
            if (!handedOff)
            {
                try { File.Delete(setup); Directory.Delete(directory); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                downloadingUpdate = false;
                RenderUpdateState();
            }
        }
    }
}
