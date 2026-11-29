using BarengIn.Desktop.Models;
using BarengIn.Infrastructure.Persistence;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Logic;

/// <summary>
/// Book-a-ride flow (a rider asks, a nearby driver accepts) and the "drivers nearby" proximity list.
/// Uses the database when it is reachable and in-memory sample data in offline demo mode.
/// </summary>
public static class DemandLogic
{
    /// <summary>Drivers within this distance of the pickup count as "nearby".</summary>
    public const double NearbyRadiusKm = 3.0;

    private static readonly DriverPosition[] SampleDrivers =
    {
        new("Satrio", "24/510001/TK/58001", "Jakal Km 5.5 (Pandega Marta)", -7.7485, 110.3834, "Red Mazda 6", 4.9, true),
        new("Nalen", "24/510002/EK/58002", "Seturan Raya", -7.7702, 110.4096, "Black Toyota Fortuner", 4.85, true),
        new("Raka Wijaya", "24/510003/KU/58003", "Pogung Dalangan", -7.7604, 110.3711, "White Honda Brio", 4.7, false),
        new("Fajar Nugroho", "24/520194/TK/58901", "Karanggayam", -7.7634, 110.3845, "Grey Daihatsu Ayla", 4.6, true),
    };

    /// <summary>Open bookings drivers see while offline.</summary>
    public static List<BookingRecord> OfflineOpenBookings { get; private set; } = new();

    /// <summary>The rider's own booking while offline.</summary>
    public static MyBooking? OfflineMyBooking { get; set; }

    /// <summary>The driver's shared area while offline.</summary>
    public static (string Area, bool IsOnline)? OfflineDriverLocation { get; set; }

    private static int nextOfflineBookingId = 1000;

    public static void ResetOffline()
    {
        DateTime today = DateTime.Today;
        DateTime next(int hour, int minute)
        {
            DateTime t = today.AddHours(hour).AddMinutes(minute);
            return t < DateTime.Now ? t.AddDays(1) : t;
        }

        OfflineOpenBookings = new List<BookingRecord>
        {
            new(901, "Nadia Putri", "24/521140/TK/59310", "Pogung Dalangan", -7.7604, 110.3711, "Engineering (FT)", next(7, 30), 1, 5000m, "searching", null, ""),
            new(902, "Bagas Pratama", "24/522311/PA/59412", "Sendowo", -7.7720, 110.3705, "MIPA", next(8, 0), 1, 0m, "searching", null, ""),
            new(903, "Intan Larasati", "24/530872/KU/25102", "Seturan Raya", -7.7702, 110.4096, "Medicine", next(9, 15), 2, 6000m, "searching", null, ""),
        };
        OfflineMyBooking = null;
        OfflineDriverLocation = null;
    }

    static DemandLogic() => ResetOffline();

    /// <summary>Every driver position we know about (database or sample data).</summary>
    public static List<DriverPosition> DriverPositions()
    {
        if (AppDb.IsAvailable)
        {
            try
            {
                return AppDb.Demand.GetDriverPositions();
            }
            catch
            {
                return new List<DriverPosition>();
            }
        }

        return SampleDrivers.ToList();
    }

    /// <summary>Drivers sorted by straight-line distance from a point, excluding the signed-in user.</summary>
    public static List<NearbyDriverItem> NearbyDrivers(double lat, double lon, IEnumerable<DriverPosition> positions, string? excludeNim = null) =>
        positions
            .Where(p => string.IsNullOrWhiteSpace(excludeNim) || !p.DriverNim.Equals(excludeNim, StringComparison.OrdinalIgnoreCase))
            .Select(p => (p, Rough: GeoMath.RoughArea(p.Lat, p.Lng)))
            .Select(x => new NearbyDriverItem
            {
                Name = x.p.DriverName,
                Nim = x.p.DriverNim,
                Area = x.p.Area,
                Lat = x.Rough.Lat,
                Lon = x.Rough.Lon,
                VehicleText = x.p.VehicleText,
                Rating = x.p.Rating,
                IsLive = x.p.IsLive,
                DistanceKm = GeoMath.DistanceKm(lat, lon, x.Rough.Lat, x.Rough.Lon),
            })
            .OrderBy(d => d.DistanceKm)
            .ToList();

    /// <summary>"3 drivers within 3 km · closest 0.8 km (~3 min)" or a no-drivers message.</summary>
    public static string ProximitySummary(IReadOnlyList<NearbyDriverItem> drivers)
    {
        int within = drivers.Count(d => d.DistanceKm <= NearbyRadiusKm);
        if (drivers.Count == 0)
        {
            return "No drivers are online right now. Book anyway and drivers will see your request.";
        }

        var closest = drivers[0];
        string count = within == 1 ? "1 driver" : $"{within} drivers";
        return $"{count} within {NearbyRadiusKm:0} km · closest {GeoMath.DistanceText(closest.DistanceKm)} ({closest.EtaText})";
    }

    /// <summary>Open bookings for drivers, with distance from the driver's area when known, nearest first.</summary>
    public static List<BookingItem> OpenBookings(string? driverArea, string? excludeNim = null)
    {
        List<BookingRecord> records;
        if (AppDb.IsAvailable)
        {
            records = AppDb.Demand.GetOpenBookings();
        }
        else
        {
            records = OfflineOpenBookings.Where(b => b.Status == "searching").ToList();
        }

        (double Lat, double Lon)? here = string.IsNullOrWhiteSpace(driverArea)
            ? null
            : RouteApiService.ResolveAreaCoordinates(driverArea);

        var items = records
            .Where(b => string.IsNullOrWhiteSpace(excludeNim) || !b.PassengerNim.Equals(excludeNim, StringComparison.OrdinalIgnoreCase))
            .Select(b => (b, Rough: GeoMath.RoughArea(b.PickupLat, b.PickupLng)))
            .Select(x => new BookingItem
            {
                BookingId = x.b.BookingId,
                PassengerName = x.b.PassengerName,
                PassengerNim = x.b.PassengerNim,
                Pickup = x.b.PickupAddress,
                Lat = x.Rough.Lat,
                Lon = x.Rough.Lon,
                Faculty = x.b.Faculty,
                Departure = x.b.Departure,
                Seats = x.b.Seats,
                Fare = x.b.Fare,
                DistanceKm = here is { } h ? GeoMath.DistanceKm(h.Lat, h.Lon, x.Rough.Lat, x.Rough.Lon) : -1,
            });

        return here is null
            ? items.OrderBy(b => b.Departure).ToList()
            : items.OrderBy(b => b.DistanceKm).ThenBy(b => b.Departure).ToList();
    }

    /// <summary>Offline: records a booking the way the database would.</summary>
    public static MyBooking CreateOfflineBooking(string pickup, string faculty, DateTime departure, int seats, decimal fare)
    {
        OfflineMyBooking = new MyBooking
        {
            BookingId = nextOfflineBookingId++,
            Pickup = pickup,
            Faculty = faculty,
            Departure = departure,
            Seats = seats,
            Fare = fare,
        };
        return OfflineMyBooking;
    }

    /// <summary>Offline: the driver takes a sample booking, which disappears from the open list.</summary>
    public static BookingRecord? TakeOfflineBooking(int bookingId)
    {
        var b = OfflineOpenBookings.FirstOrDefault(x => x.BookingId == bookingId && x.Status == "searching");
        if (b is null)
        {
            return null;
        }

        OfflineOpenBookings.Remove(b);
        return b;
    }

    /// <summary>Next occurrence of a time of day: today if it is still ahead, otherwise tomorrow.</summary>
    public static DateTime NextDeparture(TimeSpan time, DateTime? now = null)
    {
        DateTime n = now ?? DateTime.Now;
        DateTime d = n.Date.Add(time);
        return d < n ? d.AddDays(1) : d;
    }
}
