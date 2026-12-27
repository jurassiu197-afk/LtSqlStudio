using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace LtSqlStudio.Services;

/// <summary>
/// Paverčia klausimą lietuvių kalba į MySQL / MariaDB SELECT užklausą naudodamas Google Gemini
/// (Gemini API, metodas generateContent). Veikia su nemokamu planu, kurį gaunate Google AI Studio.
/// Naudojamas, kai nustatyme „Ai:Provider“ nurodyta „Gemini“ (numatyta).
/// </summary>
public sealed class GeminiSqlTranslator : ISqlTranslator
{
    private static readonly JsonSerializerOptions ApiJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly GeminiOptions _options;
    private readonly ILogger<GeminiSqlTranslator> _logger;

    public GeminiSqlTranslator(HttpClient http, IOptions<GeminiOptions> options, ILogger<GeminiSqlTranslator> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public string Provider => "Gemini";

    public string Model => NormalizedModel;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ResolveApiKey());

    /// <summary>Modelio kodas be priešdėlio „models/“ (abu užrašymai leidžiami nustatymuose).</summary>
    private string NormalizedModel
    {
        get
        {
            var model = (_options.Model ?? "").Trim();
            return model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? model["models/".Length..] : model;
        }
    }

    private string? ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            return _options.ApiKey.Trim();

        var fromEnv = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(fromEnv))
            fromEnv = Environment.GetEnvironmentVariable("GOOGLE_API_KEY");

        return string.IsNullOrWhiteSpace(fromEnv) ? null : fromEnv.Trim();
    }

    public async Task<TranslationResult> TranslateAsync(
        string question, string schemaText, RepairRequest? repair, bool allowChanges, CancellationToken ct)
    {
        var apiKey = ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new UserFacingException(
                "Nenustatytas Gemini API raktas. Raktą gausite https://aistudio.google.com/apikey. " +
                "Įrašykite jį į „User Secrets“ arba nustatykite aplinkos kintamąjį GEMINI_API_KEY " +
                "(žr. README.md), tada paleiskite programą iš naujo.", 503);
        }

        var model = NormalizedModel;
        if (model.Length == 0)
            throw new UserFacingException("Nenurodytas Gemini modelis (nustatymas „Gemini:Model“).", 503);

        // Gemma šeimos modeliai per šį API nepriima atskiros sisteminės instrukcijos ir JSON režimo –
        // tada nurodymus įterpiame į pirmą žinutę, o JSON ištraukiame iš teksto.
        var gemma = model.StartsWith("gemma", StringComparison.OrdinalIgnoreCase);

        var systemPrompt = SqlPrompt.SystemPromptFor(allowChanges);

        var firstMessage = SqlPrompt.BuildUserMessage(question, schemaText);
        if (gemma)
            firstMessage = systemPrompt + "\n\n" + firstMessage;

        var contents = new List<GeminiContent> { GeminiContent.Of("user", firstMessage) };
        if (repair is not null)
        {
            contents.Add(GeminiContent.Of("model", repair.PreviousRawResponse));
            contents.Add(GeminiContent.Of("user", SqlPrompt.BuildRepairMessage(repair)));
        }

        var request = new GeminiRequest(
            gemma ? null : new GeminiContent(null, new List<GeminiPart> { new(systemPrompt) }),
            contents,
            new GeminiGenerationConfig(_options.MaxOutputTokens, gemma ? null : "application/json"));

        var url = $"{_options.ApiUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:generateContent";

        var (status, payload) = await PostAsync(url, request, apiKey, ct);

        // 503 (modelis laikinai perkrautas) – vieną kartą bandome dar kartą.
        if (status == 503)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            (status, payload) = await PostAsync(url, request, apiKey, ct);
        }

        if (status < 200 || status >= 300)
        {
            _logger.LogWarning("Gemini API returned {Status}: {Payload}", status, payload);
            throw MapError(status, payload, model);
        }

        var raw = ExtractText(payload);
        return SqlPrompt.ParseModelOutput(raw);
    }

    public async Task<string> CompleteJsonAsync(string systemPrompt, string userMessage, CancellationToken ct)
    {
        var apiKey = ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new UserFacingException(
                "Nenustatytas Gemini API raktas. Raktą gausite https://aistudio.google.com/apikey. " +
                "Įrašykite jį į „User Secrets“ arba nustatykite aplinkos kintamąjį GEMINI_API_KEY " +
                "(žr. README.md), tada paleiskite programą iš naujo.", 503);
        }

        var model = NormalizedModel;
        if (model.Length == 0)
            throw new UserFacingException("Nenurodytas Gemini modelis (nustatymas „Gemini:Model“).", 503);

        var gemma = model.StartsWith("gemma", StringComparison.OrdinalIgnoreCase);
        var contents = new List<GeminiContent>
        {
            GeminiContent.Of("user", gemma ? systemPrompt + "\n\n" + userMessage : userMessage)
        };

        var request = new GeminiRequest(
            gemma ? null : new GeminiContent(null, new List<GeminiPart> { new(systemPrompt) }),
            contents,
            new GeminiGenerationConfig(_options.MaxOutputTokens, gemma ? null : "application/json"));

        var url = $"{_options.ApiUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:generateContent";
        var (status, payload) = await PostAsync(url, request, apiKey, ct);

        if (status == 503)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            (status, payload) = await PostAsync(url, request, apiKey, ct);
        }

        if (status < 200 || status >= 300)
        {
            _logger.LogWarning("Gemini API returned {Status}: {Payload}", status, payload);
            throw MapError(status, payload, model);
        }

        return ExtractText(payload);
    }

    private async Task<(int Status, string Body)> PostAsync(
        string url, GeminiRequest body, string apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("x-goog-api-key", apiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(body, ApiJson), Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(request, ct);
            var payload = await response.Content.ReadAsStringAsync(ct);
            return ((int)response.StatusCode, payload);
        }
        catch (HttpRequestException ex)
        {
            throw new UserFacingException("Nepavyko prisijungti prie Gemini paslaugos: " + ex.Message, 502);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UserFacingException("Gemini paslauga neatsakė laiku. Pabandykite dar kartą.", 504);
        }
    }

    /// <summary>Gemini klaidą paverčia suprantamu pranešimu lietuvių kalba.</summary>
    private static UserFacingException MapError(int status, string payload, string model)
    {
        var detail = ExtractApiError(payload);

        switch (status)
        {
            case 400 when detail.Contains("API key", StringComparison.OrdinalIgnoreCase):
                return new UserFacingException(
                    "Gemini atmetė API raktą (neteisingas arba pasibaigęs). Sukurkite naują https://aistudio.google.com/apikey " +
                    "ir atnaujinkite nustatymą.", 503);

            case 400 when detail.Contains("location", StringComparison.OrdinalIgnoreCase)
                          || detail.Contains("not available", StringComparison.OrdinalIgnoreCase):
                return new UserFacingException(
                    "Gemini nemokamas planas jūsų vietovėje ar projekte nepasiekiamas. " + detail, 503);

            case 403:
                return new UserFacingException(
                    "Gemini atmetė prieigą (403): raktas neteisingas ar atšauktas arba nemokamas planas šiam projektui " +
                    "nepasiekiamas (tuomet reikia prijungti atsiskaitymo paskyrą Google AI Studio). " + detail, 503);

            case 404:
                return new UserFacingException(
                    $"Gemini modelis „{model}“ nerastas arba jums nepasiekiamas. Pakeiskite nustatymą „Gemini:Model“ " +
                    "(pvz., gemini-3.1-flash-lite); modelių sąrašas: https://ai.google.dev/gemini-api/docs/models", 502);

            case 429:
                return new UserFacingException(
                    "Viršytas Gemini nemokamo plano limitas (per minutę arba per dieną). Palaukite minutę ir bandykite " +
                    "dar kartą. Dienos limitas atsinaujina apie vidurnaktį pagal JAV Ramiojo vandenyno laiką " +
                    "(apie 10–11 val. Lietuvos laiku). Taupyti padeda nustatymas „Ai:SelfRepair“: false.", 429);

            case 503:
                return new UserFacingException(
                    "Gemini paslauga šiuo metu perkrauta. Pabandykite po kelių sekundžių.", 503);

            default:
                return new UserFacingException($"Gemini paslaugos klaida ({status}). {detail}".Trim(), 502);
        }
    }

    private static string ExtractText(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            if (root.TryGetProperty("promptFeedback", out var feedback)
                && feedback.ValueKind == JsonValueKind.Object
                && feedback.TryGetProperty("blockReason", out var block)
                && block.ValueKind == JsonValueKind.String)
            {
                throw new UserFacingException(
                    $"Gemini užblokavo šį klausimą ({block.GetString()}). Pabandykite performuluoti.", 422);
            }

            if (!root.TryGetProperty("candidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array
                || candidates.GetArrayLength() == 0)
            {
                throw new UserFacingException("Gemini negrąžino atsakymo. Pabandykite dar kartą.", 502);
            }

            var candidate = candidates[0];

            var finish = candidate.TryGetProperty("finishReason", out var f) && f.ValueKind == JsonValueKind.String
                ? f.GetString()
                : null;

            if (finish == "MAX_TOKENS")
            {
                throw new UserFacingException(
                    "Gemini atsakymas nutrauktas, nes pasiektas ilgio limitas. Padidinkite nustatymą „Gemini:MaxOutputTokens“.", 502);
            }

            var sb = new StringBuilder();
            if (candidate.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.Object
                && content.TryGetProperty("parts", out var parts)
                && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    var isThought = part.TryGetProperty("thought", out var t) && t.ValueKind == JsonValueKind.True;
                    if (!isThought && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        sb.Append(text.GetString());
                }
            }

            var result = sb.ToString();
            if (string.IsNullOrWhiteSpace(result))
            {
                var reason = string.IsNullOrEmpty(finish) ? "" : $" (priežastis: {finish})";
                throw new UserFacingException($"Gemini grąžino tuščią atsakymą{reason}. Pabandykite performuluoti klausimą.", 502);
            }

            return result;
        }
        catch (JsonException)
        {
            throw new UserFacingException("Gautas netinkamas Gemini paslaugos atsakymas.", 502);
        }
    }

    private static string ExtractApiError(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
            // ignoruojame – parodysime tik būsenos kodą
        }

        return "";
    }

    // ---- Gemini API (generateContent) užklausos forma; JSON vardai – camelCase ----

    internal sealed record GeminiRequest(
        GeminiContent? SystemInstruction, List<GeminiContent> Contents, GeminiGenerationConfig GenerationConfig);

    internal sealed record GeminiContent(string? Role, List<GeminiPart> Parts)
    {
        public static GeminiContent Of(string role, string text) => new(role, new List<GeminiPart> { new(text) });
    }

    internal sealed record GeminiPart(string Text);

    internal sealed record GeminiGenerationConfig(int MaxOutputTokens, string? ResponseMimeType);
}
