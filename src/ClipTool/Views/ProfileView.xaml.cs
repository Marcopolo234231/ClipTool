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
    public ProfileView()
    {
        InitializeComponent();
        ShowName();
        DataPathText.Text = AppPaths.DataDir;
        UpdateAvatar();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            WhereText.Text = App.Ctl.Settings.ProfileSyncEnabled
                ? "Dein Profil ist auf allen deinen PCs gleich, über dein Google Drive. Die Statistik zählt alle PCs zusammen."
                : "Dein Profil gibt es nur auf diesem PC. Unter Einstellungen → „Mehrere PCs“ kannst du es über dein Google Drive mitnehmen.";
            UpdateStats();
        };
        App.Ctl.ProfileSynced += () =>
        {
            // Einen angefangenen Namen nicht wegnehmen
            if (NameBox.Text == _shownName) ShowName();
            UpdateAvatar();
            if (IsVisible) UpdateStats();
        };
    }

    private string _shownName = "";

    private void ShowName() => NameBox.Text = _shownName = App.Ctl.Settings.Profile.Name;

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
        ShowName();
        App.Ctl.SaveProfile();
        UpdateAvatar();
        SavedText.Text = "Gespeichert ✓";
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => UiHelpers.ShowInExplorer(AppPaths.DataDir);
}
