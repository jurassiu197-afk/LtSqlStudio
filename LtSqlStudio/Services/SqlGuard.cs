using System.Text;
using System.Text.RegularExpressions;

namespace LtSqlStudio.Services;

/// <summary>
/// Saugos patikra DI sugeneruotoms (arba vartotojo redaguotoms) SQL užklausoms (MySQL / MariaDB sintaksė).
/// Sluoksniai:
///  1) tik viena SELECT / WITH užklausa, be komentarų, kintamųjų ir pavojingų komandų;
///  2) vartotojo atskyrimas: užklausoje leidžiama minėti TIK paties vartotojo duomenų bazių schemas.
///     Visos puslapyje sukurtos bazės yra schemos „ltsql_u{id}_{vardas}“, o skaitymo naudotojas (ltsql_ro) mato
///     jas visas, todėl bet koks kito vartotojo schemos ar „information_schema“ pavadinimas atmetamas;
///  3) užklausos vykdomos naudotoju, turinčiu TIK SELECT teisę (žr. <see cref="QueryExecutor"/> ir Database/setup.sql).
/// </summary>
public static class SqlGuard
{
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "CREATE", "TRUNCATE", "RENAME",
        "GRANT", "REVOKE", "CALL", "PREPARE", "EXECUTE", "HANDLER", "LOAD", "LOCK", "UNLOCK",
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT",
        "INTO",                            // SELECT ... INTO OUTFILE / DUMPFILE / @kintamasis
        "RECURSIVE",                       // begalinių ciklų rizika
        "PROCEDURE",                       // SELECT ... PROCEDURE ANALYSE()
        "SLEEP", "BENCHMARK",              // dirbtinis serverio apkrovimas
        "LOAD_FILE", "GET_LOCK", "RELEASE_LOCK"
    };

    // Sisteminės schemos, kurių pavadinimai vartotojui niekada nereikalingi.
    private static readonly HashSet<string> SystemSchemas = new(StringComparer.OrdinalIgnoreCase)
    {
        "information_schema", "performance_schema", "mysql", "sys", "ltsqlstudio"
    };

    private static readonly Regex WordRx = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

    /// <summary>
    /// Patikrina užklausą ir grąžina ją be galinių kabliataškių.
    /// allowedSchemas – schemos, kurias vartotojui leidžiama minėti (jo paties duomenų bazės).
    /// Meta <see cref="SqlRejectedException"/>, jei užklausa neleidžiama.
    /// </summary>
    public static string Validate(string? sql, IEnumerable<string> allowedSchemas)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new SqlRejectedException("SQL užklausa tuščia.");

        var text = sql.Trim();
        while (text.EndsWith(';'))
            text = text[..^1].TrimEnd();

        if (text.Length == 0)
            throw new SqlRejectedException("SQL užklausa tuščia.");

        // Pašalina tekstines reikšmes ir kabutėse esančius pavadinimus, kad
        // jų viduje esantys žodžiai nebūtų palaikyti komandomis.
        var quotedNames = new List<string>();
        var stripped = StripLiterals(text, quotedNames);

        var trimmed = stripped.TrimStart();
        var first = WordRx.Match(trimmed);
        var startsOk = first.Success
                       && first.Index == 0
                       && (first.Value.Equals("SELECT", StringComparison.OrdinalIgnoreCase)
                           || first.Value.Equals("WITH", StringComparison.OrdinalIgnoreCase));
        if (!startsOk)
            throw new SqlRejectedException("Leidžiamos tik duomenų skaitymo užklausos (SELECT).");

        var allowed = new HashSet<string>(allowedSchemas.Select(s => s.ToLowerInvariant()));

        foreach (Match m in WordRx.Matches(stripped))
        {
            if (Forbidden.Contains(m.Value))
            {
                throw new SqlRejectedException(
                    $"Užklausoje naudojama neleidžiama komanda „{m.Value.ToUpperInvariant()}“. " +
                    "Leidžiamos tik duomenų skaitymo užklausos (SELECT).");
            }

            CheckSchemaName(m.Value, allowed);
        }

        // Atbulinėse kabutėse parašyti pavadinimai (pvz., `ltsql_u5_pavyzdys`.`klientai`).
        foreach (var name in quotedNames)
            CheckSchemaName(name, allowed);

        return text;
    }

    /// <summary>
    /// Atmeta bet kokį duomenų bazės pavadinimą, kuris nepriklauso vartotojui. Tikriname kiekvieną
    /// identifikatorių, ne tik tuos, po kurių eina taškas, todėl tarpai ir eilučių lūžiai aplink tašką nieko nekeičia.
    /// </summary>
    private static void CheckSchemaName(string identifier, HashSet<string> allowed)
    {
        var name = identifier.Trim().ToLowerInvariant();

        if (allowed.Contains(name))
            return;

        if (name.StartsWith(MySqlConnections.DatabasePrefix, StringComparison.Ordinal)
            || SystemSchemas.Contains(name))
        {
            throw new SqlRejectedException(
                "Užklausoje galima naudoti tik jūsų pačių duomenų bazes. Kitų duomenų bazių ar sisteminių schemų pavadinimai neleidžiami.");
        }
    }

    /// <summary>
    /// Pakeičia '...', "..." ir `...` fragmentus tarpais (atbulinėse kabutėse esantys pavadinimai surenkami
    /// į quotedNames) ir meta klaidą, jei randa komentarų arba kabliataškį (daugiau nei viena užklausa).
    /// </summary>
    private static string StripLiterals(string s, List<string> quotedNames)
    {
        var sb = new StringBuilder(s.Length);
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];

            if (c == '\'' || c == '"' || c == '`')
            {
                // Tekstuose \ yra išvengimo simbolis (MySQL numatytuoju režimu); atbulinėse kabutėse – ne.
                var end = SkipQuoted(s, i, c, backslashEscapes: c != '`');

                if (c == '`')
                {
                    // Vidinė dalis be ribinių kabučių; dvi kabutės iš eilės reiškia vieną kabutę pačiame pavadinime.
                    quotedNames.Add(s.Substring(i + 1, end - i - 2).Replace("``", "`"));
                }

                i = end;
                sb.Append(" Q ");
            }
            else if ((c == '-' && i + 1 < s.Length && s[i + 1] == '-')
                     || (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                     || c == '#')
            {
                // MySQL komentarai: -- ..., # ... ir /* ... */ (taip pat /*! ... */, vykdomi komentarai).
                throw new SqlRejectedException("Komentarai SQL užklausoje neleidžiami.");
            }
            else if (c == ';')
            {
                throw new SqlRejectedException("Leidžiama tik viena SQL užklausa.");
            }
            else if (c == '?' || c == '$' || c == '@' || c == ':')
            {
                // Neprijungti parametrai ir @kintamieji sukeltų serverio klaidą, o čia jų niekada nereikia.
                throw new SqlRejectedException("Užklausoje negalima naudoti parametrų ir kintamųjų (?, $, @, :). Reikšmes rašykite tiesiai.");
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Grąžina indeksą iškart po uždarančios kabutės. Dvi kabutės iš eilės reiškia pačią kabutę;
    /// tekstuose (ne atbulinėse kabutėse) \ praleidžia kitą simbolį, pvz., 'O\'Brien'.
    /// </summary>
    private static int SkipQuoted(string s, int start, char quote, bool backslashEscapes)
    {
        var i = start + 1;
        while (i < s.Length)
        {
            if (backslashEscapes && s[i] == '\\')
            {
                i += 2;
                continue;
            }

            if (s[i] == quote)
            {
                if (i + 1 < s.Length && s[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        throw new SqlRejectedException("SQL užklausoje yra neuždarytos kabutės.");
    }

    // =====================================================================
    //  Duomenų keitimas (INSERT / UPDATE / DELETE) – tik po vartotojo patvirtinimo
    // =====================================================================

    /// <summary>Didžiausias leidžiamas pakeitimo užklausos ilgis (simboliais).</summary>
    public const int MaxChangeLength = 8000;

    // Struktūros keitimas, failai, užraktai ir kitos komandos pakeitimo užklausoje nereikalingos.
    // INSERT, UPDATE ir DELETE čia leidžiami, o INTO tikrinamas atskirai (žr. ValidateChange).
    private static readonly HashSet<string> ForbiddenInChange = new(StringComparer.OrdinalIgnoreCase)
    {
        "DROP", "ALTER", "CREATE", "TRUNCATE", "RENAME",
        "GRANT", "REVOKE", "CALL", "PREPARE", "EXECUTE", "HANDLER", "LOAD", "LOCK", "UNLOCK",
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT",
        "RECURSIVE", "PROCEDURE",
        "OUTFILE", "DUMPFILE",
        "SLEEP", "BENCHMARK",
        "LOAD_FILE", "GET_LOCK", "RELEASE_LOCK"
    };

    private const string IdentPart = @"(?:`(?:[^`]|``)+`|[A-Za-z_][A-Za-z0-9_]*)";
    private const string TableRefPattern = @"(" + IdentPart + @"(?:\s*\.\s*" + IdentPart + @")?)";

    private static readonly Regex InsertRx = new(
        @"^INSERT\s+(?:IGNORE\s+)?INTO\s+" + TableRefPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UpdateRx = new(
        @"^UPDATE\s+(?:(?:LOW_PRIORITY|IGNORE)\s+)*" + TableRefPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DeleteRx = new(
        @"^DELETE\s+(?:(?:LOW_PRIORITY|QUICK|IGNORE)\s+)*FROM\s+" + TableRefPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SetAfterTableRx = new(@"^\s+SET\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Ar užklausa prasideda žodžiu INSERT, UPDATE arba DELETE (tik nukreipimui, tikra patikra – ValidateChange).</summary>
    public static bool IsChangeStatement(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return false;

        var first = WordRx.Match(sql.TrimStart());
        return first.Success && first.Index == 0 && ChangeKind(first.Value) is not null;
    }

    private static string? ChangeKind(string word) => word.ToUpperInvariant() switch
    {
        "INSERT" => "insert",
        "UPDATE" => "update",
        "DELETE" => "delete",
        _ => null
    };

    /// <summary>
    /// Patikrina pakeitimo užklausą: viena INSERT INTO / UPDATE / DELETE FROM užklausa, be komentarų, kabliataškių,
    /// kintamųjų ir struktūros keitimo komandų, ir tik paties vartotojo duomenų bazėje.
    /// Meta <see cref="SqlRejectedException"/>, jei užklausa neleidžiama.
    /// </summary>
    public static ChangeStatement ValidateChange(string? sql, IEnumerable<string> allowedSchemas)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new SqlRejectedException("SQL užklausa tuščia.");

        var text = sql.Trim();
        while (text.EndsWith(';'))
            text = text[..^1].TrimEnd();

        if (text.Length == 0)
            throw new SqlRejectedException("SQL užklausa tuščia.");

        if (text.Length > MaxChangeLength)
            throw new SqlRejectedException("Pakeitimo užklausa per ilga.");

        var quotedNames = new List<string>();
        var stripped = StripLiterals(text, quotedNames);

        var words = WordRx.Matches(stripped).Select(m => m.Value).ToList();
        var first = WordRx.Match(stripped.TrimStart());
        var kind = first.Success && first.Index == 0 ? ChangeKind(first.Value) : null;
        if (kind is null)
            throw new SqlRejectedException("Duomenims keisti leidžiamos tik INSERT, UPDATE ir DELETE užklausos.");

        var intoCount = words.Count(w => w.Equals("INTO", StringComparison.OrdinalIgnoreCase));
        if (kind == "insert")
        {
            // Leidžiama tik INSERT INTO ... arba INSERT IGNORE INTO ...
            var intoIsSecond = words.Count > 1 && words[1].Equals("INTO", StringComparison.OrdinalIgnoreCase);
            var intoIsThird = words.Count > 2 && words[1].Equals("IGNORE", StringComparison.OrdinalIgnoreCase)
                              && words[2].Equals("INTO", StringComparison.OrdinalIgnoreCase);
            if (intoCount != 1 || !(intoIsSecond || intoIsThird))
                throw new SqlRejectedException("Pridėti įrašą leidžiama tik užklausa INSERT INTO ...");
        }
        else if (intoCount > 0)
        {
            throw new SqlRejectedException("Žodis INTO šioje užklausoje neleidžiamas.");
        }

        var allowed = new HashSet<string>(allowedSchemas.Select(s => s.ToLowerInvariant()));

        foreach (var word in words)
        {
            if (ForbiddenInChange.Contains(word))
            {
                throw new SqlRejectedException(
                    $"Užklausoje naudojama neleidžiama komanda „{word.ToUpperInvariant()}“. " +
                    "Čia leidžiama tik įrašų pridėjimas, keitimas ir trynimas.");
            }

            CheckSchemaName(word, allowed);
        }

        foreach (var name in quotedNames)
            CheckSchemaName(name, allowed);

        return DescribeChange(text, kind);
    }

    private static ChangeStatement DescribeChange(string text, string kind)
    {
        var rx = kind switch { "insert" => InsertRx, "update" => UpdateRx, _ => DeleteRx };
        var match = rx.Match(text);
        var table = match.Success ? LastIdentifier(match.Groups[1].Value) : null;

        var affectsAll = false;
        if (kind != "insert")
        {
            var from = match.Success ? match.Length : 0;
            affectsAll = FindTopLevelKeyword(text, "WHERE", from) < 0 && FindTopLevelKeyword(text, "LIMIT", from) < 0;
        }

        return new ChangeStatement(text, kind, table, affectsAll);
    }

    /// <summary>
    /// Sudaro SELECT užklausą, kuri parodo, kurias eilutes paveiks UPDATE arba DELETE (ta pati lentelė ir sąlyga).
    /// Grąžina null, jei užklausa per sudėtinga (pvz., kelių lentelių arba su slapyvardžiu) – tuomet peržiūra nerodoma.
    /// </summary>
    public static string? BuildPreviewSelect(ChangeStatement change, int limit = 20)
    {
        var text = change.Sql;
        string tableRef;
        int tailFrom;

        if (change.Kind == "delete")
        {
            var match = DeleteRx.Match(text);
            if (!match.Success)
                return null;

            tableRef = match.Groups[1].Value;
            tailFrom = match.Length;
        }
        else if (change.Kind == "update")
        {
            var match = UpdateRx.Match(text);
            if (!match.Success || !SetAfterTableRx.IsMatch(text[match.Length..]))
                return null;

            tableRef = match.Groups[1].Value;

            // Po SET iki pirmo WHERE / ORDER BY / LIMIT yra reikšmių priskyrimai – jų peržiūrai nereikia.
            tailFrom = -1;
            foreach (var keyword in new[] { "WHERE", "ORDER", "LIMIT" })
            {
                var at = FindTopLevelKeyword(text, keyword, match.Length);
                if (at >= 0 && (tailFrom < 0 || at < tailFrom))
                    tailFrom = at;
            }

            if (tailFrom < 0)
                tailFrom = text.Length;
        }
        else
        {
            return null;
        }

        var tail = text[tailFrom..].Trim();
        var select = "SELECT * FROM " + tableRef + (tail.Length > 0 ? " " + tail : "");
        if (FindTopLevelKeyword(select, "LIMIT") < 0)
            select += " LIMIT " + limit;

        return select;
    }

    /// <summary>
    /// Randa pirmą nurodytą žodį (pvz., WHERE), esantį ne kabutėse ir ne skliaustuose. Grąžina jo vietą arba -1.
    /// </summary>
    internal static int FindTopLevelKeyword(string s, string keyword, int from = 0)
    {
        var depth = 0;
        var i = from;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\'' || c == '"' || c == '`')
            {
                i = SkipQuoted(s, i, c, backslashEscapes: c != '`');
                continue;
            }

            if (c == '(')
                depth++;
            else if (c == ')')
                depth--;
            else if (depth == 0
                     && (i == 0 || !IsWordChar(s[i - 1]))
                     && string.Compare(s, i, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0
                     && (i + keyword.Length >= s.Length || !IsWordChar(s[i + keyword.Length])))
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Iš `schema`.`lentelė` ar paprasto pavadinimo grąžina paskutinę dalį be kabučių.</summary>
    private static string LastIdentifier(string reference)
    {
        var parts = Regex.Matches(reference, IdentPart).Select(m => m.Value).ToList();
        var last = parts.Count > 0 ? parts[^1] : reference;
        return last.StartsWith('`') && last.EndsWith('`') && last.Length >= 2
            ? last[1..^1].Replace("``", "`")
            : last;
    }
}

/// <summary>
/// Patikrinta pakeitimo užklausa. Kind: insert, update arba delete. Table – lentelė, kurią keičia užklausa
/// (jei pavyko ją nustatyti). AffectsAllRows – UPDATE / DELETE be WHERE ir be LIMIT, t. y. visos lentelės eilutės.
/// </summary>
public sealed record ChangeStatement(string Sql, string Kind, string? Table, bool AffectsAllRows);
