using System.Collections.Concurrent;
using Npgsql;

namespace BarengIn.Infrastructure.Persistence;

/// <summary>One message in a trip chat.</summary>
public sealed record ChatMessageRecord(int MessageId, string SenderName, string SenderNim, string Body, DateTime SentAt);

/// <summary>
/// Trip chat: the driver and the riders they accepted on a ride can message each other.
/// The table is additive and created on first use, so an older database keeps working.
/// </summary>
public sealed class MessageRepository
{
    public const int MaxLength = 500;

    public const string SchemaSql = @"
        CREATE TABLE IF NOT EXISTS ride_message (
            message_id SERIAL PRIMARY KEY,
            ride_id    INT NOT NULL REFERENCES ride(ride_id) ON DELETE CASCADE,
            sender_id  INT NOT NULL REFERENCES users(user_id) ON DELETE CASCADE,
            body       VARCHAR(500) NOT NULL CHECK (length(btrim(body)) > 0),
            sent_at    TIMESTAMP NOT NULL DEFAULT now()
        );
        CREATE INDEX IF NOT EXISTS idx_ride_message_ride ON ride_message(ride_id, message_id);";

    // Members of a ride's chat: its driver, and riders whose request was accepted.
    private const string MemberSql = @"
        SELECT u.user_id FROM users u
        WHERE u.ktm_number = @nim AND (
            EXISTS (SELECT 1 FROM ride r WHERE r.ride_id = @ride AND r.driver_id = u.user_id)
            OR EXISTS (SELECT 1 FROM ride_request q WHERE q.ride_id = @ride AND q.passenger_id = u.user_id
                       AND q.status::text = 'accepted'))
        LIMIT 1;";

    private static readonly ConcurrentDictionary<string, bool> SchemaReady = new();

    private readonly Database db;

    public MessageRepository(Database db) => this.db = db;

    private NpgsqlConnection Open()
    {
        var conn = db.Open();
        if (!SchemaReady.ContainsKey(db.ConnectionString))
        {
            using var cmd = new NpgsqlCommand(SchemaSql, conn);
            cmd.ExecuteNonQuery();
            SchemaReady[db.ConnectionString] = true;
        }

        return conn;
    }

    private static int? MemberId(NpgsqlConnection conn, int rideId, string nim)
    {
        using var cmd = new NpgsqlCommand(MemberSql, conn);
        cmd.Parameters.AddWithValue("nim", (nim ?? "").Trim());
        cmd.Parameters.AddWithValue("ride", rideId);
        return cmd.ExecuteScalar() is int id ? id : null;
    }

    /// <summary>True when the user is the ride's driver or an accepted rider on it.</summary>
    public bool CanChat(int rideId, string nim)
    {
        using var conn = Open();
        return MemberId(conn, rideId, nim) is not null;
    }

    /// <summary>Sends a message. Returns false for an empty message or someone outside the trip.</summary>
    public bool Send(int rideId, string senderNim, string body)
    {
        string text = (body ?? "").Trim();
        if (text.Length == 0)
        {
            return false;
        }

        if (text.Length > MaxLength)
        {
            text = text[..MaxLength];
        }

        using var conn = Open();
        if (MemberId(conn, rideId, senderNim) is not int uid)
        {
            return false;
        }

        using var cmd = new NpgsqlCommand(
            "INSERT INTO ride_message (ride_id, sender_id, body) VALUES (@ride, @uid, @body);", conn);
        cmd.Parameters.AddWithValue("ride", rideId);
        cmd.Parameters.AddWithValue("uid", uid);
        cmd.Parameters.AddWithValue("body", text);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>The trip's messages, oldest first. Empty for someone outside the trip.</summary>
    public List<ChatMessageRecord> GetMessages(int rideId, string viewerNim)
    {
        var list = new List<ChatMessageRecord>();
        using var conn = Open();
        if (MemberId(conn, rideId, viewerNim) is null)
        {
            return list;
        }

        using var cmd = new NpgsqlCommand(@"
            SELECT m.message_id, u.full_name, u.ktm_number, m.body, m.sent_at
            FROM ride_message m JOIN users u ON u.user_id = m.sender_id
            WHERE m.ride_id = @ride
            ORDER BY m.message_id
            LIMIT 300;", conn);
        cmd.Parameters.AddWithValue("ride", rideId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ChatMessageRecord(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDateTime(4)));
        }

        return list;
    }
}
