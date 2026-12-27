using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// MySQL / MariaDB (pvz., XAMPP) nustatymai – skiltis „MySql“ faile appsettings.json.
/// Slaptažodžius galima perrašyti faile appsettings.Development.json arba aplinkos kintamaisiais
/// (pvz., MySql__Password).
/// </summary>
public sealed class MySqlOptions
{
    public string Server { get; set; } = "127.0.0.1";

    public uint Port { get; set; } = 3306;

    /// <summary>Naudotojas, kuris kuria bazes, lenteles ir keičia duomenis (žr. Database/setup.sql).</summary>
    public string User { get; set; } = "ltsql";

    public string Password { get; set; } = "";

    /// <summary>Naudotojas, turintis tik SELECT teisę. Juo vykdomos DI sugeneruotos užklausos.</summary>
    public string ReadOnlyUser { get; set; } = "ltsql_ro";

    public string ReadOnlyPassword { get; set; } = "";

    /// <summary>Programos pačios duomenų bazė (užklausų žurnalas). Jos pavadinimas negali prasidėti „ltsql_“.</summary>
    public string AppDatabase { get; set; } = "ltsqlstudio";

    /// <summary>
    /// Naujų bazių rūšiavimo / palyginimo taisyklė. utf8mb4_unicode_ci ignoruoja didžiąsias raides ir
    /// diakritiką (Š = š = s). utf8mb4_lithuanian_ci laiko lietuviškas raides atskiromis (š ≠ s).
    /// </summary>
    public string Collation { get; set; } = "utf8mb4_unicode_ci";
}

/// <summary>
/// Atidaro prisijungimus prie MySQL. Kiekviena puslapyje sukurta duomenų bazė yra atskira MySQL schema
/// „ltsql_&lt;vardas&gt;“ (matoma ir phpMyAdmin), o užklausų žurnalas laikomas atskiroje programos bazėje.
/// </summary>
public sealed class MySqlConnections
{
    /// <summary>
    /// Visų puslapyje sukurtų bazių pavadinimų priešdėlis. Jis įrašytas ir į Database/setup.sql teises
    /// (`ltsql\_%`), todėl abu failai turi sutapti.
    /// </summary>
    public const string DatabasePrefix = "ltsql_";

    /// <summary>
    /// Kiekviename prisijungime nustatomas tas pats sql_mode, kad serveris SQL skaitytų taip pat, kaip
    /// <see cref="SqlGuard"/>: be ANSI_QUOTES (kabutės yra tekstas, atbulinės kabutės – pavadinimai) ir be
    /// NO_BACKSLASH_ESCAPES (\' yra kabutės simbolis).
    /// </summary>
    private const string SessionSqlMode = "STRICT_TRANS_TABLES,ERROR_FOR_DIVISION_BY_ZERO,NO_ENGINE_SUBSTITUTION";

    public const string CharacterSet = "utf8mb4";

    private static readonly Regex CollationRx = new(@"^utf8mb4_[a-z0-9_]{1,40}\z", RegexOptions.Compiled);

    private readonly MySqlOptions _options;

    public MySqlConnections(IOptions<MySqlOptions> options)
    {
        _options = options.Value;

        // Kolacija įrašoma tiesiai į CREATE DATABASE, todėl leidžiame tik saugų pavidalą.
        if (!CollationRx.IsMatch(_options.Collation ?? ""))
            throw new InvalidOperationException(
                "Nustatymas „MySql:Collation“ turi būti utf8mb4 kolacija, pvz., utf8mb4_unicode_ci.");

        if (string.IsNullOrWhiteSpace(_options.AppDatabase)
            || _options.AppDatabase.StartsWith(DatabasePrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Nustatymas „MySql:AppDatabase“ negali būti tuščias ir negali prasidėti „{DatabasePrefix}“.");
    }

    public string Collation => _options.Collation;

    public string AppDatabase => _options.AppDatabase;

    /// <summary>Prisijungimas su visomis darbui reikalingomis teisėmis (kuria, keičia, trina).</summary>
    public MySqlConnection OpenAdmin(string? schema = null) =>
        Open(_options.User, _options.Password, schema);

    /// <summary>Prisijungimas tik SELECT teisėmis. DI sugeneruotas SQL vykdomas tik čia.</summary>
    public MySqlConnection OpenReadOnly(string? schema) =>
        Open(_options.ReadOnlyUser, _options.ReadOnlyPassword, schema);

    /// <summary>Prisijungimas prie programos duomenų bazės (užklausų žurnalas).</summary>
    public MySqlConnection OpenApp() =>
        Open(_options.User, _options.Password, _options.AppDatabase);

    private MySqlConnection Open(string user, string password, string? schema)
    {
        var builder = new MySqlConnectionStringBuilder
        {
            Server = _options.Server,
            Port = _options.Port,
            UserID = user,
            Password = password,
            ConnectionTimeout = 5,
            DefaultCommandTimeout = 30,

            // Be jungimų telkinio: programa vietinė, o taip po bazės ištrynimo nelieka „pasenusių“ prisijungimų.
            Pooling = false,

            // TINYINT(1) lieka skaičiumi 0/1 (kaip ir rodoma sąsajoje), o ne true/false.
            TreatTinyAsBoolean = false,
            ConvertZeroDateTime = true,

            // Atnaujinant eilutę gražinamas rastų (o ne pakeistų) eilučių skaičius,
            // kad „Išsaugoti“ nieko nepakeitus nebūtų palaikyta klaida.
            UseAffectedRows = false
        };

        if (!string.IsNullOrEmpty(schema))
            builder.Database = schema;

        var conn = new MySqlConnection(builder.ConnectionString);
        try
        {
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SET SESSION sql_mode = '" + SessionSqlMode + "'";
            cmd.ExecuteNonQuery();

            return conn;
        }
        catch (Exception)
        {
            conn.Dispose();
            throw;
        }
    }
}

/// <summary>MySQL klaidų kodų aiškinimas: kuri klaida yra „prisijungimo“, o kuri – blogos užklausos.</summary>
public static class MySqlErrors
{
    public static bool IsConnectionProblem(MySqlException ex) => (int)ex.ErrorCode switch
    {
        1040 or 1042 or 2002 or 2003 or 2006 or 2013 => true,
        _ => false
    };

    /// <summary>Serveris nepasiekiamas arba atmetė prisijungimą – užklausos taisymas DI čia nepadės.</summary>
    public static bool IsInfrastructureProblem(MySqlException ex) =>
        IsConnectionProblem(ex) || (int)ex.ErrorCode == 1045;

    public static bool IsTimeout(MySqlException ex) => (int)ex.ErrorCode switch
    {
        1317 or 1969 or 3024 => true, // interrupted / max_statement_time (MariaDB) / max_execution_time (MySQL)
        _ => false
    };

    public static int StatusFor(MySqlException ex) =>
        IsInfrastructureProblem(ex) || (int)ex.ErrorCode == 1044 ? 503 : 400;

    public static string Describe(MySqlException ex)
    {
        if (IsConnectionProblem(ex))
        {
            return "Nepavyko prisijungti prie MySQL serverio. Patikrinkite, ar XAMPP valdymo skydelyje " +
                   "(XAMPP Control Panel) prie „MySQL“ paspaustas „Start“, ir ar nustatymuose („MySql“ skiltis " +
                   "faile appsettings.json) tinka serveris bei prievadas.";
        }

        switch ((int)ex.ErrorCode)
        {
            case 1045:
                return "MySQL atmetė prisijungimą: neteisingas naudotojas arba slaptažodis. Patikrinkite „MySql“ " +
                       "nustatymus faile appsettings.json ir ar phpMyAdmin buvo įvykdytas skriptas Database/setup.sql.";
            case 1044:
                return "MySQL naudotojui trūksta teisių. Dar kartą įvykdykite skriptą Database/setup.sql per phpMyAdmin.";
            case 1049:
                return "Nerasta programos duomenų bazė. Įvykdykite skriptą Database/setup.sql per phpMyAdmin.";
        }

        if (IsTimeout(ex))
            return "Užklausa vykdoma per ilgai ir buvo nutraukta. Pabandykite ją susiaurinti.";

        return "Duomenų bazės klaida: " + ex.Message;
    }
}
