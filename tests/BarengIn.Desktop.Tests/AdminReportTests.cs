using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;
using BarengIn.Infrastructure.Persistence;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class AdminReportTests
{
    private const string OfflineDb = "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE";

    private static AdminWindow OfflineAdmin()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.SignIn("ADMIN/01", "Admin");
        var admin = new AdminWindow();
        admin.Show();
        admin.Layout();
        return admin;
    }

    [AvaloniaFact]
    public void Admin_TappingAStudent_OpensTheirPage_AndBackReturns()
    {
        var admin = OfflineAdmin();
        var tabs = admin.Find<TabControl>("tabMain");
        var queue = admin.Find<ListBox>("lvQueue");
        var student = queue.ItemsSource!.Cast<AdminUserItem>().Last();

        queue.SelectedItem = student;
        admin.Layout();

        Assert.Same(admin.Find<TabItem>("tabPerson"), tabs.SelectedItem);
        Assert.Equal(student.FullName, admin.Find<TextBlock>("lblReviewName").Text);
        Assert.Null(queue.SelectedItem);

        admin.Click("btnPersonBack");
        Assert.Same(admin.Find<TabItem>("tabKtm"), tabs.SelectedItem);

        // From the Users tab, Back goes back to Users.
        tabs.SelectedItem = admin.Find<TabItem>("tabUsers");
        admin.ShowUsers("All");
        var users = admin.Find<ListBox>("lvUsers");
        users.SelectedItem = users.ItemsSource!.Cast<AdminUserItem>().First();
        Assert.Same(admin.Find<TabItem>("tabPerson"), tabs.SelectedItem);
        admin.Click("btnPersonBack");
        Assert.Same(admin.Find<TabItem>("tabUsers"), tabs.SelectedItem);
    }

    [AvaloniaFact]
    public void Admin_Users_SplitIntoPendingVerifiedAndAll()
    {
        var admin = OfflineAdmin();
        var list = admin.Find<ListBox>("lvUsers");
        List<AdminUserItem> Shown() => list.ItemsSource!.Cast<AdminUserItem>().ToList();

        Assert.Equal("Pending", admin.UsersFilter);
        Assert.True(admin.Find<ToggleButton>("tglUsersPending").IsChecked);
        Assert.NotEmpty(Shown());
        Assert.All(Shown(), u => Assert.True(u.IsPending));

        admin.ShowUsers("Verified");
        Assert.NotEmpty(Shown());
        Assert.All(Shown(), u => Assert.True(u.IsVerified));
        Assert.False(admin.Find<ToggleButton>("tglUsersPending").IsChecked);

        admin.ShowUsers("All");
        Assert.Equal(AppSession.AdminUsers.Count, Shown().Count);

        // Verifying someone moves them from Pending to Verified.
        admin.ShowUsers("Pending");
        var pending = Shown().First();
        admin.OpenPerson(pending);
        admin.Click("btnVerifySelected");
        Assert.DoesNotContain(pending, Shown());
        admin.ShowUsers("Verified");
        Assert.Contains(pending, Shown());
    }

    [AvaloniaFact]
    public void Report_FiledByRider_ShowsForAdmin_WhoCanResolveIt_Offline()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        ReportLogic.ResetOffline();
        AppSession.Reset();
        AppSession.SignIn("24/111111/TK/11111", "Passenger");
        AppSession.Name = "Rina Rider";

        var form = new ReportWindow("24/222222/TK/22222", "Dimas Driver", 7);
        form.Show();
        form.Find<ComboBox>("cbReason").SelectedIndex = 1;
        form.Find<TextBox>("tbDetails").Text = "Ran two red lights on Jalan Kaliurang.";
        Assert.True(form.Submit());
        Assert.False(form.Find<Button>("btnSubmit").IsEnabled);

        // Can't report yourself.
        Assert.False(ReportLogic.File(AppSession.Nim, "Me", null, "other", ""));

        var admin = OfflineAdmin();
        var reports = admin.Find<ListBox>("lvReports").ItemsSource!.Cast<ReportItem>().ToList();
        var report = Assert.Single(reports);
        Assert.Equal("Rina Rider reported Dimas Driver", report.Title);
        Assert.Equal("Unsafe driving", report.ReasonText);
        Assert.True(report.IsOpen);
        Assert.True(admin.Find<Border>("bdrReportsBadge").IsVisible);
        Assert.Equal("1 open report", admin.Find<TextBlock>("lblReportsCount").Text);

        admin.Find<TabControl>("tabMain").SelectedItem = admin.Find<TabItem>("tabReports");
        admin.Layout();
        admin.FindButton("Resolve").Press();

        Assert.Equal("resolved", report.Status);
        Assert.False(report.IsOpen);
        Assert.False(admin.Find<Border>("bdrReportsBadge").IsVisible);
        Assert.Equal("No open reports", admin.Find<TextBlock>("lblReportsCount").Text);
        ReportLogic.ResetOffline();
    }

    [Fact]
    public void ReportRepository_CreateListAndResolve_Live()
    {
        string cs = Database.NormalizeConnectionString(
            Environment.GetEnvironmentVariable("BARENGIN_TEST_DB")
            ?? $"Host=localhost;Port=5432;Database=barengin;Username={Environment.UserName};Timeout=1");
        try
        {
            using var probe = new Npgsql.NpgsqlConnection(cs);
            probe.Open();
        }
        catch
        {
            Assert.Skip("Local PostgreSQL is not running; skipping live report test.");
            return;
        }

        string? prevEnv = Environment.GetEnvironmentVariable("BARENGIN_DB");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string rider = $"RPR/{suffix}", driver = $"RPD/{suffix}";
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            Assert.True(AppDb.Users.Register("Rani Rider", $"rpr.{suffix}@ugm.ac.id", $"081{suffix}", "pw123", rider, "MIPA", "Passenger"));
            Assert.True(AppDb.Users.Register("Dodi Driver", $"rpd.{suffix}@ugm.ac.id", $"082{suffix}", "pw123", driver, "Engineering (FT)", "Driver"));

            AppSession.Reset();
            AppSession.SignIn(rider, "Passenger");
            Assert.True(ReportLogic.File(driver, "Dodi Driver", null, "no_show", "Waited 20 minutes."));

            var mine = Assert.Single(ReportLogic.LoadAll(), r => r.ReportedNim == driver);
            Assert.Equal("Rani Rider reported Dodi Driver", mine.Title);
            Assert.Equal("open", mine.Status);

            AppSession.Reset();
            AppSession.SignIn("ADMIN/01", "Admin");
            Assert.True(ReportLogic.SetStatus(mine, "investigating"));
            Assert.Equal("investigating", Assert.Single(ReportLogic.LoadAll(), r => r.ReportId == mine.ReportId).Status);
        }
        finally
        {
            AppSession.Reset();
            Environment.SetEnvironmentVariable("BARENGIN_DB", prevEnv);
            AppDb.ResetAvailabilityCache();
        }
    }
}
