using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;
using BarengIn.Infrastructure.Persistence;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class ReleaseFixTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string? LiveDbOrSkip()
    {
        string cs = Database.NormalizeConnectionString(
            Environment.GetEnvironmentVariable("BARENGIN_TEST_DB")
            ?? $"Host=localhost;Port=5432;Database=barengin;Username={Environment.UserName};Timeout=1");
        try
        {
            using var probe = new Npgsql.NpgsqlConnection(cs);
            probe.Open();
            return cs;
        }
        catch
        {
            Assert.Skip("Local PostgreSQL is not running; skipping live DB test.");
            return null;
        }
    }

    [Fact]
    public async Task RouteEstimate_KnownUgmArea_GoesStraightToOsrm_WithoutNominatim()
    {
        var handler = new StubHandler(req => req.RequestUri!.Host.Contains("osrm")
            ? Json("{\"code\":\"Ok\",\"routes\":[{\"distance\":2500,\"duration\":420}]}")
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        var service = new RouteApiService(client);

        RouteEstimate estimate = await service.GetRouteEstimateAsync("Pogung", "Engineering (FT)");

        Assert.True(estimate.IsLiveApi);
        Assert.Equal(2.5, estimate.DistanceKm, 1);
        Assert.DoesNotContain(handler.Urls, u => u.Contains("nominatim"));
    }

    [Fact]
    public async Task PlaceSuggestions_MergeLiveOpenStreetMapResults_EvenWhenManyCuratedMatches()
    {
        var handler = new StubHandler(_ => Json(
            "[{\"lat\":\"-7.76\",\"lon\":\"110.37\",\"name\":\"Pogung Live Kost\",\"display_name\":\"Pogung Live Kost, Sinduadi, Sleman\"}]"));
        using var client = new HttpClient(handler);
        var service = new RouteApiService(client);

        // "Pogung" has more curated matches than the list can hold.
        Assert.True(RouteApiService.SearchLocalPlaceSuggestions("Pogung", 6).Count >= 6);
        var results = await service.SearchPlaceSuggestionsAsync("Pogung", maxResults: 6);

        Assert.Contains(handler.Urls, u => u.Contains("nominatim"));
        Assert.Contains(results, r => r.Title.Contains("Live Kost"));
        Assert.Equal(6, results.Count);
    }

    [AvaloniaFact]
    public void RequestRide_WhenDatabaseDropsMidSession_ShowsErrorInsteadOfCrashing()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_DB");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            Assert.True(AppDb.IsAvailable);
            AppSession.Reset();
            AppSession.SignIn("24/520001/TK/59001", "Passenger");
            var home = new HomeWindow();
            home.Show();
            var rides = home.Find<ListBox>("lvRides");
            rides.ItemsSource = new List<RideRow> { new("Satrio", "Engineering (FT)", "07:30", 3, "Rp 5.000", 1, "Jakal") };
            rides.SelectedIndex = 0;
            double co2Before = AppSession.Co2Saved;

            // Availability stays cached as true, as it would when Wi-Fi drops after login.
            Environment.SetEnvironmentVariable("BARENGIN_DB", "Host=127.0.0.1;Port=5999;Database=x;Username=x;Password=x;Timeout=1");
            var ex = Record.Exception(() => home.Click("btnRequest"));

            Assert.Null(ex);
            Assert.Equal(co2Before, AppSession.Co2Saved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", prev);
            AppDb.ResetAvailabilityCache();
        }
    }

    [Fact]
    public void Co2_CountsOnlyApprovedRequestsOnRidesThatHaveDeparted()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string sfx = Guid.NewGuid().ToString("N")[..6];
        string driver = $"CD/{sfx}", pax = $"CP/{sfx}";
        Assert.True(users.Register("Co2 Driver", $"cd.{sfx}@ugm.ac.id", $"084{sfx}", "pw123", driver, "Engineering (FT)", "Driver"));
        Assert.True(users.Register("Co2 Pax", $"cp.{sfx}@ugm.ac.id", $"085{sfx}", "pw123", pax, "Engineering (FT)", "Passenger"));

        DateTime departure = DateTime.Today.AddDays(1).AddHours(8);
        int rideId = rides.InsertRide(driver, "Pogung", "Engineering (FT)", departure, 2, 5000m);
        int reqId = rides.InsertRequest(rideId, pax, "Pogung");

        Assert.Equal(0.0, rides.GetApprovedPassengerCo2Saved(pax, departure.AddMinutes(30)));
        Assert.True(rides.ApproveRequest(reqId));
        Assert.Equal(0.0, rides.GetApprovedPassengerCo2Saved(pax, departure.AddMinutes(-5)));
        Assert.Equal(1.2, rides.GetApprovedPassengerCo2Saved(pax, departure.AddMinutes(5)));
    }

    [Fact]
    public void DeclaredAdmin_WithRealPassword_RejectsHardcodedBackdoorPasswords()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var users = new UserRepository(new Database(cs));
        users.EnsureDeclaredAdminsSeeded();

        using (var conn = new Npgsql.NpgsqlConnection(cs))
        {
            conn.Open();
            using var cmd = new Npgsql.NpgsqlCommand(
                "UPDATE users SET password_hash = @h WHERE ktm_number = '24/532894/TK/59025';", conn);
            cmd.Parameters.AddWithValue("h", BCrypt.Net.BCrypt.HashPassword("Real-Pass-42"));
            cmd.ExecuteNonQuery();
        }

        try
        {
            foreach (string pw in new[] { "secret", "secret123", "admin123" })
            {
                Assert.Null(users.Authenticate("24/532894", pw, "Admin", out _, out _, out _));
            }

            Assert.NotNull(users.Authenticate("24/532894", "Real-Pass-42", "Admin", out _, out _, out _));
        }
        finally
        {
            using var conn = new Npgsql.NpgsqlConnection(cs);
            conn.Open();
            using var cmd = new Npgsql.NpgsqlCommand(
                "UPDATE users SET password_hash = @h WHERE ktm_number = '24/532894/TK/59025';", conn);
            cmd.Parameters.AddWithValue("h", BCrypt.Net.BCrypt.HashPassword("admin123"));
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public void FormatDeparture_ShowsDayName_WhenTripIsNotToday()
    {
        var today = new DateTime(2026, 11, 28);
        Assert.Equal("07:30", RideRepository.FormatDeparture(today.AddHours(7.5), today));
        Assert.Equal("Sun 07:30", RideRepository.FormatDeparture(today.AddDays(1).AddHours(7.5), today));
    }

    [Fact]
    public void StartingATrip_DeclinesWaitingRiders_AndBlocksLateApprovals()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string sfx = Guid.NewGuid().ToString("N")[..6];
        string driver = $"SD/{sfx}", accepted = $"SA/{sfx}", waiting = $"SW/{sfx}";
        Assert.True(users.Register("Start Driver", $"sd.{sfx}@ugm.ac.id", $"086{sfx}", "pw123", driver, "Engineering (FT)", "Driver"));
        Assert.True(users.Register("Start Rider", $"sa.{sfx}@ugm.ac.id", $"087{sfx}", "pw123", accepted, "Engineering (FT)", "Passenger"));
        Assert.True(users.Register("Late Rider", $"sw.{sfx}@ugm.ac.id", $"088{sfx}", "pw123", waiting, "Engineering (FT)", "Passenger"));

        int rideId = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(1), 3, 5000m);
        int acceptedReq = rides.InsertRequest(rideId, accepted, "Pogung");
        int waitingReq = rides.InsertRequest(rideId, waiting, "Pogung");
        Assert.True(rides.ApproveRequest(acceptedReq));

        Assert.True(rides.UpdateRideStatus(rideId, driver, "ongoing"));

        Assert.False(rides.ApproveRequest(waitingReq));
        var late = Assert.Single(rides.GetPassengerTrips(waiting));
        Assert.Equal("rejected", late.RequestStatus);
        var onBoard = Assert.Single(rides.GetPassengerTrips(accepted));
        Assert.Equal("accepted", onBoard.RequestStatus);
        Assert.Equal("ongoing", onBoard.RideStatus);
    }

    private static string RandomPlate() =>
        $"B {Random.Shared.Next(1000, 9999)} {new string(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray())}";

    [Theory]
    [InlineData("ab1234xy", "AB 1234 XY")]
    [InlineData("  b 9 x ", "B 9 X")]
    [InlineData("AB-1421-MZ", "AB 1421 MZ")]
    [InlineData("D 77", "D 77")]
    [InlineData("1234 AB", null)]
    [InlineData("ABC 12 XY", null)]
    [InlineData("", null)]
    public void NormalizePlate_AcceptsIndonesianPlates(string raw, string? expected)
    {
        Assert.Equal(expected, RideRepository.NormalizePlate(raw));
    }

    [Fact]
    public void SavedVehicle_IsUsedForTrips_AndShownToPassengers()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string sfx = Guid.NewGuid().ToString("N")[..6];
        string driver = $"VD/{sfx}", other = $"VO/{sfx}", pax = $"VP/{sfx}";
        Assert.True(users.Register("Vehicle Driver", $"vd.{sfx}@ugm.ac.id", $"081{sfx}", "pw123", driver, "Engineering (FT)", "Driver"));
        Assert.True(users.Register("Other Driver", $"vo.{sfx}@ugm.ac.id", $"082{sfx}", "pw123", other, "Engineering (FT)", "Driver"));
        Assert.True(users.Register("Vehicle Pax", $"vp.{sfx}@ugm.ac.id", $"083{sfx}", "pw123", pax, "Engineering (FT)", "Passenger"));

        Assert.Null(rides.GetDriverVehicle(driver));
        string plate = RandomPlate();
        Assert.Equal("invalid", rides.SaveDriverVehicle(driver, "Toyota Avanza", "Silver", "not a plate", 4));
        Assert.Equal("invalid", rides.SaveDriverVehicle(driver, "", "Silver", plate, 4));
        Assert.Equal("ok", rides.SaveDriverVehicle(driver, "Toyota Avanza", "Silver", plate.ToLowerInvariant(), 4));
        Assert.Equal(("Toyota Avanza", "Silver", plate, 4), rides.GetDriverVehicle(driver));
        Assert.Equal("plate_taken", rides.SaveDriverVehicle(other, "Honda Jazz", "White", plate, 4));

        int rideId = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(2), 3, 5000m);
        rides.InsertRequest(rideId, pax, "Pogung");
        var trip = Assert.Single(rides.GetPassengerTrips(pax));
        Assert.Equal(plate, trip.PlateNumber);
        Assert.Equal("Toyota Avanza", trip.VehicleModel);

        // Editing the vehicle updates it in place, and trips that have not left yet follow it.
        string newPlate = RandomPlate();
        Assert.Equal("ok", rides.SaveDriverVehicle(driver, "Toyota Avanza", "Black", newPlate, 5));
        Assert.Equal(("Toyota Avanza", "Black", newPlate, 5), rides.GetDriverVehicle(driver));
        trip = Assert.Single(rides.GetPassengerTrips(pax));
        Assert.Equal(newPlate, trip.PlateNumber);
        Assert.Equal("Black", trip.VehicleColor);
    }

    [AvaloniaFact]
    public void DriverWithoutVehicle_IsSentToVehicleTab_ThenCanPostWithIt()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_DB");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            Assert.True(AppDb.IsAvailable);
            var db = new Database(cs);
            string sfx = Guid.NewGuid().ToString("N")[..6];
            string nim = $"VT/{sfx}";
            Assert.True(new UserRepository(db).Register("Tab Driver", $"vt.{sfx}@ugm.ac.id", $"089{sfx}", "pw123", nim, "Engineering (FT)", "Driver"));
            AppSession.Reset();
            AppSession.SignIn(nim, "Driver");
            var window = new DriverWindow();
            window.Show();

            window.Find<TextBox>("tbOrigin").Text = "Pogung";
            window.Click("btnPost");
            Assert.Same(window.Find<TabItem>("tabVehicle"), window.Find<TabControl>("tabDriver").SelectedItem);
            Assert.True(window.Find<TextBlock>("lblVehicleStatus").IsVisible);
            Assert.Empty(new RideRepository(db).GetDriverRides(nim));

            window.Find<TextBox>("tbPlate").Text = "zz";
            window.Click("btnSaveVehicle");
            Assert.Null(new RideRepository(db).GetDriverVehicle(nim));

            string plate = RandomPlate();
            window.Find<TextBox>("tbPlate").Text = plate.Replace(" ", "").ToLowerInvariant();
            window.Find<TextBox>("tbVehicleModel").Text = "Honda Brio";
            window.Find<TextBox>("tbVehicleColor").Text = "Yellow";
            window.Find<NumericUpDown>("nudCapacity").Value = 2;
            window.Click("btnSaveVehicle");

            Assert.Equal(plate, window.Find<TextBox>("tbPlate").Text);
            Assert.Equal("Yellow Honda Brio · " + plate, window.Find<TextBlock>("lblVehiclePreview").Text);
            Assert.Equal(("Honda Brio", "Yellow", plate, 2), new RideRepository(db).GetDriverVehicle(nim));
            Assert.Equal(2, window.Find<NumericUpDown>("nudSeats").Maximum);

            window.Find<TabControl>("tabDriver").SelectedItem = window.Find<TabItem>("tabPost");
            window.Find<TextBox>("tbOrigin").Text = "Pogung";
            window.Click("btnPost");
            Assert.Single(new RideRepository(db).GetDriverRides(nim));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", prev);
            AppDb.ResetAvailabilityCache();
        }
    }

    [AvaloniaFact]
    public void OfflineDriver_VehicleTab_ShowsSampleCar_AndRejectsBadPlate()
    {
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_DB");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE");
            AppDb.ResetAvailabilityCache();
            AppSession.Reset();
            AppSession.SignIn("24/536741", "Driver");
            var window = new DriverWindow();
            window.Show();

            Assert.Equal("AB 1421 MZ", window.Find<TextBox>("tbPlate").Text);
            Assert.Equal("Red Mazda 6 · AB 1421 MZ", window.Find<TextBlock>("lblVehiclePreview").Text);

            window.Find<TextBox>("tbPlate").Text = "12345";
            window.Click("btnSaveVehicle");
            Assert.Contains("plate", window.Find<TextBlock>("lblVehicleStatus").Text);
            Assert.Equal("AB 1421 MZ", AppSession.OfflineVehicle?.Plate);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", prev);
            AppDb.ResetAvailabilityCache();
        }
    }

    private static string RegisterVerified(UserRepository users, string cs, string name, string role = "Passenger")
    {
        string sfx = Guid.NewGuid().ToString("N")[..6];
        string nim = $"EF/{sfx}";
        Assert.True(users.Register(name, $"{sfx}.{name.Replace(" ", "").ToLowerInvariant()}@ugm.ac.id", $"08{Random.Shared.Next(100000000, 999999999)}", "pw123", nim, "Engineering (FT)", role));
        using var conn = new Npgsql.NpgsqlConnection(cs);
        conn.Open();
        using var cmd = new Npgsql.NpgsqlCommand("UPDATE users SET verification_status = 'verified' WHERE ktm_number = @n;", conn);
        cmd.Parameters.AddWithValue("n", nim);
        cmd.ExecuteNonQuery();
        users.EnsureRiderAndDriver(nim);
        return nim;
    }

    [Fact]
    public void Search_HidesDepartedTrips_AndTheRidersOwnTrips()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string driver = RegisterVerified(users, cs, "Search Driver");
        string pax = RegisterVerified(users, cs, "Search Pax");
        int left = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(-2), 3, 5000m);
        int upcoming = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(2), 3, 5000m);

        var forPax = rides.FindRidesWithOriginAndProfile("Engineering (FT)", "Pogung", pax);
        Assert.DoesNotContain(forPax, r => r.RideId == left);
        Assert.Contains(forPax, r => r.RideId == upcoming);
        Assert.Equal(0, rides.InsertRequest(left, pax, "Pogung"));

        var forDriver = rides.FindRidesWithOriginAndProfile("Engineering (FT)", "Pogung", driver);
        Assert.DoesNotContain(forDriver, r => r.RideId == upcoming);
    }

    [Fact]
    public void DeclinedRider_CannotRequestTheSameTripAgain()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string driver = RegisterVerified(users, cs, "Decline Driver");
        string pax = RegisterVerified(users, cs, "Decline Pax");
        int ride = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(2), 3, 5000m);
        int req = rides.InsertRequest(ride, pax, "Pogung");
        Assert.Equal(req, rides.InsertRequest(ride, pax, "Pogung Dalangan"));
        Assert.True(rides.RejectRequest(req));

        Assert.Equal(0, rides.InsertRequest(ride, pax, "Pogung"));
        Assert.Equal("rejected", Assert.Single(rides.GetPassengerTrips(pax)).RequestStatus);
    }

    [Fact]
    public void Rating_UpdatesTheDriversAverage()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string driver = RegisterVerified(users, cs, "Rated Driver");
        string a = RegisterVerified(users, cs, "Rater A"), b = RegisterVerified(users, cs, "Rater B");
        int ride = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(1), 3, 5000m);
        Assert.True(rides.ApproveRequest(rides.InsertRequest(ride, a, "Pogung")));
        Assert.True(rides.ApproveRequest(rides.InsertRequest(ride, b, "Pogung")));
        Assert.True(rides.UpdateRideStatus(ride, driver, "ongoing"));
        Assert.True(rides.UpdateRideStatus(ride, driver, "completed"));

        Assert.True(rides.RateDriver(ride, a, 5));
        Assert.True(rides.RateDriver(ride, b, 4));
        Assert.False(rides.RateDriver(ride, b, 1));

        using var conn = new Npgsql.NpgsqlConnection(cs);
        conn.Open();
        using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT d.rating_avg FROM driver d JOIN users u ON u.user_id = d.user_id WHERE u.ktm_number = @n;", conn);
        cmd.Parameters.AddWithValue("n", driver);
        Assert.Equal(4.5m, (decimal)cmd.ExecuteScalar()!);
    }

    [Fact]
    public void Bookings_RespectSeatCapacity_AndAnyStudentDriverShowsOnTheMap()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        var demand = new DemandRepository(db);
        rides.EnsureSeedData(Faculties.All);
        // Registered as a passenger (every new account is), then drives.
        string driver = RegisterVerified(users, cs, "Map Driver");
        string group = RegisterVerified(users, cs, "Big Group");
        Assert.Equal("ok", rides.SaveDriverVehicle(driver, "Honda Brio", "White", RandomPlate(), 2));

        Assert.True(demand.SetDriverLocation(driver, "Pogung"));
        Assert.Contains(demand.GetDriverPositions(), p => p.DriverNim == driver);

        int tooBig = demand.CreateBooking(group, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(1), 3, 5000m);
        Assert.Equal(DemandRepository.TooManySeats, demand.AcceptBooking(tooBig, driver));
        Assert.Equal("searching", demand.GetBooking(tooBig)!.Status);
    }

    [AvaloniaFact]
    public void SuspendedAccount_CannotSignIn()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_DB");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            var users = new UserRepository(new Database(cs));
            string nim = RegisterVerified(users, cs, "Suspended Student");
            Assert.True(users.UpdateVerificationStatus(nim, "Suspended"));
            AppSession.Reset();
            var login = new LoginWindow();
            login.Show();
            login.Find<TextBox>("tbUsername").Text = nim;
            login.Find<TextBox>("tbPassword").Text = "pw123";
            login.Click("btnLogin");

            Assert.Equal("", AppSession.Nim);
            Assert.Single(login.OwnedWindows);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", prev);
            AppDb.ResetAvailabilityCache();
        }
    }

    [Fact]
    public void Suspended_IsItsOwnStatus_AndCanBeLifted()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var users = new UserRepository(new Database(cs));
        string nim = RegisterVerified(users, cs, "Suspend Status");

        Assert.True(users.UpdateVerificationStatus(nim, "Suspended"));
        Assert.Equal("Suspended", users.GetAllUsersForAdmin().Single(u => u.Nim == nim).VerificationStatus);
        var suspended = users.Authenticate(nim, "pw123");
        Assert.True(suspended!.IsSuspended);

        Assert.True(users.UpdateVerificationStatus(nim, "Verified"));
        Assert.Equal("Verified", users.GetAllUsersForAdmin().Single(u => u.Nim == nim).VerificationStatus);
        Assert.False(users.Authenticate(nim, "pw123")!.IsSuspended);
    }

    [AvaloniaFact]
    public void PendingKtm_CannotRequestOrBookRides()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_DB");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            var db = new Database(cs);
            var users = new UserRepository(db);
            var rides = new RideRepository(db);
            rides.EnsureSeedData(Faculties.All);
            string driver = RegisterVerified(users, cs, "Open Driver");
            int ride = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(2), 3, 5000m);
            string sfx = Guid.NewGuid().ToString("N")[..6];
            string pending = $"PK/{sfx}";
            Assert.True(users.Register("Pending Ktm", $"pk.{sfx}@ugm.ac.id", $"089{sfx}", "pw123", pending, "Engineering (FT)", "Passenger"));

            AppSession.Reset();
            var login = new LoginWindow();
            login.Show();
            login.Find<TextBox>("tbUsername").Text = pending;
            login.Find<TextBox>("tbPassword").Text = "pw123";
            login.Click("btnLogin");
            var home = Assert.IsType<HomeWindow>(Navigator.Current);

            home.Find<TextBox>("tbOrigin").Text = "Pogung";
            home.Click("btnFind");
            var list = home.Find<ListBox>("lvRides");
            list.SelectedItem = list.ItemsSource!.Cast<RideRow>().First(r => r.RideId == ride);
            home.Click("btnRequest");
            Assert.Empty(rides.GetPassengerTrips(pending));

            home.Find<TextBox>("tbBookPickup").Text = "Pogung";
            home.Click("btnBook");
            Assert.Null(new DemandRepository(db).GetActiveBooking(pending));
            Assert.NotEmpty(home.OwnedWindows);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", prev);
            AppDb.ResetAvailabilityCache();
        }
    }

    [Fact]
    public void AdminCo2Total_IsTheSumOfRidersCo2()
    {
        string? cs = LiveDbOrSkip();
        if (cs is null) return;
        var db = new Database(cs);
        var users = new UserRepository(db);
        var rides = new RideRepository(db);
        rides.EnsureSeedData(Faculties.All);
        string driver = RegisterVerified(users, cs, "Co2 Sum Driver");
        string pax = RegisterVerified(users, cs, "Co2 Sum Pax");
        int ride = rides.InsertRide(driver, "Pogung", "Engineering (FT)", DateTime.Now.AddHours(1), 3, 5000m);
        Assert.True(rides.ApproveRequest(rides.InsertRequest(ride, pax, "Pogung")));
        Assert.True(rides.UpdateRideStatus(ride, driver, "ongoing"));
        Assert.True(rides.UpdateRideStatus(ride, driver, "completed"));

        using var conn = new Npgsql.NpgsqlConnection(cs);
        conn.Open();
        using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT u.ktm_number FROM users u WHERE u.role <> 'admin';", conn);
        var nims = new List<string>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) nims.Add(r.GetString(0));
        }

        double riders = Math.Round(nims.Sum(n => rides.GetApprovedPassengerCo2Saved(n)), 2);
        Assert.Equal(riders, rides.GetAdminAnalytics().TotalCo2SavedKg);
    }
}
