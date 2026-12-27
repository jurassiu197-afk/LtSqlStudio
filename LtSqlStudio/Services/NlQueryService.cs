using System.Diagnostics;
using LtSqlStudio.Models;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// Pagrindinė funkcija: klausimas lietuviškai -> DI sugeneruota SQL -> saugus vykdymas -> rezultatai.
/// Jei sugeneruota užklausa nepavyksta, DI (pagal nustatymą „Ai:SelfRepair“) duodama viena galimybė ją pataisyti.
/// Kiekvienas klausimas įrašomas į užklausų žurnalą (MySQL lentelė query_log).
///
/// Dirbant su viena konkrečia duomenų baze, DI gali pasiūlyti ir duomenų keitimą (pridėti, pakeisti, ištrinti).
/// Toks pakeitimas čia NIEKADA nevykdomas: jis tik patikrinamas ir išbandomas, o vartotojas gauna
/// patvirtinimo numerį (žr. <see cref="ChangeService"/>).
/// </summary>
public sealed class NlQueryService
{
    private readonly DatabaseManager _databases;
    private readonly QueryExecutor _executor;
    private readonly ChangeService _changes;
    private readonly ISqlTranslator _translator;
    private readonly QueryLogger _queryLog;
    private readonly AiOptions _ai;

    public NlQueryService(
        DatabaseManager databases, QueryExecutor executor, ChangeService changes, ISqlTranslator translator,
        QueryLogger queryLog, IOptions<AiOptions> ai)
    {
        _databases = databases;
        _executor = executor;
        _changes = changes;
        _translator = translator;
        _queryLog = queryLog;
        _ai = ai.Value;
    }

    /// <summary>Kas įvyko vykdant klausimą – pildoma eigoje, o gale įrašoma į žurnalą.</summary>
    private sealed class RunTrace
    {
        public string? Sql;
        public string? Explanation;
        public int Attempts;
        public string Status = "error";
        public int? RowCount;
        public long? SqlMs;
        public string? Error;
        public PendingChange? Pending;
    }

    /// <summary>
    /// ownerId – kieno duomenų bazėse ieškoma; actorId – kas klausia (žurnalui; administratorius gali klausti kito vartotojo bazėse).
    /// dbName == null – klausimas visoms savininko bazėms iš karto (tik skaitymas).
    /// </summary>
    public async Task<AskResponse> AskAsync(
        long ownerId, long actorId, string? dbName, string? question, CancellationToken ct, bool allowChanges = true)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new UserFacingException("Įveskite klausimą.");

        question = question.Trim();
        if (question.Length > 500)
            throw new UserFacingException("Klausimas per ilgas (daugiausia 500 simbolių).");

        var schema = dbName is null
            ? _databases.DescribeAllForPrompt(ownerId, _ai.SampleRows)
            : _databases.DescribeForPrompt(ownerId, dbName, _ai.SampleRows);
        if (string.IsNullOrWhiteSpace(schema))
            throw new UserFacingException(dbName is null
                ? "Dar neturite nė vienos lentelės – pirmiausia sukurkite duomenų bazę ir lentelę."
                : "Šioje duomenų bazėje dar nėra lentelių – pirmiausia sukurkite lentelę.");

        var total = Stopwatch.StartNew();
        var trace = new RunTrace();

        try
        {
            var response = await TranslateAndRunAsync(
                ownerId, actorId, dbName, question, schema, trace, ct, allowChanges && dbName is not null);
            var logId = WriteLog(actorId, dbName, question, trace, total);
            if (trace.Pending is not null)
                trace.Pending.LogId = logId;
            return response;
        }
        catch (OperationCanceledException)
        {
            throw; // naršyklė nutraukė užklausą – žurnale nieko nerašome
        }
        catch (Exception ex)
        {
            // Pvz., DI paslauga nepasiekiama arba nėra ryšio su MySQL.
            trace.Status = ex is UserFacingException ? "api_error" : "error";
            trace.Error = ex.Message;
            WriteLog(actorId, dbName, question, trace, total);
            throw;
        }
    }

    private async Task<AskResponse> TranslateAndRunAsync(
        long ownerId, long actorId, string? dbName, string question, string schema, RunTrace trace, CancellationToken ct,
        bool allowChanges)
    {
        // Keisti duomenis galima tik tada, kai aišku, kurią bazę keičiame (ir kai režimas tai leidžia).

        // 1 bandymas
        trace.Attempts = 1;
        var first = await _translator.TranslateAsync(question, schema, null, allowChanges, ct);
        trace.Sql = first.Sql;
        trace.Explanation = first.Explanation;

        if (first.Sql is null)
        {
            trace.Status = "refused";
            return new AskResponse(null, first.Explanation ?? "Šio klausimo nepavyko paversti užklausa.", null, null);
        }

        if (SqlGuard.IsChangeStatement(first.Sql))
        {
            if (!allowChanges)
            {
                trace.Status = "refused";
                return new AskResponse(
                    null,
                    dbName is null
                        ? "Duomenis keisti galima tik atidarius konkrečią duomenų bazę. Čia galite tik ieškoti."
                        : "Šiuo būdu duomenų keisti negalima. Naudokite komandas, pavyzdžiui: „pakeisk Jono miestą į Vilnių“ arba „ištrink visus neapmokėtus užsakymus“.",
                    null, null);
            }

            return await ProposeChangeAsync(ownerId, actorId, dbName!, question, schema, first, trace, ct);
        }

        try
        {
            var result = _executor.RunReadOnly(ownerId, dbName, first.Sql);
            trace.Status = "ok";
            trace.RowCount = result.Rows.Count;
            trace.SqlMs = result.ElapsedMs;
            return new AskResponse(first.Sql, first.Explanation, result, null);
        }
        catch (Exception ex) when (IsQueryProblem(ex))
        {
            trace.Error = ex.Message;

            if (!_ai.SelfRepair)
            {
                // Pataisymas išjungtas (taupomos DI užklausos) – rodome klaidą ir sugeneruotą SQL.
                trace.Status = "error";
                return new AskResponse(
                    first.Sql, first.Explanation, null, "Užklausos įvykdyti nepavyko: " + ex.Message);
            }

            // 2 bandymas: DI pamato klaidą ir pataiso užklausą
            trace.Attempts = 2;

            var repair = new RepairRequest(first.RawResponse, first.Sql, ex.Message);
            var second = await _translator.TranslateAsync(question, schema, repair, allowChanges, ct);

            if (second.Sql is null)
            {
                trace.Status = "error";
                return new AskResponse(
                    first.Sql, second.Explanation ?? first.Explanation, null,
                    "Užklausos įvykdyti nepavyko: " + ex.Message);
            }

            trace.Sql = second.Sql;
            trace.Explanation = second.Explanation ?? first.Explanation;

            try
            {
                var result = _executor.RunReadOnly(ownerId, dbName, second.Sql);
                trace.Status = "repaired";
                trace.RowCount = result.Rows.Count;
                trace.SqlMs = result.ElapsedMs;
                return new AskResponse(second.Sql, second.Explanation ?? first.Explanation, result, null);
            }
            catch (Exception ex2) when (IsQueryProblem(ex2))
            {
                trace.Status = "error";
                trace.Error = ex2.Message;
                return new AskResponse(
                    second.Sql, second.Explanation ?? first.Explanation, null,
                    "Užklausos įvykdyti nepavyko: " + ex2.Message);
            }
        }
    }

    /// <summary>
    /// DI pasiūlė pakeisti duomenis. Užklausa patikrinama ir išbandoma (nieko nekeičiant), o vartotojas gauna
    /// pakeitimo aprašą su patvirtinimo numeriu. Jei išbandymas nepavyksta, DI duodama viena galimybė pataisyti.
    /// </summary>
    private async Task<AskResponse> ProposeChangeAsync(
        long ownerId, long actorId, string dbName, string question, string schema,
        TranslationResult first, RunTrace trace, CancellationToken ct)
    {
        var current = first;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (pending, info) = _changes.Propose(ownerId, actorId, dbName, current.Sql!);
                trace.Status = "proposed";
                trace.RowCount = (int)Math.Min(info.AffectedRows, int.MaxValue);
                trace.Pending = pending;
                return new AskResponse(current.Sql, current.Explanation, null, null, info);
            }
            catch (Exception ex) when (IsQueryProblem(ex))
            {
                trace.Error = ex.Message;
                var message = "Pakeitimo paruošti nepavyko: " + ex.Message;

                if (attempt >= 2 || !_ai.SelfRepair)
                {
                    trace.Status = "error";
                    return new AskResponse(current.Sql, current.Explanation, null, message);
                }

                trace.Attempts = 2;

                var repair = new RepairRequest(current.RawResponse, current.Sql!, ex.Message);
                var next = await _translator.TranslateAsync(question, schema, repair, allowChanges: true, ct);

                if (next.Sql is null)
                {
                    trace.Status = "error";
                    return new AskResponse(current.Sql, next.Explanation ?? current.Explanation, null, message);
                }

                trace.Sql = next.Sql;
                trace.Explanation = next.Explanation ?? current.Explanation;
                current = next with { Explanation = trace.Explanation };
            }
        }
    }

    /// <summary>
    /// Ar klaida kilo dėl pačios užklausos (tuomet verta paprašyti DI ją pataisyti). Prisijungimo ar
    /// teisių klaidos taip pat meta MySqlException, bet jų taisymas užklausos nepagerintų.
    /// </summary>
    private static bool IsQueryProblem(Exception ex) =>
        ex is SqlRejectedException
        || (ex is MySqlException mysql && !MySqlErrors.IsInfrastructureProblem(mysql));

    private long? WriteLog(long actorId, string? dbName, string question, RunTrace trace, Stopwatch total)
    {
        return _queryLog.Log(new QueryLogEntry(
            dbName ?? "*", question, trace.Sql, trace.Explanation, trace.Status, trace.Attempts,
            trace.RowCount, trace.SqlMs, total.ElapsedMilliseconds, trace.Error,
            $"{_translator.Provider}/{_translator.Model}", actorId));
    }
}
