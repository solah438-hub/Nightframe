using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record UniverseShortcut(string Title, string PlaybackTitle);
    private sealed record UniverseFilm(int Id, string Title, string Year)
    {
        public Movie Placeholder => new(Id, Title, null, null, null, Year);
    }
    private sealed record UniverseSection(string Title, UniverseFilm[] Films);
    private static readonly UniverseShortcut MarvelShortcut = new("Marvel", "Marvel Cinematic Universe");
    private static readonly UniverseShortcut DcShortcut = new("DC", "DC Cinematic Universes");
    private static readonly UniverseShortcut[] UniverseShortcuts = [MarvelShortcut, DcShortcut];

    private static readonly UniverseSection[] MarvelSections =
    [
        new("Phase One",
        [
            new(1726, "Iron Man", "2008"), new(1724, "The Incredible Hulk", "2008"),
            new(10138, "Iron Man 2", "2010"), new(10195, "Thor", "2011"),
            new(1771, "Captain America: The First Avenger", "2011"), new(24428, "The Avengers", "2012")
        ]),
        new("Phase Two",
        [
            new(68721, "Iron Man 3", "2013"), new(76338, "Thor: The Dark World", "2013"),
            new(100402, "Captain America: The Winter Soldier", "2014"), new(118340, "Guardians of the Galaxy", "2014"),
            new(99861, "Avengers: Age of Ultron", "2015"), new(102899, "Ant-Man", "2015")
        ]),
        new("Phase Three",
        [
            new(271110, "Captain America: Civil War", "2016"), new(284052, "Doctor Strange", "2016"),
            new(283995, "Guardians of the Galaxy Vol. 2", "2017"), new(315635, "Spider-Man: Homecoming", "2017"),
            new(284053, "Thor: Ragnarok", "2017"), new(284054, "Black Panther", "2018"),
            new(299536, "Avengers: Infinity War", "2018"), new(363088, "Ant-Man and the Wasp", "2018"),
            new(299537, "Captain Marvel", "2019"), new(299534, "Avengers: Endgame", "2019"),
            new(429617, "Spider-Man: Far From Home", "2019")
        ]),
        new("Phase Four",
        [
            new(497698, "Black Widow", "2021"), new(566525, "Shang-Chi and the Legend of the Ten Rings", "2021"),
            new(524434, "Eternals", "2021"), new(634649, "Spider-Man: No Way Home", "2021"),
            new(453395, "Doctor Strange in the Multiverse of Madness", "2022"),
            new(616037, "Thor: Love and Thunder", "2022"), new(505642, "Black Panther: Wakanda Forever", "2022")
        ]),
        new("Phase Five",
        [
            new(640146, "Ant-Man and the Wasp: Quantumania", "2023"), new(447365, "Guardians of the Galaxy Vol. 3", "2023"),
            new(609681, "The Marvels", "2023"), new(533535, "Deadpool & Wolverine", "2024"),
            new(822119, "Captain America: Brave New World", "2025"), new(986056, "Thunderbolts*", "2025")
        ]),
        new("Phase Six",
        [
            new(617126, "The Fantastic Four: First Steps", "2025"), new(969681, "Spider-Man: Brand New Day", "2026")
        ])
    ];

    private static readonly UniverseSection[] DcSections =
    [
        new("DC Extended Universe",
        [
            new(49521, "Man of Steel", "2013"), new(209112, "Batman v Superman: Dawn of Justice", "2016"),
            new(297761, "Suicide Squad", "2016"), new(297762, "Wonder Woman", "2017"),
            new(141052, "Justice League", "2017"), new(297802, "Aquaman", "2018"), new(287947, "Shazam!", "2019"),
            new(495764, "Birds of Prey", "2020"), new(464052, "Wonder Woman 1984", "2020"),
            new(436969, "The Suicide Squad", "2021"), new(436270, "Black Adam", "2022"),
            new(594767, "Shazam! Fury of the Gods", "2023"), new(298618, "The Flash", "2023"),
            new(565770, "Blue Beetle", "2023"), new(572802, "Aquaman and the Lost Kingdom", "2023")
        ]),
        new("DC Universe",
        [
            new(1061474, "Superman", "2025"), new(1081003, "Supergirl", "2026"), new(1400940, "Clayface", "2026")
        ])
    ];

    private static UniverseShortcut? ResolveUniverse(string query) => query.Trim().ToLowerInvariant() switch
    {
        "marvel" or "mcu" or "marvel cinematic universe" => MarvelShortcut,
        "dc" or "dceu" or "dcu" or "dc universe" or "dc cinematic universe" or "dc cinematic universes" => DcShortcut,
        _ => null
    };

    private async Task OpenUniverseAsync(UniverseShortcut shortcut, string? returnPage = null, bool refresh = false)
    {
        if (!await ExitSearchViewAsync()) return;
        var from = returnPage ?? (loadedPages.ContainsKey(destination) || destination == Library ? destination : SearchLanding);
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        var token = BeginCatalogRequest();
        SelectDestination(shortcut.PlaybackTitle);
        refreshPage = () => OpenUniverseAsync(shortcut, from, refresh: true);
        SettingsPage.Visibility = Visibility.Collapsed;
        LibraryHeader.Visibility = Visibility.Collapsed;
        Hero.Visibility = Visibility.Collapsed;
        personalShelves = null;
        Shelves.Children.Clear();
        SetCatalogLoading(null);
        SetStatus("");
        Search.IsSuggestionListOpen = false;
        if (!refresh && loadedPages.TryGetValue(destination, out var saved))
        {
            foreach (var row in saved.Rows) Shelves.Children.Add(row);
            CatalogView.UpdateLayout();
            CatalogView.ChangeView(null, saved.Offset, null, true);
            return;
        }
        CatalogView.ChangeView(null, 0, null, true);
        var back = new Button();
        LucideMotion.SetButton(back, "ArrowLeft", "Back");
        back.Click += async (_, _) =>
        {
            if (from == SearchLanding) { Search.Text = ""; OpenSearchLanding(); }
            else await BrowseAsync(from);
        };
        Shelves.Children.Add(back);
        var title = new TextBlock { Text = shortcut.PlaybackTitle, FontSize = 36, TextWrapping = TextWrapping.Wrap };
        Shelves.Children.Add(title);
        Shelves.Children.Add(new TextBlock { Text = "Released films in theatrical release order", Foreground = new SolidColorBrush(Colors.Silver) });
        AnimateSearchElement(title, 0);
        var sections = shortcut == MarvelShortcut ? MarvelSections : DcSections;
        using var available = new SemaphoreSlim(6);
        var tasks = new List<Task>();
        var counter = 0;
        foreach (var section in sections)
        {
            Shelves.Children.Add(Heading(section.Title));
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 169, ItemHeight = 286 };
            Shelves.Children.Add(grid);
            foreach (var entry in section.Films)
            {
                var index = ++counter;
                var cardSlot = new Border { Child = UniverseTile(entry.Placeholder, index) };
                grid.Children.Add(cardSlot);
                AnimateSearchElement(cardSlot, Math.Min(index, 12) * 18);
                if (catalog.IsConnected) tasks.Add(EnrichUniverseCardAsync(entry, index, cardSlot, available, token, refresh));
            }
        }
        await Task.WhenAll(tasks);
        if (!token.IsCancellationRequested)
            loadedPages[shortcut.PlaybackTitle] = new LoadedPage(Shelves.Children.ToArray(), [], "");
    }

    private async Task EnrichUniverseCardAsync(UniverseFilm entry, int index, Border slot, SemaphoreSlim slots,
        CancellationToken cancellation, bool refresh)
    {
        try
        {
            await slots.WaitAsync(cancellation);
            try
            {
                var item = await catalog.MovieTileAsync(entry.Id, cancellation, refresh);
                if (!cancellation.IsCancellationRequested) slot.Child = UniverseTile(item, index);
            }
            finally { slots.Release(); }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException) { }
    }

    private StackPanel UniverseTile(Movie movie, int index) => new()
    {
        Spacing = 4,
        Children =
        {
            new TextBlock { Text = $"{index:00}", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 235, 194, 130)) },
            Card(movie)
        }
    };
}
