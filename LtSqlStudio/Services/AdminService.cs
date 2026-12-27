using System.Globalization;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// Administratoriaus puslapio duomenys ir veiksmai: statistika, vartotojų ir jų duomenų bazių sąrašai,
/// rolės keitimas, paskyros išjungimas, slaptažodžio nustatymas, vartotojo (kartu su jo bazėmis) trynimas.
/// Šie metodai kviečiami tik iš maršrutų, apsaugotų „Admin“ politika.
/// </summary>
public sealed class AdminService
{
    private const int ChartDays = 14;

    private readonly MySqlConnections _mysql;
    private readonly UserStore _users;
    private readonly DatabaseManager _databases;
    private readonly QueryLogger _log;
    private readonly AuthService _auth;

    public AdminService(
        MySqlConnections mysql, UserStore users, DatabaseManager databases, QueryLogger log, AuthService auth)
    {
        _mysql = mysql;
        _users = users;
        _databases = databases;
        _log = log;
        _auth = auth;
    }

    // =====================================================================
    //  Apžvalga
    // =====================================================================

    public AdminOverview Overview()
    {
        using var conn = _mysql.OpenApp();

        // ---- Vartotojai ----
        UserCounts users;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT COUNT(*), COALESCE(SUM(`is_active` = 1), 0), COALESCE(SUM(`role` = 'admin'), 0), " +
                "       COALESCE(SUM(`created_at` >= (NOW() - INTERVAL 7 DAY)), 0) FROM `users`";
            using var reader = cmd.ExecuteReader();
            reader.Read();
            users = new UserCounts(Int(reader, 0), Int(reader, 1), Int(reader, 2), Int(reader, 3));
        }

        // ---- Užklausos ----
        QueryCounts queries;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT COUNT(*), COALESCE(SUM(`created_at` >= (NOW() - INTERVAL 1 DAY)), 0), " +
                "       COALESCE(SUM(`status` IN ('ok', 'repaired', 'applied')), 0), COALESCE(AVG(`total_ms`), 0) FROM `query_log`";
            using var reader = cmd.ExecuteReader();
            reader.Read();
            queries = new QueryCounts(
                Long(reader, 0), Long(reader, 1), Long(reader, 2),
                Math.Round(Convert.ToDouble(reader.GetValue(3), CultureInfo.InvariantCulture)));
        }

        var queriesPerDay = PerDay(conn,
            "SELECT DATE(`created_at`), COUNT(*), COALESCE(SUM(`status` IN ('ok', 'repaired', 'applied')), 0) FROM `query_log` " +
            $"WHERE `created_at` >= (CURDATE() - INTERVAL {ChartDays - 1} DAY) GROUP BY DATE(`created_at`)");

        var signupsPerDay = PerDay(conn,
            "SELECT DATE(`created_at`), COUNT(*), 0 FROM `users` " +
            $"WHERE `created_at` >= (CURDATE() - INTERVAL {ChartDays - 1} DAY) GROUP BY DATE(`created_at`)");

        // ---- Būsenos ----
        var statuses = new List<StatusCount>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT `status`, COUNT(*) FROM `query_log` GROUP BY `status` ORDER BY COUNT(*) DESC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                statuses.Add(new StatusCount(reader.GetString(0), Long(reader, 1)));
        }

        // ---- Aktyviausi vartotojai ----
        var top = new List<TopUser>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT q.`user_id`, COALESCE(u.`username`, '[ištrintas]'), COUNT(*) AS c " +
                "FROM `query_log` q LEFT JOIN `users` u ON u.`id` = q.`user_id` " +
                "WHERE q.`user_id` IS NOT NULL GROUP BY q.`user_id`, u.`username` ORDER BY c DESC LIMIT 5";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                top.Add(new TopUser(Long(reader, 0), reader.GetString(1), Long(reader, 2)));
        }

        // ---- Duomenų bazės ----
        var all = _databases.ListAll();
        var databases = new DbCounts(
            all.Count,
            all.Sum(d => d.Info.TableCount),
            all.Sum(d => d.Info.RowCount),
            all.Sum(d => d.Info.SizeBytes));

        var newest = _users.ListAll(null).Take(5).Select(u => u.ToPublic()).ToList();

        return new AdminOverview(users, databases, queries, queriesPerDay, signupsPerDay, statuses, top, newest);
    }

    // =====================================================================
    //  Vartotojai
    // =====================================================================

    public List<AdminUserRow> Users(string? search)
    {
        var users = _users.ListAll(search);

        var dbs = _databases.ListAll()
            .GroupBy(d => d.OwnerId)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Size: g.Sum(x => x.Info.SizeBytes)));

        var queryCounts = new Dictionary<long, long>();
        using (var conn = _mysql.OpenApp())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT `user_id`, COUNT(*) FROM `query_log` WHERE `user_id` IS NOT NULL GROUP BY `user_id`";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                queryCounts[Long(reader, 0)] = Long(reader, 1);
        }

        return users.Select(u =>
        {
            dbs.TryGetValue(u.Id, out var d);
            queryCounts.TryGetValue(u.Id, out var q);
            return new AdminUserRow(
                u.Id, u.Username, u.Email, u.Role, u.IsActive, u.CreatedAt, u.LastLoginAt, d.Count, d.Size, q);
        }).ToList();
    }

    public AdminUserDetail UserDetail(long id)
    {
        var user = _users.FindById(id) ?? throw new UserFacingException("Vartotojas nerastas.", 404);

        long total, ok;
        using (var conn = _mysql.OpenApp())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT COUNT(*), COALESCE(SUM(`status` IN ('ok', 'repaired', 'applied')), 0) FROM `query_log` WHERE `user_id` = @id";
            cmd.Parameters.AddWithValue("@id", id);
            using var reader = cmd.ExecuteReader();
            reader.Read();
            total = Long(reader, 0);
            ok = Long(reader, 1);
        }

        return new AdminUserDetail(
            user.ToPublic(), _databases.ListDatabases(id), _log.Query(id, null, null, 15), total, ok);
    }

    public PublicUser UpdateUser(long actorId, long targetId, UpdateUserRequest request)
    {
        var target = _users.FindById(targetId) ?? throw new UserFacingException("Vartotojas nerastas.", 404);

        // Administratorius negali nuimti teisių ar išjungti pats savęs – taip sistema niekada neliktų be administratoriaus.
        if (target.Id == actorId)
            throw new UserFacingException("Savo paskyros rolės ar būsenos keisti negalima.");

        if (request.Role is not null)
        {
            if (request.Role != UserRecord.AdminRole && request.Role != UserRecord.UserRole)
                throw new UserFacingException("Nežinoma rolė. Galimos: user, admin.");

            if (request.Role != target.Role)
                _users.SetRole(target.Id, request.Role);
        }

        if (request.IsActive is { } active && active != target.IsActive)
            _users.SetActive(target.Id, active);

        return (_users.FindById(targetId) ?? throw new UserFacingException("Vartotojas nerastas.", 404)).ToPublic();
    }

    public void SetPassword(long targetId, string? newPassword)
    {
        var target = _users.FindById(targetId) ?? throw new UserFacingException("Vartotojas nerastas.", 404);
        _auth.SetPasswordByAdmin(target, newPassword);
    }

    /// <summary>Ištrina vartotoją ir visas jo duomenų bazes. Grąžina, kiek bazių ištrinta.</summary>
    public int DeleteUser(long actorId, long targetId)
    {
        var target = _users.FindById(targetId) ?? throw new UserFacingException("Vartotojas nerastas.", 404);

        if (target.Id == actorId)
            throw new UserFacingException("Savo paskyros ištrinti negalima.");

        var deleted = _databases.DeleteAllOf(target.Id);
        _users.Delete(target.Id);
        return deleted;
    }

    // =====================================================================
    //  Duomenų bazės ir užklausos
    // =====================================================================

    public List<AdminDatabaseRow> Databases()
    {
        var names = _users.ListAll(null).ToDictionary(u => u.Id, u => u.Username);

        return _databases.ListAll()
            .Select(d => new AdminDatabaseRow(
                d.OwnerId,
                names.TryGetValue(d.OwnerId, out var owner) ? owner : "[ištrintas]",
                d.Info.Name, d.Info.SizeBytes, d.Info.TableCount, d.Info.RowCount))
            .OrderBy(d => d.Owner, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<HistoryItem> Queries(long? userId, string? status, int limit) =>
        _log.Query(userId, null, status, limit);

    // =====================================================================
    //  Pagalbiniai metodai
    // =====================================================================

    private static List<DayPoint> PerDay(MySqlConnection conn, string sql)
    {
        var found = new Dictionary<string, (int Count, int Ok)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var day = reader.GetDateTime(0).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                found[day] = (Int(reader, 1), Int(reader, 2));
            }
        }

        // Dienos be įrašų rodomos kaip nuliai, kad grafikas būtų ištisinis.
        var points = new List<DayPoint>();
        for (var i = ChartDays - 1; i >= 0; i--)
        {
            var day = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            found.TryGetValue(day, out var value);
            points.Add(new DayPoint(day, value.Count, value.Ok));
        }

        return points;
    }

    private static int Int(MySqlDataReader reader, int ordinal) =>
        Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static long Long(MySqlDataReader reader, int ordinal) =>
        Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
