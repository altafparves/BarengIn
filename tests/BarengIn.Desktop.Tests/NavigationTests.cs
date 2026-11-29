using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class NavigationTests
{
    private static LoginWindow NewLogin()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE");
        BarengIn.Desktop.AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        var login = new LoginWindow();
        login.Show();
        Navigator.Current = login;
        return login;
    }

    private static T LogInAs<T>(int roleIndex) where T : Window
    {
        var login = NewLogin();
        login.Find<ComboBox>("cbRole").SelectedIndex = roleIndex;
        login.Find<TextBox>("tbUsername").Text = "24/536741";
        login.Find<TextBox>("tbPassword").Text = "secret";
        login.Click("btnLogin");
        return Assert.IsType<T>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Login_AsPassenger_OpensHome()
    {
        var home = LogInAs<HomeWindow>(0);
        Assert.Contains("(Passenger)", home.Find<TextBlock>("lblWelcome").Text);
    }

    [AvaloniaFact]
    public void Login_AsDriver_OpensDriverScreen()
    {
        var driver = LogInAs<DriverWindow>(1);
        Assert.Contains("(Driver)", driver.Find<TextBlock>("lblWelcome").Text);
    }

    [AvaloniaFact]
    public void Login_AsAdmin_OpensAdminScreen()
    {
        var admin = LogInAs<AdminWindow>(2);
        Assert.Contains("(Admin)", admin.Find<TextBlock>("lblWelcome").Text);
    }

    [AvaloniaFact]
    public void Login_AsAdmin_WithDeclaredEmail_OpensAdminScreen_AndRejectsUndeclaredStudent()
    {
        // Declared admin email (admin@ugm.ac.id) is allowed
        var login1 = NewLogin();
        login1.Find<ComboBox>("cbRole").SelectedIndex = 2;
        login1.Find<TextBox>("tbUsername").Text = "admin@ugm.ac.id";
        login1.Find<TextBox>("tbPassword").Text = "admin123";
        login1.Click("btnLogin");
        var admin = Assert.IsType<AdminWindow>(Navigator.Current);
        Assert.Contains("BarengIn Campus Admin (Admin)", admin.Find<TextBlock>("lblWelcome").Text);

        // Undeclared regular student trying to log in as Admin is blocked and stays on LoginWindow
        var login2 = NewLogin();
        login2.Find<ComboBox>("cbRole").SelectedIndex = 2;
        login2.Find<TextBox>("tbUsername").Text = "random.student@mail.ugm.ac.id";
        login2.Find<TextBox>("tbPassword").Text = "secret123";
        login2.Click("btnLogin");
        Assert.Same(login2, Navigator.Current);
    }

    [AvaloniaFact]
    public void Login_WithEmptyFields_StaysOnLogin()
    {
        var login = NewLogin();
        login.Click("btnLogin");
        Assert.Same(login, Navigator.Current);
        Assert.True(login.IsVisible);
    }

    [AvaloniaFact]
    public void Login_CreateAccount_OpensRegister_AndBackReturns()
    {
        var login = NewLogin();
        login.Click("btnRegister");
        var register = Assert.IsType<RegisterWindow>(Navigator.Current);
        register.Click("btnBack");
        Assert.IsType<LoginWindow>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Register_WithMismatchedPasswords_StaysOnRegister()
    {
        var login = NewLogin();
        login.Click("btnRegister");
        var register = Assert.IsType<RegisterWindow>(Navigator.Current);
        register.Find<TextBox>("tbName").Text = "Altaf";
        register.Find<TextBox>("tbNim").Text = "24/536741";
        register.Find<TextBox>("tbPassword").Text = "secret1";
        register.Find<TextBox>("tbConfirm").Text = "secret2";
        register.Click("btnRegister");
        Assert.Same(register, Navigator.Current);
    }

    [AvaloniaFact]
    public void Home_Profile_ThenBack_ReturnsToPassengerHome()
    {
        var home = LogInAs<HomeWindow>(0);
        home.Click("btnProfile");
        var profile = Assert.IsType<ProfileWindow>(Navigator.Current);
        profile.Click("btnBack");
        Assert.IsType<HomeWindow>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Driver_Profile_ThenBack_ReturnsToDriverScreen()
    {
        var driver = LogInAs<DriverWindow>(1);
        driver.Click("btnSettings");
        Assert.IsType<SettingsWindow>(Navigator.Current).Click("btnProfile");
        var profile = Assert.IsType<ProfileWindow>(Navigator.Current);
        profile.Click("btnBack");
        Assert.IsType<DriverWindow>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Admin_Profile_ThenBack_ReturnsToAdminScreen()
    {
        var admin = LogInAs<AdminWindow>(2);
        admin.Click("btnSettings");
        Assert.IsType<SettingsWindow>(Navigator.Current).Click("btnProfile");
        var profile = Assert.IsType<ProfileWindow>(Navigator.Current);
        profile.Click("btnBack");
        Assert.IsType<AdminWindow>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Logout_ReturnsToLogin_FromBothHomes()
    {
        var home = LogInAs<HomeWindow>(0);
        home.Click("btnLogout");
        Assert.IsType<LoginWindow>(Navigator.Current);

        var driver = LogInAs<DriverWindow>(1);
        driver.Click("btnSettings");
        Assert.IsType<SettingsWindow>(Navigator.Current).Click("btnLogout");
        Assert.IsType<LoginWindow>(Navigator.Current);

        var admin = LogInAs<AdminWindow>(2);
        admin.Click("btnSettings");
        Assert.IsType<SettingsWindow>(Navigator.Current).Click("btnLogout");
        Assert.IsType<LoginWindow>(Navigator.Current);
    }

    [AvaloniaFact]
    public void Settings_SwitchesBetweenRidingAndDriving_AndTheme()
    {
        var home = LogInAs<HomeWindow>(0);
        home.Click("btnSettings");
        var settings = Assert.IsType<SettingsWindow>(Navigator.Current);
        Assert.True(settings.Find<Avalonia.Controls.Primitives.ToggleButton>("tglRider").IsChecked);

        settings.SwitchTo("Driver");
        Assert.Equal("Driver", AppSession.Role);
        Assert.IsType<BarengIn.Domain.Driver>(AppSession.CurrentUser);
        var driver = Assert.IsType<DriverWindow>(Navigator.Current);

        driver.Click("btnSettings");
        Assert.IsType<SettingsWindow>(Navigator.Current).SwitchTo("Passenger");
        Assert.Equal("Passenger", AppSession.Role);
        Assert.IsType<HomeWindow>(Navigator.Current);

        string dir = Path.Combine(Path.GetTempPath(), "barengin-theme-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("BARENGIN_SETTINGS_DIR", dir);
        try
        {
            BarengIn.Desktop.Logic.ThemeSettings.Apply("Dark");
            Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, Avalonia.Application.Current!.RequestedThemeVariant);
            BarengIn.Desktop.Logic.ThemeSettings.Apply("Light");
            BarengIn.Desktop.Logic.ThemeSettings.Load();
            Assert.Equal("Light", BarengIn.Desktop.Logic.ThemeSettings.Mode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_SETTINGS_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
