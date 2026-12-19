using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ClipTool.Core;
using ClipTool.Services;
using Microsoft.Win32;

namespace ClipTool.Views;

public partial class ProfileView : UserControl
{
    private static readonly string[] AccentColors =
        { "#7C5CFF", "#4EA8FF", "#2DD4BF", "#3DDC97", "#FFB547", "#FF7A45", "#FF5C7A", "#F472B6" };

    private string _selectedColor;

    public ProfileView()
    {
        InitializeComponent();
        _selectedColor = App.Ctl.Settings.Profile.AccentColor;
        NameBox.Text = App.Ctl.Settings.Profile.Name;
        DataPathText.Text = AppPaths.DataDir;
        AppNameBox.MaxLength = UserProfile.MaxAppNameLength;
        AppNameBox.Text = App.Ctl.Settings.Profile.AppName;
        StartMenuShortcutCheck.IsChecked = App.Ctl.Settings.Profile.StartMenuShortcut;
        DesktopShortcutCheck.IsChecked = App.Ctl.Settings.Profile.DesktopShortcut;
        BuildColors();
        UpdateAvatar();
        UpdateAppIcon();
        IsVisibleChanged += (_, _) => { if (IsVisible) UpdateStats(); };
    }

    private void BuildColors()
    {
        ColorPanel.Children.Clear();
        foreach (var hex in AccentColors)
        {
            var color = UiHelpers.ParseColor(hex, Colors.Purple);
            var selected = string.Equals(hex, _selectedColor, StringComparison.OrdinalIgnoreCase);
            var dot = new Ellipse
            {
                Width = 30,
                Height = 30,
                Fill = new SolidColorBrush(color),
                Stroke = selected ? Brushes.White : Brushes.Transparent,
                StrokeThickness = 3,
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex,
            };
            dot.MouseLeftButtonUp += (_, _) =>
            {
                _selectedColor = hex;
                App.ApplyAccent(hex); // gleich Vorschau zeigen
                BuildColors();
            };
            ColorPanel.Children.Add(dot);
        }
    }

    private void UpdateAvatar()
    {
        var p = App.Ctl.Settings.Profile;
        var img = UiHelpers.LoadImage(p.AvatarPath, 220);
        if (img != null)
        {
            AvatarCircle.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            AvatarInitial.Visibility = Visibility.Collapsed;
            RemoveAvatarButton.Visibility = Visibility.Visible;
        }
        else
        {
            AvatarCircle.SetResourceReference(Shape.FillProperty, "AccentBrush");
            var name = string.IsNullOrWhiteSpace(NameBox.Text) ? "?" : NameBox.Text.Trim();
            AvatarInitial.Text = name[..1].ToUpper();
            AvatarInitial.Visibility = Visibility.Visible;
            RemoveAvatarButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateStats()
    {
        var stats = App.Ctl.Stats;
        var first = stats.FirstDay();
        var settings = App.Ctl.Settings;
        var r = stats.GetRecap(first, DateTime.Today, exe => GameDetector.IsExcluded(exe, settings));
        TotalClips.Text = r.Clips.ToString();
        TotalPlay.Text = StatsService.FormatDuration(r.Games.Sum(g => g.PlaySeconds));
        FavGame.Text = r.TopGame is { PlaySeconds: > 0 } t ? t.Name : "–";
        var created = App.Ctl.Settings.Profile.CreatedAt;
        Since.Text = (created < first ? created : first).ToString("dd.MM.yyyy");
    }

    private async void ChooseAvatar_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Profilbild wählen", Filter = AvatarImporter.FileFilter };
        if (dlg.ShowDialog() == true) await SetAvatarAsync(dlg.FileName);
    }

    // Bild direkt auf den Kreis ziehen
    private void Avatar_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Avatar_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            await SetAvatarAsync(files[0]);
    }

    private async Task SetAvatarAsync(string source)
    {
        try
        {
            var p = App.Ctl.Settings.Profile;
            var newFile = await AvatarImporter.ImportAsync(source, App.Ctl.FFmpeg);
            // Altes Bild weg (neuer Name, damit nichts gecacht bleibt)
            if (p.AvatarPath != null && File.Exists(p.AvatarPath)) try { File.Delete(p.AvatarPath); } catch { }
            p.AvatarFile = newFile;
            App.Ctl.SaveProfile();
            UpdateAvatar();
        }
        catch (Exception ex)
        {
            Dialog.Show(ex.Message, "Profilbild", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RemoveAvatar_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        try { if (p.AvatarPath != null) File.Delete(p.AvatarPath); } catch { }
        p.AvatarFile = "";
        App.Ctl.SaveProfile();
        UpdateAvatar();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Ctl.Settings.Profile;
        p.Name = NameBox.Text.Trim();
        p.AccentColor = _selectedColor;
        App.Ctl.SaveProfile();
        UpdateAvatar();
        SavedText.Text = "Gespeichert ✓";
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
        AppNameBox.Text = p.AppName;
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

    private void OpenData_Click(object sender, RoutedEventArgs e) => UiHelpers.ShowInExplorer(AppPaths.DataDir);
}
