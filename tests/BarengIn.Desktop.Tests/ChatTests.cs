using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class ChatTests
{
    private const string OfflineDb = "Host=localhost;Port=5432;Database=barengin;Username=postgres;Password=PASSWORDHERE";

    [AvaloniaFact]
    public void Passenger_MessagesDriverAfterAccept_Offline()
    {
        Environment.SetEnvironmentVariable("BARENGIN_DB", OfflineDb);
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.Name = "Vino";
        AppSession.SignIn("24/520001/TK/59001", "Passenger");
        var home = new HomeWindow();
        home.Show();
        home.Find<TextBox>("tbOrigin").Text = "Jakal Km 5";
        home.Click("btnFind");
        home.Find<ListBox>("lvRides").SelectedIndex = 0;
        home.Click("btnRequest");

        // No chat until the driver accepts.
        Assert.False(home.Find<Button>("btnMessageDriver").IsVisible);
        Assert.Null(home.OpenDriverChat());

        var trip = Assert.Single(AppSession.PassengerTrips);
        trip.RequestStatus = "accepted";
        home.RefreshMyTrip();
        Assert.True(home.Find<Button>("btnMessageDriver").IsVisible);

        var chat = Assert.IsType<ChatWindow>(home.OpenDriverChat());
        Assert.True(chat.Find<StackPanel>("pnlEmpty").IsVisible);
        chat.Find<TextBox>("tbMessage").Text = "   ";
        Assert.False(chat.SendCurrent());
        chat.Find<TextBox>("tbMessage").Text = "I'm at the Pogung gate";
        Assert.True(chat.SendCurrent());
        Assert.Equal("", chat.Find<TextBox>("tbMessage").Text);
        var bubble = Assert.Single(chat.Messages);
        Assert.True(bubble.IsMine);
        Assert.Equal("I'm at the Pogung gate", bubble.Body);
        Assert.False(chat.Find<StackPanel>("pnlEmpty").IsVisible);
        chat.Close();
    }

    [AvaloniaFact]
    public void Driver_OpensTripChat_FromTripCard_Offline()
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

        var trip = Assert.Single(driver.Find<ListBox>("lvTrips").ItemsSource!.Cast<TripRow>());
        var chat = driver.OpenTripChat(trip);
        Assert.Equal("Seturan to " + trip.Faculty, chat.Find<TextBlock>("lblChatTitle").Text);
        chat.Close();
    }

    [Fact]
    public void MessageRepository_OnlyTripMembersCanChat_Live()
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
            Assert.Skip("Local PostgreSQL is not running; skipping live chat test.");
            return;
        }

        string suffix = Guid.NewGuid().ToString("N")[..6];
        string driverNim = $"CDR/{suffix}";
        string paxNim = $"CPX/{suffix}";
        string otherNim = $"COT/{suffix}";
        var db = new BarengIn.Infrastructure.Persistence.Database(cs);
        var users = new BarengIn.Infrastructure.Persistence.UserRepository(db);
        var rides = new BarengIn.Infrastructure.Persistence.RideRepository(db);
        var messages = new BarengIn.Infrastructure.Persistence.MessageRepository(db);
        try
        {
            rides.EnsureSeedData(Faculties.All);
            Assert.True(users.Register("Cahya Driver", $"cdr.{suffix}@ugm.ac.id", $"086{suffix}", "pw123", driverNim, "Engineering (FT)", "Passenger"));
            Assert.True(users.Register("Citra Rider", $"cpx.{suffix}@ugm.ac.id", $"087{suffix}", "pw123", paxNim, "MIPA", "Passenger"));
            Assert.True(users.Register("Candra Other", $"cot.{suffix}@ugm.ac.id", $"088{suffix}", "pw123", otherNim, "MIPA", "Passenger"));

            // Registered as a rider, but the same account can drive once both roles exist.
            users.EnsureRiderAndDriver(driverNim);
            int rideId = rides.InsertRide(driverNim, "Seturan", "Engineering (FT)", DateTime.Today.AddDays(1).AddHours(8), 2, 6000m);
            Assert.True(rideId > 0);
            int requestId = rides.InsertRequest(rideId, paxNim, "Pogung");

            Assert.True(messages.CanChat(rideId, driverNim));
            Assert.False(messages.CanChat(rideId, paxNim)); // not accepted yet
            Assert.False(messages.Send(rideId, paxNim, "hello?"));

            Assert.True(rides.ApproveRequest(requestId));
            Assert.True(messages.Send(rideId, paxNim, "On my way to Pogung"));
            Assert.True(messages.Send(rideId, driverNim, "See you at 7:50"));
            Assert.False(messages.Send(rideId, driverNim, "   "));
            Assert.False(messages.Send(rideId, otherNim, "can I join?"));
            Assert.Empty(messages.GetMessages(rideId, otherNim));

            var thread = messages.GetMessages(rideId, paxNim);
            Assert.Equal(new[] { "On my way to Pogung", "See you at 7:50" }, thread.Select(m => m.Body));
            Assert.Equal("Cahya Driver", thread[1].SenderName);
        }
        finally
        {
            try
            {
                using var conn = new Npgsql.NpgsqlConnection(cs);
                conn.Open();
                using var cmd = new Npgsql.NpgsqlCommand(@"
                    DELETE FROM ride_message WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number = @d);
                    DELETE FROM ride_request WHERE ride_id IN (SELECT ride_id FROM ride r JOIN users u ON u.user_id = r.driver_id WHERE u.ktm_number = @d);
                    DELETE FROM ride WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM vehicle WHERE driver_id IN (SELECT user_id FROM users WHERE ktm_number = @d);
                    DELETE FROM users WHERE ktm_number IN (@d, @p, @o);", conn);
                cmd.Parameters.AddWithValue("d", driverNim);
                cmd.Parameters.AddWithValue("p", paxNim);
                cmd.Parameters.AddWithValue("o", otherNim);
                cmd.ExecuteNonQuery();
            }
            catch
            {
                // Ignore cleanup errors.
            }
        }
    }
}

public class GoogleMapsConfigTests
{
    [Fact]
    public void DotEnv_ProvidesMapsKey_AndGoogleResponsesParse()
    {
        string root = Path.Combine(Path.GetTempPath(), "barengin-env-" + Guid.NewGuid().ToString("N"));
        string nested = Path.Combine(root, "src", "app");
        Directory.CreateDirectory(nested);
        try
        {
            File.WriteAllText(Path.Combine(root, ".env.local"), "# local\nBARENGIN_DB=Host=x\nexport BARENGIN_GOOGLE_MAPS_KEY=\"abc123\"\n");
            Assert.Equal("abc123", AppDb.TryLoadDotEnvValue(AppDb.GoogleMapsKeyName, nested));
            Assert.Null(AppDb.TryLoadDotEnvValue("NOPE_KEY", nested));
        }
        finally
        {
            Directory.Delete(root, true);
        }

        var places = BarengIn.Infrastructure.Services.RouteApiService.ParseGooglePlaces(
            "{\"places\":[{\"displayName\":{\"text\":\"Pogung Dalangan\"},\"formattedAddress\":\"Sinduadi, Sleman\",\"location\":{\"latitude\":-7.7604,\"longitude\":110.3711}},{\"displayName\":{\"text\":\"No location\"}}]}");
        var p = Assert.Single(places);
        Assert.Equal("Pogung Dalangan", p.Title);
        Assert.Equal(-7.7604, p.Lat, 4);

        var geo = BarengIn.Infrastructure.Services.RouteApiService.ParseGoogleGeocode(
            "{\"results\":[{\"geometry\":{\"location\":{\"lat\":-7.77,\"lng\":110.41}}}],\"status\":\"OK\"}");
        Assert.Equal((-7.77, 110.41), geo);
        Assert.Null(BarengIn.Infrastructure.Services.RouteApiService.ParseGoogleGeocode("{\"results\":[],\"status\":\"ZERO_RESULTS\"}"));
        Assert.Empty(BarengIn.Infrastructure.Services.RouteApiService.ParseGooglePlaces("not json"));
    }
}
