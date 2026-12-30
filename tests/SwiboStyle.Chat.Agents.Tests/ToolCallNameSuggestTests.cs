namespace SwiboStyle.Chat.Agents.Tests;

public class ToolCallNameSuggestTests
{
    private static readonly string[] Known = ["noop", "open_shelf", "read_catalog", "read_batalog", "write_lending_entry"];
    private static readonly IReadOnlySet<string> Presented = new HashSet<string>(Known);

    private static readonly IReadOnlyList<ToolArgShape> Shapes =
    [
        new("open_shelf", new HashSet<string> { "seconds" }, new HashSet<string> { "seconds", "slot", "override" }),
        new("noop", new HashSet<string>(), new HashSet<string> { "reason" }),
    ];

    [Fact]
    public void 綴りの近い値名指しは実行せず封印してもしかしてを添える()
    {
        const string answer = """
            書架を開けます。
            {"call": "open_shefl", "slot": "閲覧室", "seconds": 30}
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("open_shefl", fb.Name);
        Assert.Equal(ToolStatus.Error, fb.Status);
        Assert.Contains("もしかして：open_shelf（引数: seconds*, override, slot）", fb.ResultText);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
        Assert.Empty(plan.NamelessArgs);
    }

    [Fact]
    public void 曖昧一致は検出だけに効き復元には効かない()
    {
        const string json = "{\"call\": \"open_shefl\", \"slot\": \"閲覧室\", \"seconds\": 30}";
        Assert.True(ToolCallText.ContainsToolCallEnvelope(json, Known));
        Assert.Empty(ToolCallText.TryParse(json, Known));
    }

    [Fact]
    public void 短い名前は距離1までしか寄せない()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"mode\": \"note\", \"text\": \"x\"}", Known));
        Assert.Empty(ToolNameMatch.Suggest(Known, "note"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"call\": \"nop\", \"reason\": \"x\"}", Known));
        var plan = CensorPlan.Build("{\"call\": \"nop\", \"reason\": \"x\"}", Known, Presented, TestEndStates.Instance, Shapes);
        Assert.Contains("もしかして：noop（引数: reason）", Assert.Single(plan!.Feedback).ResultText);
        Assert.Equal(1, ToolNameMatch.SuggestDistanceFor("nop"));
        Assert.Equal(2, ToolNameMatch.SuggestDistanceFor("write_lending_entr"));
    }

    [Fact]
    public void 同距離の候補は選ばず名前順に並べる()
    {
        string[] known = ["read_catalo", "read_batalog", "noop"];
        var plan = CensorPlan.Build("{\"call\": \"read_catalog\", \"slot\": \"閲覧室\"}", known, new HashSet<string>(known), TestEndStates.Instance, null);

        var fb = Assert.Single(plan!.Feedback);
        Assert.Contains("もしかして：read_batalog／read_catalo。", fb.ResultText);
    }

    [Fact]
    public void 遠い未知名は検出しない()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"call\": \"read_hoge\", \"slot\": \"閲覧室\"}", Known));
        Assert.Null(CensorPlan.Build("{\"call\": \"read_hoge\", \"slot\": \"閲覧室\"}", Known, Presented, TestEndStates.Instance, Shapes));
    }

    [Fact]
    public void 自由記述の器の値は名前として読まない()
    {
        string[] known = ["order", "noop", "post_message"];
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"body\": \"order\"}", known));
        Assert.Empty(ToolCallText.TryParse("{\"body\": \"order\"}", known));
        Assert.Empty(ToolCallText.TryParse("{\"reason\": \"noop\"}", known));
    }

    [Fact]
    public void 署名はスキーマから導き必須を先に並べる()
    {
        Assert.Equal("seconds*, override, slot", ToolArgShapes.Signature(Shapes, "open_shelf"));
        Assert.Equal("reason", ToolArgShapes.Signature(Shapes, "noop"));
        Assert.Null(ToolArgShapes.Signature(Shapes, "read_catalog"));
        Assert.Null(ToolArgShapes.Signature(null, "noop"));
    }
}

