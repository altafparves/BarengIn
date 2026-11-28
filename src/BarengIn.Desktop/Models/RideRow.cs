using BarengIn.Desktop.Logic;

namespace BarengIn.Desktop.Models;

public record RideRow(
    string Driver,
    string Faculty,
    string Departs,
    int Seats,
    string Cost,
    int RideId = 0,
    string Pickup = "Jakal Km 5",
    string DriverNim = "",
    string DriverHobbies = "",
    string DriverBio = "")
{
    public string DriverProfileSummary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(DriverNim))
            {
                parts.Add($"NIM: {DriverNim}");
            }
            if (!string.IsNullOrWhiteSpace(DriverHobbies))
            {
                parts.Add($"Hobbies: {DriverHobbies}");
            }
            if (!string.IsNullOrWhiteSpace(DriverBio))
            {
                parts.Add($"\"{DriverBio}\"");
            }
            return string.Join("  ·  ", parts);
        }
    }

    public string Initials => Display.Initials(Driver);
    public string RouteText => $"{Pickup}  →  {Faculty}";
    public string SeatsText => Seats == 1 ? "1 seat left" : $"{Seats} seats left";
    public bool HasNim => !string.IsNullOrWhiteSpace(DriverNim);
    public string HobbiesText => string.IsNullOrWhiteSpace(DriverHobbies) ? "" : "Hobbies: " + DriverHobbies;
    public bool HasHobbies => !string.IsNullOrWhiteSpace(DriverHobbies);
    public string BioText => string.IsNullOrWhiteSpace(DriverBio) ? "" : $"\u201C{DriverBio}\u201D";
    public bool HasBio => !string.IsNullOrWhiteSpace(DriverBio);

    public bool HasDriverProfile => !string.IsNullOrWhiteSpace(DriverProfileSummary);
}
