using ClipTool.Services;
using System.Windows;
using System.Windows.Input;

namespace ClipTool;

/// <summary>
/// „Speichern …“ im Editor: als Kopie oder übers Original, Tonspuren getrennt oder gemischt.
/// </summary>
public partial class SaveDialog : Window
{
    private int _trackCount;
    private bool _firstIsMix;

    public bool Overwrite => TargetOriginal.IsChecked == true;
    public bool KeepTracks => TracksKeep.IsChecked == true;

    public SaveDialog()
    {
        InitializeComponent();
        WindowStyling.Apply(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
            else if (e.Key == Key.Enter) { DialogResult = true; e.Handled = true; }
        };
    }

    /// <summary>Zeigt den Dialog. null = abgebrochen.</summary>
    public static (bool Overwrite, bool KeepTracks)? Ask(Window owner, string fileName, int trackCount, bool firstIsMix, bool keepTracks)
    {
        var dlg = new SaveDialog { _trackCount = trackCount, _firstIsMix = firstIsMix };
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.TargetOriginal.ToolTip = fileName;
        (keepTracks ? dlg.TracksKeep : dlg.TracksMix).IsChecked = true;
        dlg.UpdateHints();
        return dlg.ShowDialog() == true ? (dlg.Overwrite, dlg.KeepTracks) : null;
    }

    private void Option_Changed(object sender, RoutedEventArgs e) => UpdateHints();

    private void UpdateHints()
    {
        if (TargetHint == null || TracksHint == null || TrackPanel == null || OkButton == null) return;
        TargetHint.Text = Overwrite
            ? "Der Clip wird mit deinen Änderungen überschrieben (Start/Ende, Tempo, Format, Text …). " +
              "Das alte Original kommt in den Papierkorb, falls du es doch zurück willst."
            : "Neue Datei im Export-Ordner. Das Original bleibt, wie es ist.";

        if (_trackCount <= 1)
        {
            TracksHint.Text = "Dieser Clip hat nur eine Tonspur.";
            TrackPanel.IsEnabled = false;
        }
        else if (KeepTracks)
        {
            TracksHint.Text = $"Alle {_trackCount} Spuren bleiben einzeln, in der gleichen Reihenfolge (gut für Premiere/DaVinci). " +
                              "Deine Lautstärken werden eingerechnet, stumme Spuren bleiben als leere Spur drin." +
                              (_firstIsMix ? " Spur 1 (Gesamtmix von OBS) bleibt hörbar, damit der Clip überall normal klingt." : "");
        }
        else
        {
            TracksHint.Text = "Eine einzige Spur, genau so, wie du es im Editor hörst (zum Teilen).";
        }
        OkButton.Content = Overwrite ? "Original ersetzen" : "Speichern";
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
