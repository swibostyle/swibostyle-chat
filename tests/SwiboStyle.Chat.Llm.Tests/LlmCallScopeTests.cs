using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmCallScopeTests
{
    [Fact]
    public void EnterPurpose中はCurrentPurposeが読める()
    {
        Assert.Null(LlmCallScope.CurrentPurpose);
        using (LlmCallScope.EnterPurpose("chat"))
        {
            Assert.Equal("chat", LlmCallScope.CurrentPurpose);
        }
        Assert.Null(LlmCallScope.CurrentPurpose);
    }

    [Fact]
    public void ネスト2段でDisposeにより直前値へ戻る()
    {
        using (LlmCallScope.EnterPurpose("outer"))
        {
            Assert.Equal("outer", LlmCallScope.CurrentPurpose);
            using (LlmCallScope.EnterPurpose("inner"))
            {
                Assert.Equal("inner", LlmCallScope.CurrentPurpose);
            }
            Assert.Equal("outer", LlmCallScope.CurrentPurpose);
        }
        Assert.Null(LlmCallScope.CurrentPurpose);
    }

    [Fact]
    public async Task awaitを跨いで流れる()
    {
        using (LlmCallScope.EnterPurpose("chat"))
        {
            await Task.Delay(1);
            Assert.Equal("chat", LlmCallScope.CurrentPurpose);
            await Task.Yield();
            Assert.Equal("chat", LlmCallScope.CurrentPurpose);
        }
    }
}
