using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Domain;
using BarengIn.Domain.ValueObjects;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Views;

public partial class HomeWindow : Window
{
    private CancellationTokenSource? routeCts;
    private CancellationTokenSource? suggestCts;
    private bool suppressSuggestions;
    private readonly DispatcherTimer tripPoll;
    private MyTrip? currentTrip;
    private int nextOfflineRequestId = -1;

    public HomeWindow()
    {
        InitializeComponent();
        lblWelcome.Text = "Hi, " + AppSession.Name + " (" + AppSession.Role + ")";
        cbFaculty.ItemsSource = Faculties.All;
        cbFaculty.SelectedItem = AppSession.Faculty;
        RefreshApprovedCo2FromDb();
        UpdateCo2Label();
        if (!AppDb.IsAvailable)
        {
            lblRouteInfo.Text = AppDb.StatusText;
        }

        RefreshMyTrip();

        // Keep "My trip" live while the window is open, so the rider sees Accepted / On the way without clicking.
        tripPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        tripPoll.Tick += (_, _) =>
        {
            if (AppDb.IsAvailable && currentTrip is { IsActive: true })
            {
                RefreshMyTrip();
            }
        };
        tripPoll.Start();
    }

    /// <summary>The trip currently shown on the "My trip" card, or null when the card is hidden.</summary>
    public MyTrip? CurrentTrip => currentTrip;

    /// <summary>Reloads the passenger's latest request and redraws the "My trip" card.</summary>
    public void RefreshMyTrip()
    {
        List<MyTrip> all = AppSession.PassengerTrips;
        if (AppDb.IsAvailable && !string.IsNullOrWhiteSpace(AppSession.Nim))
        {
            try
            {
                all = AppDb.Rides.GetPassengerTrips(AppSession.Nim).Select(MyTrip.FromRecord).ToList();
            }
            catch
            {
                // Keep showing the last known trip if the database is unreachable.
                ShowTrip(currentTrip);
                return;
            }
        }

        var visible = all.Where(t => !AppSession.DismissedTrips.Contains(t.RequestId)).ToList();
        ShowTrip(MyTrip.PickCurrent(visible));
        RefreshApprovedCo2FromDb();
        UpdateCo2Label();
    }

    private void ShowTrip(MyTrip? trip)
    {
        currentTrip = trip;
        bdrMyTrip.IsVisible = trip is not null;
        if (trip is null)
        {
            return;
        }

        lblTripStatus.Text = trip.StatusText;
        bdrTripStatus.Classes.Set("pending", trip.Step == 0 || trip.Step == 2);
        bdrTripStatus.Classes.Set("rejected", trip.Step < 0);
        lblTripHeadline.Text = trip.Headline;
        lblTripSubline.Text = trip.Subline;

        int step = trip.Step;
        var dots = new[] { dotStep0, dotStep1, dotStep2, dotStep3 };
        var lines = new[] { lineStep1, lineStep2, lineStep3 };
        var labels = new[] { lblStep0, lblStep1, lblStep2, lblStep3 };
        for (int i = 0; i < dots.Length; i++)
        {
            bool reached = step >= i;
            bool isCurrent = step == i && step < 3;
            dots[i].Classes.Set("done", reached && !isCurrent);
            dots[i].Classes.Set("current", isCurrent);
            dots[i].Classes.Set("stopped", step < 0 && i == 1);
            labels[i].Classes.Set("done", reached || (step < 0 && i <= 1));
        }

        for (int i = 0; i < lines.Length; i++)
        {
            lines[i].Classes.Set("done", step >= i + 1);
        }

        labels[1].Text = step < 0 ? (trip.IsCancelled ? "Cancelled" : "Declined") : "Accepted";

        lblTripInitials.Text = Display.Initials(trip.DriverName);
        lblTripDriver.Text = trip.DriverName;
        lblTripVehicle.Text = trip.VehicleText + " · to " + trip.Destination;
        lblTripPhone.Text = trip.ShowContact && !string.IsNullOrWhiteSpace(trip.DriverPhone)
            ? "Contact: " + trip.DriverPhone
            : "Contact shared after the driver accepts";
        lblTripPlate.Text = string.IsNullOrWhiteSpace(trip.PlateNumber) ? "-" : trip.PlateNumber;
        bdrPlate.IsVisible = !string.IsNullOrWhiteSpace(trip.PlateNumber);
        lblTripFare.Text = trip.CostText + " · " + trip.Departs;

        pnlRate.IsVisible = trip.CanRate;
        lblRatePrompt.Text = $"How was your ride with {trip.DriverName}?";
        lblRated.IsVisible = trip.IsCompleted && trip.MyRating is not null;
        lblRated.Text = trip.MyRating is int score
            ? $"You rated {trip.DriverName} {score} star{(score == 1 ? "" : "s")}. Thanks for riding together."
            : "";
        SetStars(trip.MyRating ?? 0);

        btnTripRefresh.IsVisible = trip.IsActive;
        btnTripDismiss.IsVisible = !trip.IsActive;
    }

    private void SetStars(int score)
    {
        var stars = new[] { btnRate1, btnRate2, btnRate3, btnRate4, btnRate5 };
        for (int i = 0; i < stars.Length; i++)
        {
            stars[i].Classes.Set("lit", i < score);
        }
    }

    private void btnTripRefresh_Click(object? sender, RoutedEventArgs e)
    {
        RefreshMyTrip();
    }

    private void btnTripDismiss_Click(object? sender, RoutedEventArgs e)
    {
        if (currentTrip is not null)
        {
            AppSession.DismissedTrips.Add(currentTrip.RequestId);
        }

        RefreshMyTrip();
    }

    private async void btnRate_Click(object? sender, RoutedEventArgs e)
    {
        if (currentTrip is not { CanRate: true } trip || sender is not Button { Tag: string tag } || !int.TryParse(tag, out int score))
        {
            return;
        }

        await RateCurrentTripAsync(trip, score);
    }

    /// <summary>Saves the passenger's 1 to 5 rating for the driver of a completed trip.</summary>
    public async Task<bool> RateCurrentTripAsync(MyTrip trip, int score)
    {
        if (AppDb.IsAvailable && trip.RequestId > 0)
        {
            try
            {
                AppDb.Rides.RateDriver(trip.RideId, AppSession.Nim, score);
            }
            catch
            {
                await MessageBox.Show(this, "Could not save your rating. Check your connection and try again.");
                return false;
            }
        }

        trip.MyRating = score;
        ShowTrip(trip);
        return true;
    }

    private void RefreshApprovedCo2FromDb()
    {
        if (AppDb.IsAvailable && !string.IsNullOrWhiteSpace(AppSession.Nim))
        {
            try
            {
                AppSession.Co2Saved = AppDb.Rides.GetApprovedPassengerCo2Saved(AppSession.Nim);
            }
            catch
            {
                // Keep current Co2Saved if DB lookup fails.
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        tripPoll.Stop();
        CancelAndClear(ref routeCts);
        CancelAndClear(ref suggestCts);
        base.OnClosed(e);
    }

    private static void CancelAndClear(ref CancellationTokenSource? target)
    {
        var old = Interlocked.Exchange(ref target, null);
        if (old is null)
        {
            return;
        }

        try
        {
            old.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            old.Dispose();
        }
    }

    private async void tbOrigin_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (suppressSuggestions)
        {
            return;
        }

        string query = (tbOrigin.Text ?? "").Trim();
        if (query.Length == 0)
        {
            bdrSuggestions.IsVisible = false;
            lvSuggestions.ItemsSource = null;
            return;
        }

        var localMatches = RouteApiService.SearchLocalPlaceSuggestions(query, maxResults: 5);
        lvSuggestions.ItemsSource = localMatches;
        bdrSuggestions.IsVisible = localMatches.Count > 0;

        CancelAndClear(ref suggestCts);
        if (query.Length < 3)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        suggestCts = cts;
        try
        {
            await Task.Delay(250, cts.Token);
            var suggestions = await AppDb.PlaceSuggester(query, cts.Token);
            if (!cts.IsCancellationRequested && ReferenceEquals(suggestCts, cts))
            {
                lvSuggestions.ItemsSource = suggestions;
                bdrSuggestions.IsVisible = suggestions.Count > 0;
            }
        }
        catch
        {
            // Ignore cancellation or network errors during live typing.
        }
    }

    private async void lvSuggestions_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (lvSuggestions.SelectedItem is not PlaceSuggestion selected)
        {
            return;
        }

        CancelAndClear(ref suggestCts);

        suppressSuggestions = true;
        tbOrigin.Text = selected.Title;
        bdrSuggestions.IsVisible = false;
        lvSuggestions.SelectedItem = null;
        Dispatcher.UIThread.Post(() =>
        {
            bdrSuggestions.IsVisible = false;
            suppressSuggestions = false;
        });

        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        await UpdateRoutePreviewAsync(selected.Title, faculty);
    }

    private void UpdateCo2Label()
    {
        lblCo2.Text = Display.Co2(AppSession.Co2Saved);
    }

    private async void btnFind_Click(object? sender, RoutedEventArgs e)
    {
        CancelAndClear(ref suggestCts);
        bdrSuggestions.IsVisible = false;
        string origin = (tbOrigin.Text ?? "").Trim();
        if (origin == "")
        {
            await MessageBox.Show(this, "Please enter your pickup area.");
            return;
        }

        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        bool populatedFromDb = false;
        if (AppDb.IsAvailable)
        {
            try
            {
                var dbRides = AppDb.Rides.FindRidesWithOriginAndProfile(faculty, origin)
                    .Select(r => new RideRow(
                        r.DriverName,
                        r.Faculty,
                        r.Departs,
                        r.Seats,
                        Display.Rupiah((int)r.Cost),
                        r.RideId,
                        r.Origin,
                        r.DriverNim,
                        r.DriverHobbies,
                        r.DriverBio))
                    .ToList();
                lvRides.ItemsSource = dbRides;
                populatedFromDb = true;
            }
            catch
            {
                populatedFromDb = false;
            }
        }

        if (!populatedFromDb)
        {
            lvRides.ItemsSource = RideLogic.Find(faculty, dtpTime.SelectedTime ?? TimeSpan.Zero);
        }

        UpdateResultsHeader(faculty);

        RefreshApprovedCo2FromDb();
        UpdateCo2Label();
        await UpdateRoutePreviewAsync(origin, faculty);
    }

    private void UpdateResultsHeader(string faculty)
    {
        int count = (lvRides.ItemsSource as System.Collections.IEnumerable)?.Cast<object>().Count() ?? 0;
        string classTime = (dtpTime.SelectedTime ?? TimeSpan.Zero).ToString(@"hh\:mm");
        lblResultsTitle.Text = count == 1 ? $"1 ride to {faculty}" : $"{count} rides to {faculty}";
        lblResultsHint.Text = $"Leaving in time for your {classTime} class · verified UGM drivers only";
        lblNoRides.IsVisible = count == 0;
        lblSelectedRide.Text = count == 0
            ? "No rides to request yet."
            : "Pick a ride card above, then request a seat.";
    }

    private void lvRides_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (lvRides.SelectedItem is RideRow ride)
        {
            lblSelectedRide.Text = $"{ride.Driver} · {ride.Pickup} · departs {ride.Departs} · {ride.Cost} per seat";
        }
    }

    private async Task UpdateRoutePreviewAsync(string origin, string faculty)
    {
        CancelAndClear(ref routeCts);
        var cts = new CancellationTokenSource();
        routeCts = cts;

        lblRouteInfo.Text = "Checking route...";
        try
        {
            RouteEstimate estimate = await AppDb.RouteEstimator(origin, faculty, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(routeCts, cts))
            {
                return;
            }

            string prefix = estimate.IsLiveApi ? "Route: " : "Fallback: ";
            lblRouteInfo.Text = prefix + estimate.SummaryText;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer search or window closure.
        }
        catch
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(routeCts, cts))
            {
                lblRouteInfo.Text = "Fallback: " + RouteApiService.CreateFallbackEstimate().SummaryText;
            }
        }
    }

    private async void btnRequest_Click(object? sender, RoutedEventArgs e)
    {
        if (lvRides.SelectedItem is not RideRow ride)
        {
            await MessageBox.Show(this, "Please select a ride first.");
            return;
        }

        if (ride.HasNim && string.Equals(ride.DriverNim, AppSession.Nim, StringComparison.OrdinalIgnoreCase))
        {
            await MessageBox.Show(this, "This is your own trip. Log in with a passenger account to request a seat.");
            return;
        }

        string pickup = string.IsNullOrWhiteSpace(tbOrigin.Text) ? "Jakal Km 5" : tbOrigin.Text!.Trim();
        if (AppSession.CurrentUser is Passenger passenger)
        {
            var req = new RideRequest(Guid.NewGuid(), passenger.UserId, pickup, new GeoPoint(-7.75, 110.38), "Joining ride");
            passenger.RecordSubmittedRequest(req);
        }

        if (AppDb.IsAvailable && ride.RideId > 0)
        {
            try
            {
                if (AppDb.Rides.InsertRequest(ride.RideId, AppSession.Nim, pickup) <= 0)
                {
                    await MessageBox.Show(this, "Could not send the request. The driver may have already left, or this is your own trip. Search again to see open rides.");
                    return;
                }
            }
            catch (Exception ex)
            {
                await MessageBox.Show(this, "Could not reach the database, so the request was not sent. Check your internet connection and try again.\n\n" + ex.Message);
                return;
            }

            RefreshApprovedCo2FromDb();
        }
        else
        {
            AppSession.PassengerTrips.Insert(0, new MyTrip
            {
                RequestId = nextOfflineRequestId--,
                RideId = ride.RideId,
                DriverName = ride.Driver,
                PickupAddress = pickup,
                Destination = ride.Faculty,
                Departs = ride.Departs,
                CostText = ride.Cost,
            });
        }

        // CO2 is never added on request: it only counts once the driver completes the trip.
        UpdateCo2Label();
        RefreshMyTrip();
        lblSelectedRide.Text = "Request sent to " + ride.Driver + ". Follow it in My trip above.";
    }

    private void btnProfile_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Go<ProfileWindow>(this);
    }

    private void btnLogout_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Logout(this);
    }
}
