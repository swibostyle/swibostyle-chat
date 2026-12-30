using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class PendingSignalsTests
{
    [Fact]
    public void 空なら起こす理由なし()
    {
        Assert.Null(PendingSignals.Select([]));
    }

    [Fact]
    public void 緊急なしなら最新1件を起動理由にする()
    {
        var pending = new[]
        {
            new PendingSignals.Item(TsUnix: 100, Id: 1, Urgent: false),
            new PendingSignals.Item(TsUnix: 200, Id: 2, Urgent: false),
        };
        var sel = PendingSignals.Select(pending)!.Value;
        Assert.False(sel.Urgent);
        Assert.Equal([2], sel.TriggerIds);
        Assert.Equal(200, sel.TriggerTs);
        Assert.Equal(200, sel.SnapshotTs);
    }

    [Fact]
    public void 緊急が1件だけならそれを起動理由にする()
    {
        var pending = new[]
        {
            new PendingSignals.Item(TsUnix: 100, Id: 1, Urgent: false),
            new PendingSignals.Item(TsUnix: 200, Id: 2, Urgent: true),
            new PendingSignals.Item(TsUnix: 300, Id: 3, Urgent: false),
        };
        var sel = PendingSignals.Select(pending)!.Value;
        Assert.True(sel.Urgent);
        Assert.Equal([2], sel.TriggerIds);
        Assert.Equal(200, sel.TriggerTs);
        Assert.Equal(300, sel.SnapshotTs);
    }

    [Fact]
    public void 緊急が複数あれば全緊急を束ね最古緊急を代表tsにする()
    {
        var pending = new[]
        {
            new PendingSignals.Item(TsUnix: 100, Id: 1, Urgent: true),
            new PendingSignals.Item(TsUnix: 150, Id: 2, Urgent: false),
            new PendingSignals.Item(TsUnix: 200, Id: 3, Urgent: true),
        };
        var sel = PendingSignals.Select(pending)!.Value;
        Assert.True(sel.Urgent);
        Assert.Equal([1, 3], sel.TriggerIds);
        Assert.Equal(100, sel.TriggerTs);
        Assert.Equal(200, sel.SnapshotTs);
    }
}
