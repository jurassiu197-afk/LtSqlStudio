using System.Globalization;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>Vartotojo įrašas iš lentelės <c>users</c> (kartu su slaptažodžio maiša – į naršyklę nesiunčiamas).</summary>
public sealed record UserRecord(
    long Id, string Username, string Email, string PasswordHash, string Role,
    bool IsActive, string SecurityStamp, DateTime CreatedAt, DateTime? LastLoginAt)
{
    public const string AdminRole = "admin";
    public const string UserRole = "user";

    public bool IsAdmin => Role == AdminRole;

    public PublicUser ToPublic() => new(Id, Username, Email, Role, IsActive, CreatedAt, LastLoginAt);
}

/// <summary>
/// Vartotojų lentelė programos duomenų bazėje (<c>ltsqlstudio.users</c>). Vardas ir el. paštas unikalūs
/// (lyginama be didžiųjų / mažųjų raidžių). Kai pakeičiamas slaptažodis, rolė ar paskyra išjungiama,
/// atnaujinamas <c>security_stamp</c> – dėl to visos senos prisijungimo sesijos nustoja galioti.
/// </summary>
public sealed class UserStore
{
    private const string Columns =
        "id, username, email, password_hash, role, is_active, security_stamp, created_at, last_login_at";

    private const string CreateTableSql =
        "CREATE TABLE IF NOT EXISTS `users` (" +
        "`id` BIGINT NOT NULL AUTO_INCREMENT, " +
        "`username` VARCHAR(24) NOT NULL, " +
        "`email` VARCHAR(190) NOT NULL, " +
        "`password_hash` VARCHAR(255) NOT NULL, " +
        "`role` VARCHAR(10) NOT NULL DEFAULT 'user', " +
        "`is_active` TINYINT(1) NOT NULL DEFAULT 1, " +
        "`security_stamp` CHAR(32) NOT NULL, " +
        "`created_at` DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3), " +
        "`last_login_at` DATETIME(3) NULL, " +
        "PRIMARY KEY (`id`), " +
        "UNIQUE KEY `uq_users_username` (`username`), " +
        "UNIQUE KEY `uq_users_email` (`email`)" +
        ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci";

    private readonly MySqlConnections _mysql;

    public UserStore(MySqlConnections mysql)
    {
        _mysql = mysql;
    }

    public void EnsureCreated()
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = CreateTableSql;
        cmd.ExecuteNonQuery();
    }

    public long Count()
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM `users`";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public UserRecord? FindById(long id)
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM `users` WHERE `id` = @id LIMIT 1";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>Randa vartotoją pagal vartotojo vardą arba el. paštą (be didžiųjų / mažųjų raidžių skirtumo).</summary>
    public UserRecord? FindByLogin(string identifier)
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM `users` WHERE `username` = @i OR `email` = @i LIMIT 1";
        cmd.Parameters.AddWithValue("@i", identifier);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public bool UsernameTaken(string username) => Exists("username", username);

    public bool EmailTaken(string email) => Exists("email", email);

    private bool Exists(string column, string value)
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM `users` WHERE `{column}` = @v";
        cmd.Parameters.AddWithValue("@v", value);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    public List<UserRecord> ListAll(string? search)
    {
        var result = new List<UserRecord>();
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();

        if (string.IsNullOrWhiteSpace(search))
        {
            cmd.CommandText = $"SELECT {Columns} FROM `users` ORDER BY `created_at` DESC, `id` DESC LIMIT 1000";
        }
        else
        {
            cmd.CommandText =
                $"SELECT {Columns} FROM `users` WHERE `username` LIKE @q OR `email` LIKE @q " +
                "ORDER BY `created_at` DESC, `id` DESC LIMIT 1000";
            var escaped = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            cmd.Parameters.AddWithValue("@q", "%" + escaped + "%");
        }

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(Read(reader));
        return result;
    }

    /// <summary>Sukuria vartotoją ir grąžina jo numerį. Pasikartojantis vardas ar el. paštas – ValidationException.</summary>
    public long Create(string username, string email, string passwordHash, string role)
    {
        try
        {
            using var conn = _mysql.OpenApp();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO `users` (`username`, `email`, `password_hash`, `role`, `is_active`, `security_stamp`) " +
                "VALUES (@u, @e, @h, @r, 1, @s)";
            cmd.Parameters.AddWithValue("@u", username);
            cmd.Parameters.AddWithValue("@e", email);
            cmd.Parameters.AddWithValue("@h", passwordHash);
            cmd.Parameters.AddWithValue("@r", role);
            cmd.Parameters.AddWithValue("@s", NewStamp());
            cmd.ExecuteNonQuery();
            return cmd.LastInsertedId;
        }
        catch (MySqlException ex) when ((int)ex.ErrorCode == 1062)
        {
            var field = ex.Message.Contains("uq_users_email", StringComparison.OrdinalIgnoreCase) ? "email" : "username";
            throw new ValidationException(new Dictionary<string, string>
            {
                [field] = field == "email"
                    ? "Šis el. paštas jau užregistruotas."
                    : "Šis vartotojo vardas jau užimtas."
            });
        }
    }

    public void MarkLogin(long id) =>
        Execute("UPDATE `users` SET `last_login_at` = NOW(3) WHERE `id` = @id", ("@id", id));

    public void SetPassword(long id, string passwordHash) =>
        Execute("UPDATE `users` SET `password_hash` = @h, `security_stamp` = @s WHERE `id` = @id",
            ("@h", passwordHash), ("@s", NewStamp()), ("@id", id));

    public void SetRole(long id, string role) =>
        Execute("UPDATE `users` SET `role` = @r, `security_stamp` = @s WHERE `id` = @id",
            ("@r", role), ("@s", NewStamp()), ("@id", id));

    public void SetActive(long id, bool active) =>
        Execute("UPDATE `users` SET `is_active` = @a, `security_stamp` = @s WHERE `id` = @id",
            ("@a", active ? 1 : 0), ("@s", NewStamp()), ("@id", id));

    public void Delete(long id) =>
        Execute("DELETE FROM `users` WHERE `id` = @id", ("@id", id));

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var conn = _mysql.OpenApp();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        cmd.ExecuteNonQuery();
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private static UserRecord Read(MySqlDataReader reader) => new(
        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture) != 0,
        reader.GetString(6),
        reader.GetDateTime(7),
        reader.IsDBNull(8) ? (DateTime?)null : reader.GetDateTime(8));
}
