using Avalonia.Controls;
using Avalonia.Interactivity;
using BarengIn.Desktop.Logic;

namespace BarengIn.Desktop.Views;

/// <summary>Lets a rider or driver report the other person on a trip. Admins review it under Reports.</summary>
public partial class ReportWindow : Window
{
    public ReportWindow()
        : this("", "", null)
    {
    }

    public ReportWindow(string reportedNim, string reportedName, int? rideId)
    {
        InitializeComponent();
        ReportedNim = reportedNim;
        ReportedName = reportedName;
        RideId = rideId;
        lblAbout.Text = "About " + (string.IsNullOrWhiteSpace(reportedName) ? "this person" : reportedName);
        cbReason.ItemsSource = ReportLogic.ReasonOptions.Select(r => r.Label).ToList();
        cbReason.SelectedIndex = 0;
    }

    public string ReportedNim { get; }
    public string ReportedName { get; }
    public int? RideId { get; }

    /// <summary>Sends the report. Returns false when it could not be saved.</summary>
    public bool Submit()
    {
        string reason = ReportLogic.ReasonOptions[Math.Max(0, cbReason.SelectedIndex)].Code;
        bool ok;
        try
        {
            ok = ReportLogic.File(ReportedNim, ReportedName, RideId, reason, tbDetails.Text ?? "");
        }
        catch
        {
            ok = false;
        }

        lblResult.IsVisible = true;
        lblResult.Text = ok
            ? "Thanks. Your report was sent to the campus admins."
            : "The report couldn't be sent. Check your connection and try again.";
        btnSubmit.IsEnabled = !ok;
        return ok;
    }

    private void btnSubmit_Click(object? sender, RoutedEventArgs e) => Submit();

    private void btnBack_Click(object? sender, RoutedEventArgs e) => Close();
}
