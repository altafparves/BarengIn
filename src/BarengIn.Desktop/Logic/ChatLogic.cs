using BarengIn.Desktop.Models;
using BarengIn.Infrastructure.Persistence;

namespace BarengIn.Desktop.Logic;

/// <summary>One chat bubble.</summary>
public sealed class ChatBubble
{
    public string SenderName { get; init; } = "";
    public string Body { get; init; } = "";
    public string TimeText { get; init; } = "";
    public bool IsMine { get; init; }
    public bool IsTheirs => !IsMine;
}

/// <summary>
/// Trip chat between a driver and the riders they accepted. Uses the database when it is reachable,
/// otherwise keeps the conversation in memory so the demo still works offline.
/// </summary>
public static class ChatLogic
{
    private static readonly Dictionary<int, List<ChatMessageRecord>> Offline = new();

    public static void ResetOffline() => Offline.Clear();

    public static List<ChatBubble> Load(int rideId)
    {
        IEnumerable<ChatMessageRecord> records;
        if (AppDb.IsAvailable && rideId > 0)
        {
            records = AppDb.Messages.GetMessages(rideId, AppSession.Nim);
        }
        else
        {
            records = Offline.TryGetValue(rideId, out var list) ? list : new List<ChatMessageRecord>();
        }

        return records.Select(ToBubble).ToList();
    }

    /// <summary>Sends a message. Returns false when it is empty or the user is not on the trip.</summary>
    public static bool Send(int rideId, string body)
    {
        string text = (body ?? "").Trim();
        if (text.Length == 0)
        {
            return false;
        }

        if (AppDb.IsAvailable && rideId > 0)
        {
            return AppDb.Messages.Send(rideId, AppSession.Nim, text);
        }

        if (!Offline.TryGetValue(rideId, out var list))
        {
            list = new List<ChatMessageRecord>();
            Offline[rideId] = list;
        }

        if (text.Length > MessageRepository.MaxLength)
        {
            text = text[..MessageRepository.MaxLength];
        }

        list.Add(new ChatMessageRecord(list.Count + 1, AppSession.Name, AppSession.Nim, text, DateTime.Now));
        return true;
    }

    private static ChatBubble ToBubble(ChatMessageRecord m) => new()
    {
        SenderName = m.SenderName,
        Body = m.Body,
        TimeText = m.SentAt.Date == DateTime.Today ? m.SentAt.ToString("HH:mm") : m.SentAt.ToString("ddd HH:mm"),
        IsMine = m.SenderNim.Equals(AppSession.Nim, StringComparison.OrdinalIgnoreCase),
    };
}
