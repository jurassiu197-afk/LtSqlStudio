using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LtSqlStudio.Models;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>Komandos užklausa: tekstas (įvestas arba pasakytas) ir tai, ką naršyklėje šiuo metu mato vartotojas.</summary>
public sealed record CommandRequest(string? Text, string? Table, FilterSpec? Filter, SortSpec? Sort);

public sealed record HelpItem(string Title, string Description, List<string> Examples);

public sealed record SystemProposal(SystemSpec Spec, string SuggestedName, string Source);

public sealed record ColumnProposal(string Table, string Name, string Type);

/// <summary>
/// Komandos rezultatas naršyklei. Command nurodo, ką naršyklė turi padaryti (atidaryti formą, pritaikyti filtrą,
/// parodyti ataskaitą ...), o kiti laukai yra jau patikrinti serveryje. Message – serverio sudarytas aprašas,
/// kuris sako, ką komanda iš tiesų darys (ne modelio žodžiai).
/// </summary>
public sealed record CommandResponse(
    string Command,
    string Message,
    string? Table = null,
    FilterSpec? Filter = null,
    SortSpec? Sort = null,
    int? Limit = null,
    long? Matches = null,
    Dictionary<string, object?>? Values = null,
    long? RowId = null,
    ReportResult? Report = null,
    PendingChangeInfo? Change = null,
    SystemProposal? System = null,
    CreateTableRequest? NewTable = null,
    ColumnProposal? NewColumn = null,
    string? Format = null,
    List<HelpItem>? Help = null,
    AskResponse? Ask = null);

/// <summary>
/// Komandų valdymas: lietuviška komanda (įvesta arba pasakyta) -> modelis pasirenka vieną komandą iš ribotos aibės ->
/// programa patikrina ją pagal tikrą schemą ir pati įvykdo (parametrizuotos užklausos, formos, ataskaitos).
/// Modelis SQL nerašo. Duomenų keitimas (redagavimas keliems įrašams, trynimas) vyksta tik po vartotojo patvirtinimo
/// (<see cref="ChangeService"/>), naujo įrašo ir vieno įrašo redagavimo patvirtinimas – formos „Išsaugoti“.
/// Klausimai, kurių komandos neapima, perduodami ankstesniam klausimų režimui (<see cref="NlQueryService"/>).
/// </summary>
public sealed class CommandService
{
    private readonly DatabaseManager _databases;
    private readonly RecordService _records;
    private readonly ChangeService _changes;
    private readonly SystemBuilder _systems;
    private readonly NlQueryService _nl;
    private readonly ISqlTranslator _model;
    private readonly QueryLogger _log;
    private readonly AiOptions _ai;

    public CommandService(
        DatabaseManager databases, RecordService records, ChangeService changes, SystemBuilder systems,
        NlQueryService nl, ISqlTranslator model, QueryLogger log, IOptions<AiOptions> ai)
    {
        _databases = databases;
        _records = records;
        _changes = changes;
        _systems = systems;
        _nl = nl;
        _model = model;
        _log = log;
        _ai = ai.Value;
    }

    private sealed class Trace
    {
        public string Command = "";
        public string? Json;
        public string? Sql;
        public string Status = "ok";
        public int? RowCount;
        public long? SqlMs;
        public string? Error;
        public string? Message;
        public bool SkipLog;
        public PendingChange? Pending;
    }

    private sealed record Ctx(
        long Owner, long Actor, string? DbName, SchemaInfo Schema, TableInfo? OpenTable, FilterSpec? CurrentFilter,
        SortSpec? CurrentSort, JsonElement Cmd, string Text)
    {
        /// <summary>Duomenų bazės pavadinimas (komandoms, kurios dirba su duomenimis, jis visada yra).</summary>
        public string Db => DbName ?? throw new UserFacingException("Šiai komandai pirmiausia atidarykite duomenų bazę.");
    }

    /// <summary>Komandos, kurias galima vykdyti ir pradžios puslapyje, kai nėra atidarytos bazės.</summary>
    private static readonly HashSet<string> HomeCommands = new() { "create_system", "create_custom_system", "help", "clarify" };

    // ---------------------------------------------------------------- įėjimas

    public async Task<CommandResponse> RunAsync(
        long owner, long actor, string? db, CommandRequest req, CancellationToken ct)
    {
        var text = (req.Text ?? "").Trim();
        if (text.Length == 0)
            throw new UserFacingException("Įveskite komandą.");
        if (text.Length > 500)
            throw new UserFacingException("Komanda per ilga (daugiausia 500 simbolių).");

        var schema = db is null ? new SchemaInfo("", new List<TableInfo>()) : _databases.GetSchema(owner, db);
        var schemaText = db is null || schema.Tables.Count == 0 ? "" : _databases.DescribeForPrompt(owner, db, _ai.SampleRows);

        var open = string.IsNullOrWhiteSpace(req.Table)
            ? null
            : schema.Tables.FirstOrDefault(t => string.Equals(t.Name, req.Table, StringComparison.OrdinalIgnoreCase));

        FilterSpec? currentFilter = null;
        SortSpec? currentSort = null;
        if (open is not null)
        {
            try
            {
                currentFilter = req.Filter?.Items is not { Count: > 0 }
                    ? null
                    : RecordFilters.Normalize(req.Filter, open.Columns, open.Name);
                currentSort = req.Sort is null
                    ? null
                    : RecordFilters.NormalizeSort(req.Sort.Column, req.Sort.Direction, open.Columns, open.Name);
            }
            catch (UserFacingException)
            {
                currentFilter = null;
                currentSort = null;
            }
        }

        var total = Stopwatch.StartNew();
        var trace = new Trace();

        try
        {
            var userMessage = CommandPrompt.BuildUserMessage(
                text, schemaText, open?.Name, RecordFilters.Describe(currentFilter),
                currentSort is null ? null : $"{currentSort.Column} {currentSort.Direction}");

            var raw = await _model.CompleteJsonAsync(CommandPrompt.SystemPrompt, userMessage, ct);
            var cmd = ExtractJson(raw);
            trace.Json = cmd.GetRawText();

            var ctx = new Ctx(owner, actor, db, schema, open, currentFilter, currentSort, cmd, text);
            var response = await ExecuteAsync(ctx, trace, ct);

            trace.Command = response.Command;
            trace.Message = response.Message;
            if (!trace.SkipLog)
            {
                var logId = Write(actor, db ?? "*", text, trace, total);
                if (trace.Pending is not null)
                    trace.Pending.LogId = logId;
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Status = ex is UserFacingException ? "api_error" : "error";
            trace.Error = ex.Message;
            Write(actor, db ?? "*", text, trace, total);
            throw;
        }
    }

    // ---------------------------------------------------------------- vykdymas

    private async Task<CommandResponse> ExecuteAsync(Ctx ctx, Trace trace, CancellationToken ct)
    {
        var name = Str(ctx.Cmd, "command")?.Trim().ToLowerInvariant() ?? "";
        trace.Command = name;

        if (Array.IndexOf(CommandPrompt.Commands, name) < 0)
        {
            trace.Status = "refused";
            return Clarify("Komandos atpažinti nepavyko. Pabandykite kitaip, pavyzdžiui: „sukurk naują įrašą“ arba „išfiltruok rugsėjo mėn. įrašus“.");
        }

        if (ctx.DbName is null && !HomeCommands.Contains(name))
        {
            trace.Status = "refused";
            return Clarify("Šiai komandai pirmiausia atidarykite duomenų bazę. Čia galite kurti naują sistemą, pavyzdžiui: „sukurk bibliotekos sistemą“.");
        }

        try
        {
            return name switch
            {
                "open_table" => OpenTable(ctx),
                "filter" => Filter(ctx),
                "clear_filter" => ClearFilter(ctx),
                "sort" => Sort(ctx),
                "open_form" => OpenForm(ctx),
                "update_records" => UpdateRecords(ctx, trace),
                "delete_records" => DeleteRecords(ctx, trace),
                "report" => Report(ctx, trace),
                "create_system" => CreateSystem(ctx),
                "create_custom_system" => CreateCustomSystem(ctx),
                "create_table" => CreateTable(ctx),
                "add_column" => AddColumn(ctx),
                "export" => Export(ctx),
                "help" => Help(),
                "ask" => await AskAsync(ctx, trace, ct),
                _ => ClarifyFrom(ctx)
            };
        }
        catch (UserFacingException ex) when (ex.StatusCode is 400 or 404 && ex is not SqlRejectedException)
        {
            // Modelio pasirinkta komanda neatitiko tikrosios schemos (nėra tokio stulpelio, netinkama reikšmė ...).
            trace.Status = "refused";
            trace.Error = ex.Message;
            return Clarify(ex.Message);
        }
        catch (Exception ex) when (ex is SqlRejectedException or MySqlException)
        {
            trace.Status = "error";
            trace.Error = ex.Message;
            return Clarify("Komandos įvykdyti nepavyko: " + ex.Message);
        }
    }

    private static CommandResponse Clarify(string message) =>
        new("clarify", Limit300(message));

    private CommandResponse ClarifyFrom(Ctx ctx)
    {
        var say = Str(ctx.Cmd, "say");
        return Clarify(string.IsNullOrWhiteSpace(say)
            ? "Nesupratau komandos. Parašykite, ką norite padaryti, pavyzdžiui: „sukurk naują įrašą“ arba „išfiltruok rugsėjo mėn. įrašus“."
            : say!);
    }

    // ---------------------------------------------------------------- lentelės parinkimas

    private static TableInfo? PickTable(Ctx ctx, bool required = true)
    {
        var named = Str(ctx.Cmd, "table");
        if (!string.IsNullOrWhiteSpace(named))
        {
            var found = ctx.Schema.Tables.FirstOrDefault(t => string.Equals(t.Name, named.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? ctx.Schema.Tables.FirstOrDefault(t => RecordFilters.Fold(t.Name) == RecordFilters.Fold(named));
            if (found is not null)
                return found;
        }

        if (ctx.OpenTable is not null)
            return ctx.OpenTable;
        if (ctx.Schema.Tables.Count == 1)
            return ctx.Schema.Tables[0];

        if (!required)
            return null;

        if (ctx.Schema.Tables.Count == 0)
            throw new UserFacingException("Šioje duomenų bazėje dar nėra lentelių. Pirmiausia sukurkite lentelę arba sistemą.");

        throw new UserFacingException(
            $"Nepavyko nustatyti lentelės. Nurodykite ją komandoje. Lentelės: {string.Join(", ", ctx.Schema.Tables.Select(t => t.Name))}.");
    }

    private static FilterSpec? ReadFilter(Ctx ctx, TableInfo table)
    {
        if (!ctx.Cmd.TryGetProperty("filters", out var filters))
            return null;

        var items = RecordFilters.ParseItems(filters);
        if (items.Count == 0)
            return null;

        var match = Str(ctx.Cmd, "match")?.Trim().ToLowerInvariant() is "any" or "or" ? "any" : "all";
        return RecordFilters.Normalize(new FilterSpec(match, items), table.Columns, table.Name);
    }

    private static SortSpec? ReadSort(Ctx ctx, TableInfo table)
    {
        if (!ctx.Cmd.TryGetProperty("sort", out var sort) || sort.ValueKind != JsonValueKind.Object)
            return null;

        return RecordFilters.NormalizeSort(Str(sort, "column"), Str(sort, "direction"), table.Columns, table.Name);
    }

    private static int? ReadLimit(Ctx ctx)
    {
        if (!ctx.Cmd.TryGetProperty("limit", out var value))
            return null;

        var text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? Math.Min(n, 1000)
            : null;
    }

    private static bool Flag(JsonElement cmd, string name) =>
        cmd.TryGetProperty(name, out var v)
        && (v.ValueKind == JsonValueKind.True
            || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    // ---------------------------------------------------------------- komandos

    private static CommandResponse OpenTable(Ctx ctx)
    {
        var table = PickTable(ctx)!;
        return new CommandResponse("open_table", $"Atidaroma lentelė „{table.Name}“.", table.Name);
    }

    private CommandResponse Filter(Ctx ctx)
    {
        var table = PickTable(ctx)!;
        var filter = ReadFilter(ctx, table);
        if (filter is null)
            throw new UserFacingException("Nenurodytos filtro sąlygos. Pavyzdžiui: „rodyk klientus iš Kauno“.");

        // „Dar ...“ – papildome jau pritaikytą filtrą (tik kai abu jungiami „ir“ ir tai ta pati lentelė).
        if (Flag(ctx.Cmd, "add_to_current")
            && ctx.CurrentFilter is { IsEmpty: false } current
            && ctx.OpenTable is not null
            && string.Equals(ctx.OpenTable.Name, table.Name, StringComparison.OrdinalIgnoreCase)
            && current.Match == "all" && filter.Match == "all")
        {
            filter = new FilterSpec("all", current.Items.Concat(filter.Items).Take(RecordFilters.MaxItems).ToList());
        }

        var sort = ReadSort(ctx, table);
        var limit = ReadLimit(ctx);
        var (count, _) = _records.FindMatches(ctx.Owner, ctx.Db, table.Name, filter, 0);

        var shown = limit is > 0 ? Math.Min(count, limit.Value) : count;
        var description = RecordFilters.Describe(filter).TrimEnd('.');
        var message = count == 0
            ? $"Pagal sąlygas ({description}) įrašų nerasta."
            : $"Lentelėje „{table.Name}“ {Counted(shown, "rodomas", "rodomi", "rodoma")} {Records(shown)}: {description}.";

        return new CommandResponse("filter", message, table.Name, filter, sort, limit, count);
    }

    private static CommandResponse ClearFilter(Ctx ctx)
    {
        var table = PickTable(ctx, required: false);
        return new CommandResponse("clear_filter", "Filtras pašalintas, rodomi visi įrašai.", table?.Name);
    }

    private static CommandResponse Sort(Ctx ctx)
    {
        var table = PickTable(ctx)!;
        var sort = ReadSort(ctx, table)
                   ?? throw new UserFacingException("Nenurodyta, pagal kurį stulpelį rikiuoti.");
        var limit = ReadLimit(ctx);

        var direction = sort.Direction == "desc" ? "mažėjimo" : "didėjimo";
        var message = limit is > 0
            ? $"Lentelėje „{table.Name}“ rodoma pirmų {limit} įrašų pagal „{sort.Column}“ ({direction} tvarka)."
            : $"Lentelėje „{table.Name}“ rikiuojama pagal „{sort.Column}“ ({direction} tvarka).";

        return new CommandResponse("sort", message, table.Name, null, sort, limit);
    }

    /// <summary>Reikšmės formai: stulpelis surandamas schemoje, reikšmė paverčiama stulpelio tipo reikšme; id praleidžiamas.</summary>
    private static Dictionary<string, object?> ReadValues(Ctx ctx, TableInfo table)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!ctx.Cmd.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var property in values.EnumerateObject())
        {
            var column = RecordFilters.FindColumn(table.Columns, property.Name, table.Name);
            if (column.IsPrimaryKey)
                continue;

            var text = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };

            if (string.IsNullOrWhiteSpace(text))
                continue;

            var typed = DatabaseManager.ConvertForColumn(column, JsonSerializer.SerializeToElement(text));
            result[column.Name] = column.Type == "BOOLEAN" ? Convert.ToInt64(typed, CultureInfo.InvariantCulture) == 1 : typed;
        }

        return result;
    }

    private static string DescribeValues(Dictionary<string, object?> values) =>
        string.Join(", ", values.Select(v => $"{v.Key} = „{FormatValue(v.Value)}“"));

    private static string FormatValue(object? value) => value switch
    {
        null => "",
        bool b => b ? "taip" : "ne",
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };

    private static CommandResponse OpenForm(Ctx ctx)
    {
        var table = PickTable(ctx)!;
        var values = ReadValues(ctx, table);

        var message = values.Count == 0
            ? $"Atidaryta naujo įrašo forma lentelėje „{table.Name}“. Užpildykite laukus ir spauskite „Išsaugoti“."
            : $"Atidaryta naujo įrašo forma lentelėje „{table.Name}“. Užpildyta: {DescribeValues(values)}. Patikrinkite ir spauskite „Išsaugoti“.";

        return new CommandResponse("open_form", message, table.Name, Values: values);
    }

    private CommandResponse UpdateRecords(Ctx ctx, Trace trace)
    {
        var table = PickTable(ctx)!;
        var values = ReadValues(ctx, table);
        if (values.Count == 0)
            throw new UserFacingException("Nenurodyta, ką pakeisti. Pavyzdžiui: „pakeisk Jono miestą į Vilnių“.");

        var filter = ReadFilter(ctx, table);
        var all = Flag(ctx.Cmd, "all_rows");
        if (filter is null && !all)
            throw new UserFacingException(
                "Nenurodyta, kuriuos įrašus keisti. Jei norite pakeisti visus įrašus, parašykite „visų ... pakeisk ...“.");

        var (count, ids) = _records.FindMatches(ctx.Owner, ctx.Db, table.Name, filter, 2);
        var description = filter is null ? "visi įrašai" : RecordFilters.Describe(filter).TrimEnd('.');

        if (count == 0)
            return new CommandResponse("update_records", $"Pagal sąlygas ({description}) įrašų nerasta, nieko nekeičiama.", table.Name, filter, Matches: 0);

        // Vienas įrašas: atidarome jo redagavimo formą su pakeitimais, vartotojas patvirtina mygtuku „Išsaugoti“.
        if (count == 1 && ids.Count == 1)
        {
            return new CommandResponse(
                "edit_form",
                $"Rastas 1 įrašas ({description}). Atidaryta redagavimo forma su pakeitimais: {DescribeValues(values)}. Patikrinkite ir spauskite „Išsaugoti“.",
                table.Name, filter, Matches: 1, Values: values, RowId: ids[0]);
        }

        var set = string.Join(", ", values.Select(v => $"{DatabaseManager.Quote(v.Key)} = {RecordFilters.Literal(v.Value is bool b ? (b ? 1L : 0L) : v.Value)}"));
        var where = filter is null ? "" : " WHERE " + RecordFilters.BuildWhere(filter, table.Columns, RecordFilters.Literal);
        var sql = $"UPDATE {DatabaseManager.Quote(table.Name)} SET {set}{where}";

        return Propose(ctx, trace, table, sql, filter, count,
            $"{Counted(count, "Bus pakeistas", "Bus pakeisti", "Bus pakeista")} {Records(count)} ({description}): {DescribeValues(values)}. Patvirtinkite arba atšaukite.");
    }

    private CommandResponse DeleteRecords(Ctx ctx, Trace trace)
    {
        var table = PickTable(ctx)!;
        var filter = ReadFilter(ctx, table);
        var all = Flag(ctx.Cmd, "all_rows");
        if (filter is null && !all)
            throw new UserFacingException(
                "Nenurodyta, kuriuos įrašus trinti. Jei norite ištrinti visus įrašus, parašykite „ištrink visus ... įrašus“.");

        var (count, _) = _records.FindMatches(ctx.Owner, ctx.Db, table.Name, filter, 0);
        var description = filter is null ? "visi įrašai" : RecordFilters.Describe(filter).TrimEnd('.');
        if (count == 0)
            return new CommandResponse("delete_records", $"Pagal sąlygas ({description}) įrašų nerasta, nieko netrinama.", table.Name, filter, Matches: 0);

        var where = filter is null ? "" : " WHERE " + RecordFilters.BuildWhere(filter, table.Columns, RecordFilters.Literal);
        var sql = $"DELETE FROM {DatabaseManager.Quote(table.Name)}{where}";

        return Propose(ctx, trace, table, sql, filter, count,
            $"{Counted(count, "Bus ištrintas", "Bus ištrinti", "Bus ištrinta")} {Records(count)} ({description}). Patvirtinkite arba atšaukite.");
    }

    private CommandResponse Propose(
        Ctx ctx, Trace trace, TableInfo table, string sql, FilterSpec? filter, long count, string message)
    {
        trace.Sql = sql;
        try
        {
            var (pending, info) = _changes.Propose(ctx.Owner, ctx.Actor, ctx.Db, sql);
            trace.Status = "proposed";
            trace.RowCount = (int)Math.Min(info.AffectedRows, int.MaxValue);
            trace.Pending = pending;
            return new CommandResponse("change", message, table.Name, filter, Matches: count, Change: info);
        }
        catch (Exception ex) when (ex is SqlRejectedException or MySqlException)
        {
            trace.Status = "error";
            trace.Error = ex.Message;
            throw new UserFacingException("Pakeitimo paruošti nepavyko: " + ex.Message);
        }
    }

    private CommandResponse Report(Ctx ctx, Trace trace)
    {
        var table = PickTable(ctx)!;
        ctx.Cmd.TryGetProperty("report", out var report);
        var has = report.ValueKind == JsonValueKind.Object;

        string? S(string key) => has ? Str(report, key) : null;
        var limitText = S("limit");
        int? limit = int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

        var filter = ReadFilter(ctx, table);
        var spec = _records.NormalizeReport(
            table.Columns, table.Name, S("group_by"), S("date_part"), S("metric"), S("value_column"),
            S("chart"), S("order"), limit, filter, S("title"));

        var result = _records.RunReport(ctx.Owner, ctx.Db, spec);
        trace.Sql = result.Sql;
        trace.RowCount = result.Points.Count;

        return new CommandResponse("report", $"Ataskaita: {result.Title}.", result.Table, filter, Report: result);
    }

    private CommandResponse CreateSystem(Ctx ctx)
    {
        var key = Str(ctx.Cmd, "template");
        var template = SystemTemplates.Find(key)
                       ?? throw new UserFacingException(
                           $"Tokio šablono nėra. Galimi šablonai: {string.Join(", ", SystemTemplates.All.Select(t => t.Spec.Title))}.");

        var wanted = Sanitize(Str(ctx.Cmd, "name"), template.Name);
        var suggested = _systems.UniqueName(ctx.Owner, wanted);
        var spec = template with { Name = suggested };

        return new CommandResponse(
            "create_system",
            $"Siūloma sukurti sistemą „{template.Title}“ (lentelės: {string.Join(", ", template.Tables.Select(t => t.Name))}). Patvirtinkite kūrimą.",
            System: new SystemProposal(spec, suggested, "template"));
    }

    private CommandResponse CreateCustomSystem(Ctx ctx)
    {
        var tables = ReadTables(ctx.Cmd);
        if (tables.Count == 0)
            throw new UserFacingException("Nepavyko sudaryti sistemos struktūros. Aprašykite, kam ji skirta, plačiau.");

        var suggested = _systems.UniqueName(ctx.Owner, Sanitize(Str(ctx.Cmd, "name"), "sistema"));
        var spec = new SystemSpec(suggested, suggested, null, tables);

        try
        {
            _systems.Validate(ctx.Owner, spec);
        }
        catch (UserFacingException ex)
        {
            throw new UserFacingException("Pasiūlyta sistemos struktūra netinkama: " + ex.Message);
        }

        return new CommandResponse(
            "create_system",
            $"Siūloma sukurti sistemą „{suggested}“ (lentelės: {string.Join(", ", tables.Select(t => t.Name))}). Peržiūrėkite ir patvirtinkite.",
            System: new SystemProposal(spec, suggested, "custom"));
    }

    private CommandResponse CreateTable(Ctx ctx)
    {
        var tables = ReadTables(ctx.Cmd);
        SystemTable? one = tables.FirstOrDefault();

        // Leidžiame ir paprastesnį pavidalą: „name“ + „columns“ viršutiniame lygyje.
        if (one is null && ctx.Cmd.TryGetProperty("columns", out var columns))
        {
            one = new SystemTable(Str(ctx.Cmd, "name") ?? "", ReadColumns(columns), null);
        }

        if (one is null || string.IsNullOrWhiteSpace(one.Name) || one.Columns.Count == 0)
            throw new UserFacingException("Nenurodytas lentelės pavadinimas arba stulpeliai. Pavyzdžiui: „sukurk lentelę tiekėjai su stulpeliais pavadinimas ir miestas“.");

        DatabaseManager.ValidateIdentifier(one.Name.Trim(), "lentelės pavadinimas");
        if (ctx.Schema.Tables.Any(t => string.Equals(t.Name, one.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new UserFacingException($"Lentelė „{one.Name}“ jau yra.");
        if (one.Columns.Count > DatabaseManager.MaxCreateColumns)
            throw new UserFacingException($"Lentelėje gali būti daugiausia {DatabaseManager.MaxCreateColumns} stulpelių.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id" };
        var clean = new List<ColumnDefinition>();
        foreach (var column in one.Columns)
        {
            var columnName = (column.Name ?? "").Trim();
            DatabaseManager.ValidateIdentifier(columnName, "stulpelio pavadinimas");
            if (!seen.Add(columnName))
                throw new UserFacingException($"Stulpelio pavadinimas „{columnName}“ kartojasi arba yra rezervuotas (id kuriamas automatiškai).");
            clean.Add(new ColumnDefinition(columnName, DatabaseManager.NormalizeType(column.Type)));
        }

        var request = new CreateTableRequest(one.Name.Trim(), clean);
        return new CommandResponse(
            "create_table",
            $"Siūloma sukurti lentelę „{request.Name}“ su stulpeliais: {string.Join(", ", clean.Select(c => $"{c.Name} ({TypeLabel(c.Type)})"))}. Patvirtinkite kūrimą.",
            NewTable: request);
    }

    private CommandResponse AddColumn(Ctx ctx)
    {
        var table = PickTable(ctx)!;
        var name = (Str(ctx.Cmd, "name") ?? "").Trim();
        DatabaseManager.ValidateIdentifier(name, "stulpelio pavadinimas");
        if (table.Columns.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new UserFacingException($"Lentelėje „{table.Name}“ stulpelis „{name}“ jau yra.");

        var type = DatabaseManager.NormalizeType(Str(ctx.Cmd, "type") ?? "TEXT");
        return new CommandResponse(
            "add_column",
            $"Siūloma į lentelę „{table.Name}“ pridėti stulpelį „{name}“ ({TypeLabel(type)}). Patvirtinkite.",
            table.Name, NewColumn: new ColumnProposal(table.Name, name, type));
    }

    private static CommandResponse Export(Ctx ctx)
    {
        var format = Str(ctx.Cmd, "format")?.Trim().ToLowerInvariant() is "print" or "pdf" ? "print" : "csv";
        return new CommandResponse(
            "export",
            format == "csv" ? "Rodomi duomenys atsisiunčiami CSV failu." : "Atidaromas spausdinimo langas (galite pasirinkti „Išsaugoti kaip PDF“).",
            ctx.OpenTable?.Name, Format: format);
    }

    private static CommandResponse Help() =>
        new("help", "Štai ką galite pasakyti ar parašyti komandų juostoje:", Help: HelpItems);

    private async Task<CommandResponse> AskAsync(Ctx ctx, Trace trace, CancellationToken ct)
    {
        if (!_ai.FreeQuery)
            return Clarify("Šios komandos nepavyko paversti veiksmu. Pabandykite vieną iš komandų (parašykite „pagalba“).");

        var question = Str(ctx.Cmd, "question");
        if (string.IsNullOrWhiteSpace(question))
            question = ctx.Text;

        // Šį klausimą į žurnalą įrašo klausimų režimas (NlQueryService), todėl čia nerašome antrą kartą.
        trace.SkipLog = true;
        var answer = await _nl.AskAsync(ctx.Owner, ctx.Actor, ctx.Db, question, ct, allowChanges: false);
        return new CommandResponse("ask", answer.Explanation ?? "", Ask: answer);
    }

    // ---------------------------------------------------------------- pagalbinės

    public static readonly List<HelpItem> HelpItems = new()
    {
        new("Įrašai ir formos", "Naujo įrašo forma, pavienio įrašo redagavimas.",
            new() { "sukurk naują įrašą", "pridėk klientą Joną iš Kauno", "pakeisk Jono Petraičio miestą į Vilnių" }),
        new("Filtravimas ir rikiavimas", "Parodo tik tuos įrašus, kurie atitinka sąlygas.",
            new() { "išfiltruok rugsėjo mėn. įrašus", "rodyk klientus iš Kauno", "užsakymai nuo 100 iki 300 eurų", "surikiuok pagal kainą nuo didžiausios", "3 brangiausi užsakymai", "išvalyk filtrą" }),
        new("Keitimas ir trynimas", "Keli įrašai keičiami ar trinami tik po jūsų patvirtinimo.",
            new() { "ištrink visus neapmokėtus užsakymus", "visiems klientams iš Kauno pakeisk miestą į Vilnius" }),
        new("Ataskaitos", "Santrauka su diagrama; galima atsisiųsti CSV arba spausdinti (PDF).",
            new() { "ataskaita: užsakymų suma pagal mėnesį", "kiek klientų yra kiekviename mieste, skritulinė diagrama", "vidutinė užsakymo kaina pagal produktą" }),
        new("Sistemos ir lentelės", "Paruoštos arba pagal aprašymą sukurtos informacinės sistemos.",
            new() { "sukurk bibliotekos sistemą", "sukurk sandėlio sistemą", "sukurk sistemą šunų prieglaudai", "pridėk lentelei klientai stulpelį telefonas" }),
        new("Duomenų atsisiuntimas", "Rodomi duomenys CSV failu arba spausdinimui.",
            new() { "atsisiųsk CSV", "atspausdink" }),
        new("Sudėtingi klausimai", "Kai komandų neužtenka, klausimas paverčiamas tik skaitančia užklausa.",
            new() { "kuris klientas išleido daugiausiai pinigų?" })
    };

    private static string TypeLabel(string type) => type switch
    {
        "INTEGER" => "sveikasis skaičius",
        "REAL" => "skaičius su kableliu",
        "TEXT" => "tekstas",
        "DATE" => "data",
        "BOOLEAN" => "taip / ne",
        _ => type
    };

    /// <summary>Lietuviška galūnė: 0 – vienaskaita (1 įrašas), 1 – kelios (2 įrašai), 2 – daug (10 įrašų).</summary>
    private static int Form(long n)
    {
        var last = n % 10;
        var tens = n % 100;
        if (last == 1 && tens != 11) return 0;
        if (last is >= 2 and <= 9 && (tens < 11 || tens > 19)) return 1;
        return 2;
    }

    /// <summary>Skaičius su daiktavardžiu: 1 įrašas, 2 įrašai, 10 įrašų.</summary>
    public static string Records(long n) => $"{n} {new[] { "įrašas", "įrašai", "įrašų" }[Form(n)]}";

    /// <summary>Veiksmažodis, suderintas su skaičiumi: „Bus ištrintas“ (1), „Bus ištrinti“ (2), „Bus ištrinta“ (10).</summary>
    private static string Counted(long n, string one, string few, string many) => new[] { one, few, many }[Form(n)];

    private static string Sanitize(string? name, string fallback)
    {
        var folded = RecordFilters.Fold(name ?? "");
        var sb = new StringBuilder();
        foreach (var ch in folded)
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch == '_' ? ch : '_');

        var text = sb.ToString().Trim('_');
        if (text.Length == 0 || !char.IsAsciiLetter(text[0]))
            return fallback;

        return text.Length > 40 ? text[..40] : text;
    }

    private static List<SystemTable> ReadTables(JsonElement cmd)
    {
        var tables = new List<SystemTable>();
        if (!cmd.TryGetProperty("tables", out var array) || array.ValueKind != JsonValueKind.Array)
            return tables;

        foreach (var node in array.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object)
                continue;

            var columns = node.TryGetProperty("columns", out var c) ? ReadColumns(c) : new List<ColumnDefinition>();
            var rows = new List<List<string?>>();
            if (node.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in r.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Array)
                        continue;

                    rows.Add(row.EnumerateArray().Select(v => v.ValueKind switch
                    {
                        JsonValueKind.String => v.GetString(),
                        JsonValueKind.Number => v.GetRawText(),
                        JsonValueKind.True => "taip",
                        JsonValueKind.False => "ne",
                        _ => null
                    }).ToList());
                }
            }

            tables.Add(new SystemTable(Str(node, "name") ?? "", columns, rows));
        }

        return tables;
    }

    private static List<ColumnDefinition> ReadColumns(JsonElement array)
    {
        var columns = new List<ColumnDefinition>();
        if (array.ValueKind != JsonValueKind.Array)
            return columns;

        foreach (var node in array.EnumerateArray())
        {
            if (node.ValueKind == JsonValueKind.Object)
                columns.Add(new ColumnDefinition(Str(node, "name") ?? "", Str(node, "type") ?? "TEXT"));
            else if (node.ValueKind == JsonValueKind.String)
                columns.Add(new ColumnDefinition(node.GetString() ?? "", "TEXT"));
        }

        return columns;
    }

    private static string? Str(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value))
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

    private static string Limit300(string text)
    {
        var t = text.Trim();
        return t.Length <= 300 ? t : t[..300] + "…";
    }

    /// <summary>Iš modelio teksto ištraukia JSON objektą (toleruoja ``` apvalkalą ir papildomą tekstą aplink).</summary>
    public static JsonElement ExtractJson(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0)
                text = text[(firstNewline + 1)..];
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
                text = text[..lastFence];
            text = text.Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(text[start..(end + 1)]);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // krentame žemyn į klaidos pranešimą
            }
        }

        throw new UserFacingException("Nepavyko perskaityti DI atsakymo. Pabandykite performuluoti komandą.", 502);
    }

    private long? Write(long actor, string db, string text, Trace trace, Stopwatch total)
    {
        return _log.Log(new QueryLogEntry(
            db, text, trace.Sql, trace.Message ?? trace.Error, trace.Status, 1, trace.RowCount, trace.SqlMs,
            total.ElapsedMilliseconds, trace.Error, $"{_model.Provider}/{_model.Model}", actor,
            string.IsNullOrEmpty(trace.Command) ? null : trace.Command, trace.Json));
    }
}
