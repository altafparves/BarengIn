using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Domain;
using BarengIn.Domain.Enums;

namespace BarengIn.Desktop.Views;

public partial class AdminWindow : Window
{
    private int totalSharedRides = 47;
    private double totalCo2Kg = 56.4;
    private readonly ObservableCollection<AdminUserItem> pendingQueue = new();
    private readonly ObservableCollection<AdminUserItem> filteredUsers = new();
    private readonly ObservableCollection<ReportItem> reports = new();
    private string usersFilter = "Pending";
    private AdminUserItem? reviewItem;
    private TabItem? personReturnTab;
    private Bitmap? previewBitmap;

    public AdminWindow()
    {
        InitializeComponent();
        lblWelcome.Text = $"Hi, {AppSession.Name} ({AppSession.Role})";

        AppSession.InitializeAdminStateIfNeeded();
        lvUsers.ItemsSource = filteredUsers;
        lvLeaderboard.ItemsSource = AppSession.Leaderboard;
        lvQueue.ItemsSource = pendingQueue;
        lvReports.ItemsSource = reports;

        ReloadFromDatabaseIfAvailable();
        UpdateKpiCardsAndReportBanner();
        RebuildQueue(null);
        LoadReports();
    }

    /// <summary>The student shown on the KTM review page (the next pending one until the admin taps someone).</summary>
    public AdminUserItem? ReviewItem => reviewItem;

    /// <summary>Which Users list is showing: Pending, Verified or All.</summary>
    public string UsersFilter => usersFilter;

    protected override void OnClosed(EventArgs e)
    {
        imgKtm.Source = null;
        previewBitmap?.Dispose();
        previewBitmap = null;
        base.OnClosed(e);
    }

    private AdminUserItem? SelectedReview => reviewItem;

    /// <summary>Refills the pending queue and the Users list, and picks the student the review page shows next.</summary>
    private void RebuildQueue(AdminUserItem? preferred)
    {
        pendingQueue.Clear();
        foreach (var u in AppSession.AdminUsers.Where(u => u.IsPending))
        {
            pendingQueue.Add(u);
        }

        lblQueueBadge.Text = pendingQueue.Count.ToString();
        lblQueueCount.Text = pendingQueue.Count == 1 ? "1 waiting" : $"{pendingQueue.Count} waiting";
        lblUsersBadge.Text = AppSession.AdminUsers.Count.ToString();
        lblQueueEmpty.IsVisible = pendingQueue.Count == 0;
        RebuildUsers();

        AdminUserItem? next = preferred is not null && pendingQueue.Contains(preferred)
            ? preferred
            : pendingQueue.FirstOrDefault();
        reviewItem = next;
        ShowReview(next);
    }

    private void RebuildUsers()
    {
        filteredUsers.Clear();
        foreach (var u in AppSession.AdminUsers.Where(u => usersFilter switch
                 {
                     "Pending" => u.IsPending,
                     "Verified" => u.IsVerified,
                     _ => true,
                 }))
        {
            filteredUsers.Add(u);
        }

        tglUsersPending.IsChecked = usersFilter == "Pending";
        tglUsersVerified.IsChecked = usersFilter == "Verified";
        tglUsersAll.IsChecked = usersFilter == "All";
        tglUsersPending.Content = $"Pending ({AppSession.AdminUsers.Count(u => u.IsPending)})";
        tglUsersVerified.Content = $"Verified ({AppSession.AdminUsers.Count(u => u.IsVerified)})";
        tglUsersAll.Content = $"All ({AppSession.AdminUsers.Count})";
        lblUsersEmpty.Text = usersFilter switch
        {
            "Pending" => "Nobody is waiting for KTM review.",
            "Verified" => "No verified students yet.",
            _ => "No students yet.",
        };
        lblUsersEmpty.IsVisible = filteredUsers.Count == 0;
    }

    public void ShowUsers(string filter)
    {
        usersFilter = filter;
        RebuildUsers();
    }

    private void tglUsersFilter_Click(object? sender, RoutedEventArgs e)
    {
        string filter = sender == tglUsersVerified ? "Verified" : sender == tglUsersAll ? "All" : "Pending";
        ShowUsers(filter);
    }

    /// <summary>Opens one student's page (KTM, details, actions). Back returns to the tab it came from.</summary>
    public void OpenPerson(AdminUserItem item)
    {
        if (tabMain.SelectedItem is TabItem current && current != tabPerson)
        {
            personReturnTab = current;
        }

        reviewItem = item;
        ShowReview(item);
        tabMain.SelectedItem = tabPerson;
    }

    private void lvQueue_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (lvQueue.SelectedItem is AdminUserItem item)
        {
            lvQueue.SelectedItem = null;
            OpenPerson(item);
        }
    }

    private void lvUsers_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (lvUsers.SelectedItem is AdminUserItem item)
        {
            lvUsers.SelectedItem = null;
            OpenPerson(item);
        }
    }

    private void btnPersonBack_Click(object? sender, RoutedEventArgs e)
    {
        tabMain.SelectedItem = personReturnTab ?? tabKtm;
    }

    private void ShowReview(AdminUserItem? item)
    {
        grdReview.IsVisible = item is not null;
        pnlReviewEmpty.IsVisible = item is null;

        imgKtm.Source = null;
        previewBitmap?.Dispose();
        previewBitmap = null;

        if (item is null)
        {
            return;
        }

        lblPersonTitle.Text = item.IsPending ? "KTM review" : "Student";
        lblReviewInitials.Text = item.Initials;
        lblReviewName.Text = item.FullName;
        lblReviewStatus.Text = item.Status;
        bdrReviewStatus.Classes.Set("pending", item.IsPending);
        bdrReviewStatus.Classes.Set("rejected", item.IsRejected);
        bdrReviewStatus.Classes.Set("suspended", item.IsSuspended);
        lblReviewMeta.Text = $"{item.Nim}  ·  {item.Role}  ·  {item.Faculty}";
        lblCheckName.Text = item.FullName;
        lblCheckNim.Text = item.Nim;
        lblCheckFaculty.Text = item.Faculty;
        lblCheckRole.Text = item.Role;
        lblCardName.Text = item.FullName;
        lblCardNim.Text = item.Nim;
        lblCardFaculty.Text = item.Faculty;
        lblActionHint.Text = $"Verifying marks {item.FullName} as a trusted UGM student.";

        string? path = item.KtmImagePath;
        if (path is not null)
        {
            try
            {
                previewBitmap = new Bitmap(path);
                imgKtm.Source = previewBitmap;
            }
            catch
            {
                previewBitmap = null;
            }
        }

        bool hasPhoto = previewBitmap is not null;
        imgKtm.IsVisible = hasPhoto;
        vbKtmFallback.IsVisible = !hasPhoto;
        lblKtmFile.Text = hasPhoto
            ? item.KtmFileName + " · click the photo or Open full size to zoom"
            : item.KtmFileName + " · original photo is not on this computer, showing the details the student submitted";

        btnVerifySelected.IsVisible = item.IsPending;
        btnRejectSelected.IsVisible = item.IsPending;
        btnSuspendSelected.IsVisible = item.CanSuspend;
    }

    private void OpenKtmViewer(AdminUserItem item)
    {
        var viewer = new KtmViewerWindow($"KTM · {item.FullName} ({item.Nim})", item.KtmImagePath);
        viewer.Show(this);
    }

    private void btnOpenKtm_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedReview is { } item)
        {
            OpenKtmViewer(item);
        }
    }

    private void imgKtm_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (SelectedReview is { } item)
        {
            OpenKtmViewer(item);
        }
    }

    private void btnVerifySelected_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedReview is { } item)
        {
            SetVerification(item, VerificationStatus.Verified, "Verified");
        }
    }

    private void btnRejectSelected_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedReview is { } item)
        {
            SetVerification(item, VerificationStatus.Rejected, "Rejected");
        }
    }

    private void btnSuspendSelected_Click(object? sender, RoutedEventArgs e)
    {
        if (SelectedReview is { } item)
        {
            Suspend(item);
        }
    }

    private Admin CurrentAdmin =>
        AppSession.CurrentUser as Admin
        ?? new Admin(
            string.IsNullOrWhiteSpace(AppSession.Nim) ? "ADMIN/01" : AppSession.Nim,
            string.IsNullOrWhiteSpace(AppSession.Name) ? "Admin" : AppSession.Name,
            "admin@mail.ugm.ac.id",
            "admin-hash",
            "08123456789",
            Guid.Empty,
            "DTETI",
            1);

    private void ReloadFromDatabaseIfAvailable()
    {
        if (!AppDb.IsAvailable)
        {
            AppSession.InitializeAdminStateIfNeeded();
            RecalculateOfflineTotals();
            return;
        }

        try
        {
            var dbUsers = AppDb.Users.GetAllUsersForAdmin();
            if (dbUsers.Count > 0)
            {
                AppSession.AdminUsers.Clear();
                foreach (var u in dbUsers)
                {
                    AppSession.AdminUsers.Add(new AdminUserItem(
                        u.Nim,
                        u.FullName,
                        u.Role,
                        u.Faculty,
                        u.KtmFile,
                        u.VerificationStatus,
                        u.UserId));
                }
            }

            var analytics = AppDb.Rides.GetAdminAnalytics();
            totalSharedRides = analytics.TotalRides + analytics.ApprovedRequests;
            totalCo2Kg = analytics.TotalCo2SavedKg;

            if (analytics.Leaderboard.Count > 0)
            {
                AppSession.Leaderboard.Clear();
                int rank = 1;
                foreach (var item in analytics.Leaderboard)
                {
                    AppSession.Leaderboard.Add(new LeaderboardItem(
                        rank++,
                        item.Name,
                        item.Nim,
                        item.Faculty,
                        item.Role,
                        item.SharedRides,
                        item.Co2SavedKg));
                }
            }
        }
        catch
        {
            // Keep resilient in-memory data if database query fails.
            RecalculateOfflineTotals();
        }
    }

    private void RecalculateOfflineTotals()
    {
        int lbRides = AppSession.Leaderboard.Sum(l => l.SharedRides);
        double lbCo2 = AppSession.Leaderboard.Sum(l => l.Co2SavedKg);
        totalSharedRides = Math.Max(1, lbRides + AppSession.DriverTrips.Count);
        totalCo2Kg = Math.Round(Math.Max(1.2, lbCo2 + AppSession.Co2Saved), 1, MidpointRounding.AwayFromZero);
    }

    private void UpdateKpiCardsAndReportBanner()
    {
        var admin = CurrentAdmin;
        DateTime from = DateTime.Today.AddDays(-30);
        DateTime to = DateTime.Today;

        double dashboardCo2 = admin.ViewEmissionDashboard(from, to, totalCo2Kg);
        int pendingCount = AppSession.AdminUsers.Count(u => u.IsPending);
        int verifiedCount = AppSession.AdminUsers.Count(u => u.IsVerified);
        double trees = Math.Round(dashboardCo2 / 21.0, 1, MidpointRounding.AwayFromZero);

        lblTotalCo2.Text = $"{dashboardCo2:0.0} kg";
        lblTreesEquivalent.Text = $"~{trees:0.0} trees/year equivalent";
        lblTotalRides.Text = $"{totalSharedRides} trips";
        lblPendingKtms.Text = $"{pendingCount} pending";
        lblVerifiedUsers.Text = $"{verifiedCount} verified";

        lblReportSummary.Text = admin.GenerateReport(
            from,
            to,
            totalSharedRides,
            verifiedCount,
            pendingCount,
            dashboardCo2);
    }

    private void SetVerification(AdminUserItem item, VerificationStatus domainStatus, string uiStatus)
    {
        if (!CurrentAdmin.VerifyKtm(item.UserId, domainStatus))
        {
            return;
        }

        if (AppDb.IsAvailable)
        {
            try
            {
                AppDb.Users.UpdateVerificationStatus(item.Nim, uiStatus);
            }
            catch
            {
                // Keep UI update resilient.
            }
        }

        AppDb.UpdateOfflineUserStatus(item.Nim, uiStatus);
        item.Status = uiStatus;
        UpdateKpiCardsAndReportBanner();
        RebuildQueue(null);
        if (reviewItem is null)
        {
            // Queue is empty: keep showing this student with their new status.
            reviewItem = item;
            ShowReview(item);
        }
    }

    private void Suspend(AdminUserItem item)
    {
        if (!CurrentAdmin.SuspendUser(item.UserId, "Policy or KTM violation"))
        {
            return;
        }

        if (AppDb.IsAvailable)
        {
            try
            {
                AppDb.Users.UpdateVerificationStatus(item.Nim, "Suspended");
            }
            catch
            {
                // Keep UI update resilient.
            }
        }

        AppDb.UpdateOfflineUserStatus(item.Nim, "Suspended");
        item.Status = "Suspended";
        UpdateKpiCardsAndReportBanner();
        RebuildQueue(null);
        reviewItem = item;
        ShowReview(item);
    }

    // ---- Reports ----

    private void LoadReports()
    {
        reports.Clear();
        try
        {
            foreach (var r in ReportLogic.LoadAll())
            {
                reports.Add(r);
            }
        }
        catch
        {
            // Reports are optional; keep the rest of the admin screen working.
        }

        UpdateReportsSummary();
    }

    private void UpdateReportsSummary()
    {
        int open = reports.Count(r => r.IsOpen);
        lblReportsBadge.Text = open.ToString();
        bdrReportsBadge.IsVisible = open > 0;
        lblReportsCount.Text = open switch
        {
            0 when reports.Count == 0 => "Nothing reported yet",
            0 => "No open reports",
            1 => "1 open report",
            _ => $"{open} open reports",
        };
        lblReportsEmpty.IsVisible = reports.Count == 0;
    }

    private void SetReportStatus(object? sender, string status)
    {
        if ((sender as Control)?.DataContext is ReportItem item)
        {
            try
            {
                ReportLogic.SetStatus(item, status);
            }
            catch
            {
                return;
            }

            UpdateReportsSummary();
        }
    }

    private void btnReportInvestigate_Click(object? sender, RoutedEventArgs e) => SetReportStatus(sender, "investigating");

    private void btnReportResolve_Click(object? sender, RoutedEventArgs e) => SetReportStatus(sender, "resolved");

    private void btnReportDismiss_Click(object? sender, RoutedEventArgs e) => SetReportStatus(sender, "dismissed");

    private void btnReportOpenUser_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ReportItem report
            && AppSession.AdminUsers.FirstOrDefault(u => u.Nim.Equals(report.ReportedNim, StringComparison.OrdinalIgnoreCase)) is { } user)
        {
            OpenPerson(user);
        }
    }

    private void btnRefreshReports_Click(object? sender, RoutedEventArgs e) => LoadReports();

    private async void btnGenerateReport_Click(object? sender, RoutedEventArgs e)
    {
        UpdateKpiCardsAndReportBanner();
        await MessageBox.Show(this, lblReportSummary.Text ?? "Report generated.");
    }

    private void btnRefresh_Click(object? sender, RoutedEventArgs e)
    {
        var keep = SelectedReview;
        ReloadFromDatabaseIfAvailable();
        UpdateKpiCardsAndReportBanner();
        RebuildQueue(keep);
    }

    private void btnSettings_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Go<SettingsWindow>(this);
    }

}

