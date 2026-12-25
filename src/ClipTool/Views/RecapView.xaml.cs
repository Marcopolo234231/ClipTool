using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipTool.Core;
using ClipTool.Services;

namespace ClipTool.Views;

public class RecapRow
{
    public string Exe { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Angezeigter Name ("Unbekannt" wird zu "Ohne Spiel").</summary>
    public string DisplayName => IsUnknown ? "Ohne Spiel" : Name;
    public bool IsUnknown => Name.Equals(StatsService.UnknownGame, StringComparison.OrdinalIgnoreCase);
    public double PlaySeconds { get; init; }
    public double Max { get; init; }
    public int Clips { get; init; }
    public string PlayText { get; init; } = "";
    public string ReadyText { get; init; } = "";
}

public partial class RecapView : UserControl
{
    private string _period = "week";
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(30) };

    public RecapView()
    {
        InitializeComponent();
        AddChip("Heute", "today");
        AddChip("7 Tage", "week");
        AddChip("30 Tage", "month");
        AddChip("Alles", "all");

        _refresh.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { Refresh(); _refresh.Start(); }
            else _refresh.Stop();
        };
    }

    private void AddChip(string text, string key)
    {
        var rb = new RadioButton
        {
            Content = text,
            Style = (Style)FindResource("Chip"),
            GroupName = "RecapPeriod",
            IsChecked = key == _period,
        };
        rb.Checked += (_, _) => { _period = key; Refresh(); };
        PeriodChips.Children.Add(rb);
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e) => Remove(sender, false);
    private void RemoveAndNever_Click(object sender, RoutedEventArgs e) => Remove(sender, true);

    private void Remove(object sender, bool never)
    {
        if (sender is not FrameworkElement { DataContext: RecapRow row }) return;
        if (Dialog.Show($"„{row.DisplayName}“ aus dem Recap löschen?", "Recap", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        App.Ctl.RemoveGameFromRecap(row.Name);
        // "Ohne Spiel" sind Clips ohne erkanntes Spiel, da gibt es kein Programm zum Ausschliessen
        if (never && !row.IsUnknown)
        {
            // Name → exe: entweder ist es ein Programmname ("xyz.exe") oder wir nehmen den eigenen Namen aus den Einstellungen
            var s = App.Ctl.Settings;
            var exe = !string.IsNullOrEmpty(row.Exe) ? row.Exe
                : row.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? row.Name
                : s.GameNames.FirstOrDefault(kv => kv.Value == row.Name).Key ?? App.Ctl.Library.ExeForGame(row.Name);
            if (exe == null)
            {
                Dialog.Show($"Ich weiss nicht, welches Programm zu „{row.Name}“ gehört. Trag es in den Einstellungen bei „Zählt nie als Spiel“ ein.", "Recap");
            }
            else if (!s.NeverGames.Contains(exe, StringComparer.OrdinalIgnoreCase)) s.NeverGames.Add(exe);
            App.Ctl.SaveSettings(s);
        }
        Refresh();
    }

    private void Refresh()
    {
        var stats = App.Ctl.Stats;
        var to = DateTime.Today;
        var from = _period switch
        {
            "today" => to,
            "week" => to.AddDays(-6),
            "month" => to.AddDays(-29),
            _ => stats.FirstDay(),
        };
        var settings = App.Ctl.Settings;
        var r = stats.GetRecap(from, to, exe => GameDetector.IsExcluded(exe, settings));

        PeriodText.Text = from == to ? $"Heute, {to:dd.MM.yyyy}" : $"{from:dd.MM.yyyy} – {to:dd.MM.yyyy} · an {r.PlayedDays} {(r.PlayedDays == 1 ? "Tag" : "Tagen")} gespielt";
        PlayTimeText.Text = StatsService.FormatDuration(r.PlaySeconds);
        ReadyTimeText.Text = StatsService.FormatDuration(r.ClipReadySeconds);
        ClipsText.Text = r.Clips.ToString();

        if (r.TopGame is { PlaySeconds: > 0 } top)
        {
            TopGameText.Text = top.Name;
            TopGameSub.Text = StatsService.FormatDuration(top.PlaySeconds) +
                              (r.MostClipped != null ? $" · am meisten geclippt: {r.MostClipped.Name} ({r.MostClipped.Clips})" : "");
        }
        else
        {
            TopGameText.Text = "–";
            TopGameSub.Text = "";
        }

        var max = r.Games.Count > 0 ? Math.Max(1, r.Games.Max(g => g.PlaySeconds)) : 1;
        GameList.ItemsSource = r.Games.Select(g => new RecapRow
        {
            Name = g.Name,
            Exe = g.Exe,
            PlaySeconds = g.PlaySeconds,
            Max = max,
            Clips = g.Clips,
            // Bei Clips ohne Spiel gibt es keine Spielzeit
            PlayText = g.Name == StatsService.UnknownGame && g.PlaySeconds == 0 ? "–" : StatsService.FormatDuration(g.PlaySeconds),
            ReadyText = g.Name == StatsService.UnknownGame && g.ClipReadySeconds == 0 ? "–" : StatsService.FormatDuration(g.ClipReadySeconds),
        }).ToList();
        NoGamesText.Visibility = r.Games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
