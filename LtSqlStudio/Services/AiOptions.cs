namespace LtSqlStudio.Services;

/// <summary>Bendri DI nustatymai – skiltis „Ai“ faile appsettings.json.</summary>
public sealed class AiOptions
{
    /// <summary>Kuris DI tiekėjas verčia klausimus į SQL: „Gemini“ (Google) arba „Claude“ (Anthropic).</summary>
    public string Provider { get; set; } = "Gemini";

    /// <summary>Kiek pavyzdinių eilučių iš kiekvienos lentelės siųsti DI (0 = nesiųsti jokių duomenų, tik schemą).</summary>
    public int SampleRows { get; set; } = 3;

    /// <summary>
    /// Ar, nepavykus sugeneruotai užklausai, vieną kartą paprašyti DI ją pataisyti. Tai antra DI užklausa,
    /// o nemokamas Gemini planas turi mažą užklausų limitą – jį taupant galima išjungti (false).
    /// </summary>
    public bool SelfRepair { get; set; } = true;

    /// <summary>
    /// Ar komandų juostoje leisti ir laisvus klausimus, kurių komandos neapima (jie paverčiami tik skaitančia
    /// SQL užklausa kaip klausimų režime). false – komandų juosta vykdo tik paruoštas komandas.
    /// </summary>
    public bool FreeQuery { get; set; } = true;
}

/// <summary>Google Gemini API nustatymai – skiltis „Gemini“ faile appsettings.json.</summary>
public sealed class GeminiOptions
{
    /// <summary>
    /// Gemini API raktas iš https://aistudio.google.com/apikey. Jei tuščias, naudojamas aplinkos kintamasis
    /// GEMINI_API_KEY (arba GOOGLE_API_KEY). Patogiausia laikyti „User Secrets“ (žr. README).
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Modelio kodas. Numatytasis turi nemokamą planą. Kitų kodų sąrašas: https://ai.google.dev/gemini-api/docs/models
    /// </summary>
    public string Model { get; set; } = "gemini-3.1-flash-lite";

    public string ApiUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";

    /// <summary>Atsakymo ilgio riba. Rezervas reikalingas, nes kai kurie modeliai „mąsto“ prieš atsakydami.</summary>
    public int MaxOutputTokens { get; set; } = 4096;
}
