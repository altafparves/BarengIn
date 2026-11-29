using System.ComponentModel;

namespace BarengIn.Desktop.Models;

public class TripRow : INotifyPropertyChanged
{
    private int seats;
    private string status;

    public TripRow(
        string pickup,
        string faculty,
        string departs,
        int seats,
        string cost,
        Guid? tripId = null,
        int dbRideId = 0,
        string status = "scheduled")
    {
        Pickup = pickup;
        Faculty = faculty;
        Departs = departs;
        this.seats = seats;
        Cost = cost;
        TripId = tripId ?? Guid.NewGuid();
        DbRideId = dbRideId;
        this.status = Normalize(status);
    }

    public Guid TripId { get; }
    public int DbRideId { get; }
    public string Pickup { get; }
    public string Faculty { get; }
    public string Departs { get; }
    public string Cost { get; }

    public int Seats
    {
        get => seats;
        set
        {
            if (seats != value)
            {
                seats = value;
                Raise(nameof(Seats));
            }
        }
    }

    /// <summary>Ride lifecycle: scheduled, ongoing, completed or cancelled (same values as the database).</summary>
    public string Status
    {
        get => status;
        set
        {
            string next = Normalize(value);
            if (status != next)
            {
                status = next;
                Raise(nameof(Status));
                Raise(nameof(StatusText));
                Raise(nameof(CanStart));
                Raise(nameof(CanComplete));
                Raise(nameof(IsOngoing));
                Raise(nameof(IsDone));
                Raise(nameof(IsCancelled));
            }
        }
    }

    public string StatusText => status switch
    {
        "ongoing" => "On the way",
        "completed" => "Completed",
        "cancelled" => "Cancelled",
        _ => "Scheduled",
    };

    public bool CanStart => status == "scheduled";
    public bool CanComplete => status == "ongoing";
    public bool IsOngoing => status == "ongoing";
    public bool IsDone => status is "completed" or "cancelled";
    public bool IsCancelled => status == "cancelled";

    /// <summary>One line for the Activity list.</summary>
    public string ActivityLine => $"To {Faculty} · {Departs} · {Cost}";

    private static string Normalize(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return v is "ongoing" or "completed" or "cancelled" ? v : "scheduled";
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}
