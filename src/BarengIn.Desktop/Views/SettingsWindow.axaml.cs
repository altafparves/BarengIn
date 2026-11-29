using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;

namespace BarengIn.Desktop.Views;

/// <summary>Account, ride/drive switch, light/dark appearance and log out.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        lblInitials.Text = Display.Initials(AppSession.Name);
        lblName.Text = AppSession.Name;
        lblNim.Text = AppSession.Nim + " · " + AppSession.Faculty;
        bdrMode.IsVisible = AppSession.Role != "Admin";
        ShowMode();
        ShowTheme();
    }

    private void ShowMode()
    {
        bool driving = AppSession.Role == "Driver";
        tglRider.IsChecked = !driving;
        tglDriver.IsChecked = driving;
        lblMode.Text = driving
            ? "You're driving: post trips and pick up riders. Switch to Rider to find a ride yourself."
            : "You're riding: find and book rides. Switch to Driver to offer seats in your car.";
    }

    private void ShowTheme()
    {
        tglLight.IsChecked = ThemeSettings.Mode == "Light";
        tglDark.IsChecked = ThemeSettings.Mode == "Dark";
        tglSystem.IsChecked = ThemeSettings.Mode == "System";
    }

    /// <summary>Switches to riding or driving and opens that home screen.</summary>
    public void SwitchTo(string role)
    {
        if (AppSession.SwitchRole(role))
        {
            Navigator.GoHome(this);
            return;
        }

        ShowMode();
    }

    private void tglRider_Click(object? sender, RoutedEventArgs e) => SwitchTo("Passenger");

    private void tglDriver_Click(object? sender, RoutedEventArgs e) => SwitchTo("Driver");

    private void tglTheme_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton t && t.Content is string mode)
        {
            ThemeSettings.Apply(mode);
        }

        ShowTheme();
    }

    private void btnProfile_Click(object? sender, RoutedEventArgs e) => Navigator.Go<ProfileWindow>(this);

    private void btnLogout_Click(object? sender, RoutedEventArgs e) => Navigator.Logout(this);

    private void btnBack_Click(object? sender, RoutedEventArgs e) => Navigator.GoHome(this);
}
