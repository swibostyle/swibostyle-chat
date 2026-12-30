namespace SwiboStyle.Chat.Agents;

/// <summary>道具の名前の照合。大文字と小文字、区切り（_ と -）の違いは同じ名前とみなす。</summary>
public static class ToolNameMatch
{
    /// <summary>小文字にして、区切りを除く。</summary>
    public static string Normalize(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            if (ch is '_' or '-')
                continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    /// <summary>正規化した名前で比べる比較子。登録する名前どうしは、正規化して衝突しないことを前提にする。</summary>
    public static readonly IEqualityComparer<string> Comparer = new NormalizedComparer();

    /// <summary>一致する登録名があればその綴り、無ければ書かれたまま。</summary>
    public static string Canonical(HashSet<string> known, string name)
        => known.TryGetValue(name, out var canonical) ? canonical : name;

    /// <summary>正規化した名前の Levenshtein 距離。</summary>
    public static int Distance(string a, string b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0)
            return y.Length;
        if (y.Length == 0)
            return x.Length;
        var prev = new int[y.Length + 1];
        var cur = new int[y.Length + 1];
        for (var j = 0; j <= y.Length; j++)
            prev[j] = j;
        for (var i = 1; i <= x.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= y.Length; j++)
            {
                var cost = x[i - 1] == y[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[y.Length];
    }

    /// <summary>「もしかして」を出す距離の上限。</summary>
    public const int SuggestDistance = 2;

    /// <summary>名前の長さに応じた距離の上限（短い名前は厳しくする。データの値を道具の名前に寄せないため）。</summary>
    public static int SuggestDistanceFor(string name) => Normalize(name).Length <= 5 ? 1 : SuggestDistance;

    /// <summary>「もしかして」の候補。提示にだけ使い、実行の判断には使わない。</summary>
    public static IReadOnlyList<(string Name, int Distance)> Suggest(IEnumerable<string> known, string name)
        => Nearest(known, name, SuggestDistanceFor(name));

    /// <summary>距離の上限の内で最も近い登録名をすべて返す（名前順）。</summary>
    public static IReadOnlyList<(string Name, int Distance)> Nearest(IEnumerable<string> known, string name, int maxDistance)
    {
        var best = int.MaxValue;
        var hits = new List<(string, int)>();
        foreach (var candidate in known)
        {
            var d = Distance(candidate, name);
            if (d > maxDistance || d > best)
                continue;
            if (d < best)
            {
                best = d;
                hits.Clear();
            }
            hits.Add((candidate, d));
        }
        hits.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return hits;
    }

    private sealed class NormalizedComparer : IEqualityComparer<string>
    {
        public bool Equals(string? a, string? b) => a is null ? b is null : b is not null && Normalize(a) == Normalize(b);
        public int GetHashCode(string s) => Normalize(s).GetHashCode(StringComparison.Ordinal);
    }
}
