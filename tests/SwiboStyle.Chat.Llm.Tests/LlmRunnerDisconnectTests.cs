using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmRunnerDisconnectTests
{
    private sealed class ScriptedRunner : ILlmClient, IRunnerPresence
    {
        public Queue<LlmFailureKind?> Script { get; init; } = new();
        public bool Connected { get; set; } = true;
        public int ReconnectAfterQueries { get; init; } = -1;
        public bool ReconnectOnlyOnSend { get; init; }
        public bool StreamBeforeDisconnect { get; init; }
        private int _contactsWhileDown;

        private void TouchWhileDown(bool sending = false)
        {
            if (ReconnectOnlyOnSend && !sending)
                return;
            if (!Connected && ReconnectAfterQueries >= 0 && ++_contactsWhileDown >= ReconnectAfterQueries)
            {
                Connected = true;
                _contactsWhileDown = 0;
            }
        }
        public List<string> Calls { get; } = [];
        public int Delivered { get; private set; }
        public long HostStartedTsUnix { get; init; }

        public bool? IsConnected(string providerName)
        {
            if (providerName != "メインPC")
                return null;
            TouchWhileDown();
            return Connected;
        }

        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add(provider.Name);
            if (provider.Name != "メインPC")
                return Task.FromResult(new LlmChatResult("floor", [], "stop"));
            TouchWhileDown(sending: true);
            if (!Connected)
                throw new LlmRequestException("Runner「メインPC」は未接続です", LlmFailureKind.Idle);
            Delivered++;
            var outcome = Script.Count > 0 ? Script.Dequeue() : null;
            switch (outcome)
            {
                case null:
                    return Task.FromResult(new LlmChatResult("main", [], "stop"));
                case LlmFailureKind.Disconnected:
                    Connected = false;
                    throw new LlmRequestException("Runner「メインPC」が切断されました。", LlmFailureKind.Disconnected)
                    { Dispatched = true, StreamedOutput = StreamBeforeDisconnect };
                default:
                    throw new LlmRequestException($"メインPC: {outcome}", outcome.Value) { Dispatched = true };
            }
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class RecordingWol : IWolSender
    {
        public int Sends { get; private set; }
        public Task SendAsync(string mac, string? broadcast, CancellationToken ct = default)
        {
            Sends++;
            return Task.CompletedTask;
        }
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];
    private static readonly DateTimeOffset InWindow = new(2026, 6, 28, 10, 30, 0, TimeSpan.FromHours(9));
    private static readonly DateTimeOffset OutOfWindow = new(2026, 6, 28, 12, 0, 0, TimeSpan.FromHours(9));
    private static readonly WolPolicy FastWol = new(Attempts: 3, Interval: TimeSpan.Zero) { RunnerAttempts = 10, RunnerInterval = TimeSpan.Zero };
    private static readonly RunnerGracePolicy NoGrace = new(TimeSpan.Zero, TimeSpan.FromMilliseconds(1))
    {
        DisconnectWait = TimeSpan.FromMilliseconds(50),
    };

    private static LlmRouter Router(ScriptedRunner runner, DateTimeOffset now, RecordingWol? wol = null)
    {
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll([
            new LlmProviderConfig(1, "メインPC", LlmProviderKind.Runner, "runner://main", null, 100,
                [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF", WolStartMinuteOfDay: 600, WolEndMinuteOfDay: 660),
            new LlmProviderConfig(2, "床", LlmProviderKind.Ollama, "http://y/v1", null, 1, [new LlmModelInfo("m", false)]),
        ]);
        return new LlmRouter(registry, runner, timeProvider: new FixedTimeProvider(now), wol: wol, wolPolicy: FastWol,
            runners: runner, runnerGrace: NoGrace);
    }

    [Fact]
    public async Task 切断のあと別の接続で居れば待たずに同じRunnerへ1回投げ直す()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected]), ReconnectAfterQueries = 1, HostStartedTsUnix = 0 };

        var turn = await Router(runner, OutOfWindow).ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(["メインPC", "メインPC"], runner.Calls);
        var attempt = Assert.Single(turn.Attempts!);
        Assert.Equal(LlmFailureKind.Disconnected, attempt.Kind);
    }

    [Fact]
    public async Task WOLの起床待ちに乗らない切断は短く再接続を待って同じRunnerへ1回投げ直す()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, null]),
            ReconnectAfterQueries = 3,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, OutOfWindow, wol).ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(["メインPC", "メインPC"], runner.Calls);
        Assert.Equal(0, wol.Sends);
    }

    [Fact]
    public async Task 再接続待ちの上限までに戻らなければ次の候補へ()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected]), HostStartedTsUnix = 0 };

        var turn = await Router(runner, OutOfWindow).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(1, runner.Delivered);
        Assert.EndsWith("秒待って戻らず）", Assert.Single(turn.Attempts!, a => a.Provider == "メインPC").Reason);
    }

    [Fact]
    public async Task 再接続待ちを0にすると従来どおり即次の候補へ()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected, null]), ReconnectAfterQueries = 3, HostStartedTsUnix = 0 };
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll([
            new LlmProviderConfig(1, "メインPC", LlmProviderKind.Runner, "runner://main", null, 100,
                [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF", WolStartMinuteOfDay: 600, WolEndMinuteOfDay: 660),
            new LlmProviderConfig(2, "床", LlmProviderKind.Ollama, "http://y/v1", null, 1, [new LlmModelInfo("m", false)]),
        ]);
        var router = new LlmRouter(registry, runner, timeProvider: new FixedTimeProvider(OutOfWindow), wolPolicy: FastWol,
            runners: runner, runnerGrace: NoGrace with { DisconnectWait = TimeSpan.Zero });

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(1, runner.Delivered);
    }

    [Fact]
    public async Task 切断でない未接続は再接続を待たない()
    {
        var runner = new ScriptedRunner { Connected = false, ReconnectAfterQueries = 5, HostStartedTsUnix = 0 };

        var turn = await Router(runner, OutOfWindow).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], runner.Calls);
    }

    [Fact]
    public async Task 切断して寝たRunnerはWOLで起こして同じRunnerへ投げ直す()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected]), ReconnectAfterQueries = 4, HostStartedTsUnix = 0 };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(1, wol.Sends);
        Assert.Equal(2, runner.Delivered);
        Assert.DoesNotContain("床", runner.Calls);
    }

    [Fact]
    public async Task 再送もまた切れたら同じRunnerを諦めて次の候補へ()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Disconnected, null]),
            ReconnectAfterQueries = 2,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(2, runner.Delivered);
    }

    [Fact]
    public async Task 即時の再送がまた切れたらWOLの待ちに入らない()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Disconnected, null]),
            ReconnectAfterQueries = 1,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(0, wol.Sends);
        Assert.Equal(2, runner.Delivered);
    }

    [Fact]
    public void 続けて同じ試行は畳んでも回数を残す()
    {
        var once = new LlmAttempt("メインPC", "m", "切断されました。", LlmFailureKind.Disconnected);
        Assert.Equal("メインPC/m: 切断されました。", once.ToString());
        Assert.Equal("メインPC/m: 切断されました。（2回）", (once with { Count = 2 }).ToString());
        Assert.Equal("床: 見送り（3回）", new LlmAttempt("床", null, "見送り", null, Skipped: true, Count: 3).ToString());
    }

    [Fact]
    public async Task 即時の再送がまた同じ形で切れたら帳簿に2回と残る()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Disconnected, null]),
            ReconnectAfterQueries = 1,
            HostStartedTsUnix = 0,
        };

        var turn = await Router(runner, InWindow, new RecordingWol()).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        var main = Assert.Single(turn.Attempts!, a => a.Provider == "メインPC");
        Assert.Equal(2, main.Count);
        Assert.EndsWith("（2回）", main.ToString());
    }

    [Fact]
    public async Task 届いた再送が最初のトークン待ちで切れても三度目は送らない()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Idle, null]),
            ReconnectAfterQueries = 2,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(2, runner.Delivered);
    }

    [Fact]
    public async Task 即時の再送が最初のトークン待ちで切れてもWOLの待ちに入らない()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Idle, null]),
            ReconnectAfterQueries = 1,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(0, wol.Sends);
        Assert.Equal(2, runner.Delivered);
    }

    [Fact]
    public async Task 途中の出力を流した後の切断は表示を巻き戻して同じRunnerへ投げ直す()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, null]),
            ReconnectAfterQueries = 1,
            StreamBeforeDisconnect = true,
            HostStartedTsUnix = 0,
        };
        var deltas = new List<LlmDelta>();

        var turn = await Router(runner, InWindow, new RecordingWol()).ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Equal(["メインPC", "メインPC"], runner.Calls);
        Assert.Equal([LlmDelta.Reset], deltas);
        Assert.DoesNotContain("再送せず", Assert.Single(turn.Attempts!).Reason);
    }

    [Fact]
    public async Task 途中の出力のあと次の候補へ落ちるときも表示を巻き戻す()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Disconnected]),
            ReconnectAfterQueries = 1,
            StreamBeforeDisconnect = true,
            HostStartedTsUnix = 0,
        };
        var deltas = new List<LlmDelta>();

        var turn = await Router(runner, InWindow, new RecordingWol()).ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(2, runner.Delivered);
        Assert.Equal([LlmDelta.Reset, LlmDelta.Reset], deltas);
    }

    [Fact]
    public async Task 途中の出力のあと見送った候補を挟んでも次の候補の前で表示を巻き戻す()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected]), StreamBeforeDisconnect = true, HostStartedTsUnix = 0 };
        var registry = new LlmProviderRegistry();
        registry.ReplaceAll([
            new LlmProviderConfig(1, "メインPC", LlmProviderKind.Runner, "runner://main", null, 100,
                [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF", WolStartMinuteOfDay: 600, WolEndMinuteOfDay: 660),
            new LlmProviderConfig(3, "中継", LlmProviderKind.Ollama, "http://z/v1", null, 50, [new LlmModelInfo("m", false)]),
            new LlmProviderConfig(2, "床", LlmProviderKind.Ollama, "http://y/v1", null, 1, [new LlmModelInfo("m", false)]),
        ]);
        var router = new LlmRouter(registry, runner, timeProvider: new FixedTimeProvider(OutOfWindow), wolPolicy: FastWol,
            runners: runner, runnerGrace: NoGrace, budget: new DenyBudget(3));
        var deltas = new List<LlmDelta>();

        var turn = await router.ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("床", turn.ProviderName);
        Assert.DoesNotContain("中継", runner.Calls);
        Assert.Equal([LlmDelta.Reset], deltas);
    }

    private sealed class DenyBudget(params int[] deniedProviderIds) : ILlmBudget
    {
        public Task<LlmBudgetDecision> TryReserveAsync(int providerId, CancellationToken ct = default) =>
            Task.FromResult(deniedProviderIds.Contains(providerId) ? LlmBudgetDecision.Deny("上限") : LlmBudgetDecision.Ok);
        public Task ReleaseAsync(int providerId, int? reservedDay, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task 途中の出力が無い失敗のあとは表示を巻き戻さない()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Disconnected, null]), ReconnectAfterQueries = 1, HostStartedTsUnix = 0 };
        var deltas = new List<LlmDelta>();

        var turn = await Router(runner, InWindow, new RecordingWol()).ChatAsync(Msg, onDelta: deltas.Add);

        Assert.Equal("メインPC", turn.ProviderName);
        Assert.Empty(deltas);
    }

    [Fact]
    public async Task 在席の問い合わせと送信の間に繋がっても届いた再送を数える()
    {
        var runner = new ScriptedRunner
        {
            Script = new([LlmFailureKind.Disconnected, LlmFailureKind.Idle, null]),
            ReconnectAfterQueries = 1,
            ReconnectOnlyOnSend = true,
            HostStartedTsUnix = 0,
        };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(2, runner.Delivered);
    }

    [Fact]
    public async Task 生成開始後の無音打ち切りは従来どおり即フォールバックする()
    {
        var runner = new ScriptedRunner { Script = new([LlmFailureKind.Timeout]), HostStartedTsUnix = 0 };
        var wol = new RecordingWol();

        var turn = await Router(runner, InWindow, wol).ChatAsync(Msg);

        Assert.Equal("床", turn.ProviderName);
        Assert.Equal(["メインPC", "床"], runner.Calls);
        Assert.Equal(0, wol.Sends);
    }

    [Fact]
    public void 切断は到達性の失敗でプロトコル不整合はそうでない()
    {
        Assert.True(LlmRouter.IsReachabilityFailure(new LlmRequestException("x", LlmFailureKind.Disconnected)));
        Assert.False(LlmRouter.IsReachabilityFailure(new LlmRequestException("x", LlmFailureKind.Protocol)));
        Assert.False(LlmRouter.IsReachabilityFailure(new LlmRequestException("x", LlmFailureKind.Timeout)));
        Assert.True(LlmRouter.IsRunnerDisconnect(new InvalidOperationException("wrap", new LlmRequestException("x", LlmFailureKind.Disconnected))));
    }
}
