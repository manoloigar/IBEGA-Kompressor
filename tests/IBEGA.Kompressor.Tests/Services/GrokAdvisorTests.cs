using IBEGA.Kompressor.Core.Models;
using IBEGA.Kompressor.Core.Services;
using IBEGA.Kompressor.Core.Services.Interfaces;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class GrokAdvisorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "IBEGA_Grok_" + Guid.NewGuid().ToString("N"));

    public GrokAdvisorTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public async Task RecommendProfile_Success_AppliesPowerFromTypesAndSizesOnly()
    {
        var folder = Path.Combine(_dir, "secret-folder");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "secret-name.bmp");
        var content = "TOPSECRET-PIXELS"u8.ToArray();
        await File.WriteAllBytesAsync(path, content);

        var stats = GrokFileTypeDigest.Collect([folder]);
        var client = new FakeChatClient
        {
            Reply = """{"power":"Maximum","reason":"Hay un BMP grande."}"""
        };
        var keys = new MemoryKeyStore { Key = "xai-test-key" };
        var advisor = new GrokAdvisor(client, keys);

        var advice = await advisor.RecommendProfileAsync(
            stats,
            CompressionPower.Balanced,
            modelId: " grok-4.5 ",
            enabled: true);

        Assert.Equal(GrokAdviceStatus.Applied, advice.Status);
        Assert.True(advice.Applied);
        Assert.Equal(CompressionPower.Maximum, advice.Power);
        Assert.Equal("Hay un BMP grande.", advice.Reason);
        Assert.Equal(1, client.Calls);
        Assert.NotNull(client.Last);
        Assert.Equal("grok-4.5", client.Last!.Model);
        Assert.Equal("xai-test-key", client.Last.ApiKey);

        var user = client.Last.Messages.Single(message => message.Role == "user").Content;
        Assert.Contains(".bmp", user);
        Assert.Contains(content.Length.ToString(), user);
        Assert.DoesNotContain("secret-name", user);
        Assert.DoesNotContain("secret-folder", user);
        Assert.DoesNotContain("TOPSECRET", user);
        Assert.DoesNotContain("xai-test-key", user);
        Assert.All(client.Last.Messages, message => Assert.DoesNotContain("xai-test-key", message.Content));
    }

    [Fact]
    public async Task RecommendProfile_FencedJson_IsAccepted()
    {
        var client = new FakeChatClient
        {
            Reply = """
                ```json
                {"power":"Fast","reason":"JPEG ya comprimido."}
                ```
                """
        };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore { Key = "xai-test-key" });
        var advice = await advisor.RecommendProfileAsync(
            [new GrokFileTypeStat(".jpg", 2, 1000)],
            CompressionPower.Maximum,
            modelId: "not a model",
            enabled: true);

        Assert.Equal(CompressionPower.Fast, advice.Power);
        Assert.Equal("JPEG ya comprimido.", advice.Reason);
        Assert.Equal(GrokModelIds.Default, client.Last!.Model);
    }

    [Fact]
    public async Task RecommendProfile_NoKey_DoesNotCallAndKeepsLocalPower()
    {
        var client = new FakeChatClient
        {
            Reply = """{"power":"Maximum","reason":"no debería usarse"}"""
        };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore());

        var advice = await advisor.RecommendProfileAsync(
            [new GrokFileTypeStat(".pdf", 1, 20)],
            CompressionPower.Balanced,
            modelId: GrokModelIds.Default,
            enabled: true);

        Assert.False(advisor.IsConfigured);
        Assert.Equal(GrokAdviceStatus.Unavailable, advice.Status);
        Assert.False(advice.Applied);
        Assert.Equal(CompressionPower.Balanced, advice.Power);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task RecommendProfile_Disabled_DoesNotCallEvenWithKey()
    {
        var client = new FakeChatClient { Reply = """{"power":"Fast","reason":"no"}""" };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore { Key = "xai-test-key" });

        var advice = await advisor.RecommendProfileAsync(
            [new GrokFileTypeStat(".pdf", 1, 20)],
            CompressionPower.Maximum,
            GrokModelIds.Default,
            enabled: false);

        Assert.Equal(GrokAdviceStatus.Unavailable, advice.Status);
        Assert.Equal(CompressionPower.Maximum, advice.Power);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task RecommendProfile_HttpError_FallsBackToLocalPower()
    {
        var client = new FakeChatClient
        {
            Error = new GrokChatException("Grok respondió HTTP 503.")
        };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore { Key = "xai-test-key" });

        var advice = await advisor.RecommendProfileAsync(
            [new GrokFileTypeStat(".png", 4, 8000)],
            CompressionPower.Fast,
            GrokModelIds.Default,
            enabled: true);

        Assert.Equal(GrokAdviceStatus.Fallback, advice.Status);
        Assert.False(advice.Applied);
        Assert.Equal(CompressionPower.Fast, advice.Power);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task RecommendProfile_BadResponse_FallsBackToLocalPower()
    {
        var client = new FakeChatClient { Reply = "claro, usa la máxima" };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore { Key = "xai-test-key" });

        var advice = await advisor.RecommendProfileAsync(
            [new GrokFileTypeStat(".tiff", 1, 50)],
            CompressionPower.Balanced,
            GrokModelIds.Default,
            enabled: true);

        Assert.Equal(GrokAdviceStatus.Fallback, advice.Status);
        Assert.Equal(CompressionPower.Balanced, advice.Power);
        Assert.Null(advice.Reason);
    }

    [Fact]
    public async Task SummarizeSavings_BadResponse_FallsBackWithoutReplacingNumbers()
    {
        var client = new FakeChatClient { Reply = "{}" };
        var advisor = new GrokAdvisor(client, new MemoryKeyStore { Key = "xai-test-key" });

        var advice = await advisor.SummarizeSavingsAsync(
            new GrokSavingsFacts
            {
                Power = CompressionPower.Balanced,
                OriginalBytes = 1000,
                CompressedBytes = 400,
                FileTypes = [new GrokFileTypeStat(".pdf", 1, 1000)]
            },
            GrokModelIds.Default,
            enabled: true);

        Assert.Equal(GrokAdviceStatus.Fallback, advice.Status);
        Assert.False(advice.Applied);
        var user = client.Last!.Messages.Single(message => message.Role == "user").Content;
        Assert.Contains("1000", user);
        Assert.Contains("400", user);
        Assert.DoesNotContain("xai-test-key", user);
    }

    private sealed class MemoryKeyStore : IGrokApiKeyStore
    {
        public string? Key { get; set; }

        public string EnvironmentVariableName => "XAI_API_KEY";

        public string? GetApiKey() => Key;

        public bool HasApiKey => !string.IsNullOrWhiteSpace(Key);

        public bool HasEnvironmentKey => false;

        public bool HasStoredKey => false;

        public void SaveApiKey(string apiKey) => Key = apiKey;

        public void ClearStoredApiKey() => Key = null;
    }

    private sealed class FakeChatClient : IGrokChatClient
    {
        public int Calls { get; private set; }

        public GrokChatRequest? Last { get; private set; }

        public string? Reply { get; init; }

        public Exception? Error { get; init; }

        public Task<string> CompleteAsync(GrokChatRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            Last = request;
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult(Reply ?? string.Empty);
        }
    }
}
