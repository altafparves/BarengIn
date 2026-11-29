using System.ComponentModel;
using BarengIn.Desktop.Models;
using BarengIn.Infrastructure.Persistence;

namespace BarengIn.Desktop.Logic;

/// <summary>A report as the admin sees it.</summary>
public sealed class ReportItem : INotifyPropertyChanged
{
    private string status = "open";

    public int ReportId { get; init; }
    public string ReporterName { get; init; } = "";
    public string ReportedName { get; init; } = "";
    public string ReportedNim { get; init; } = "";
    public string Reason { get; init; } = "other";
    public string Description { get; init; } = "";
    public DateTime CreatedAt { get; init; }

    public string Status
    {
        get => status;
        set
        {
            status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
        }
    }

    public bool IsOpen => status is "open" or "investigating";
    public string ReasonText => ReportLogic.ReasonLabel(Reason);
    public string StatusText => char.ToUpperInvariant(status[0]) + status[1..];
    public string Title => $"{ReporterName} reported {ReportedName}";
    public string WhenText => CreatedAt.ToString("ddd d MMM, HH:mm");
    public string Initials => Display.Initials(ReportedName);

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Filing and reviewing reports. Uses the database when reachable, an in-memory list otherwise.</summary>
public static class ReportLogic
{
    public static readonly (string Code, string Label)[] ReasonOptions =
    {
        ("no_show", "Didn't show up"),
        ("reckless_driving", "Unsafe driving"),
        ("harassment", "Harassment or rude behaviour"),
        ("other", "Something else"),
    };

    private static readonly List<ReportItem> Offline = new();

    public static string ReasonLabel(string code) =>
        ReasonOptions.FirstOrDefault(r => r.Code == code).Label ?? "Something else";

    public static void ResetOffline() => Offline.Clear();

    /// <summary>Files a report from the signed-in user. Returns false when it could not be saved.</summary>
    public static bool File(string reportedNim, string reportedName, int? rideId, string reason, string description)
    {
        if (string.IsNullOrWhiteSpace(reportedNim) || reportedNim.Equals(AppSession.Nim, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (AppDb.IsAvailable)
        {
            return AppDb.Reports.Create(AppSession.Nim, reportedNim, rideId is > 0 ? rideId : null, reason, description) > 0;
        }

        Offline.Insert(0, new ReportItem
        {
            ReportId = Offline.Count + 1,
            ReporterName = AppSession.Name,
            ReportedName = reportedName,
            ReportedNim = reportedNim,
            Reason = reason,
            Description = (description ?? "").Trim(),
            CreatedAt = DateTime.Now,
        });
        return true;
    }

    public static List<ReportItem> LoadAll()
    {
        if (!AppDb.IsAvailable)
        {
            return Offline.OrderByDescending(r => r.IsOpen).ToList();
        }

        return AppDb.Reports.GetAll().Select(r => new ReportItem
        {
            ReportId = r.ReportId,
            ReporterName = r.ReporterName,
            ReportedName = r.ReportedName,
            ReportedNim = r.ReportedNim,
            Reason = r.Reason,
            Description = r.Description,
            CreatedAt = r.CreatedAt,
            Status = r.Status,
        }).ToList();
    }

    public static bool SetStatus(ReportItem item, string status)
    {
        if (AppDb.IsAvailable && !AppDb.Reports.SetStatus(item.ReportId, status, AppSession.Nim))
        {
            return false;
        }

        item.Status = status;
        return true;
    }
}
