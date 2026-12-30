namespace SwiboStyle.Chat.Agents.Tests;

public class ToolCallNameByValueTests
{
    private static readonly string[] Known = ["noop", "read_catalog", "get_latest_image", "write_lending_entry", "post_message", "open_shelf"];
    private static readonly IReadOnlySet<string> Presented = new HashSet<string>(Known);

    private static readonly IReadOnlyList<ToolArgShape> Shapes =
    [
        new("write_lending_entry", new HashSet<string> { "body" }, new HashSet<string> { "body", "entry_type", "book_ids" }),
        new("post_message", new HashSet<string> { "body" }, new HashSet<string> { "body", "channel" }),
        new("noop", new HashSet<string>(), new HashSet<string> { "reason" }),
        new("read_catalog", new HashSet<string>(), new HashSet<string> { "slot", "kind" }),
        new("get_latest_image", new HashSet<string>(), new HashSet<string> { "slot", "target" }),
        new("open_shelf", new HashSet<string> { "seconds" }, new HashSet<string> { "seconds", "slot", "override" }),
    ];

    private const string ArrayFence = """
        こんにちは、定期点検です♪ 今の状況をじっくり確認します。

        ```json
        [
         {"call": "read_catalog", "kind": "humidity", "slot": "受付窓口"},
         {"call": "get_latest_image", "slot": "閲覧室", "target": "branch"}
        ]
        ```
        """;

    [Fact]
    public void 値が既知ツール名なら綴りを問わず名前キーとして復元し残りを平坦な引数にする()
    {
        var calls = ToolCallText.TryParse(
            "{\"call\": \"write_lending_entry\", \"body\": \"【09/16 定期点検】貸出96%\", \"entry_type\": \"record\"}", Known, Shapes);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("\"body\"", call.ArgumentsJson);
        Assert.Contains("貸出96%", call.ArgumentsJson);
        Assert.Contains("\"entry_type\"", call.ArgumentsJson);
        Assert.DoesNotContain("\"call\"", call.ArgumentsJson);
    }

    [Fact]
    public void 配列で並んだ値名指しの呼び出しは全件復元する()
    {
        const string json = """
            [
             {"call": "read_catalog", "kind": "humidity", "slot": "受付窓口"},
             {"call": "get_latest_image", "slot": "閲覧室", "target": "branch"}
            ]
            """;
        var calls = ToolCallText.TryParse(json, Known, Shapes);

        Assert.Equal(["read_catalog", "get_latest_image"], calls.Select(c => c.Name).ToArray());
        Assert.Contains("受付窓口", calls[0].ArgumentsJson);
        Assert.Contains("\"target\"", calls[1].ArgumentsJson);
    }

    [Fact]
    public void 正規化一致で_no_op_は_noop_に畳まれ_reason_は引数として残る()
    {
        var calls = ToolCallText.TryParse("{\"call\": \"no_op\", \"reason\": \"疲れたため\"}", Known, Shapes);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("疲れたため", call.ArgumentsJson);
    }

    [Fact]
    public void 値で名前を取る復元は残りのキーが引数の形に成立するときだけ実行に回す()
    {
        Assert.Empty(ToolCallText.TryParse("{\"slot\": \"open_shelf\", \"duration\": 30}", Known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"next_step\": \"open_shelf\"}", Known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"call\": \"write_lending_entry\", \"entry_type\": \"record\"}", Known, Shapes));
        var ok = Assert.Single(ToolCallText.TryParse("{\"x\": \"open_shelf\", \"seconds\": 30}", Known, Shapes));
        Assert.Equal("open_shelf", ok.Name);
        Assert.Single(ToolCallText.TryParse("{\"call\": \"noop\"}", Known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"call\": \"noop\"}", Known));
        Assert.Empty(ToolCallText.TryParse("{\"call\": \"noop\", \"reason\": \"x\"}", Known));
        Assert.Single(ToolCallText.TryParse("{\"name\": \"open_shelf\", \"arguments\": {\"duration\": 30}}", Known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"call\": \"open_shelf\", \"arguments\": {\"seconds\": 5}, \"note\": \"x\"}", Known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"slot\": \"open_shelf\", \"arguments\": {\"minutes\": 5, \"unexpected\": true}}", Known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"slot\": \"open_shelf\", \"arguments\": \"not json\"}", Known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"name\": \"open_shelf\", \"arguments\": {\"minutes\": 5}}", Known, Shapes));
    }

    [Fact]
    public void 値名指しのオブジェクトでも文字列でもない器は形を確かめられないので実行しない()
    {
        string[] known = ["pause_schedule", "clear_notice", "noop", "open_shelf"];
        Assert.Empty(ToolCallText.TryParse("{\"action\": \"pause_schedule\", \"arguments\": []}", known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"action\": \"clear_notice\", \"arguments\": null}", known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"action\": \"clear_notice\", \"arguments\": 1}", known, Shapes));
        Assert.Empty(ToolCallText.TryParse("{\"call\": \"noop\", \"arguments\": true}", known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"action\": \"pause_schedule\"}", known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"call\": \"noop\", \"arguments\": {}}", known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"call\": \"open_shelf\", \"arguments\": \"{\\\"seconds\\\": 5}\"}", known, Shapes));
        Assert.Single(ToolCallText.TryParse("{\"name\": \"clear_notice\", \"arguments\": null}", known, Shapes));
    }

    [Fact]
    public void 従来経路の先頭末尾復元にも台帳が渡り値名指しが形で判定される()
    {
        var (tail, rem) = ToolCallText.TryParseTail("開けるね。\n{\"call\": \"open_shelf\", \"seconds\": 5}", Known, Shapes);
        Assert.Equal("open_shelf", Assert.Single(tail).Name);
        Assert.Equal("開けるね。", rem.Trim());
        Assert.Empty(ToolCallText.TryParseTail("開けるね。\n{\"call\": \"open_shelf\", \"seconds\": 5}", Known).Calls);
        Assert.Empty(ToolCallText.TryParseTail("開けるね。\n{\"call\": \"open_shelf\", \"minutes\": 5}", Known, Shapes).Calls);

        var (head, headRem) = ToolCallText.TryParseHeadEnvelope("{\"tool_calls\": [{\"call\": \"open_shelf\", \"seconds\": 5}]}\nそのあと点検するね。", Known, Shapes);
        Assert.Equal("open_shelf", Assert.Single(head).Name);
        Assert.Contains("点検するね", headRem);
        Assert.Empty(ToolCallText.TryParseHeadEnvelope("{\"tool_calls\": [{\"call\": \"open_shelf\", \"seconds\": 5}]}\nそのあと点検するね。", Known).Calls);
    }

    [Fact]
    public void 包みの中で形に落ちた要素の名前を主語にする()
    {
        const string answer = """
            見てから開けます。
            {"tool_calls": [{"call": "read_catalog", "slot": "閲覧室"}, {"call": "open_shelf", "slot": "閲覧室"}]}
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("open_shelf", fb.Name);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
        Assert.Contains("引数の並び: seconds*, override, slot", fb.ResultText);
    }

    [Fact]
    public void 包みの中で形に合わない値名指しも引数不読でなく形の不一致として告げる()
    {
        foreach (var answer in new[]
        {
            "開けます。\n{\"tool_calls\": [{\"call\": \"open_shelf\", \"arguments\": \"{\\\"minutes\\\": 5}\"}]}",
            "開けます。\n[{\"call\": \"open_shelf\", \"arguments\": {\"minutes\": 5}}]",
            "開けます。\n{\"function\": {\"call\": \"open_shelf\", \"minutes\": 5}}",
            "開けます。\n{\"tool_call\": {\"call\": \"open_shelf\", \"arguments\": []}}",
        })
        {
            var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);
            Assert.NotNull(plan);
            Assert.Empty(plan!.EdgeCalls);
            var fb = Assert.Single(plan.Feedback);
            Assert.Equal("open_shelf", fb.Name);
            Assert.Equal(ToolStatus.Skipped, fb.Status);
            Assert.Contains("引数の並び: seconds*, override, slot", fb.ResultText);
            Assert.DoesNotContain("JSON として読めなかった", fb.ResultText);
        }
    }

    [Fact]
    public void 明示の器の中身が形に合わない値名指しも実行せず引数の並びを添えて告げる()
    {
        const string answer = """
            開けます。
            {"slot": "open_shelf", "arguments": {"minutes": 5, "unexpected": true}}
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("open_shelf", fb.Name);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
        Assert.Contains("引数の並び: seconds*, override, slot", fb.ResultText);
    }

    [Fact]
    public void 形に合わない値名指しは実行せず既知名の未実行として引数の並びを添えて告げる()
    {
        const string answer = """
            次の一手を決めました。
            {"next_step": "open_shelf", "reason": "混んでいる"}
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("open_shelf", fb.Name);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
        Assert.Contains("引数の並び: seconds*, override, slot", fb.ResultText);
        Assert.Contains("<censored exec=\"skipped\">", plan.FencedBody);
    }

    [Fact]
    public void マーカー検閲のフィードバックは書かれたままの綴りを主語にする()
    {
        var plan = CensorPlan.Build("おやすみ。\n（tool_call: No_Op）", Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        var fb = Assert.Single(plan!.Feedback);
        Assert.Equal("No_Op", fb.Name);
        Assert.Contains("この No_Op は実行していません", fb.ResultText);
    }

    [Fact]
    public void 台帳の名前キーがあるオブジェクトは値では判定しない()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"name\": \"辞典\", \"count\": 3}", Known));
        Assert.Empty(ToolCallText.TryParse("{\"name\": \"辞典\", \"count\": 3}", Known));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"name\": \"辞典\", \"tool\": \"noop\"}", Known));
    }

    [Fact]
    public void 名前キーを持たない素のJSONに既知名の値が無ければエンベロープではない()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"slot\": \"閲覧室\", \"temp\": 21.9}", Known));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"message\": \"please call noop\"}", Known));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"data\": {\"x\": \"noop\"}}", Known));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"call\": \"noop\"}", Known));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("[{\"action\": \"read_catalog\", \"slot\": \"閲覧室\"}]", Known));
    }

    [Fact]
    public void 検閲走査はjsonフェンスの値名指しをエンベロープとして読み名前なしにも数えない()
    {
        var spans = ToolCallText.ScanForCensor(ArrayFence, Known, Shapes);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.FencedEnvelope, span.Kind);
        Assert.NotNull(span.Calls);
        Assert.Equal(["read_catalog", "get_latest_image"], span.Calls!.Select(c => c.Name).ToArray());
        Assert.True(span.Quoted);
    }

    [Fact]
    public void 処遇計画はjsonフェンスの値名指しを末尾なら実行し名前なしには数えない()
    {
        const string answer = """
            この状況を、改めて記録にきちんと残します。

            ```json
            {
              "call": "write_lending_entry",
              "body": "【09/16 定期点検】貸出96%（⚠延滞中）。休館注意。"
            }
            ```
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("貸出96%", call.ArgumentsJson);
        Assert.Empty(plan.Feedback);
        Assert.Empty(plan.NamelessArgs);
        Assert.Equal(0, plan.NamelessCount);
        Assert.Contains("<censored exec=\"ok\">", plan.FencedBody);
    }

    [Fact]
    public void 処遇計画は末尾の裸の値名指しを実行に回す()
    {
        const string answer = """
            この状況を、改めて記録にきちんと残します。
            {"call": "write_lending_entry", "body": "【09/16 定期点検】貸出96%（⚠延滞中）。休館注意。"}
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("貸出96%", call.ArgumentsJson);
        Assert.Empty(plan.Feedback);
        Assert.Contains("exec=\"ok\"", plan.FencedBody);
    }

    [Fact]
    public void 途中に置かれた値名指しは実行せず名前つきで未実行を告げる()
    {
        const string answer = """
            まず記録します。
            {"call": "write_lending_entry", "body": "貸出96%"}
            そのあと画像を見に行きます。
            """;
        var plan = CensorPlan.Build(answer, Known, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("write_lending_entry", fb.Name);
        Assert.Equal(ToolStatus.Error, fb.Status);
        Assert.Contains("貸出記録にはまだ記帳されていません", fb.ResultText);
        Assert.Contains("貸出96%", fb.ArgsJson);
    }

    [Fact]
    public void 名前を値で取っても引数オブジェクトが明示されていればそれを使う()
    {
        var calls = ToolCallText.TryParse(
            "{\"call\": \"post_message\", \"arguments\": {\"body\": \"x\"}, \"extra\": 1}", Known, Shapes);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        Assert.Contains("\"body\"", call.ArgumentsJson);
        Assert.DoesNotContain("\"extra\"", call.ArgumentsJson);
    }

    [Fact]
    public void 既知名の綴りは大小と区切りを無視して照合する()
    {
        Assert.Equal("noop", ToolNameMatch.Normalize("No_Op"));
        Assert.Equal("readcatalog", ToolNameMatch.Normalize("read-catalog"));
        Assert.Equal("", ToolNameMatch.Normalize("  "));

        var known = new HashSet<string>(Known, ToolNameMatch.Comparer);
        Assert.Contains("NO-OP", known);
        Assert.Equal("noop", ToolNameMatch.Canonical(known, "no_op"));
        Assert.Equal("read_hoge", ToolNameMatch.Canonical(known, "read_hoge"));
        Assert.DoesNotContain("nop", known);
    }

    [Fact]
    public void 編集距離は正規化後に測り同距離の候補は全部返す()
    {
        Assert.Equal(0, ToolNameMatch.Distance("no_op", "noop"));
        Assert.Equal(2, ToolNameMatch.Distance("open_shefl", "open_shelf"));
        Assert.Equal(1, ToolNameMatch.Distance("nop", "noop"));

        var nearest = ToolNameMatch.Nearest(["noop", "read_catalog", "post_message"], "nop", maxDistance: 2);
        Assert.Equal(["noop"], nearest.Select(n => n.Name).ToArray());
        Assert.Equal(1, nearest[0].Distance);

        Assert.Empty(ToolNameMatch.Nearest(["post_message"], "noop", maxDistance: 2));
        var tie = ToolNameMatch.Nearest(["read_catalo", "read_batalog"], "read_catalog", maxDistance: 2);
        Assert.Equal(2, tie.Count);
    }
}

