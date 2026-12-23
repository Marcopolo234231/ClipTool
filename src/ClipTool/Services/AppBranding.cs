using System.Windows;
using System.Windows.Media;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Eigener App-Name und eigenes App-Bild (Anpassen → "App-Name und Bild").
/// Fenster holen sich beides über die Ressourcen "AppName" und "AppIcon" (DynamicResource),
/// darum ändert sich alles sofort, ohne Neustart.
/// </summary>
public static class AppBranding
{
    /// <summary>Wird ausgelöst, wenn Name oder Bild geändert wurden (z.B. für das Tray-Symbol).</summary>
    public static event Action? Changed;

    /// <summary>Aktueller Anzeigename, z.B. "ClipTool" oder der eigene Name.</summary>
    public static string Name { get; private set; } = UserProfile.DefaultAppName;

    /// <summary>Das eigene Bild, oder null wenn das normale ClipTool-Symbol verwendet wird.</summary>
    public static ImageSource? CustomIcon { get; private set; }

    /// <summary>Pfad zum eigenen Bild (PNG im Datenordner), oder null.</summary>
    public static string? CustomIconPath { get; private set; }

    private static ImageSource? _defaultIcon;

    public static void Apply(UserProfile p)
    {
        var res = Application.Current.Resources;
        _defaultIcon ??= res["AppIcon"] as ImageSource;

        Name = p.DisplayAppName;
        CustomIcon = UiHelpers.LoadImage(p.AppIconPath, 128);
        CustomIconPath = CustomIcon != null ? p.AppIconPath : null;

        res["AppName"] = Name;
        if ((CustomIcon ?? _defaultIcon) is { } icon) res["AppIcon"] = icon;

        Changed?.Invoke();
    }
}
