using System.Net;
using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm.Tests;

public class ProviderHealthTests
{
    private static ProviderHealthSnapshot Snap(bool? online = null, long okTs = 0, long errTs = 0, string? err = null, long probeTs = 0, bool? lastWasError = null)
        => new(online, okTs, errTs, err, probeTs, lastWasError ?? errTs > 0);

    [Fact]
    public void 無効化されたプロバイダはDisabled()
    {
        Assert.Equal(ProviderHealthColor.Disabled, ProviderHealthStatus.Classify(enabled: false, online: true, recentCallError: false, wolWakeableNow: true));
    }

    [Fact]
    public void オンラインならGreen()
    {
        Assert.Equal(ProviderHealthColor.Green, ProviderHealthStatus.Classify(enabled: true, online: true, recentCallError: false, wolWakeableNow: false));
    }

    [Fact]
    public void オフラインでWOL起床可能ならAmber()
    {
        Assert.Equal(ProviderHealthColor.Amber, ProviderHealthStatus.Classify(enabled: true, online: false, recentCallError: false, wolWakeableNow: true));
    }

    [Fact]
    public void オフラインでWOL不可ならGray()
    {
        Assert.Equal(ProviderHealthColor.Gray, ProviderHealthStatus.Classify(enabled: true, online: false, recentCallError: false, wolWakeableNow: false));
    }

    [Fact]
    public void Online未確認ならUnknown()
    {
        Assert.Equal(ProviderHealthColor.Unknown, ProviderHealthStatus.Classify(enabled: true, online: null, recentCallError: false, wolWakeableNow: false));
    }

    [Fact]
    public void RedはGreenより優先される()
    {
        Assert.Equal(ProviderHealthColor.Red, ProviderHealthStatus.Classify(enabled: true, online: true, recentCallError: true, wolWakeableNow: false));
    }

    [Fact]
    public void RedはDisabledに劣後する()
    {
        Assert.Equal(ProviderHealthColor.Disabled, ProviderHealthStatus.Classify(enabled: false, online: true, recentCallError: true, wolWakeableNow: false));
    }

    [Fact]
    public void 窓内のエラーは現役()
    {
        var s = Snap(errTs: 1000);
        Assert.True(ProviderHealthStatus.IsRecentCallError(s, nowUnix: 1200, windowSeconds: 300));
    }

    [Fact]
    public void 窓を超えたエラーは現役でない()
    {
        var s = Snap(errTs: 1000);
        Assert.False(ProviderHealthStatus.IsRecentCallError(s, nowUnix: 1400, windowSeconds: 300));
    }

    [Fact]
    public void エラー後に成功していれば現役でない()
    {
        var s = Snap(okTs: 1500, errTs: 1000, lastWasError: false);
        Assert.False(ProviderHealthStatus.IsRecentCallError(s, nowUnix: 1200, windowSeconds: 300));
    }

    [Fact]
    public void 同一秒の成功後エラーでも最新のエラーが現役_タイムスタンプのタイに負けない()
    {
        var s = Snap(okTs: 1000, errTs: 1000, lastWasError: true);
        Assert.True(ProviderHealthStatus.IsRecentCallError(s, nowUnix: 1100, windowSeconds: 300));
    }

    [Fact]
    public void Registryの記録順が同一秒の成功エラーを正しく運ぶ()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallOk("a", nowUnix: 1000);
        registry.ReportCallError("a", nowUnix: 1000, "err", reachable: true);
        Assert.True(registry.Snapshot()["a"].LastCallWasError);

        registry.ReportCallError("b", nowUnix: 1000, "err", reachable: true);
        registry.ReportCallOk("b", nowUnix: 1000);
        Assert.False(registry.Snapshot()["b"].LastCallWasError);
    }

    [Fact]
    public void エラー無しなら現役でない()
    {
        var s = Snap();
        Assert.False(ProviderHealthStatus.IsRecentCallError(s, nowUnix: 1200, windowSeconds: 300));
    }

    [Fact]
    public void ReportCallOkでOnlineがtrueになる()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallOk("A", 1000);
        var snap = registry.Snapshot()["A"];
        Assert.True(snap.Online);
        Assert.Equal(1000, snap.LastCallOkTsUnix);
    }

    [Fact]
    public void ReportCallErrorで到達不能ならOnlineがfalseになる()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "接続できません", reachable: false);
        var snap = registry.Snapshot()["A"];
        Assert.False(snap.Online);
        Assert.Equal("接続できません", snap.LastCallError);
    }

    [Fact]
    public void ReportCallErrorで到達済みエラーならOnlineはtrueのまま()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "APIキーが不正です", reachable: true);
        var snap = registry.Snapshot()["A"];
        Assert.True(snap.Online);
        Assert.Equal("APIキーが不正です", snap.LastCallError);
    }

    [Fact]
    public void ReportProbeはLastCallErrorを汚さない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "APIキーが不正です", reachable: true);
        registry.ReportProbe("A", online: false, nowUnix: 2000, error: "プローブ失敗");
        var snap = registry.Snapshot()["A"];
        Assert.False(snap.Online);
        Assert.Equal("APIキーが不正です", snap.LastCallError);
        Assert.Equal(2000, snap.LastProbeTsUnix);
    }

    [Fact]
    public void ReportFirstTokenは赤を解除するがLastCallOkは汚さない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "接続できません", reachable: false);
        Assert.True(registry.Snapshot()["A"].LastCallWasError);

        registry.ReportFirstToken("A");
        var snap = registry.Snapshot()["A"];
        Assert.False(snap.LastCallWasError);
        Assert.True(snap.Online);
        Assert.Equal(0, snap.LastCallOkTsUnix);
    }

    [Fact]
    public void 最初のトークン後にストリームが失敗すれば再び赤になる()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportFirstToken("A");
        Assert.False(registry.Snapshot()["A"].LastCallWasError);

        registry.ReportCallError("A", 2000, "ストリーム切断", reachable: true);
        Assert.True(registry.Snapshot()["A"].LastCallWasError);
    }

    [Fact]
    public void ReportProbeは到達不能起因の赤を解除する()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "接続できません", reachable: false);
        registry.ReportProbe("A", online: true, nowUnix: 2000);
        var snap = registry.Snapshot()["A"];
        Assert.False(snap.LastCallWasError);
        Assert.True(snap.Online);
    }

    [Fact]
    public void ReportProbeは到達済みエラー起因の赤を解除しない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "APIキーが不正です", reachable: true);
        registry.ReportProbe("A", online: true, nowUnix: 2000);
        var snap = registry.Snapshot()["A"];
        Assert.True(snap.LastCallWasError);
    }

    [Fact]
    public void ReportProbeがofflineなら到達不能起因の赤も解除しない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("A", 1000, "接続できません", reachable: false);
        registry.ReportProbe("A", online: false, nowUnix: 2000);
        var snap = registry.Snapshot()["A"];
        Assert.True(snap.LastCallWasError);
    }

    [Fact]
    public void Snapshotはコピーであり後続のReportに影響されない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallOk("A", 1000);
        var snap1 = registry.Snapshot();
        registry.ReportCallOk("A", 2000);
        Assert.Equal(1000, snap1["A"].LastCallOkTsUnix);
    }

    [Fact]
    public void 未知プロバイダ名のSnapshotには現れない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallOk("A", 1000);
        Assert.False(registry.Snapshot().ContainsKey("B"));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/api/ps")]
    [InlineData("http://localhost:11434/v1/", "http://localhost:11434/api/ps")]
    [InlineData("http://localhost:11434", "http://localhost:11434/api/ps")]
    public void PsUrlはV1を剥がしてapiPsを導く(string baseUrl, string expected)
    {
        Assert.Equal(expected, OllamaLoadedModelProbe.PsUrl(baseUrl).ToString());
    }

    private static LlmProviderConfig Config(string name, LlmProviderKind kind = LlmProviderKind.Ollama, string? wolMac = null, int? wolStart = null, int? wolEnd = null)
        => new(1, name, kind, "http://x", null, 0, [], WolMac: wolMac, WolStartMinuteOfDay: wolStart, WolEndMinuteOfDay: wolEnd);

    [Fact]
    public void ColorForはLocalを常にGreenにする()
    {
        var color = ProviderHealthStatus.ColorFor(Config("local", LlmProviderKind.Local), new Dictionary<string, ProviderHealthSnapshot>(), nowUnix: 0, nowMinuteOfDay: 0, redWindowSeconds: 300);
        Assert.Equal(ProviderHealthColor.Green, color);
    }

    [Fact]
    public void ColorForは台帳に無ければUnknown()
    {
        var color = ProviderHealthStatus.ColorFor(Config("a"), new Dictionary<string, ProviderHealthSnapshot>(), nowUnix: 1000, nowMinuteOfDay: 0, redWindowSeconds: 300);
        Assert.Equal(ProviderHealthColor.Unknown, color);
    }

    [Fact]
    public void ColorForはWOL時間帯内のオフラインならAmber()
    {
        var snap = new Dictionary<string, ProviderHealthSnapshot> { ["a"] = Snap(online: false) };
        var color = ProviderHealthStatus.ColorFor(Config("a", wolMac: "AA:BB", wolStart: 0, wolEnd: 1440), snap, nowUnix: 1000, nowMinuteOfDay: 600, redWindowSeconds: 300);
        Assert.Equal(ProviderHealthColor.Amber, color);
    }

    [Fact]
    public void ColorForはWOL設定無しのオフラインならGray()
    {
        var snap = new Dictionary<string, ProviderHealthSnapshot> { ["a"] = Snap(online: false) };
        var color = ProviderHealthStatus.ColorFor(Config("a"), snap, nowUnix: 1000, nowMinuteOfDay: 600, redWindowSeconds: 300);
        Assert.Equal(ProviderHealthColor.Gray, color);
    }

    [Fact]
    public void TryMarkWolSentは初回true()
    {
        var registry = new ProviderHealthRegistry();
        Assert.True(registry.TryMarkWolSent("a", nowUnix: 1000, minIntervalSeconds: 180));
    }

    [Fact]
    public void TryMarkWolSentは間隔内なら再送しない()
    {
        var registry = new ProviderHealthRegistry();
        Assert.True(registry.TryMarkWolSent("a", nowUnix: 1000, minIntervalSeconds: 180));
        Assert.False(registry.TryMarkWolSent("a", nowUnix: 1100, minIntervalSeconds: 180));
    }

    [Fact]
    public void TryMarkWolSentは間隔を超えれば再送できる()
    {
        var registry = new ProviderHealthRegistry();
        Assert.True(registry.TryMarkWolSent("a", nowUnix: 1000, minIntervalSeconds: 180));
        Assert.True(registry.TryMarkWolSent("a", nowUnix: 1200, minIntervalSeconds: 180));
    }

    [Fact]
    public void PublishProbeは購読者へ届く()
    {
        var registry = new ProviderHealthRegistry();
        using var sub = registry.Subscribe("a", out var reader);

        var obs = new ProbeObservation(true, ["m1"], 1000);
        registry.PublishProbe("a", obs);

        Assert.True(reader.TryRead(out var received));
        Assert.Equal(obs, received);
    }

    [Fact]
    public void PublishProbeは他プロバイダの購読者へ届かない()
    {
        var registry = new ProviderHealthRegistry();
        using var sub = registry.Subscribe("a", out var reader);

        registry.PublishProbe("b", new ProbeObservation(true, [], 1000));

        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void 容量内の観測は順序ごと保持される()
    {
        var registry = new ProviderHealthRegistry();
        using var sub = registry.Subscribe("a", out var reader);

        registry.PublishProbe("a", new ProbeObservation(true, ["m1"], 1000));
        registry.PublishProbe("a", new ProbeObservation(true, [], 2000));

        Assert.True(reader.TryRead(out var first));
        Assert.Equal(["m1"], first!.LoadedModels);
        Assert.True(reader.TryRead(out var second));
        Assert.Empty(second!.LoadedModels);
    }

    [Fact]
    public void 容量超過はDropOldestで最古から破棄される()
    {
        var registry = new ProviderHealthRegistry();
        using var sub = registry.Subscribe("a", out var reader);

        for (var i = 0; i <= ProviderHealthRegistry.SubscriberChannelCapacity; i++)
            registry.PublishProbe("a", new ProbeObservation(true, [$"m{i}"], 1000 + i));

        Assert.True(reader.TryRead(out var first));
        Assert.Equal(["m1"], first!.LoadedModels);
    }

    [Fact]
    public void Dispose後は届かない()
    {
        var registry = new ProviderHealthRegistry();
        var sub = registry.Subscribe("a", out var reader);
        sub.Dispose();

        registry.PublishProbe("a", new ProbeObservation(true, [], 1000));

        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void Dispose二重呼び出しは安全()
    {
        var registry = new ProviderHealthRegistry();
        var sub = registry.Subscribe("a", out _);
        sub.Dispose();
        sub.Dispose();
    }
}

public class AdmissionGateTests
{
    [Fact]
    public void Highは候補が全滅でもProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.High, [ProviderHealthColor.Gray, ProviderHealthColor.Red],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }

    [Fact]
    public void Lowは候補が全滅でもProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.Low, [ProviderHealthColor.Gray],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }

    [Fact]
    public void Mediumで候補が全てGrayならDefer()
    {
        var decision = AdmissionGate.Decide(WorkTier.Medium, [ProviderHealthColor.Gray, ProviderHealthColor.Red],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Defer, decision);
    }

    [Fact]
    public void MediumでAmberが1つでもあればProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.Medium, [ProviderHealthColor.Gray, ProviderHealthColor.Amber],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }

    [Fact]
    public void Mediumで未知名nullが混じればProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.Medium, [ProviderHealthColor.Gray, null],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }

    [Fact]
    public void Mediumで全滅でもmaxWait超過ならProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.Medium, [ProviderHealthColor.Gray],
            itemTsUnix: 0, nowUnix: 700, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }

    [Fact]
    public void Mediumで空リストならProceed()
    {
        var decision = AdmissionGate.Decide(WorkTier.Medium, [],
            itemTsUnix: 0, nowUnix: 100, maxWaitSeconds: 600);
        Assert.Equal(AdmissionDecision.Proceed, decision);
    }
}

public class FirstTokenWatchTests
{
    [Fact]
    public void サーバ停止1回では落ちない()
    {
        var state = new FirstTokenWatchState();
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1000), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(1, state.ConsecutiveOffline);
    }

    [Fact]
    public void サーバ停止2連続でAbortServerDown()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1000), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1001), "m", ref state);
        Assert.Equal(FirstTokenVerdict.AbortServerDown, verdict);
    }

    [Fact]
    public void 間にオンライン観測が入ればオフラインカウンタはリセット()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1000), "m", ref state);
        FirstTokenWatch.Evaluate(new ProbeObservation(true, ["m"], 1001), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1002), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(1, state.ConsecutiveOffline);
    }

    [Fact]
    public void 対象モデルがpsに見えればKeepWaiting()
    {
        var state = new FirstTokenWatchState();
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, ["qwen2.5:7b"], 1000), "qwen2.5:7b", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(0, state.ConsecutiveIdle);
    }

    [Fact]
    public void ps名がタグ付きでも前方一致でKeepWaiting()
    {
        var state = new FirstTokenWatchState();
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, ["Qwen2.5:7B-Instruct"], 1000), "qwen2.5:7b", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
    }

    [Fact]
    public void 別モデルがロード中ならキュー待ちでKeepWaiting()
    {
        var state = new FirstTokenWatchState();
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, ["other-model"], 1000), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(0, state.ConsecutiveIdle);
    }

    [Fact]
    public void アイドル1回では落ちない()
    {
        var state = new FirstTokenWatchState();
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1000), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(1, state.ConsecutiveIdle);
    }

    [Fact]
    public void アイドル2連続でAbortRequestLost()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1000), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1001), "m", ref state);
        Assert.Equal(FirstTokenVerdict.AbortRequestLost, verdict);
    }

    [Fact]
    public void 間に対象モデルが見えたらカウンタリセット()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1000), "m", ref state);
        FirstTokenWatch.Evaluate(new ProbeObservation(true, ["m"], 1001), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1002), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(1, state.ConsecutiveIdle);
    }

    [Fact]
    public void オフラインを挟んだアイドルは連続と数えない()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1000), "m", ref state);
        FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1001), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1002), "m", ref state);
        Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        Assert.Equal(1, state.ConsecutiveIdle);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true, true, false)]
    [InlineData(HttpStatusCode.MethodNotAllowed, true, true, false)]
    [InlineData(HttpStatusCode.NotImplemented, true, true, false)]
    [InlineData(HttpStatusCode.Unauthorized, true, true, false)]
    [InlineData(HttpStatusCode.Forbidden, true, true, false)]
    [InlineData(HttpStatusCode.Unauthorized, false, false, false)]
    [InlineData(HttpStatusCode.Forbidden, false, false, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true, false, false)]
    [InlineData(HttpStatusCode.InternalServerError, true, false, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true, false, false)]
    [InlineData(HttpStatusCode.BadGateway, false, false, false)]
    [InlineData(HttpStatusCode.OK, true, true, true)]
    [InlineData(HttpStatusCode.OK, false, true, false)]
    public void プローブ応答の分類(HttpStatusCode status, bool isOllama, bool expectedOnline, bool expectedPsKnown)
    {
        var (online, psKnown) = ProviderHealthStatus.ClassifyProbe(status, isOllama);
        Assert.Equal(expectedOnline, online);
        Assert.Equal(expectedPsKnown, psKnown);
    }

    [Theory]
    [InlineData(0, 1000, true)]
    [InlineData(1000, 1500, false)]
    [InlineData(1000, 1899, false)]
    [InlineData(1000, 1900, true)]
    [InlineData(1000, 5000, true)]
    [InlineData(1000, 900, true)]
    public void 経路が無い相手の再確認間隔(long lastProbe, long now, bool expected)
    {
        Assert.Equal(expected, ProviderHealthStatus.ShouldRetryMissingRoute(lastProbe, now, retrySeconds: 900));
    }

    [Fact]
    public void psが見えないエンドポイントでは打ち切らない()
    {
        var state = new FirstTokenWatchState();
        for (var i = 0; i < 5; i++)
        {
            var verdict = FirstTokenWatch.Evaluate(
                new ProbeObservation(true, [], 1000 + i, LoadedModelsKnown: false), "m", ref state);
            Assert.Equal(FirstTokenVerdict.KeepWaiting, verdict);
        }
        Assert.Equal(0, state.ConsecutiveIdle);
    }

    [Fact]
    public void psが見えなくてもサーバ停止の判定は生きている()
    {
        var state = new FirstTokenWatchState();
        FirstTokenWatch.Evaluate(new ProbeObservation(true, [], 1000, LoadedModelsKnown: false), "m", ref state);
        FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1001), "m", ref state);
        var verdict = FirstTokenWatch.Evaluate(new ProbeObservation(false, [], 1002), "m", ref state);
        Assert.Equal(FirstTokenVerdict.AbortServerDown, verdict);
    }
}
