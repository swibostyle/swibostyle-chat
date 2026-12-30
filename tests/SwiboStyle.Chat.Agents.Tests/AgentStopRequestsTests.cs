using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class AgentStopRequestsTests
{
    [Fact]
    public void スコープ破棄後の停止要求は例外にならず偽を返す()
    {
        var stop = new AgentStopRequests();
        var scope = stop.Begin(7, CancellationToken.None);
        scope.Dispose();
        Assert.False(stop.RequestStop(7, byActorId: 3));
        Assert.False(scope.Requested);
        var late = stop.Begin(8, CancellationToken.None);
        late.Dispose();
        Assert.False(stop.RequestStop(8));
    }

    [Fact]
    public void 実行中のターンが無ければ停止要求は偽を返す()
    {
        var stop = new AgentStopRequests();
        Assert.False(stop.RequestStop(actorId: 7));
        using (var scope = stop.Begin(7, CancellationToken.None))
        {
            Assert.True(stop.InFlight(7));
            Assert.False(scope.Token.IsCancellationRequested);
            Assert.True(stop.RequestStop(7, byActorId: 3));
            Assert.True(scope.Requested);
            Assert.Equal(3, scope.RequestedBy);
            Assert.True(scope.Token.IsCancellationRequested);
        }
        Assert.False(stop.InFlight(7));
        Assert.False(stop.IsRequested(7));
    }
}
