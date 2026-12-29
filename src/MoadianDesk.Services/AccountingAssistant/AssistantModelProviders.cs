using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MoadianDesk.Services.AccountingAssistant;

public enum AssistantModelMode
{
    Online,
    Offline
}

public sealed record AssistantModelSettings(
    AssistantModelMode Mode = AssistantModelMode.Online,
    string LocalEndpoint = "http://127.0.0.1:1234/v1/chat/completions",
    string LocalModel = "local-model");

public interface IAssistantModelProvider
{
    string DisplayName { get; }
    Task<string> CompleteAsync(
        IReadOnlyList<(string Role, string Content)> messages,
        CancellationToken cancellationToken = default);
}

/// <summary>Per-Windows-user model selection. No API secrets are stored here.</summary>
public static class AssistantModelSettingsStore
{
    private static readonly object Sync = new();
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MoadianDesk", "assistant-model.json");

    public static AssistantModelSettings Read()
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(SettingsPath)) return new AssistantModelSettings();
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AssistantModelSettings>(json)
                    ?? new AssistantModelSettings();
            }
            catch
            {
                return new AssistantModelSettings();
            }
        }
    }

    public static void Save(AssistantModelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Uri.TryCreate(settings.LocalEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || !endpoint.IsLoopback ||
            string.IsNullOrWhiteSpace(settings.LocalModel))
            throw new ArgumentException("نشانی سرویس محلی یا شناسه مدل معتبر نیست.", nameof(settings));

        lock (Sync)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings));
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
    }
}

public sealed class AssistantModelProviderFactory
{
    private readonly HttpClient? _httpClient;

    public AssistantModelProviderFactory(HttpClient? httpClient = null) => _httpClient = httpClient;

    public IAssistantModelProvider CreateSelected(string? onlineApiKey)
    {
        var settings = AssistantModelSettingsStore.Read();
        return settings.Mode switch
        {
            AssistantModelMode.Offline => new LocalOpenAiCompatibleProvider(settings, _httpClient),
            _ => new KiloGatewayModelProvider(onlineApiKey, _httpClient)
        };
    }
}

public sealed class KiloGatewayModelProvider : IAssistantModelProvider, IAssistantToolCallingModelProvider
{
    private readonly KiloGatewayChatClient _client;
    private readonly AssistantToolCallingChatClient _toolClient;
    private readonly string? _apiKey;

    public KiloGatewayModelProvider(string? apiKey, HttpClient? httpClient = null)
    {
        _apiKey = apiKey;
        _client = new KiloGatewayChatClient(httpClient);
        _toolClient = new AssistantToolCallingChatClient(
            new Uri("https://ai-gateway.kilo.ai/api/v1/chat/completions"),
            KiloGatewayChatClient.ModelId, apiKey, httpClient);
    }

    public string DisplayName => "Nemotron · Kilo Gateway";

    public Task<string> CompleteAsync(
        IReadOnlyList<(string Role, string Content)> messages,
        CancellationToken cancellationToken = default)
    {
        var key = _apiKey;
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("کلید اتصال مدل آنلاین تنظیم نشده است.");
        return _client.CompleteAsync(key, messages, 2200, cancellationToken);
    }

    public Task<AssistantModelTurn> CompleteWithToolsAsync(
        IReadOnlyList<AssistantChatMessage> messages,
        IReadOnlyList<AssistantModelToolDefinition> tools,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("کلید اتصال مدل آنلاین تنظیم نشده است.");
        return _toolClient.CompleteAsync(messages, tools, cancellationToken);
    }
}

/// <summary>
/// OpenAI-compatible local endpoint (for example LM Studio or Ollama's OpenAI API).
/// The endpoint is loopback-only by default; no request is sent to a cloud service.
/// </summary>
public sealed class LocalOpenAiCompatibleProvider : IAssistantModelProvider, IAssistantToolCallingModelProvider
{
    private readonly AssistantModelSettings _settings;
    private readonly HttpClient _httpClient;

    public LocalOpenAiCompatibleProvider(AssistantModelSettings settings, HttpClient? httpClient = null)
    {
        _settings = settings;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
    }

    public string DisplayName => $"مدل محلی · {_settings.LocalModel}";

    public Task<AssistantModelTurn> CompleteWithToolsAsync(
        IReadOnlyList<AssistantChatMessage> messages,
        IReadOnlyList<AssistantModelToolDefinition> tools,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(_settings.LocalEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || !endpoint.IsLoopback)
            throw new InvalidOperationException("نشانی مدل محلی باید یک آدرس loopback روی همین رایانه باشد.");
        var client = new AssistantToolCallingChatClient(endpoint, _settings.LocalModel, null, _httpClient);
        return client.CompleteAsync(messages, tools, cancellationToken);
    }

    public async Task<string> CompleteAsync(
        IReadOnlyList<(string Role, string Content)> messages,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(_settings.LocalEndpoint, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("http" or "https") || !endpoint.IsLoopback)
            throw new InvalidOperationException("نشانی مدل محلی باید یک آدرس loopback روی همین رایانه باشد.");

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = _settings.LocalModel,
            messages = messages.Select(x => new { role = x.Role, content = x.Content }),
            temperature = 0.7,
            max_tokens = 2200,
            stream = false
        }), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"مدل محلی پاسخ موفق نداد (HTTP {(int)response.StatusCode}).");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var message) &&
            message.TryGetProperty("content", out var content))
        {
            var answer = content.ValueKind == JsonValueKind.String ? content.GetString() : null;
            if (!string.IsNullOrWhiteSpace(answer)) return answer.Trim();
        }

        if (root.TryGetProperty("response", out var responseText) &&
            responseText.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(responseText.GetString()))
            return responseText.GetString()!.Trim();

        throw new InvalidOperationException("پاسخ مدل محلی شامل متن قابل‌نمایش نبود.");
    }
}

public sealed class AssistantReadOnlyToolPolicy
{
    private static readonly HashSet<string> AllowedPrefixes =
        ["read_", "search_", "list_", "get_", "report_", "compare_"];

    public bool IsAllowed(string toolName) =>
        !string.IsNullOrWhiteSpace(toolName) &&
        AllowedPrefixes.Any(prefix => toolName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && toolName.Length > prefix.Length) &&
        !toolName.Contains("delete", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("update", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("create", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("write", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("save", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("void", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("allocate", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("sql", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("command", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("shell", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("script", StringComparison.OrdinalIgnoreCase) &&
        !toolName.Contains("raw", StringComparison.OrdinalIgnoreCase);
}
