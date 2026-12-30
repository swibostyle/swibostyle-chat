using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmWolTests
{
    private sealed class RecordingWol : IWolSender
    {
        public List<(string Mac, string? Broadcast)> Sends { get; } = [];
        public Task SendAsync(string mac, string? broadcast, CancellationToken ct = default)
        {
            Sends.Add((mac, broadcast));
            return Task.CompletedTask;
        }
    }

    private sealed class FlakyClient : ILlmClient
    {
        public List<string> Calls { get; } = [];
        public HashSet<string> Unreachable { get; init; } = [];
        public HashSet<string> HttpError { get; init; } = [];
        public int FailFirstUnreachable { get; set; }
        public Task<LlmChatResult> ChatAsync(LlmProviderConfig provider, string model, IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<LlmToolSpec>? tools = null, string? keepAlive = null, CancellationToken ct = default)
        {
            Calls.Add(provider.Name);
            if (HttpError.Contains(provider.Name))
                throw new LlmRequestException("HTTP 401 Unauthorized", LlmFailureKind.HttpStatus);
            if (Unreachable.Contains(provider.Name) || FailFirstUnreachable-- > 0)
                throw new LlmRequestException("無反応", LlmFailureKind.Idle);
            return Task.FromResult(new LlmChatResult("ok", [], "stop"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(LlmProviderConfig provider, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static readonly IReadOnlyList<LlmChatMessage> Msg = [new("user", "hi")];
    private static readonly WolPolicy FastPolicy = new(Attempts: 3, Interval: TimeSpan.Zero);
    private static readonly DateTimeOffset Noon = new(2026, 6, 28, 12, 0, 0, TimeSpan.FromHours(9));

    [Fact]
    public void マジックパケットは0xFF6個とMAC16回()
    {
        var packet = WolPacket.Build("AA:BB:CC:DD:EE:FF");
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        var mac = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
        for (var rep = 0; rep < 16; rep++)
            Assert.Equal(mac, packet[(6 + rep * 6)..(6 + rep * 6 + 6)]);
    }

    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF")]
    [InlineData("aa-bb-cc-dd-ee-ff")]
    [InlineData("AABBCCDDEEFF")]
    public void MAC区切りは複数受け付ける(string mac)
    {
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, WolPacket.ParseMac(mac));
    }

    [Fact]
    public void 不正MACは例外() => Assert.Throws<FormatException>(() => WolPacket.ParseMac("xyz"));

    private static LlmProviderRegistry Registry(params LlmProviderConfig[] providers)
    {
        var r = new LlmProviderRegistry();
        r.ReplaceAll(providers);
        return r;
    }

    [Fact]
    public async Task 時間帯内は失敗時にWOLを投げてリトライし起床後に成功する()
    {
        var pc = new LlmProviderConfig(1, "pc", LlmProviderKind.Ollama, "http://x/v1", null, 10,
            [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF", WolBroadcast: "192.168.1.255",
            WolStartMinuteOfDay: 0, WolEndMinuteOfDay: 1439);
        var client = new FlakyClient { FailFirstUnreachable = 1 };
        var wol = new RecordingWol();
        var router = new LlmRouter(Registry(pc), client, timeProvider: new FixedTimeProvider(Noon), wol: wol, wolPolicy: FastPolicy);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("pc", turn.ProviderName);
        Assert.Single(wol.Sends);
        Assert.Equal(("AA:BB:CC:DD:EE:FF", "192.168.1.255"), wol.Sends[0]);
        Assert.Equal(2, client.Calls.Count);
    }

    [Fact]
    public async Task 時間帯外はWOLせず即次のプロバイダへ落ちる()
    {
        var pc = new LlmProviderConfig(1, "pc", LlmProviderKind.Ollama, "http://x/v1", null, 100,
            [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF",
            WolStartMinuteOfDay: 600, WolEndMinuteOfDay: 660);
        var fb = new LlmProviderConfig(2, "fallback", LlmProviderKind.Ollama, "http://y/v1", null, 1,
            [new LlmModelInfo("m", false)]);
        var client = new FlakyClient { Unreachable = ["pc"] };
        var wol = new RecordingWol();
        var router = new LlmRouter(Registry(pc, fb), client, timeProvider: new FixedTimeProvider(Noon), wol: wol, wolPolicy: FastPolicy);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("fallback", turn.ProviderName);
        Assert.Empty(wol.Sends);
        Assert.Equal(["pc", "fallback"], client.Calls);
    }

    [Fact]
    public async Task WOL未設定なら失敗時もWOLを投げない()
    {
        var pc = new LlmProviderConfig(1, "pc", LlmProviderKind.Ollama, "http://x/v1", null, 100, [new LlmModelInfo("m", false)]);
        var fb = new LlmProviderConfig(2, "fallback", LlmProviderKind.Ollama, "http://y/v1", null, 1, [new LlmModelInfo("m", false)]);
        var client = new FlakyClient { Unreachable = ["pc"] };
        var wol = new RecordingWol();
        var router = new LlmRouter(Registry(pc, fb), client, timeProvider: new FixedTimeProvider(Noon), wol: wol, wolPolicy: FastPolicy);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("fallback", turn.ProviderName);
        Assert.Empty(wol.Sends);
    }

    [Fact]
    public async Task Runner種別は長い起床待ちを使う()
    {
        var runner = new LlmProviderConfig(1, "runner", LlmProviderKind.Runner, "", null, 10,
            [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF",
            WolStartMinuteOfDay: 0, WolEndMinuteOfDay: 1439);
        var client = new FlakyClient { FailFirstUnreachable = 5 };
        var wol = new RecordingWol();
        var policy = new WolPolicy(Attempts: 3, Interval: TimeSpan.Zero) { RunnerAttempts = 6, RunnerInterval = TimeSpan.Zero };
        var router = new LlmRouter(Registry(runner), client, timeProvider: new FixedTimeProvider(Noon), wol: wol, wolPolicy: policy);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("runner", turn.ProviderName);
        Assert.Single(wol.Sends);
        Assert.Equal(6, client.Calls.Count);
    }

    [Fact]
    public async Task 到達済みのHTTPエラーはWOLせず即フォールバックする()
    {
        var pc = new LlmProviderConfig(1, "pc", LlmProviderKind.Ollama, "http://x/v1", null, 100,
            [new LlmModelInfo("m", false)], WolMac: "AA:BB:CC:DD:EE:FF", WolStartMinuteOfDay: 0, WolEndMinuteOfDay: 1439);
        var fb = new LlmProviderConfig(2, "fallback", LlmProviderKind.Ollama, "http://y/v1", null, 1, [new LlmModelInfo("m", false)]);
        var client = new FlakyClient { HttpError = ["pc"] };
        var wol = new RecordingWol();
        var router = new LlmRouter(Registry(pc, fb), client, timeProvider: new FixedTimeProvider(Noon), wol: wol, wolPolicy: FastPolicy);

        var turn = await router.ChatAsync(Msg);

        Assert.Equal("fallback", turn.ProviderName);
        Assert.Empty(wol.Sends);
        Assert.Equal(["pc", "fallback"], client.Calls);
    }
}
