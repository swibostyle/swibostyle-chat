using System.Text;
using System.Text.Json;

namespace SwiboStyle.Chat.Agents;

/// <summary>道具の呼び出しに添えた途中の発話が、直前の言い直しかを判定する。</summary>
public static class SpeechDedup
{
    /// <summary>文字の 3-gram の Dice 係数。</summary>
    public static double Similarity(string? a, string? b)
    {
        var ta = MemoRelevance.Trigrams(MemoRelevance.Normalize(a));
        var tb = MemoRelevance.Trigrams(MemoRelevance.Normalize(b));
        if (ta.Count == 0 || tb.Count == 0)
            return 0;
        var inter = 0;
        foreach (var t in ta)
            if (tb.Contains(t))
                inter++;
        return 2.0 * inter / (ta.Count + tb.Count);
    }

    /// <summary>
    /// 言い直しとみなすか。添えた呼び出しの署名か、本文の数値が違えば、言い直しとしない。
    /// threshold が 0 以下なら常に false。
    /// </summary>
    public static bool IsRestatement(string? speech, string? previous, double threshold,
        string? batchSignature = null, string? previousBatchSignature = null)
    {
        if (threshold <= 0 || previous is null || speech is null)
            return false;
        if (batchSignature is not null || previousBatchSignature is not null)
        {
            if (!string.Equals(batchSignature, previousBatchSignature, StringComparison.Ordinal))
                return false;
        }
        if (!Numbers(speech).SequenceEqual(Numbers(previous)))
            return false;
        return Similarity(speech, previous) >= threshold;
    }

    /// <summary>本文中の数の並び（全角は半角にそろえる）。</summary>
    public static List<string> Numbers(string text)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsDigit(c)) { sb.Append(c); continue; }
            if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
        }
        if (sb.Length > 0)
            list.Add(sb.ToString());
        return list;
    }

    /// <summary>キーの順と空白をそろえた JSON。読めなければ入力のまま。</summary>
    public static string CanonicalJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "{}";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
                WriteCanonical(doc.RootElement, w);
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static void WriteCanonical(JsonElement el, Utf8JsonWriter w)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var prop in el.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    w.WritePropertyName(prop.Name);
                    WriteCanonical(prop.Value, w);
                }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in el.EnumerateArray())
                    WriteCanonical(item, w);
                w.WriteEndArray();
                break;
            default:
                el.WriteTo(w);
                break;
        }
    }

    /// <summary>一度に出した呼び出しの署名。実行の順を保つ。</summary>
    public static string BatchSignature(IEnumerable<(string Name, string ArgumentsJson)> calls)
        => string.Join("\n", calls.Select(c => $"{c.Name}({CanonicalJson(c.ArgumentsJson)})"));
}
