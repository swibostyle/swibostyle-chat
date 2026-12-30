using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class AgentActivityTests
{
    [Fact]
    public void Enterでは処理中表示にならないがInFlightにはなる()
    {
        var a = new AgentActivity();
        Assert.False(a.InFlight(7));

        a.Enter(7);
        Assert.False(a.IsActive(7));
        Assert.True(a.InFlight(7));
    }

    [Fact]
    public void MarkRunningで処理中表示になりMarkCompletedで消えるがInFlightは残る()
    {
        var a = new AgentActivity();
        a.Enter(7);

        a.MarkRunning(7);
        Assert.True(a.IsActive(7));
        Assert.True(a.InFlight(7));

        a.MarkCompleted(7);
        Assert.False(a.IsActive(7));
        Assert.True(a.InFlight(7));
    }

    [Fact]
    public void Removeで回収するとInFlightも解消する()
    {
        var a = new AgentActivity();
        a.Enter(7);
        a.MarkRunning(7);
        a.MarkCompleted(7);

        a.Remove(7);
        Assert.False(a.InFlight(7));
        Assert.False(a.IsActive(7));
    }

    [Fact]
    public void 並列で複数Actorを同時に処理中にできる()
    {
        var a = new AgentActivity();
        a.Enter(1);
        a.MarkRunning(1);
        a.Enter(2);
        a.MarkRunning(2);
        Assert.True(a.IsActive(1));
        Assert.True(a.IsActive(2));

        a.MarkCompleted(1);
        Assert.False(a.IsActive(1));
        Assert.True(a.IsActive(2));
    }

    [Fact]
    public void MarkRunningとMarkCompletedだけがChangedを発火する()
    {
        var a = new AgentActivity();
        var fired = 0;
        a.Changed += () => fired++;

        a.Enter(3);
        a.MarkRunning(3);
        a.MarkCompleted(3);
        a.Remove(3);

        Assert.Equal(2, fired);
    }

    [Fact]
    public void 未登録ActorへのMarkRunningやMarkCompletedは発火しない()
    {
        var a = new AgentActivity();
        var fired = 0;
        a.Changed += () => fired++;

        a.MarkRunning(99);
        a.MarkCompleted(99);

        Assert.Equal(0, fired);
        Assert.False(a.InFlight(99));
    }

    [Fact]
    public void 購読解除すると以降は通知されない()
    {
        var a = new AgentActivity();
        var fired = 0;
        void Handler() => fired++;
        a.Changed += Handler;

        a.Enter(1);
        a.MarkRunning(1);
        a.Changed -= Handler;
        a.MarkCompleted(1);

        Assert.Equal(1, fired);
    }

    [Fact]
    public void 入場待ちは台帳に載りClearで解けInFlightとは独立()
    {
        var a = new AgentActivity();
        var raised = 0;
        a.Changed += () => raised++;

        Assert.True(a.MarkDeferred(7, forceAtUnix: 1000));
        Assert.Equal(1, raised);
        Assert.Equal(1000, a.DeferredForceAt(7));
        Assert.False(a.InFlight(7));
        Assert.False(a.IsActive(7));

        Assert.False(a.MarkDeferred(7, forceAtUnix: 1000));
        Assert.Equal(1, raised);
        Assert.False(a.MarkDeferred(7, forceAtUnix: 2000));
        Assert.Equal(1000, a.DeferredForceAt(7));
        Assert.Equal(1, raised);
        a.MarkDeferred(7, forceAtUnix: 500);
        Assert.Equal(500, a.DeferredForceAt(7));
        Assert.Equal(2, raised);

        a.ClearDeferred(7);
        Assert.Null(a.DeferredForceAt(7));
        Assert.Equal(3, raised);
        a.ClearDeferred(7);
        Assert.Equal(3, raised);
    }

    [Fact]
    public void 候補から消えたActorの入場待ちはRetainで掃かれ残ったActorの期限は証拠から作り直す()
    {
        var a = new AgentActivity();
        a.MarkDeferred(1, 100);
        a.MarkDeferred(2, 100);
        var raised = 0;
        a.Changed += () => raised++;
        a.RetainDeferred(new Dictionary<int, long> { [2] = 250 });
        Assert.Null(a.DeferredForceAt(1));
        Assert.Equal(250, a.DeferredForceAt(2));
        Assert.Equal(1, raised);
        a.RetainDeferred(new Dictionary<int, long> { [2] = 250 });
        Assert.Equal(1, raised);
    }
}
