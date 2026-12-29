using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MoadianDesk.Services.AccountingAssistant;

public sealed record AssistantChatMessage(
    string Role,
    string? Content,
    string? ToolCallId = null,
    IReadOnlyList<AssistantModelToolCall>? ToolCalls = null);

public sealed record AssistantModelToolCall(string Id, string Name, string ArgumentsJson);

public sealed record AssistantModelTurn(string? Content, IReadOnlyList<AssistantModelToolCall> ToolCalls);

public sealed record AssistantModelToolDefinition(string Name, string Description, JsonElement Parameters);

public interface IAssistantToolCallingModelProvider
{
    Task<AssistantModelTurn> CompleteWithToolsAsync(
        IReadOnlyList<AssistantChatMessage> messages,
        IReadOnlyList<AssistantModelToolDefinition> tools,
        CancellationToken cancellationToken = default);
}

/// <summary>OpenAI-compatible tool-call transport shared by online and local model modes.</summary>
public sealed class AssistantToolCallingChatClient
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _model;
    private readonly string? _apiKey;

    public AssistantToolCallingChatClient(Uri endpoint, string model, string? apiKey, HttpClient? httpClient = null)
    {
        _endpoint = endpoint;
        _model = model;
        _apiKey = apiKey;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    }

    public async Task<AssistantModelTurn> CompleteAsync(
        IReadOnlyList<AssistantChatMessage> messages,
        IReadOnlyList<AssistantModelToolDefinition> tools,
        CancellationToken cancellationToken)
    {
        if (messages.Count == 0) throw new ArgumentException("Messages are required.", nameof(messages));
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        if (!string.IsNullOrWhiteSpace(_apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var payloadMessages = messages.Select(message =>
        {
            var item = new Dictionary<string, object?> { ["role"] = message.Role };
            if (message.Content is not null) item["content"] = message.Content;
            if (message.ToolCallId is not null) item["tool_call_id"] = message.ToolCallId;
            if (message.ToolCalls is { Count: > 0 })
                item["tool_calls"] = message.ToolCalls.Select(call => new
                {
                    id = call.Id,
                    type = "function",
                    function = new { name = call.Name, arguments = call.ArgumentsJson }
                }).ToArray();
            return item;
        }).ToArray();

        var payload = new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["messages"] = payloadMessages,
            ["temperature"] = 0.1,
            ["max_tokens"] = 2200,
            ["stream"] = false
        };
        if (tools.Count > 0)
        {
            payload["tools"] = tools.Select(tool => new
            {
                type = "function",
                function = new { name = tool.Name, description = tool.Description, parameters = tool.Parameters }
            }).ToArray();
            payload["tool_choice"] = "auto";
        }

        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var safeBody = body.Length > 400 ? body[..400] : body;
            throw new HttpRequestException($"Model request failed (HTTP {(int)response.StatusCode}). {safeBody}");
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new InvalidOperationException("Model response did not contain choices.");

        var messageElement = choices[0].GetProperty("message");
        string? content = null;
        if (messageElement.TryGetProperty("content", out var contentElement) &&
            contentElement.ValueKind == JsonValueKind.String)
            content = contentElement.GetString();

        var calls = new List<AssistantModelToolCall>();
        if (messageElement.TryGetProperty("tool_calls", out var callElements) &&
            callElements.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in callElements.EnumerateArray())
            {
                if (!call.TryGetProperty("id", out var id) ||
                    !call.TryGetProperty("function", out var function) ||
                    !function.TryGetProperty("name", out var name) ||
                    !function.TryGetProperty("arguments", out var args))
                    continue;
                calls.Add(new AssistantModelToolCall(
                    id.GetString() ?? Guid.NewGuid().ToString("N"),
                    name.GetString() ?? string.Empty,
                    args.ValueKind == JsonValueKind.String ? args.GetString() ?? "{}" : args.GetRawText()));
            }
        }
        return new AssistantModelTurn(content, calls);
    }
}

/// <summary>
/// Executes only registered tools, returns bounded tool results to the selected model,
/// and caps the loop to prevent runaway calls. The model never receives a DB connection.
/// </summary>
public sealed class AssistantToolCallingOrchestrator(AssistantReadOnlyToolRegistry registry)
{
    private static readonly JsonElement EmptySchema = JsonDocument.Parse(
        """{"type":"object","properties":{"query":{"type":"string","description":"عبارت جست‌وجو"},"limit":{"type":"integer","minimum":1,"maximum":50}},"additionalProperties":false}""").RootElement.Clone();

    public IReadOnlyList<AssistantModelToolDefinition> GetToolDefinitions() =>
        registry.Descriptors.Select(descriptor =>
            new AssistantModelToolDefinition(descriptor.Name, descriptor.Description, EmptySchema)).ToArray();

    public async Task<string> RunAsync(
        IAssistantToolCallingModelProvider provider,
        IReadOnlyList<AssistantChatMessage> initialMessages,
        CancellationToken cancellationToken = default)
    {
        var messages = initialMessages.ToList();
        var tools = GetToolDefinitions();
        for (var round = 0; round < 5; round++)
        {
            var turn = await provider.CompleteWithToolsAsync(messages, tools, cancellationToken);
            if (turn.ToolCalls.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(turn.Content)) return turn.Content.Trim();
                throw new InvalidOperationException("مدل نه پاسخ متنی داد و نه ابزار معتبری درخواست کرد.");
            }

            var requestedCalls = turn.ToolCalls.Take(8).ToArray();
            messages.Add(new AssistantChatMessage("assistant", turn.Content, ToolCalls: requestedCalls));
            foreach (var call in requestedCalls)
            {
                string result;
                try
                {
                    using var args = JsonDocument.Parse(call.ArgumentsJson);
                    result = await registry.ExecuteAsync(call.Name, args.RootElement, cancellationToken);
                    if (result.Length > 12000) result = result[..12000];
                }
                catch (UnauthorizedAccessException ex)
                {
                    result = JsonSerializer.Serialize(new { error = ex.Message });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result = JsonSerializer.Serialize(new
                    {
                        error = "ابزار نتوانست این درخواست خواندنی را کامل کند. ورودی یا دسترسی را بررسی کن."
                    });
                }
                messages.Add(new AssistantChatMessage("tool", result, ToolCallId: call.Id));
            }
        }
        throw new InvalidOperationException("تعداد مراحل فراخوانی ابزارها از حد مجاز بیشتر شد. پرسش را محدودتر کن.");
    }
}
