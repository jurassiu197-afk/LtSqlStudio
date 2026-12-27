using System.Globalization;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>Vieno klausimo (DI užklausos) įrašas užklausų žurnale.</summary>
public sealed record QueryLogEntry(
    string Database,
    string Question,
    string? Sql,
    string? Explanation,
    string Status,
    int Attempts,
    int? RowCount,
    long? SqlMs,
    long TotalMs,
    string? Error,
    string? Model,
    long? UserId = null,
    string? Command = null,
    string? CommandJson = null);

/// <summary>
/// Kiekvieną klausimą lietuvių kalba įrašo į MySQL lentelę <c>query_log</c> (programos duomenų bazė).
/// Žurnalą galite peržiūrėti ir eksportuoti per phpMyAdmin – jis pravers bakalauro eksperimentinei daliai
/// (stulpelį <c>is_correct</c> užpildykite ranka: 1 – užklausa teisinga, 0 – klaidinga).
/// Žurnalas naudojamas ir vartotojų klausimų istorijai bei administratoriaus statistikai
/// (stulpelis <c>user_id</c>; bazės pavadinimas „*“ reiškia klausimą visoms vartotojo bazėms).
/// Žurnalo klaidos niekada nenutraukia paties klausimo vykdymo.
/// </summary>
public sealed class QueryLogger
{
    // Statusai: ok (pavyko iš pirmo karto), repaired (pavyko po vieno DI pataisymo),
    // error (nepavyko), refused (DI atsisakė / negalima atsakyti), api_error (DI paslauga nepasiekiama).
    // Duomenų keitimui: proposed (DI pasiūlė pakeitimą, laukiama patvirtinimo), applied (vartotojas patvirtino ir
    // pakeitimas įvykdytas), cancelled (vartotojas atsisakė). Nepatvirtintas pakeitimas lieka „proposed“.
    private const string CreateTableSql =
        "CREATE TABLE IF NOT EXISTS `query_log` (" +
        "`id` BIGINT NOT NULL AUTO_INCREMENT, " +
        "`user_id` BIGINT NULL, " +
        "`created_at` DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3), " +
        "`db_name` VARCHAR(64) NOT NULL, " +
        "`question` TEXT NOT NULL, " +
        "`generated_sql` TEXT NULL, " +
        "`explanation` TEXT NULL, " +
        "`status` VARCHAR(20) NOT NULL, " +
        "`attempts` TINYINT NOT NULL, " +
        "`row_count` INT NULL, " +
        "`sql_ms` INT NULL, " +
        "`total_ms` INT NOT NULL, " +
        "`error_message` TEXT NULL, " +
        "`model` VARCHAR(64) NULL, " +
        "`command` VARCHAR(30) NULL COMMENT 'Atpažinta komanda (komandų juostos užklausoms)', " +
        "`command_json` TEXT NULL COMMENT 'Modelio grąžintas komandos JSON', " +
        "`is_correct` TINYINT(1) NULL COMMENT 'Pildoma ranka: 1 = teisinga, 0 = klaidinga', " +
        "PRIMARY KEY (`id`), " +
        "KEY `idx_query_log_created` (`created_at`), " +
        "KEY `idx_query_log_db` (`db_name`), " +
        "KEY `idx_query_log_user` (`user_id`, `created_at`)" +
        ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci";

    private readonly MySqlConnections _mysql;
    private readonly ILogger<QueryLogger> _logger;

    public QueryLogger(MySqlConnections mysql, ILogger<QueryLogger> logger)
    {
        _mysql = mysql;
        _logger = logger;
    }

    /// <summary>
    /// Sukuria žurnalo lentelę, jei jos dar nėra, o senesnę lentelę (be vartotojų) papildo stulpeliu user_id.
    /// Meta klaidą, jei nepavyksta prisijungti prie MySQL.
    /// </summary>
    public void EnsureCreated()
    {
        using var conn = _mysql.OpenApp();

        using (var create = conn.CreateCommand())
        {
            create.CommandText = CreateTableSql;
            create.ExecuteNonQuery();
        }

        using var check = conn.CreateCommand();
        check.CommandText =
            "SELECT COUNT(*) FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'query_log' AND COLUMN_NAME = 'user_id'";
        var hasUserId = Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;

        using var checkCommand = conn.CreateCommand();
        checkCommand.CommandText =
            "SELECT COUNT(*) FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'query_log' AND COLUMN_NAME = 'command'";
        if (Convert.ToInt64(checkCommand.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            using var alterCommand = conn.CreateCommand();
            alterCommand.CommandText =
                "ALTER TABLE `query_log` ADD COLUMN `command` VARCHAR(30) NULL, ADD COLUMN `command_json` TEXT NULL";
            alterCommand.ExecuteNonQuery();
        }

        if (!hasUserId)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText =
                "ALTER TABLE `query_log` ADD COLUMN `user_id` BIGINT NULL AFTER `id`, " +
                "ADD KEY `idx_query_log_user` (`user_id`, `created_at`)";
            alter.ExecuteNonQuery();
        }
    }

    /// <summary>Įrašo klausimą į žurnalą ir grąžina įrašo numerį (arba null, jei įrašyti nepavyko).</summary>
    public long? Log(QueryLogEntry entry)
    {
        try
        {
            using var conn = _mysql.OpenApp();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO `query_log` " +
                "(`user_id`, `db_name`, `question`, `generated_sql`, `explanation`, `status`, `attempts`, " +
                " `row_count`, `sql_ms`, `total_ms`, `error_message`, `model`, `command`, `command_json`) " +
                "VALUES (@uid, @db, @q, @sql, @expl, @status, @attempts, @rows, @sqlms, @totalms, @err, @model, @cmd, @cmdjson)";

            cmd.Parameters.AddWithValue("@uid", (object?)entry.UserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@db", Truncate(entry.Database, 64));
            cmd.Parameters.AddWithValue("@q", entry.Question);
            cmd.Parameters.AddWithValue("@sql", (object?)entry.Sql ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@expl", (object?)entry.Explanation ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@status", entry.Status);
            cmd.Parameters.AddWithValue("@attempts", entry.Attempts);
            cmd.Parameters.AddWithValue("@rows", (object?)entry.RowCount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@sqlms", (object?)entry.SqlMs ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@totalms", entry.TotalMs);
            cmd.Parameters.AddWithValue("@err", (object?)entry.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@model", (object?)Truncate(entry.Model, 64) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cmd", (object?)Truncate(entry.Command, 30) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@cmdjson", (object?)entry.CommandJson ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            return cmd.LastInsertedId;
        }
        catch (Exception ex)
        {
            // Žurnalas yra papildoma funkcija – vartotojas dėl jo neturi gauti klaidos.
            _logger.LogWarning(ex, "Nepavyko įrašyti į užklausų žurnalą.");
            return null;
        }
    }

    /// <summary>
    /// Atnaujina jau įrašyto klausimo būseną (pvz., pakeitimas patvirtintas arba atšauktas).
    /// Kaip ir <see cref="Log"/>, klaidos vartotojui nerodomos.
    /// </summary>
    public void UpdateOutcome(long id, string status, int? rowCount, string? error)
    {
        try
        {
            using var conn = _mysql.OpenApp();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "UPDATE `query_log` SET `status` = @status, `row_count` = COALESCE(@rows, `row_count`), " +
                "`error_message` = @err WHERE `id` = @id";
            cmd.Parameters.AddWithValue("@status", status);
            cmd.Parameters.AddWithValue("@rows", (object?)rowCount ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@err", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Nepavyko atnaujinti užklausų žurnalo įrašo.");
        }
    }

    /// <summary>
    /// Naujausi žurnalo įrašai (naujausi pirmi). Visi filtrai nebūtini: userId – tik to vartotojo klausimai,
    /// db – tik tos bazės (arba „*“), status – tik tokios būsenos.
    /// </summary>
    public List<HistoryItem> Query(long? userId, string? db, string? status, int limit)
    {
        limit = Math.Clamp(limit, 1, 500);
        var result = new List<HistoryItem>();

        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT q.`id`, q.`created_at`, q.`db_name`, q.`question`, q.`generated_sql`, q.`explanation`, " +
            "       q.`status`, q.`row_count`, q.`total_ms`, q.`user_id`, u.`username` " +
            "FROM `query_log` q LEFT JOIN `users` u ON u.`id` = q.`user_id` " +
            "WHERE (@uid IS NULL OR q.`user_id` = @uid) " +
            "  AND (@db IS NULL OR q.`db_name` = @db) " +
            "  AND (@status IS NULL OR q.`status` = @status) " +
            "ORDER BY q.`id` DESC LIMIT @limit";
        cmd.Parameters.AddWithValue("@uid", (object?)userId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@db", string.IsNullOrEmpty(db) ? (object)DBNull.Value : db);
        cmd.Parameters.AddWithValue("@status", string.IsNullOrEmpty(status) ? (object)DBNull.Value : status);
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new HistoryItem(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.GetDateTime(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? (int?)null : Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture),
                reader.IsDBNull(9) ? (long?)null : Convert.ToInt64(reader.GetValue(9), CultureInfo.InvariantCulture),
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return result;
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
