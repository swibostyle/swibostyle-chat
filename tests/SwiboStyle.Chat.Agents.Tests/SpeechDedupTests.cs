using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class SpeechDedupTests
{
    private const double T = 0.6;

    [Theory]
    [InlineData("ほいっ♪ 定期点検、やってきたほい！今日も棚の様子を見てくるほい。", "ほいっ♪ 定期点検、やってきたほい！今日も棚の様子を見てくるほい。")]
    [InlineData("ほいっ♪ 定期点検、やってきたほい！今日も棚の様子を見てくるほい。", "ほいっ♪ 定期点検、やったよほい！今日も棚の様子を見てくるほい。")]
    [InlineData("ほいっ♪ 定期点検、やったよほい！今日も棚の様子を見てくるほい。", "ほいっ♪ 定期点検、また来たよほい！今日も棚の様子を見てくるほい。")]
    public void 挨拶ループの言い換え変種は言い直しとみなす(string previous, string speech)
    {
        Assert.True(SpeechDedup.IsRestatement(speech, previous, T), $"Dice={SpeechDedup.Similarity(speech, previous):F2}");
    }

    [Theory]
    [InlineData("書庫の様子を確認するね", "返却の遅れが42件まで増えていたので、10件だけ督促しておいたよ")]
    [InlineData("ほいっ♪ ちょっと棚を見てくるほい！", "ほいっ♪ 大変ほい！B室の窓の下に段ボールが1箱あるほい！")]
    [InlineData("では点検の結果をまとめるね", "本日の在庫表を作って提出しました")]
    [InlineData("ほいっ♪ 見てくるほい！", "ほいっ♪ 異常なしだったほい！")]
    public void 内容の違う発話は口癖が同じでも残す(string previous, string speech)
    {
        Assert.False(SpeechDedup.IsRestatement(speech, previous, T), $"Dice={SpeechDedup.Similarity(speech, previous):F2}");
    }

    [Fact]
    public void 初めての発話と無効化は常に通す()
    {
        Assert.False(SpeechDedup.IsRestatement("ほいっ♪ 定期点検、やってきたほい！", previous: null, T));
        Assert.False(SpeechDedup.IsRestatement("同じ本文", "同じ本文", threshold: 0));
        Assert.True(SpeechDedup.IsRestatement("同じ本文です", "同じ本文です", T));
    }

    [Fact]
    public void 三文字未満の断片は重複と呼ばない()
    {
        Assert.Equal(0, SpeechDedup.Similarity("は", "は"));
        Assert.False(SpeechDedup.IsRestatement("は", "は", T));
    }

    [Fact]
    public void 同じ呼び出しの繰り返しに添う言い換えだけを畳む()
    {
        var a = "B室の返却本が42冊あるので、10冊を棚に戻します";
        var b = "B室の返却本が42冊あるので、10冊を棚に戻しました";
        Assert.True(SpeechDedup.Similarity(a, b) >= T);
        var open = SpeechDedup.BatchSignature([("return_book", "{\"shelf\":\"B\"}")]);
        var journal = SpeechDedup.BatchSignature([("write_record", "{\"body\":\"返却\"}")]);
        Assert.False(SpeechDedup.IsRestatement(b, a, T, journal, open));
        Assert.True(SpeechDedup.IsRestatement(b, a, T, journal, journal));
        Assert.NotEqual(SpeechDedup.BatchSignature([("x", "{}"), ("y", "{}")]), SpeechDedup.BatchSignature([("y", "{}"), ("x", "{}")]));
        Assert.Equal(SpeechDedup.BatchSignature([("x", "{}"), ("y", "{}")]), SpeechDedup.BatchSignature([("x", "{}"), ("y", "{}")]));
        Assert.NotEqual(SpeechDedup.BatchSignature([("search_books", "{\"shelf\":\"A\"}")]), SpeechDedup.BatchSignature([("search_books", "{\"shelf\":\"B\"}")]));
    }

    [Fact]
    public void 数値が違う報告は同じ呼び出しでも畳まない()
    {
        var a = "返却の本は42冊でした。もう一度確認します";
        var b = "返却の本は43冊でした。もう一度確認します";
        var sig = SpeechDedup.BatchSignature([("search_books", "{\"shelf\":\"B\"}")]);
        Assert.True(SpeechDedup.Similarity(a, b) >= T);
        Assert.False(SpeechDedup.IsRestatement(b, a, T, sig, sig));
        Assert.True(SpeechDedup.IsRestatement(a, a, T, sig, sig));
        Assert.Equal(new[] { "42", "10" }, SpeechDedup.Numbers("４２冊なので10冊"));
    }

    [Fact]
    public void 引数の空白とキー順は署名を変えない()
    {
        var s1 = SpeechDedup.BatchSignature([("search_books", "{\"shelf\":\"B\",\"kind\":\"count\"}")]);
        var s2 = SpeechDedup.BatchSignature([("search_books", "{ \"kind\": \"count\", \"shelf\": \"B\" }")]);
        Assert.Equal(s1, s2);
        Assert.Equal("{\"a\":[1,{\"y\":2,\"z\":true}],\"b\":null}", SpeechDedup.CanonicalJson("{\"b\": null, \"a\": [1, {\"z\": true, \"y\": 2}]}"));
        Assert.Equal("{}", SpeechDedup.CanonicalJson(""));
        Assert.Equal("{broken", SpeechDedup.CanonicalJson("{broken"));
    }
}
