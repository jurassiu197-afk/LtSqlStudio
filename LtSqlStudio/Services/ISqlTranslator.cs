namespace LtSqlStudio.Services;

/// <summary>DI atsakymas: Sql == null reiškia, kad klausimo paversti užklausa nepavyko (priežastis – Explanation).</summary>
public sealed record TranslationResult(string? Sql, string? Explanation, string RawResponse);

/// <summary>Informacija DI, kad ji pataisytų užklausą, kuri nepavyko.</summary>
public sealed record RepairRequest(string PreviousRawResponse, string FailedSql, string ErrorMessage);

/// <summary>
/// DI tiekėjas, paverčiantis klausimą lietuvių kalba į SQL. Įgyvendinimai: <see cref="GeminiSqlTranslator"/>
/// ir <see cref="ClaudeSqlTranslator"/>; kuris naudojamas, nusprendžia nustatymas „Ai:Provider“.
/// </summary>
public interface ISqlTranslator
{
    /// <summary>Tiekėjo pavadinimas (Gemini arba Claude).</summary>
    string Provider { get; }

    /// <summary>Naudojamas modelis (rašomas į užklausų žurnalą).</summary>
    string Model { get; }

    /// <summary>Ar nurodytas API raktas (naudojama tik paleidimo metu pranešti, ką daryti).</summary>
    bool HasApiKey { get; }

    /// <summary>
    /// allowChanges = true: be klausimų DI gali pasiūlyti ir įrašų pridėjimą, keitimą ar trynimą (jie vykdomi tik
    /// po vartotojo patvirtinimo). false: tik skaitymo užklausos.
    /// </summary>
    Task<TranslationResult> TranslateAsync(
        string question, string schemaText, RepairRequest? repair, bool allowChanges, CancellationToken ct);

    /// <summary>
    /// Bendras modelio iškvietimas komandoms atpažinti: sisteminiai nurodymai + vartotojo žinutė, atsakymas –
    /// JSON tekstas. Modelis čia SQL nerašo; atsakymą tikrina ir vykdo <see cref="CommandService"/>.
    /// </summary>
    Task<string> CompleteJsonAsync(string systemPrompt, string userMessage, CancellationToken ct);
}
