namespace SwiboStyle.Chat.Agents.Tests;

public class ToolCodeBareSelfClosingTests
{
    private static readonly string[] Known = ["check_out", "noop", "write_lending_entry"];

    [Fact]
    public void 実際に出た方言はタグ対ごと1スパンで呼び出しに戻る()
    {
        const string text = "<tool_code>check_out reason=\"本日の全タスクを完了しました。お疲れ様でした。\" /></tool_code>";
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(0, span.Start);
        Assert.Equal(text.Length, span.End);
        var call = Assert.Single(span.Calls!);
        Assert.Equal("check_out", call.Name);
        Assert.Contains("お疲れ様でした", call.ArgumentsJson);
    }

    [Fact]
    public void 散文に続くタグ対だけを封印し属性なしも受ける()
    {
        const string tag = "<tool_code>noop/></tool_code>";
        var text = "今日はここまで。\n" + tag;
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal(text.Length - tag.Length, span.Start);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 既知名で属性が読めなければ試行名つきの引数不正()
    {
        var span = Assert.Single(ToolCallText.ScanForCensor("<tool_code>check_out reason=done /></tool_code>", Known));
        Assert.Null(span.Calls);
        Assert.Equal("check_out", span.AttemptedName);
        Assert.True(span.ArgsBroken);
    }

    [Fact]
    public void 未知名の中身やただのマークアップは巻き添えにしない()
    {
        Assert.Empty(ToolCallText.ScanForCensor("<span>bold text /></span>", Known));
        Assert.Empty(ToolCallText.ScanForCensor("<note>see below /></note>", Known));
    }

    [Fact]
    public void 末尾なら実行し途中なら失敗した実行と告げる()
    {
        var presented = new HashSet<string>(Known);
        const string tag = "<tool_code>check_out reason=\"お疲れ様でした\" /></tool_code>";
        var tail = CensorPlan.Build("本日の業務を終えます。\n" + tag, Known, presented, TestEndStates.Instance);
        Assert.NotNull(tail);
        Assert.Equal("check_out", Assert.Single(tail!.EdgeCalls).Name);

        var mid = CensorPlan.Build("まず手続きします。\n" + tag + "\nそれから明日の予定です。", Known, presented, TestEndStates.Instance);
        Assert.NotNull(mid);
        Assert.Empty(mid!.EdgeCalls);
        var f = Assert.Single(mid.Feedback);
        Assert.Equal("check_out", f.Name);
        Assert.Equal(ToolStatus.Error, f.Status);
        Assert.Contains("【エラー・未実行】", f.ResultText);
        Assert.DoesNotContain("<tool_code>", mid.ProseOnly);
    }

    [Theory]
    [InlineData("<tool_code>check_outX reason=\"x\" /></tool_code>")]
    [InlineData("<tool_code>check_out reason=\"x\"</tool_code>")]
    public void 近道の形でなければ自己終了タグとして読まない(string text)
    {
        Assert.DoesNotContain(ToolCallText.ScanForCensor(text, Known), sp => sp.Calls is { } c && c.Any(x => x.Name == "check_out"));
    }

    [Fact]
    public void 中身が通常の自己終了タグなら従来どおり1つだけ読む()
    {
        var spans = ToolCallText.ScanForCensor("<tool_code><check_out reason=\"x\"/></tool_code>", Known);
        Assert.Single(spans.SelectMany(sp => sp.Calls ?? []), c => c.Name == "check_out");
    }

    [Theory]
    [InlineData("<tool_code>check-out reason=\"x\" /></tool_code>")]
    [InlineData("<check-out reason=\"x\"/>")]
    public void ハイフンの綴りも既知名に正規化して読む(string text)
    {
        var span = Assert.Single(ToolCallText.ScanForCensor(text, Known));
        Assert.Equal("check_out", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 既知名でないハイフンの自己終了タグは名前を問わない検出のままにする()
    {
        Assert.False(ToolCallText.ContainsSelfClosingToolTag("<my-element />"));
        Assert.DoesNotContain(ToolCallText.ScanForCensor("<my-element />", Known), sp => sp.Calls is not null);
    }

    [Fact]
    public void 旧来のガードも本文途中のハイフン綴りの既知名タグを疑いスパンにする()
    {
        const string content = "今日はここまでです。<check-out reason=\"x\"/> また明日。";
        Assert.False(ToolCallText.ContainsSelfClosingToolTag(content));
        Assert.True(ToolCallText.ContainsSelfClosingToolTag(content, Known));
        Assert.Equal("<check-out reason=\"x\"/>", Assert.Single(ToolCallText.ExtractSuspectLines(content, Known)));
        Assert.True(ToolCallText.HasProseBeyondSuspects(content, Known));

        Assert.False(ToolCallText.HasProseBeyondSuspects("<check-out reason=\"x\"/>\n<noop/>", Known));
        Assert.False(ToolCallText.ContainsSelfClosingToolTag("見出し <my-element /> 本文", Known));
    }
}

