using System.Globalization;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>Ataskaitos aprašas: ką grupuoti, ką skaičiuoti ir kaip rodyti.</summary>
public sealed record ReportSpec(
    string Table, string? GroupBy, string? DatePart, string Metric, string? ValueColumn,
    string Chart, string? Order, int Limit, FilterSpec? Filter, string? Title);

public sealed record ReportPoint(string Label, double Value);

/// <summary>Ataskaitos rezultatas: taškai diagramai, lentelė ir žmonėms skirtas aprašas.</summary>
public sealed record ReportResult(
    string Title, string Table, string Chart, string Metric, string MetricLabel, string? GroupLabel,
    List<ReportPoint> Points, double? Total, string Description, string Sql);

/// <summary>
/// Įrašų skaitymas pagal filtrą ir rikiavimą bei ataskaitos. Visos užklausos sudaromos čia iš patikrintų dalių
/// (žr. <see cref="RecordFilters"/>), o reikšmės pateikiamos parametrais; modelis SQL nerašo.
/// </summary>
public sealed class RecordService
{
    public const int MaxReportPoints = 100;
    public const int DefaultReportPoints = 24;

    private readonly DatabaseManager _databases;

    public RecordService(DatabaseManager databases) => _databases = databases;

    // ---------------------------------------------------------------- schema

    public SchemaInfo GetSchema(long owner, string db) => _databases.GetSchema(owner, db);

    public TableInfo RequireTable(long owner, string db, string? table)
    {
        var schema = _databases.GetSchema(owner, db);
        return FindTable(schema, table);
    }

    public static TableInfo FindTable(SchemaInfo schema, string? table)
    {
        var wanted = (table ?? "").Trim();
        var found =
            schema.Tables.FirstOrDefault(t => string.Equals(t.Name, wanted, StringComparison.OrdinalIgnoreCase))
            ?? schema.Tables.FirstOrDefault(t => RecordFilters.Fold(t.Name) == RecordFilters.Fold(wanted));

        return found ?? throw new UserFacingException($"Lentelė „{wanted}“ nerasta.", 404);
    }

    // ---------------------------------------------------------------- eilutės

    private sealed class ParamBinder
    {
        private readonly MySqlCommand _cmd;
        private readonly string _prefix;
        private int _n;

        public ParamBinder(MySqlCommand cmd, string prefix)
        {
            _cmd = cmd;
            _prefix = prefix;
        }

        public string Bind(object? value)
        {
            var name = $"@{_prefix}{_n++}";
            _cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return name;
        }
    }

    /// <summary>Lentelės eilutės pagal filtrą ir rikiavimą; limit – „rodyk tik pirmus N“ (pvz., penki brangiausi).</summary>
    public RowsPage GetRows(
        long owner, string db, string table, int page, int pageSize,
        FilterSpec? filter, SortSpec? sort, int? limit)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, DatabaseManager.MaxPageSize);

        using var conn = _databases.OpenConnection(owner, db);
        var current = DatabaseManager.ResolveTable(conn, table);
        var columns = ColumnsOf(conn, current);

        var cleanFilter = filter is null ? null : RecordFilters.Normalize(filter, columns, current);
        var cleanSort = sort is null ? null : RecordFilters.NormalizeSort(sort.Column, sort.Direction, columns, current);

        using var countCmd = conn.CreateCommand();
        var where = cleanFilter is null || cleanFilter.IsEmpty
            ? ""
            : " WHERE " + RecordFilters.BuildWhere(cleanFilter, columns, new ParamBinder(countCmd, "f").Bind);
        countCmd.CommandText = $"SELECT COUNT(*) FROM {DatabaseManager.Quote(current)}{where}";
        var count = Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        var total = limit is > 0 ? Math.Min(count, limit.Value) : count;

        var offset = (long)(page - 1) * pageSize;
        var take = (long)pageSize;
        if (limit is > 0)
            take = Math.Max(0, Math.Min(take, limit.Value - offset));

        var rows = new List<List<object?>>();
        if (take > 0)
        {
            using var cmd = conn.CreateCommand();
            var whereRows = cleanFilter is null || cleanFilter.IsEmpty
                ? ""
                : " WHERE " + RecordFilters.BuildWhere(cleanFilter, columns, new ParamBinder(cmd, "f").Bind);
            cmd.CommandText =
                $"SELECT * FROM {DatabaseManager.Quote(current)}{whereRows} " +
                $"ORDER BY {RecordFilters.BuildOrderBy(cleanSort, columns)} LIMIT @take OFFSET @offset";
            cmd.Parameters.AddWithValue("@take", take);
            cmd.Parameters.AddWithValue("@offset", offset);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                rows.Add(DatabaseManager.ReadRow(reader));
        }

        return new RowsPage(columns.ToList(), rows, total, page, pageSize);
    }

    /// <summary>Kiek eilučių atitinka filtrą ir (neprivaloma) pirmų kelių eilučių pirminio rakto reikšmės.</summary>
    public (long Count, List<long> Ids) FindMatches(long owner, string db, string table, FilterSpec? filter, int idLimit)
    {
        using var conn = _databases.OpenConnection(owner, db);
        var current = DatabaseManager.ResolveTable(conn, table);
        var columns = ColumnsOf(conn, current);
        var cleanFilter = filter is null ? null : RecordFilters.Normalize(filter, columns, current);

        using var countCmd = conn.CreateCommand();
        var where = cleanFilter is null || cleanFilter.IsEmpty
            ? ""
            : " WHERE " + RecordFilters.BuildWhere(cleanFilter, columns, new ParamBinder(countCmd, "f").Bind);
        countCmd.CommandText = $"SELECT COUNT(*) FROM {DatabaseManager.Quote(current)}{where}";
        var count = Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);

        var ids = new List<long>();
        var key = columns.FirstOrDefault(c => c.IsPrimaryKey);
        if (key is not null && key.Type == "INTEGER" && idLimit > 0 && count > 0)
        {
            using var cmd = conn.CreateCommand();
            var whereIds = cleanFilter is null || cleanFilter.IsEmpty
                ? ""
                : " WHERE " + RecordFilters.BuildWhere(cleanFilter, columns, new ParamBinder(cmd, "f").Bind);
            cmd.CommandText =
                $"SELECT {DatabaseManager.Quote(key.Name)} FROM {DatabaseManager.Quote(current)}{whereIds} " +
                $"ORDER BY {DatabaseManager.Quote(key.Name)} LIMIT @n";
            cmd.Parameters.AddWithValue("@n", idLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
        }

        return (count, ids);
    }

    /// <summary>Viena eilutė pagal pirminį raktą (formai užpildyti).</summary>
    public List<object?>? GetRowById(long owner, string db, string table, long id)
    {
        using var conn = _databases.OpenConnection(owner, db);
        var current = DatabaseManager.ResolveTable(conn, table);
        var columns = ColumnsOf(conn, current);
        var key = columns.FirstOrDefault(c => c.IsPrimaryKey)
                  ?? throw new UserFacingException("Lentelė neturi pirminio rakto.");

        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {DatabaseManager.Quote(current)} WHERE {DatabaseManager.Quote(key.Name)} = @id";
        cmd.Parameters.AddWithValue("@id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? DatabaseManager.ReadRow(reader) : null;
    }

    private static List<ColumnInfo> ColumnsOf(MySqlConnection conn, string table) =>
        DatabaseManager.GetColumns(conn, table).Select(c => c.ToInfo()).ToList();

    // ---------------------------------------------------------------- ataskaitos

    private static readonly string[] Metrics = { "count", "sum", "avg", "min", "max" };
    private static readonly string[] Charts = { "bar", "line", "pie", "table" };

    public ReportSpec NormalizeReport(
        IReadOnlyList<ColumnInfo> columns, string table, string? groupBy, string? datePart, string? metric,
        string? valueColumn, string? chart, string? order, int? limit, FilterSpec? filter, string? title)
    {
        var m = (metric ?? "count").Trim().ToLowerInvariant();
        m = m switch { "average" or "mean" or "vidurkis" => "avg", "total" or "suma" => "sum", "kiekis" => "count", _ => m };
        if (Array.IndexOf(Metrics, m) < 0)
            throw new UserFacingException($"Nežinoma ataskaitos skaičiavimo rūšis „{metric}“.");

        string? value = null;
        if (m != "count")
        {
            if (string.IsNullOrWhiteSpace(valueColumn))
                throw new UserFacingException("Nenurodyta, kurio stulpelio reikšmes sumuoti ar vidurkinti.");
            var col = RecordFilters.FindColumn(columns, valueColumn, table);
            if (col.Type is not ("INTEGER" or "REAL"))
                throw new UserFacingException($"Stulpelis „{col.Name}“ nėra skaičių tipo, todėl jo reikšmių skaičiuoti negalima.");
            value = col.Name;
        }

        string? group = null;
        string? part = null;
        if (!string.IsNullOrWhiteSpace(groupBy))
        {
            var g = RecordFilters.FindColumn(columns, groupBy, table);
            group = g.Name;
            if (g.Type == "DATE")
            {
                part = (datePart ?? "month").Trim().ToLowerInvariant();
                part = part switch { "mėnuo" or "menuo" => "month", "metai" => "year", "diena" => "day", _ => part };
                if (part is not ("month" or "year" or "day"))
                    throw new UserFacingException($"Nežinomas datos grupavimas „{datePart}“.");
            }
        }

        var c = (chart ?? "").Trim().ToLowerInvariant();
        c = c switch { "column" or "columns" or "stulpelinė" => "bar", "donut" or "apskritimas" => "pie", "lentelė" => "table", _ => c };
        if (c.Length == 0)
            c = group is null ? "table" : part is not null ? "line" : "bar";
        if (Array.IndexOf(Charts, c) < 0)
            throw new UserFacingException($"Nežinomas diagramos tipas „{chart}“.");
        if (group is null)
            c = "table";

        var o = (order ?? "").Trim().ToLowerInvariant();
        if (o is not ("value_desc" or "value_asc" or "label_asc" or "label_desc"))
            o = part is not null ? "label_asc" : "value_desc";

        var lim = Math.Clamp(limit ?? DefaultReportPoints, 1, MaxReportPoints);

        var cleanFilter = filter is null || filter.IsEmpty ? null : RecordFilters.Normalize(filter, columns, table);
        return new ReportSpec(table, group, part, m, value, c, o, lim, cleanFilter, title);
    }

    public ReportResult RunReport(long owner, string db, ReportSpec spec)
    {
        using var conn = _databases.OpenConnection(owner, db, readOnly: true);
        var table = DatabaseManager.ResolveTable(conn, spec.Table);
        var columns = ColumnsOf(conn, table);

        using var cmd = conn.CreateCommand();
        var binder = new ParamBinder(cmd, "f");
        var where = spec.Filter is null || spec.Filter.IsEmpty
            ? ""
            : " WHERE " + RecordFilters.BuildWhere(spec.Filter, columns, binder.Bind);

        var valueCol = spec.ValueColumn is null ? null : DatabaseManager.Quote(spec.ValueColumn);
        var agg = spec.Metric switch
        {
            "count" => "COUNT(*)",
            "sum" => $"SUM({valueCol})",
            "avg" => $"AVG({valueCol})",
            "min" => $"MIN({valueCol})",
            "max" => $"MAX({valueCol})",
            _ => throw new UserFacingException("Nežinoma skaičiavimo rūšis.")
        };

        var points = new List<ReportPoint>();
        string sql;

        if (spec.GroupBy is null)
        {
            sql = $"SELECT {agg} FROM {DatabaseManager.Quote(table)}{where}";
            cmd.CommandText = sql;
            var raw = cmd.ExecuteScalar();
            points.Add(new ReportPoint("Iš viso", ToDouble(raw)));
        }
        else
        {
            var group = columns.First(c => string.Equals(c.Name, spec.GroupBy, StringComparison.OrdinalIgnoreCase));
            var g = DatabaseManager.Quote(group.Name);
            var label = group.Type switch
            {
                "DATE" => spec.DatePart switch
                {
                    "year" => $"DATE_FORMAT({g}, '%Y')",
                    "day" => $"DATE_FORMAT({g}, '%Y-%m-%d')",
                    _ => $"DATE_FORMAT({g}, '%Y-%m')"
                },
                "BOOLEAN" => $"CASE {g} WHEN 1 THEN 'taip' WHEN 0 THEN 'ne' ELSE NULL END",
                _ => $"CAST({g} AS CHAR)"
            };

            var order = spec.Order switch
            {
                "label_asc" => "__lbl ASC",
                "label_desc" => "__lbl DESC",
                "value_asc" => "__val ASC, __lbl ASC",
                _ => "__val DESC, __lbl ASC"
            };

            sql = $"SELECT COALESCE({label}, '(tuščia)') AS __lbl, {agg} AS __val " +
                  $"FROM {DatabaseManager.Quote(table)}{where} GROUP BY __lbl ORDER BY {order} LIMIT {spec.Limit}";
            cmd.CommandText = sql;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                points.Add(new ReportPoint(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "", ToDouble(reader.GetValue(1))));
        }

        double? total = spec.Metric is "count" or "sum" && spec.GroupBy is not null
            ? Math.Round(points.Sum(p => p.Value), 2)
            : null;

        var metricLabel = MetricLabel(spec);
        var title = string.IsNullOrWhiteSpace(spec.Title) ? DefaultTitle(spec, metricLabel) : spec.Title.Trim();
        var description = DescribeReport(spec, metricLabel);

        return new ReportResult(
            title, table, spec.Chart, spec.Metric, metricLabel,
            spec.GroupBy is null ? null : GroupLabel(spec), points, total, description, sql);
    }

    private static double ToDouble(object? raw) => raw is null or DBNull
        ? 0
        : Math.Round(Convert.ToDouble(raw, CultureInfo.InvariantCulture), 2);

    private static string MetricLabel(ReportSpec spec) => spec.Metric switch
    {
        "count" => "Įrašų skaičius",
        "sum" => $"Suma ({spec.ValueColumn})",
        "avg" => $"Vidurkis ({spec.ValueColumn})",
        "min" => $"Mažiausia reikšmė ({spec.ValueColumn})",
        "max" => $"Didžiausia reikšmė ({spec.ValueColumn})",
        _ => spec.Metric
    };

    private static string GroupLabel(ReportSpec spec) => spec.DatePart switch
    {
        "month" => $"{spec.GroupBy} (mėnuo)",
        "year" => $"{spec.GroupBy} (metai)",
        "day" => $"{spec.GroupBy} (diena)",
        _ => spec.GroupBy ?? ""
    };

    private static string DefaultTitle(ReportSpec spec, string metricLabel) =>
        spec.GroupBy is null ? $"{spec.Table}: {metricLabel.ToLowerInvariant()}" : $"{spec.Table}: {metricLabel.ToLowerInvariant()} pagal {GroupLabel(spec)}";

    private static string DescribeReport(ReportSpec spec, string metricLabel)
    {
        var text = spec.GroupBy is null
            ? $"{metricLabel} lentelėje „{spec.Table}“"
            : $"{metricLabel} lentelėje „{spec.Table}“, grupuojant pagal „{GroupLabel(spec)}“";

        var filter = RecordFilters.Describe(spec.Filter);
        return filter.Length == 0 ? text : $"{text}; sąlygos: {filter}";
    }
}
