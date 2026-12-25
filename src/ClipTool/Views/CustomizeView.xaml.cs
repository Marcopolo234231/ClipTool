using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClipTool.Core;
using ClipTool.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace ClipTool.Views;

/// <summary>Eigener Menüpunkt „Anpassen“: Farbschema, Akzentfarbe, App-Name, App-Bild und Verknüpfungen.</summary>
public partial class CustomizeView : UserControl
{
    private static readonly string[] AccentColors =
        { ThemePalette.DefaultAccent, "#4EA8FF", "#2DD4BF", "#3DDC97", "#FFB547", "#FF7A45", "#FF5C7A", "#F472B6" };

    public CustomizeView()
    {
        InitializeComponent();
        var p = App.Ctl.Settings.Profile;
        AppNameBox.MaxLength = UserProfile.MaxAppNameLength;
        AppNameBox.Text = p.AppName;
        StartMenuShortcutCheck.IsChecked = p.StartMenuShortcut;
        DesktopShortcutCheck.IsChecked = p.DesktopShortcut;
        UpdateDesign();
        UpdateAppIcon();
        _shownAppName = p.AppName;
        App.Ctl.ProfileSynced += () =>
        {
            // Einen angefangenen Namen nicht wegnehmen
            if (AppNameBox.Text == _shownAppName) AppNameBox.Text = App.Ctl.Settings.Profile.AppName;
            _shownAppName = App.Ctl.Settings.Profile.AppName;
            UpdateDesign();
            UpdateAppIcon();
        };
    }

    private string _shownAppName;

    // ---------- Design ----------

    private static SolidColorBrush ToBrush(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));

    /// <summary>Zeigt an, was gerade gewählt ist.</summary>
    private void UpdateDesign()
    {
        var p = App.Ctl.Settings.Profile;
        bool custom = p.Theme == ThemePalette.CustomId;
        // Unbekanntes Schema (z.B. aus einer anderen Version) sieht aus wie der Standard, also auch so anzeigen
        var current = custom || ThemePalette.Presets.Any(t => t.Id == p.Theme) ? p.Theme : ThemePalette.DefaultId;

        ThemePanel.Children.Clear();
        foreach (var t in ThemePalette.Presets)
            AddThemeTile(t.Id, t.Name, ThemePalette.BackgroundFor(t.Id, null), t.Id == current);
        AddThemeTile(ThemePalette.CustomId, "Eigenes", ThemePalette.BackgroundFor(ThemePalette.CustomId, p.CustomBackground), custom);

        CustomBackgroundRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        BackgroundBox.Text = ThemePalette.BackgroundFor(ThemePalette.CustomId, p.CustomBackground).ToString();

        var accent = Rgb.Parse(p.AccentColor, Rgb.Parse(ThemePalette.DefaultAccent, Rgb.White)).ToString();
        AccentBox.Text = accent;
        ColorPanel.Children.Clear();
        foreach (var hex in AccentColors)
        {
            var dot = new Ellipse
            {
                Width = 30,
                Height = 30,
                Fill = ToBrush(Rgb.Parse(hex, Rgb.White)),
                StrokeThickness = 3,
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand,
                ToolTip = hex,
            };
            if (hex == accent) dot.SetResourceReference(Shape.StrokeProperty, "TextBrush");
            dot.MouseLeftButtonUp += (_, _) => SetAccent(hex);
            ColorPanel.Children.Add(dot);
        }
    }

    /// <summary>Kleine Vorschau vom Schema: Hintergrund, Karte, Schrift und Akzentfarbe.</summary>
    private void AddThemeTile(string id, string name, Rgb background, bool selected)
    {
        var t = ThemePalette.Create(background, App.Ctl.Settings.Profile.AccentColor);
        var lines = new StackPanel { Margin = new Thickness(8) };
        lines.Children.Add(new Border { Height = 5, Width = 44, CornerRadius = new CornerRadius(2), Background = ToBrush(t.Text), HorizontalAlignment = HorizontalAlignment.Left });
        lines.Children.Add(new Border { Height = 4, Width = 30, CornerRadius = new CornerRadius(2), Background = ToBrush(t.SubText), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) });
        lines.Children.Add(new Border { Height = 7, Width = 26, CornerRadius = new CornerRadius(3), Background = ToBrush(t.Accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) });
        var preview = new Border
        {
            Height = 58,
            CornerRadius = new CornerRadius(6),
            Background = ToBrush(t.Bg),
            Child = new Border { Margin = new Thickness(7), CornerRadius = new CornerRadius(5), Background = ToBrush(t.Card), Child = lines },
        };
        var label = new TextBlock { Text = name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 2) };
        var content = new StackPanel { Width = 92 };
        content.Children.Add(preview);
        content.Children.Add(label);

        // ToggleButton, damit die Auswahl auch mit der Tastatur geht
        var tile = new System.Windows.Controls.Primitives.ToggleButton
        {
            Style = (Style)FindResource("ToggleChipButton"),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 10, 10),
            IsChecked = selected,
            Content = content,
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, "Farbschema " + name);
        tile.Click += (_, _) => SetTheme(id);
        ThemePanel.Children.Add(tile);
    }

    private void SaveDesign(string info)
    {
        App.Ctl.SaveProfile();
        UpdateDesign();
        DesignInfo.Text = info;
    }

    private void SetTheme(string id)
    {
        var p = App.Ctl.Settings.Profile;
        // Beim ersten Mal „Eigenes“ mit der Farbe starten, die gerade zu sehen ist
        if (id == ThemePalette.CustomId && !Rgb.TryParse(p.CustomBackground, out _))
            p.CustomBackground = ThemePalette.BackgroundFor(p.Theme, null).ToString();
        p.Theme = id;
        SaveDesign("Gespeichert ✓");
    }

    private void SetAccent(string hex)
    {
        App.Ctl.Settings.Profile.AccentColor = hex;
        SaveDesign("Gespeichert ✓");
    }

    private void SetBackground(string hex)
    {
        var p = App.Ctl.Settings.Profile;
        p.CustomBackground = hex;
        p.Theme = ThemePalette.CustomId;
        SaveDesign("Gespeichert ✓");
    }

    /// <summary>Übernimmt einen eingetippten Farbcode. Bei Unsinn bleibt die alte Farbe.</summary>
    private void ApplyTyped(TextBox box, string? current, Action<string> apply)
    {
        if (!Rgb.TryParse(box.Text, out var c))
        {
            UpdateDesign();
            DesignInfo.Text = "Das ist kein Farbcode. Er sieht so aus: #7C5CFF";
            return;
        }
        if (!Rgb.TryParse(current, out var old) || old != c) apply(c.ToString());
    }

    private void ApplyTypedAccent() => ApplyTyped(AccentBox, App.Ctl.Settings.Profile.AccentColor, SetAccent);
    private void ApplyTypedBackground() => ApplyTyped(BackgroundBox, App.Ctl.Settings.Profile.CustomBackground, SetBackground);

    private void AccentBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyTypedAccent(); }
    private void AccentBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyTypedAccent();
    private void BackgroundBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyTypedBackground(); }
    private void BackgroundBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Wer gerade ein anderes Schema angeklickt hat, soll nicht wieder bei „Eigenes“ landen
        if (App.Ctl.Settings.Profile.Theme == ThemePalette.CustomId) ApplyTypedBackground();
    }

    private void PickAccent_Click(object sender, RoutedEventArgs e) => PickColor(AccentBox.Text, SetAccent);
    private void PickBackground_Click(object sender, RoutedEventArgs e) => PickColor(BackgroundBox.Text, SetBackground);

    /// <summary>Farbfenster von Windows.</summary>
    private static void PickColor(string start, Action<string> apply)
    {
        var c = Rgb.Parse(start, Rgb.White);
        using var dlg = new WinForms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B) };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            apply(new Rgb(dlg.Color.R, dlg.Color.G, dlg.Color.B).ToString());
    }

    private void ResetDesign_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        p.Theme = ThemePalette.DefaultId;
        p.AccentColor = ThemePalette.DefaultAccent;
        SaveDesign("Standard-Design ist wieder da ✓");
    }

    // ---------- App-Name und Bild ----------

    private void UpdateAppIcon()
    {
        var img = UiHelpers.LoadImage(App.Ctl.Settings.Profile.AppIconPath, 160);
        if (img != null)
        {
            AppIconBox.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            AppIconGlyph.Visibility = Visibility.Collapsed;
            RemoveAppIconButton.Visibility = Visibility.Visible;
        }
        else
        {
            AppIconBox.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
            AppIconGlyph.Visibility = Visibility.Visible;
            RemoveAppIconButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void ChooseAppIcon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "App-Bild wählen", Filter = AvatarImporter.FileFilter };
        if (dlg.ShowDialog() == true) await SetAppIconAsync(dlg.FileName);
    }

    // Bild direkt auf das Symbol ziehen
    private void AppIcon_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void AppIcon_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            await SetAppIconAsync(files[0]);
    }

    private async Task SetAppIconAsync(string source)
    {
        try
        {
            var p = App.Ctl.Settings.Profile;
            var newFile = await AvatarImporter.ImportAsync(source, App.Ctl.FFmpeg, "appicon");
            if (p.AppIconPath != null && File.Exists(p.AppIconPath)) try { File.Delete(p.AppIconPath); } catch { }
            p.AppIconFile = newFile;
            var problem = App.Ctl.SaveProfile();
            UpdateAppIcon();
            AppSavedText.Text = problem ?? "Bild übernommen ✓";
        }
        catch (Exception ex)
        {
            Dialog.Show(ex.Message, "App-Bild", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RemoveAppIcon_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        try { if (p.AppIconPath != null) File.Delete(p.AppIconPath); } catch { }
        p.AppIconFile = "";
        var problem = App.Ctl.SaveProfile();
        UpdateAppIcon();
        AppSavedText.Text = problem ?? "Normales Symbol ✓";
    }

    private void SaveAppName_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        p.AppName = UserProfile.CleanAppName(AppNameBox.Text);
        AppNameBox.Text = _shownAppName = p.AppName;
        AppSavedText.Text = App.Ctl.SaveProfile() ?? "Gespeichert ✓";
    }

    private void ShortcutCheck_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        p.StartMenuShortcut = StartMenuShortcutCheck.IsChecked == true;
        p.DesktopShortcut = DesktopShortcutCheck.IsChecked == true;
        var problem = App.Ctl.SaveProfile();
        AppSavedText.Text = problem ?? (p.StartMenuShortcut || p.DesktopShortcut
            ? $"Verknüpfung „{ShortcutNaming.FileName(p.DisplayAppName)}“ angelegt ✓"
            : "Verknüpfung entfernt ✓");
    }
}
