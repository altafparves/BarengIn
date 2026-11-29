using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Domain;
using BarengIn.Domain.ValueObjects;
using BarengIn.Infrastructure.Persistence;
using BarengIn.Infrastructure.Services;

namespace BarengIn.Desktop.Views;

public partial class DriverWindow : Window
{
    private readonly ObservableCollection<TripRow> trips;
    private readonly Driver activeDriver;
    private CancellationTokenSource? routeCts;
    private CancellationTokenSource? suggestCts;
    private bool suppressSuggestions;
    private (string Model, string Color, string Plate, int Seats)? savedVehicle;
    private readonly DispatcherTimer requestPoll;

    public DriverWindow()
    {
        InitializeComponent();
        lblWelcome.Text = "Hi, " + AppSession.Name + " (" + AppSession.Role + ")";
        cbFaculty.ItemsSource = Faculties.All;
        cbFaculty.SelectedItem = AppSession.Faculty;

        if (AppSession.CurrentUser is not Driver)
        {
            AppSession.SignIn(
                string.IsNullOrWhiteSpace(AppSession.Nim) ? "24/536741" : AppSession.Nim,
                "Driver");
        }

        activeDriver = (Driver)AppSession.CurrentUser!;
        trips = AppSession.DriverTrips;
        lvTrips.ItemsSource = trips;
        lvRequests.ItemsSource = AppSession.DriverRequests;

        try
        {
            RefreshFromDatabase();
        }
        catch
        {
            // Keep offline session collections if database query fails.
        }

        if (!AppDb.IsAvailable)
        {
            lblRouteInfo.Text = AppDb.StatusText;
        }

        LoadVehicle();

        trips.CollectionChanged += (_, _) => UpdateSummary();
        AppSession.DriverRequests.CollectionChanged += OnRequestsChanged;
        UpdateSummary();

        // Keep "Ride requests" live so a new rider shows up without pressing Refresh.
        requestPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        requestPoll.Tick += (_, _) =>
        {
            if (!AppDb.IsAvailable)
            {
                return;
            }

            try
            {
                RefreshFromDatabase();
            }
            catch
            {
                // Keep the current list if a background refresh fails.
            }
        };
        requestPoll.Start();
    }

    private void OnRequestsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateSummary();
    }

    protected override void OnClosed(EventArgs e)
    {
        requestPoll.Stop();
        AppSession.DriverRequests.CollectionChanged -= OnRequestsChanged;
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
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            bdrSuggestions.IsVisible = false;
            suppressSuggestions = false;
        });

        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        await UpdateRoutePreviewAsync(selected.Title, faculty);
    }

    private async void btnCheckRoute_Click(object? sender, RoutedEventArgs e)
    {
        bdrSuggestions.IsVisible = false;
        string origin = (tbOrigin.Text ?? "").Trim();
        if (origin == "" && lvTrips.SelectedItem is TripRow selectedTrip)
        {
            origin = selectedTrip.Pickup;
        }
        else if (origin == "" && trips.Count > 0)
        {
            origin = trips[^1].Pickup;
        }

        if (origin == "")
        {
            await MessageBox.Show(this, "Please enter your pickup area.");
            return;
        }

        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        await UpdateRoutePreviewAsync(origin, faculty);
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
            // Superseded by a newer check or window closure.
        }
        catch
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(routeCts, cts))
            {
                lblRouteInfo.Text = "Fallback: " + RouteApiService.CreateFallbackEstimate().SummaryText;
            }
        }
    }

    public void RefreshFromDatabase()
    {
        if (!AppDb.IsAvailable || string.IsNullOrWhiteSpace(AppSession.Nim))
        {
            return;
        }

        var dbTrips = AppDb.Rides.GetDriverActiveRides(AppSession.Nim);
        trips.Clear();
        foreach (var r in dbTrips)
        {
            trips.Add(new TripRow(
                r.Origin,
                r.Faculty,
                r.Departs,
                r.Seats,
                Display.Rupiah((int)r.Cost),
                dbRideId: r.RideId,
                status: r.Status));
        }

        var dbRequests = AppDb.Rides.GetIncomingRequestsWithProfile(AppSession.Nim);
        AppSession.DriverRequests.Clear();
        foreach (var req in dbRequests)
        {
            string uiStatus = req.Status.ToLowerInvariant() switch
            {
                "accepted" => "Approved",
                "rejected" => "Rejected",
                _ => "Pending",
            };
            AppSession.DriverRequests.Add(new RequestItem(
                req.PassengerName,
                req.PickupAddress,
                req.Faculty,
                dbRequestId: req.RequestId,
                dbRideId: req.RideId,
                initialStatus: uiStatus,
                passengerNim: req.PassengerNim,
                hobbies: req.Hobbies,
                bio: req.Bio));
        }
    }

    private void btnRefresh_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            RefreshFromDatabase();
        }
        catch
        {
            // Keep current list items if DB refresh fails.
        }
    }

    private async void btnPost_Click(object? sender, RoutedEventArgs e)
    {
        bdrSuggestions.IsVisible = false;
        string origin = (tbOrigin.Text ?? "").Trim();
        if (origin == "")
        {
            await MessageBox.Show(this, "Please enter your pickup area.");
            return;
        }

        if (savedVehicle is null)
        {
            ShowVehicleTab("Add your vehicle first so riders know which car to look for.", isError: true);
            return;
        }

        // Polymorphism check: User.CanPublishTrip() is overridden on Driver vs Passenger.
        if (AppSession.CurrentUser is not null && !AppSession.CurrentUser.CanPublishTrip())
        {
            await MessageBox.Show(this, "Only verified drivers with a vehicle can publish a trip.");
            return;
        }

        TimeSpan time = dtpTime.SelectedTime ?? TimeSpan.Zero;

        // Posting 07:30 in the evening means tomorrow's 07:30, not a trip that already left today.
        DateTime departure = DateTime.Today.Add(time);
        if (departure < DateTime.Now)
        {
            departure = departure.AddDays(1);
        }

        string faculty = cbFaculty.SelectedItem as string ?? Faculties.All[0];
        int seats = (int)(nudSeats.Value ?? 1);
        int cost = (int)(nudCost.Value ?? 0);

        // Domain Encapsulation: Driver.PublishNewTrip constructs Trip and adds to private publishedTrips.
        var trip = activeDriver.PublishNewTrip(
            activeDriver.Vehicles[0].VehicleId,
            origin,
            new GeoPoint(-7.75, 110.38),
            Guid.Empty,
            departure,
            seats,
            cost);

        bool refreshedFromDb = false;
        if (AppDb.IsAvailable)
        {
            try
            {
                AppDb.Rides.EnsureSeedData(Faculties.All);
                AppDb.Rides.InsertRide(AppSession.Nim, origin, faculty, departure, seats, cost);
                RefreshFromDatabase();
                refreshedFromDb = true;
            }
            catch
            {
                refreshedFromDb = false;
            }
        }

        if (!refreshedFromDb)
        {
            trips.Add(new TripRow(
                trip.OriginAddress,
                faculty,
                time.ToString(@"hh\:mm"),
                trip.AvailableSeats,
                Display.Rupiah(cost),
                trip.TripId));
        }
        suppressSuggestions = true;
        tbOrigin.Text = "";
        bdrSuggestions.IsVisible = false;
        suppressSuggestions = false;
        await UpdateRoutePreviewAsync(origin, faculty);
    }

    private async Task ApproveCoreAsync(object? sender)
    {
        if (((Button)sender!).DataContext is not RequestItem item)
        {
            return;
        }

        if (AppDb.IsAvailable && item.DbRequestId > 0)
        {
            bool approved;
            try
            {
                approved = AppDb.Rides.ApproveRequest(item.DbRequestId);
            }
            catch
            {
                await MessageBox.Show(this, "Could not reach the database, so the rider was not approved. Try again.");
                return;
            }

            RefreshFromDatabase();
            if (!approved)
            {
                await MessageBox.Show(this, "This rider couldn't be approved. The trip may be full or already on the way, or the request changed. The list has been refreshed.");
            }

            return;
        }

        // Domain Encapsulation: Driver.ApproveRequest approves the RideRequest and decrements Trip.AvailableSeats.
        if (activeDriver.ApproveRequest(item.RequestId))
        {
            item.Status = "Approved";

            // Sync the decremented seat count to the visible TripRow in lvTrips.
            var targetRow = trips.FirstOrDefault();
            if (targetRow is not null)
            {
                var targetTrip = activeDriver.PublishedTrips.FirstOrDefault(t => t.TripId == targetRow.TripId);
                if (targetTrip is not null && targetTrip != AppSession.SeededDriverTrip)
                {
                    targetTrip.AddPassenger(Guid.NewGuid());
                    targetRow.Seats = targetTrip.AvailableSeats;
                }
                else if (AppSession.SeededDriverTrip is not null)
                {
                    targetRow.Seats = AppSession.SeededDriverTrip.AvailableSeats;
                }
            }
        }
    }

    private void RejectCore(object? sender)
    {
        if (((Button)sender!).DataContext is not RequestItem item)
        {
            return;
        }

        if (AppDb.IsAvailable && item.DbRequestId > 0)
        {
            try
            {
                if (AppDb.Rides.RejectRequest(item.DbRequestId))
                {
                    RefreshFromDatabase();
                }
            }
            catch
            {
                // Ignore transient DB errors cleanly.
            }
            return;
        }

        // Domain Encapsulation: Driver.RejectRequest transitions RideRequest status to Rejected.
        if (activeDriver.RejectRequest(item.RequestId, "Declined by driver"))
        {
            item.Status = "Rejected";
        }
    }

    private async void btnApprove_Click(object? sender, RoutedEventArgs e)
    {
        await ApproveCoreAsync(sender);
        UpdateSummary();
    }

    private void btnReject_Click(object? sender, RoutedEventArgs e)
    {
        RejectCore(sender);
        UpdateSummary();
    }

    private async void btnStartTrip_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not TripRow trip)
        {
            return;
        }

        if (AppDb.IsAvailable && trip.DbRideId > 0)
        {
            // Pick up riders who requested since the last refresh, so none are declined unseen.
            try
            {
                RefreshFromDatabase();
                UpdateSummary();
            }
            catch
            {
                // Fall through with the list we have; AdvanceTripAsync reports DB errors.
            }
        }

        int waiting = AppSession.DriverRequests.Count(r => r.IsPending && r.DbRideId == trip.DbRideId && trip.DbRideId > 0);
        if (waiting > 0)
        {
            string riders = waiting == 1 ? "1 rider is" : $"{waiting} riders are";
            bool start = await MessageBox.Confirm(
                this,
                $"{riders} still waiting for your answer on this trip. Starting now will decline them. Approve them first under Ride requests, or start anyway?",
                confirmText: "Start anyway",
                cancelText: "Go back");
            if (!start)
            {
                return;
            }
        }

        await AdvanceTripAsync(trip, "ongoing");
    }

    private async void btnCompleteTrip_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TripRow trip)
        {
            await AdvanceTripAsync(trip, "completed");
        }
    }

    /// <summary>
    /// Moves a posted trip along scheduled -> ongoing (driver on the way) -> completed.
    /// Riders see the new status on their "My trip" card; CO2 is credited once the trip is completed.
    /// </summary>
    public async Task<bool> AdvanceTripAsync(TripRow trip, string newStatus)
    {
        if (AppDb.IsAvailable && trip.DbRideId > 0)
        {
            try
            {
                if (!AppDb.Rides.UpdateRideStatus(trip.DbRideId, AppSession.Nim, newStatus))
                {
                    await MessageBox.Show(this, "This trip changed somewhere else. The list has been refreshed.");
                    RefreshFromDatabase();
                    UpdateSummary();
                    return false;
                }

                RefreshFromDatabase();
                UpdateSummary();
                return true;
            }
            catch
            {
                await MessageBox.Show(this, "Could not reach the database, so the trip status was not changed. Try again.");
                return false;
            }
        }

        bool allowed = (trip.Status, newStatus) switch
        {
            ("scheduled", "ongoing") => true,
            ("ongoing", "completed") => true,
            _ => false,
        };
        if (allowed)
        {
            trip.Status = newStatus;
            UpdateSummary();
        }

        return allowed;
    }

    private void UpdateSummary()
    {
        var requests = AppSession.DriverRequests;
        int pending = requests.Count(r => r.IsPending);
        int approved = requests.Count(r => r.IsApproved);
        lblPendingCount.Text = $"{pending} pending";
        lblNoRequests.IsVisible = requests.Count == 0;
        lblNoTrips.IsVisible = trips.Count == 0;
        lvTrips.IsVisible = trips.Count > 0;
        lblSeatSummary.Text = trips.Count == 0
            ? ""
            : $"{trips.Count} trip{(trips.Count == 1 ? "" : "s")} · {approved} rider{(approved == 1 ? "" : "s")} approved";
    }

    private void btnProfile_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Go<ProfileWindow>(this);
    }

    private void btnLogout_Click(object? sender, RoutedEventArgs e)
    {
        Navigator.Logout(this);
    }

    private void LoadVehicle()
    {
        savedVehicle = null;
        if (AppDb.IsAvailable && !string.IsNullOrWhiteSpace(AppSession.Nim))
        {
            try
            {
                savedVehicle = AppDb.Rides.GetDriverVehicle(AppSession.Nim);
            }
            catch
            {
                savedVehicle = null;
            }
        }
        else
        {
            savedVehicle = AppSession.OfflineVehicle;
        }

        if (savedVehicle is { } v)
        {
            tbPlate.Text = v.Plate;
            tbVehicleModel.Text = v.Model;
            tbVehicleColor.Text = v.Color;
            nudCapacity.Value = v.Seats;
        }

        ApplySeatLimit();
        UpdateVehiclePreview();
    }

    private void ApplySeatLimit()
    {
        int max = savedVehicle?.Seats ?? 6;
        nudSeats.Maximum = max;
        if ((nudSeats.Value ?? 1) > max)
        {
            nudSeats.Value = max;
        }
    }

    private void VehicleField_Changed(object? sender, TextChangedEventArgs e)
    {
        UpdateVehiclePreview();
    }

    private void UpdateVehiclePreview()
    {
        if (lblVehiclePreview is null)
        {
            return;
        }

        string plate = RideRepository.NormalizePlate(tbPlate.Text) ?? (tbPlate.Text ?? "").Trim().ToUpperInvariant();
        string car = string.Join(" ", new[] { (tbVehicleColor.Text ?? "").Trim(), (tbVehicleModel.Text ?? "").Trim() }
            .Where(s => s.Length > 0));
        lblVehiclePreview.Text = car == "" && plate == ""
            ? "Fill in your car and plate number."
            : string.Join(" · ", new[] { car, plate }.Where(s => s.Length > 0));
    }

    private void ShowVehicleTab(string message, bool isError)
    {
        tabDriver.SelectedItem = tabVehicle;
        ShowVehicleStatus(message, isError);
    }

    private void ShowVehicleStatus(string message, bool isError)
    {
        lblVehicleStatus.Text = message;
        lblVehicleStatus.Foreground = new Avalonia.Media.SolidColorBrush(
            Avalonia.Media.Color.Parse(isError ? "#B3261E" : "#14573B"));
        lblVehicleStatus.IsVisible = true;
    }

    private void btnSaveVehicle_Click(object? sender, RoutedEventArgs e)
    {
        string model = (tbVehicleModel.Text ?? "").Trim();
        string color = (tbVehicleColor.Text ?? "").Trim();
        string? plate = RideRepository.NormalizePlate(tbPlate.Text);
        int seats = (int)(nudCapacity.Value ?? 4);

        if (plate is null)
        {
            ShowVehicleStatus("That plate number doesn't look right. Use the format AB 1234 XY.", isError: true);
            return;
        }

        if (model == "")
        {
            ShowVehicleStatus("Please enter your car's make and model.", isError: true);
            return;
        }

        if (AppDb.IsAvailable)
        {
            string result;
            try
            {
                result = AppDb.Rides.SaveDriverVehicle(AppSession.Nim, model, color, plate, seats);
            }
            catch
            {
                result = "offline";
            }

            switch (result)
            {
                case "ok":
                    break;
                case "plate_taken":
                    ShowVehicleStatus($"{plate} is already registered by another driver.", isError: true);
                    return;
                case "offline":
                    ShowVehicleStatus("Could not reach the database, so the vehicle was not saved. Try again.", isError: true);
                    return;
                default:
                    ShowVehicleStatus("Please check the vehicle details and try again.", isError: true);
                    return;
            }
        }
        else
        {
            AppSession.OfflineVehicle = (model, color, plate, seats);
        }

        savedVehicle = (model, color, plate, seats);
        tbPlate.Text = plate;
        ApplySeatLimit();
        UpdateVehiclePreview();
        ShowVehicleStatus($"Saved. Your trips now show {plate}.", isError: false);
    }
}
