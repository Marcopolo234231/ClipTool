using ClipTool.Services;
using System.Windows;
using System.Windows.Input;

namespace ClipTool;

/// <summary>Kleines Fenster, das nach einem Text fragt (z.B. neuer Name).</summary>
public partial class InputDialog : Window
{
    public InputDialog()
    {
        InitializeComponent();
        WindowStyling.Apply(this);
        Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    /// <summary>Gibt den eingegebenen Text zurück oder null bei Abbrechen.</summary>
    public static string? Ask(Window? owner, string title, string prompt, string initial = "", string? hint = null)
    {
        var dlg = new InputDialog { Title = title };
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.PromptText.Text = prompt;
        dlg.InputBox.Text = initial;
        if (hint != null)
        {
            dlg.HintText.Text = hint;
            dlg.HintText.Visibility = Visibility.Visible;
        }
        return dlg.ShowDialog() == true ? dlg.InputBox.Text.Trim() : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (InputBox.Text.Trim() == "") return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Ok_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
    }
}
