using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using ClipTool.Core;
using ClipTool.Services;

namespace ClipTool;

/// <summary>Ein Clip in der Liste zum Zusammenfügen.</summary>
public class MergeItem : ObservableObject
{
    public ClipInfo Clip { get; }
    public ImageSource? Thumb { get; }
    public MergeItem(ClipInfo clip, ImageSource? thumb) { Clip = clip; Thumb = thumb; }

    private int _number;
    public int Number { get => _number; set => Set(ref _number, value); }
    public string Title => Clip.DisplayTitle;
    public string Sub => $"{Clip.Game} · {UiHelpers.FormatDate(Clip.Date)} · {(Clip.Duration > 0 ? UiHelpers.FormatTime(Clip.Duration) : "…")}";
}

/// <summary>Mehrere Clips zu einem Video zusammenfügen (Highlight-Video).</summary>
public partial class MergeWindow : Window
{
    private const double FadeSeconds = 0.5;
    private readonly ObservableCollection<MergeItem> _items = new();
    private bool _busy;
    public bool IsBusy => _busy;
    private string? _lastOutput;
    private CancellationTokenSource? _cts;

    public MergeWindow(IEnumerable<(ClipInfo Clip, ImageSource? Thumb)> clips)
    {
        InitializeComponent();
        WindowStyling.Apply(this);
        foreach (var (clip, thumb) in clips.OrderBy(c => c.Clip.Date)) _items.Add(new MergeItem(clip, thumb));
        ClipList.ItemsSource = _items;
        Renumber();
    }

    private void Renumber()
    {
        for (int i = 0; i < _items.Count; i++) _items[i].Number = i + 1;
        MergeButton.IsEnabled = !_busy && _items.Count >= 2;

        var total = _items.Sum(i => i.Clip.Duration);
        if (FadeCheck.IsChecked == true && _items.Count > 1) total -= FadeSeconds * (_items.Count - 1);
        InfoText.Text = _items.Count < 2
            ? "Es braucht mindestens zwei Clips."
            : $"{_items.Count} Clips · etwa {UiHelpers.FormatTime(Math.Max(0, total))} lang. " +
              "Grösse und Bildrate kommen vom ersten Clip. Ist Spur 1 der Gesamtmix, wird nur sie genommen, sonst werden alle Spuren gemischt.";
    }

    private static MergeItem? ItemFrom(object sender) => sender is FrameworkElement { DataContext: MergeItem m } ? m : null;

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ItemFrom(sender) is not { } m) return;
        var i = _items.IndexOf(m);
        if (i > 0) _items.Move(i, i - 1);
        Renumber();
    }

    private void Down_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ItemFrom(sender) is not { } m) return;
        var i = _items.IndexOf(m);
        if (i >= 0 && i < _items.Count - 1) _items.Move(i, i + 1);
        Renumber();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ItemFrom(sender) is not { } m) return;
        _items.Remove(m);
        Renumber();
    }

    private void SortByDate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var sorted = _items.OrderBy(i => i.Clip.Date).ToList();
        _items.Clear();
        foreach (var i in sorted) _items.Add(i);
        Renumber();
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Renumber();
    }

    private async void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _items.Count < 2) return;
        var ff = App.Ctl.FFmpeg;
        if (!ff.IsAvailable)
        {
            Dialog.Show("FFmpeg wurde nicht gefunden. Ohne FFmpeg kann ClipTool keine Videos zusammenfügen.", "Zusammenfügen");
            return;
        }

        _busy = true;
        Renumber();
        OpenButton.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        StatusText.Text = "Füge zusammen …";

        var file = $"Highlight_{DateTime.Now:yyyy-MM-dd_HHmmss}.mp4";
        var output = Path.Combine(App.Ctl.ExportFolder, file);
        var req = new MergeRequest
        {
            InputPaths = _items.Select(i => i.Clip.Path).ToList(),
            OutputPath = output,
            FadeSeconds = FadeCheck.IsChecked == true ? FadeSeconds : 0,
            FirstTrackIsMix = App.Ctl.Settings.FirstTrackIsMix,
        };

        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(p =>
            {
                Progress.Value = p;
                StatusText.Text = "Füge zusammen … " + p.ToString("P0");
            });
            await ff.MergeAsync(req, progress, _cts.Token);
            _lastOutput = output;
            OpenButton.Visibility = Visibility.Visible;
            StatusText.Text = "Fertig: " + file;
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(output); } catch { }
        }
        catch (Exception ex)
        {
            Log.Write("Zusammenfügen: " + ex);
            StatusText.Text = "Zusammenfügen fehlgeschlagen";
            Dialog.Show(ex.Message, "Zusammenfügen fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            _cts = null;
            Progress.Visibility = Visibility.Collapsed;
            Renumber();
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_lastOutput != null) UiHelpers.ShowInExplorer(_lastOutput);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_busy)
        {
            if (Dialog.Show("Das Video wird noch zusammengefügt. Abbrechen?", "Zusammenfügen", MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _cts?.Cancel();
        }
        base.OnClosing(e);
    }
}
