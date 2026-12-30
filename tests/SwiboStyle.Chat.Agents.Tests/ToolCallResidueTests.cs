namespace SwiboStyle.Chat.Agents.Tests;

public class ToolCallResidueTests
{
    private static readonly string[] Known = ["noop", "open_shelf", "read_catalog", "write_lending_entry"];
    private static readonly IReadOnlySet<string> Presented = new HashSet<string>(Known);

    [Fact]
    public void 残りかすはどの網も取らなかったJSON塊だけを返す()
    {
        const string answer = """
            まず記録するね。
            {"call": "write_lending_entry", "body": "貸出96%"}
            それから {"call": "read_hoge", "slot": "閲覧室"} を試す。
            波括弧の散文{こういうの}は対象外。
            ```python
            {"call": "read_hoge2"}
            ```
            `{"call": "read_hoge3"}` は引用。
            """;
        var claimed = ToolCallText.ScanForCensor(answer, Known);
        var residue = ToolCallText.UnclaimedJsonSpans(answer, claimed);

        var text = answer.ReplaceLineEndings("\n");
        var one = Assert.Single(residue);
        Assert.Equal("{\"call\": \"read_hoge\", \"slot\": \"閲覧室\"}", text[one.Start..one.End]);
    }

    [Fact]
    public void 残りかすはjsonフェンスの内側も配列も対象にする()
    {
        const string answer = """
            ```json
            [{"action": "read_hoge", "slot": "閲覧室"}, {"action": "read_hoge", "slot": "外"}]
            ```
            {}
            [1, 2, 3]
            {"x": {"y": 1}}
            {"temp": 21.9}
            {"x": {"y": "z"}}
            """;
        var residue = ToolCallText.UnclaimedJsonSpans(answer, []);
        var text = answer.ReplaceLineEndings("\n");
        Assert.Equal(2, residue.Count);
        Assert.StartsWith("[{\"action\"", text[residue[0].Start..residue[0].End]);
        Assert.Equal("{\"x\": {\"y\": \"z\"}}", text[residue[1].Start..residue[1].End]);
    }

    [Fact]
    public void 判定済み区間は実行せず印なしなら封印し通知の材料に残す()
    {
        const string answer = """
            見てくるね。
            {"call": "read_hoge", "slot": "閲覧室"}
            """;
        var residue = ToolCallText.UnclaimedJsonSpans(answer, []);
        var judged = residue.Select(r => new ToolCallText.JudgedSpan(r.Start, r.End, "read_hoge")).ToList();
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, null, judged);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Empty(plan.Feedback);
        var (fragment, toolName) = Assert.Single(plan.JudgedArgs);
        Assert.Contains("read_hoge", fragment);
        Assert.Equal("read_hoge", toolName);
        Assert.Equal(1, plan.JudgedCount);
        Assert.Contains("<censored exec=\"skipped\">", plan.FencedBody);
        Assert.DoesNotContain("read_hoge", plan.ProseOnly);
        Assert.Contains("見てくるね", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
    }

    [Fact]
    public void 判定済み区間はjsonフェンスの内側でも封印して告げる()
    {
        const string answer = """
            記録するね。
            ```json
            {"call": "read_hoge", "slot": "閲覧室"}
            ```
            """;
        var residue = ToolCallText.UnclaimedJsonSpans(answer, []);
        var judged = residue.Select(r => new ToolCallText.JudgedSpan(r.Start, r.End, null)).ToList();
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, null, judged);

        Assert.NotNull(plan);
        Assert.Contains("<censored exec=\"skipped\">", plan!.FencedBody);
        Assert.Single(plan.JudgedArgs);
        Assert.Equal(1, plan.SealedCount);
        Assert.Equal(0, plan.QuotedUnsealedCount);
        const string quoted = "記録するね。`{\"call\": \"read_hoge\", \"slot\": \"閲覧室\"}`";
        var inline = CensorPlan.Build(quoted, Known, Presented, TestEndStates.Instance, null,
            [new ToolCallText.JudgedSpan(quoted.IndexOf('{'), quoted.LastIndexOf('}') + 1, null)]);
        Assert.NotNull(inline);
        Assert.DoesNotContain("<censored", inline!.FencedBody);
        Assert.Equal(1, inline.QuotedUnsealedCount);
    }

    [Fact]
    public void 判定済み区間は先頭末尾の位置判定に数えない()
    {
        const string answer = """
            開けるね。
            open_shelf {"seconds": 5}
            {"call": "read_hoge", "slot": "閲覧室"}
            """;
        var claimed = ToolCallText.ScanForCensor(answer, Known);
        var residue = ToolCallText.UnclaimedJsonSpans(answer, claimed);
        var judged = residue.Select(r => new ToolCallText.JudgedSpan(r.Start, r.End, null)).ToList();
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, null, judged);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.Status == ToolStatus.Error);
    }
}

