namespace SwiboStyle.Chat.Agents.Tests;

public class CensorPlanArrayTests
{
    private static readonly string[] Names = ["noop", "read_catalog", "post_message"];
    private static readonly IReadOnlySet<string> Presented = new HashSet<string>(Names);

    private const string Noop = "{\"name\":\"noop\",\"arguments\":{}}";
    private const string Read = "{\"name\":\"read_catalog\",\"arguments\":{\"slot\":\"閲覧室\"}}";

    private static CensorPlan Build(string answer)
    {
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);
        Assert.NotNull(plan);
        return plan!;
    }

    [Theory]
    [InlineData($"[{Noop}]", "noop")]
    [InlineData($"[{Noop},{Read}]", "noop,read_catalog")]
    [InlineData($"  [\n  {Noop},\n  {Read}\n]\n", "noop,read_catalog")]
    [InlineData($"[{Noop},{Read}]\n閉架の確認をします。", "noop,read_catalog")]
    [InlineData($"閉架の確認をします。\n[{Noop},{Read}]", "noop,read_catalog")]
    public void 呼び出しの配列が端にあれば全部実行し括弧ごと封印する(string answer, string expected)
    {
        var plan = Build(answer);

        Assert.Equal(expected, string.Join(",", plan.EdgeCalls.Select(c => c.Name)));
        Assert.Empty(plan.Feedback);
        Assert.Equal(1, plan.SpanCount);
        Assert.DoesNotContain("[", plan.ProseOnly);
        Assert.DoesNotContain("]", plan.ProseOnly);
    }

    [Theory]
    [InlineData($"こう書きます。\n[{Noop},{Read}]\nという形です。")]
    [InlineData($"こう書きます。\n[{Noop}]\nという形です。")]
    public void 本文の途中の配列は実行しない(string answer)
    {
        var plan = Build(answer);

        Assert.Empty(plan.EdgeCalls);
        Assert.NotEmpty(plan.Feedback);
    }

    [Theory]
    [InlineData($"[{Noop},{{\"name\":\"misspelled_tool\",\"arguments\":{{}}}}]", 2)]
    [InlineData($"[{Noop},{{\"name\":\"noop\"}}]", 1)]
    [InlineData($"[{Noop},1]", 1)]
    [InlineData($"[{Noop},]", 1)]
    [InlineData($"[{Noop} {Read}]", 2)]
    public void 全要素が読めない配列は要素ごとのままで実行しない(string answer, int spans)
    {
        var plan = Build(answer);

        Assert.Empty(plan.EdgeCalls);
        Assert.Equal(spans, plan.SpanCount);
    }

    [Fact]
    public void 波括弧で囲まないtool_callsの扱いは変えない()
    {
        var plan = Build($"tool_calls: [{Noop},{Read}]");

        Assert.Empty(plan.EdgeCalls);
    }

    [Fact]
    public void 配列の呼び出しにも実行の上限が効く()
    {
        var four = Build($"[{string.Join(",", Enumerable.Repeat(Noop, 4))}]");
        Assert.Equal(4, four.EdgeCalls.Count);

        foreach (var count in new[] { 5, 10 })
        {
            var plan = Build($"[{string.Join(",", Enumerable.Repeat(Noop, count))}]");

            Assert.Empty(plan.EdgeCalls);
            Assert.NotEmpty(plan.Feedback);
            Assert.All(plan.Feedback, f => Assert.Equal(ToolStatus.Skipped, f.Status));
            Assert.Contains("多すぎる", plan.Feedback[0].ResultText);
        }
    }
}
