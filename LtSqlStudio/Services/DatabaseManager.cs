using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LtSqlStudio.Models;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// Valdo vartotojų duomenų bazes. Kiekviena puslapyje sukurta bazė yra atskira MySQL / MariaDB schema
/// „ltsql_vardas“ (ją matote ir phpMyAdmin). Visi pavadinimai tikrinami, o į SQL tekstą keliami tik
/// atbulinėse kabutėse (identifikatoriai), reikšmės visada perduodamos parametrais.
/// </summary>
public sealed class DatabaseManager
{
    public static readonly string[] ColumnTypes = { "INTEGER", "REAL", "TEXT", "DATE", "BOOLEAN" };
    public const int MaxPageSize = 200;

    // \z (ne $), kad pabaigoje nebūtų leidžiamas naujos eilutės simbolis.
    private static readonly Regex DbNameRx = new(@"^[\p{L}\p{N}_\-]{1,40}\z", RegexOptions.Compiled);
    private static readonly Regex IdentRx = new(@"^[\p{L}_][\p{L}\p{N}_]{0,62}\z", RegexOptions.Compiled);

    // Stulpelio tipas, kurį saugu įrašyti į CHANGE COLUMN (pvz., bigint(20), text, double, date, tinyint(1)).
    private static readonly Regex SimpleTypeRx = new(@"^[a-z]+(\(\d+(,\d+)?\))?( unsigned)?\z", RegexOptions.Compiled);

    // Vartotojo bazės schema: ltsql_u{vartotojo id}_{pavadinimas}
    private static readonly Regex OwnedSchemaRx = new(@"^ltsql_u(\d{1,18})_(.+)\z", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly JsonSerializerOptions PromptJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly MySqlConnections _mysql;
    private readonly LimitsOptions _limits;

    public DatabaseManager(MySqlConnections mysql, IOptions<LimitsOptions> limits)
    {
        _mysql = mysql;
        _limits = limits.Value;
    }

    /// <summary>Stulpelio aprašas: UiType yra sąsajos tipas (INTEGER, REAL, TEXT, DATE, BOOLEAN), RawType – tikras MySQL tipas.</summary>
    internal sealed record ColumnMeta(string Name, string UiType, string RawType, bool IsPrimaryKey, bool IsNullable)
    {
        public ColumnInfo ToInfo() => new(Name, UiType, IsPrimaryKey);
    }

    // =====================================================================
    //  Duomenų bazės (kiekviena priklauso vienam vartotojui)
    // =====================================================================

    /// <summary>Vartotojo bazių schemų priešdėlis, pvz., „ltsql_u5_“. Pabaigoje esantis „_“ neleidžia supainioti u5 ir u51.</summary>
    public static string OwnerPrefix(long ownerId) => $"{MySqlConnections.DatabasePrefix}u{ownerId}_";

    /// <summary>
    /// MySQL schemos pavadinimas bazei, kurią puslapyje vartotojas ownerId pavadino name.
    /// Savininkas įrašytas į patį pavadinimą, todėl vartotojas negali pasiekti kito vartotojo bazės.
    /// </summary>
    public static string SchemaFor(long ownerId, string? name)
    {
        if (ownerId <= 0)
            throw new UserFacingException("Reikia prisijungti.", 401);

        if (string.IsNullOrEmpty(name) || !DbNameRx.IsMatch(name))
            throw new UserFacingException(
                "Duomenų bazės pavadinime leidžiamos raidės, skaičiai, brūkšnelis ir pabraukimas (iki 40 simbolių).");

        return OwnerPrefix(ownerId) + name;
    }

    /// <summary>Visos vartotojo bazės su dydžiu ir eilučių skaičiumi.</summary>
    public List<DatabaseInfo> ListDatabases(long ownerId)
    {
        using var conn = _mysql.OpenAdmin();
        return ReadDatabases(conn, OwnerPrefix(ownerId)).Select(x => x.Info).ToList();
    }

    /// <summary>Visų vartotojų bazės (administratoriui).</summary>
    public List<OwnedDatabase> ListAll()
    {
        using var conn = _mysql.OpenAdmin();
        return ReadDatabases(conn, MySqlConnections.DatabasePrefix + "u");
    }

    /// <summary>Vartotojo bazių schemų pavadinimai (tikri serverio) ir pavadinimai, rodomi puslapyje.</summary>
    public List<(string Schema, string Name)> ListSchemasOf(long ownerId)
    {
        using var conn = _mysql.OpenAdmin();
        return ReadSchemaNames(conn, OwnerPrefix(ownerId));
    }

    public void CreateDatabase(long ownerId, string? name, bool enforceLimit = true)
    {
        var schema = SchemaFor(ownerId, name);

        using var conn = _mysql.OpenAdmin();

        if (enforceLimit && _limits.MaxDatabasesPerUser > 0
            && ReadSchemaNames(conn, OwnerPrefix(ownerId)).Count >= _limits.MaxDatabasesPerUser)
        {
            throw new UserFacingException(
                $"Pasiektas duomenų bazių limitas ({_limits.MaxDatabasesPerUser}). Ištrinkite nebereikalingą bazę.", 403);
        }

        if (FindSchema(conn, schema) is not null)
            throw new UserFacingException($"Duomenų bazė „{name}“ jau egzistuoja.", 409);

        try
        {
            // Kolacija patikrinta MySqlConnections konstruktoriuje, todėl ją saugu įrašyti į tekstą.
            Exec(conn,
                $"CREATE DATABASE {Quote(schema)} CHARACTER SET {MySqlConnections.CharacterSet} COLLATE {_mysql.Collation}");
        }
        catch (MySqlException ex) when ((int)ex.ErrorCode == 1007)
        {
            throw new UserFacingException($"Duomenų bazė „{name}“ jau egzistuoja.", 409);
        }
    }

    public void DeleteDatabase(long ownerId, string? name)
    {
        var schema = SchemaFor(ownerId, name);

        using var conn = _mysql.OpenAdmin();
        var existing = FindSchema(conn, schema)
                       ?? throw new UserFacingException($"Duomenų bazė „{name}“ nerasta.", 404);

        Exec(conn, $"DROP DATABASE {Quote(existing)}");
    }

    /// <summary>Ištrina visas vartotojo bazes (kai administratorius ištrina vartotoją). Grąžina, kiek bazių ištrinta.</summary>
    public int DeleteAllOf(long ownerId)
    {
        using var conn = _mysql.OpenAdmin();
        var schemas = ReadSchemaNames(conn, OwnerPrefix(ownerId));
        foreach (var (schema, _) in schemas)
            Exec(conn, $"DROP DATABASE {Quote(schema)}");
        return schemas.Count;
    }

    private static List<(string Schema, string Name)> ReadSchemaNames(MySqlConnection conn, string prefix)
    {
        var found = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE LEFT(SCHEMA_NAME, @len) = @prefix ORDER BY SCHEMA_NAME";
            cmd.Parameters.AddWithValue("@len", prefix.Length);
            cmd.Parameters.AddWithValue("@prefix", prefix);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                found.Add(Str(reader, 0));
        }

        var result = new List<(string Schema, string Name)>();
        foreach (var schema in found)
        {
            var match = OwnedSchemaRx.Match(schema);
            if (match.Success && DbNameRx.IsMatch(match.Groups[2].Value))
                result.Add((schema, match.Groups[2].Value));
        }

        return result;
    }

    private static List<OwnedDatabase> ReadDatabases(MySqlConnection conn, string prefix)
    {
        var found = new List<(string Schema, long Size, int Tables)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT s.SCHEMA_NAME, " +
                "       COALESCE(SUM(t.DATA_LENGTH + t.INDEX_LENGTH), 0), " +
                "       COUNT(t.TABLE_NAME) " +
                "FROM information_schema.SCHEMATA s " +
                "LEFT JOIN information_schema.TABLES t " +
                "       ON t.TABLE_SCHEMA = s.SCHEMA_NAME AND t.TABLE_TYPE = 'BASE TABLE' " +
                "WHERE LEFT(s.SCHEMA_NAME, @len) = @prefix " +
                "GROUP BY s.SCHEMA_NAME " +
                "ORDER BY s.SCHEMA_NAME";
            cmd.Parameters.AddWithValue("@len", prefix.Length);
            cmd.Parameters.AddWithValue("@prefix", prefix);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                found.Add((
                    Str(reader, 0),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture)));
            }
        }

        var result = new List<OwnedDatabase>();
        foreach (var (schema, size, tables) in found)
        {
            var match = OwnedSchemaRx.Match(schema);
            if (!match.Success || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var owner))
                continue;

            var name = match.Groups[2].Value;
            if (!DbNameRx.IsMatch(name))
                continue;

            var rows = TableRowCounts(conn, schema);
            result.Add(new OwnedDatabase(owner, new DatabaseInfo(name, size, tables, rows.Sum(), rows)));
        }

        return result;
    }

    /// <summary>Eilučių skaičius kiekvienoje lentelėje (pagal lentelės pavadinimą). Labai didelėms lentelėms naudojamas įvertis.</summary>
    private static List<long> TableRowCounts(MySqlConnection conn, string schema)
    {
        var tables = new List<(string Name, long Estimate)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT TABLE_NAME, COALESCE(TABLE_ROWS, 0) FROM information_schema.TABLES " +
                "WHERE TABLE_SCHEMA = @s AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME";
            cmd.Parameters.AddWithValue("@s", schema);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                tables.Add((Str(reader, 0), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture)));
        }

        var counts = new List<long>();
        foreach (var (name, estimate) in tables)
        {
            if (estimate > 200_000)
            {
                counts.Add(estimate);
                continue;
            }

            try
            {
                counts.Add(Convert.ToInt64(
                    Scalar(conn, $"SELECT COUNT(*) FROM {Quote(schema)}.{Quote(name)}"), CultureInfo.InvariantCulture));
            }
            catch (MySqlException)
            {
                counts.Add(estimate);
            }
        }

        return counts;
    }

    public SchemaInfo GetSchema(long owner, string db)
    {
        using var conn = OpenConnection(owner, db);
        var tables = new List<TableInfo>();

        foreach (var table in ListTableNames(conn))
        {
            var columns = GetColumns(conn, table);
            var count = Convert.ToInt64(Scalar(conn, $"SELECT COUNT(*) FROM {Quote(table)}"), CultureInfo.InvariantCulture);
            tables.Add(new TableInfo(table, columns.Select(c => c.ToInfo()).ToList(), count));
        }

        return new SchemaInfo(db, tables);
    }

    // =====================================================================
    //  Lentelės ir stulpeliai
    // =====================================================================

    public void CreateTable(long owner, string db, CreateTableRequest request)
    {
        ValidateIdentifier(request.Name, "lentelės pavadinimas");

        if (request.Columns is null || request.Columns.Count == 0)
            throw new UserFacingException("Pridėkite bent vieną stulpelį.");

        // "id" sukuriamas automatiškai ir naudojamas eilučių redagavimui.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id" };
        var definitions = new List<string> { "`id` BIGINT NOT NULL AUTO_INCREMENT" };

        foreach (var column in request.Columns)
        {
            ValidateIdentifier(column.Name, "stulpelio pavadinimas");
            var type = NormalizeType(column.Type);

            if (!seen.Add(column.Name))
                throw new UserFacingException(
                    $"Stulpelio pavadinimas „{column.Name}“ kartojasi arba yra rezervuotas (id kuriamas automatiškai).");

            definitions.Add($"{Quote(column.Name)} {SqlType(type)} NULL");
        }

        definitions.Add("PRIMARY KEY (`id`)");

        using var conn = OpenConnection(owner, db);
        if (FindTable(conn, request.Name) is not null)
            throw new UserFacingException($"Lentelė „{request.Name}“ jau egzistuoja.", 409);

        Exec(conn, $"CREATE TABLE {Quote(request.Name)} ({string.Join(", ", definitions)}) ENGINE=InnoDB");
    }

    public void RenameTable(long owner, string db, string table, string? newName)
    {
        ValidateIdentifier(newName, "lentelės pavadinimas");

        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);

        if (FindTable(conn, newName!) is not null
            && !string.Equals(current, newName, StringComparison.OrdinalIgnoreCase))
            throw new UserFacingException($"Lentelė „{newName}“ jau egzistuoja.", 409);

        if (string.Equals(current, newName, StringComparison.Ordinal))
            return; // nieko keisti nereikia

        if (string.Equals(current, newName, StringComparison.OrdinalIgnoreCase))
        {
            // Pervadinimas, kuris skiriasi tik raidžių dydžiu, ne visose sistemose veikia tiesiogiai
            // (pvz., Windows MySQL pavadinimus saugo mažosiomis raidėmis), todėl keičiame per laikiną pavadinimą.
            var temp = "tmp_" + Guid.NewGuid().ToString("N");
            Exec(conn, $"RENAME TABLE {Quote(current)} TO {Quote(temp)}");
            Exec(conn, $"RENAME TABLE {Quote(temp)} TO {Quote(newName!)}");
            return;
        }

        Exec(conn, $"RENAME TABLE {Quote(current)} TO {Quote(newName!)}");
    }

    public void DropTable(long owner, string db, string table)
    {
        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        Exec(conn, $"DROP TABLE {Quote(current)}");
    }

    public void AddColumn(long owner, string db, string table, ColumnDefinition column)
    {
        ValidateIdentifier(column.Name, "stulpelio pavadinimas");
        var type = NormalizeType(column.Type);

        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var existing = GetColumns(conn, current);

        if (existing.Any(c => string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase)))
            throw new UserFacingException($"Stulpelis „{column.Name}“ jau egzistuoja.", 409);

        Exec(conn, $"ALTER TABLE {Quote(current)} ADD COLUMN {Quote(column.Name)} {SqlType(type)} NULL");
    }

    public void RenameColumn(long owner, string db, string table, string column, string? newName)
    {
        ValidateIdentifier(newName, "stulpelio pavadinimas");

        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var existing = GetColumns(conn, current);
        var target = RequireColumn(existing, column);

        if (target.IsPrimaryKey)
            throw new UserFacingException("Stulpelio „id“ pervadinti negalima.");

        if (existing.Any(c => string.Equals(c.Name, newName, StringComparison.OrdinalIgnoreCase)
                              && !string.Equals(c.Name, target.Name, StringComparison.OrdinalIgnoreCase)))
            throw new UserFacingException($"Stulpelis „{newName}“ jau egzistuoja.", 409);

        if (string.Equals(target.Name, newName, StringComparison.Ordinal))
            return; // nieko keisti nereikia

        if (string.Equals(target.Name, newName, StringComparison.OrdinalIgnoreCase))
        {
            // Tas pats triukas kaip pervadinant lentelę: raidžių dydžio pakeitimas per laikiną pavadinimą.
            var temp = "tmp_" + Guid.NewGuid().ToString("N");
            RenameColumnSql(conn, current, target, temp);
            RenameColumnSql(conn, current, target with { Name = temp }, newName!);
            return;
        }

        RenameColumnSql(conn, current, target, newName!);
    }

    public void DropColumn(long owner, string db, string table, string column)
    {
        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var existing = GetColumns(conn, current);
        var target = RequireColumn(existing, column);

        if (target.IsPrimaryKey)
            throw new UserFacingException("Stulpelio „id“ ištrinti negalima.");

        if (existing.Count <= 2)
            throw new UserFacingException("Lentelėje turi likti bent vienas stulpelis (be „id“).");

        Exec(conn, $"ALTER TABLE {Quote(current)} DROP COLUMN {Quote(target.Name)}");
    }

    private static void RenameColumnSql(MySqlConnection conn, string table, ColumnMeta column, string newName)
    {
        try
        {
            // MySQL 8 ir MariaDB 10.5.2+.
            Exec(conn, $"ALTER TABLE {Quote(table)} RENAME COLUMN {Quote(column.Name)} TO {Quote(newName)}");
        }
        catch (MySqlException ex) when ((int)ex.ErrorCode == 1064)
        {
            // Senesnė MariaDB (pvz., 10.4 iš XAMPP) neturi RENAME COLUMN – naudojame CHANGE COLUMN,
            // kuriame reikia pakartoti stulpelio tipą.
            if (!SimpleTypeRx.IsMatch(column.RawType))
                throw new UserFacingException(
                    $"Šio stulpelio tipo ({column.RawType}) čia pervadinti negalima – pervadinkite jį phpMyAdmin.");

            var nullability = column.IsNullable ? "NULL" : "NOT NULL";
            Exec(conn,
                $"ALTER TABLE {Quote(table)} CHANGE COLUMN {Quote(column.Name)} {Quote(newName)} {column.RawType} {nullability}");
        }
    }

    // =====================================================================
    //  Eilutės
    // =====================================================================

    public RowsPage GetRows(long owner, string db, string table, int page, int pageSize)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var columns = GetColumns(conn, current);
        var key = PrimaryKey(columns);
        var total = Convert.ToInt64(Scalar(conn, $"SELECT COUNT(*) FROM {Quote(current)}"), CultureInfo.InvariantCulture);

        var rows = new List<List<object?>>();
        using (var cmd = conn.CreateCommand())
        {
            // Be pirminio rakto eilučių tvarka neapibrėžta, todėl rūšiuojame pagal pirmą stulpelį.
            var order = key is null ? "1" : Quote(key.Name);
            cmd.CommandText = $"SELECT * FROM {Quote(current)} ORDER BY {order} LIMIT @limit OFFSET @offset";
            cmd.Parameters.AddWithValue("@limit", pageSize);
            cmd.Parameters.AddWithValue("@offset", (long)(page - 1) * pageSize);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                rows.Add(ReadRow(reader));
        }

        return new RowsPage(columns.Select(c => c.ToInfo()).ToList(), rows, total, page, pageSize);
    }

    public long InsertRow(long owner, string db, string table, Dictionary<string, JsonElement>? values)
    {
        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var columns = GetColumns(conn, current);
        var data = BuildRowData(columns, values);

        using var cmd = conn.CreateCommand();
        if (data.Count == 0)
        {
            cmd.CommandText = $"INSERT INTO {Quote(current)} () VALUES ()";
        }
        else
        {
            var names = string.Join(", ", data.Select(d => Quote(d.Name)));
            var parameters = string.Join(", ", data.Select((_, i) => "@p" + i));
            cmd.CommandText = $"INSERT INTO {Quote(current)} ({names}) VALUES ({parameters})";
            for (var i = 0; i < data.Count; i++)
                cmd.Parameters.AddWithValue("@p" + i, data[i].Value ?? DBNull.Value);
        }

        cmd.ExecuteNonQuery();
        return cmd.LastInsertedId;
    }

    public void UpdateRow(long owner, string db, string table, long id, Dictionary<string, JsonElement>? values)
    {
        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var columns = GetColumns(conn, current);
        var key = RequirePrimaryKey(current, columns);
        var data = BuildRowData(columns, values);

        if (data.Count == 0)
            return;

        var assignments = string.Join(", ", data.Select((d, i) => $"{Quote(d.Name)} = @p{i}"));

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"UPDATE {Quote(current)} SET {assignments} WHERE {Quote(key.Name)} = @id";
        for (var i = 0; i < data.Count; i++)
            cmd.Parameters.AddWithValue("@p" + i, data[i].Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);

        // Prisijungime UseAffectedRows = false, todėl čia grąžinamas RASTŲ eilučių skaičius.
        if (cmd.ExecuteNonQuery() == 0)
            throw new UserFacingException($"Eilutė, kurios id = {id}, nerasta.", 404);
    }

    public void DeleteRow(long owner, string db, string table, long id)
    {
        using var conn = OpenConnection(owner, db);
        var current = ResolveTable(conn, table);
        var key = RequirePrimaryKey(current, GetColumns(conn, current));

        var affected = Exec(conn, $"DELETE FROM {Quote(current)} WHERE {Quote(key.Name)} = @id", ("@id", id));
        if (affected == 0)
            throw new UserFacingException($"Eilutė, kurios id = {id}, nerasta.", 404);
    }

    // =====================================================================
    //  Schema DI užklausai
    // =====================================================================

    /// <summary>
    /// Tekstinis vienos bazės schemos aprašas, kurį gauna DI. Grąžina tuščią tekstą, jei lentelių nėra.
    /// Į jį įtraukiama keli pavyzdinių eilučių (jei sampleRows &gt; 0), kad DI matytų reikšmių formatą.
    /// Skaitoma tik skaitymo teisėmis.
    /// </summary>
    public string DescribeForPrompt(long owner, string db, int sampleRows)
    {
        using var conn = OpenConnection(owner, db, readOnly: true);
        var sb = new StringBuilder();
        DescribeTables(conn, null, sampleRows, sb);
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Visų vartotojo bazių aprašas (klausimui, užduodamam iš pradžios puslapio). Lentelės rašomos su pilnais
    /// pavadinimais `schema`.`lentelė`, nes užklausa gali jungti skirtingas bazes. Tuščias tekstas – lentelių nėra.
    /// </summary>
    public string DescribeAllForPrompt(long owner, int sampleRows)
    {
        var sb = new StringBuilder();

        foreach (var (schema, name) in ListSchemasOf(owner))
        {
            using var conn = _mysql.OpenReadOnly(schema);
            var part = new StringBuilder();
            DescribeTables(conn, schema, Math.Min(sampleRows, 2), part);
            if (part.Length == 0)
                continue;

            sb.AppendLine($"DATABASE \"{name}\" (schema {Quote(schema)})");
            sb.Append(part);
        }

        var body = sb.ToString().Trim();
        if (body.Length == 0)
            return "";

        return
            "MODE: several databases. Every table below is written with its full name `schema`.`table`. " +
            "In the query ALWAYS use these full names (a table name without its schema will fail). " +
            "Tables from different databases may be combined with JOIN or UNION.\n\n" + body;
    }

    private static string TableRef(string? schema, string table) =>
        schema is null ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";

    private static void DescribeTables(MySqlConnection conn, string? schema, int sampleRows, StringBuilder sb)
    {
        foreach (var table in ListTableNames(conn))
        {
            var columns = GetColumns(conn, table);
            var reference = TableRef(schema, table);
            var count = Convert.ToInt64(Scalar(conn, $"SELECT COUNT(*) FROM {reference}"), CultureInfo.InvariantCulture);

            sb.AppendLine($"TABLE {reference}  -- {count} rows");
            foreach (var column in columns)
            {
                var pk = column.IsPrimaryKey ? " PRIMARY KEY" : "";
                var hint = column.UiType == "BOOLEAN" ? "  -- boolean: 1 = yes, 0 = no" : "";
                sb.AppendLine($"  {Quote(column.Name)} {column.RawType}{pk}{hint}");
            }

            if (sampleRows > 0 && count > 0)
            {
                sb.AppendLine("  Sample rows:");
                using var cmd = conn.CreateCommand();
                var key = PrimaryKey(columns);
                var order = key is null ? "" : $" ORDER BY {Quote(key.Name)}";
                cmd.CommandText = $"SELECT * FROM {reference}{order} LIMIT @n";
                cmd.Parameters.AddWithValue("@n", Math.Min(sampleRows, 10));
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var values = ReadRow(reader);
                    var row = new Dictionary<string, object?>();
                    for (var i = 0; i < values.Count; i++)
                    {
                        var value = values[i];
                        if (value is string s && s.Length > 60)
                            value = s[..60] + "…";
                        row[reader.GetName(i)] = value;
                    }

                    sb.AppendLine("    " + JsonSerializer.Serialize(row, PromptJson));
                }
            }

            sb.AppendLine();
        }
    }

    // =====================================================================
    //  Pavyzdinė duomenų bazė
    // =====================================================================

    public string CreateSampleDatabase(long owner, bool enforceLimit = true)
    {
        const string name = "pavyzdys";
        CreateDatabase(owner, name, enforceLimit);

        try
        {
            FillSampleDatabase(owner, name);
        }
        catch (Exception)
        {
            // Nepavykus iki galo, nepalikti pusiau sukurtos bazės.
            try
            {
                DeleteDatabase(owner, name);
            }
            catch (Exception)
            {
                // pagrindinė klaida svarbesnė
            }

            throw;
        }

        return name;
    }

    // =====================================================================
    //  Duomenų bazė, sukurta per DI skydelį (pavadinimas, lentelė, stulpeliai, eilutės)
    // =====================================================================

    public const int MaxCreateColumns = 12;
    public const int MaxCreateRows = 50;
    public const string DefaultTableName = "duomenys";

    /// <summary>
    /// Sukuria duomenų bazę su viena lentele, stulpeliais ir (nebūtinai) eilutėmis. Pirmiausia patikrinami visi
    /// pavadinimai ir reikšmės, ir tik tada kuriama. Jei kuriant įvyksta klaida, pusiau sukurta bazė ištrinama.
    /// </summary>
    public CreatedDatabase CreateDatabaseFromSpec(long ownerId, CreateDatabaseSpec spec, bool enforceLimit = true)
    {
        var name = (spec.Name ?? "").Trim();
        SchemaFor(ownerId, name); // tikrina bazės pavadinimą

        var tableName = string.IsNullOrWhiteSpace(spec.TableName) ? DefaultTableName : spec.TableName.Trim();
        ValidateIdentifier(tableName, "lentelės pavadinimas");

        var requested = spec.Columns ?? new List<ColumnDefinition>();
        if (requested.Count == 0)
            throw new UserFacingException("Nurodykite bent vieną stulpelį.");
        if (requested.Count > MaxCreateColumns)
            throw new UserFacingException(
                $"Iš karto galima sukurti daugiausia {MaxCreateColumns} stulpelių. Kitus pridėsite vėliau skiltyje „Lentelės“.");

        var rowCount = spec.Rows;
        if (rowCount < 0 || rowCount > MaxCreateRows)
            throw new UserFacingException($"Eilučių skaičius turi būti nuo 0 iki {MaxCreateRows}.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id" };
        var definitions = new List<ColumnDefinition>();
        var metas = new List<ColumnMeta>();
        foreach (var column in requested)
        {
            var columnName = (column.Name ?? "").Trim();
            ValidateIdentifier(columnName, "stulpelio pavadinimas");
            var type = NormalizeType(column.Type);

            if (!seen.Add(columnName))
                throw new UserFacingException(
                    $"Stulpelio pavadinimas „{columnName}“ kartojasi arba yra rezervuotas (id kuriamas automatiškai).");

            definitions.Add(new ColumnDefinition(columnName, type));
            metas.Add(new ColumnMeta(columnName, type, SqlType(type).ToLowerInvariant(), false, true));
        }

        // Reikšmes paverčiame tipais dar nieko nesukūrę, kad klaidos atveju neliktų pusiau sukurtos bazės.
        var values = spec.Values ?? new List<List<string?>>();
        if (values.Count > rowCount)
            throw new UserFacingException("Reikšmių eilučių yra daugiau, nei nurodytas eilučių skaičius.");

        var prepared = new List<object?[]>();
        for (var r = 0; r < rowCount; r++)
        {
            var source = r < values.Count ? values[r] : null;
            if (source is not null && source.Count > metas.Count)
                throw new UserFacingException($"{r + 1}. eilutėje reikšmių yra daugiau nei stulpelių.");

            var row = new object?[metas.Count];
            for (var c = 0; c < metas.Count; c++)
            {
                var text = source is not null && c < source.Count ? source[c] : null;
                if (string.IsNullOrWhiteSpace(text))
                    continue; // tuščias laukas = NULL

                try
                {
                    row[c] = ConvertValue(metas[c], JsonSerializer.SerializeToElement(text));
                }
                catch (UserFacingException ex)
                {
                    throw new UserFacingException($"{r + 1}. eilutė: {ex.Message}");
                }
            }

            prepared.Add(row);
        }

        CreateDatabase(ownerId, name, enforceLimit);

        try
        {
            CreateTable(ownerId, name, new CreateTableRequest(tableName, definitions));
            if (prepared.Count > 0)
                InsertPrepared(ownerId, name, tableName, metas, prepared);
        }
        catch (Exception)
        {
            // Nepavykus iki galo, nepalikti pusiau sukurtos bazės.
            try
            {
                DeleteDatabase(ownerId, name);
            }
            catch (Exception)
            {
                // pagrindinė klaida svarbesnė
            }

            throw;
        }

        return new CreatedDatabase(name, tableName, metas.Count, rowCount);
    }

    internal void InsertPrepared(
        long ownerId, string db, string table, List<ColumnMeta> columns, List<object?[]> rows)
    {
        using var conn = OpenConnection(ownerId, db);
        using var transaction = conn.BeginTransaction();

        var names = string.Join(", ", columns.Select(c => Quote(c.Name)));
        var parameters = string.Join(", ", columns.Select((_, i) => "@p" + i));
        var sql = $"INSERT INTO {Quote(table)} ({names}) VALUES ({parameters})";

        foreach (var row in rows)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = sql;
            for (var i = 0; i < columns.Count; i++)
                cmd.Parameters.AddWithValue("@p" + i, row[i] ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private void FillSampleDatabase(long owner, string name)
    {
        using var conn = OpenConnection(owner, name);

        Exec(conn,
            "CREATE TABLE `klientai` (" +
            "`id` BIGINT NOT NULL AUTO_INCREMENT, " +
            "`vardas` TEXT NULL, `pavarde` TEXT NULL, `miestas` TEXT NULL, " +
            "`el_pastas` TEXT NULL, `registracijos_data` DATE NULL, " +
            "PRIMARY KEY (`id`)) ENGINE=InnoDB");

        Exec(conn,
            "CREATE TABLE `uzsakymai` (" +
            "`id` BIGINT NOT NULL AUTO_INCREMENT, " +
            "`klientas_id` BIGINT NULL, `produktas` TEXT NULL, `kaina` DOUBLE NULL, " +
            "`uzsakymo_data` DATE NULL, `apmoketas` TINYINT(1) NULL, " +
            "PRIMARY KEY (`id`)) ENGINE=InnoDB");

        var clients = new (string Vardas, string Pavarde, string Miestas, string Email, string Data)[]
        {
            ("Jonas", "Petraitis", "Kaunas", "jonas.petraitis@example.lt", "2024-02-14"),
            ("Ona", "Kazlauskienė", "Vilnius", "ona.kazlauskiene@example.lt", "2024-03-02"),
            ("Tomas", "Šimkus", "Klaipėda", "tomas.simkus@example.lt", "2024-05-21"),
            ("Rūta", "Žukauskaitė", "Kaunas", "ruta.zukauskaite@example.lt", "2024-08-09"),
            ("Andrius", "Jankauskas", "Šiauliai", "andrius.jankauskas@example.lt", "2025-01-17"),
            ("Gintarė", "Stankevičiūtė", "Panevėžys", "gintare.stankeviciute@example.lt", "2025-04-03"),
            ("Mantas", "Vasiliauskas", "Vilnius", "mantas.vasiliauskas@example.lt", "2025-06-25"),
            ("Lina", "Kavaliauskaitė", "Kaunas", "lina.kavaliauskaite@example.lt", "2025-09-11"),
            ("Darius", "Butkus", "Klaipėda", "darius.butkus@example.lt", "2026-01-30"),
            ("Eglė", "Žilinskaitė", "Alytus", "egle.zilinskaite@example.lt", "2026-03-18")
        };

        foreach (var c in clients)
        {
            Exec(conn,
                "INSERT INTO `klientai` (`vardas`, `pavarde`, `miestas`, `el_pastas`, `registracijos_data`) " +
                "VALUES (@a, @b, @c, @d, @e)",
                ("@a", c.Vardas), ("@b", c.Pavarde), ("@c", c.Miestas), ("@d", c.Email), ("@e", c.Data));
        }

        var orders = new (long Klientas, string Produktas, double Kaina, string Data, long Apmoketas)[]
        {
            (1, "Nešiojamas kompiuteris", 899.99, "2025-11-05", 1),
            (1, "Pelė", 19.50, "2026-01-12", 1),
            (2, "Monitorius", 229.00, "2026-02-03", 1),
            (2, "Klaviatūra", 49.90, "2026-02-03", 1),
            (3, "Telefonas", 650.00, "2026-03-14", 1),
            (3, "Ausinės", 79.00, "2026-04-22", 0),
            (4, "Planšetė", 320.00, "2026-05-09", 1),
            (4, "Spausdintuvas", 140.00, "2026-06-01", 1),
            (5, "Kėdė", 110.00, "2026-06-18", 0),
            (5, "Stalas", 245.50, "2026-07-02", 1),
            (6, "Nešiojamas kompiuteris", 1199.00, "2026-07-20", 1),
            (6, "Pelė", 19.50, "2026-07-20", 1),
            (7, "Ausinės", 79.00, "2026-08-11", 1),
            (7, "Monitorius", 229.00, "2026-09-04", 0),
            (8, "Telefonas", 720.00, "2026-09-15", 1),
            (8, "Klaviatūra", 49.90, "2026-09-15", 1),
            (9, "Planšetė", 320.00, "2026-10-02", 0),
            (9, "Kėdė", 110.00, "2026-10-10", 1),
            (10, "Nešiojamas kompiuteris", 999.00, "2026-10-21", 1),
            (10, "Spausdintuvas", 140.00, "2026-10-25", 0)
        };

        foreach (var o in orders)
        {
            Exec(conn,
                "INSERT INTO `uzsakymai` (`klientas_id`, `produktas`, `kaina`, `uzsakymo_data`, `apmoketas`) " +
                "VALUES (@a, @b, @c, @d, @e)",
                ("@a", o.Klientas), ("@b", o.Produktas), ("@c", o.Kaina), ("@d", o.Data), ("@e", o.Apmoketas));
        }
    }

    // =====================================================================
    //  Prisijungimai
    // =====================================================================

    /// <summary>
    /// Atidaro vartotojo duomenų bazės prisijungimą. readOnly = true naudoja naudotoją, turintį tik SELECT teisę.
    /// </summary>
    public MySqlConnection OpenConnection(long owner, string dbName, bool readOnly = false)
    {
        var schema = SchemaFor(owner, dbName);

        try
        {
            return readOnly ? _mysql.OpenReadOnly(schema) : _mysql.OpenAdmin(schema);
        }
        catch (MySqlException ex) when ((int)ex.ErrorCode is 1049 or 1044)
        {
            // 1049 – tokios schemos nėra; 1044 – naudotojas neturi teisių tokiai schemai.
            throw new UserFacingException($"Duomenų bazė „{dbName}“ nerasta.", 404);
        }
    }

    /// <summary>
    /// Skaitymo prisijungimas be numatytosios bazės (užklausoms per visas vartotojo bazes). Kokias schemas
    /// užklausa gali minėti, patikrina <see cref="SqlGuard"/>.
    /// </summary>
    public MySqlConnection OpenAllReadOnly() => _mysql.OpenReadOnly(null);

    // =====================================================================
    //  Pagalbiniai metodai
    // =====================================================================

    /// <summary>Paverčia nuskaitytą eilutę JSON tinkamomis reikšmėmis (datos – tekstu, BLOB – aprašu).</summary>
    internal static List<object?> ReadRow(DbDataReader reader)
    {
        var row = new List<object?>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var value = reader.GetValue(i);
            row.Add(value switch
            {
                DBNull => null,
                byte[] bytes => $"[BLOB {bytes.Length} B]",
                DateTime dt => dt.TimeOfDay == TimeSpan.Zero
                    ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                TimeSpan ts => ts.ToString(),
                double d when !double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
                string or sbyte or byte or short or ushort or int or uint or long or ulong
                    or float or double or decimal or bool => value,
                _ => value.ToString() // pvz., geometrijos tipai
            });
        }

        return row;
    }

    /// <summary>Tekstas iš information_schema stulpelio (kai kuriose versijose grąžinamas kaip baitai).</summary>
    private static string Str(DbDataReader reader, int ordinal)
    {
        return reader.GetValue(ordinal) switch
        {
            string s => s,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            DBNull => "",
            var other => Convert.ToString(other, CultureInfo.InvariantCulture) ?? ""
        };
    }

    /// <summary>Randa schemą ignoruodama raidžių dydį; grąžina tikrąjį serverio pavadinimą arba null.</summary>
    private static string? FindSchema(MySqlConnection conn, string schema)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @n";
        cmd.Parameters.AddWithValue("@n", schema);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var existing = Str(reader, 0);
            if (string.Equals(existing, schema, StringComparison.OrdinalIgnoreCase))
                return existing;
        }

        return null;
    }

    internal static void ValidateIdentifier(string? name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || !IdentRx.IsMatch(name))
            throw new UserFacingException(
                $"Netinkamas {what}. Leidžiamos raidės (ir lietuviškos), skaičiai ir pabraukimas; " +
                "negali prasidėti skaičiumi; iki 63 simbolių.");
    }

    internal static string NormalizeType(string? type)
    {
        var upper = (type ?? "").Trim().ToUpperInvariant();
        if (!ColumnTypes.Contains(upper))
            throw new UserFacingException(
                $"Nežinomas stulpelio tipas „{type}“. Galimi: {string.Join(", ", ColumnTypes)}.");
        return upper;
    }

    /// <summary>Sąsajos tipas -> MySQL tipas.</summary>
    internal static string SqlType(string uiType) => uiType switch
    {
        "INTEGER" => "BIGINT",
        "REAL" => "DOUBLE",
        "TEXT" => "TEXT",
        "DATE" => "DATE",
        "BOOLEAN" => "TINYINT(1)",
        _ => throw new UserFacingException($"Nežinomas stulpelio tipas „{uiType}“.")
    };

    /// <summary>MySQL tipas -> sąsajos tipas (ir stulpeliams, sukurtiems tiesiogiai phpMyAdmin).</summary>
    private static string ToUiType(string dataType, string columnType)
    {
        var type = dataType.ToLowerInvariant();

        if (type == "tinyint" && columnType.StartsWith("tinyint(1)", StringComparison.OrdinalIgnoreCase))
            return "BOOLEAN";

        return type switch
        {
            "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" => "INTEGER",
            "decimal" or "numeric" or "float" or "double" or "real" => "REAL",
            "date" => "DATE",
            _ => "TEXT"
        };
    }

    /// <summary>Reikšmė, paversta stulpelio tipo reikšme (tas pats tikrinimas kaip įvedant eilutę formoje).</summary>
    internal static object? ConvertForColumn(ColumnInfo column, JsonElement element) =>
        ConvertValue(new ColumnMeta(column.Name, column.Type, "", column.IsPrimaryKey, true), element);

    internal static string Quote(string identifier) => "`" + identifier.Replace("`", "``") + "`";

    internal static ColumnMeta RequireColumn(List<ColumnMeta> columns, string name)
    {
        var found = columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found is null)
            throw new UserFacingException($"Stulpelis „{name}“ nerastas.", 404);
        return found;
    }

    internal static ColumnMeta? PrimaryKey(List<ColumnMeta> columns)
    {
        var keys = columns.Where(c => c.IsPrimaryKey).ToList();
        return keys.Count == 1 ? keys[0] : null;
    }

    private static ColumnMeta RequirePrimaryKey(string table, List<ColumnMeta> columns)
    {
        return PrimaryKey(columns)
               ?? throw new UserFacingException(
                   $"Lentelė „{table}“ neturi vieno pirminio rakto stulpelio (pvz., „id“), todėl jos eilučių čia keisti negalima.");
    }

    private static List<string> ListTableNames(MySqlConnection conn)
    {
        var names = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT TABLE_NAME FROM information_schema.TABLES " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            names.Add(Str(reader, 0));
        return names;
    }

    /// <summary>Randa lentelę ignoruodama raidžių dydį; grąžina tikrąjį pavadinimą arba null.</summary>
    internal static string? FindTable(MySqlConnection conn, string table)
    {
        return ListTableNames(conn).FirstOrDefault(n => string.Equals(n, table, StringComparison.OrdinalIgnoreCase));
    }

    internal static string ResolveTable(MySqlConnection conn, string table)
    {
        return FindTable(conn, table)
               ?? throw new UserFacingException($"Lentelė „{table}“ nerasta.", 404);
    }

    internal static List<ColumnMeta> GetColumns(MySqlConnection conn, string table)
    {
        var columns = new List<ColumnMeta>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT COLUMN_NAME, DATA_TYPE, COLUMN_TYPE, COLUMN_KEY, IS_NULLABLE " +
            "FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t " +
            "ORDER BY ORDINAL_POSITION";
        cmd.Parameters.AddWithValue("@t", table);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var name = Str(reader, 0);
            var dataType = Str(reader, 1);
            var columnType = Str(reader, 2);
            var isKey = string.Equals(Str(reader, 3), "PRI", StringComparison.OrdinalIgnoreCase);
            var nullable = string.Equals(Str(reader, 4), "YES", StringComparison.OrdinalIgnoreCase);

            columns.Add(new ColumnMeta(name, ToUiType(dataType, columnType), columnType.ToLowerInvariant(), isKey, nullable));
        }

        return columns;
    }

    private static int Exec(MySqlConnection conn, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static object? Scalar(MySqlConnection conn, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteScalar();
    }

    // ---- Reikšmių konvertavimas pagal stulpelio tipą ----

    private static List<(string Name, object? Value)> BuildRowData(
        List<ColumnMeta> columns, Dictionary<string, JsonElement>? values)
    {
        if (values is null)
            throw new UserFacingException("Nenurodytos eilutės reikšmės.");

        var result = new List<(string Name, object? Value)>();
        foreach (var (key, element) in values)
        {
            var column = columns.FirstOrDefault(c => string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase));
            if (column is null)
                throw new UserFacingException($"Stulpelis „{key}“ neegzistuoja.");

            if (column.IsPrimaryKey)
                continue; // id priskiriamas automatiškai

            result.Add((column.Name, ConvertValue(column, element)));
        }

        return result;
    }

    internal static object? ConvertValue(ColumnMeta column, JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        string text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw new UserFacingException($"Netinkama reikšmė stulpelyje „{column.Name}“.")
        };

        var type = column.UiType;
        if (type == "TEXT")
            return text;

        text = text.Trim();
        if (text.Length == 0)
            return null; // tuščias laukas = NULL

        switch (type)
        {
            case "INTEGER":
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
                    return l;
                throw new UserFacingException($"Stulpelyje „{column.Name}“ turi būti sveikasis skaičius.");

            case "REAL":
                if (double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    && double.IsFinite(d))
                    return d;
                throw new UserFacingException($"Stulpelyje „{column.Name}“ turi būti skaičius (pvz., 12,5).");

            case "BOOLEAN":
                switch (text.ToLowerInvariant())
                {
                    case "true": case "1": case "taip": case "t":
                        return 1L;
                    case "false": case "0": case "ne": case "f":
                        return 0L;
                    default:
                        throw new UserFacingException($"Stulpelyje „{column.Name}“ turi būti „taip“ arba „ne“.");
                }

            case "DATE":
                if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date))
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new UserFacingException($"Stulpelyje „{column.Name}“ data turi būti formatu metai-mėnuo-diena (pvz., 2026-10-29).");

            default:
                return text;
        }
    }
}
