namespace BarengIn.Infrastructure.Persistence;

/// <summary>One ride request as the passenger sees it after booking: driver contact, vehicle and both statuses.</summary>
public sealed record PassengerTripRecord(
    int RequestId,
    int RideId,
    string DriverName,
    string DriverPhone,
    string VehicleModel,
    string VehicleColor,
    string PlateNumber,
    string PickupAddress,
    string Destination,
    DateTime DepartureTime,
    decimal CostPerSeat,
    string RequestStatus,
    string RideStatus,
    short? MyRating,
    string DriverNim = "");
