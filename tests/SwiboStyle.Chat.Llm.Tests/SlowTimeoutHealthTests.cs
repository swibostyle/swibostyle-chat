using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm.Tests;

public class SlowTimeoutHealthTests
{
    [Fact]
    public void 応答後の待ち切れは到達性の失敗ではない()
    {
        var slow = new LlmRequestException("prefill 上限超過", LlmFailureKind.Timeout);
        Assert.False(LlmRouter.IsReachabilityFailure(slow));
    }

    [Fact]
    public void ヘッダ未着の打ち切りは従来どおり到達性の失敗()
    {
        var unreachable = new LlmRequestException("ヘッダが来ない", LlmFailureKind.Idle);
        Assert.True(LlmRouter.IsReachabilityFailure(unreachable));
    }

    [Fact]
    public void 待ち切れの記録はGreenのままで候補から締め出さない()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallSlow("sub", nowUnix: 1000, "最初の応答が 600 秒間ありませんでした");

        var snap = registry.Snapshot();
        var color = ProviderHealthStatus.Classify(
            enabled: true, online: snap["sub"].Online,
            recentCallError: ProviderHealthStatus.IsRecentCallError(snap["sub"], nowUnix: 1010, windowSeconds: 300),
            wolWakeableNow: false);

        Assert.Equal(ProviderHealthColor.Green, color);
        Assert.True(HealthyCandidates.IsUsable(color));
        Assert.Equal("最初の応答が 600 秒間ありませんでした", snap["sub"].LastCallError);
    }

    [Fact]
    public void 本当の呼び出しエラーは従来どおり赤()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallError("main", nowUnix: 1000, "接続できません", reachable: false);

        var snap = registry.Snapshot();
        var color = ProviderHealthStatus.Classify(
            enabled: true, online: snap["main"].Online,
            recentCallError: ProviderHealthStatus.IsRecentCallError(snap["main"], nowUnix: 1010, windowSeconds: 300),
            wolWakeableNow: false);

        Assert.Equal(ProviderHealthColor.Red, color);
        Assert.False(HealthyCandidates.IsUsable(color));
    }

    [Fact]
    public void 成功すれば待ち切れの記録も上書きされる()
    {
        var registry = new ProviderHealthRegistry();
        registry.ReportCallSlow("sub", nowUnix: 1000, "時間切れ");
        registry.ReportCallOk("sub", nowUnix: 1100);

        var snap = registry.Snapshot();
        Assert.True(snap["sub"].Online);
        Assert.False(snap["sub"].LastCallWasError);
    }
}
