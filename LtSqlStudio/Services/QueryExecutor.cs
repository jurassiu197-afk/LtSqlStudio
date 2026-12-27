using System.Diagnostics;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// Vykdo užklausas. Saugumas sluoksniais:
///  1) <see cref="SqlGuard"/> – tik viena SELECT/WITH užklausa (arba, po patvirtinimo, viena INSERT/UPDATE/DELETE),
///     be komentarų ir pavojingų komandų, ir tik paties vartotojo duomenų bazės (kitų vartotojų schemų
///     pavadinimai atmetami);
///  2) SELECT vykdomas MySQL naudotoju, turinčiu TIK SELECT teisę (ltsql_ro, žr. Database/setup.sql);
///  3) sesijoje apribojamas grąžinamų eilučių skaičius (sql_select_limit) ir vykdymo trukmė
///     (MariaDB: max_statement_time, MySQL: max_execution_time) – serveris pats nutraukia per ilgas užklausas;
///  4) skaitoma ne daugiau kaip <see cref="MaxRows"/> eilučių;
///  5) INSERT/UPDATE/DELETE vykdomas tik <see cref="ChangeService"/>: pirmiausia bandomuoju būdu (transakcija
///     atšaukiama), o tikrai – tik vartotojui patvirtinus.
/// </summary>
public sealed class QueryExecutor
{
    public const int MaxRows = 1000;
    private const int MaxSeconds = 10;

    private readonly DatabaseManager _databases;

    public QueryExecutor(DatabaseManager databases)
    {
        _databases = databases;
    }

    /// <summary>
    /// Vykdo SELECT užklausą vartotojo duomenų bazėse. dbName == null reiškia „visos mano bazės“ – užklausoje
    /// lentelės rašomos su schemos pavadinimu, todėl galima jungti skirtingas to paties vartotojo bazes.
    /// maxRows – kiek eilučių daugiausia grąžinti (peržiūrai užtenka kelių dešimčių).
    /// </summary>
    public QueryResult RunReadOnly(long ownerId, string? dbName, string? sql, int maxRows = MaxRows)
    {
        maxRows = Math.Clamp(maxRows, 1, MaxRows);

        if (dbName is null)
        {
            var schemas = _databases.ListSchemasOf(ownerId).Select(s => s.Schema).ToList();
            if (schemas.Count == 0)
                throw new UserFacingException("Dar neturite nė vienos duomenų bazės. Sukurkite bazę ir lentelę.");

            var cleaned = SqlGuard.Validate(sql, schemas);
            using var conn = _databases.OpenAllReadOnly();
            return Execute(conn, cleaned, maxRows);
        }
        else
        {
            var cleaned = SqlGuard.Validate(sql, new[] { DatabaseManager.SchemaFor(ownerId, dbName) });
            using var conn = _databases.OpenConnection(ownerId, dbName, readOnly: true);
            return Execute(conn, cleaned, maxRows);
        }
    }

    /// <summary>
    /// Išbando pakeitimą: įvykdo jį transakcijoje, sužino, kiek eilučių jis paveiktų, ir transakciją ATŠAUKIA.
    /// Duomenys lieka nepakeisti. (Tik AUTO_INCREMENT skaitiklis gali paaugti – tai nekenkia.)
    /// </summary>
    public long DryRunChange(long ownerId, string dbName, ChangeStatement change)
    {
        using var conn = _databases.OpenConnection(ownerId, dbName);
        return ExecuteChange(conn, change.Sql, commit: false);
    }

    /// <summary>Įvykdo pakeitimą tikrai. Kviečiama tik po to, kai vartotojas jį patvirtino.</summary>
    public long ApplyChange(long ownerId, string dbName, ChangeStatement change)
    {
        using var conn = _databases.OpenConnection(ownerId, dbName);
        return ExecuteChange(conn, change.Sql, commit: true);
    }

    private static long ExecuteChange(MySqlConnection conn, string sql, bool commit)
    {
        LimitStatementTime(conn);

        using var transaction = conn.BeginTransaction();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = sql;
            cmd.CommandTimeout = MaxSeconds + 10;

            // Prisijungime UseAffectedRows = false, todėl grąžinamas RASTŲ (atitikusių sąlygą) eilučių skaičius.
            var affected = cmd.ExecuteNonQuery();

            if (commit)
                transaction.Commit();
            else
                transaction.Rollback();

            return affected;
        }
        catch (Exception)
        {
            try
            {
                transaction.Rollback();
            }
            catch (Exception)
            {
                // pagrindinė klaida svarbesnė
            }

            throw;
        }
    }

    private static QueryResult Execute(MySqlConnection conn, string cleaned, int maxRows)
    {
        LimitSession(conn, maxRows);

        var stopwatch = Stopwatch.StartNew();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = cleaned;
        cmd.CommandTimeout = MaxSeconds + 10; // atsarginis ribotuvas, jei serverio riba neveikia
        using var reader = cmd.ExecuteReader();

        var columns = new List<string>();
        for (var i = 0; i < reader.FieldCount; i++)
            columns.Add(reader.GetName(i));

        var rows = new List<List<object?>>();
        var truncated = false;

        while (reader.Read())
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            rows.Add(DatabaseManager.ReadRow(reader));

            if (stopwatch.Elapsed > TimeSpan.FromSeconds(MaxSeconds))
            {
                truncated = true;
                break;
            }
        }

        return new QueryResult(columns, rows, truncated, stopwatch.ElapsedMilliseconds);
    }

    /// <summary>Serverio pusėje apriboja eilučių skaičių ir vykdymo laiką šiam prisijungimui.</summary>
    private static void LimitSession(MySqlConnection conn, int maxRows)
    {
        // +1, kad pamatytume, jog eilučių yra daugiau nei maxRows (rezultatas „sutrumpintas“).
        Run(conn, $"SET SESSION sql_select_limit = {maxRows + 1}");
        LimitStatementTime(conn);
    }

    private static void LimitStatementTime(MySqlConnection conn)
    {
        try
        {
            var isMariaDb = conn.ServerVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
            Run(conn, isMariaDb
                ? $"SET SESSION max_statement_time = {MaxSeconds}"
                : $"SET SESSION max_execution_time = {MaxSeconds * 1000}");
        }
        catch (MySqlException)
        {
            // Labai sena versija be šio kintamojo – lieka tik CommandTimeout ir eilučių riba.
        }
    }

    private static void Run(MySqlConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
