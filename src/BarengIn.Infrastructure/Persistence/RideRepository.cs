using Npgsql;

namespace BarengIn.Infrastructure.Persistence;

public sealed class RideRepository
{
    private readonly Database db;

    public RideRepository(Database db) => this.db = db;

    /// <summary>"07:30" for today; "Sun 07:30" for any other day, so a trip for tomorrow morning is not mistaken for today.</summary>
    public static string FormatDeparture(DateTime departure, DateTime? today = null) =>
        departure.Date == (today ?? DateTime.Today)
            ? departure.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : departure.ToString("ddd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static string PlaceholderPlate(int userId) => $"AB-{userId}-XY";

    /// <summary>The driver's own (non-placeholder) vehicle, newest first.</summary>
    private static string SelectDriverVehicleSql(string columns) => $@"
        SELECT {columns}
        FROM vehicle
        WHERE driver_id = @uid
          AND plate_number NOT LIKE 'AB-%-XY'
        ORDER BY vehicle_id DESC
        LIMIT 1;";

    /// <summary>"ab1234xy" or "ab  1234 xy" become "AB 1234 XY". Returns null if it does not look like a plate.</summary>
    public static string? NormalizePlate(string? raw)
    {
        string compact = System.Text.RegularExpressions.Regex.Replace((raw ?? "").ToUpperInvariant(), @"[^A-Z0-9]", "");
        var m = System.Text.RegularExpressions.Regex.Match(compact, @"^([A-Z]{1,2})(\d{1,4})([A-Z]{0,3})$");
        if (!m.Success)
        {
            return null;
        }

        return string.Join(" ", new[] { m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value }.Where(p => p.Length > 0));
    }

    /// <summary>The vehicle a driver saved, or null when they have not added one yet.</summary>
    public (string Model, string Color, string Plate, int Seats)? GetDriverVehicle(string driverNim)
    {
        using var conn = db.Open();
        using var idCmd = new NpgsqlCommand("SELECT user_id FROM users WHERE ktm_number = @nim LIMIT 1;", conn);
        idCmd.Parameters.AddWithValue("nim", driverNim.Trim());
        if (idCmd.ExecuteScalar() is not int userId)
        {
            return null;
        }

        using var cmd = new NpgsqlCommand(SelectDriverVehicleSql("COALESCE(model, ''), COALESCE(color, ''), plate_number, seat_capacity"), conn);
        cmd.Parameters.AddWithValue("uid", userId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt16(3)) : null;
    }

    /// <summary>
    /// Saves the driver's vehicle: updates their existing one or adds it. Returns "ok", "plate_taken"
    /// (another driver already registered that plate), "invalid" or "not_found".
    /// </summary>
    public string SaveDriverVehicle(string driverNim, string model, string color, string plate, int seats)
    {
        string? normalizedPlate = NormalizePlate(plate);
        model = (model ?? "").Trim();
        color = (color ?? "").Trim();
        if (normalizedPlate is null || model.Length == 0 || model.Length > 50 || color.Length > 30 || seats is < 1 or > 6)
        {
            return "invalid";
        }

        using var conn = db.Open();
        using var tx = conn.BeginTransaction();
        using var idCmd = new NpgsqlCommand("SELECT user_id FROM users WHERE ktm_number = @nim LIMIT 1;", conn, tx);
        idCmd.Parameters.AddWithValue("nim", driverNim.Trim());
        if (idCmd.ExecuteScalar() is not int userId)
        {
            return "not_found";
        }

        using (var drvCmd = new NpgsqlCommand(@"
            INSERT INTO driver (user_id, license_number)
            VALUES (@uid, @lic)
            ON CONFLICT (user_id) DO NOTHING;", conn, tx))
        {
            drvCmd.Parameters.AddWithValue("uid", userId);
            drvCmd.Parameters.AddWithValue("lic", $"AB-{userId}-UGM");
            drvCmd.ExecuteNonQuery();
        }

        using (var takenCmd = new NpgsqlCommand(
            "SELECT 1 FROM vehicle WHERE plate_number = @plate AND driver_id <> @uid LIMIT 1;", conn, tx))
        {
            takenCmd.Parameters.AddWithValue("plate", normalizedPlate);
            takenCmd.Parameters.AddWithValue("uid", userId);
            if (takenCmd.ExecuteScalar() is not null)
            {
                return "plate_taken";
            }
        }

        int? existingId;
        using (var ownCmd = new NpgsqlCommand(SelectDriverVehicleSql("vehicle_id"), conn, tx))
        {
            ownCmd.Parameters.AddWithValue("uid", userId);
            existingId = ownCmd.ExecuteScalar() as int?;
        }

        using (var saveCmd = existingId is int id
            ? new NpgsqlCommand(@"
                UPDATE vehicle SET plate_number = @plate, model = @model, color = @color, seat_capacity = @seats
                WHERE vehicle_id = @id;", conn, tx)
            : new NpgsqlCommand(@"
                INSERT INTO vehicle (driver_id, plate_number, model, color, seat_capacity)
                VALUES (@uid, @plate, @model, @color, @seats);", conn, tx))
        {
            if (existingId is int vid)
            {
                saveCmd.Parameters.AddWithValue("id", vid);
            }

            saveCmd.Parameters.AddWithValue("uid", userId);
            saveCmd.Parameters.AddWithValue("plate", normalizedPlate);
            saveCmd.Parameters.AddWithValue("model", model);
            saveCmd.Parameters.AddWithValue("color", color);
            saveCmd.Parameters.AddWithValue("seats", (short)seats);
            saveCmd.ExecuteNonQuery();
        }

        // Trips that have not left yet switch to the new vehicle, so riders see the right car.
        using (var rideCmd = new NpgsqlCommand(@"
            UPDATE ride SET vehicle_id = (" + SelectDriverVehicleSql("vehicle_id").Trim().TrimEnd(';') + @")
            WHERE driver_id = @uid AND status = 'scheduled'::ride_status_type;", conn, tx))
        {
            rideCmd.Parameters.AddWithValue("uid", userId);
            rideCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return "ok";
    }

    /// <summary>Trips that left more than a few minutes ago are no longer open to new riders.</summary>
    public static DateTime DepartureCutoff(DateTime? now) =>
        DateTime.SpecifyKind((now ?? DateTime.Now).AddMinutes(-10), DateTimeKind.Unspecified);

    public static string MapRequestStatus(string? status)
    {
        string normalized = status?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized == "approved" ? "accepted" : normalized;
    }

    public void EnsureSeedData(IEnumerable<string> faculties)
    {
        using var conn = db.Open();
        foreach (string f in faculties)
        {
            var (lat, lon) = Services.RouteApiService.GetFacultyCoordinates(f);
            using var cmd = new NpgsqlCommand(@"
                INSERT INTO faculty (name, short_name, latitude, longitude)
                VALUES (@name, @short, @lat, @lon)
                ON CONFLICT (name) DO UPDATE SET
                    latitude = EXCLUDED.latitude,
                    longitude = EXCLUDED.longitude;", conn);
            cmd.Parameters.AddWithValue("name", f);
            cmd.Parameters.AddWithValue("short", f.Length > 20 ? f[..20] : f);
            cmd.Parameters.AddWithValue("lat", (decimal)lat);
            cmd.Parameters.AddWithValue("lon", (decimal)lon);
            cmd.ExecuteNonQuery();
        }
    }

    public int InsertRide(
        string driverNim,
        string originAddress,
        string facultyName,
        DateTime departureTime,
        int seats,
        decimal costPerSeat)
    {
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();

        using var userCmd = new NpgsqlCommand(
            "SELECT user_id FROM users WHERE ktm_number = @nim LIMIT 1;", conn, tx);
        userCmd.Parameters.AddWithValue("nim", driverNim);
        if (userCmd.ExecuteScalar() is not int userId)
        {
            return 0;
        }

        using (var drvCmd = new NpgsqlCommand(@"
            INSERT INTO driver (user_id, license_number)
            VALUES (@uid, @lic)
            ON CONFLICT (user_id) DO NOTHING;", conn, tx))
        {
            drvCmd.Parameters.AddWithValue("uid", userId);
            drvCmd.Parameters.AddWithValue("lic", $"AB-{userId}-UGM");
            drvCmd.ExecuteNonQuery();
        }

        int vehicleId = EnsureDriverVehicle(conn, tx, userId);

        (double originLat, double originLng) = Services.RouteApiService.TryGetKnownAreaCoordinates(originAddress, out var originCoords)
            ? originCoords
            : (-7.7523, 110.3812);

        using var rideCmd = new NpgsqlCommand(@"
            INSERT INTO ride (driver_id, vehicle_id, destination_faculty_id, origin_address,
                              origin_lat, origin_lng, departure_time, available_seats, cost_per_seat, status)
            VALUES (
                @uid,
                @vid,
                (SELECT faculty_id FROM faculty WHERE name = @faculty LIMIT 1),
                @origin, @lat, @lng, @departure, @seats, @cost, 'scheduled'
            )
            RETURNING ride_id;", conn, tx);

        rideCmd.Parameters.AddWithValue("uid", userId);
        rideCmd.Parameters.AddWithValue("vid", vehicleId);
        rideCmd.Parameters.AddWithValue("faculty", facultyName);
        rideCmd.Parameters.AddWithValue("origin", originAddress);
        rideCmd.Parameters.AddWithValue("lat", originLat);
        rideCmd.Parameters.AddWithValue("lng", originLng);
        rideCmd.Parameters.AddWithValue("departure", departureTime);
        rideCmd.Parameters.AddWithValue("seats", (short)seats);
        rideCmd.Parameters.AddWithValue("cost", costPerSeat);

        int rideId = rideCmd.ExecuteScalar() is int id ? id : 0;
        tx.Commit();
        return rideId;
    }

    /// <summary>
    /// The vehicle a new ride uses: the one the driver saved on the My vehicle tab, or a placeholder
    /// only if none exists. Expects the driver row to exist already.
    /// </summary>
    internal static int EnsureDriverVehicle(NpgsqlConnection conn, NpgsqlTransaction tx, int userId)
    {
        using (var ownCmd = new NpgsqlCommand(SelectDriverVehicleSql("vehicle_id"), conn, tx))
        {
            ownCmd.Parameters.AddWithValue("uid", userId);
            if (ownCmd.ExecuteScalar() is int own)
            {
                return own;
            }
        }

        using var vehCmd = new NpgsqlCommand(@"
            INSERT INTO vehicle (driver_id, plate_number, model, color, seat_capacity)
            VALUES (@uid, @plate, 'Mazda 6', 'Red', 4)
            ON CONFLICT (plate_number) DO UPDATE SET model = EXCLUDED.model
            RETURNING vehicle_id;", conn, tx);
        vehCmd.Parameters.AddWithValue("uid", userId);
        vehCmd.Parameters.AddWithValue("plate", PlaceholderPlate(userId));
        return (int)vehCmd.ExecuteScalar()!;
    }

    public List<(int RideId, string DriverName, string Origin, string Faculty, string Departs, int Seats, decimal Cost, string DriverNim, string DriverHobbies, string DriverBio)> FindRidesWithOriginAndProfile(
        string facultyName,
        string? pickupQuery = null,
        string? excludeDriverNim = null,
        DateTime? now = null)
    {
        var list = new List<(int, string, string, string, string, int, decimal, string, string, string)>();
        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT r.ride_id,
                   u.full_name,
                   r.origin_address,
                   f.name,
                   r.departure_time,
                   r.available_seats,
                   r.cost_per_seat,
                   u.ktm_number,
                   COALESCE(u.hobbies, ''),
                   COALESCE(u.bio, '')
            FROM ride r
            JOIN users u ON u.user_id = r.driver_id
            JOIN faculty f ON f.faculty_id = r.destination_faculty_id
            WHERE f.name = @faculty AND r.status = 'scheduled' AND r.available_seats > 0
              AND r.departure_time >= @since
              AND u.ktm_number <> @self
            ORDER BY r.departure_time;", conn);
        cmd.Parameters.AddWithValue("faculty", facultyName);
        // A trip whose departure time has passed is gone, even if the driver never pressed Start.
        cmd.Parameters.AddWithValue("since", DepartureCutoff(now));
        cmd.Parameters.AddWithValue("self", (excludeDriverNim ?? "").Trim());

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int rideId = reader.GetInt32(0);
            string driverName = reader.GetString(1);
            string origin = reader.GetString(2);
            string fac = reader.GetString(3);
            DateTime dep = reader.GetDateTime(4);
            int seats = reader.GetInt16(5);
            decimal cost = reader.GetDecimal(6);
            string driverNim = reader.GetString(7);
            string driverHobbies = reader.GetString(8);
            string driverBio = reader.GetString(9);
            list.Add((rideId, driverName, origin, fac, FormatDeparture(dep), seats, cost, driverNim, driverHobbies, driverBio));
        }

        if (!string.IsNullOrWhiteSpace(pickupQuery))
        {
            string trimmed = pickupQuery.Trim();
            var matching = list
                .Where(r => r.Item3.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                         || trimmed.Contains(r.Item3, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matching.Count > 0)
            {
                return matching;
            }
        }

        return list;
    }

    public List<(int RideId, string DriverName, string Origin, string Faculty, string Departs, int Seats, decimal Cost)> FindRidesWithOrigin(
        string facultyName,
        string? pickupQuery = null) =>
        FindRidesWithOriginAndProfile(facultyName, pickupQuery)
            .Select(r => (r.RideId, r.DriverName, r.Origin, r.Faculty, r.Departs, r.Seats, r.Cost))
            .ToList();

    public List<(int RideId, string DriverName, string Faculty, string Departs, int Seats, decimal Cost)> FindRides(string facultyName) =>
        FindRidesWithOrigin(facultyName)
            .Select(r => (r.RideId, r.DriverName, r.Faculty, r.Departs, r.Seats, r.Cost))
            .ToList();

    public double GetApprovedPassengerCo2Saved(string passengerNim, DateTime? now = null)
    {
        if (string.IsNullOrWhiteSpace(passengerNim))
        {
            return 0.0;
        }

        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT COUNT(*)
            FROM ride_request rr
            JOIN users u ON u.user_id = rr.passenger_id
            JOIN ride r  ON r.ride_id = rr.ride_id
            WHERE u.ktm_number = @nim
              AND rr.status = 'accepted'::request_status_type
              AND r.status <> 'cancelled'::ride_status_type
              AND (r.status = 'completed'::ride_status_type OR r.departure_time <= @now);", conn);
        cmd.Parameters.AddWithValue("nim", passengerNim.Trim());
        // CO2 counts once the driver completes the trip, or once the departure time has passed (local time).
        cmd.Parameters.AddWithValue("now", DateTime.SpecifyKind(now ?? DateTime.Now, DateTimeKind.Unspecified));

        long approvedCount = cmd.ExecuteScalar() is long c ? c : 0L;
        return Math.Round(approvedCount * 1.2, 2, MidpointRounding.AwayFromZero);
    }

    public List<(int RideId, string Origin, string Faculty, string Departs, int Seats, decimal Cost)> GetDriverRides(string driverNim)
    {
        var list = new List<(int, string, string, string, int, decimal)>();
        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT r.ride_id, r.origin_address, f.name, r.departure_time, r.available_seats, r.cost_per_seat
            FROM ride r
            JOIN users u ON u.user_id = r.driver_id
            JOIN faculty f ON f.faculty_id = r.destination_faculty_id
            WHERE u.ktm_number = @nim AND r.status = 'scheduled'
            ORDER BY r.departure_time;", conn);
        cmd.Parameters.AddWithValue("nim", driverNim);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int rideId = reader.GetInt32(0);
            string origin = reader.GetString(1);
            string fac = reader.GetString(2);
            DateTime dep = reader.GetDateTime(3);
            int seats = reader.GetInt16(4);
            decimal cost = reader.GetDecimal(5);
            list.Add((rideId, origin, fac, FormatDeparture(dep), seats, cost));
        }

        return list;
    }

    /// <summary>Driver's active trips (scheduled or on the way) plus trips completed today, with their lifecycle status.</summary>
    public List<(int RideId, string Origin, string Faculty, string Departs, int Seats, decimal Cost, string Status)> GetDriverActiveRides(string driverNim)
    {
        var list = new List<(int, string, string, string, int, decimal, string)>();
        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT r.ride_id, r.origin_address, f.name, r.departure_time, r.available_seats, r.cost_per_seat, r.status::text
            FROM ride r
            JOIN users u ON u.user_id = r.driver_id
            JOIN faculty f ON f.faculty_id = r.destination_faculty_id
            WHERE u.ktm_number = @nim
              AND (r.status IN ('scheduled', 'ongoing')
                   OR (r.status = 'completed' AND r.departure_time >= @since))
            ORDER BY r.departure_time;", conn);
        cmd.Parameters.AddWithValue("nim", driverNim);
        cmd.Parameters.AddWithValue("since", DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add((
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                FormatDeparture(reader.GetDateTime(3)),
                reader.GetInt16(4),
                reader.GetDecimal(5),
                reader.GetString(6)));
        }

        return list;
    }

    /// <summary>
    /// Moves a driver's ride through its lifecycle: scheduled -> ongoing -> completed (or scheduled -> cancelled).
    /// Only the ride's own driver can change it, and only from the expected previous status.
    /// </summary>
    public bool UpdateRideStatus(int rideId, string driverNim, string newStatus)
    {
        string? from = newStatus switch
        {
            "ongoing" => "scheduled",
            "completed" => "ongoing",
            "cancelled" => "scheduled",
            _ => null,
        };
        if (from is null)
        {
            return false;
        }

        using var conn = db.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = new NpgsqlCommand(@"
            UPDATE ride r
            SET status = @to::ride_status_type
            FROM users u
            WHERE r.ride_id = @id
              AND r.driver_id = u.user_id
              AND u.ktm_number = @nim
              AND r.status = @from::ride_status_type;", conn, tx);
        cmd.Parameters.AddWithValue("id", rideId);
        cmd.Parameters.AddWithValue("nim", driverNim);
        cmd.Parameters.AddWithValue("to", newStatus);
        cmd.Parameters.AddWithValue("from", from);
        if (cmd.ExecuteNonQuery() != 1)
        {
            return false;
        }

        // Once the trip leaves (or is cancelled), riders still waiting can no longer join:
        // decline their requests so their "My trip" card stops saying "Waiting for driver".
        using (var closeCmd = new NpgsqlCommand(@"
            UPDATE ride_request
            SET status = 'rejected'::request_status_type, responded_at = now()
            WHERE ride_id = @id AND status = 'pending'::request_status_type;", conn, tx))
        {
            closeCmd.Parameters.AddWithValue("id", rideId);
            closeCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return true;
    }

    /// <summary>The passenger's recent requests with driver contact, vehicle and both statuses, newest first.</summary>
    public List<PassengerTripRecord> GetPassengerTrips(string passengerNim, int limit = 10)
    {
        var list = new List<PassengerTripRecord>();
        if (string.IsNullOrWhiteSpace(passengerNim))
        {
            return list;
        }

        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT rr.request_id, r.ride_id, d.full_name, d.phone_number,
                   COALESCE(v.model, ''), COALESCE(v.color, ''), COALESCE(v.plate_number, ''),
                   rr.pickup_address, f.name, r.departure_time, r.cost_per_seat,
                   rr.status::text, r.status::text,
                   (SELECT rt.score FROM rating rt
                    WHERE rt.ride_id = r.ride_id AND rt.rater_id = p.user_id AND rt.rated_id = d.user_id
                    LIMIT 1),
                   d.ktm_number
            FROM ride_request rr
            JOIN users p   ON p.user_id = rr.passenger_id
            JOIN ride r    ON r.ride_id = rr.ride_id
            JOIN users d   ON d.user_id = r.driver_id
            JOIN faculty f ON f.faculty_id = r.destination_faculty_id
            LEFT JOIN vehicle v ON v.vehicle_id = r.vehicle_id
            WHERE p.ktm_number = @nim
              AND rr.status <> 'cancelled'::request_status_type
            ORDER BY rr.requested_at DESC, rr.request_id DESC
            LIMIT @limit;", conn);
        cmd.Parameters.AddWithValue("nim", passengerNim.Trim());
        cmd.Parameters.AddWithValue("limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new PassengerTripRecord(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetDateTime(9),
                reader.GetDecimal(10),
                reader.GetString(11),
                reader.GetString(12),
                reader.IsDBNull(13) ? null : reader.GetInt16(13),
                reader.GetString(14)));
        }

        return list;
    }

    /// <summary>Passenger rates the driver of a completed ride they were accepted on (1 to 5). One rating per ride.</summary>
    public bool RateDriver(int rideId, string passengerNim, int score)
    {
        if (score is < 1 or > 5)
        {
            return false;
        }

        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            INSERT INTO rating (ride_id, rater_id, rated_id, score)
            SELECT r.ride_id, p.user_id, r.driver_id, @score
            FROM ride r
            JOIN ride_request rr ON rr.ride_id = r.ride_id
            JOIN users p ON p.user_id = rr.passenger_id
            WHERE r.ride_id = @id
              AND p.ktm_number = @nim
              AND rr.status = 'accepted'::request_status_type
              AND r.status = 'completed'::ride_status_type
            ON CONFLICT (ride_id, rater_id, rated_id) DO NOTHING;", conn);
        cmd.Parameters.AddWithValue("id", rideId);
        cmd.Parameters.AddWithValue("nim", passengerNim.Trim());
        cmd.Parameters.AddWithValue("score", (short)score);
        if (cmd.ExecuteNonQuery() != 1)
        {
            return false;
        }

        // driver.rating_avg is what riders see next to the driver on the map.
        using var avgCmd = new NpgsqlCommand(@"
            UPDATE driver d
            SET rating_avg = COALESCE((SELECT ROUND(AVG(rt.score)::numeric, 2) FROM rating rt WHERE rt.rated_id = d.user_id), 0)
            WHERE d.user_id = (SELECT driver_id FROM ride WHERE ride_id = @id);", conn);
        avgCmd.Parameters.AddWithValue("id", rideId);
        avgCmd.ExecuteNonQuery();
        return true;
    }

    public List<(int RequestId, int RideId, string PassengerName, string PickupAddress, string Faculty, string Status, string PassengerNim, string Hobbies, string Bio)> GetIncomingRequestsWithProfile(string driverNim)
    {
        var list = new List<(int, int, string, string, string, string, string, string, string)>();
        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT rr.request_id,
                   rr.ride_id,
                   pu.full_name,
                   rr.pickup_address,
                   COALESCE(pf.name, rf.name),
                   rr.status::text,
                   pu.ktm_number,
                   COALESCE(pu.hobbies, ''),
                   COALESCE(pu.bio, '')
            FROM ride_request rr
            JOIN ride r ON r.ride_id = rr.ride_id
            JOIN users du ON du.user_id = r.driver_id
            JOIN users pu ON pu.user_id = rr.passenger_id
            LEFT JOIN faculty pf ON pf.faculty_id = pu.faculty_id
            JOIN faculty rf ON rf.faculty_id = r.destination_faculty_id
            WHERE du.ktm_number = @nim
              AND rr.status IN ('pending', 'accepted', 'rejected')
            ORDER BY rr.requested_at DESC, rr.request_id DESC;", conn);
        cmd.Parameters.AddWithValue("nim", driverNim);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int requestId = reader.GetInt32(0);
            int rideId = reader.GetInt32(1);
            string passengerName = reader.GetString(2);
            string pickupAddress = reader.GetString(3);
            string faculty = reader.GetString(4);
            string status = reader.GetString(5);
            string paxNim = reader.GetString(6);
            string hobbies = reader.GetString(7);
            string bio = reader.GetString(8);
            list.Add((requestId, rideId, passengerName, pickupAddress, faculty, status, paxNim, hobbies, bio));
        }

        return list;
    }

    public List<(int RequestId, int RideId, string PassengerName, string PickupAddress, string Faculty, string Status)> GetIncomingRequests(string driverNim) =>
        GetIncomingRequestsWithProfile(driverNim)
            .Select(r => (r.RequestId, r.RideId, r.PassengerName, r.PickupAddress, r.Faculty, r.Status))
            .ToList();

    public int InsertRequest(int rideId, string passengerNim, string pickupAddress)
    {
        using var conn = db.Open();
        using var tx = conn.BeginTransaction();

        using var userCmd = new NpgsqlCommand(
            "SELECT user_id FROM users WHERE ktm_number = @nim LIMIT 1;", conn, tx);
        userCmd.Parameters.AddWithValue("nim", passengerNim);
        if (userCmd.ExecuteScalar() is not int userId)
        {
            return 0;
        }

        // Riders can only join a trip that hasn't left yet, and never their own trip.
        using (var rideCmd = new NpgsqlCommand(@"
            SELECT 1 FROM ride
            WHERE ride_id = @rideId
              AND status = 'scheduled'::ride_status_type
              AND departure_time >= @since
              AND driver_id <> @uid;", conn, tx))
        {
            rideCmd.Parameters.AddWithValue("rideId", rideId);
            rideCmd.Parameters.AddWithValue("uid", userId);
            rideCmd.Parameters.AddWithValue("since", DepartureCutoff(null));
            if (rideCmd.ExecuteScalar() is null)
            {
                return 0;
            }
        }

        (double pickupLat, double pickupLng) = Services.RouteApiService.TryGetKnownAreaCoordinates(pickupAddress, out var pickupCoords)
            ? pickupCoords
            : (-7.7523, 110.3812);

        using (var paxCmd = new NpgsqlCommand(@"
            INSERT INTO passenger (user_id, home_address, default_pickup_lat, default_pickup_lng)
            VALUES (@uid, @pickup, @lat, @lng)
            ON CONFLICT (user_id) DO UPDATE SET
                home_address = EXCLUDED.home_address,
                default_pickup_lat = EXCLUDED.default_pickup_lat,
                default_pickup_lng = EXCLUDED.default_pickup_lng;", conn, tx))
        {
            paxCmd.Parameters.AddWithValue("uid", userId);
            paxCmd.Parameters.AddWithValue("pickup", pickupAddress);
            paxCmd.Parameters.AddWithValue("lat", pickupLat);
            paxCmd.Parameters.AddWithValue("lng", pickupLng);
            paxCmd.ExecuteNonQuery();
        }

        using var reqCmd = new NpgsqlCommand(@"
            INSERT INTO ride_request (ride_id, passenger_id, pickup_address, pickup_lat, pickup_lng, status)
            VALUES (@rideId, @uid, @pickup, @lat, @lng, 'pending')
            ON CONFLICT (ride_id, passenger_id) DO UPDATE SET
                pickup_address = EXCLUDED.pickup_address,
                pickup_lat = EXCLUDED.pickup_lat,
                pickup_lng = EXCLUDED.pickup_lng
            -- A rider the driver already declined cannot ask again; the row stays rejected.
            WHERE ride_request.status <> 'rejected'::request_status_type
            RETURNING request_id;", conn, tx);
        reqCmd.Parameters.AddWithValue("rideId", rideId);
        reqCmd.Parameters.AddWithValue("uid", userId);
        reqCmd.Parameters.AddWithValue("pickup", pickupAddress);
        reqCmd.Parameters.AddWithValue("lat", pickupLat);
        reqCmd.Parameters.AddWithValue("lng", pickupLng);

        int reqId = reqCmd.ExecuteScalar() is int id ? id : 0;
        tx.Commit();
        return reqId;
    }

    public bool ApproveRequest(int requestId) =>
        UpdateRequestStatus(requestId, "accepted");

    public bool RejectRequest(int requestId) =>
        UpdateRequestStatus(requestId, "rejected");

    public bool UpdateRequestStatus(int requestId, string status)
    {
        string mappedStatus = MapRequestStatus(status);
        if (mappedStatus is not ("pending" or "accepted" or "rejected" or "cancelled"))
        {
            return false;
        }

        using var conn = db.Open();

        if (mappedStatus == "accepted")
        {
            using var tx = conn.BeginTransaction();

            int rideId;
            string currentStatus;
            short availableSeats;
            string rideStatus;

            using (var lockCmd = new NpgsqlCommand(@"
                SELECT rr.ride_id, rr.status::text, r.available_seats, r.status::text
                FROM ride_request rr
                JOIN ride r ON r.ride_id = rr.ride_id
                WHERE rr.request_id = @id
                FOR UPDATE;", conn, tx))
            {
                lockCmd.Parameters.AddWithValue("id", requestId);
                using var reader = lockCmd.ExecuteReader();
                if (!reader.Read())
                {
                    return false;
                }

                rideId = reader.GetInt32(0);
                currentStatus = reader.GetString(1);
                availableSeats = reader.GetInt16(2);
                rideStatus = reader.GetString(3);
            }

            // A rider can only be added before the trip starts.
            if (currentStatus != "pending" || availableSeats <= 0 || rideStatus != "scheduled")
            {
                return false;
            }

            using (var seatCmd = new NpgsqlCommand(@"
                UPDATE ride
                SET available_seats = available_seats - 1
                WHERE ride_id = @rideId AND available_seats > 0;", conn, tx))
            {
                seatCmd.Parameters.AddWithValue("rideId", rideId);
                if (seatCmd.ExecuteNonQuery() != 1)
                {
                    return false;
                }
            }

            using (var reqCmd = new NpgsqlCommand(@"
                UPDATE ride_request
                SET status = 'accepted'::request_status_type, responded_at = now()
                WHERE request_id = @id AND status = 'pending'::request_status_type;", conn, tx))
            {
                reqCmd.Parameters.AddWithValue("id", requestId);
                if (reqCmd.ExecuteNonQuery() != 1)
                {
                    return false;
                }
            }

            tx.Commit();
            return true;
        }

        using var cmd = new NpgsqlCommand(@"
            UPDATE ride_request
            SET status = @status::request_status_type, responded_at = now()
            WHERE request_id = @id AND status = 'pending'::request_status_type;", conn);
        cmd.Parameters.AddWithValue("id", requestId);
        cmd.Parameters.AddWithValue("status", mappedStatus);
        return cmd.ExecuteNonQuery() == 1;
    }

    public (int TotalRides, int ApprovedRequests, double TotalCo2SavedKg, List<(string Name, string Nim, string Faculty, string Role, int SharedRides, double Co2SavedKg)> Leaderboard) GetAdminAnalytics()
    {
        using var conn = db.Open();

        int totalRides = 0;
        using (var rideCmd = new NpgsqlCommand("SELECT COUNT(*) FROM ride;", conn))
        {
            if (rideCmd.ExecuteScalar() is long rc)
            {
                totalRides = (int)rc;
            }
        }

        int approvedRequests = 0;
        using (var reqCmd = new NpgsqlCommand(
            "SELECT COUNT(*) FROM ride_request WHERE status = 'accepted'::request_status_type;", conn))
        {
            if (reqCmd.ExecuteScalar() is long ac)
            {
                approvedRequests = (int)ac;
            }
        }

        double loggedCo2 = 0.0;
        using (var co2Cmd = new NpgsqlCommand("SELECT COALESCE(SUM(co2_saved_kg), 0) FROM co2_log;", conn))
        {
            object? val = co2Cmd.ExecuteScalar();
            if (val is decimal dec)
            {
                loggedCo2 = (double)dec;
            }
            else if (val is double dbl)
            {
                loggedCo2 = dbl;
            }
        }

        // Only approved passengers on rides that have already departed count as CO2 saved.
        int departedApprovedRequests = 0;
        using (var depCmd = new NpgsqlCommand(@"
            SELECT COUNT(*)
            FROM ride_request rr
            JOIN ride r ON r.ride_id = rr.ride_id
            WHERE rr.status = 'accepted'::request_status_type
              AND r.status <> 'cancelled'::ride_status_type
              AND (r.status = 'completed'::ride_status_type OR r.departure_time <= @now);", conn))
        {
            depCmd.Parameters.AddWithValue("now", DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified));
            if (depCmd.ExecuteScalar() is long dc)
            {
                departedApprovedRequests = (int)dc;
            }
        }

        double totalCo2 = Math.Round(Math.Max(loggedCo2, departedApprovedRequests * 1.2), 2, MidpointRounding.AwayFromZero);

        var leaderboard = new List<(string Name, string Nim, string Faculty, string Role, int SharedRides, double Co2SavedKg)>();
        using (var lbCmd = new NpgsqlCommand(@"
            SELECT u.full_name,
                   COALESCE(u.ktm_number, '-'),
                   COALESCE(f.name, 'Engineering (FT)'),
                   u.role::text,
                   (SELECT COUNT(*) FROM ride_request rr JOIN ride r ON r.ride_id = rr.ride_id
                     WHERE r.driver_id = u.user_id AND rr.status = 'accepted'::request_status_type
                       AND r.status <> 'cancelled'::ride_status_type AND (r.status = 'completed'::ride_status_type OR r.departure_time <= @now))
                   + (SELECT COUNT(*) FROM ride_request rr JOIN ride r ON r.ride_id = rr.ride_id
                     WHERE rr.passenger_id = u.user_id AND rr.status = 'accepted'::request_status_type
                       AND r.status <> 'cancelled'::ride_status_type AND (r.status = 'completed'::ride_status_type OR r.departure_time <= @now)) AS shared_count
            FROM users u
            LEFT JOIN faculty f ON f.faculty_id = u.faculty_id
            WHERE u.role IN ('driver'::user_role_type, 'passenger'::user_role_type)
            ORDER BY shared_count DESC, u.full_name ASC
            LIMIT 10;", conn))
        {
            lbCmd.Parameters.AddWithValue("now", DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified));
            using var r = lbCmd.ExecuteReader();
            while (r.Read())
            {
                string name = r.GetString(0);
                string nim = r.GetString(1);
                string faculty = r.GetString(2);
                string rawRole = r.GetString(3);
                string role = rawRole.Length > 0
                    ? char.ToUpperInvariant(rawRole[0]) + rawRole[1..].ToLowerInvariant()
                    : "Passenger";
                int shared = Convert.ToInt32(r.GetValue(4));
                double co2 = Math.Round(shared * 1.2, 2, MidpointRounding.AwayFromZero);
                leaderboard.Add((name, nim, faculty, role, shared, co2));
            }
        }

        return (totalRides, approvedRequests, totalCo2, leaderboard);
    }
}
