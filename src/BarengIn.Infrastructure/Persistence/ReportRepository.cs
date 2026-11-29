using Npgsql;

namespace BarengIn.Infrastructure.Persistence;

/// <summary>A safety report one user filed about another, for admins to review.</summary>
public sealed record ReportRecord(
    int ReportId,
    string ReporterName,
    string ReporterNim,
    string ReportedName,
    string ReportedNim,
    int? RideId,
    string Reason,
    string Description,
    string Status,
    DateTime CreatedAt);

/// <summary>Reports between riders and drivers (the existing report table), and the admin's decisions on them.</summary>
public sealed class ReportRepository
{
    public static readonly string[] Reasons = { "harassment", "reckless_driving", "no_show", "other" };
    public static readonly string[] Statuses = { "open", "investigating", "resolved", "dismissed" };

    private readonly Database db;

    public ReportRepository(Database db) => this.db = db;

    /// <summary>Files a report. Returns the new id, or 0 for an unknown user, a self-report or a bad reason.</summary>
    public int Create(string reporterNim, string reportedNim, int? rideId, string reason, string description)
    {
        if (!Reasons.Contains(reason) || string.Equals(reporterNim?.Trim(), reportedNim?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        string text = (description ?? "").Trim();
        if (text.Length > 500)
        {
            text = text[..500];
        }

        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            INSERT INTO report (reporter_id, reported_id, ride_id, reason, description)
            SELECT a.user_id, b.user_id, (SELECT ride_id FROM ride WHERE ride_id = @ride), @reason::report_reason_type, @text
            FROM users a, users b
            WHERE a.ktm_number = @from AND b.ktm_number = @to AND a.user_id <> b.user_id
            RETURNING report_id;", conn);
        cmd.Parameters.Add(new NpgsqlParameter("ride", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)rideId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("reason", reason);
        cmd.Parameters.AddWithValue("text", text);
        cmd.Parameters.AddWithValue("from", (reporterNim ?? "").Trim());
        cmd.Parameters.AddWithValue("to", (reportedNim ?? "").Trim());
        return cmd.ExecuteScalar() is int id ? id : 0;
    }

    /// <summary>All reports, open ones first, newest first.</summary>
    public List<ReportRecord> GetAll()
    {
        var list = new List<ReportRecord>();
        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            SELECT r.report_id, a.full_name, a.ktm_number, b.full_name, b.ktm_number, r.ride_id,
                   r.reason::text, COALESCE(r.description, ''), r.status::text, r.created_at
            FROM report r
            JOIN users a ON a.user_id = r.reporter_id
            JOIN users b ON b.user_id = r.reported_id
            ORDER BY (r.status IN ('open', 'investigating')) DESC, r.created_at DESC
            LIMIT 200;", conn);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            list.Add(new ReportRecord(
                rd.GetInt32(0), rd.GetString(1), rd.GetString(2), rd.GetString(3), rd.GetString(4),
                rd.IsDBNull(5) ? null : rd.GetInt32(5), rd.GetString(6), rd.GetString(7), rd.GetString(8), rd.GetDateTime(9)));
        }

        return list;
    }

    /// <summary>Sets a report's status; resolved and dismissed record the admin who decided.</summary>
    public bool SetStatus(int reportId, string status, string adminNim)
    {
        if (!Statuses.Contains(status))
        {
            return false;
        }

        using var conn = db.Open();
        using var cmd = new NpgsqlCommand(@"
            UPDATE report SET status = @status::report_status_type,
                   resolved_by_admin_id = CASE WHEN @status IN ('resolved', 'dismissed')
                       THEN (SELECT a.user_id FROM admin a JOIN users u ON u.user_id = a.user_id WHERE u.ktm_number = @admin LIMIT 1)
                       ELSE NULL END
            WHERE report_id = @id;", conn);
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("admin", (adminNim ?? "").Trim());
        cmd.Parameters.AddWithValue("id", reportId);
        return cmd.ExecuteNonQuery() == 1;
    }
}
