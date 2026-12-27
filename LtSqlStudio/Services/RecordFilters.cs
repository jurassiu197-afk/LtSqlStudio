using System.Globalization;
using System.Text;
using System.Text.Json;
using LtSqlStudio.Models;

namespace LtSqlStudio.Services;

/// <summary>Viena filtravimo sąlyga, pvz., { column: "miestas", op: "eq", value: "Kaunas" }.</summary>
public sealed record FilterItem(string Column, string Op, string? Value, string? Value2);

/// <summary>Filtras: sąlygų sąrašas ir jų jungimas (all = ir, any = arba).</summary>
public sealed record FilterSpec(string Match, List<FilterItem> Items)
{
    public bool IsEmpty => Items is null || Items.Count == 0;
}

/// <summary>Rikiavimas pagal vieną stulpelį (direction: asc arba desc).</summary>
public sealed record SortSpec(string Column, string Direction);

/// <summary>
/// Filtrų ir rikiavimo tikrinimas bei vertimas į parametrizuotą SQL. Tai vienintelė vieta, kurioje komandų sluoksnis
/// sudaro WHERE ir ORDER BY dalis: modelis SQL nerašo, jis tik nurodo stulpelį, veiksmą ir reikšmę. Čia
/// stulpelis surandamas tikroje lentelės schemoje, veiksmas tikrinamas pagal stulpelio tipą, o reikšmė paverčiama
/// to tipo reikšme. Identifikatoriai imami tik iš schemos, reikšmės pateikiamos parametrais.
/// </summary>
public static class RecordFilters
{
    public const int MaxItems = 8;

    private static readonly string[] AllOps =
        { "eq", "ne", "gt", "gte", "lt", "lte", "between", "contains", "starts", "ends", "month", "year", "empty", "not_empty" };

    private static readonly Dictionary<string, string> OpAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["="] = "eq", ["=="] = "eq", ["equals"] = "eq", ["is"] = "eq", ["eq"] = "eq",
        ["!="] = "ne", ["<>"] = "ne", ["not"] = "ne", ["not_equals"] = "ne", ["neq"] = "ne", ["ne"] = "ne",
        [">"] = "gt", ["gt"] = "gt", ["greater"] = "gt", ["after"] = "gt",
        [">="] = "gte", ["gte"] = "gte", ["ge"] = "gte",
        ["<"] = "lt", ["lt"] = "lt", ["less"] = "lt", ["before"] = "lt",
        ["<="] = "lte", ["lte"] = "lte", ["le"] = "lte",
        ["between"] = "between", ["range"] = "between",
        ["contains"] = "contains", ["like"] = "contains", ["has"] = "contains", ["includes"] = "contains",
        ["starts"] = "starts", ["starts_with"] = "starts", ["startswith"] = "starts", ["prefix"] = "starts",
        ["ends"] = "ends", ["ends_with"] = "ends", ["endswith"] = "ends", ["suffix"] = "ends",
        ["month"] = "month", ["year"] = "year",
        ["empty"] = "empty", ["is_empty"] = "empty", ["null"] = "empty", ["is_null"] = "empty",
        ["not_empty"] = "not_empty", ["filled"] = "not_empty", ["not_null"] = "not_empty"
    };

    private static readonly string[] MonthNames =
    {
        "sausis", "vasaris", "kovas", "balandis", "gegužė", "birželis", "liepa", "rugpjūtis", "rugsėjis", "spalis", "lapkritis", "gruodis"
    };

    // ---------------------------------------------------------------- stulpelių paieška

    private const string WithMarks = "ąčęėįšųūžáàâäãåéèêëíìîïóòôöõúùûüýÿñç";
    private const string WithoutMarks = "aceeisuuzaaaaaaeeeeiiiiooooouuuuyync";

    /// <summary>
    /// Pašalina lietuviškus (ir kitus lotyniškus) diakritikus ir paverčia mažosiomis: „Pavardė“ → „pavarde“.
    /// Raidės keičiamos pagal lentelę, nes simbolių išskaidymas (Normalize) neveikia, kai įjungta invariantinė globalizacija.
    /// </summary>
    public static string Fold(string text)
    {
        var lower = text.Trim().ToLowerInvariant();
        var sb = new StringBuilder(lower.Length);
        foreach (var ch in lower)
        {
            var i = WithMarks.IndexOf(ch);
            sb.Append(i >= 0 ? WithoutMarks[i] : ch == ' ' ? '_' : ch);
        }

        return sb.ToString();
    }

    /// <summary>Randa stulpelį pagal pavadinimą (be raidžių dydžio ir diakritikų) arba meta aiškią klaidą.</summary>
    public static ColumnInfo FindColumn(IReadOnlyList<ColumnInfo> columns, string? name, string table)
    {
        var wanted = (name ?? "").Trim();
        var found =
            columns.FirstOrDefault(c => string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase))
            ?? columns.FirstOrDefault(c => Fold(c.Name) == Fold(wanted));

        return found ?? throw new UserFacingException(
            $"Lentelėje „{table}“ nėra stulpelio „{wanted}“. Stulpeliai: {string.Join(", ", columns.Select(c => c.Name))}.");
    }

    // ---------------------------------------------------------------- JSON -> filtras

    /// <summary>Perskaito filtrus iš modelio (arba naršyklės) JSON; tolerantiška vardams ir tipams, bet nieko netikrina pagal schemą.</summary>
    public static List<FilterItem> ParseItems(JsonElement element)
    {
        var items = new List<FilterItem>();
        if (element.ValueKind != JsonValueKind.Array)
            return items;

        foreach (var node in element.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object)
                continue;

            var column = Text(node, "column") ?? Text(node, "field");
            var op = Text(node, "op") ?? Text(node, "operator") ?? "eq";
            if (string.IsNullOrWhiteSpace(column))
                continue;

            items.Add(new FilterItem(column, op, Text(node, "value"), Text(node, "value2")));
        }

        return items;
    }

    /// <summary>Perskaito { match, items } (naršyklės siunčiamas filtras).</summary>
    public static FilterSpec? ParseSpec(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseSpec(doc.RootElement);
        }
        catch (JsonException)
        {
            throw new UserFacingException("Netinkamas filtro formatas.");
        }
    }

    public static FilterSpec? ParseSpec(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var items = root.TryGetProperty("items", out var arr) ? ParseItems(arr) : new List<FilterItem>();
        var match = Text(root, "match")?.Trim().ToLowerInvariant() is "any" or "or" ? "any" : "all";
        return items.Count == 0 ? null : new FilterSpec(match, items);
    }

    private static string? Text(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    // ---------------------------------------------------------------- tikrinimas

    /// <summary>
    /// Patikrina filtrą pagal lentelės schemą ir grąžina jį kanonine forma: tikri stulpelių pavadinimai,
    /// leistini veiksmai, reikšmės tokio formato, koks laikomas duomenų bazėje. Meta <see cref="UserFacingException"/>.
    /// </summary>
    public static FilterSpec Normalize(FilterSpec spec, IReadOnlyList<ColumnInfo> columns, string table)
    {
        if (spec.Items is null)
            return new FilterSpec("all", new List<FilterItem>());
        if (spec.Items.Count > MaxItems)
            throw new UserFacingException($"Per daug filtro sąlygų (daugiausia {MaxItems}).");

        var result = new List<FilterItem>();
        foreach (var item in spec.Items)
            result.Add(NormalizeItem(item, columns, table));

        return new FilterSpec(spec.Match == "any" ? "any" : "all", result);
    }

    private static FilterItem NormalizeItem(FilterItem item, IReadOnlyList<ColumnInfo> columns, string table)
    {
        var column = FindColumn(columns, item.Column, table);

        if (!OpAliases.TryGetValue((item.Op ?? "").Trim(), out var op) || Array.IndexOf(AllOps, op) < 0)
            throw new UserFacingException($"Nežinomas filtro veiksmas „{item.Op}“.");

        var type = column.Type;

        // Veiksmas turi tikti stulpelio tipui; kai kuriuos akivaizdžius atvejus ištaisome.
        if (op is "contains" or "starts" or "ends" && type != "TEXT")
            op = "eq";
        if (op is "month" or "year" && type != "DATE")
            throw new UserFacingException($"Stulpelis „{column.Name}“ nėra datos tipo, todėl pagal mėnesį ar metus filtruoti negalima.");
        if (op is "gt" or "gte" or "lt" or "lte" or "between" && type is "TEXT" or "BOOLEAN")
            throw new UserFacingException($"Stulpelio „{column.Name}“ reikšmių lyginti „didesnis / mažesnis“ negalima.");

        if (op is "empty" or "not_empty")
            return new FilterItem(column.Name, op, null, null);

        if (string.IsNullOrWhiteSpace(item.Value))
            throw new UserFacingException($"Nenurodyta stulpelio „{column.Name}“ filtro reikšmė.");

        switch (op)
        {
            case "month":
            {
                var month = ParseMonth(item.Value);
                return new FilterItem(column.Name, op, month.ToString(CultureInfo.InvariantCulture), null);
            }
            case "year":
            {
                if (!int.TryParse(item.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
                    || year is < 1900 or > 2200)
                    throw new UserFacingException($"Netinkami metai „{item.Value}“.");
                return new FilterItem(column.Name, op, year.ToString(CultureInfo.InvariantCulture), null);
            }
            case "contains" or "starts" or "ends":
                return new FilterItem(column.Name, op, item.Value.Trim(), null);
            case "between":
            {
                if (string.IsNullOrWhiteSpace(item.Value2))
                    throw new UserFacingException($"Intervalui stulpelyje „{column.Name}“ reikia dviejų reikšmių.");
                return new FilterItem(column.Name, op, Canonical(column, item.Value), Canonical(column, item.Value2));
            }
            default:
                return new FilterItem(column.Name, op, Canonical(column, item.Value), null);
        }
    }

    private static int ParseMonth(string text)
    {
        var t = text.Trim();
        if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 12)
            return number;

        // „rugsėjo“, „rugsėjį“, „rugsejis“ → pagal pirmas raides
        var folded = Fold(t);
        for (var i = 0; i < MonthNames.Length; i++)
        {
            var stem = Fold(MonthNames[i]);
            stem = stem[..Math.Min(stem.Length, 5)];
            if (folded.StartsWith(stem, StringComparison.Ordinal))
                return i + 1;
        }

        throw new UserFacingException($"Nepavyko suprasti mėnesio „{text}“.");
    }

    /// <summary>Reikšmė tokiu pavidalu, kokiu ją galima palyginti su stulpeliu (skaičiai su tašku, datos YYYY-MM-DD, taip/ne → 1/0).</summary>
    private static string Canonical(ColumnInfo column, string value)
    {
        var typed = DatabaseManager.ConvertForColumn(column, JsonSerializer.SerializeToElement(value));
        return typed switch
        {
            null => "",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => typed.ToString() ?? ""
        };
    }

    /// <summary>Reikšmė su teisingu .NET tipu parametrui arba tekstui į SQL.</summary>
    private static object? Typed(ColumnInfo column, string value)
    {
        return DatabaseManager.ConvertForColumn(column, JsonSerializer.SerializeToElement(value));
    }

    // ---------------------------------------------------------------- SQL

    /// <summary>
    /// Sudaro WHERE sąlygą (be žodžio WHERE). bind paverčia reikšmę SQL fragmentu: parametru (@p0) arba, kai SQL
    /// reikia parodyti ir patvirtinti, saugiu literalu. Filtras turi būti jau patikrintas <see cref="Normalize"/>.
    /// </summary>
    public static string BuildWhere(FilterSpec spec, IReadOnlyList<ColumnInfo> columns, Func<object?, string> bind)
    {
        if (spec.IsEmpty)
            return "";

        var parts = new List<string>();
        foreach (var item in spec.Items)
        {
            var column = columns.First(c => string.Equals(c.Name, item.Column, StringComparison.OrdinalIgnoreCase));
            var col = DatabaseManager.Quote(column.Name);
            var isText = column.Type == "TEXT";

            string part = item.Op switch
            {
                "eq" => $"{col} = {bind(Typed(column, item.Value!))}",
                "ne" => $"({col} <> {bind(Typed(column, item.Value!))} OR {col} IS NULL)",
                "gt" => $"{col} > {bind(Typed(column, item.Value!))}",
                "gte" => $"{col} >= {bind(Typed(column, item.Value!))}",
                "lt" => $"{col} < {bind(Typed(column, item.Value!))}",
                "lte" => $"{col} <= {bind(Typed(column, item.Value!))}",
                "between" => $"{col} BETWEEN {bind(Typed(column, item.Value!))} AND {bind(Typed(column, item.Value2!))}",
                "contains" => $"{col} LIKE {bind("%" + EscapeLike(item.Value!) + "%")}",
                "starts" => $"{col} LIKE {bind(EscapeLike(item.Value!) + "%")}",
                "ends" => $"{col} LIKE {bind("%" + EscapeLike(item.Value!))}",
                "month" => $"MONTH({col}) = {bind(long.Parse(item.Value!, CultureInfo.InvariantCulture))}",
                "year" => $"YEAR({col}) = {bind(long.Parse(item.Value!, CultureInfo.InvariantCulture))}",
                "empty" => isText ? $"({col} IS NULL OR {col} = '')" : $"{col} IS NULL",
                "not_empty" => isText ? $"({col} IS NOT NULL AND {col} <> '')" : $"{col} IS NOT NULL",
                _ => throw new UserFacingException($"Nežinomas filtro veiksmas „{item.Op}“.")
            };

            parts.Add(part);
        }

        var joiner = spec.Match == "any" ? " OR " : " AND ";
        return parts.Count == 1 ? parts[0] : "(" + string.Join(joiner, parts) + ")";
    }

    /// <summary>LIKE šablone simboliai % ir _ yra specialūs: pasviruoju brūkšniu paverčiame juos paprastais.</summary>
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>Reikšmė SQL tekste (naudojama tik pakeitimų, kuriuos vartotojas patvirtina, užklausose).</summary>
    public static string Literal(object? value)
    {
        switch (value)
        {
            case null:
                return "NULL";
            case bool b:
                return b ? "1" : "0";
            case long or int or short or byte:
                return Convert.ToString(value, CultureInfo.InvariantCulture)!;
            case double d when double.IsFinite(d):
                return d.ToString("R", CultureInfo.InvariantCulture);
            case decimal m:
                return m.ToString(CultureInfo.InvariantCulture);
            case string s:
                return "'" + s.Replace("\\", "\\\\").Replace("'", "''") + "'";
            default:
                throw new UserFacingException("Netinkama reikšmė užklausoje.");
        }
    }

    public static string BuildOrderBy(SortSpec? sort, IReadOnlyList<ColumnInfo> columns)
    {
        var key = columns.FirstOrDefault(c => c.IsPrimaryKey);
        var parts = new List<string>();

        if (sort is not null)
        {
            var column = columns.First(c => string.Equals(c.Name, sort.Column, StringComparison.OrdinalIgnoreCase));
            parts.Add($"{DatabaseManager.Quote(column.Name)} {(sort.Direction == "desc" ? "DESC" : "ASC")}");
        }

        if (key is not null && (sort is null || !string.Equals(sort.Column, key.Name, StringComparison.OrdinalIgnoreCase)))
            parts.Add(DatabaseManager.Quote(key.Name));

        return parts.Count == 0 ? "1" : string.Join(", ", parts);
    }

    public static SortSpec? NormalizeSort(string? column, string? direction, IReadOnlyList<ColumnInfo> columns, string table)
    {
        if (string.IsNullOrWhiteSpace(column))
            return null;

        var found = FindColumn(columns, column, table);
        var dir = (direction ?? "asc").Trim().ToLowerInvariant();
        var desc = dir is "desc" or "descending" or "mažėjimo" or "mazejimo" or "z-a";
        return new SortSpec(found.Name, desc ? "desc" : "asc");
    }

    // ---------------------------------------------------------------- aprašas žmogui

    public static string Describe(FilterSpec? spec)
    {
        if (spec is null || spec.IsEmpty)
            return "";

        var joiner = spec.Match == "any" ? " arba " : " ir ";
        return string.Join(joiner, spec.Items.Select(Describe));
    }

    public static string Describe(FilterItem item)
    {
        var v = item.Value ?? "";
        return item.Op switch
        {
            "eq" => $"{item.Column} = „{v}“",
            "ne" => $"{item.Column} ≠ „{v}“",
            "gt" => $"{item.Column} > {v}",
            "gte" => $"{item.Column} ≥ {v}",
            "lt" => $"{item.Column} < {v}",
            "lte" => $"{item.Column} ≤ {v}",
            "between" => $"{item.Column} nuo {v} iki {item.Value2}",
            "contains" => $"{item.Column} turi „{v}“",
            "starts" => $"{item.Column} prasideda „{v}“",
            "ends" => $"{item.Column} baigiasi „{v}“",
            "month" => $"{item.Column}: {MonthLabel(v)}",
            "year" => $"{item.Column}: {v} m.",
            "empty" => $"{item.Column} tuščias",
            "not_empty" => $"{item.Column} užpildytas",
            _ => item.Column
        };
    }

    private static string MonthLabel(string number)
    {
        string[] names =
        {
            "sausio mėn.", "vasario mėn.", "kovo mėn.", "balandžio mėn.", "gegužės mėn.", "birželio mėn.",
            "liepos mėn.", "rugpjūčio mėn.", "rugsėjo mėn.", "spalio mėn.", "lapkričio mėn.", "gruodžio mėn."
        };
        return int.TryParse(number, out var n) && n is >= 1 and <= 12 ? names[n - 1] : number + " mėn.";
    }
}
