using System.Collections.Concurrent;
using System.Security.Cryptography;
using LtSqlStudio.Models;
using MySqlConnector;

namespace LtSqlStudio.Services;

/// <summary>
/// Pakeitimas (INSERT / UPDATE / DELETE), kurį pasiūlė DI, bet vartotojas dar nepatvirtino.
/// Laikomas serverio atmintyje; naršyklė gauna tik jo numerį.
/// </summary>
public sealed class PendingChange
{
    public required string Id { get; init; }
    public required long OwnerId { get; init; }
    public required long ActorId { get; init; }
    public required string Db { get; init; }
    public required ChangeStatement Statement { get; init; }
    public required DateTime ExpiresUtc { get; init; }

    /// <summary>Klausimo įrašo numeris užklausų žurnale (kad jį būtų galima atnaujinti po patvirtinimo).</summary>
    public long? LogId { get; set; }
}

/// <summary>
/// Duomenų keitimas lietuviška kalba vyksta dviem žingsniais:
///  1) <see cref="Propose"/> – patikrina DI pasiūlytą užklausą, išbando ją (transakcija atšaukiama) ir sužino,
///     kiek eilučių ji paveiktų. Duomenys dar NEPAKEISTI. Vartotojas gauna pakeitimo numerį.
///  2) <see cref="Apply"/> – įvykdo pakeitimą tik tada, kai vartotojas jį patvirtino. Vykdoma būtent ta užklausa,
///     kuri buvo parodyta: naršyklė SQL nesiunčia, siunčia tik numerį, todėl jos pakeisti negalima.
/// Pakeitimas galioja 10 minučių ir gali būti įvykdytas tik vieną kartą.
/// </summary>
public sealed class ChangeService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private const int MaxPendingPerUser = 20;
    private const int PreviewRows = 20;

    private readonly QueryExecutor _executor;
    private readonly QueryLogger _log;
    private readonly ConcurrentDictionary<string, PendingChange> _pending = new();

    public ChangeService(QueryExecutor executor, QueryLogger log)
    {
        _executor = executor;
        _log = log;
    }

    /// <summary>
    /// Patikrina ir išbando pasiūlytą pakeitimą. Meta <see cref="SqlRejectedException"/> arba MySqlException,
    /// jei užklausa neleidžiama ar jos įvykdyti nepavyksta (tuomet DI gali bandyti ją pataisyti).
    /// </summary>
    public (PendingChange Pending, PendingChangeInfo Info) Propose(long ownerId, long actorId, string db, string sql)
    {
        var schema = DatabaseManager.SchemaFor(ownerId, db);
        var statement = SqlGuard.ValidateChange(sql, new[] { schema });

        var affected = _executor.DryRunChange(ownerId, db, statement);
        var preview = TryPreview(ownerId, db, statement);

        Prune(actorId);

        var pending = new PendingChange
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            OwnerId = ownerId,
            ActorId = actorId,
            Db = db,
            Statement = statement,
            ExpiresUtc = DateTime.UtcNow + Lifetime
        };
        _pending[pending.Id] = pending;

        var info = new PendingChangeInfo(
            pending.Id, statement.Kind, statement.Table, statement.Sql, affected,
            statement.AffectsAllRows, preview, (int)Lifetime.TotalSeconds);

        return (pending, info);
    }

    /// <summary>Įvykdo patvirtintą pakeitimą. Antras bandymas su tuo pačiu numeriu nepavyksta.</summary>
    public ApplyChangeResult Apply(string id, long actorId)
    {
        var pending = Take(id, actorId);

        try
        {
            // Dar kartą tikriname, nors užklausa jau buvo patikrinta, kai ji buvo pasiūlyta.
            var schema = DatabaseManager.SchemaFor(pending.OwnerId, pending.Db);
            var statement = SqlGuard.ValidateChange(pending.Statement.Sql, new[] { schema });

            var affected = _executor.ApplyChange(pending.OwnerId, pending.Db, statement);

            if (pending.LogId is { } logId)
                _log.UpdateOutcome(logId, "applied", (int)Math.Min(affected, int.MaxValue), null);

            return new ApplyChangeResult(statement.Kind, statement.Table, affected);
        }
        catch (Exception ex)
        {
            if (pending.LogId is { } logId)
                _log.UpdateOutcome(logId, "error", null, ex.Message);
            throw;
        }
    }

    /// <summary>Vartotojas atsisakė pakeitimo. Jei jis jau nebegalioja, nieko daryti nereikia.</summary>
    public void Cancel(string id, long actorId)
    {
        PendingChange pending;
        try
        {
            pending = Take(id, actorId);
        }
        catch (UserFacingException)
        {
            return;
        }

        if (pending.LogId is { } logId)
            _log.UpdateOutcome(logId, "cancelled", null, null);
    }

    private PendingChange Take(string id, long actorId)
    {
        if (!string.IsNullOrEmpty(id)
            && _pending.TryGetValue(id, out var found)
            && found.ActorId == actorId
            && _pending.TryRemove(new KeyValuePair<string, PendingChange>(id, found))
            && found.ExpiresUtc >= DateTime.UtcNow)
        {
            return found;
        }

        throw new UserFacingException(
            "Šis pakeitimas nebegalioja: jis jau įvykdytas, atšauktas arba praėjo daugiau nei 10 minučių. " +
            "Užduokite klausimą dar kartą.", 404);
    }

    private QueryResult? TryPreview(long ownerId, string db, ChangeStatement statement)
    {
        var select = SqlGuard.BuildPreviewSelect(statement, PreviewRows);
        if (select is null)
            return null;

        try
        {
            return _executor.RunReadOnly(ownerId, db, select, PreviewRows);
        }
        catch (Exception ex) when (ex is MySqlException or UserFacingException)
        {
            // Peržiūra tik papildo patvirtinimą; jei jos sudaryti nepavyko, pakeitimas vis tiek aprašomas SQL tekstu.
            return null;
        }
    }

    /// <summary>Pašalina pasibaigusius pakeitimus ir neleidžia vienam vartotojui kaupti jų per daug.</summary>
    private void Prune(long actorId)
    {
        var now = DateTime.UtcNow;
        foreach (var (key, value) in _pending)
        {
            if (value.ExpiresUtc < now)
                _pending.TryRemove(key, out _);
        }

        var mine = _pending.Values.Where(p => p.ActorId == actorId).OrderBy(p => p.ExpiresUtc).ToList();
        for (var i = 0; i <= mine.Count - MaxPendingPerUser; i++)
            _pending.TryRemove(mine[i].Id, out _);
    }
}
