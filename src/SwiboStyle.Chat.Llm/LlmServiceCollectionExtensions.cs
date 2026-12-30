using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm;

/// <summary>LLM の層の DI の登録。</summary>
public static class LlmServiceCollectionExtensions
{
    /// <summary>
    /// レジストリ・クライアント・ルータなどを登録する。プロバイダは利用側が <see cref="LlmProviderRegistry.ReplaceAll"/> で流し込む。
    /// section には、この層の設定の節を渡す（例：<c>configuration.GetSection("SwiboChat:Llm")</c>）。
    /// 節の名前は利用側が決める。渡さなければ、コードの既定値を使う。
    /// </summary>
    public static IServiceCollection AddSwiboChatLlm(this IServiceCollection services, IConfiguration? section = null)
    {
        services.AddHttpClient();
        // モデルの読み込みや長い思考を打ち切らないように、全体のタイムアウトは無効にする
        services.AddHttpClient(LlmClientOptions.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        // TimeSpan の文字列の書式は紛らわしいので、秒数で受ける
        var llmClientOptions = new LlmClientOptions();
        var thinkingSection = section?.GetSection("Thinking");
        if (thinkingSection?["ThinkingCharBudget"] is string cb && int.TryParse(cb, out var charBudget))
            llmClientOptions.ThinkingCharBudget = charBudget;
        if (thinkingSection?["ThinkingBudgetSeconds"] is string tb && double.TryParse(tb, out var budgetSeconds))
            llmClientOptions.ThinkingBudget = TimeSpan.FromSeconds(budgetSeconds);
        var timeoutsSection = section?.GetSection("Timeouts");
        if (timeoutsSection?["FirstTokenSeconds"] is string fts && double.TryParse(fts, out var firstTokenSeconds) && firstTokenSeconds > 0)
            llmClientOptions.FirstTokenTimeout = TimeSpan.FromSeconds(firstTokenSeconds);
        if (timeoutsSection?["IdleSeconds"] is string ids && double.TryParse(ids, out var idleSeconds) && idleSeconds > 0)
            llmClientOptions.IdleTimeout = TimeSpan.FromSeconds(idleSeconds);
        services.AddSingleton(llmClientOptions);
        var wolPolicy = WolPolicy.Default;
        var wolSection = section?.GetSection("Wol");
        if (wolSection?["Attempts"] is string wolA && int.TryParse(wolA, out var wolAttempts) && wolAttempts > 0)
            wolPolicy = wolPolicy with { Attempts = wolAttempts };
        if (wolSection?["IntervalSeconds"] is string wolI && double.TryParse(wolI, out var wolIntervalSeconds) && wolIntervalSeconds > 0)
            wolPolicy = wolPolicy with { Interval = TimeSpan.FromSeconds(wolIntervalSeconds) };
        if (wolSection?["RunnerAttempts"] is string runA && int.TryParse(runA, out var runnerAttempts) && runnerAttempts > 0)
            wolPolicy = wolPolicy with { RunnerAttempts = runnerAttempts };
        if (wolSection?["RunnerIntervalSeconds"] is string runI && double.TryParse(runI, out var runnerIntervalSeconds) && runnerIntervalSeconds > 0)
            wolPolicy = wolPolicy with { RunnerInterval = TimeSpan.FromSeconds(runnerIntervalSeconds) };
        services.AddSingleton(wolPolicy);
        var runnerGrace = RunnerGracePolicy.Default;
        var runnerSection = section?.GetSection("Runner");
        if (runnerSection?["StartupGraceSeconds"] is string rg && double.TryParse(rg, out var graceSeconds) && graceSeconds > 0)
            runnerGrace = runnerGrace with { StartupGrace = TimeSpan.FromSeconds(graceSeconds) };
        if (runnerSection?["PresencePollSeconds"] is string rp && double.TryParse(rp, out var pollSeconds) && pollSeconds > 0)
            runnerGrace = runnerGrace with { PollInterval = TimeSpan.FromSeconds(pollSeconds) };
        services.AddSingleton(runnerGrace);
        services.AddSingleton(section?.GetSection("Health").Get<ProviderHealthOptions>() ?? new ProviderHealthOptions());
        services.AddSingleton<LlmProviderRegistry>();
        // Local と Runner のクライアントは任意。未登録でも HTTP の経路は動く
        services.AddSingleton<OpenAiCompatibleClient>();
        services.TryAddSingleton(new LocalFallbackPromptOptions());
        services.AddSingleton<ILlmClient>(sp =>
            new RoutingLlmClient(sp.GetRequiredService<OpenAiCompatibleClient>(), sp.GetService<ILocalLlmClient>(), sp.GetService<SwiboStyle.Chat.Llm.Runner.IRunnerLlmClient>(), sp.GetRequiredService<LocalFallbackPromptOptions>()));
        services.TryAddSingleton<ILlmBudget>(NullLlmBudget.Instance);
        services.TryAddSingleton<ILoadedModelProbe, OllamaLoadedModelProbe>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWolSender>(NullWolSender.Instance);
        services.AddSingleton<ProviderLeasePool>();
        services.AddSingleton<ProviderHealthRegistry>();
        services.AddSingleton<LlmServerStatsRegistry>();
        services.AddSingleton<LlmRouter>();
        return services;
    }
}
