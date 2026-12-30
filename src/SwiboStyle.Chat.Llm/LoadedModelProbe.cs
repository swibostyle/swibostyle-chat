using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

[assembly: InternalsVisibleTo("SwiboStyle.Chat.Llm.Tests")]

namespace SwiboStyle.Chat.Llm;

/// <summary>プロバイダがいまロードしているモデル名を返す。取れなければ空。</summary>
public interface ILoadedModelProbe
{
    /// <summary>ロード済みのモデル名の一覧。</summary>
    Task<IReadOnlySet<string>> GetLoadedAsync(LlmProviderConfig provider, CancellationToken ct = default);
}

/// <summary>常に空を返す実装。</summary>
public sealed class NullLoadedModelProbe : ILoadedModelProbe
{
    /// <summary>共有のインスタンス。</summary>
    public static readonly NullLoadedModelProbe Instance = new();
    private static readonly IReadOnlySet<string> Empty = new HashSet<string>();
    /// <inheritdoc />
    public Task<IReadOnlySet<string>> GetLoadedAsync(LlmProviderConfig provider, CancellationToken ct = default)
        => Task.FromResult(Empty);
}

/// <summary>Ollama の <c>/api/ps</c> を使う実装。失敗は空にする。</summary>
public sealed class OllamaLoadedModelProbe(IHttpClientFactory httpFactory) : ILoadedModelProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly IReadOnlySet<string> Empty = new HashSet<string>();

    /// <inheritdoc />
    public async Task<IReadOnlySet<string>> GetLoadedAsync(LlmProviderConfig provider, CancellationToken ct = default)
    {
        if (provider.Kind != LlmProviderKind.Ollama)
            return Empty;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            var client = httpFactory.CreateClient();
            var res = await client.GetFromJsonAsync<PsResponse>(PsUrl(provider.BaseUrl), cts.Token);
            var names = res?.Models?.Select(m => m.Name).Where(n => !string.IsNullOrEmpty(n)) ?? [];
            return new HashSet<string>(names!);
        }
        catch
        {
            return Empty;
        }
    }

    /// <summary>OpenAI 互換のベース URL から Ollama の <c>/api/ps</c> の URL を作る。</summary>
    public static Uri PsUrl(string baseUrl)
    {
        var b = baseUrl.TrimEnd('/');
        if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            b = b[..^3].TrimEnd('/');
        return new Uri($"{b}/api/ps");
    }

    private sealed record PsResponse([property: JsonPropertyName("models")] List<PsModel>? Models);
    private sealed record PsModel([property: JsonPropertyName("name")] string? Name);
}
