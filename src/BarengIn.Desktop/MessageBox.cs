using Avalonia.Controls;
using Avalonia.Layout;

namespace BarengIn.Desktop;

public static class MessageBox
{
    public static Task Show(Window owner, string message)
    {
        var ok = new Button
        {
            Content = "OK",
            Width = 90,
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "primary" },
        };

        var dialog = new Window
        {
            Title = "BarengIn",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(24),
                Spacing = 20,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    ok,
                },
            },
        };

        ok.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog(owner);
    }

    /// <summary>Asks a yes/no question. Returns true only when the user presses the confirm button.</summary>
    public static async Task<bool> Confirm(Window owner, string message, string confirmText = "Yes", string cancelText = "Cancel")
    {
        bool confirmed = false;
        var cancel = new Button { Content = cancelText, MinWidth = 90, Classes = { "secondary" } };
        var confirm = new Button { Content = confirmText, MinWidth = 90, Classes = { "primary" } };

        var dialog = new Window
        {
            Title = "BarengIn",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(24),
                Spacing = 20,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm },
                    },
                },
            },
        };

        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };
        await dialog.ShowDialog(owner);
        return confirmed;
    }
}
