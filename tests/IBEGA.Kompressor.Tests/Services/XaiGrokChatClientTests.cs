using System.Net;
using System.Text;
using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Infrastructure.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class XaiGrokChatClientTests
{
    [Fact]
    public async Task CompleteAsync_PostsChatCompletionsAndReturnsAssistantText()
    {
        const string secret = "xai-live-test-key";
        var handler = new StubHandler
        {
            ResponseBody = """{"choices":[{"message":{"role":"assistant","content":"{\"power\":\"Fast\",\"reason\":\"ok\"}"}}]}"""
        };
        using var client = new XaiGrokChatClient(handler);

        var content = await client.CompleteAsync(Request(secret), CancellationToken.None);

        Assert.Contains("\"power\":\"Fast\"", content);
        Assert.Equal(new Uri(GrokAdvisor.ChatCompletionsEndpoint), handler.Uri);
        Assert.Equal("Bearer " + secret, handler.Authorization);
        Assert.NotNull(handler.Body);
        Assert.Contains("\"model\":\"grok-4.7\"", handler.Body);
        Assert.Contains("\"stream\":false", handler.Body);
        Assert.Contains("tipos", handler.Body);
        Assert.DoesNotContain(secret, handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_HttpError_ThrowsWithoutTheKeyOrBody()
    {
        const string secret = "xai-http-error-key";
        var handler = new StubHandler
        {
            Status = HttpStatusCode.Unauthorized,
            ResponseBody = "{\"error\":\"rejected " + secret + "\"}"
        };
        using var client = new XaiGrokChatClient(handler);

        var error = await Assert.ThrowsAsync<GrokChatException>(() => client.CompleteAsync(Request(secret), CancellationToken.None));

        Assert.Equal("Grok respondió HTTP 401.", error.Message);
        Assert.DoesNotContain(secret, error.Message);
        Assert.DoesNotContain(secret, error.ToString());
    }

    [Fact]
    public async Task CompleteAsync_InvalidJson_ThrowsWithoutTheKey()
    {
        const string secret = "xai-bad-json-key";
        var handler = new StubHandler { ResponseBody = "esto no es json " + secret };
        using var client = new XaiGrokChatClient(handler);

        var error = await Assert.ThrowsAsync<GrokChatException>(() => client.CompleteAsync(Request(secret), CancellationToken.None));

        Assert.Equal("La respuesta de Grok no es JSON válido.", error.Message);
        Assert.DoesNotContain(secret, error.Message);
        Assert.DoesNotContain(secret, error.ToString());
    }

    [Fact]
    public async Task CompleteAsync_Timeout_ThrowsWithoutTheKey()
    {
        const string secret = "xai-timeout-key";
        var handler = new StubHandler { Delay = Timeout.InfiniteTimeSpan };
        using var client = new XaiGrokChatClient(handler);
        var request = Request(secret);
        request = new GrokChatRequest
        {
            Model = request.Model,
            ApiKey = request.ApiKey,
            Messages = request.Messages,
            Timeout = TimeSpan.FromMilliseconds(200)
        };

        var error = await Assert.ThrowsAsync<GrokChatException>(() => client.CompleteAsync(request, CancellationToken.None));

        Assert.Equal("La llamada a Grok agotó el tiempo de espera.", error.Message);
        Assert.DoesNotContain(secret, error.ToString());
    }

    private static GrokChatRequest Request(string secret) => new()
    {
        Model = GrokModelIds.Default,
        ApiKey = secret,
        Messages = [new GrokChatMessage("user", "tipos y tamaños")]
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }

        public string? Authorization { get; private set; }

        public string? Body { get; private set; }

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string ResponseBody { get; init; } = "{}";

        public TimeSpan Delay { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            if (request.Content is not null)
            {
                Body = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            if (Delay != TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
