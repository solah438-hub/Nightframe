using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private ManagedMediaTools? managedMediaTools;
    private ManagedMediaTools ManagedTools => managedMediaTools ??= new(Path.Combine(stateDirectory, "media-tools"));
    private CancellationTokenSource? mediaToolUpdate;
    private Action? refreshMediaToolSettings;

    private void AddManagedMediaToolSettings(StackPanel panel)
    {
        panel.Children.Add(Heading("Media tools"));
        panel.Children.Add(new TextBlock
        {
            Text = "Install or update the tools independently. Nightframe adds its tool folders to your Windows user PATH.",
            TextWrapping = TextWrapping.Wrap
        });
        var tools = new (ManagedMediaTools.Tool Id, string Label)[]
        {
            (ManagedMediaTools.Tool.Downloader, "yt-dlp"),
            (ManagedMediaTools.Tool.Ffmpeg, "FFmpeg + ffprobe"),
            (ManagedMediaTools.Tool.Subtitles, "ffsubsync")
        };
        var rows = new Dictionary<ManagedMediaTools.Tool, (Button Action, TextBlock Status)>();
        Action? refresh = null;
        var all = new Button { Content = "Install or update all", IsEnabled = mediaToolUpdate is null };
        var cancel = new Button { Content = "Cancel", IsEnabled = mediaToolUpdate is not null };
        cancel.Click += (_, _) => mediaToolUpdate?.Cancel();
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { all, cancel } });
        foreach (var (id, label) in tools)
        {
            var current = ManagedTools.Version(id);
            var status = new TextBlock { Text = current is null ? $"{label} · Not managed by Nightframe" : $"{label} · {current}",
                TextWrapping = TextWrapping.Wrap };
            var action = new Button { Content = current is null ? "Install" : "Check for update", IsEnabled = mediaToolUpdate is null };
            action.Click += async (_, _) => await UpdateAsync([(id, label)]);
            rows.Add(id, (action, status));
            AddSettingRow(panel, label, action);
            panel.Children.Add(status);
        }
        all.Click += async (_, _) => await UpdateAsync(tools);
        refresh = () =>
        {
            all.IsEnabled = mediaToolUpdate is null;
            cancel.IsEnabled = mediaToolUpdate is not null;
            foreach (var (id, label) in tools)
            {
                var row = rows[id];
                var version = ManagedTools.Version(id);
                row.Action.IsEnabled = all.IsEnabled;
                row.Action.Content = version is null ? "Install" : "Check for update";
                row.Status.Text = version is null ? $"{label} · Not managed by Nightframe" : $"{label} · {version}";
            }
        };
        refreshMediaToolSettings = refresh;

        async Task UpdateAsync((ManagedMediaTools.Tool Id, string Label)[] selection)
        {
            if (mediaToolUpdate is not null) return;
            using var work = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
            mediaToolUpdate = work;
            all.IsEnabled = false;
            cancel.IsEnabled = true;
            foreach (var row in rows.Values) row.Action.IsEnabled = false;
            try
            {
                foreach (var (id, label) in selection)
                {
                    var (action, status) = rows[id];
                    try
                    {
                        work.Token.ThrowIfCancellationRequested();
                        var progress = new Progress<string>(message => status.Text = message);
                        var updated = await ManagedTools.UpdateAsync(id, progress, work.Token);
                        ManagedTools.RegisterPath(publishUserPath: true);
                        await ManagedTools.VerifyOnPathAsync(id, work.Token);
                        status.Text = $"{label} · {ManagedTools.Version(id)} · {(updated ? "Ready on PATH" : "Up to date on PATH")}";
                        action.Content = "Check for update";
                    }
                    catch (OperationCanceledException) when (work.IsCancellationRequested)
                    {
                        status.Text = $"{label} · Cancelled";
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                        HttpRequestException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or
                        System.Security.SecurityException or TaskCanceledException)
                    {
                        var installed = ManagedTools.Version(id);
                        status.Text = installed is null ? $"{label} · {ex.Message}" : $"{label} · {installed} · {ex.Message}";
                    }
                }
            }
            finally
            {
                mediaToolUpdate = null;
                all.IsEnabled = true;
                cancel.IsEnabled = false;
                foreach (var row in rows.Values) row.Action.IsEnabled = true;
                if (refreshMediaToolSettings != refresh) refreshMediaToolSettings?.Invoke();
            }
        }
    }
}
