using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmSmallTierTests
{
    private sealed class StubClient : ILlmClient
    {
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
            => Task.FromResult(new LlmChatResult("ok", [], "stop"));
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static LlmRouter Router(params LlmProviderConfig[] providers)
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(providers);
        return new LlmRouter(r, new StubClient());
    }

    private static LlmProviderConfig Provider(string name, params LlmModelInfo[] models) =>
        new(1, name, LlmProviderKind.Ollama, "http://x/v1", null, 10, models);

    [Fact]
    public void 通常は最下位モデルのRankで判定する()
    {
        var router = Router(Provider("main", new LlmModelInfo("light", false, 0), new LlmModelInfo("big", false, 3)));
        Assert.True(router.IsSmallTier(RoutingMode.Normal, null, null, 0));
    }

    [Fact]
    public void E2B級_最下位が正Rankなら通常扱い()
    {
        var router = Router(Provider("main", new LlmModelInfo("gemma4:e2b-it-qat", false, 1)));
        Assert.False(router.IsSmallTier(RoutingMode.Normal, null, null, 0));
    }

    [Fact]
    public void 機能限定_Rankゼロは小型扱い()
    {
        var router = Router(Provider("main", new LlmModelInfo("tiny0.6b", false, 0)));
        Assert.True(router.IsSmallTier(RoutingMode.Normal, null, null, 0));
    }

    [Fact]
    public void 優先モードは最良モデルのRankで判定する()
    {
        var router = Router(Provider("main", new LlmModelInfo("light", false, 0), new LlmModelInfo("big", false, 3)));
        Assert.False(router.IsSmallTier(RoutingMode.Prefer, null, null, 0));
    }

    [Fact]
    public void 優先で選好モデル指定時はそのRankで判定()
    {
        var router = Router(Provider("main", new LlmModelInfo("light", false, 0), new LlmModelInfo("big", false, 3)));
        Assert.True(router.IsSmallTier(RoutingMode.Prefer, "light", null, 0));
    }

    [Fact]
    public void 閾値は設定で上げられる()
    {
        var router = Router(Provider("main", new LlmModelInfo("gemma4:e2b-it-qat", false, 1)));
        Assert.True(router.IsSmallTier(RoutingMode.Normal, null, null, 2));
        Assert.False(router.IsSmallTier(RoutingMode.Normal, null, null, 0));
    }

    [Fact]
    public void 優先で選好が不在なら通常移行先のRankで判定する()
    {
        var router = Router(Provider("main", new LlmModelInfo("gemma4:e2b-it-qat", false, 1)));
        Assert.False(router.IsSmallTier(RoutingMode.Prefer, "ghost", null, 0));
    }

    [Fact]
    public void 強制で選好が不在なら小型扱い_通常へ移行しない()
    {
        var router = Router(Provider("main", new LlmModelInfo("gemma4:e2b-it-qat", false, 1)));
        Assert.True(router.IsSmallTier(RoutingMode.Force, "ghost", null, 0));
    }

    [Fact]
    public void プロバイダ不在は小型扱い()
    {
        var router = Router();
        Assert.True(router.IsSmallTier(RoutingMode.Normal, null, null, 0));
    }
}
