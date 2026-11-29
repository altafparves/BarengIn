using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class TripFlowTests
{
    private const string OfflineDb = "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE";

    private static MyTrip Trip(string request, string ride, int? rating = null, int id = 1) => new()
    {
        RequestId = id,
        DriverName = "Satrio",
        DriverPhone = "081200000001",
        VehicleModel = "Mazda 6",
        VehicleColor = "Red",
        PlateNumber = "AB 1421 MZ",
        PickupAddress = "Pogung",
        Destination = "Engineering (FT)",
        Departs = "07:30",
        RequestStatus = request,
        RideStatus = ride,
        MyRating = rating,
    };

    [Theory]
    [InlineData("pending", "scheduled", 0, "Waiting for driver")]
    [InlineData("accepted", "scheduled", 1, "Accepted")]
    [InlineData("accepted", "ongoing", 2, "On the way")]
    [InlineData("accepted", "completed", 3, "Completed")]
    [InlineData("rejected", "scheduled", -1, "Declined")]
    [InlineData("accepted", "cancelled", -1, "Cancelled")]
    public void MyTrip_Step_FollowsRequestAndRideStatus(string request, string ride, int step, string label)
    {
        var trip = Trip(request, ride);
        Assert.Equal(step, trip.Step);
        Assert.Equal(label, trip.StatusText);
    }

    [Fact]
    public void MyTrip_SharesContactOnlyAfterAccept_AndRatesOnlyOnceCompleted()
    {
        Assert.False(Trip("pending", "scheduled").ShowContact);
        Assert.True(Trip("accepted", "ongoing").ShowContact);
        Assert.False(Trip("accepted", "ongoing").CanRate);
        Assert.True(Trip("accepted", "completed").CanRate);
        Assert.False(Trip("accepted", "completed", rating: 5).CanRate);
        Assert.Equal("Red Mazda 6", Trip("accepted", "ongoing").VehicleText);
    }

    [Fact]
    public void MyTrip_PickCurrent_PrefersActiveTrip_ThenTripNeedingAttention()
    {
        var older = Trip("accepted", "ongoing", id: 1);
        var newest = Trip("rejected", "scheduled", id: 2);
        Assert.Same(older, MyTrip.PickCurrent(new[] { newest, older }));

        var rated = Trip("accepted", "completed", rating: 4, id: 3);
        Assert.Null(MyTrip.PickCurrent(new[] { rated }));
        Assert.Same(newest, MyTrip.PickCurrent(new[] { newest, rated }));
        Assert.Null(MyTrip.PickCurrent(Array.Empty<MyTrip>()));
    }

    [AvaloniaFact]
    public void Driver_StartThenCompleteTrip_Offline()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.SignIn("24/536741", "Driver");
        var driver = new DriverWindow();
        driver.Show();
        driver.Find<TextBox>("tbOrigin").Text = "Seturan";
        driver.Click("btnPost");
        driver.Layout();

        var trip = Assert.IsType<TripRow>(Assert.Single(driver.Find<ListBox>("lvTrips").ItemsSource!.Cast<object>()));
        Assert.Equal("Scheduled", trip.StatusText);

        driver.FindButton("Start trip").Press();
        Assert.Equal("ongoing", trip.Status);
        Assert.Equal("On the way", trip.StatusText);

        driver.Layout();
        driver.FindButton("Complete trip").Press();
        Assert.Equal("completed", trip.Status);
        Assert.False(trip.CanStart);
        Assert.False(trip.CanComplete);
    }

    [AvaloniaFact]
    public void Passenger_RequestShowsMyTripCard_AndCanRateAfterCompletion_Offline()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.SignIn("24/536741", "Passenger");
        var home = new HomeWindow();
        home.Show();

        Assert.False(home.Find<Border>("bdrMyTrip").IsVisible);

        home.Find<TextBox>("tbOrigin").Text = "Jakal Km 5";
        home.Click("btnFind");
        home.Find<ListBox>("lvRides").SelectedIndex = 0;
        home.Click("btnRequest");

        Assert.True(home.Find<Border>("bdrMyTrip").IsVisible);
        Assert.Equal("Waiting for driver", home.Find<TextBlock>("lblTripStatus").Text);
        Assert.Equal("Contact shared after the driver accepts", home.Find<SelectableTextBlock>("lblTripPhone").Text);
        Assert.Equal("Estimated CO2 saved: 0.0 kg", home.Find<TextBlock>("lblCo2").Text);

        // Simulate the driver accepting and completing the trip.
        var trip = Assert.Single(AppSession.PassengerTrips);
        trip.RequestStatus = "accepted";
        trip.RideStatus = "completed";
        home.RefreshMyTrip();

        Assert.Equal("Completed", home.Find<TextBlock>("lblTripStatus").Text);
        Assert.True(home.Find<StackPanel>("pnlRate").IsVisible);

        home.Click("btnRate5");
        Assert.Equal(5, trip.MyRating);
        Assert.False(home.Find<StackPanel>("pnlRate").IsVisible);
        Assert.True(home.Find<TextBlock>("lblRated").IsVisible);

        home.Click("btnTripDismiss");
        Assert.False(home.Find<Border>("bdrMyTrip").IsVisible);
    }

    [Fact]
    public void RideRepository_TripLifecycle_PassengerTrips_Rating_AndCo2_Live()
    {
        string cs = BarengIn.Infrastructure.Persistence.Database.NormalizeConnectionString(
            Environment.GetEnvironmentVariable("BARENGIN_TEST_DB")
            ?? $"Host=localhost;Port=5432;Database=barengin;Username={Environment.UserName};Timeout=1");
        try
        {
            using var probe = new Npgsql.NpgsqlConnection(cs);
            probe.Open();
        }
        catch
        {
            Assert.Skip("Local PostgreSQL is not running; skipping live trip lifecycle test.");
            return;
        }

        string? prevEnv = Environment.GetEnvironmentVariable("BARENGIN_DB");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string driverNim = $"TDR/{suffix}";
        string paxNim = $"TPX/{suffix}";
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            Assert.True(AppDb.IsAvailable);

            var users = AppDb.Users;
            var rides = AppDb.Rides;
            rides.EnsureSeedData(Faculties.All);
            Assert.True(users.Register("Tara Driver", $"tdr.{suffix}@ugm.ac.id", $"084{suffix}", "pw123", driverNim, "Engineering (FT)", "Driver"));
            Assert.True(users.Register("Putri Rider", $"tpx.{suffix}@ugm.ac.id", $"085{suffix}", "pw123", paxNim, "MIPA", "Passenger"));

            // Departure in the future, so CO2 only counts because the driver completes the trip.
            int rideId = rides.InsertRide(driverNim, "Seturan", "Engineering (FT)", DateTime.Today.AddDays(1).AddHours(8), 2, 6000m);
            Assert.Equal(0, rides.InsertRequest(rideId, driverNim, "Seturan")); // can't ride your own trip
            int requestId = rides.InsertRequest(rideId, paxNim, "Pogung");

            var pending = Assert.Single(rides.GetPassengerTrips(paxNim));
            Assert.Equal(requestId, pending.RequestId);
            Assert.Equal("pending", pending.RequestStatus);
            Assert.Equal("Tara Driver", pending.DriverName);

            Assert.True(rides.ApproveRequest(requestId));
            Assert.False(rides.UpdateRideStatus(rideId, driverNim, "completed")); // must start first
            Assert.False(rides.UpdateRideStatus(rideId, paxNim, "ongoing"));      // only the ride's driver
            Assert.False(rides.RateDriver(rideId, paxNim, 5));                    // not completed yet
            Assert.Equal(0, rides.GetApprovedPassengerCo2Saved(paxNim));

            Assert.True(rides.UpdateRideStatus(rideId, driverNim, "ongoing"));
            Assert.Equal(0, rides.InsertRequest(rideId, paxNim, "Pogung")); // trip already left
            Assert.Equal("ongoing", Assert.Single(rides.GetDriverActiveRides(driverNim)).Status);
            Assert.Equal("ongoing", Assert.Single(rides.GetPassengerTrips(paxNim)).RideStatus);

            Assert.True(rides.UpdateRideStatus(rideId, driverNim, "completed"));
            Assert.True(rides.GetApprovedPassengerCo2Saved(paxNim) > 0);

            Assert.False(rides.RateDriver(rideId, paxNim, 6));
            Assert.True(rides.RateDriver(rideId, paxNim, 4));
            Assert.False(rides.RateDriver(rideId, paxNim, 5)); // one rating per ride
            var done = Assert.Single(rides.GetPassengerTrips(paxNim));
            Assert.Equal("completed", done.RideStatus);
            Assert.Equal((short)4, done.MyRating);
        }
        finally
        {
            try
            {
                using var conn = new Npgsql.NpgsqlConnection(cs);
                conn.Open();
                using var cmd = new Npgsql.NpgsqlCommand(@"
                    DELETE FROM rating WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number = @d);
                    DELETE FROM ride_request WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number = @d);
                    DELETE FROM ride WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM vehicle WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM users WHERE ktm_number IN (@d, @p);", conn);
                cmd.Parameters.AddWithValue("d", driverNim);
                cmd.Parameters.AddWithValue("p", paxNim);
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Ignore cleanup errors.
            }

            Environment.SetEnvironmentVariable("BARENGIN_DB", prevEnv);
            AppDb.ResetAvailabilityCache();
        }
    }
}
