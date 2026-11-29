using System.ComponentModel;

using BarengIn.Desktop.Logic;

namespace BarengIn.Desktop.Models;

public class RequestItem : INotifyPropertyChanged
{
    private string status = "Pending";

    public RequestItem(
        string passenger,
        string pickup,
        string faculty,
        Guid? requestId = null,
        int dbRequestId = 0,
        int dbRideId = 0,
        string initialStatus = "Pending",
        string passengerNim = "",
        string hobbies = "",
        string bio = "")
    {
        Passenger = passenger;
        Pickup = pickup;
        Faculty = faculty;
        RequestId = requestId ?? Guid.NewGuid();
        DbRequestId = dbRequestId;
        DbRideId = dbRideId;
        status = string.IsNullOrWhiteSpace(initialStatus) ? "Pending" : initialStatus;
        PassengerNim = passengerNim;
        Hobbies = hobbies;
        Bio = bio;
    }

    public Guid RequestId { get; }
    public int DbRequestId { get; }
    public int DbRideId { get; }
    public string Passenger { get; }
    public string Pickup { get; }
    public string Faculty { get; }
    public string PassengerNim { get; }
    public string Hobbies { get; }
    public string Bio { get; }

    public string ProfileSummary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(PassengerNim))
            {
                parts.Add($"NIM: {PassengerNim}");
            }
            if (!string.IsNullOrWhiteSpace(Hobbies))
            {
                parts.Add($"Hobbies: {Hobbies}");
            }
            if (!string.IsNullOrWhiteSpace(Bio))
            {
                parts.Add($"\"{Bio}\"");
            }
            return string.Join("  ·  ", parts);
        }
    }

    public string Initials => Display.Initials(Passenger);
    public string PickupLine => string.IsNullOrWhiteSpace(PassengerNim) ? $"{Pickup}  ·  {Faculty}" : $"{Pickup}  ·  {Faculty}  ·  {PassengerNim}";
    public string HobbiesText => string.IsNullOrWhiteSpace(Hobbies) ? "" : "Hobbies: " + Hobbies;
    public bool HasHobbies => !string.IsNullOrWhiteSpace(Hobbies);
    public string BioText => string.IsNullOrWhiteSpace(Bio) ? "" : $"\u201C{Bio}\u201D";
    public bool HasBio => !string.IsNullOrWhiteSpace(Bio);

    public bool HasProfileSummary => !string.IsNullOrWhiteSpace(ProfileSummary);

    public string Status
    {
        get => status;
        set
        {
            status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPending)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsApproved)));
        }
    }

    public bool IsPending => status == "Pending";
    public bool IsApproved => status == "Approved";

    public event PropertyChangedEventHandler? PropertyChanged;
}
