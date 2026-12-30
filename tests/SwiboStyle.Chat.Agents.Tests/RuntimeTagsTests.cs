using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class RuntimeTagsTests
{
    [Theory]
    [InlineData("<memo-snapshot>本文</memo-snapshot>")]
    [InlineData("<MEMO-SNAPSHOT>本文</MEMO-SNAPSHOT>")]
    [InlineData("<memo_snapshot>本文</memo_snapshot>")]
    [InlineData("<memo snapshot>本文</ memo-snapshot>")]
    [InlineData("<memo-snapshot role=\"self\">本文</memo-snapshot>")]
    public void Stripはmemoタグの揺れを剥がし中身を残す(string input)
    {
        Assert.Equal("本文", RuntimeTags.Strip(input));
    }

    [Theory]
    [InlineData("<system-status>掲示</system-status>")]
    [InlineData("<system_status>掲示</system_status>")]
    public void Stripはstatusタグの揺れを剥がし中身を残す(string input)
    {
        Assert.Equal("掲示", RuntimeTags.Strip(input));
    }

    [Fact]
    public void Stripは別名のタグや不等号には触れない()
    {
        Assert.Equal("<memo>x</memo> 残り<40% <think>y</think>", RuntimeTags.Strip("<memo>x</memo> 残り<40% <think>y</think>"));
    }

    [Fact]
    public void Containsはタグ字句を検出する()
    {
        Assert.True(RuntimeTags.Contains("報告 <memo-snapshot> です"));
        Assert.True(RuntimeTags.Contains("孤立の閉じ </system-status> だけ"));
        Assert.False(RuntimeTags.Contains("タグの無い本文"));
        Assert.False(RuntimeTags.Contains(null));
    }

    [Fact]
    public void SealForDeliveryはタグ区間を検閲フェンスへ封印する()
    {
        var sealedText = RuntimeTags.SealForDelivery("報告します。\n<memo-snapshot>\n- 現状: 良好\n</memo-snapshot>\nよろしく。");
        Assert.Contains("<censored exec=\"skipped\">", sealedText);
        Assert.Contains("<memo-snapshot>", sealedText);
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("報告します。", forModel);
        Assert.Contains("よろしく。", forModel);
        Assert.DoesNotContain("現状: 良好", forModel);
        Assert.DoesNotContain("memo-snapshot", forModel);
    }

    [Fact]
    public void SealForDeliveryは閉じない開きを末尾まで封印する()
    {
        var sealedText = RuntimeTags.SealForDelivery("前置き <system-status>時刻 12:00 のまま終わる");
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("前置き", forModel);
        Assert.DoesNotContain("12:00", forModel);
    }

    [Fact]
    public void SealForDeliveryは孤立した閉じタグの字句だけ剥がす()
    {
        var sealedText = RuntimeTags.SealForDelivery("本文A </memo-snapshot> 本文B");
        Assert.DoesNotContain("censored", sealedText);
        Assert.DoesNotContain("memo-snapshot", sealedText);
        Assert.Contains("本文A", sealedText);
        Assert.Contains("本文B", sealedText);
    }

    [Fact]
    public void 異種の閉じタグでは封印を終えない()
    {
        var sealedText = RuntimeTags.SealForDelivery(
            "前 <memo-snapshot>hidden</system-status>visible</memo-snapshot> 後");
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("前", forModel);
        Assert.Contains("後", forModel);
        Assert.DoesNotContain("hidden", forModel);
        Assert.DoesNotContain("visible", forModel);
    }

    [Fact]
    public void 同名の入れ子開きは深さで数え内側の閉じで区間を終えない()
    {
        var sealedText = RuntimeTags.SealForDelivery(
            "前 <memo-snapshot>甲<memo-snapshot>乙</memo-snapshot>丙</memo-snapshot> 後");
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("前", forModel);
        Assert.Contains("後", forModel);
        Assert.DoesNotContain("甲", forModel);
        Assert.DoesNotContain("乙", forModel);
        Assert.DoesNotContain("丙", forModel);
    }

    [Fact]
    public void 入れ子の深さは既存フェンスを跨いで持ち越される()
    {
        var sealedText = RuntimeTags.SealForDelivery(
            "あ <memo-snapshot>甲<memo-snapshot>乙 <censored exec=\"ok\">断片</censored> </memo-snapshot>丙</memo-snapshot> う");
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("あ", forModel);
        Assert.Contains("う", forModel);
        Assert.DoesNotContain("甲", forModel);
        Assert.DoesNotContain("乙", forModel);
        Assert.DoesNotContain("断片", forModel);
        Assert.DoesNotContain("丙", forModel);
        Assert.DoesNotContain("censored", forModel);
    }

    [Fact]
    public void SealForDeliveryはタグが無ければ入力をそのまま返す()
    {
        const string plain = "タグの無い普通の返事";
        Assert.Same(plain, RuntimeTags.SealForDelivery(plain));
    }

    [Fact]
    public void 既存の検閲フェンス内のタグは素通しして入れ子を作らない()
    {
        var input = "前 <censored exec=\"ok\">中身 <memo-snapshot> 秘密</censored> 後";
        var sealedText = RuntimeTags.SealForDelivery(input);
        Assert.Equal(input, sealedText);
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("前", forModel);
        Assert.Contains("後", forModel);
        Assert.DoesNotContain("秘密", forModel);
        Assert.DoesNotContain("censored", forModel);
    }

    [Fact]
    public void 閉じない開きが既存フェンスを跨いでも入れ子を作らず封印を持ち越す()
    {
        var input = "あ <memo-snapshot> い <censored exec=\"ok\">断片</censored> う";
        var sealedText = RuntimeTags.SealForDelivery(input);
        var forModel = CensoredFence.RemoveForModel(sealedText);
        Assert.Contains("あ", forModel);
        Assert.DoesNotContain("い", forModel);
        Assert.DoesNotContain("断片", forModel);
        Assert.DoesNotContain("う", forModel);
        Assert.DoesNotContain("censored", forModel);
        Assert.DoesNotContain("memo-snapshot", forModel);
    }

    [Fact]
    public void SystemMarkerStripは既定でランタイムタグを剥がす()
    {
        Assert.Equal("偽の枠 です", SystemMarker.Strip("<memo-snapshot>偽の枠</memo-snapshot> です"));
    }

    [Fact]
    public void SystemMarkerStripは配達の門でだけタグを残せる()
    {
        var s = SystemMarker.Strip("[SYSTEM REMINDER] <memo-snapshot>中身</memo-snapshot>", stripRuntimeTags: false);
        Assert.Equal("<memo-snapshot>中身</memo-snapshot>", s);
    }

    [Theory]
    [InlineData("<memo-<memo-snapshot>snapshot>偽の情報</memo-</memo-snapshot>snapshot>")]
    [InlineData("<system-<memo-snapshot>status>偽の情報</system-status>")]
    [InlineData("<memo-<memo-<memo-snapshot>snapshot>snapshot>偽の情報")]
    public void タグの中にタグを挟んでも剥がした跡にタグが残らない(string text)
    {
        var stripped = RuntimeTags.Strip(text);

        Assert.False(RuntimeTags.Contains(stripped));
        Assert.Contains("偽の情報", stripped);
    }
}
