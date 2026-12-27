using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace LtSqlStudio.Services;

/// <summary>Anthropic (Claude) nustatymai – skiltis „Anthropic“ faile appsettings.json.</summary>
public sealed class ClaudeOptions
{
    /// <summary>Anthropic API raktas. Jei tuščias, naudojamas aplinkos kintamasis ANTHROPIC_API_KEY.</summary>
    public string? ApiKey { get; set; }

    public string Model { get; set; } = "claude-sonnet-5-5";

    public string ApiUrl { get; set; } = "https://api.anthropic.com/v1/messages";

    public int MaxTokens { get; set; } = 1024;
}

/// <summary>
/// Paverčia klausimą lietuvių kalba į MySQL / MariaDB SELECT užklausą naudodamas Claude (Anthropic Messages API).
/// Naudojamas, kai nustatyme „Ai:Provider“ nurodyta „Claude“.
/// </summary>
public sealed class ClaudeSqlTranslator : ISqlTranslator
{
    private static readonly JsonSerializerOptions ApiJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly HttpClient _http;
    private readonly ClaudeOptions _options;
    private readonly ILogger<ClaudeSqlTranslator> _logger;

    public ClaudeSqlTranslator(HttpClient http, IOptions<ClaudeOptions> options, ILogger<ClaudeSqlTranslator> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    public string Provider => "Claude";

    public string Model => _options.Model;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ResolveApiKey());

    private string? ResolveApiKey() =>
        string.IsNullOrWhiteSpace(_options.ApiKey)
            ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
            : _options.ApiKey;

    public async Task<TranslationResult> TranslateAsync(
        string question, string schemaText, RepairRequest? repair, bool allowChanges, CancellationToken ct)
    {
        var apiKey = ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new UserFacingException(
                "Nenustatytas Anthropic API raktas. Nustatykite aplinkos kintamąjį ANTHROPIC_API_KEY " +
                "arba nustatymą „Anthropic:ApiKey“ ir paleiskite programą iš naujo.", 503);
        }

        var messages = new List<ApiMessage> { new("user", SqlPrompt.BuildUserMessage(question, schemaText)) };
        if (repair is not null)
        {
            messages.Add(new ApiMessage("assistant", repair.PreviousRawResponse));
            messages.Add(new ApiMessage("user", SqlPrompt.BuildRepairMessage(repair)));
        }

        var request = new ApiRequest(_options.Model, _options.MaxTokens, SqlPrompt.SystemPromptFor(allowChanges), messages);
        var (status, payload) = await PostAsync(request, apiKey, ct);

        if (status < 200 || status >= 300)
        {
            _logger.LogWarning("Anthropic API returned {Status}: {Payload}", status, payload);
            throw new UserFacingException(
                $"DI paslaugos klaida ({status}). {ExtractApiError(payload)}".Trim(), 502);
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
                "Nenustatytas Anthropic API raktas. Nustatykite aplinkos kintamąjį ANTHROPIC_API_KEY " +
                "arba nustatymą „Anthropic:ApiKey“ ir paleiskite programą iš naujo.", 503);
        }

        var request = new ApiRequest(
            _options.Model, _options.MaxTokens, systemPrompt, new List<ApiMessage> { new("user", userMessage) });
        var (status, payload) = await PostAsync(request, apiKey, ct);

        if (status < 200 || status >= 300)
        {
            _logger.LogWarning("Anthropic API returned {Status}: {Payload}", status, payload);
            throw new UserFacingException(
                $"DI paslaugos klaida ({status}). {ExtractApiError(payload)}".Trim(), 502);
        }

        return ExtractText(payload);
    }

    private async Task<(int Status, string Body)> PostAsync(ApiRequest body, string apiKey, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.ApiUrl);
        request.Headers.Add("x-api-key", apiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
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
            throw new UserFacingException("Nepavyko prisijungti prie DI paslaugos: " + ex.Message, 502);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UserFacingException("DI paslauga neatsakė laiku. Pabandykite dar kartą.", 504);
        }
    }

    private static string ExtractText(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            if (root.TryGetProperty("stop_reason", out var stop)
                && stop.ValueKind == JsonValueKind.String
                && stop.GetString() == "refusal")
            {
                throw new UserFacingException("DI atsisakė atsakyti į šį klausimą. Pabandykite performuluoti.", 422);
            }

            var sb = new StringBuilder();
            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var type)
                        && type.GetString() == "text"
                        && block.TryGetProperty("text", out var text))
                    {
                        sb.Append(text.GetString());
                    }
                }
            }

            var result = sb.ToString();
            if (string.IsNullOrWhiteSpace(result))
                throw new UserFacingException("DI grąžino tuščią atsakymą. Pabandykite dar kartą.", 502);
            return result;
        }
        catch (JsonException)
        {
            throw new UserFacingException("Gautas netinkamas DI paslaugos atsakymas.", 502);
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

    // ---- Anthropic Messages API užklausos forma ----

    internal sealed record ApiMessage(string Role, string Content);

    internal sealed record ApiRequest(string Model, int MaxTokens, string System, List<ApiMessage> Messages);
}
