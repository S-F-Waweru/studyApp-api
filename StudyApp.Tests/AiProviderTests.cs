using System.Net;
using System.Text;
using StudyApp.Application.Ai;
using StudyApp.Application.Chat;
using StudyApp.Application.Common;
using StudyApp.Application.Embeddings;
using StudyApp.Application.Indexing;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;
using StudyApp.Infrastructure.Ai;
using Xunit;

namespace StudyApp.Tests;

public class AiProviderTests
{
    [Theory]
    [InlineData("https://api.groq.com/openai", "https://api.groq.com/openai/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions")]
    [InlineData("http://localhost:1234", "http://localhost:1234/v1/chat/completions")]
    public void OpenAiUrl_accepts_bases_with_and_without_a_version(string baseUrl, string expected) =>
        Assert.Equal(expected, AiHttp.OpenAiUrl(baseUrl, "chat/completions"));

    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, "{\"error\":\"Add credits\"}", "needs credits")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}", "quota")]
    [InlineData(HttpStatusCode.NotFound, "not json", "was not found")]
    [InlineData(HttpStatusCode.BadRequest, "[{\"error\":{\"message\":\"Bad model\"}}]", "Bad model")]
    public async Task Provider_failures_say_what_went_wrong(HttpStatusCode status, string body, string expected)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(status, body));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task A_rejected_key_is_reported_without_the_providers_text()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Ask(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"Incorrect key sk-abc123\"}}"));
        Assert.Contains("rejected the API key", ex.Message);
        Assert.DoesNotContain("sk-abc123", ex.Message);
    }

    [Fact]
    public async Task OpenAi_compatible_chat_returns_the_answer()
    {
        var answer = await Ask(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}");
        Assert.Equal("hello", answer);
    }

    [Fact]
    public void Questions_and_passages_get_the_models_own_prefix()
    {
        Assert.Equal("task: search result | query: x", EmbeddingPrompts.Format("embeddinggemma:300m-qat-q4_0", "x", EmbeddingPurpose.Query));
        Assert.Equal("title: none | text: x", EmbeddingPrompts.Format("embeddinggemma", "x", EmbeddingPurpose.Document));
        Assert.Equal("search_query: x", EmbeddingPrompts.Format("nomic-embed-text", "x", EmbeddingPurpose.Query));
        Assert.Equal("x", EmbeddingPrompts.Format("other", "x", EmbeddingPurpose.Query));
    }

    [Fact]
    public async Task A_stored_key_is_not_carried_to_another_host()
    {
        var fakes = new Fakes();
        await fakes.Service.UpdateAsync(Update("https://api.openai.com", "emb"));
        Assert.Null(fakes.Settings.ChatApiKey);

        fakes.Settings.ChatApiKey = "key";
        await fakes.Service.UpdateAsync(Update("https://api.openai.com/v1", "emb"));
        Assert.Equal("key", fakes.Settings.ChatApiKey);
    }

    [Fact]
    public async Task Changing_the_embedding_model_rebuilds_the_index_once()
    {
        var fakes = new Fakes();
        await fakes.Service.UpdateAsync(Update("https://api.groq.com/openai", "emb"));
        Assert.Equal(0, fakes.Reindexed);

        await fakes.Service.UpdateAsync(Update("https://api.groq.com/openai", "other"));
        await fakes.Service.UpdateAsync(Update("https://api.groq.com/openai", "other"));
        Assert.Equal(1, fakes.MarkedStale);
        Assert.Equal(1, fakes.Reindexed);
    }

    private static UpdateAiSettingsRequest Update(string chatUrl, string embeddingModel) =>
        new(AiProviderType.OpenAiCompatible, chatUrl, "m", null, AiProviderType.Ollama, "http://localhost:11434", embeddingModel, null);

    private static Task<string> Ask(HttpStatusCode status, string body) =>
        new OpenAiCompatibleChatProvider(new StubHttp(status, body)).GenerateReplyAsync(
            new ChatModelConfig(AiProviderType.OpenAiCompatible, "https://ai.example", "k", "m"), "s", Array.Empty<ChatTurn>(), "hi");

    private sealed class StubHttp(HttpStatusCode status, string body) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class Fakes : IAiSettingsRepository, ISourceIndexStatusRepository, IIndexReindexService, IOwnershipFilterBypass, IDisposable
    {
        public AiSettings Settings { get; } = new()
        {
            ChatBaseUrl = "https://api.groq.com/openai", ChatModel = "m", ChatApiKey = "key", EmbeddingModel = "emb"
        };
        public int MarkedStale { get; private set; }
        public int Reindexed { get; private set; }
        public AiSettingsService Service => new(this, new AiDefaults(), this, this, this);

        public Task<AiSettings> GetAsync() => Task.FromResult(Settings);
        public Task UpdateAsync(AiSettings settings) => Task.CompletedTask;
        public Task ForgetContentHashAsync(string sourceType, Guid sourceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkAllStaleAsync(CancellationToken ct = default) { MarkedStale++; return Task.CompletedTask; }
        public Task<int> ReindexStaleAsync(int take = 200, CancellationToken ct = default) { Reindexed++; return Task.FromResult(0); }
        public IDisposable Suspend() => this;
        public void Dispose() { }

        public Task<int> ReindexSourceAsync(string sourceType, Guid sourceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MarkAsync(string sourceType, Guid sourceId, string status, int chunkCount = 0, string? error = null,
            string? contentHash = null, int? pageCount = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<(string SourceType, Guid SourceId)>> GetStaleSourcesAsync(int pipelineVersion, int take, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetContentHashAsync(string sourceType, Guid sourceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int?> GetIndexedPipelineVersionAsync(Guid sourceId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
