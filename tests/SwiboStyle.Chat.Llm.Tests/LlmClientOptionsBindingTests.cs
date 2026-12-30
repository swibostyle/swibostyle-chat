using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LlmClientOptionsBindingTests
{
    [Fact]
    public void 設定が無ければコードの既定値のまま()
    {
        var services = new ServiceCollection();
        services.AddSwiboChatLlm();
        var sp = services.BuildServiceProvider();

        var options = sp.GetRequiredService<LlmClientOptions>();

        Assert.Equal(12000, options.ThinkingCharBudget);
        Assert.Equal(TimeSpan.FromSeconds(600), options.ThinkingBudget);
    }

    [Fact]
    public void 渡した節のThinkingで上書きできる()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:Llm:Thinking:ThinkingCharBudget"] = "5000",
            ["App:Llm:Thinking:ThinkingBudgetSeconds"] = "60",
        }).Build();

        var services = new ServiceCollection();
        services.AddSwiboChatLlm(config.GetSection("App:Llm"));
        var sp = services.BuildServiceProvider();

        var options = sp.GetRequiredService<LlmClientOptions>();

        Assert.Equal(5000, options.ThinkingCharBudget);
        Assert.Equal(TimeSpan.FromSeconds(60), options.ThinkingBudget);
    }
}
