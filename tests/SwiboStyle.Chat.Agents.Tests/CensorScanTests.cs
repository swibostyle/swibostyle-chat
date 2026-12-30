namespace SwiboStyle.Chat.Agents.Tests;

public class CensorScanTests
{
    private static readonly string[] Known = ["noop", "post_message", "write_lending_entry", "open_shelf"];

    [Fact]
    public void 正規タグの中身がコール形でも任意名タグと同じに読める()
    {
        const string inner = "read_image(slot=\"中央受付の窓口\", ts=\"2026-08-27 02:03:50\")";
        var known = new[] { "read_image" };

        var literal = Assert.Single(ToolCallText.ScanForCensor($"<tool_call>{inner}</tool_call>", known));
        var arbitrary = Assert.Single(ToolCallText.ScanForCensor($"<tool_code>{inner}</tool_code>", known));

        var lc = Assert.Single(literal.Calls!);
        var ac = Assert.Single(arbitrary.Calls!);
        Assert.Equal("read_image", lc.Name);
        Assert.Equal(ac.Name, lc.Name);
        Assert.Equal(ac.ArgumentsJson, lc.ArgumentsJson);
        Assert.Contains("中央受付の窓口", lc.ArgumentsJson);
    }

    [Fact]
    public void 正規タグのコール形が並ぶ本文は全件が読める()
    {
        var known = new[] { "read_image", "write_lending_entry", "post_message" };
        const string body = """
            まずは、ちゃんと記録に残しておくよ。

            <tool_call>read_image(slot="中央受付の窓口", ts="2026-08-27 02:03:50")</tool_call>

            <tool_call>write_lending_entry(body="予約が入った。",entry_type="record")</tool_call>

            <tool_call>post_message(body="予約が確認されました。",channel="#分館")</tool_call>
            """;

        var spans = ToolCallText.ScanForCensor(body, known);
        Assert.Equal(3, spans.Count);
        Assert.Equal(["read_image", "write_lending_entry", "post_message"],
            spans.Select(s => Assert.Single(s.Calls!).Name).ToArray());

        var plan = CensorPlan.Build(body, known, new HashSet<string>(known), TestEndStates.Instance);
        Assert.NotNull(plan);
        Assert.Equal(["read_image", "write_lending_entry", "post_message"],
            plan!.EdgeCalls.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void 正規タグのコール形が途中にあれば沈黙せず未実行を告げる()
    {
        var known = new[] { "write_lending_entry" };
        const string body = """
            記録しておくよ。

            ```
            <tool_call>write_lending_entry(body="予約が入った。",entry_type="record")</tool_call>
            ```

            以上です。
            """;

        var plan = CensorPlan.Build(body, known, new HashSet<string>(known), TestEndStates.Instance);
        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var f = Assert.Single(plan.Feedback);
        Assert.Equal("write_lending_entry", f.Name);
        Assert.Equal(SwiboStyle.Chat.Agents.ToolStatus.Error, f.Status);
        Assert.Contains("予約が入った。", f.ArgsJson);
    }

    [Fact]
    public void 壊れた入れ子でも名前を拾って沈黙しない()
    {
        var known = new[] { "noop" };
        const string body = "<tool_call><tool_call>{\"name\":\"noop\",\"arguments\":{}}</tool_call>";

        var span = Assert.Single(ToolCallText.ScanForCensor(body, known));
        Assert.Equal("noop", span.AttemptedName);

        var plan = CensorPlan.Build(body, known, new HashSet<string>(known), TestEndStates.Instance);
        Assert.NotNull(plan);
        var f = Assert.Single(plan!.Feedback);
        Assert.Equal("noop", f.Name);
    }

    [Fact]
    public void 見出しより引数つきエンベロープの素性を優先する()
    {
        var known = new[] { "noop" };
        const string body = "<tool_call>#noop\n{\"name\":\"read_hoge\",\"arguments\":{}}</tool_call>";

        var span = Assert.Single(ToolCallText.ScanForCensor(body, known));
        Assert.Equal("read_hoge", span.AttemptedName);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);

        var plan = CensorPlan.Build(body, known, new HashSet<string>(known), TestEndStates.Instance);
        var f = Assert.Single(plan!.Feedback);
        Assert.Equal("read_hoge", f.Name);
        Assert.Contains("存在しません", f.ResultText);
    }

    [Fact]
    public void 正規タグの中身の再帰は外側のタグ対予算を食わない()
    {
        var known = new[] { "noop" };
        var junk = string.Concat(Enumerable.Range(0, 16).Select(i => $"<x{i}>text</x{i}>"));
        var body = $"<tool_call>{junk}</tool_call>\n\n<tool_code>noop {{\"r\":1}}</tool_code>";

        var spans = ToolCallText.ScanForCensor(body, known);
        Assert.Equal(2, spans.Count);

        var wrapper = spans[1];
        Assert.Equal(CensorSpanKind.TagBlock, wrapper.Kind);
        Assert.Equal("noop", Assert.Single(wrapper.Calls!).Name);
        Assert.StartsWith("<tool_code>", body[wrapper.Start..wrapper.End]);
        Assert.EndsWith("</tool_code>", body[wrapper.Start..wrapper.End]);

        var plan = CensorPlan.Build(body, known, new HashSet<string>(known), TestEndStates.Instance);
        Assert.NotNull(plan);
        Assert.DoesNotContain("<tool_code>", plan!.ProseOnly);
        Assert.DoesNotContain("</tool_code>", plan.ProseOnly);
    }

    [Fact]
    public void 観測形のタグ塊は1スパンで呼び出しまで解釈される()
    {
        var content = "してるね。記録しておきます。\n\n<tool_calls>\n[\n{\"function\": \"write_lending_entry\",\n\"args\": {\"entry_type\": \"record\", \"body\": \"朝の点検を実施\"}}\n]\n</tool_calls>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);
        var call = Assert.Single(span.Calls!);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("朝の点検", call.ArgumentsJson);
        Assert.True(ToolCallText.SpanAtTail(content, spans, span));
        Assert.False(ToolCallText.SpanAtHead(content, spans, span));
        Assert.Contains("記録しておきます", content[..span.Start]);
    }

    [Fact]
    public void 未知ツールのエンベロープは名前つきで分類される()
    {
        var content = "確認するね。\n{\"name\": \"read_hoge\", \"arguments\": {\"x\": 1}}";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.Envelope, span.Kind);
        Assert.Null(span.Calls);
        Assert.Equal("read_hoge", span.AttemptedName);
        Assert.False(span.ArgsBroken);
    }

    [Fact]
    public void 散文の途中の既知名コール形はスパンになり周囲の散文は残る()
    {
        var content = "記録します: post_message {\"body\": \"報告\"} と実行しました。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.NamedCall, span.Kind);
        Assert.Equal("post_message", Assert.Single(span.Calls!).Name);
        Assert.False(ToolCallText.SpanAtHead(content, spans, span));
        Assert.False(ToolCallText.SpanAtTail(content, spans, span));
        Assert.Contains("記録します", content[..span.Start]);
        Assert.Contains("と実行しました。", content[span.End..]);
    }

    [Fact]
    public void 装飾つきコール形は装飾ごとスパンに含む()
    {
        var content = "やるね。\n🔧 noop {\"reason\": \"待機\"}";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.StartsWith("🔧", content[span.Start..span.End]);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
    }

    [Fact]
    public void 素のJSONと裸の名前は対象外()
    {
        Assert.Empty(ToolCallText.ScanForCensor("集計値は {\"visitors\": 28.7, \"loans\": 68} でした。", Known));
        Assert.Empty(ToolCallText.ScanForCensor("ここで終わり。noop", Known));
        Assert.Empty(ToolCallText.ScanForCensor("read_catalog で確認してね。", ["read_catalog"]));
    }

    [Fact]
    public void 鏡像形は末尾でだけスパンになる()
    {
        var content = "おやすみ。\n{\"reason\": \"点検完了\"}\nnoop";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TailMirror, span.Kind);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
        Assert.True(ToolCallText.SpanAtTail(content, spans, span));
    }

    [Fact]
    public void 制御トークンは行末までのマーカースパンになる()
    {
        var content = "様子を見るね。\n<|tool▁call|> なにか断片\nまた明日。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.Marker, span.Kind);
        Assert.DoesNotContain("また明日", content[span.Start..span.End]);
    }

    [Fact]
    public void マーカーは識別子の途中で切らず同じ行の既知名を拾う()
    {
        var content = "記録するね。\n（tool_call: write_lending_entry）\nまた明日。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.Marker, span.Kind);
        Assert.Equal("write_lending_entry", span.AttemptedName);
        Assert.Contains("tool_call:", content[span.Start..span.End]);
        Assert.DoesNotContain("tool_", content[..span.Start]);
        Assert.DoesNotContain("また明日", content[span.Start..span.End]);
    }

    [Fact]
    public void 構造マーカーは巻き戻さず直前の散文を巻き込まない()
    {
        var content = "record<call>abc";
        var span = Assert.Single(ToolCallText.ScanForCensor(content, Known));

        Assert.Equal("record", content[..span.Start]);
        Assert.Equal("<call>abc", content[span.Start..span.End]);
    }

    [Fact]
    public void callを含む英単語は巻き戻さず名前も拾わない()
    {
        var content = "Recall: post_message は投稿のためのツールです。";
        var span = Assert.Single(ToolCallText.ScanForCensor(content, Known));

        Assert.Null(span.AttemptedName);
        Assert.Equal("Re", content[..span.Start]);
    }

    [Fact]
    public void 既知名の無いマーカーは名前なしのままにする()
    {
        var content = "様子を見るね。\n<|tool▁call|> なにか断片";
        var spans = ToolCallText.ScanForCensor(content, Known);

        Assert.Null(Assert.Single(spans).AttemptedName);
    }

    [Fact]
    public void 引数が読めない既知名はArgsBrokenになる()
    {
        var content = "post_message {の結果を報告します}";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Null(span.Calls);
        Assert.True(span.ArgsBroken);
        Assert.Equal("post_message", span.AttemptedName);
    }

    [Fact]
    public void 文書フェンス内のエンベロープはInDocFenceが立つがスパンにはなる()
    {
        var content = "こう書くのは間違いです：\n```json\n{\"tool_calls\": [{\"function\": \"noop\", \"arguments\": {}}]}\n```\n以上。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.FencedEnvelope, span.Kind);
        Assert.NotNull(span.Calls);
    }

    [Fact]
    public void 縮退の大量スパンは全体1スパンへ畳む()
    {
        var content = string.Join("\n", Enumerable.Repeat("noop {\"r\": 1}", 20));
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(content.Length, span.End);
        Assert.Null(span.Calls);
    }

    [Fact]
    public void 橋渡し候補が複数の受理済みスパンに跨っても重なりを残さない()
    {
        var content = "前置き。<tool_calls><tool_call>a</tool_calls> 中間 <tool_calls>b</tool_call></tool_calls> 後書き。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        Assert.NotEmpty(spans);
        for (var i = 1; i < spans.Count; i++)
            Assert.True(spans[i - 1].End <= spans[i].Start, "スパンは Start 昇順・非重複の契約");
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.NotNull(plan);
        Assert.Contains("前置き。", plan!.FencedBody);
        Assert.Contains("後書き。", plan.FencedBody);
    }

    [Fact]
    public void 任意名タグ対は中身がコール形なら丸ごと1スパンになる()
    {
        var content = "待ち続けるよ😌。\n<tool_code>\nnoop{reason: \"受付は継続中\"}\n</tool_code>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);
        Assert.StartsWith("<tool_code>", content[span.Start..span.End]);
        Assert.EndsWith("</tool_code>", content[span.Start..span.End]);
        var call = Assert.Single(span.Calls!);
        Assert.Equal("noop", call.Name);
        Assert.Contains("受付は継続中", call.ArgumentsJson);
        Assert.True(ToolCallText.SpanAtTail(content, spans, span));
    }

    [Fact]
    public void 入れ子の同名タグ対は外側ごと1スパンに畳まれタグが漏れない()
    {
        var content = "了解。\n<tool_code><tool_code>noop{reason: \"x\"}</tool_code></tool_code>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);
        Assert.Equal(content.Length, span.End);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.DoesNotContain("tool_code", plan!.ProseOnly);
    }

    [Fact]
    public void 深い入れ子は上限で打ち切られ落ちずに内側のコールは捕捉される()
    {
        var depth = 40;
        var content = string.Concat(Enumerable.Repeat("<tool_code>", depth))
            + "noop {\"r\": 1}" + string.Concat(Enumerable.Repeat("</tool_code>", depth));
        var spans = ToolCallText.ScanForCensor(content, Known);

        Assert.Contains(spans, s => s.Calls is [{ Name: "noop" }]);
    }

    [Fact]
    public void 文書フェンス内のタグ対はInDocFenceが立ち実行に回らない()
    {
        var content = "こう書くのは間違い：\n```\n<tool_code>noop {\"r\": 1}</tool_code>\n```\n以上。";
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "noop" && f.Status == SwiboStyle.Chat.Agents.ToolStatus.Error);
    }

    [Fact]
    public void 引用系HTMLタグに包まれたコールは実行に回らず封印はする()
    {
        var content = "こう呼びます：\n<code>open_shelf {\"seconds\": 5}</code>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);
        Assert.True(span.InDocFence);
        Assert.True(span.Quoted);
        Assert.False(span.SealExempt);
        Assert.False(span.ExecutableInPlace);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.Status == SwiboStyle.Chat.Agents.ToolStatus.Error);
        Assert.Contains("<censored exec=\"error\">", plan.FencedBody);
        Assert.DoesNotContain("open_shelf", plan.ProseOnly);
    }

    [Fact]
    public void ハイフン入りタグ名の対も丸ごと1スパンになる()
    {
        var content = "見ておくね。\n<tool-code>noop {\"reason\": \"x\"}</tool-code>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.TagBlock, span.Kind);
        Assert.EndsWith("</tool-code>", content[span.Start..span.End]);
        Assert.Equal("noop", Assert.Single(span.Calls!).Name);
        Assert.True(ToolCallText.SpanAtTail(content, spans, span));
    }

    [Fact]
    public void 引用系タグをネストで包んでも引用保護は失われない()
    {
        var content = "例です：\n<div><code>open_shelf {\"seconds\": 5}</code></div>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.True(span.InDocFence);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.Status == SwiboStyle.Chat.Agents.ToolStatus.Error);
    }

    [Fact]
    public void タグに包まれた見出しコールはHeadingCallのまま扱われる()
    {
        var content = "<response>#noop</response>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.HeadingCall, span.Kind);
        Assert.Equal("noop", span.AttemptedName);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        var f = Assert.Single(plan!.Feedback);
        Assert.Equal(SwiboStyle.Chat.Agents.ToolStatus.Skipped, f.Status);
        Assert.Contains("見出し", f.ResultText);
        Assert.DoesNotContain("存在しません", f.ResultText);
    }

    [Fact]
    public void 引用タグとliteralタグ対の合流でも引用保護は粘着する()
    {
        var content = "例：\n<code><tool_call>{\"name\": \"open_shelf\", \"arguments\": {\"seconds\": 5}}</tool_call></code>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.True(span.InDocFence);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.Empty(plan!.EdgeCalls);
    }

    [Fact]
    public void 引用タグ入りエンベロープの包みは引数不正でなく読めた呼び出しとして扱われる()
    {
        var content = "<div><code>{\"name\": \"noop\", \"arguments\": {}}</code></div>";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.True(span.InDocFence);
        Assert.NotNull(span.Calls);
        var plan = CensorPlan.Build(content, Known, new HashSet<string>(Known), TestEndStates.Instance);
        Assert.Empty(plan!.EdgeCalls);
        var f = Assert.Single(plan.Feedback);
        Assert.StartsWith($"【{CensorPlan.FailedLabel}】", f.ResultText);
        Assert.DoesNotContain("読めなかった", f.ResultText);
        Assert.Equal("{}", f.ArgsJson);
    }

    [Fact]
    public void 散文や素のJSONを包んだ一般タグは対象外()
    {
        Assert.Empty(ToolCallText.ScanForCensor("<note>今日は晴れ。返却は夕方に。</note>", Known));
        Assert.Empty(ToolCallText.ScanForCensor("<data>{\"name\": \"辞典\", \"count\": 3}</data>", Known));
    }

    [Fact]
    public void 見出しの既知ツール名はスパンになり未知名や通常見出しは対象外()
    {
        var content = "# 本日の報告\n点検完了。\n#noop\n理由：問題なしのため。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.HeadingCall, span.Kind);
        Assert.Equal("#noop", content[span.Start..span.End]);
        Assert.Equal("noop", span.AttemptedName);
        Assert.Null(span.Calls);
        Assert.Empty(ToolCallText.ScanForCensor("# hoge\n本文", Known));
        Assert.Empty(ToolCallText.ScanForCensor("# noop の使い方について", Known));
    }

    [Fact]
    public void 連続スパンの末尾判定はチェーンを許す()
    {
        var content = "やっておくね。\nnoop {\"a\": 1}\npost_message {\"body\": \"報告\"}";
        var spans = ToolCallText.ScanForCensor(content, Known);

        Assert.Equal(2, spans.Count);
        Assert.All(spans, s => Assert.True(ToolCallText.SpanAtTail(content, spans, s)));
        Assert.All(spans, s => Assert.False(ToolCallText.SpanAtHead(content, spans, s)));
    }

    [Fact]
    public void インラインバッククオートの内側はInlineCodeが立ち外側は立たない()
    {
        var content = "気になれば `open_shelf {\"seconds\": 5}` で。\n本気なら open_shelf {\"seconds\": 5} と書く。";
        var spans = ToolCallText.ScanForCensor(content, Known);

        Assert.Equal(2, spans.Count);
        Assert.True(spans[0].InlineCode);
        Assert.True(spans[0].Quoted);
        Assert.False(spans[0].InDocFence);
        Assert.False(spans[1].InlineCode);
        Assert.False(spans[1].Quoted);
    }

    [Fact]
    public void 三連バッククオートのフェンス記号はインラインの対に数えない()
    {
        var content = "```\nopen_shelf {\"seconds\": 5}\n```";
        var spans = ToolCallText.ScanForCensor(content, Known);

        var span = Assert.Single(spans);
        Assert.False(span.InlineCode);
        Assert.False(span.InDocFence);
    }

    [Fact]
    public void 名前なしの引数JSONはArgsOnlyJsonのスパンになり位置を問わない()
    {
        var content = "提出するね。\n```json\n{\"body\": \"報告\"}\n```\nできたよ！";
        IReadOnlyList<ToolArgShape> shapes = [new("post_message", new HashSet<string> { "body" }, new HashSet<string> { "body" })];
        var spans = ToolCallText.ScanForCensor(content, Known, shapes);

        var span = Assert.Single(spans);
        Assert.Equal(CensorSpanKind.ArgsOnlyJson, span.Kind);
        Assert.Null(span.Calls);
        Assert.Null(span.AttemptedName);
        Assert.Equal("{\"body\": \"報告\"}", content[span.Start..span.End]);
    }

    [Fact]
    public void 名前なしの引数JSONは既知名コール形やエンベロープと重なれば出てこない()
    {
        IReadOnlyList<ToolArgShape> shapes =
        [
            new("open_shelf", new HashSet<string> { "seconds" }, new HashSet<string> { "seconds" }),
            new("noop", new HashSet<string>(), new HashSet<string> { "reason" }),
        ];
        var named = ToolCallText.ScanForCensor("open_shelf {\"seconds\": 5}", Known, shapes);
        Assert.Equal(CensorSpanKind.NamedCall, Assert.Single(named).Kind);
        var envelope = ToolCallText.ScanForCensor("{\"name\": \"noop\", \"arguments\": {\"reason\": \"x\"}}", Known, shapes);
        Assert.Equal(CensorSpanKind.Envelope, Assert.Single(envelope).Kind);
    }
}

