using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record CustomList(string Name, List<Movie> Titles);
    private sealed record LibraryBackup(int Version, List<WatchProgress> History, List<Movie> Watchlist,
        List<CustomList> Lists, NightframeSettings Preferences);
    private List<CustomList> customLists = [];
    private string CustomListsFile => Path.Combine(stateDirectory, "custom-lists.json");

    private void LoadCustomLists()
    {
        try { customLists = JsonSerializer.Deserialize<List<CustomList>>(File.ReadAllText(CustomListsFile)) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException) { }
    }

    private void SaveCustomLists()
    {
        try { SaveList(CustomListsFile, customLists); }
        catch (IOException) { SetStatus("Custom lists could not be saved."); }
    }

    private async Task<CustomList?> NewCustomListAsync()
    {
        var input = new TextBox { Header = "List name", MaxLength = 70 };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "New list", Content = input,
            PrimaryButtonText = "Create", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = input.Text.Trim() is { Length: > 0 } name &&
            customLists.All(list => !list.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var list = new CustomList(input.Text.Trim(), []);
        customLists.Add(list);
        return list;
    }

    private async void AddToCustomList(object sender, RoutedEventArgs args)
    {
        if (selected is { } title) await AddTitleToListAsync(title);
    }

    private async Task AddTitleToListAsync(Movie title)
    {
        var choices = new ComboBox
        {
            ItemsSource = customLists.Select(list => list.Name).Append("Create a new list…").ToArray(), SelectedIndex = 0
        };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Add to a list", Content = choices,
            PrimaryButtonText = "Add", CloseButtonText = "Cancel" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var list = choices.SelectedIndex < customLists.Count ? customLists[choices.SelectedIndex] : await NewCustomListAsync();
        if (list is null) return;
        if (list.Titles.All(item => item.TitleKey != title.TitleKey)) list.Titles.Add(title);
        SaveCustomLists();
        RenderPersonalShelves();
    }

    private void AddCustomLists(StackPanel shelves)
    {
        var create = new Button { Content = "New list" };
        create.Click += async (_, _) =>
        {
            if (await NewCustomListAsync() is null) return;
            SaveCustomLists();
            RenderPersonalShelves();
        };
        var export = new Button { Content = "Export backup" };
        var restore = new Button { Content = "Import backup" };
        export.Click += async (_, _) => await ExportLibraryAsync();
        restore.Click += async (_, _) => await ImportLibraryAsync();
        shelves.Children.Add(Heading("Custom lists"));
        shelves.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { create, export, restore } });
        foreach (var list in customLists)
        {
            var row = new StackPanel { Spacing = 6 };
            var edit = new Button { Content = $"Edit {list.Name}" };
            edit.Click += async (_, _) => await EditCustomListAsync(list);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { edit } };
            foreach (var direction in new[] { -1, 1 })
            {
                var move = new Button { Content = LucideMotion.Create(direction < 0 ? "ChevronUp" : "ChevronDown") };
                var target = customLists.IndexOf(list) + direction;
                move.IsEnabled = target >= 0 && target < customLists.Count;
                var label = direction < 0 ? $"Move {list.Name} up" : $"Move {list.Name} down";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(move, label);
                ToolTipService.SetToolTip(move, label);
                move.Click += (_, _) =>
                {
                    var index = customLists.IndexOf(list);
                    (customLists[index], customLists[index + direction]) = (customLists[index + direction], list);
                    SaveCustomLists();
                    RenderPersonalShelves();
                };
                controls.Children.Add(move);
            }
            row.Children.Add(controls);
            AddShelf(row, list.Name, list.Titles);
            shelves.Children.Add(row);
        }
    }

    private async Task EditCustomListAsync(CustomList list)
    {
        var draft = list.Titles.ToList();
        var titles = new ListView { MaxHeight = 300, SelectionMode = ListViewSelectionMode.Single };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Refresh(int selection) { titles.ItemsSource = draft.Select(item => item.Title).ToArray(); titles.SelectedIndex = selection; }
        Refresh(draft.Count > 0 ? 0 : -1);
        foreach (var (label, offset) in new[] { ("Move up", -1), ("Move down", 1), ("Remove title", 0) })
        {
            var button = new Button { Content = label };
            button.Click += (_, _) =>
            {
                var index = titles.SelectedIndex;
                if (index < 0 || index + offset < 0 || index + offset >= draft.Count) return;
                if (offset == 0) draft.RemoveAt(index);
                else (draft[index], draft[index + offset]) = (draft[index + offset], draft[index]);
                Refresh(Math.Min(index + offset, draft.Count - 1));
            };
            buttons.Children.Add(button);
        }
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = list.Name,
            Content = new StackPanel { Spacing = 8, Children = { titles, buttons } },
            PrimaryButtonText = "Save", CloseButtonText = "Cancel" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        list.Titles.Clear();
        list.Titles.AddRange(draft);
        SaveCustomLists();
        RenderPersonalShelves();
    }

    private async Task ExportLibraryAsync()
    {
        var picker = new FileSavePicker { SuggestedFileName = "Nightframe backup" };
        picker.FileTypeChoices.Add("Nightframe backup", [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        try
        {
            if (await picker.PickSaveFileAsync() is not { } file) return;
            // Credentials are kept in Windows Credential Manager, outside this snapshot.
            await FileIO.WriteTextAsync(file, JsonSerializer.Serialize(new LibraryBackup(1, history, watchlist, customLists, settings)));
            SetStatus("Nightframe backup exported.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { SetStatus("Nightframe could not export the backup."); }
    }

    private async Task ImportLibraryAsync()
    {
        try
        {
            if (await PickFileAsync([".json"]) is not { } file) return;
            if ((await file.GetBasicPropertiesAsync()).Size > 25 * 1024 * 1024 ||
                JsonSerializer.Deserialize<LibraryBackup>(await FileIO.ReadTextAsync(file)) is not
                    { Version: 1, History: not null, Watchlist: not null, Lists: not null, Preferences: not null } backup ||
                backup.History.Any(item => item?.Title is null || !double.IsFinite(item.Position) || item.Position < 0 ||
                    item.Position > TimeSpan.MaxValue.TotalSeconds || item.Duration < 0) ||
                backup.Watchlist.Any(item => item is null) ||
                backup.Lists.Any(list => string.IsNullOrWhiteSpace(list?.Name) || list.Titles is null || list.Titles.Any(item => item is null)))
            {
                SetStatus("Choose a valid Nightframe backup.");
                return;
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Review Nightframe backup",
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = $"{backup.History.Count} history entries, {backup.Watchlist.Count} saved titles and {backup.Lists.Count} custom lists. Library entries will merge and preferences will be applied. Restart Nightframe to apply every preference." },
                PrimaryButtonText = "Merge and apply", CloseButtonText = "Cancel"
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            history = history.Concat(backup.History).OrderByDescending(item => item.Updated).DistinctBy(item => item.Title.PlaybackKey).ToList();
            watchlist = watchlist.Concat(backup.Watchlist).DistinctBy(item => item.TitleKey).ToList();
            customLists = customLists.Concat(backup.Lists).GroupBy(list => list.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => new CustomList(group.Key, group.SelectMany(list => list.Titles).DistinctBy(item => item.TitleKey).ToList())).ToList();
            SaveList(HistoryFile, history);
            SaveList(WatchlistFile, watchlist);
            SaveCustomLists();
            backup.Preferences.Ffmpeg = settings.Ffmpeg;
            backup.Preferences.Ffsubsync = settings.Ffsubsync;
            backup.Preferences.YtDlp = settings.YtDlp;
            settings = backup.Preferences;
            settings.HiddenShelves ??= [];
            SaveSettings();
            ApplyTheme(settings.Theme);
            RenderPersonalShelves();
            SetStatus("Nightframe backup imported.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Runtime.InteropServices.COMException)
        { SetStatus("Nightframe could not import the backup."); }
    }
}
