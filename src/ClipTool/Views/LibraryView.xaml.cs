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
        ? $"{UiHelpers.FormatDate(Clip.Date)} · {UiHelpers.FormatSize(Clip.Size)}"
        : $"{Clip.Game} · {UiHelpers.FormatDate(Clip.Date)} · {UiHelpers.FormatSize(Clip.Size)}";

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _selectMode;
    public bool SelectMode { get => _selectMode; set => Set(ref _selectMode, value); }
    public string DurationText => Clip.Duration > 0 ? UiHelpers.FormatTime(Clip.Duration) : "…";
    public string TracksText => Clip.AudioTracks > 0 ? $"{Clip.AudioTracks} Spuren" : "…";
    public Visibility CloudVisibility => Clip.InCloud ? Visibility.Visible : Visibility.Collapsed;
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

    private enum SortMode { Newest, Oldest, Largest, Longest, Name, Game }
    private SortMode _sort = SortMode.Newest;
    private bool _selectMode;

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

        var skip = new[] { App.Ctl.ExportFolder, App.Ctl.ScreenshotFolder };
        var cloudFolder = App.Ctl.Settings.CloudFolder;
        // Ausgelagerte Clips gehören weiterhin dazu
        var clips = await Task.Run(() => Lib.Scan(folder, skip).Concat(Lib.ScanOffloaded(cloudFolder))
            .DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList());
        if (cts.IsCancellationRequested) return;

        // Vorhandene Vorschaubilder gleich übernehmen, damit nichts flackert
        var oldThumbs = _all.ToDictionary(i => i.Clip.Path, i => i.Thumb, StringComparer.OrdinalIgnoreCase);
        var oldSelected = _all.Where(i => i.IsSelected).Select(i => i.Clip.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _all = clips.Select(c => new ClipItem(c)
        {
            Thumb = oldThumbs.GetValueOrDefault(c.Path),
            SelectMode = _selectMode,
            IsSelected = oldSelected.Contains(c.Path),
        }).ToList();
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

        _watcher = new System.IO.FileSystemWatcher(folder) { IncludeSubdirectories = true, EnableRaisingEvents = true };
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

        items = _sort switch
        {
            SortMode.Oldest => items.OrderBy(c => c.Clip.Date),
            SortMode.Largest => items.OrderByDescending(c => c.Clip.Size),
            SortMode.Longest => items.OrderByDescending(c => c.Clip.Duration),
            SortMode.Name => items.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase),
            SortMode.Game => items.OrderBy(c => c.Game, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(c => c.Clip.Date),
            _ => items.OrderByDescending(c => c.Clip.Date),
        };

        _visible.Clear();
        foreach (var i in items) _visible.Add(i);

        var total = _all.Where(c => !c.Clip.InCloud).Sum(c => c.Clip.Size);
        var cloud = _all.Where(c => c.Clip.InCloud).ToList();
        var cloudText = cloud.Count > 0 ? $" · {cloud.Count} nur bei Google ({UiHelpers.FormatSize(cloud.Sum(c => c.Clip.Size))})" : "";
        CountText.Text = $"{_all.Count} Clips · {UiHelpers.FormatSize(total)} auf dem PC{cloudText} · {App.Ctl.ClipFolder}";
        UpdateSelectionBar();
        EmptyHint.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_all.Count == 0)
        {
            EmptyTitle.Text = "Noch keine Clips";
            EmptyText.Text = $"Drück im Spiel {(string.IsNullOrWhiteSpace(App.Ctl.Settings.ClipHotkey) ? "deinen OBS-Hotkey (z.B. F8)" : App.Ctl.Settings.ClipHotkey)}, dann taucht der Clip hier auf.\nOrdner: {App.Ctl.ClipFolder}";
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

    private void OpenExports_Click(object sender, RoutedEventArgs e) => App.Ctl.OpenExportFolder();

    // ================= Karten =================

    private static ClipItem? ItemFrom(object sender) => sender is FrameworkElement { DataContext: ClipItem ci } ? ci : null;

    private void Card_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemFrom(sender) is not { } item) return;
        bool ctrl = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        if (_selectMode || ctrl)
        {
            if (!_selectMode) SetSelectMode(true);
            item.IsSelected = !item.IsSelected;
            UpdateSelectionBar();
        }
        else OpenEditor(item);
    }

    // ================= Sortieren =================

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (mode, label) in new[]
                 {
                     (SortMode.Newest, "Neueste zuerst"), (SortMode.Oldest, "Älteste zuerst"),
                     (SortMode.Largest, "Grösste zuerst"), (SortMode.Longest, "Längste zuerst"),
                     (SortMode.Name, "Name (A–Z)"), (SortMode.Game, "Spiel (A–Z)"),
                 })
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = _sort == mode };
            var m = mode;
            mi.Click += (_, _) =>
            {
                _sort = m;
                SortText.Text = label.Replace(" zuerst", "");
                ApplyFilter();
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    // ================= Mehrere auswählen =================

    private void SetSelectMode(bool on)
    {
        _selectMode = on;
        foreach (var i in _all)
        {
            i.SelectMode = on;
            if (!on) i.IsSelected = false;
        }
        SelectText.Text = on ? "Auswahl beenden" : "Auswählen";
        UpdateSelectionBar();
    }

    private void SelectMode_Click(object sender, RoutedEventArgs e) => SetSelectMode(!_selectMode);

    private List<ClipItem> Selected => _all.Where(i => i.IsSelected).ToList();

    private void UpdateSelectionBar()
    {
        SelectionBar.Visibility = _selectMode ? Visibility.Visible : Visibility.Collapsed;
        var sel = Selected;
        SelectionText.Text = sel.Count == 1 ? "1 Clip ausgewählt" : $"{sel.Count} Clips ausgewählt";
        SelectionSub.Text = sel.Count == 0
            ? "Klick auf Clips, um sie auszuwählen. Esc = fertig."
            : $"{UiHelpers.FormatSize(sel.Sum(c => c.Clip.Size))} · {UiHelpers.FormatTime(sel.Sum(c => c.Clip.Duration))} lang";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool all = _visible.All(i => i.IsSelected);
        foreach (var i in _visible) i.IsSelected = !all;
        UpdateSelectionBar();
    }

    private void Library_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.Key == System.Windows.Input.Key.Escape && _selectMode) { SetSelectMode(false); e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.A && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            if (!_selectMode) SetSelectMode(true);
            foreach (var i in _visible) i.IsSelected = true;
            UpdateSelectionBar();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Delete && Selected.Count > 0)
        {
            SelectionDelete_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void SelectionFavorite_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        bool makeFav = !sel.All(i => i.Clip.Favorite); // alle schon Favorit → wieder weg
        foreach (var i in sel) { Lib.SetFavorite(i.Clip, makeFav); i.Refresh(); }
        BuildChips();
        ApplyFilter();
    }

    private void SelectionMerge_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count < 2)
        {
            Dialog.Show("Wähl mindestens zwei Clips aus, die zusammengefügt werden sollen.", "Zusammenfügen");
            return;
        }
        var win = new MergeWindow(sel.Select(i => (i.Clip, i.Thumb)));
        if (Window.GetWindow(this) is { IsVisible: true } owner) win.Owner = owner;
        else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.Show();
    }

    private void SelectionCollection_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = SelectionCollectionButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var col in Lib.Collections)
        {
            var c = col;
            var mi = new MenuItem { Header = c, IsCheckable = true, IsChecked = sel.All(i => i.Clip.Collections.Contains(c)) };
            mi.Click += (_, _) =>
            {
                foreach (var i in sel) Lib.SetInCollection(i.Clip, c, mi.IsChecked);
                BuildChips();
                ApplyFilter();
            };
            menu.Items.Add(mi);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var neu = new MenuItem { Header = "Neue Sammlung …" };
        neu.Click += (_, _) =>
        {
            var name = InputDialog.Ask(Window.GetWindow(this), "Neue Sammlung", "Name der Sammlung:");
            if (string.IsNullOrWhiteSpace(name)) return;
            Lib.AddCollection(name);
            var real = Lib.Collections.First(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            foreach (var i in sel) Lib.SetInCollection(i.Clip, real, true);
            BuildChips();
            ApplyFilter();
        };
        menu.Items.Add(neu);
        menu.IsOpen = true;
    }

    private async void SelectionDelete_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var size = UiHelpers.FormatSize(sel.Sum(i => i.Clip.Size));
        var cloudHint = sel.Any(i => HasCloudCopy(i.Clip))
            ? "\n\nDie Kopien bei Google werden auch gelöscht. Sie landen im Papierkorb von Google Drive." : "";
        if (Dialog.Show($"{sel.Count} Clips ({size}) in den Papierkorb verschieben?\n\nDu kannst sie dort wiederherstellen, bis du den Papierkorb leerst.{cloudHint}",
                "Clips löschen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        int failed = 0;
        foreach (var i in sel)
        {
            if (!DeleteFiles(i.Clip)) failed++;
        }
        if (failed > 0)
            Dialog.Show($"{failed} Clips konnten nicht gelöscht werden. Sind sie vielleicht noch im Editor offen, oder läuft Google Drive nicht?", "Clips löschen",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        await ReloadAsync();
        UpdateSelectionBar();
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
        menu.Items.Add(Item("Datei kopieren (volle Qualität)", () => CopyFile(item)));
        if (HasCloudCopy(item.Clip))
        {
            menu.Items.Add(Item("Link kopieren (Google Drive)", () => _ = CopyLinkAsync(item)));
            if (Lib.GetMeta(item.Clip.Path)?.CloudShared == true)
                menu.Items.Add(Item("Nicht mehr teilen", () => _ = UnshareAsync(item)));
        }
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
            Dialog.Show(ex is IOException && !ex.Message.Contains("gibt es schon")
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
        catch (Exception ex) { Dialog.Show(ex.Message, "Sammlung umbenennen"); }
    }

    private void DeleteCollection(string name)
    {
        if (Dialog.Show($"Sammlung „{name}“ löschen? Die Clips selbst bleiben erhalten.", "Sammlung löschen",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Lib.DeleteCollection(name);
        foreach (var i in _all) i.Clip.Collections.Remove(name);
        if (_collectionFilter == name) _collectionFilter = "";
        BuildChips();
        ApplyFilter();
    }

    private void CopyFile(ClipItem item)
    {
        try
        {
            ClipboardHelper.CopyFile(item.Clip.Path);
            var mb = item.Clip.Size / 1024.0 / 1024.0;
            ((App)Application.Current).ShowOverlay("Clip kopiert", $"{mb:0.0} MB · mit Strg+V einfügen");
        }
        catch (Exception ex)
        {
            Dialog.Show(ex.Message.Replace(" Die Datei liegt aber im Export-Ordner.", ""), "Datei kopieren",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task CopyLinkAsync(ClipItem item)
    {
        try
        {
            if (!EnsureShareFolder()) return;
            var link = await App.Ctl.ShareClipAsync(item.Clip.Path);
            ClipboardHelper.CopyText(link);
            ((App)Application.Current).ShowOverlay("Link kopiert", "Mit Strg+V einfügen");
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Log.Write("Link kopieren: " + ex.Message);
            Dialog.Show(ex.Message, "Link kopieren", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Beim ersten Mal: Ordner „Geteilt“ anlegen und erklären, wie man ihn bei Google freigibt. false = noch nicht fertig.</summary>
    private static bool EnsureShareFolder()
    {
        var s = App.Ctl.Settings;
        if (s.CloudShareReady) return true;
        var cloud = s.CloudFolder;
        if (string.IsNullOrWhiteSpace(cloud) || !Directory.Exists(cloud))
            throw new IOException("Google Drive ist gerade nicht erreichbar. Läuft das Programm und bist du angemeldet?");
        var folder = CloudSync.ShareFolder(cloud);
        Directory.CreateDirectory(folder);
        if (GoogleDrive.FolderLink(folder) is not { } page)
            throw new IOException("Google Drive legt den Ordner „Geteilt“ gerade an. Versuch es in einer Minute nochmals.");

        if (Dialog.Show("Damit andere den Link öffnen können, musst du einmal den Ordner „Geteilt“ freigeben:\n\n" +
                        "1. Gleich öffnet sich der Ordner im Browser.\n" +
                        "2. Klick oben auf den Ordnernamen, dann „Freigeben“ → „Freigeben“.\n" +
                        "3. Stell „Allgemeiner Zugriff“ auf „Jeder mit dem Link“, Rolle „Betrachter“.\n\n" +
                        "Nur Clips, bei denen du „Link kopieren“ drückst, kommen in diesen Ordner. Alle anderen bleiben privat.\n\n" +
                        "Ordner jetzt öffnen?", "Link kopieren", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return false;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true });
        if (Dialog.Show("Ist der Ordner „Geteilt“ jetzt für „Jeder mit dem Link“ freigegeben?", "Link kopieren",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        s.CloudShareReady = true;
        s.Save();
        return true;
    }

    private async Task UnshareAsync(ClipItem item)
    {
        try
        {
            await App.Ctl.UnshareClipAsync(item.Clip.Path);
            ((App)Application.Current).ShowOverlay("Nicht mehr geteilt", "Der Link geht für andere nicht mehr");
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Log.Write("Nicht mehr teilen: " + ex.Message);
            Dialog.Show(ex.Message, "Nicht mehr teilen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task CopyForDiscordAsync(ClipItem item)
    {
        if (!App.Ctl.FFmpeg.IsAvailable)
        {
            Dialog.Show("Dafür braucht es FFmpeg (siehe Anleitung).", "Für Discord");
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
            Dialog.Show(ex.Message, "Für Discord", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Gibt es bei Google eine Kopie, oder liegt der Clip sogar nur dort?</summary>
    private bool HasCloudCopy(ClipInfo clip) => clip.InCloud || !string.IsNullOrEmpty(Lib.GetMeta(clip.Path)?.CloudPath);

    /// <summary>Löscht den Clip, sein Vorschaubild und die Kopie bei Google. false = die Datei ging nicht.</summary>
    private bool DeleteFiles(ClipInfo clip)
    {
        var copy = clip.InCloud ? "" : Lib.GetMeta(clip.Path)?.CloudPath ?? "";
        if (!Native.MoveToRecycleBin(clip.Path)) return false;
        Lib.RemoveMeta(clip.Path);
        try { File.Delete(clip.ThumbnailPath); } catch { }
        if (copy != "" && !(File.Exists(copy) && Native.MoveToRecycleBin(copy)))
            Log.Write("Kopie bei Google nicht gelöscht (Google Drive nicht erreichbar?): " + copy);
        return true;
    }

    private async Task DeleteAsync(ClipItem item)
    {
        var r = Dialog.Show(item.Clip.InCloud
                ? $"„{item.Title}“ ({item.Clip.FileName}) bei Google löschen?\n\nDer Clip liegt nur noch dort. Er landet im Papierkorb von Google Drive."
                : $"„{item.Title}“ ({item.Clip.FileName}) in den Papierkorb verschieben?" +
                  (HasCloudCopy(item.Clip) ? "\n\nDie Kopie bei Google wird auch gelöscht. Sie landet im Papierkorb von Google Drive." : ""), "Clip löschen",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        // Ist der Clip noch als Tab offen, zuerst schliessen. Der Player gibt die Datei erst kurz danach frei.
        if (((App)Application.Current).CloseEditor(item.Clip.Path)) await Task.Delay(400);

        if (DeleteFiles(item.Clip)) await ReloadAsync();
        else
        {
            Dialog.Show(item.Clip.InCloud
                    ? "Löschen ging nicht. Läuft Google Drive, und ist der Clip im Editor geschlossen?"
                    : "Löschen ging nicht. Ist der Clip vielleicht noch im Editor offen?", "Clip löschen",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenEditor(ClipItem item) => ((App)Application.Current).OpenEditor(item.Clip.Path);
}
