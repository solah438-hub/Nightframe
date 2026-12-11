using System.Diagnostics;
using System.Reflection;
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
    private bool checkingUpdates;
    private volatile bool downloadingUpdate;
    private CancellationTokenSource? updateDownload;
    private double updatePercent;
    private string updateStatus = "Check GitHub for the latest stable release.";
    private TextBlock? updateLabel;
    private Button? checkUpdateButton, installUpdateButton, pauseUpdateButton;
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
        pauseUpdateButton = new Button { Content = "Pause download" };
        pauseUpdateButton.Click += (_, _) => updateDownload?.Cancel();
        panel.Children.Add(pauseUpdateButton);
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
        if (pauseUpdateButton is not null)
            pauseUpdateButton.Visibility = downloadingUpdate ? Visibility.Visible : Visibility.Collapsed;
        if (updateProgress is not null)
        {
            updateProgress.Value = updatePercent;
            updateProgress.Visibility = downloadingUpdate ? Visibility.Visible : Visibility.Collapsed;
        }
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
        updateCheckState = updateCheckState with { CheckedAt = now };
        checkingUpdates = true;
        updateStatus = "Checking GitHub for updates…";
        RenderUpdateState();
        try
        {
            _ = Task.Run(RemoveOldUpdateDownloads);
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or
            KeyNotFoundException or IOException or InvalidDataException)
        {
            updateStatus = ex is InvalidDataException ? "GitHub’s latest release is missing a verifiable Nightframe setup file."
                : availableUpdate is null ? "Couldn’t check GitHub for updates. Try again later."
                : $"Couldn’t reach GitHub. You can still install the last update found, Nightframe {availableUpdate.Version}.";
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
                var legacy = Guid.TryParseExact(folder.Name, "N", out _);
                var parts = folder.Name.Split('-', 2);
                var transfer = parts.Length == 2 && Version.TryParse(parts[0], out _) &&
                    parts[1].Length == 64 && parts[1].All(Uri.IsHexDigit);
                if ((!legacy && !transfer) || (folder.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    folder.LastWriteTimeUtc > DateTime.UtcNow.AddDays(legacy ? -1 : -7)) continue;
                try
                {
                    var setup = Path.Combine(folder.FullName, SetupAsset);
                    if (transfer)
                    {
                        using (new FileStream(setup + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                        {
                            File.Delete(setup + ".part");
                            File.Delete(setup);
                        }
                        File.Delete(setup + ".lock");
                    }
                    else File.Delete(setup);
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
        updatePercent = 0;
        updateStatus = $"Downloading Nightframe {release.Version}…";
        RenderUpdateState();
        var directory = Path.Combine(stateDirectory, "Updates", $"{release.Version}-{release.Digest.ToLowerInvariant()}");
        var setup = Path.Combine(directory, SetupAsset);
        var handedOff = false;
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
        updateDownload = transfer;
        var dispatcher = Root.DispatcherQueue;
        try
        {
            await Task.Run(() => UpdateDownload.DownloadAsync(ReleaseClient, release.Download, release.Size, release.Digest,
                setup, ReportProgress, transfer.Token));
            transfer.Token.ThrowIfCancellationRequested();
            updateDownload = null;
            updateStatus = "Opening the Nightframe updater…";
            updatePercent = 100;
            RenderUpdateState();
            if (pauseUpdateButton is not null) pauseUpdateButton.Visibility = Visibility.Collapsed;
            PersistCurrentPosition();
            var start = new ProcessStartInfo(setup)
            {
                UseShellExecute = false, WorkingDirectory = directory
            };
            start.ArgumentList.Add("--update");
            start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var updater = Process.Start(start) ?? throw new IOException();
            handedOff = true;
            Close();
        }
        catch (OperationCanceledException) when (transfer.IsCancellationRequested)
        {
            updateStatus = "Download paused. Choose Download and install to continue.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            updateStatus = ex switch
            {
                InvalidDataException => "The downloaded setup failed verification. Check for updates and try again.",
                _ when UpdateDownload.IsTransient(ex) => "The download stalled. Choose Download and install to resume from the saved progress.",
                _ => "Couldn’t download or open the updater. Try again or open the GitHub release."
            };
        }
        finally
        {
            updateDownload = null;
            if (!handedOff)
            {
                downloadingUpdate = false;
                if (!catalogLifetime.IsCancellationRequested) RenderUpdateState();
            }
        }

        void ReportProgress(UpdateDownload.Progress progress) =>
            dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!ReferenceEquals(updateDownload, transfer) || transfer.IsCancellationRequested) return;
                updatePercent = 100d * progress.Received / release.Size;
                const double MiB = 1024 * 1024;
                var activity = progress.Attempt > 1 ? "Resuming download" : "Downloading";
                updateStatus = progress.Verifying ? "Verifying the downloaded setup…"
                    : $"{activity} · {progress.Received / MiB:F1} of {release.Size / MiB:F1} MB";
                RenderUpdateState();
            });
    }
}
