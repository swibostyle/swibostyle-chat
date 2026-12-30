using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class MemoRelevanceTests
{
    private sealed record Doc(string Tag, string Body);

    private static IReadOnlyList<Doc> Select(string query, IEnumerable<Doc> docs, int k = 3) =>
        MemoRelevance.SelectTopK(query, docs, d => d.Tag, d => d.Body, k);

    [Fact]
    public void 正規化はNFKCで揺れを畳み約物を捨てる()
    {
        Assert.Equal("返却期限28日low", MemoRelevance.Normalize("返却　期限：２８日（LOW）"));
        Assert.Equal("", MemoRelevance.Normalize("、。！？…"));
        Assert.Equal("", MemoRelevance.Normalize(null));
    }

    [Fact]
    public void 語彙を共有するメモが上位に来る()
    {
        var docs = new[]
        {
            new Doc("skill/貸出の考え方", "予約が続くときの貸出は、受付の空いている時間帯に行う"),
            new Doc("skill/騒音の特定と対処", "空調や外の工事による閲覧席の苦情は騒音として扱う"),
        };
        var top = Select("A棚の予約が増えています。貸出の判断をお願いします", docs, k: 1);
        Assert.Equal("skill/貸出の考え方", Assert.Single(top).Tag);
    }

    [Fact]
    public void 語彙を共有しないメモはスコア0で選ばれない()
    {
        var docs = new[] { new Doc("skill/窓の点検", "B室の窓の鍵が緩んでいる。雨の吹き込み跡あり") };
        Assert.Empty(Select("雑誌の乱丁について教えて", docs));
    }

    [Fact]
    public void 同点はTagの序数順で決定論に割れる()
    {
        var docs = new[]
        {
            new Doc("skill/b貸出の記録", "貸出の記録を残す"),
            new Doc("skill/a貸出の記録", "貸出の記録を残す"),
        };
        var top = Select("貸出の記録", docs, k: 1);
        Assert.Equal("skill/a貸出の記録", Assert.Single(top).Tag);
    }

    [Fact]
    public void トピック名の語でも当たる()
    {
        var docs = new[] { new Doc("skill/貸出の考え方", "受付の空いている時間帯に行うのがよい") };
        Assert.Single(Select("貸出の判断をお願いします", docs));
    }

    [Fact]
    public void kが0以下または短いクエリでは何も選ばない()
    {
        var docs = new[] { new Doc("skill/x", "貸出の記録") };
        Assert.Empty(Select("貸出の記録", docs, k: 0));
        Assert.Empty(Select("本", docs));
    }
}
