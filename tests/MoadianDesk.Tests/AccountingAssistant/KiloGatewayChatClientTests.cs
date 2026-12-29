using System.Net;
using System.Text;
using System.Text.Json;
using MoadianDesk.Services.AccountingAssistant;
using Xunit;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class KiloGatewayChatClientTests
{
    [Fact]
    public async Task CompleteAsync_SendsOpenAiCompatibleRequestAndReturnsAssistantText()
    {
        var handler = new StubHandler(async (request, cancellationToken) =>
        {
            Assert.Equal("https://ai-gateway.kilo.ai/api/v1/chat/completions", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(KiloGatewayChatClient.ModelId, body.RootElement.GetProperty("model").GetString());
            Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("user", body.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"role":"assistant","content":"پاسخ آزمایشی"}}]}""",
                    Encoding.UTF8, "application/json")
            };
        });

        var client = new KiloGatewayChatClient(new HttpClient(handler));
        var answer = await client.CompleteAsync("test-token", [("user", "سلام")]);

        Assert.Equal("پاسخ آزمایشی", answer);
    }

    [Fact]
    public async Task CompleteAsync_ReadsArrayContentFromMultimodalCompatibleResponse()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":[{"type":"text","text":"پاسخ "},{"type":"text","text":"مدل"}]}}]}""",
                Encoding.UTF8, "application/json")
        }));
        var client = new KiloGatewayChatClient(new HttpClient(handler));

        var answer = await client.CompleteAsync("test-token", [("user", "سلام")]);

        Assert.Equal($"پاسخ {Environment.NewLine}مدل", answer);
    }

    [Fact]
    public async Task CompleteAsync_ReportsUsefulDiagnosticWhenContentIsMissing()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"finish_reason":"length","message":{"content":null,"reasoning_content":"internal reasoning"}}]}""",
                Encoding.UTF8, "application/json")
        }));
        var client = new KiloGatewayChatClient(new HttpClient(handler));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CompleteAsync("test-token", [("user", "سلام")]));

        Assert.Contains("finish_reason: length", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("internal reasoning", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_DoesNotIncludeTokenInErrorMessage()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("invalid credentials")
        }));
        var client = new KiloGatewayChatClient(new HttpClient(handler));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.CompleteAsync("secret-token", [("user", "سلام")]));

        Assert.DoesNotContain("secret-token", error.Message, StringComparison.Ordinal);
        Assert.Contains("401", error.Message, StringComparison.Ordinal);
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
