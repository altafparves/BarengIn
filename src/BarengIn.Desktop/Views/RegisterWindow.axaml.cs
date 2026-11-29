using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;

namespace BarengIn.Desktop.Views;

public partial class RegisterWindow : Window
{
    private string ktmFile = "";
    private string? ktmLocalPath;

    public RegisterWindow()
    {
        InitializeComponent();
        cbFaculty.ItemsSource = Faculties.All;
        cbFaculty.SelectedIndex = 0;
    }

    private async void btnKtm_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose your KTM photo",
            AllowMultiple = false,
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
        });

        if (files.Count > 0)
        {
            ktmFile = files[0].Name;
            ktmLocalPath = files[0].TryGetLocalPath();
            lblKtm.Text = ktmFile;
        }
    }

    private async void btnRegister_Click(object? sender, RoutedEventArgs e)
    {
        string name = (tbName.Text ?? "").Trim();
        string nim = (tbNim.Text ?? "").Trim();
        string email = (tbEmail.Text ?? "").Trim();
        string phone = (tbPhone.Text ?? "").Trim();

        string? error = string.IsNullOrEmpty(email) && string.IsNullOrEmpty(phone)
            ? Validation.Register(tbName.Text ?? "", tbNim.Text ?? "", tbPassword.Text ?? "", tbConfirm.Text ?? "", ktmFile)
            : Validation.Register(tbName.Text ?? "", tbNim.Text ?? "", tbPassword.Text ?? "", tbConfirm.Text ?? "", ktmFile, email, phone);
        if (error != null)
        {
            await MessageBox.Show(this, error);
            return;
        }

        string effectiveEmail = string.IsNullOrEmpty(email) ? nim + "@mail.ugm.ac.id" : email;
        string effectivePhone = string.IsNullOrEmpty(phone) ? "0812" + Math.Abs(nim.GetHashCode() % 100000000).ToString("D8") : phone;
        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        // Every student account can ride and drive; the stored role is only the default view.
        string role = "passenger";

        try
        {
            bool ok = AppDb.RegisterOrFallback(
                name,
                effectiveEmail,
                effectivePhone,
                tbPassword.Text!,
                nim,
                faculty,
                role,
                ktmFile);
            if (!ok)
            {
                await MessageBox.Show(this, "Registration failed.");
                return;
            }
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation)
        {
            await MessageBox.Show(this, "An account with this NIM, email or phone number already exists. Log in instead, or use different details.");
            return;
        }
        catch (Exception ex)
        {
            await MessageBox.Show(this, "Database error: " + ex.Message);
            return;
        }

        // Keep a copy of the KTM photo so the admin can open it during verification.
        KtmStore.Save(nim, ktmLocalPath);

        AppSession.Reset();
        AppSession.Name = name;
        AppSession.Faculty = faculty;
        AppSession.VerificationStatus = "Pending";

        await MessageBox.Show(this, "Account created. You can log in now. You can request rides once an admin has verified your KTM.");
        Navigator.Go<LoginWindow>(this);
    }

    private void btnBack_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Go<LoginWindow>(this);
    }
}
