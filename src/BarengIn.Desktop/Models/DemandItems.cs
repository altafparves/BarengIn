using System.ComponentModel;
using System.Globalization;
using BarengIn.Desktop.Logic;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Models;

/// <summary>A driver shown on the rider's map and "Drivers nearby" list.</summary>
public sealed class NearbyDriverItem
{
    public string Name { get; init; } = "";
    public string Nim { get; init; } = "";
    public string Area { get; init; } = "";
    public double Lat { get; init; }
    public double Lon { get; init; }
    public string VehicleText { get; init; } = "";
    public double Rating { get; init; }

    /// <summary>True when the driver shared where they are now; false when we only know where their next trip starts.</summary>
    public bool IsLive { get; init; }

    public double DistanceKm { get; init; }

    public string Initials => Display.Initials(Name);
    public string DistanceText => GeoMath.DistanceText(DistanceKm) + " away";
    public string EtaText => "~" + GeoMath.EtaMinutes(DistanceKm) + " min";
    public string StatusText => IsLive ? "Online now" : "Trip from here";
    public string SubLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(VehicleText))
            {
                parts.Add(VehicleText);
            }

            parts.Add(Area);
            if (Rating > 0)
            {
                parts.Add("★ " + Rating.ToString("0.0", CultureInfo.InvariantCulture));
            }

            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A rider's open booking, as a driver sees it in "Ride bookings".</summary>
public sealed class BookingItem : INotifyPropertyChanged
{
    private bool isTaken;

    public int BookingId { get; init; }
    public string PassengerName { get; init; } = "";
    public string PassengerNim { get; init; } = "";
    public string Pickup { get; init; } = "";
    public double Lat { get; init; }
    public double Lon { get; init; }
    public string Faculty { get; init; } = "";
    public DateTime Departure { get; init; }
    public int Seats { get; init; } = 1;
    public decimal Fare { get; init; }

    /// <summary>Distance from the driver's current area to the pickup, or -1 when the driver has not shared an area.</summary>
    public double DistanceKm { get; set; } = -1;

    public string Initials => Display.Initials(PassengerName);
    public string RouteText => $"{Pickup}  →  {Faculty}";
    public string FareText => Display.Fare((int)Fare);
    public bool IsFree => Fare <= 0;
    public string SeatsText => Seats == 1 ? "1 seat" : $"{Seats} seats";
    public string DepartsText => Infrastructure.Persistence.RideRepository.FormatDeparture(Departure);
    public string DistanceText => DistanceKm < 0 ? "Share your area to see distance" : GeoMath.DistanceText(DistanceKm) + " from you";

    public bool IsTaken
    {
        get => isTaken;
        set
        {
            isTaken = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTaken)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanAccept)));
        }
    }

    public bool CanAccept => !isTaken;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>The rider's own booking while BarengIn looks for a driver.</summary>
public sealed class MyBooking
{
    public int BookingId { get; init; }
    public string Pickup { get; init; } = "";
    public string Faculty { get; init; } = "";
    public DateTime Departure { get; init; }
    public int Seats { get; init; } = 1;
    public decimal Fare { get; init; }
    public string FareText => Display.Fare((int)Fare);
}
