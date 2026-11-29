using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BarengIn.Desktop.Controls;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Domain;
using BarengIn.Domain.ValueObjects;
using BarengIn.Infrastructure.Persistence;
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
    private readonly DispatcherTimer bookingPoll;
    private MyBooking? currentBooking;
    private List<NearbyDriverItem> nearbyDrivers = new();

    public HomeWindow()
    {
        InitializeComponent();
        lblWelcome.Text = "Hi, " + AppSession.Name + " (" + AppSession.Role + ")";
        cbFaculty.ItemsSource = Faculties.All;
        cbFaculty.SelectedItem = AppSession.Faculty;
        cbBookFaculty.ItemsSource = Faculties.All;
        cbBookFaculty.SelectedItem = AppSession.Faculty;

        // The booking card follows the search above until the rider changes it there.
        cbFaculty.SelectionChanged += (_, _) => cbBookFaculty.SelectedItem = cbFaculty.SelectedItem;
        dtpTime.SelectedTimeChanged += (_, _) =>
        {
            if (dtpTime.SelectedTime is { } t)
            {
                tpBookTime.SelectedTime = t - TimeSpan.FromMinutes(30);
            }
        };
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

        RefreshBooking();
        UpdateMap(null, AppSession.Faculty);

        // While a booking is searching, check every 10 s whether a driver accepted it.
        bookingPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        bookingPoll.Tick += (_, _) =>
        {
            if (AppDb.IsAvailable && currentBooking is not null)
            {
                RefreshBooking();
            }
        };
        bookingPoll.Start();
    }

    /// <summary>The booking shown on the "Finding a driver" card, or null when there is none.</summary>
    public MyBooking? CurrentBooking => currentBooking;

    /// <summary>Drivers currently listed under "Drivers nearby", nearest first.</summary>
    public IReadOnlyList<NearbyDriverItem> NearbyDrivers => nearbyDrivers;

    private static string ShortPlace(string name)
    {
        int open = name.IndexOf('(');
        int close = name.IndexOf(')');
        if (open >= 0 && close > open)
        {
            return name[(open + 1)..close];
        }

        return name.Length > 22 ? name[..22] + "…" : name;
    }

    /// <summary>
    /// Redraws the map: the rider's pickup with a 3 km "nearby" circle, the destination, and drivers
    /// sorted by distance in the list next to it.
    /// </summary>
    public void UpdateMap(string? origin, string faculty)
    {
        var positions = DemandLogic.DriverPositions();
        var dest = RouteApiService.GetFacultyCoordinates(faculty);
        var markers = new List<MapMarker> { new(dest.Lat, dest.Lon, MapMarkerKind.Destination, ShortPlace(faculty)) };

        if (string.IsNullOrWhiteSpace(origin))
        {
            nearbyDrivers = DemandLogic.NearbyDrivers(dest.Lat, dest.Lon, positions, AppSession.Nim);
            lblProximity.Text = "Enter your pickup area and press Find rides to see drivers near you.";
            mapView.RadiusKm = 0;
        }
        else
        {
            var me = RouteApiService.ResolveAreaCoordinates(origin);
            nearbyDrivers = DemandLogic.NearbyDrivers(me.Lat, me.Lon, positions, AppSession.Nim);
            markers.Add(new MapMarker(me.Lat, me.Lon, MapMarkerKind.Me, "You", ShortPlace(origin)));
            lblProximity.Text = DemandLogic.ProximitySummary(nearbyDrivers);
            mapView.RadiusKm = DemandLogic.NearbyRadiusKm;
        }

        // Only drivers reasonably close go on the map, so it stays zoomed in on the rider.
        markers.AddRange(nearbyDrivers
            .Where(d => string.IsNullOrWhiteSpace(origin) || d.DistanceKm <= DemandLogic.NearbyRadiusKm)
            .Take(8)
            .Select(d => new MapMarker(d.Lat, d.Lon, MapMarkerKind.Driver, d.Name,
                string.IsNullOrWhiteSpace(origin) ? "" : GeoMath.DistanceText(d.DistanceKm))));
        mapView.Markers = markers;
        lvNearby.ItemsSource = nearbyDrivers;
        if (currentBooking is not null)
        {
            lblBookingNearby.Text = DemandLogic.ProximitySummary(nearbyDrivers);
        }
    }

    private void chkBookFree_Changed(object? sender, RoutedEventArgs e)
    {
        bool free = chkBookFree.IsChecked == true;
        nudOffer.IsEnabled = !free;
        if (free)
        {
            nudOffer.Value = 0;
        }
        else if ((nudOffer.Value ?? 0) == 0)
        {
            nudOffer.Value = 5000;
        }
    }

    private async void btnBook_Click(object? sender, RoutedEventArgs e)
    {
        await BookRideAsync();
    }

    /// <summary>
    /// Sends an on-demand booking: drivers nearby see it under "Ride bookings" and the first to accept
    /// gets a trip with this rider already on it.
    /// </summary>
    public async Task<bool> BookRideAsync()
    {
        CancelAndClear(ref suggestCts);
        bdrSuggestions.IsVisible = false;
        // The booking card has its own pickup, destination and time; they start from the search above.
        string origin = (tbBookPickup.Text ?? "").Trim();
        if (origin == "")
        {
            origin = (tbOrigin.Text ?? "").Trim();
        }

        if (origin == "")
        {
            await MessageBox.Show(this, "Please enter where you want to be picked up.");
            return false;
        }

        if (!await EnsureVerifiedAsync())
        {
            return false;
        }

        string faculty = cbBookFaculty.SelectedItem as string ?? cbFaculty.SelectedItem as string ?? Faculties.All[0];
        TimeSpan pickupTime = tpBookTime.SelectedTime
            ?? (dtpTime.SelectedTime ?? TimeSpan.FromHours(8)) - TimeSpan.FromMinutes(30);
        DateTime departure = DemandLogic.NextDeparture(pickupTime);
        int seats = (int)(nudBookSeats.Value ?? 1);
        decimal fare = chkBookFree.IsChecked == true ? 0 : nudOffer.Value ?? 0;

        if (AppDb.IsAvailable)
        {
            try
            {
                if (AppDb.Demand.CreateBooking(AppSession.Nim, origin, faculty, departure, seats, fare) <= 0)
                {
                    await MessageBox.Show(this, "Could not send the booking. Please log in again and retry.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                await MessageBox.Show(this, "Could not reach the database, so the booking was not sent. Check your internet connection and try again.\n\n" + ex.Message);
                return false;
            }

            RefreshBooking();
        }
        else
        {
            ShowBooking(DemandLogic.CreateOfflineBooking(origin, faculty, departure, seats, fare));
        }

        UpdateMap(origin, faculty);
        tabResults.SelectedItem = tabMyTrip;
        return true;
    }

    /// <summary>Reloads the rider's open booking. When a driver has accepted it, the My trip card takes over.</summary>
    public void RefreshBooking()
    {
        MyBooking? booking = DemandLogic.OfflineMyBooking;
        if (AppDb.IsAvailable && !string.IsNullOrWhiteSpace(AppSession.Nim))
        {
            try
            {
                var rec = AppDb.Demand.GetActiveBooking(AppSession.Nim);
                booking = rec is null ? null : new MyBooking
                {
                    BookingId = rec.BookingId,
                    Pickup = rec.PickupAddress,
                    Faculty = rec.Faculty,
                    Departure = rec.Departure,
                    Seats = rec.Seats,
                    Fare = rec.Fare,
                };
            }
            catch
            {
                return;
            }
        }

        bool wasSearching = currentBooking is not null;
        ShowBooking(booking);
        if (wasSearching && booking is null)
        {
            // Accepted (or cancelled elsewhere): show the trip a driver created for it.
            RefreshMyTrip();
        }
    }

    private void ShowBooking(MyBooking? booking)
    {
        currentBooking = booking;
        bdrBooking.IsVisible = booking is not null;
        UpdateNoTrip();
        if (booking is null)
        {
            return;
        }

        lblBookingHeadline.Text = "Looking for a driver near " + booking.Pickup;
        lblBookingSubline.Text = string.Join(" · ", new[]
        {
            "to " + booking.Faculty,
            "pickup " + RideRepository.FormatDeparture(booking.Departure),
            booking.Seats == 1 ? "1 seat" : booking.Seats + " seats",
            booking.Fare <= 0 ? "free ride" : booking.FareText + " per seat",
        });
        lblBookingNearby.Text = DemandLogic.ProximitySummary(nearbyDrivers);
    }

    private void btnBookingRefresh_Click(object? sender, RoutedEventArgs e)
    {
        RefreshBooking();
        UpdateMap(currentBooking?.Pickup ?? tbOrigin.Text, currentBooking?.Faculty ?? (cbFaculty.SelectedItem as string ?? Faculties.All[0]));
    }

    private async void btnCancelBooking_Click(object? sender, RoutedEventArgs e)
    {
        await CancelBookingAsync();
    }

    public async Task<bool> CancelBookingAsync()
    {
        if (currentBooking is null)
        {
            return false;
        }

        if (AppDb.IsAvailable)
        {
            try
            {
                AppDb.Demand.CancelBooking(currentBooking.BookingId, AppSession.Nim);
            }
            catch
            {
                await MessageBox.Show(this, "Could not reach the database, so the booking was not cancelled. Try again.");
                return false;
            }
        }
        else
        {
            DemandLogic.OfflineMyBooking = null;
        }

        currentBooking = null;
        ShowBooking(null);
        return true;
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
        ShowActivity(all);
        RefreshApprovedCo2FromDb();
        UpdateCo2Label();
    }

    /// <summary>Fills the Activity tab and the "current trip" banner on the Ride screen.</summary>
    private void ShowActivity(IReadOnlyList<MyTrip> all)
    {
        var items = MyTrip.ForActivity(all);
        lvActivity.ItemsSource = items;
        bdrNoActivity.IsVisible = items.Count == 0;
        lvActivity.IsVisible = items.Count > 0;
        int active = items.Count(t => t.IsActive);
        lblActivitySummary.Text = items.Count == 0
            ? "Your rides, current and past"
            : $"{active} current · {items.Count - active} past";

        var current = items.FirstOrDefault(t => t.IsActive);
        btnCurrentTrip.IsVisible = current is not null;
        if (current is not null)
        {
            lblCurrentTripTitle.Text = current.StatusText + ": to " + current.Destination;
            lblCurrentTripLine.Text = "Pickup " + current.PickupAddress + " · " + current.Departs;
        }
    }

    /// <summary>Opens the trip chat with the driver of the trip on the My trip card.</summary>
    public ChatWindow? OpenDriverChat()
    {
        if (currentTrip is not { ShowContact: true } trip)
        {
            return null;
        }

        var chat = new ChatWindow(trip.RideId, trip.DriverName, trip.VehicleText + " · " + trip.Departs);
        chat.Show();
        return chat;
    }

    /// <summary>Shows one ride from Activity on the My trip screen.</summary>
    public void OpenActivityTrip(MyTrip trip)
    {
        ShowTrip(trip);
        tabResults.SelectedItem = tabMyTrip;
    }

    private void lvActivity_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (lvActivity.SelectedItem is MyTrip trip)
        {
            lvActivity.SelectedItem = null;
            OpenActivityTrip(trip);
        }
    }

    private void btnReportDriver_Click(object? sender, RoutedEventArgs e)
    {
        if (currentTrip is { } trip)
        {
            new ReportWindow(trip.DriverNim, trip.DriverName, trip.RideId).Show();
        }
    }

    private void btnMessageDriver_Click(object? sender, RoutedEventArgs e) => OpenDriverChat();

    private void btnSettings_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Go<SettingsWindow>(this);
    }

    private void btnCurrentTrip_Click(object? sender, RoutedEventArgs e)
    {
        tabResults.SelectedItem = tabMyTrip;
    }

    private void ShowTrip(MyTrip? trip)
    {
        currentTrip = trip;
        bdrMyTrip.IsVisible = trip is not null;
        UpdateNoTrip();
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
        btnMessageDriver.IsVisible = trip.ShowContact;
        btnReportDriver.IsVisible = trip.IsAccepted && !string.IsNullOrWhiteSpace(trip.DriverNim);
        lblMessageDriver.Text = "Message " + trip.DriverName;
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
        bookingPoll.Stop();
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

    private string lastSyncedPickup = "";

    private async void tbOrigin_TextChanged(object? sender, TextChangedEventArgs e)
    {
        string typed = tbOrigin.Text ?? "";
        if ((tbBookPickup.Text ?? "") == lastSyncedPickup)
        {
            tbBookPickup.Text = typed;
        }

        lastSyncedPickup = typed;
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
        UpdateMap(selected.Title, faculty);
        await UpdateRoutePreviewAsync(selected.Title, faculty);
    }

    /// <summary>The My trip tab shows an empty state until there is a booking or a trip to follow.</summary>
    private void UpdateNoTrip()
    {
        bdrNoTrip.IsVisible = !bdrBooking.IsVisible && !bdrMyTrip.IsVisible;
    }

    private void UpdateCo2Label()
    {
        lblCo2.Text = Display.Co2(AppSession.Co2Saved);
        lblProfileCo2.Text = AppSession.Co2Saved.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " kg CO2 saved";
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
                var dbRides = AppDb.Rides.FindRidesWithOriginAndProfile(faculty, origin, AppSession.Nim)
                    .Select(r => new RideRow(
                        r.DriverName,
                        r.Faculty,
                        r.Departs,
                        r.Seats,
                        Display.Fare((int)r.Cost),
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
        UpdateMap(origin, faculty);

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
            string fare = ride.Cost == "Free" ? "free ride" : ride.Cost + " per seat";
            lblSelectedRide.Text = $"{ride.Driver} · {ride.Pickup} · departs {ride.Departs} · {fare}";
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

        if (!await EnsureVerifiedAsync())
        {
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
                    await MessageBox.Show(this, "Could not send the request. The trip may have already left or filled up, or the driver declined you earlier. Search again to see open rides.");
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
        lblSelectedRide.Text = "Request sent to " + ride.Driver + ". Follow it on the My trip tab.";
        tabResults.SelectedItem = tabMyTrip;
    }

    /// <summary>Only students whose KTM an admin has verified can request seats or book rides.</summary>
    private async Task<bool> EnsureVerifiedAsync()
    {
        if (AppSession.CurrentUser is { } user && !user.IsVerified())
        {
            await MessageBox.Show(this, "Your KTM is still being verified. You can look around, and you can request or book a ride as soon as an admin verifies it.");
            return false;
        }

        return true;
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
