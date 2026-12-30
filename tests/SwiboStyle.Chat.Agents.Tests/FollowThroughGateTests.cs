using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class FollowThroughGateTests
{
    [Theory]
    [InlineData(ToolCategory.Write, ToolStatus.Ok, true)]
    [InlineData(ToolCategory.Write, ToolStatus.Warning, true)]
    [InlineData(ToolCategory.Write, ToolStatus.Error, false)]
    [InlineData(ToolCategory.Write, null, false)]
    [InlineData(ToolCategory.External, ToolStatus.Ok, false)]
    [InlineData(ToolCategory.External, null, false)]
    [InlineData(ToolCategory.External, ToolStatus.Error, false)]
    [InlineData(ToolCategory.Read, ToolStatus.Ok, false)]
    [InlineData(ToolCategory.Control, ToolStatus.Ok, false)]
    public void 副作用が残ったと数えるのは書き込みが却下されなかったときだけ(ToolCategory category, ToolStatus? outcome, bool expected)
        => Assert.Equal(expected, FollowThroughGate.CountsAsEffect(category, outcome));
}
