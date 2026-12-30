namespace SwiboStyle.Chat.Agents.Tests;

public class CensorNameSpellingTests
{
    private static readonly string[] Known = ["noop", "check_out", "write_lending_entry"];

    [Fact]
    public void 綴り違いの既知名の擬似呼び出しを封印し正規の名前で読む()
    {
        const string text = "点検を終えました。no_op(reason=\"継続的な受付対応へ移行\")";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.IndexOf("no_op", StringComparison.Ordinal), span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 閉じない呼び出しと合流した中の正しい呼び出しは実行しない()
    {
        string[] known = ["open_shelf"];
        const string text = "open_shelf(reason=\"未完\nopen_shelf {\"minutes\":5}\nこれは説明です。";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, known));
        Assert.Equal(0, span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("open_shelf", span.AttemptedName);
    }

    [Theory]
    [InlineData("<noop reason='{\"name\":\"open_shelf\",\"arguments\":{\"minutes\":5}}'> </noop>")]
    [InlineData("check_out available.\nnoop(reason='{\"name\":\"open_shelf\",\"arguments\":{\"minutes\":5}} <tool_call>junk check_out(reason=\"unfinished</tool_call>')")]
    public void 範囲を広げた合流で中の別の呼び出しを実行しない(string text)
    {
        string[] known = ["noop", "open_shelf", "check_out"];
        Assert.DoesNotContain(ToolCallText.ScanForCensor(text, known), sp => sp.Calls?.Any(c => c.Name == "open_shelf") == true);
    }

    [Fact]
    public void 大小違いの綴りが先に出ても後の波括弧の呼び出しを拾う()
    {
        const string text = "NOOP is available.\nnoop {\"reason\":\"done\"}";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.IndexOf("noop", StringComparison.Ordinal), span.Start);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 閉じないまま終わった呼び出しは末尾まで封印し実行はしない()
    {
        const string text = "今日はここまで。noop(reason=\"継続的な受付対応に移行する";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.IndexOf("noop", StringComparison.Ordinal), span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("noop", span.AttemptedName);
    }

    [Theory]
    [InlineData("noop(笑) 今日も平和でした")]
    [InlineData("それは noop(のような感じで")]
    public void 散文の括弧は閉じない呼び出しとして封印しない(string text)
    {
        Assert.DoesNotContain(ToolCallText.ScanForCensor(text, Known), sp => sp.End == text.Length && sp.AttemptedName == "noop");
    }

    [Fact]
    public void 属性つきの既知名タグ対を中身が空白なら属性を引数として読む()
    {
        const string tag = "<noop reason=\"蔵書目録の照合と現状の確認が完了\"> </noop>";
        const string text = "安定しています。" + tag;
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.IndexOf('<'), span.Start);
        Assert.Equal(text.Length, span.End);
        var call = Assert.Single(span.Calls!);
        Assert.Equal("noop", call.Name);
        Assert.Contains("蔵書目録の照合", call.ArgumentsJson);
    }

    [Fact]
    public void 属性つきの既知名タグ対に中身があれば封印するが実行しない()
    {
        const string text = "<write_lending_entry target=\"branch\">今日は開館。辞典の背が少し傷んでいる。</write_lending_entry>";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(0, span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("write_lending_entry", span.AttemptedName);
    }

    [Fact]
    public void 未知名の属性つきタグは普通のマークアップのまま()
    {
        const string text = "<span class=\"note\">メモ</span> と <my-element data-x=\"1\"></my-element>";
        Assert.Empty(ToolCallText.ScanForCensor(text, Known));
    }
    [Theory]
    [InlineData("整理します。\n<open_shelf minutes=15 reason=\"棚が混んでいる\">", "open_shelf")]
    [InlineData("<make_request to=\"librarian\" what=\"棚の奥を見てほしい\">\nお願いします。", "make_request")]
    public void 対にならない属性つきの既知名開きタグはタグだけ封印し実行しない(string text, string name)
    {
        string[] known = ["open_shelf", "make_request"];
        var span = Assert.Single(ToolCallText.ScanForCensor(text, known));
        Assert.Equal(text.IndexOf('<'), span.Start);
        Assert.Equal(text.IndexOf('>') + 1, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal(name, span.AttemptedName);
        Assert.False(span.CoversProse);
    }

    [Fact]
    public void 閉じないまま本文が終わった属性つきの既知名開きタグは末尾まで封印する()
    {
        const string text = "記録します。\n<write_lending_entry entry_type=\"record\" body=\"【閲覧室の状況】来館28人 > 平年";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.IndexOf('<'), span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("write_lending_entry", span.AttemptedName);
        Assert.True(span.CoversProse);
    }

    [Theory]
    [InlineData("<open_shelf reason=\"a > b\" minutes=1>\n以上です", "<open_shelf reason=\"a > b\" minutes=1>")]
    [InlineData("<open_shelf reason=don't minutes=1>\n以上です", "<open_shelf reason=don't minutes=1>")]
    [InlineData("<open-shelf minutes=15>\n以上です", "<open-shelf minutes=15>")]
    public void 対にならない開きタグは引用符の外の閉じまでをタグとして封印する(string text, string tag)
    {
        string[] known = ["open_shelf"];
        var span = Assert.Single(ToolCallText.ScanForCensor(text, known));
        Assert.Equal(0, span.Start);
        Assert.Equal(tag.Length, span.End);
        Assert.Equal("open_shelf", span.AttemptedName);
        Assert.Null(span.Calls);
    }

    [Theory]
    [InlineData("<noop は使わないでおく")]
    [InlineData("A <check_out のあと> B")]
    [InlineData("<span class=\"x\">閉じ忘れ")]
    public void 属性の書き出しの無い山括弧や未知名の開きタグは封印しない(string text)
    {
        Assert.Empty(ToolCallText.ScanForCensor(text, Known));
    }

    [Fact]
    public void 属性なしの既知名タグ対に散文があれば封印するが実行しない()
    {
        const string text = "<noop>\n対応不要です♪ 今日もみんなと一緒に働けて幸せです♪\n</noop>";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(0, span.Start);
        Assert.Equal(text.Length, span.End);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("noop", span.AttemptedName);
        Assert.True(span.CoversProse);
    }

    [Fact]
    public void 属性なしの既知名タグ対の中身が空白なら引数なしの呼び出しとして読む()
    {
        const string text = "おわり。<noop> </noop>";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 属性なしのハイフン綴りの既知名タグ対は正規の名前で報告する()
    {
        const string text = "<check-out>今日はここまで</check-out>";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal("check_out", span.AttemptedName);
        Assert.True(span.ArgsBroken);
    }

    [Fact]
    public void 属性なしの未知名タグ対は普通のマークアップのまま()
    {
        Assert.Empty(ToolCallText.ScanForCensor("<b>太字</b> と <em>強調</em> と <noop-ish>x</noop-ish>", Known));
    }
}

