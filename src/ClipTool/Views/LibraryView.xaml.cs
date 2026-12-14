using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;

namespace ClipTool.Views;

/// <summary>Ein Clip in der Liste (mit Vorschaubild).</summary>
public class ClipItem : ObservableObject
{
    private static readonly Brush Gold = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x3D)));
    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    public ClipInfo Clip { get; }
    public ClipItem(ClipInfo clip) => Clip = clip;

    private ImageSource? _thumb;
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }

    public string Game => Clip.Game;
    public string Title => Clip.DisplayTitle;
    public string SubText => string.IsNullOrWhiteSpace(Clip.Title)
        ? UiHelpers.FormatDate(Clip.Date)
        : $"{Clip.Game} · {UiHelpers.FormatDate(Clip.Date)}";
    public string DurationText => Clip.Duration > 0 ? UiHelpers.FormatTime(Clip.Duration) : "…";
    public string TracksText => Clip.AudioTracks > 0 ? $"{Clip.AudioTracks} Spuren" : "…";
    public string StarGlyph => Clip.Favorite ? "" : "";
    public Brush StarBrush => Clip.Favorite ? Gold : Brushes.White;

    public void Refresh()
    {
        Raise(nameof(DurationText));
        Raise(nameof(TracksText));
        Raise(nameof(Game));
        Raise(nameof(Title));
        Raise(nameof(SubText));
        Raise(nameof(StarGlyph));
        Raise(nameof(StarBrush));
    }
}

public partial class LibraryView : UserControl
{
    private const string FavoritesKey = "\u0001fav";

    private readonly ObservableCollection<ClipItem> _visible = new();
    private List<ClipItem> _all = new();
    private string _gameFilter = "";
    /// <summary>"" = alle, FavoritesKey = Favoriten, sonst Name der Sammlung.</summary>
    private string _collectionFilter = "";
    private System.IO.FileSystemWatcher? _watcher;
    private string _watchedFolder = "";
    private readonly DispatcherTimer _reloadDelay = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private CancellationTokenSource? _loadCts;

    private ClipLibrary Lib => App.Ctl.Library;

    public LibraryView()
    {
        InitializeComponent();
        ClipList.ItemsSource = _visible;
        _reloadDelay.Tick += async (_, _) => { _reloadDelay.Stop(); await ReloadAsync(); };

        App.Ctl.ClipSaved += _ => _reloadDelay.Start();
        App.Ctl.SettingsChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (!string.Equals(_watchedFolder, App.Ctl.ClipFolder, StringComparison.OrdinalIgnoreCase))
                _reloadDelay.Start();
        });

        Loaded += async (_, _) => { if (_all.Count == 0) await ReloadAsync(); };
    }

    public async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();

        var folder = App.Ctl.ClipFolder;
        WatchFolder(folder);

        var clips = await Task.Run(() => Lib.Scan(folder));
        if (cts.IsCancellationRequested) return;

        // Vorhandene Vorschaubilder gleich übernehmen, damit nichts flackert
        var oldThumbs = _all.ToDictionary(i => i.Clip.Path, i => i.Thumb, StringComparer.OrdinalIgnoreCase);
        _all = clips.Select(c => new ClipItem(c) { Thumb = oldThumbs.GetValueOrDefault(c.Path) }).ToList();
        BuildChips();
        ApplyFilter();

        if (!App.Ctl.FFmpeg.IsAvailable)
        {
            CountText.Text = $"{_all.Count} Clips · FFmpeg fehlt, darum keine Vorschaubilder (siehe Anleitung)";
            return;
        }

        // Vorschaubilder und Infos im Hintergrund holen (2 gleichzeitig)
        var sem = new SemaphoreSlim(2);
        var tasks = _all.Select(async item =>
        {
            try
            {
                await sem.WaitAsync(cts.Token);
                try
                {
                    await Lib.EnsureDetailsAsync(item.Clip, App.Ctl.FFmpeg, cts.Token);
                    if (item.Thumb == null)
                        item.Thumb = await Task.Run(() => UiHelpers.LoadImage(item.Clip.ThumbnailPath, 400));
                    item.Refresh();
                }
                finally { sem.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Write($"Clip-Infos für {item.Clip.FileName}: {ex.Message}"); }
        }).ToList();

        await Task.WhenAll(tasks);
    }

    private void WatchFolder(string folder)
    {
        if (string.Equals(folder, _watchedFolder, StringComparison.OrdinalIgnoreCase) && _watcher != null) return;
        _watcher?.Dispose();
        _watcher = null;
        _watchedFolder = folder;
        if (!Directory.Exists(folder)) return;

        _watcher = new System.IO.FileSystemWatcher(folder) { IncludeSubdirectories = false, EnableRaisingEvents = true };
        System.IO.FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(() => { _reloadDelay.Stop(); _reloadDelay.Start(); });
        _watcher.Created += h;
        _watcher.Deleted += h;
        _watcher.Renamed += (s, e) => h(s, e);
    }

    // ================= Filter =================

    private void BuildChips()
    {
        // --- Sammlungen ---
        CollectionChips.Children.Clear();
        var collections = Lib.Collections;
        if (_collectionFilter != "" && _collectionFilter != FavoritesKey && !collections.Contains(_collectionFilter))
            _collectionFilter = "";

        AddChip(CollectionChips, "Alle Clips", "", "Collection", isCollection: false);
        AddChip(CollectionChips, $"★ Favoriten ({_all.Count(c => c.Clip.Favorite)})", FavoritesKey, "Collection", isCollection: false);
        foreach (var col in collections)
            AddChip(CollectionChips, $"{col} ({_all.Count(c => c.Clip.Collections.Contains(col))})", col, "Collection", isCollection: true);

        var add = new Button { Content = "+ Sammlung", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6) };
        add.Click += (_, _) => NewCollection(null);
        CollectionChips.Children.Add(add);

        // --- Spiele ---
        GameChips.Children.Clear();
        var games = _all.GroupBy(c => c.Game)
            .OrderByDescending(g => g.Count())
            .Select(g => (g.Key, g.Count()))
            .ToList();
        if (_gameFilter != "" && games.All(g => g.Key != _gameFilter)) _gameFilter = "";
        if (games.Count > 1)
        {
            AddChip(GameChips, "Alle Spiele", "", "Game", isCollection: false);
            foreach (var (game, count) in games) AddChip(GameChips, $"{game} ({count})", game, "Game", isCollection: false);
        }
    }

    private void AddChip(Panel panel, string text, string key, string group, bool isCollection)
    {
        bool isGame = group == "Game";
        var rb = new RadioButton
        {
            Content = text,
            Style = (Style)FindResource("Chip"),
            GroupName = "Filter" + group,
            IsChecked = isGame ? key == _gameFilter : key == _collectionFilter,
        };
        rb.Checked += (_, _) =>
        {
            if (isGame) _gameFilter = key;
            else _collectionFilter = key;
            ApplyFilter();
        };

        if (isCollection)
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Sammlung umbenennen …" };
            rename.Click += (_, _) => RenameCollection(key);
            var delete = new MenuItem { Header = "Sammlung löschen (Clips bleiben)" };
            delete.Click += (_, _) => DeleteCollection(key);
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            rb.ContextMenu = menu;
            rb.ToolTip = "Rechtsklick zum Umbenennen oder Löschen";
        }
        panel.Children.Add(rb);
    }

    private void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        var items = _all.Where(c =>
            (_gameFilter == "" || c.Game == _gameFilter) &&
            (_collectionFilter == "" ||
             (_collectionFilter == FavoritesKey ? c.Clip.Favorite : c.Clip.Collections.Contains(_collectionFilter))) &&
            (q == "" || c.Game.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             c.Clip.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)));

        _visible.Clear();
        foreach (var i in items) _visible.Add(i);

        CountText.Text = $"{_all.Count} Clips · {App.Ctl.ClipFolder}";
        EmptyHint.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_all.Count == 0)
        {
            EmptyTitle.Text = "Noch keine Clips";
            EmptyText.Text = $"Drück im Spiel deinen OBS-Hotkey (z.B. F8), dann taucht der Clip hier auf.\nOrdner: {App.Ctl.ClipFolder}";
        }
        else if (_collectionFilter == FavoritesKey)
        {
            EmptyTitle.Text = "Noch keine Favoriten";
            EmptyText.Text = "Klick auf den Stern oben rechts bei einem Clip.";
        }
        else if (_collectionFilter != "")
        {
            EmptyTitle.Text = "Die Sammlung ist leer";
            EmptyText.Text = "Rechtsklick auf einen Clip → „Zu Sammlung hinzufügen“.";
        }
        else
        {
            EmptyTitle.Text = "Nichts gefunden";
            EmptyText.Text = "Kein Clip passt zum Filter.";
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => UiHelpers.ShowInExplorer(App.Ctl.ClipFolder);

    private void OpenScreenshots_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(App.Ctl.ScreenshotFolder); } catch { }
        UiHelpers.ShowInExplorer(App.Ctl.ScreenshotFolder);
    }

    // ================= Karten =================

    private static ClipItem? ItemFrom(object sender) => sender is FrameworkElement { DataContext: ClipItem ci } ? ci : null;

    private void Card_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemFrom(sender) is { } item) OpenEditor(item);
    }

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if (ItemFrom(sender) is not { } item) return;
        ToggleFavorite(item);
        e.Handled = true;
    }

    private void ToggleFavorite(ClipItem item)
    {
        Lib.SetFavorite(item.Clip, !item.Clip.Favorite);
        item.Refresh();
        BuildChips();
        ApplyFilter();
    }

    /// <summary>Rechtsklick-Menü wird jedes Mal neu gebaut (wegen Sammlungen und Favorit).</summary>
    private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } fe || ItemFrom(fe) is not { } item) return;
        menu.Items.Clear();

        MenuItem Item(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            return mi;
        }

        menu.Items.Add(Item("Bearbeiten", () => OpenEditor(item)));
        menu.Items.Add(Item("Umbenennen …", () => Rename(item)));
        menu.Items.Add(Item(item.Clip.Favorite ? "Aus Favoriten entfernen" : "Zu Favoriten ★", () => ToggleFavorite(item)));

        var colMenu = new MenuItem { Header = "Sammlungen" };
        foreach (var col in Lib.Collections)
        {
            var c = col;
            var mi = new MenuItem { Header = c, IsCheckable = true, IsChecked = item.Clip.Collections.Contains(c) };
            mi.Click += (_, _) =>
            {
                Lib.SetInCollection(item.Clip, c, mi.IsChecked);
                BuildChips();
                ApplyFilter();
            };
            colMenu.Items.Add(mi);
        }
        if (colMenu.Items.Count > 0) colMenu.Items.Add(new Separator());
        colMenu.Items.Add(Item("Neue Sammlung …", () => NewCollection(item)));
        menu.Items.Add(colMenu);

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Für Discord kopieren", () => _ = CopyForDiscordAsync(item)));
        menu.Items.Add(Item("Im Ordner zeigen", () => UiHelpers.ShowInExplorer(item.Clip.Path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("In den Papierkorb", () => _ = DeleteAsync(item)));
    }

    private void Rename(ClipItem item)
    {
        var name = InputDialog.Ask(Window.GetWindow(this), "Clip umbenennen", "Neuer Name für den Clip:",
            item.Title == item.Game ? "" : item.Title,
            "Die Datei wird auch umbenannt. Zeichen wie : ? / werden durch _ ersetzt.");
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Lib.Rename(item.Clip, name);
            _ = ReloadAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex is IOException && !ex.Message.Contains("gibt es schon")
                    ? "Umbenennen ging nicht. Ist der Clip vielleicht noch im Editor oder in einem anderen Programm offen?"
                    : ex.Message,
                "Umbenennen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void NewCollection(ClipItem? addItem)
    {
        var name = InputDialog.Ask(Window.GetWindow(this), "Neue Sammlung", "Name der Sammlung:", "",
            "Sammlungen sind nur Listen. Die Clips bleiben im gleichen Ordner und ein Clip kann in mehreren Sammlungen sein.");
        if (string.IsNullOrWhiteSpace(name)) return;
        Lib.AddCollection(name);
        if (addItem != null) Lib.SetInCollection(addItem.Clip, Lib.Collections.First(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)), true);
        BuildChips();
        ApplyFilter();
    }

    private void RenameCollection(string oldName)
    {
        var name = InputDialog.Ask(Window.GetWindow(this), "Sammlung umbenennen", "Neuer Name:", oldName);
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Lib.RenameCollection(oldName, name);
            foreach (var i in _all)
                for (int k = 0; k < i.Clip.Collections.Count; k++)
                    if (i.Clip.Collections[k] == oldName) i.Clip.Collections[k] = name;
            if (_collectionFilter == oldName) _collectionFilter = name;
            BuildChips();
            ApplyFilter();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Sammlung umbenennen"); }
    }

    private void DeleteCollection(string name)
    {
        if (MessageBox.Show($"Sammlung „{name}“ löschen? Die Clips selbst bleiben erhalten.", "Sammlung löschen",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Lib.DeleteCollection(name);
        foreach (var i in _all) i.Clip.Collections.Remove(name);
        if (_collectionFilter == name) _collectionFilter = "";
        BuildChips();
        ApplyFilter();
    }

    private async Task CopyForDiscordAsync(ClipItem item)
    {
        if (!App.Ctl.FFmpeg.IsAvailable)
        {
            MessageBox.Show("Dafür braucht es FFmpeg (siehe Anleitung).", "Für Discord");
            return;
        }
        var old = CountText.Text;
        try
        {
            var progress = new Progress<double>(p => CountText.Text = $"Discord-Version von „{item.Title}“ wird erstellt … {p:P0}");
            var file = await App.Ctl.ExportForDiscordAsync(item.Clip, progress);
            var mb = new FileInfo(file).Length / 1_000_000.0;
            CountText.Text = old;
            ((App)Application.Current).ShowOverlay("Für Discord kopiert", $"{mb:0.0} MB · in Discord Strg+V drücken");
        }
        catch (Exception ex)
        {
            CountText.Text = old;
            Log.Write("Discord-Kopie: " + ex);
            MessageBox.Show(ex.Message, "Für Discord", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task DeleteAsync(ClipItem item)
    {
        var r = MessageBox.Show($"„{item.Title}“ ({item.Clip.FileName}) in den Papierkorb verschieben?", "Clip löschen",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        if (Native.MoveToRecycleBin(item.Clip.Path))
        {
            Lib.RemoveMeta(item.Clip.Path);
            try { File.Delete(item.Clip.ThumbnailPath); } catch { }
            await ReloadAsync();
        }
        else
        {
            MessageBox.Show("Löschen ging nicht. Ist der Clip vielleicht noch im Editor offen?", "Clip löschen",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenEditor(ClipItem item) => ((App)Application.Current).OpenEditor(item.Clip.Path);
}
