using BarengIn.Desktop.Logic;
using BarengIn.Infrastructure.Persistence;

namespace BarengIn.Desktop.Models;

/// <summary>
/// A passenger's view of one ride request after it is sent: who is driving, the car, and where the trip is.
/// Steps follow the request and ride lifecycle: Requested, Accepted, On the way, Completed.
/// </summary>
public sealed class MyTrip
{
    public static readonly string[] StepNames = { "Requested", "Accepted", "On the way", "Completed" };

    public int RequestId { get; init; }
    public int RideId { get; init; }
    public string DriverName { get; init; } = "";
    public string DriverPhone { get; init; } = "";
    public string DriverNim { get; init; } = "";
    public string VehicleModel { get; init; } = "";
    public string VehicleColor { get; init; } = "";
    public string PlateNumber { get; init; } = "";
    public string PickupAddress { get; init; } = "";
    public string Destination { get; init; } = "";
    public string Departs { get; init; } = "";
    public string CostText { get; init; } = "";

    /// <summary>pending, accepted or rejected.</summary>
    public string RequestStatus { get; set; } = "pending";

    /// <summary>scheduled, ongoing, completed or cancelled.</summary>
    public string RideStatus { get; set; } = "scheduled";

    public int? MyRating { get; set; }

    public static MyTrip FromRecord(PassengerTripRecord r) => new()
    {
        RequestId = r.RequestId,
        RideId = r.RideId,
        DriverName = r.DriverName,
        DriverPhone = r.DriverPhone,
        DriverNim = r.DriverNim,
        VehicleModel = r.VehicleModel,
        VehicleColor = r.VehicleColor,
        PlateNumber = r.PlateNumber,
        PickupAddress = r.PickupAddress,
        Destination = r.Destination,
        Departs = RideRepository.FormatDeparture(r.DepartureTime),
        CostText = Display.Fare((int)r.CostPerSeat),
        RequestStatus = r.RequestStatus.ToLowerInvariant(),
        RideStatus = r.RideStatus.ToLowerInvariant(),
        MyRating = r.MyRating,
    };

    public bool IsAccepted => RequestStatus == "accepted";
    public bool IsDeclined => RequestStatus == "rejected";
    public bool IsCancelled => IsAccepted && RideStatus == "cancelled";
    public bool IsCompleted => IsAccepted && RideStatus == "completed";
    public bool IsActive => RequestStatus == "pending" || (IsAccepted && RideStatus is "scheduled" or "ongoing");
    public bool CanRate => IsCompleted && MyRating is null;

    /// <summary>Contact details are only shared once the driver accepts the rider.</summary>
    public bool ShowContact => IsAccepted && !IsCancelled;

    /// <summary>0 Requested, 1 Accepted, 2 On the way, 3 Completed; -1 when declined or cancelled.</summary>
    public int Step
    {
        get
        {
            if (IsDeclined || IsCancelled)
            {
                return -1;
            }

            if (!IsAccepted)
            {
                return 0;
            }

            return RideStatus switch
            {
                "ongoing" => 2,
                "completed" => 3,
                _ => 1,
            };
        }
    }

    public string StatusText => Step switch
    {
        0 => "Waiting for driver",
        1 => "Accepted",
        2 => "On the way",
        3 => "Completed",
        _ => IsCancelled ? "Cancelled" : "Declined",
    };

    public string Headline => Step switch
    {
        0 => $"Waiting for {DriverName} to accept",
        1 => $"{DriverName} accepted your request",
        2 => $"{DriverName} is on the way",
        3 => "You've arrived",
        _ => IsCancelled ? $"{DriverName} cancelled this trip" : $"{DriverName} can't take you this time",
    };

    public string Subline => Step switch
    {
        0 => $"Pickup at {PickupAddress} · departs {Departs}. You'll see the driver's contact once accepted.",
        1 => $"Be ready at {PickupAddress} by {Departs}. Message the driver if plans change.",
        2 => $"Head to {PickupAddress} now. Look for the {VehicleText}.",
        3 => $"Trip to {Destination} finished. Your CO2 saving has been added.",
        _ => "Search again on the left to find another ride.",
    };

    public string VehicleText
    {
        get
        {
            string car = string.Join(" ", new[] { VehicleColor, VehicleModel }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return car == "" ? "driver's car" : car;
        }
    }

    /// <summary>Declined or cancelled: shown with a red pill in Activity.</summary>
    public bool IsStopped => IsDeclined || IsCancelled;

    /// <summary>One line for the Activity list: pickup, departure and driver.</summary>
    public string ActivityLine => $"From {PickupAddress} · {Departs} · {DriverName}";

    /// <summary>Current trips first, then the rest, each newest first.</summary>
    public static List<MyTrip> ForActivity(IEnumerable<MyTrip> newestFirst) =>
        newestFirst.Where(t => t.IsActive).Concat(newestFirst.Where(t => !t.IsActive)).ToList();

    public string RouteText => $"{PickupAddress}  →  {Destination}";

    /// <summary>
    /// The trip to show on the passenger's home screen: the newest active one, otherwise the newest
    /// request if it still needs attention (a rating after completion, or a decline/cancel notice).
    /// </summary>
    public static MyTrip? PickCurrent(IReadOnlyList<MyTrip> newestFirst)
    {
        var active = newestFirst.FirstOrDefault(t => t.IsActive);
        if (active is not null)
        {
            return active;
        }

        var latest = newestFirst.FirstOrDefault();
        if (latest is not null && (latest.CanRate || latest.IsDeclined || latest.IsCancelled))
        {
            return latest;
        }

        return null;
    }
}
