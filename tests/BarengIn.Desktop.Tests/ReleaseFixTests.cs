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

        DateTime departure = DateTime.Today.AddHours(8);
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
}
