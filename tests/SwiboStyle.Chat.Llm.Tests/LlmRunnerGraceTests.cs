using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRunnerGraceTests
{
    private sealed class FakePresence(long hostStartedTsUnix, int connectAfterPolls) : IRunnerPresence
    {
        public int Queries { get; private set; }
        public long HostStartedTsUnix { get; } = hostStartedTsUnix;
        public bool? IsConnected(string providerName)
        {
            Queries++;
            return connectAfterPolls >= 0 && Queries > connectAfterPolls;
        }
    }

    private sealed class ConstantPresence(long hostStartedTsUnix, bool connected) : IRunnerPresence
    {
        public long HostStartedTsUnix { get; } = hostStartedTsUnix;
        public bool? IsConnected(string providerName) => connected;
    }

    private sealed class FlakyClient : ILlmClient
    {
        public List<string> Calls { get; } = [];
        public HashSet<string> Unreachable { get; init; } = [];
        public int FailFirstUnreachable { get; set; }
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add(provider.Name);
            if (Unreachable.Contains(provider.Name) || FailFirstUnreachable-- > 0)
                throw new LlmRequestException("Runner「メインPC」は未接続です", LlmFailureKind.Idle);
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];
    private static readonly DateTimeOffset Noon = new(2026, 6, 28, 12, 0, 0, TimeSpan.FromHours(9));
    private static readonly RunnerGracePolicy FastGrace = new(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(1));

    private static LlmProviderRegistry Registry(params LlmProviderConfig[] providers)
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(providers);
        return r;
    }

    private static (LlmProviderConfig Runner, LlmProviderConfig Fallback) Providers() =>
        (new LlmProviderConfig(1, "メインPC", LlmProviderKind.Runner, "runner://main", null, 100,
            [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF",
            WolStartMinuteOfDay: 600, WolEndMinuteOfDay: 660),
         new LlmProviderConfig(2, "床", LlmProviderKind.Ollama, "http://y/v1", null, 1,
            [new LlmModelInfo("m", false)]));

    [Fact]
    public async Task Host起動直後の未接続Runnerは繋がるまで待って使う()
    {
        var (runner, floor) = Providers();
        var presence = new FakePresence(Noon.ToUnixTimeSeconds(), connectAfterPolls: 3);
        var client = new FlakyClient { FailFirstUnreachable = 1 };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task 失敗の直後に登録が滑り込んだら待たずに投げ直す()
    {
        var (runner, floor) = Providers();
        var presence = new FakePresence(Noon.ToUnixTimeSeconds(), connectAfterPolls: 1);
        var client = new FlakyClient { FailFirstUnreachable = 1 };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task 猶予を過ぎていても登録が滑り込んだなら投げ直す()
    {
        var (runner, floor) = Providers();
        var presence = new FakePresence(Noon.ToUnixTimeSeconds() - 3600, connectAfterPolls: 1);
        var client = new FlakyClient { FailFirstUnreachable = 1 };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task 呼ぶ前から接続済みだった失敗は投げ直さない()
    {
        var (runner, floor) = Providers();
        var presence = new ConstantPresence(Noon.ToUnixTimeSeconds(), connected: true);
        var client = new FlakyClient { Unreachable = ["メインPC"] };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], client.Calls);
    }

    [Fact]
    public async Task 猶予を過ぎた未接続Runnerは従来どおり即フォールバックする()
    {
        var (runner, floor) = Providers();
        var presence = new FakePresence(Noon.ToUnixTimeSeconds() - 3600, connectAfterPolls: -1);
        var client = new FlakyClient { Unreachable = ["メインPC"] };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], client.Calls);
    }

    [Fact]
    public async Task 猶予内でも繋がらないままなら猶予切れでフォールバックする()
    {
        var (runner, floor) = Providers();
        var presence = new FakePresence(Noon.ToUnixTimeSeconds(), connectAfterPolls: -1);
        var client = new FlakyClient { Unreachable = ["メインPC"] };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], client.Calls);
    }

    [Fact]
    public async Task 在席が分からない環境では猶予に入らない()
    {
        var (runner, floor) = Providers();
        var client = new FlakyClient { Unreachable = ["メインPC"] };
        var router = new LlmRouter(Registry(runner, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: NullRunnerPresence.Instance, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], client.Calls);
    }

    [Fact]
    public async Task Runner以外のプロバイダは猶予の対象外()
    {
        var http = new LlmProviderConfig(1, "サブPC", LlmProviderKind.Ollama, "http://x/v1", null, 100,
            [new LlmModelInfo("m", false)]);
        var floor = new LlmProviderConfig(2, "床", LlmProviderKind.Ollama, "http://y/v1", null, 1,
            [new LlmModelInfo("m", false)]);
        var presence = new FakePresence(Noon.ToUnixTimeSeconds(), connectAfterPolls: 1);
        var client = new FlakyClient { Unreachable = ["サブPC"] };
        var router = new LlmRouter(Registry(http, floor), client, timeProvider: new FixedTimeProvider(Noon),
            runners: presence, runnerGrace: FastGrace);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(0, presence.Queries);
    }
}
