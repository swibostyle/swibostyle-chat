namespace SwiboStyle.Chat.Llm;

/// <summary>2 つのメッセージ列の最初の相違を求める。KV キャッシュは先頭から一致した分しか使えないので、相違の場所が分かれば原因を特定できる。</summary>
public static class ContextDiff
{
    /// <summary>最初の相違。Reason は role・content・removed・appended。appended は末尾のメッセージへの追記で、ほぼ安定とみなしてよい。</summary>
    public sealed record Divergence(int MessageIndex, int CharIndex, string Reason);

    /// <summary>比較用の形 (Role, Content) にする。思考・ツール呼び出し・画像など、送信される欄もすべて含める（画像は短いハッシュ）。</summary>
    public static (string Role, string Content) Canonical(LlmChatMessage m)
    {
        var hasStructured = m.ToolCalls is { Count: > 0 } || m.ToolCallId is not null || m.ToolName is not null
            || m.ImageDataUrls is { Count: > 0 } || !string.IsNullOrEmpty(m.Reasoning);
        if (!hasStructured)
            return (m.Role, m.Content ?? "");

        var sb = new System.Text.StringBuilder(m.Content ?? "");
        if (!string.IsNullOrEmpty(m.Reasoning))
            sb.Append("\n⟦think:").Append(m.Reasoning).Append('⟧');
        if (m.ToolCalls is { Count: > 0 })
            foreach (var c in m.ToolCalls)
                sb.Append("\n⟦call:").Append(c.Id).Append(':').Append(c.Name).Append(':').Append(c.ArgumentsJson).Append('⟧');
        if (m.ToolCallId is not null || m.ToolName is not null)
            sb.Append("\n⟦result:").Append(m.ToolCallId).Append(':').Append(m.ToolName).Append('⟧');
        if (m.ImageDataUrls is { Count: > 0 })
            foreach (var url in m.ImageDataUrls)
                sb.Append("\n⟦img:").Append(ShortHash(url)).Append('⟧');
        return (m.Role, sb.ToString());
    }

    /// <summary>ツール定義の比較用の形。ツール定義は文脈の先頭側に描画されるので、変われば KV キャッシュは先頭から無効になる。</summary>
    public static string CanonicalTools(IEnumerable<LlmToolSpec>? tools)
    {
        if (tools is null)
            return "";
        var sb = new System.Text.StringBuilder();
        foreach (var t in tools)
        {
            if (sb.Length > 0)
                sb.Append(' ');
            var schema = System.Text.Json.JsonSerializer.Serialize(t.ParametersSchema);
            sb.Append(t.Name).Append('#').Append(ShortHash(t.Description + "\n" + schema));
        }
        return sb.ToString();
    }

    private static string ShortHash(string value)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes.AsSpan(0, 4));
    }

    /// <summary>最初の相違を返す。next が prev の純粋な延長なら null。</summary>
    public static Divergence? FirstDivergence(
        IReadOnlyList<(string Role, string Content)> prev, IReadOnlyList<(string Role, string Content)> next)
    {
        for (var i = 0; i < prev.Count; i++)
        {
            if (i >= next.Count)
                return new Divergence(i, 0, "removed");
            if (prev[i].Role != next[i].Role)
                return new Divergence(i, 0, "role");
            if (prev[i].Content == next[i].Content)
                continue;
            var limit = Math.Min(prev[i].Content.Length, next[i].Content.Length);
            var at = 0;
            while (at < limit && prev[i].Content[at] == next[i].Content[at])
                at++;
            if (i == prev.Count - 1 && at == prev[i].Content.Length)
                return new Divergence(i, at, "appended");
            return new Divergence(i, at, "content");
        }
        return null;
    }
}
