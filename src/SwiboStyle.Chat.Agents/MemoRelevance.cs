using System.Text;

namespace SwiboStyle.Chat.Agents;

/// <summary>文字の 3-gram で、問いに関係する文書を選ぶ。</summary>
public static class MemoRelevance
{
    /// <summary>NFKC にして、文字と数字だけを小文字で残す。</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>3-gram の集合。</summary>
    public static HashSet<string> Trigrams(string normalized)
    {
        var set = new HashSet<string>();
        for (var i = 0; i + 3 <= normalized.Length; i++)
            set.Add(normalized.Substring(i, 3));
        return set;
    }

    /// <summary>query の 3-gram のうち、doc にある割合。</summary>
    public static double Containment(IReadOnlySet<string> query, IReadOnlySet<string> doc)
    {
        if (query.Count == 0)
            return 0;
        var hit = query.Count(doc.Contains);
        return (double)hit / query.Count;
    }

    /// <summary>関係の強い順に k 件を選ぶ。一つも重ならない文書は選ばず、同点は見出しの序数順にする。</summary>
    public static IReadOnlyList<T> SelectTopK<T>(
        string query, IEnumerable<T> docs, Func<T, string?> tagOf, Func<T, string?> bodyOf, int k)
    {
        if (k <= 0)
            return [];
        var q = Trigrams(Normalize(query));
        if (q.Count == 0)
            return [];
        return docs
            .Select(d => (Doc: d, Score: Containment(q, Trigrams(Normalize($"{tagOf(d)} {bodyOf(d)}")))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => tagOf(x.Doc) ?? "", StringComparer.Ordinal)
            .Take(k)
            .Select(x => x.Doc)
            .ToList();
    }
}
