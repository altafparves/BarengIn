using System.Collections.Concurrent;
using BarengIn.Infrastructure.Services;
using Npgsql;

namespace BarengIn.Infrastructure.Persistence;

/// <summary>A rider's "book a ride" request that any nearby driver can accept.</summary>
public sealed record BookingRecord(
    int BookingId,
    string PassengerName,
    string PassengerNim,
    string PickupAddress,
    double PickupLat,
    double PickupLng,
    string Faculty,
    DateTime Departure,
    int Seats,
    decimal Fare,
    string Status,
    int? MatchedRideId,
    string MatchedDriverName);

/// <summary>Where a driver is (their live area, or the start of a trip they posted).</summary>
public sealed record DriverPosition(
    string DriverName,
    string DriverNim,
    string Area,
    double Lat,
    double Lng,
    string VehicleText,
    double Rating,
    bool IsLive);

/// <summary>
/// On-demand bookings (rider asks, nearby drivers accept) and driver positions for the map.
/// Both tables are additive: they are created on first use if missing, so an older database keeps working.
/// </summary>
public sealed class DemandRepository
{
    public const string SchemaSql = @"
        CREATE TABLE IF NOT EXISTS ride_booking (
            booking_id             SERIAL PRIMARY KEY,
            passenger_id           INT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
            pickup_address         VARCHAR(255) NOT NULL,
            pickup_lat             DECIMAL(10,7) NOT NULL CHECK (pickup_lat BETWEEN -90 AND 90),
            pickup_lng             DECIMAL(10,7) NOT NULL CHECK (pickup_lng BETWEEN -180 AND 180),
            destination_faculty_id INT NOT NULL REFERENCES faculty(faculty_id),
            desired_departure      TIMESTAMP NOT NULL,
            seats                  SMALLINT NOT NULL DEFAULT 1 CHECK (seats BETWEEN 1 AND 6),
            offered_fare           DECIMAL(10,2) NOT NULL DEFAULT 0 CHECK (offered_fare >= 0),
            status                 VARCHAR(12) NOT NULL DEFAULT 'searching'
                                   CHECK (status IN ('searching', 'matched', 'cancelled')),
            matched_driver_id      INT REFERENCES users(user_id) ON DELETE SET NULL,
            matched_ride_id        INT REFERENCES ride(ride_id) ON DELETE SET NULL,
            created_at             TIMESTAMP NOT NULL DEFAULT now(),
            responded_at           TIMESTAMP
        );
        CREATE INDEX IF NOT EXISTS idx_ride_booking_status ON ride_booking(status, desired_departure);
        CREATE INDEX IF NOT EXISTS idx_ride_booking_passenger ON ride_booking(passenger_id);

        CREATE TABLE IF NOT EXISTS driver_location (
            driver_id  INT PRIMARY KEY REFERENCES users(user_id) ON DELETE CASCADE,
            area       VARCHAR(255) NOT NULL,
            lat        DECIMAL(10,7) NOT NULL CHECK (lat BETWEEN -90 AND 90),
            lng        DECIMAL(10,7) NOT NULL CHECK (lng BETWEEN -180 AND 180),
            is_online  BOOLEAN NOT NULL DEFAULT TRUE,
            updated_at TIMESTAMP NOT NULL DEFAULT now()
        );";

    private static readonly ConcurrentDictionary<string, bool> SchemaReady = new();

    private readonly Database db;

    public DemandRepository(Database db) => this.db = db;

    private NpgsqlConnection Open()
    {
        var conn = db.Open();
        if (!SchemaReady.ContainsKey(db.ConnectionString))
        {
            using var cmd = new NpgsqlCommand(SchemaSql, conn);
            cmd.ExecuteNonQuery();
            SchemaReady[db.ConnectionString] = true;
        }

        return conn;
    }

    private static int? UserId(NpgsqlConnection conn, NpgsqlTransaction? tx, string nim)
    {
        using var cmd = new NpgsqlCommand("SELECT user_id FROM users WHERE ktm_number = @nim LIMIT 1;", conn, tx);
        cmd.Parameters.AddWithValue("nim", (nim ?? "").Trim());
        return cmd.ExecuteScalar() is int id ? id : null;
    }

    /// <summary>
    /// Rider books a ride: replaces any booking they are still searching on. Returns the booking id, or 0
    /// when the rider or destination is unknown.
    /// </summary>
    public int CreateBooking(string passengerNim, string pickupAddress, string facultyName, DateTime departure, int seats, decimal fare)
    {
        var (lat, lng) = RouteApiService.ResolveAreaCoordinates(pickupAddress);
        (lat, lng) = GeoMath.RoughArea(lat, lng);
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (UserId(conn, tx, passengerNim) is not int uid)
        {
            return 0;
        }

        using (var cancel = new NpgsqlCommand(@"
            UPDATE ride_booking SET status = 'cancelled', responded_at = now()
            WHERE passenger_id = @uid AND status = 'searching';", conn, tx))
        {
            cancel.Parameters.AddWithValue("uid", uid);
            cancel.ExecuteNonQuery();
        }

        using var cmd = new NpgsqlCommand(@"
            INSERT INTO ride_booking (passenger_id, pickup_address, pickup_lat, pickup_lng,
                                      destination_faculty_id, desired_departure, seats, offered_fare)
            SELECT @uid, @pickup, @lat, @lng, f.faculty_id, @dep, @seats, @fare
            FROM faculty f WHERE f.name = @faculty
            LIMIT 1
            RETURNING booking_id;", conn, tx);
        cmd.Parameters.AddWithValue("uid", uid);
        cmd.Parameters.AddWithValue("pickup", pickupAddress.Trim());
        cmd.Parameters.AddWithValue("lat", (decimal)lat);
        cmd.Parameters.AddWithValue("lng", (decimal)lng);
        cmd.Parameters.AddWithValue("dep", departure);
        cmd.Parameters.AddWithValue("seats", (short)Math.Clamp(seats, 1, 6));
        cmd.Parameters.AddWithValue("fare", Math.Max(0m, fare));
        cmd.Parameters.AddWithValue("faculty", facultyName);
        int id = cmd.ExecuteScalar() is int b ? b : 0;
        if (id == 0)
        {
            return 0;
        }

        tx.Commit();
        return id;
    }

    private const string SelectBookingSql = @"
        SELECT b.booking_id, p.full_name, p.ktm_number, b.pickup_address,
               b.pickup_lat::float8, b.pickup_lng::float8, f.name, b.desired_departure,
               b.seats, b.offered_fare, b.status, b.matched_ride_id, COALESCE(d.full_name, '')
        FROM ride_booking b
        JOIN users p   ON p.user_id = b.passenger_id
        JOIN faculty f ON f.faculty_id = b.destination_faculty_id
        LEFT JOIN users d ON d.user_id = b.matched_driver_id";

    private static BookingRecord ReadBooking(NpgsqlDataReader r) => new(
        r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.GetDouble(4), r.GetDouble(5), r.GetString(6), r.GetDateTime(7),
        r.GetInt16(8), r.GetDecimal(9), r.GetString(10),
        r.IsDBNull(11) ? null : r.GetInt32(11), r.GetString(12));

    /// <summary>The rider's newest booking that is still searching for a driver, if any.</summary>
    public BookingRecord? GetActiveBooking(string passengerNim)
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand(SelectBookingSql + @"
            WHERE p.ktm_number = @nim AND b.status = 'searching'
            ORDER BY b.created_at DESC, b.booking_id DESC
            LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("nim", passengerNim.Trim());
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadBooking(r) : null;
    }

    public BookingRecord? GetBooking(int bookingId)
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand(SelectBookingSql + " WHERE b.booking_id = @id;", conn);
        cmd.Parameters.AddWithValue("id", bookingId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadBooking(r) : null;
    }

    /// <summary>Rider cancels their own booking while it is still searching.</summary>
    public bool CancelBooking(int bookingId, string passengerNim)
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand(@"
            UPDATE ride_booking b SET status = 'cancelled', responded_at = now()
            FROM users p
            WHERE b.booking_id = @id AND b.status = 'searching'
              AND p.user_id = b.passenger_id AND p.ktm_number = @nim;", conn);
        cmd.Parameters.AddWithValue("id", bookingId);
        cmd.Parameters.AddWithValue("nim", passengerNim.Trim());
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Bookings still waiting for a driver whose departure is not more than an hour in the past,
    /// soonest first. This is the demand drivers see.
    /// </summary>
    public List<BookingRecord> GetOpenBookings(DateTime? now = null)
    {
        var list = new List<BookingRecord>();
        using var conn = Open();
        using var cmd = new NpgsqlCommand(SelectBookingSql + @"
            WHERE b.status = 'searching' AND b.desired_departure >= @since
            ORDER BY b.desired_departure, b.booking_id;", conn);
        cmd.Parameters.AddWithValue("since", (now ?? DateTime.Now).AddHours(-1));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadBooking(r));
        }

        return list;
    }

    /// <summary>
    /// A driver accepts a booking. In one transaction this creates the driver's trip from the rider's pickup
    /// to their destination, adds the rider to it as an accepted request (so the usual My trip flow takes
    /// over: Accepted, On the way, Completed) and marks the booking matched.
    /// Returns the new ride id, 0 if someone else got there first or the driver is the rider, or
    /// <see cref="TooManySeats"/> when the booking needs more seats than the driver's car has.
    /// </summary>
    public const int TooManySeats = -2;

    public int AcceptBooking(int bookingId, string driverNim)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (UserId(conn, tx, driverNim) is not int driverId)
        {
            return 0;
        }

        int passengerId, facultyId, seats;
        string pickup;
        decimal lat, lng, fare;
        DateTime departure;
        using (var lockCmd = new NpgsqlCommand(@"
            SELECT passenger_id, pickup_address, pickup_lat, pickup_lng, destination_faculty_id,
                   desired_departure, seats, offered_fare
            FROM ride_booking
            WHERE booking_id = @id AND status = 'searching'
            FOR UPDATE;", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("id", bookingId);
            using var r = lockCmd.ExecuteReader();
            if (!r.Read())
            {
                return 0;
            }

            passengerId = r.GetInt32(0);
            pickup = r.GetString(1);
            lat = r.GetDecimal(2);
            lng = r.GetDecimal(3);
            facultyId = r.GetInt32(4);
            departure = r.GetDateTime(5);
            seats = r.GetInt16(6);
            fare = r.GetDecimal(7);
        }

        if (passengerId == driverId)
        {
            return 0;
        }

        using (var drvCmd = new NpgsqlCommand(@"
            INSERT INTO driver (user_id, license_number)
            VALUES (@uid, @lic)
            ON CONFLICT (user_id) DO NOTHING;", conn, tx))
        {
            drvCmd.Parameters.AddWithValue("uid", driverId);
            drvCmd.Parameters.AddWithValue("lic", $"AB-{driverId}-UGM");
            drvCmd.ExecuteNonQuery();
        }

        int vehicleId = RideRepository.EnsureDriverVehicle(conn, tx, driverId);
        int capacity;
        using (var capCmd = new NpgsqlCommand("SELECT seat_capacity FROM vehicle WHERE vehicle_id = @v;", conn, tx))
        {
            capCmd.Parameters.AddWithValue("v", vehicleId);
            capacity = capCmd.ExecuteScalar() is short c ? c : 4;
        }

        if (seats > capacity)
        {
            return TooManySeats;
        }

        int rideId;
        using (var rideCmd = new NpgsqlCommand(@"
            INSERT INTO ride (driver_id, vehicle_id, destination_faculty_id, origin_address,
                              origin_lat, origin_lng, departure_time, available_seats, cost_per_seat, status)
            VALUES (@uid, @vid, @fid, @origin, @lat, @lng, @dep, @left, @fare, 'scheduled')
            RETURNING ride_id;", conn, tx))
        {
            rideCmd.Parameters.AddWithValue("uid", driverId);
            rideCmd.Parameters.AddWithValue("vid", vehicleId);
            rideCmd.Parameters.AddWithValue("fid", facultyId);
            rideCmd.Parameters.AddWithValue("origin", pickup);
            rideCmd.Parameters.AddWithValue("lat", lat);
            rideCmd.Parameters.AddWithValue("lng", lng);
            rideCmd.Parameters.AddWithValue("dep", departure);
            rideCmd.Parameters.AddWithValue("left", (short)Math.Max(0, capacity - seats));
            rideCmd.Parameters.AddWithValue("fare", fare);
            rideId = (int)rideCmd.ExecuteScalar()!;
        }

        using (var paxCmd = new NpgsqlCommand(@"
            INSERT INTO passenger (user_id, home_address, default_pickup_lat, default_pickup_lng)
            VALUES (@uid, @pickup, @lat, @lng)
            ON CONFLICT (user_id) DO NOTHING;", conn, tx))
        {
            paxCmd.Parameters.AddWithValue("uid", passengerId);
            paxCmd.Parameters.AddWithValue("pickup", pickup);
            paxCmd.Parameters.AddWithValue("lat", lat);
            paxCmd.Parameters.AddWithValue("lng", lng);
            paxCmd.ExecuteNonQuery();
        }

        using (var reqCmd = new NpgsqlCommand(@"
            INSERT INTO ride_request (ride_id, passenger_id, pickup_address, pickup_lat, pickup_lng, status, responded_at)
            VALUES (@ride, @uid, @pickup, @lat, @lng, 'accepted', now());", conn, tx))
        {
            reqCmd.Parameters.AddWithValue("ride", rideId);
            reqCmd.Parameters.AddWithValue("uid", passengerId);
            reqCmd.Parameters.AddWithValue("pickup", pickup);
            reqCmd.Parameters.AddWithValue("lat", lat);
            reqCmd.Parameters.AddWithValue("lng", lng);
            reqCmd.ExecuteNonQuery();
        }

        using (var matchCmd = new NpgsqlCommand(@"
            UPDATE ride_booking
            SET status = 'matched', matched_driver_id = @drv, matched_ride_id = @ride, responded_at = now()
            WHERE booking_id = @id AND status = 'searching';", conn, tx))
        {
            matchCmd.Parameters.AddWithValue("drv", driverId);
            matchCmd.Parameters.AddWithValue("ride", rideId);
            matchCmd.Parameters.AddWithValue("id", bookingId);
            if (matchCmd.ExecuteNonQuery() != 1)
            {
                return 0;
            }
        }

        tx.Commit();
        return rideId;
    }

    /// <summary>Driver shares where they are now and whether they take bookings. Returns false for an unknown driver.</summary>
    public bool SetDriverLocation(string driverNim, string area, bool isOnline = true)
    {
        var (lat, lng) = RouteApiService.ResolveAreaCoordinates(area);
        (lat, lng) = GeoMath.RoughArea(lat, lng);
        using var conn = Open();
        if (UserId(conn, null, driverNim) is not int uid)
        {
            return false;
        }

        using var cmd = new NpgsqlCommand(@"
            INSERT INTO driver_location (driver_id, area, lat, lng, is_online, updated_at)
            VALUES (@uid, @area, @lat, @lng, @online, now())
            ON CONFLICT (driver_id) DO UPDATE SET
                area = EXCLUDED.area, lat = EXCLUDED.lat, lng = EXCLUDED.lng,
                is_online = EXCLUDED.is_online, updated_at = now();", conn);
        cmd.Parameters.AddWithValue("uid", uid);
        cmd.Parameters.AddWithValue("area", area.Trim());
        cmd.Parameters.AddWithValue("lat", (decimal)lat);
        cmd.Parameters.AddWithValue("lng", (decimal)lng);
        cmd.Parameters.AddWithValue("online", isOnline);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>The driver's last shared area and online flag, or null if they never shared one.</summary>
    public (string Area, bool IsOnline)? GetDriverLocation(string driverNim)
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT dl.area, dl.is_online FROM driver_location dl
            JOIN users u ON u.user_id = dl.driver_id
            WHERE u.ktm_number = @nim;", conn);
        cmd.Parameters.AddWithValue("nim", driverNim.Trim());
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetBoolean(1)) : null;
    }

    /// <summary>
    /// Drivers to show on the rider's map: drivers online in the last 24 hours at their shared area,
    /// plus drivers with an upcoming or ongoing trip at that trip's starting point.
    /// </summary>
    public List<DriverPosition> GetDriverPositions(DateTime? now = null)
    {
        var list = new List<DriverPosition>();
        using var conn = Open();
        using var cmd = new NpgsqlCommand(@"
            WITH live AS (
                SELECT dl.driver_id, dl.area, dl.lat::float8 AS lat, dl.lng::float8 AS lng, TRUE AS is_live
                FROM driver_location dl
                WHERE dl.is_online AND dl.updated_at > now() - interval '24 hours'
            ),
            planned AS (
                SELECT DISTINCT ON (r.driver_id) r.driver_id, r.origin_address AS area,
                       r.origin_lat::float8 AS lat, r.origin_lng::float8 AS lng, FALSE AS is_live
                FROM ride r
                WHERE r.status IN ('scheduled', 'ongoing')
                  AND r.departure_time >= @since
                  AND r.origin_lat IS NOT NULL AND r.origin_lng IS NOT NULL
                  AND r.driver_id NOT IN (SELECT driver_id FROM live)
                ORDER BY r.driver_id, r.departure_time
            ),
            pos AS (SELECT * FROM live UNION ALL SELECT * FROM planned)
            SELECT u.full_name, u.ktm_number, pos.area, pos.lat, pos.lng,
                   COALESCE((SELECT TRIM(COALESCE(v.color, '') || ' ' || COALESCE(v.model, ''))
                             FROM vehicle v
                             WHERE v.driver_id = u.user_id AND v.plate_number NOT LIKE 'AB-%-XY'
                             ORDER BY v.vehicle_id DESC LIMIT 1), ''),
                   COALESCE(d.rating_avg, 0)::float8,
                   pos.is_live
            FROM pos
            JOIN users u ON u.user_id = pos.driver_id
            LEFT JOIN driver d ON d.user_id = u.user_id
            WHERE u.role <> 'admin'
            ORDER BY u.full_name;", conn);
        cmd.Parameters.AddWithValue("since", (now ?? DateTime.Now).AddHours(-2));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new DriverPosition(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetDouble(4),
                r.GetString(5), r.GetDouble(6), r.GetBoolean(7)));
        }

        return list;
    }
}
