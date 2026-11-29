using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Controls;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;
using BarengIn.Infrastructure.Persistence;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Tests;

/// <summary>Free rides, book-a-ride (rider requests, nearby driver accepts) and the map / proximity view.</summary>
[Collection("AppDbSerial")]
public class DemandTests
{
    private const string OfflineDb = "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE";

    private static void Offline(string nim, string role)
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.SignIn(nim, role);
    }

    [Theory]
    [InlineData(0, "Free")]
    [InlineData(-5, "Free")]
    [InlineData(5000, "Rp 5.000")]
    public void Fare_ShowsFreeForZero(int amount, string expected)
    {
        Assert.Equal(expected, Display.Fare(amount));
    }

    [Fact]
    public void GeoMath_DistanceAndTiles_MatchKnownValues()
    {
        // Pogung Dalangan to Engineering (FT) is under a kilometre; Seturan is several km away.
        var ft = RouteApiService.GetFacultyCoordinates("Engineering (FT)");
        double pogung = GeoMath.DistanceKm(-7.7604, 110.3711, ft.Lat, ft.Lon);
        double seturan = GeoMath.DistanceKm(-7.7702, 110.4096, ft.Lat, ft.Lon);
        Assert.InRange(pogung, 0.3, 1.2);
        Assert.InRange(seturan, 3.5, 5.0);
        Assert.Equal(0, GeoMath.DistanceKm(1, 2, 1, 2), 6);

        // Standard slippy-map tile for UGM at zoom 15.
        Assert.Equal(26430, (int)(GeoMath.LonToPixelX(110.3775, 15) / 256));
        Assert.Equal(17093, (int)(GeoMath.LatToPixelY(-7.7702, 15) / 256));
        Assert.Equal(110.3775, GeoMath.PixelXToLon(GeoMath.LonToPixelX(110.3775, 15), 15), 6);
        Assert.Equal(-7.7702, GeoMath.PixelYToLat(GeoMath.LatToPixelY(-7.7702, 15), 15), 6);

        Assert.Equal("under 1 km", GeoMath.DistanceText(0.34));
        Assert.Equal("about 1 km", GeoMath.DistanceText(0.9));
        var rough = GeoMath.RoughArea(-7.76043, 110.37114);
        Assert.Equal(GeoMath.RoughArea(-7.7601, 110.3709), rough); // nearby points share one area
        Assert.True(GeoMath.DistanceKm(-7.76043, 110.37114, rough.Lat, rough.Lon) < 0.4);
        Assert.Equal("about 2 km", GeoMath.DistanceText(2.46));

        // Points far apart need a lower zoom than points close together.
        int near = GeoMath.FitZoom(new[] { (-7.7604, 110.3711), (ft.Lat, ft.Lon) }, 500, 400);
        int far = GeoMath.FitZoom(new[] { (-7.7085, 110.4063), (ft.Lat, ft.Lon) }, 500, 400);
        Assert.True(near > far);
    }

    [Fact]
    public void NearbyDrivers_AreSortedByDistance_AndSummarised()
    {
        var positions = new List<DriverPosition>
        {
            new("Far", "F/1", "Seturan Raya", -7.7702, 110.4096, "", 0, true),
            new("Near", "N/1", "Pogung Dalangan", -7.7604, 110.3711, "Red Mazda 6", 4.9, true),
            new("Me", "ME/1", "Pogung Lor", -7.7582, 110.3738, "", 0, true),
        };
        var list = DemandLogic.NearbyDrivers(-7.7625, 110.3718, positions, excludeNim: "ME/1");
        Assert.Equal(new[] { "Near", "Far" }, list.Select(d => d.Name));
        Assert.StartsWith("1 driver within 3 km", DemandLogic.ProximitySummary(list));
        Assert.Contains("Red Mazda 6", list[0].SubLine);
        Assert.StartsWith("No drivers", DemandLogic.ProximitySummary(new List<NearbyDriverItem>()));
    }

    [AvaloniaFact]
    public void Driver_PostsFreeRide_ShownAsFree_Offline()
    {
        Offline("24/536741", "Driver");
        var driver = new DriverWindow();
        driver.Show();
        driver.Find<TextBox>("tbOrigin").Text = "Seturan";
        driver.Find<CheckBox>("chkFree").IsChecked = true;
        Assert.False(driver.Find<NumericUpDown>("nudCost").IsEnabled);
        driver.Click("btnPost");

        var trip = Assert.IsType<TripRow>(Assert.Single(driver.Find<ListBox>("lvTrips").ItemsSource!.Cast<object>()));
        Assert.Equal("Free", trip.Cost);

        // Unticking restores the previous price.
        driver.Find<CheckBox>("chkFree").IsChecked = false;
        Assert.Equal(5000, driver.Find<NumericUpDown>("nudCost").Value);
    }

    [AvaloniaFact]
    public void Passenger_FindRides_ShowsMapWithPickupDestinationAndNearestDrivers_Offline()
    {
        Offline("24/536741", "Passenger");
        var home = new HomeWindow();
        home.Show();
        home.Find<TextBox>("tbOrigin").Text = "Pogung Dalangan";
        home.Click("btnFind");

        Assert.Equal("Raka Wijaya", home.NearbyDrivers[0].Name);
        Assert.True(home.NearbyDrivers.Select(d => d.DistanceKm).SequenceEqual(home.NearbyDrivers.Select(d => d.DistanceKm).OrderBy(x => x)));
        Assert.StartsWith("3 drivers within 3 km · closest", home.Find<TextBlock>("lblProximity").Text);

        var markers = home.Find<MapView>("mapView").Markers!;
        Assert.Single(markers, m => m.Kind == MapMarkerKind.Me);
        Assert.Single(markers, m => m.Kind == MapMarkerKind.Destination);
        Assert.Contains(markers, m => m.Kind == MapMarkerKind.Driver && m.Label == "Raka Wijaya");

        // The sample list includes a free ride.
        Assert.Contains(home.Find<ListBox>("lvRides").ItemsSource!.Cast<RideRow>(), r => r.Cost == "Free");
    }

    [AvaloniaFact]
    public async Task Passenger_BooksFreeRide_ThenCancels_Offline()
    {
        Offline("24/536741", "Passenger");
        var home = new HomeWindow();
        home.Show();
        home.Find<TextBox>("tbOrigin").Text = "Sendowo";
        home.Find<CheckBox>("chkBookFree").IsChecked = true;

        Assert.True(await home.BookRideAsync());
        Assert.True(home.Find<Border>("bdrBooking").IsVisible);
        Assert.Same(home.Find<TabItem>("tabMyTrip"), home.Find<TabControl>("tabResults").SelectedItem);
        Assert.Equal(0m, home.CurrentBooking!.Fare);
        Assert.Contains("free ride", home.Find<TextBlock>("lblBookingSubline").Text);
        Assert.Contains("Sendowo", home.Find<TextBlock>("lblBookingHeadline").Text);

        Assert.True(await home.CancelBookingAsync());
        Assert.False(home.Find<Border>("bdrBooking").IsVisible);
        Assert.Null(DemandLogic.OfflineMyBooking);
    }

    [AvaloniaFact]
    public async Task Driver_SeesDemand_GoesOnline_AcceptsNearestBooking_Offline()
    {
        Offline("24/536741", "Driver");
        var driver = new DriverWindow();
        driver.Show();

        Assert.Equal(3, driver.OpenBookings.Count);
        Assert.True(driver.Find<Border>("bdrBookingsBadge").IsVisible);
        Assert.Equal("6", driver.Find<TextBlock>("bdrBookingsBadgeText").Text); // 3 riders asking to join + 3 bookings
        Assert.StartsWith("3 riders are looking for a ride", driver.Find<TextBlock>("lblDemand").Text);

        driver.Find<TextBox>("tbDriverArea").Text = "Pogung Lor";
        Assert.True(await driver.SetOnlineAsync(true));
        Assert.Equal("Nadia Putri", driver.OpenBookings[0].PassengerName);
        Assert.InRange(driver.OpenBookings[0].DistanceKm, 0, 1);
        Assert.Contains("within 3 km of you", driver.Find<TextBlock>("lblDemand").Text);
        Assert.Contains(driver.Find<MapView>("mapDriver").Markers!, m => m.Kind == MapMarkerKind.Me);

        int tripsBefore = AppSession.DriverTrips.Count;
        Assert.True(await driver.AcceptBookingAsync(driver.OpenBookings[0]));
        Assert.Equal(2, driver.OpenBookings.Count);
        Assert.Equal(tripsBefore + 1, AppSession.DriverTrips.Count);
        var trip = AppSession.DriverTrips[^1];
        Assert.Equal("Pogung Dalangan", trip.Pickup);
        Assert.Equal("Rp 5.000", trip.Cost);
        var rider = AppSession.DriverRequests[0];
        Assert.Equal("Nadia Putri", rider.Passenger);
        Assert.True(rider.IsApproved);
        Assert.Same(driver.Find<TabItem>("tabTrips"), driver.Find<TabControl>("tabDriver").SelectedItem);
    }

    [AvaloniaFact]
    public void MapView_RendersOfflineSchematicWithMarkers()
    {
        var window = new Window { Width = 600, Height = 400 };
        var map = new MapView
        {
            Markers = new[]
            {
                new MapMarker(-7.7604, 110.3711, MapMarkerKind.Me, "You", "Pogung"),
                new MapMarker(-7.7653, 110.3725, MapMarkerKind.Destination, "FT"),
                new MapMarker(-7.7485, 110.3834, MapMarkerKind.Driver, "Satrio", "1.6 km"),
            },
            RadiusKm = 3,
        };
        window.Content = map;
        window.Show();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.InRange(map.LastZoom, 12, 16);
    }

    [AvaloniaFact]
    public void MapView_CanBeDraggedZoomedAndResized()
    {
        var window = new Window { Width = 400, Height = 800 };
        var map = new MapView
        {
            Height = 320,
            Markers = new[] { new MapMarker(-7.7604, 110.3711, MapMarkerKind.Me, "You", "Pogung") },
        };
        window.Content = new StackPanel { Children = { map } };
        window.Show();
        window.CaptureRenderedFrame();
        int fitted = map.LastZoom;
        Assert.False(map.IsMovedByUser);

        // Drag with the mouse.
        window.MouseDown(new Avalonia.Point(150, 150), Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Avalonia.Point(110, 190));
        window.MouseUp(new Avalonia.Point(110, 190), Avalonia.Input.MouseButton.Left);
        Assert.Equal(new Avalonia.Point(40, -40), map.Pan);

        // Zoom in with the wheel and the + button, out with -; pan scales with zoom.
        window.MouseWheel(new Avalonia.Point(150, 150), new Avalonia.Vector(0, 1));
        window.CaptureRenderedFrame();
        Assert.Equal(fitted + 1, map.LastZoom);
        Assert.Equal(new Avalonia.Point(80, -80), map.Pan);
        map.ZoomOut();
        window.CaptureRenderedFrame();
        Assert.Equal(fitted, map.LastZoom);

        // Drag the grip at the bottom to make it taller, within limits.
        double bottom = map.Bounds.Height - 6;
        window.MouseDown(new Avalonia.Point(200, bottom), Avalonia.Input.MouseButton.Left);
        window.MouseMove(new Avalonia.Point(200, bottom + 150));
        window.MouseUp(new Avalonia.Point(200, bottom + 150), Avalonia.Input.MouseButton.Left);
        Assert.Equal(470, map.Height);
        map.ResizeTo(5000);
        Assert.Equal(MapView.MaxMapHeight, map.Height);

        // New results frame the markers again.
        map.Markers = new[] { new MapMarker(-7.7653, 110.3725, MapMarkerKind.Me, "You") };
        Assert.False(map.IsMovedByUser);
        map.PanBy(10, 10);
        map.ResetView();
        Assert.False(map.IsMovedByUser);
    }

    [Fact]
    public void DemandRepository_BookAcceptAndPositions_Live()
    {
        string cs = Database.NormalizeConnectionString(
            Environment.GetEnvironmentVariable("BARENGIN_TEST_DB")
            ?? $"Host=localhost;Port=5432;Database=barengin;Username={Environment.UserName};Timeout=1");
        try
        {
            using var probe = new Npgsql.NpgsqlConnection(cs);
            probe.Open();
        }
        catch
        {
            Assert.Skip("Local PostgreSQL is not running; skipping live booking test.");
            return;
        }

        string? prevEnv = Environment.GetEnvironmentVariable("BARENGIN_DB");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string d1 = $"BDA/{suffix}", d2 = $"BDB/{suffix}", pax = $"BPX/{suffix}";
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            var users = AppDb.Users;
            var rides = AppDb.Rides;
            var demand = AppDb.Demand;
            rides.EnsureSeedData(Faculties.All);
            Assert.True(users.Register("Dewi Driver", $"bda.{suffix}@ugm.ac.id", $"086{suffix}", "pw123", d1, "Engineering (FT)", "Driver"));
            Assert.True(users.Register("Bima Driver", $"bdb.{suffix}@ugm.ac.id", $"087{suffix}", "pw123", d2, "Engineering (FT)", "Driver"));
            Assert.True(users.Register("Rina Rider", $"bpx.{suffix}@ugm.ac.id", $"088{suffix}", "pw123", pax, "MIPA", "Passenger"));

            // Driver shares where they are: shows on riders' maps.
            Assert.True(demand.SetDriverLocation(d1, "Pogung Lor"));
            Assert.Contains(demand.GetDriverPositions(), p => p.DriverNim == d1 && p.IsLive);
            Assert.True(demand.SetDriverLocation(d1, "Pogung Lor", isOnline: false));
            Assert.DoesNotContain(demand.GetDriverPositions(), p => p.DriverNim == d1);
            Assert.Equal(("Pogung Lor", false), demand.GetDriverLocation(d1));

            // Rider books a free ride; booking again replaces the first one.
            DateTime dep = DateTime.Today.AddDays(1).AddHours(7.5);
            int first = demand.CreateBooking(pax, "Sendowo", "MIPA", dep, 1, 3000m);
            int bookingId = demand.CreateBooking(pax, "Pogung Dalangan", "Engineering (FT)", dep, 2, 0m);
            Assert.True(first > 0 && bookingId > first);
            Assert.Equal("cancelled", demand.GetBooking(first)!.Status);
            var active = demand.GetActiveBooking(pax)!;
            Assert.Equal(bookingId, active.BookingId);
            Assert.Equal(0m, active.Fare);
            Assert.Contains(demand.GetOpenBookings(), b => b.BookingId == bookingId);

            // A rider cannot accept their own booking; the first driver wins, the second gets 0.
            Assert.Equal(0, demand.AcceptBooking(bookingId, pax));
            int rideId = demand.AcceptBooking(bookingId, d1);
            Assert.True(rideId > 0);
            Assert.Equal(0, demand.AcceptBooking(bookingId, d2));
            Assert.Null(demand.GetActiveBooking(pax));
            var matched = demand.GetBooking(bookingId)!;
            Assert.Equal("matched", matched.Status);
            Assert.Equal("Dewi Driver", matched.MatchedDriverName);
            Assert.DoesNotContain(demand.GetOpenBookings(), b => b.BookingId == bookingId);

            // The rider's My trip shows the accepted trip; the driver sees the ride with the rider approved.
            var trip = Assert.Single(rides.GetPassengerTrips(pax));
            Assert.Equal("accepted", trip.RequestStatus);
            Assert.Equal("Dewi Driver", trip.DriverName);
            Assert.Equal(0m, trip.CostPerSeat);
            var ride = Assert.Single(rides.GetDriverActiveRides(d1));
            Assert.Equal(2, ride.Seats); // placeholder car has 4 seats, 2 booked
            Assert.Equal("accepted", Assert.Single(rides.GetIncomingRequests(d1)).Status);

            // The accepted trip goes on like any other.
            Assert.True(rides.UpdateRideStatus(rideId, d1, "ongoing"));
            Assert.Contains(demand.GetDriverPositions(), p => p.DriverNim == d1 && !p.IsLive);
            Assert.False(demand.CancelBooking(bookingId, pax));
        }
        finally
        {
            try
            {
                using var conn = new Npgsql.NpgsqlConnection(cs);
                conn.Open();
                using var cmd = new Npgsql.NpgsqlCommand(@"
                    DELETE FROM ride_booking WHERE passenger_id IN (SELECT user_id FROM users WHERE ktm_number = @p);
                    DELETE FROM driver_location WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number IN (@a, @b));
                    DELETE FROM ride_request WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number IN (@a, @b));
                    DELETE FROM ride WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number IN (@a, @b));
                    DELETE FROM vehicle WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number IN (@a, @b));
                    DELETE FROM users WHERE ktm_number IN (@a, @b, @p);", conn);
                cmd.Parameters.AddWithValue("a", d1);
                cmd.Parameters.AddWithValue("b", d2);
                cmd.Parameters.AddWithValue("p", pax);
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

    [AvaloniaFact]
    public async Task BookingFlow_PassengerBooks_DriverAccepts_MyTripShowsAccepted_LiveUi()
    {
        string cs = Database.NormalizeConnectionString(
            Environment.GetEnvironmentVariable("BARENGIN_TEST_DB")
            ?? $"Host=localhost;Port=5432;Database=barengin;Username={Environment.UserName};Timeout=1");
        try
        {
            using var probe = new Npgsql.NpgsqlConnection(cs);
            probe.Open();
        }
        catch
        {
            Assert.Skip("Local PostgreSQL is not running; skipping live booking UI test.");
            return;
        }

        string? prevEnv = Environment.GetEnvironmentVariable("BARENGIN_DB");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string drv = $"UDR/{suffix}", pax = $"UPX/{suffix}";
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_DB", cs);
            AppDb.ResetAvailabilityCache();
            AppDb.Rides.EnsureSeedData(Faculties.All);
            Assert.True(AppDb.Users.Register("Uli Driver", $"udr.{suffix}@ugm.ac.id", $"089{suffix}", "pw123", drv, "Engineering (FT)", "Driver"));
            Assert.True(AppDb.Users.Register("Umar Rider", $"upx.{suffix}@ugm.ac.id", $"083{suffix}", "pw123", pax, "MIPA", "Passenger"));
            Assert.Equal("ok", AppDb.Rides.SaveDriverVehicle(drv, "Honda Jazz", "Blue", $"AB {suffix.Length}{new Random().Next(100, 999)} UX", 4));

            // Rider books a free ride from Pogung.
            AppSession.Reset();
            AppSession.SignIn(pax, "Passenger");
            var home = new HomeWindow();
            home.Show();
            home.Find<TextBox>("tbOrigin").Text = "Pogung Dalangan";
            home.Find<CheckBox>("chkBookFree").IsChecked = true;
            Assert.True(await home.BookRideAsync());
            Assert.True(home.Find<Border>("bdrBooking").IsVisible);
            int bookingId = home.CurrentBooking!.BookingId;

            // Driver goes online nearby and sees the booking with its distance.
            AppSession.Reset();
            AppSession.SignIn(drv, "Driver");
            var driver = new DriverWindow();
            driver.Show();
            driver.Find<TextBox>("tbDriverArea").Text = "Pogung Lor";
            Assert.True(await driver.SetOnlineAsync(true));
            var booking = Assert.Single(driver.OpenBookings, b => b.BookingId == bookingId);
            Assert.Equal("Free", booking.FareText);
            Assert.InRange(booking.DistanceKm, 0, 1);
            Assert.True(await driver.AcceptBookingAsync(booking));
            Assert.DoesNotContain(driver.OpenBookings, b => b.BookingId == bookingId);
            Assert.Contains(AppSession.DriverTrips, t => t.Pickup == "Pogung Dalangan" && t.Cost == "Free");
            Assert.Contains(AppSession.DriverRequests, r => r.PassengerNim == pax && r.IsApproved);

            // Back on the rider's screen the booking card is replaced by My trip: Accepted.
            AppSession.Reset();
            AppSession.SignIn(pax, "Passenger");
            home.RefreshBooking();
            Assert.False(home.Find<Border>("bdrBooking").IsVisible);
            Assert.True(home.Find<Border>("bdrMyTrip").IsVisible);
            Assert.Equal("Accepted", home.Find<TextBlock>("lblTripStatus").Text);
            Assert.Contains("Uli Driver", home.Find<TextBlock>("lblTripDriver").Text);

            // The rider now sees the driver on the map.
            home.UpdateMap("Pogung Dalangan", "Engineering (FT)");
            Assert.Contains(home.NearbyDrivers, d => d.Nim == drv && d.IsLive);
        }
        finally
        {
            try
            {
                using var conn = new Npgsql.NpgsqlConnection(cs);
                conn.Open();
                using var cmd = new Npgsql.NpgsqlCommand(@"
                    DELETE FROM ride_booking WHERE passenger_id IN (SELECT user_id FROM users WHERE ktm_number = @p);
                    DELETE FROM driver_location WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM ride_request WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number = @d);
                    DELETE FROM ride WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM vehicle WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM users WHERE ktm_number IN (@d, @p);", conn);
                cmd.Parameters.AddWithValue("d", drv);
                cmd.Parameters.AddWithValue("p", pax);
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Ignore cleanup errors.
            }

            Environment.SetEnvironmentVariable("BARENGIN_DB", prevEnv);
            AppDb.ResetAvailabilityCache();
            AppSession.Reset();
        }
    }

    /// <summary>Run with BARENGIN_DEMAND_SHOTS=&lt;folder&gt; to save screenshots of the new screens.</summary>
    [AvaloniaFact]
    public async Task CaptureDemandScreens()
    {
        string? dir = Environment.GetEnvironmentVariable("BARENGIN_DEMAND_SHOTS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(dir), "Set BARENGIN_DEMAND_SHOTS to a folder to capture screenshots.");
        Directory.CreateDirectory(dir!);

        void Shot(Window w, string name)
        {
            w.Layout();
            w.CaptureRenderedFrame()!.Save(Path.Combine(dir!, name + ".png"));
        }

        Offline("24/536741", "Passenger");
        AppSession.Name = "Altaf Parves";
        var home = new HomeWindow();
        home.Show();
        home.Find<TextBox>("tbOrigin").Text = "Pogung Dalangan";
        home.Click("btnFind");
        Shot(home, "home-rides");
        home.Find<TabControl>("tabResults").SelectedItem = home.Find<TabItem>("tabMap");
        Shot(home, "home-map");
        home.Find<CheckBox>("chkBookFree").IsChecked = true;
        await home.BookRideAsync();
        Shot(home, "home-booking");

        Offline("24/536741", "Driver");
        AppSession.Name = "Satrio";
        var driver = new DriverWindow();
        driver.Show();
        driver.Find<TabControl>("tabDriver").SelectedItem = driver.Find<TabItem>("tabBookings");
        driver.Find<TextBox>("tbDriverArea").Text = "Pogung Lor";
        await driver.SetOnlineAsync(true);
        driver.Find<CheckBox>("chkFree").IsChecked = true;
        Shot(driver, "driver-bookings");
        driver.Find<TabControl>("tabDriver").SelectedItem = driver.Find<TabItem>("tabDriverMap");
        Shot(driver, "driver-map");
        await driver.AcceptBookingAsync(driver.OpenBookings[0]);
        Shot(driver, "driver-accepted");
    }
}
