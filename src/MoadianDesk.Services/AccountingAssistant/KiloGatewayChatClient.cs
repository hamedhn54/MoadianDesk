using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MoadianDesk.Services.AccountingAssistant;

/// <summary>
/// Minimal OpenAI-compatible client for Kilo Gateway. It only returns model text;
/// it has no database access and cannot execute application operations.
/// </summary>
public sealed class KiloGatewayChatClient
{
    public const string ModelId = "nvidia/nemotron-3.5-super-vl:free";
    private static readonly Uri CompletionEndpoint = new("https://ai-gateway.kilo.ai/api/v1/chat/completions");
    private readonly HttpClient _httpClient;

    public KiloGatewayChatClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    public async Task<string> CompleteAsync(
        string apiKey,
        IReadOnlyList<(string Role, string Content)> messages,
        int maxTokens = 1800,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("کلید اتصال وارد نشده است.", nameof(apiKey));
        if (messages.Count == 0)
            throw new ArgumentException("پیام ورودی خالی است.", nameof(messages));

        using var request = new HttpRequestMessage(HttpMethod.Post, CompletionEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = ModelId,
            messages = messages.Select(x => new { role = x.Role, content = x.Content }),
            max_tokens = maxTokens,
            temperature = 0.1,
            stream = false
        }), Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Never include request headers or the API key in surfaced errors.
            var safeBody = body.Length > 500 ? body[..500] : body;
            throw new HttpRequestException($"درخواست به سرویس هوش مصنوعی ناموفق بود (HTTP {(int)response.StatusCode}). {safeBody}");
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (TryGetProperty(root, "choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var choice = choices[0];
            if (TryGetProperty(choice, "message", out var message) &&
                message.ValueKind == JsonValueKind.Object)
            {
                if (TryReadText(message, "content", out var messageText))
                    return messageText;

                // Some reasoning models/providers put the user-facing text in a
                // separate field. Only use explicit text fields, never raw JSON.
                if (TryReadText(message, "text", out messageText) ||
                    TryReadText(message, "output_text", out messageText))
                    return messageText;

                var finishReason = TryGetProperty(choice, "finish_reason", out var finish)
                    ? finish.ToString()
                    : "نامشخص";
                var messageFields = string.Join(", ", message.EnumerateObject().Select(x => x.Name));
                throw new InvalidOperationException(
                    $"سرویس پاسخ داد، اما متن قابل‌نمایش در پیام نبود (finish_reason: {finishReason}; fields: {messageFields}).");
            }

            if (TryReadText(choice, "text", out var choiceText))
                return choiceText;
        }

        if (TryReadText(root, "output_text", out var outputText))
            return outputText;

        var rootFields = root.ValueKind == JsonValueKind.Object
            ? string.Join(", ", root.EnumerateObject().Select(x => x.Name))
            : root.ValueKind.ToString();
        throw new InvalidOperationException(
            $"پاسخ سرویس دریافت شد، اما ساختار متنی شناخته‌شده‌ای نداشت (fields: {rootFields}).");
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static bool TryReadText(JsonElement parent, string propertyName, out string text)
    {
        text = string.Empty;
        if (!TryGetProperty(parent, propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
            return false;

        if (value.ValueKind == JsonValueKind.String)
        {
            text = value.GetString()?.Trim() ?? string.Empty;
            return text.Length > 0;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var parts = value.EnumerateArray()
                .Select(item =>
                {
                    if (item.ValueKind == JsonValueKind.String) return item.GetString();
                    return TryGetProperty(item, "text", out var textNode) && textNode.ValueKind == JsonValueKind.String
                        ? textNode.GetString()
                        : null;
                })
                .Where(part => !string.IsNullOrWhiteSpace(part));
            text = string.Join(Environment.NewLine, parts).Trim();
            return text.Length > 0;
        }

        if (value.ValueKind == JsonValueKind.Object &&
            TryGetProperty(value, "text", out var nestedText) &&
            nestedText.ValueKind == JsonValueKind.String)
        {
            text = nestedText.GetString()?.Trim() ?? string.Empty;
            return text.Length > 0;
        }

        return false;
    }

    public Task<string> TestConnectionAsync(string apiKey, CancellationToken cancellationToken = default) =>
        CompleteAsync(apiKey,
        [
            ("system", "به فارسی پاسخ بده. فقط عبارت «اتصال برقرار است» را بنویس و هیچ متن دیگری اضافه نکن."),
            ("user", "آماده‌ای؟")
        ], 1400, cancellationToken);

    /// <summary>
    /// Rewrites a question into a concise, parser-friendly Persian accounting query.
    /// The model is explicitly forbidden from answering with financial figures.
    /// </summary>
    public async Task<string> NormalizeQuestionAsync(
        string apiKey,
        string question,
        string? activePersonName = null,
        CancellationToken cancellationToken = default)
    {
        var context = string.IsNullOrWhiteSpace(activePersonName)
            ? "هیچ شخص یا شرکتی از پیام قبلی انتخاب نشده است."
            : $"شخص/شرکت فعال در همین گفت‌وگو: «{activePersonName}». فقط اگر کاربر به ضمیرهایی مانند «این شرکت» یا «مانده‌اش» اشاره کرد از این زمینه استفاده کن.";
        var result = await CompleteAsync(apiKey,
        [
            ("system", """
                تو مفسر زبان فارسی برای یک نرم‌افزار حسابداری هستی، نه محاسبه‌گر و نه منبع اطلاعات مالی.
                فقط متن پرسش کاربر را به یک پرسش فارسی روشن و کوتاه تبدیل کن تا برنامه آن را با قواعد قطعی خودش پردازش کند.
                نام اشخاص، اعداد، تاریخ‌ها و شروط کاربر را تغییر نده و چیزی از خودت اضافه نکن.
                اگر نوع مبلغ، وضعیت صورتحساب یا جهت خرید/فروش مبهم است، ابهام را حفظ کن و حدس نزن.
                هرگز عدد مالی، مانده، تعداد، وضعیت یا واقعیت قانونی تولید نکن.
                فقط متن بازنویسی‌شده را خروجی بده؛ بدون مقدمه، نقل‌قول یا توضیح.
                اگر بازنویسی مطمئن نیست، عین پرسش کاربر را برگردان.
                """),
            ("user", $"{context}\nپرسش کاربر: {question}")
        ], 1800, cancellationToken);

        var normalized = result.Trim().Trim('"', '«', '»');
        if (normalized.Length == 0 || normalized.Length > 1200)
            return question;
        return normalized;
    }
}
