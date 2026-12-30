namespace SwiboStyle.Chat.Agents.Tests;

public class CensorPlanTests
{
    private static readonly string[] Names = ["noop", "post_message", "open_shelf", "write_lending_entry", "read_catalog", "make_request"];
    private static readonly IReadOnlySet<string> Presented = new HashSet<string>(Names);

    private static readonly IReadOnlyList<ToolArgShape> Shapes =
    [
        new("submit_report", new HashSet<string> { "body" }, new HashSet<string> { "body" }),
        new("post_message", new HashSet<string> { "body" }, new HashSet<string> { "body", "channel" }),
        new("open_shelf", new HashSet<string> { "seconds" }, new HashSet<string> { "seconds", "slot", "override" }),
        new("read_order_evidence", new HashSet<string> { "event_id" }, new HashSet<string> { "event_id" }),
    ];

    [Theory]
    [InlineData("説明です。\nopen_shelf {\"minutes\":5}\nnoop(reason=\"未完\nこれは説明です。")]
    [InlineData("説明です。\nopen_shelf {\"minutes\":5}\n<noop reason=\"x\">これは説明です。</noop>")]
    [InlineData("<noop reason=\"x\">これは説明です。</noop>\nopen_shelf {\"minutes\":5}\n説明です。")]
    [InlineData("説明です。\nopen_shelf {\"minutes\":5}\nno_op {これは説明です。")]
    public void 散文を含む封印の隣の途中の呼び出しは端に昇格しない(string answer)
    {
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.DoesNotContain("exec=\"ok\"", plan.FencedBody);
    }

    [Theory]
    [InlineData("整理します。\n<open_shelf minutes=15 reason=\"混雑\">")]
    [InlineData("整理します。\n<open_shelf seconds=\"60\" reason=\"混雑")]
    public void 対にならない既知名の開きタグは端でも実行せず告げる(string answer)
    {
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf");
        Assert.StartsWith("整理します。\n<censored", plan.FencedBody, StringComparison.Ordinal);
    }

    [Fact]
    public void 散文を包んだ属性なしの既知名タグ対は実行せず告げる()
    {
        var plan = CensorPlan.Build("<noop>\n対応不要です。\n</noop>", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "noop");
    }

    [Fact]
    public void 中身が空白の属性なしの既知名タグ対は端なら実行する()
    {
        var plan = CensorPlan.Build("今日はここまで。\n<noop></noop>", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Equal("noop", Assert.Single(plan!.EdgeCalls).Name);
    }

    [Fact]
    public void 壊れた記述が通知の枠を使い切っても降格した正しい呼び出しの未実行を先に告げる()
    {
        var answer = "noop(x=)\nnoop(x=)\nnoop(x=)\nnoop(x=)\nopen_shelf {\"minutes\":5}\n説明です。";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Equal(4, plan.Feedback.Count);
        var first = plan.Feedback[0];
        Assert.Equal("open_shelf", first.Name);
        Assert.Contains("\"minutes\"", first.ArgsJson);
        Assert.Contains("ほかに 1 件", plan.Feedback[^1].ResultText);
    }

    [Theory]
    [InlineData("では実行するね\n`read_catalog {\"slot\": \"a\"}`")]
    [InlineData("では実行するね\n  `read_catalog {\"slot\": \"a\"}`  \n")]
    [InlineData("では実行するね\n`read_catalog {\"slot\": \"a\"}")]
    [InlineData("では実行するね\n``read_catalog {\"slot\": \"a\"}``")]
    public void 行がバッククオートの呼び出しだけなら封印して強く告げる(string answer)
    {
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.DoesNotContain("read_catalog", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
        var f = Assert.Single(plan.Feedback);
        Assert.Equal(ToolStatus.Error, f.Status);
        Assert.Contains("バッククオートで囲まれていたため", f.ResultText);
    }

    [Theory]
    [InlineData("では`read_catalog {\"slot\": \"a\"}`するね")]
    [InlineData("気になれば `read_catalog {\"slot\": \"a\"}` で見て。")]
    [InlineData("`read_catalog {\"slot\": \"a\"}` で見てね")]
    [InlineData("では実行するね\n`read_catalog {\"slot\": \"a\"}` と `noop {\"reason\": \"x\"}`")]
    public void 文の中のバッククオートは封印せず未実行を告げる(string answer)
    {
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("`read_catalog {\"slot\": \"a\"}`", plan.ProseOnly);
        Assert.Equal(0, plan.SealedCount);
        Assert.Contains(plan.Feedback, f => f.Name == "read_catalog" && f.Status == ToolStatus.Skipped);
    }

    [Fact]
    public void 実行候補が多すぎる縮退は全部降格し未実行フィードバックで沈黙しない()
    {
        var answer = "やっておくね。\n"
            + "noop {\"r\": 1}\npost_message {\"body\": \"a\"}\nopen_shelf {\"seconds\": 5}\n"
            + "write_lending_entry {\"body\": \"b\"}\nread_catalog {\"slot\": \"c\"}";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.NotEmpty(plan.Feedback);
        Assert.All(plan.Feedback, f => Assert.Equal(ToolStatus.Skipped, f.Status));
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.ArgsJson.Contains("\"seconds\""));
        Assert.Contains("exec=\"skipped\"", plan.FencedBody);
        Assert.DoesNotContain("exec=\"ok\"", plan.FencedBody);
    }

    [Fact]
    public void マーカー混じりの既知名は沈黙せず未実行で追いラウンドを開く()
    {
        var answer = "本だね、書架にあったよ。\n"
            + "まずはこの状況を記録に残すね。\n"
            + "（tool_call: write_lending_entry）\n"
            + "次に、オーナーに確認を依頼するよ。\n"
            + "（tool_call: make_request）";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Equal(2, plan.Feedback.Count);
        Assert.All(plan.Feedback, f => Assert.Equal(ToolStatus.Skipped, f.Status));
        Assert.Contains(plan.Feedback, f => f.Name == "write_lending_entry");
        Assert.Contains(plan.Feedback, f => f.Name == "make_request");
        Assert.DoesNotContain(plan.Feedback, f => f.ResultText.Contains("存在しません"));
        Assert.DoesNotContain("tool_", plan.ProseOnly);
        Assert.Contains("記録に残すね", plan.ProseOnly);
    }

    [Fact]
    public void 既知名の無いマーカーは名前を拾わず封印のみのまま()
    {
        var plan = CensorPlan.Build("確認するね。\n（tool_call: read_hoge）", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.Feedback);
        Assert.Contains("exec=\"skipped\"", plan.FencedBody);
    }

    [Fact]
    public void 通常の末尾コールは実行に回り本文はokフェンスになる()
    {
        var plan = CensorPlan.Build("点検完了。\nnoop {\"reason\": \"done\"}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("noop", call.Name);
        Assert.Empty(plan.Feedback);
        Assert.Contains("exec=\"ok\"", plan.FencedBody);
        Assert.Equal("点検完了。", plan.ProseOnly.Trim());
    }

    [Fact]
    public void 提示外ツールの端コールは実行せず未実行になる()
    {
        var presented = new HashSet<string> { "noop" };
        var plan = CensorPlan.Build("報告するね。\npost_message {\"body\": \"x\"}", Names, presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var f = Assert.Single(plan.Feedback);
        Assert.Equal("post_message", f.Name);
        Assert.Equal(ToolStatus.Skipped, f.Status);
    }

    [Fact]
    public void 任意名タグ対の末尾コールは実行に回りタグごと封印される()
    {
        var plan = CensorPlan.Build("待ち続けるよ。\n<tool_code>\nnoop{reason: \"受付継続\"}\n</tool_code>", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("受付継続", call.ArgumentsJson);
        Assert.Empty(plan.Feedback);
        Assert.Contains("exec=\"ok\"", plan.FencedBody);
        Assert.Equal("待ち続けるよ。", plan.ProseOnly.Trim());
        Assert.DoesNotContain("tool_code", plan.ProseOnly);
    }

    [Fact]
    public void 単一キー生テキスト値のタグ塊は末尾なら実行に回り本文が失われない()
    {
        var answer = "では！ まとめますね。\n\n<call>post_message{body:@owner 全館の総括を報告します。\n本日は混雑（83%〜87%）が継続していますね}</call>";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("post_message", call.Name);
        using var args = System.Text.Json.JsonDocument.Parse(call.ArgumentsJson);
        var body = args.RootElement.GetProperty("body").GetString()!;
        Assert.Contains("全館の総括", body);
        Assert.Contains("83%〜87%", body);
        Assert.Contains("exec=\"ok\"", plan.FencedBody);
        Assert.Contains("まとめますね", plan.ProseOnly);
    }

    [Fact]
    public void 複数キーに見える生テキスト値は推測実行せずErrorで封印する()
    {
        var plan = CensorPlan.Build("開けるね。\nopen_shelf {slot: 西A, minutes: 5}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.Status == ToolStatus.Error);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void 空値の単一キーは実行せずErrorで封印する()
    {
        var plan = CensorPlan.Build("おやすみ。\nnoop {reason:}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void シングルクォートの第2キーも推測実行しない()
    {
        var plan = CensorPlan.Build("送るね。\npost_message {body:hello, 'channel':'#ops'}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void バッククォートの第2キーも推測実行しない()
    {
        var plan = CensorPlan.Build("送るね。\npost_message {body:hello, `channel`:#ops}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void 部分引用の値は推測実行しない()
    {
        var plan = CensorPlan.Build("送るね。\npost_message {body:\"hello\" trailing}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void 改行区切りの複数キー風生テキストも推測実行しない()
    {
        var plan = CensorPlan.Build("開けるね。\nopen_shelf {slot: 西A\nminutes: 5}", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("exec=\"error\"", plan.FencedBody);
    }

    [Fact]
    public void 見出しコールは位置を問わず実行せず未実行になり散文引数は残る()
    {
        var names = new[] { "noop", "check_out" };
        var plan = CensorPlan.Build("#check_out\nreason: 定期点検および締めの報告を完了した。", names, new HashSet<string>(names), TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var f = Assert.Single(plan.Feedback);
        Assert.Equal("check_out", f.Name);
        Assert.Equal(ToolStatus.Skipped, f.Status);
        Assert.Contains("見出し", f.ResultText);
        Assert.Contains("exec=\"skipped\"", plan.FencedBody);
        Assert.Contains("reason: 定期点検", plan.ProseOnly);
        Assert.DoesNotContain("check_out", plan.ProseOnly);
    }

    [Fact]
    public void 見出しコールだけの本文は散文なしの計画になる()
    {
        var plan = CensorPlan.Build("#noop", Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var f = Assert.Single(plan.Feedback);
        Assert.Equal("noop", f.Name);
        Assert.Equal(ToolStatus.Skipped, f.Status);
        Assert.True(string.IsNullOrWhiteSpace(plan.ProseOnly));
        Assert.Contains("exec=\"skipped\"", plan.FencedBody);
    }

    [Fact]
    public void スパンが無ければ計画はnull()
    {
        Assert.Null(CensorPlan.Build("集計値は {\"visitors\": 28.7} でした。", Names, Presented, TestEndStates.Instance));
    }

    [Fact]
    public void 記録由来のフェンスはモデル向け描画で中身ごと消える()
    {
        var body = $"今日の記録。{CensoredFence.Wrap("noop {}", FenceExec.Skipped)}以上。";

        var forModel = CensoredFence.RemoveForModel(body);
        Assert.Contains("今日の記録。", forModel);
        Assert.Contains("以上。", forModel);
        Assert.DoesNotContain("noop", forModel);
        Assert.DoesNotContain("censored", forModel);
    }

    [Fact]
    public void 名前なしの引数JSONは実行せず材料だけ残しフェンス内なら封印する()
    {
        var answer = "はい！今、提出します！\n\n```json\n{\n \"body\": \"【2026-09-15 本日の締め】本日は大混雑。\"\n}\n```\n\nこれでバッチリ提出できたよ！";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Empty(plan.Feedback);
        var args = Assert.Single(plan.NamelessArgs);
        Assert.Contains("本日の締め", args);
        Assert.Contains("<censored exec=\"skipped\">", plan.FencedBody);
        Assert.DoesNotContain("本日の締め", plan.ProseOnly);
        Assert.Contains("これでバッチリ提出できたよ", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
        Assert.Equal(1, plan.SpanCount);
        Assert.Equal(1, plan.NamelessSealedCount);
    }

    [Fact]
    public void 名前なし引数JSONは登録ツールの引数の形に成立しないものや文書フェンスを巻き添えにしない()
    {
        Assert.Null(CensorPlan.Build("集計値：\n```json\n{\"visitors\": 26.19, \"loans\": 86.56}\n```", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("返却：{\"name\": \"辞典\", \"count\": 3}", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("集計値：{\"来館\": \"26.19\"}", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("{\"slot\": \"閲覧室\"}", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("{\"body\": \"a\", \"priority\": 1}", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("例：\n```python\n{\"body\": \"x\"}\n```", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("おわり {}", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("{\"body\": \"x\"}", Names, Presented, TestEndStates.Instance));
        var numeric = CensorPlan.Build("証拠を見るね。\n{\"event_id\": 712}\n以上。", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Single(numeric!.NamelessArgs);
    }

    [Fact]
    public void 名前つきの形と重なれば名前なしの網は出てこない()
    {
        var plan = CensorPlan.Build("やるね。\npost_message {\"body\": \"a\"}", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(plan);
        Assert.Single(plan!.EdgeCalls);
        Assert.Empty(plan.NamelessArgs);
        var env = CensorPlan.Build("やるね。\n{\"name\": \"read_hoge\", \"arguments\": {\"body\": \"a\"}}", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(env);
        Assert.Empty(env!.NamelessArgs);
        Assert.Contains(env.Feedback, f => f.Name == "read_hoge");
    }

    [Fact]
    public void 名前なし引数JSONは大量でも本文を丸ごと封印しない()
    {
        var sb = new System.Text.StringBuilder("いろいろ書くね。\n");
        for (var i = 0; i < 10; i++)
            sb.Append($"{{\"body\": \"x{i}\"}}\n");
        var plan = CensorPlan.Build(sb.ToString(), Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(plan);
        Assert.DoesNotContain("<censored", plan!.FencedBody);
        Assert.NotEmpty(plan.NamelessArgs);
        Assert.Equal(10, plan.NamelessCount);
        Assert.True(plan.NamelessArgs.Count < plan.NamelessCount);
        Assert.Equal(plan.SpanCount, plan.SealedCount + plan.QuotedUnsealedCount + plan.NamelessCount);
    }

    [Fact]
    public void 配列の要素は名前なし引数JSONに数えない()
    {
        Assert.Null(CensorPlan.Build("結果: [{\"body\": \"本文\"}]", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("結果:\n[\n  {\"body\": \"a\"},\n  {\"body\": \"b\"}\n]", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("結果:\n[\n/* item */\n{\"body\": \"本文\"}\n]", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Null(CensorPlan.Build("結果: [ // 1件目\n  {\"body\": \"本文\"}\n]", Names, Presented, TestEndStates.Instance, Shapes));
        Assert.Single(CensorPlan.Build("[TODO 未完了\n{\"body\": \"本文\"}", Names, Presented, TestEndStates.Instance, Shapes)!.NamelessArgs);
        Assert.Single(CensorPlan.Build("[資料](http://x) を見て\n{\"body\": \"本文\"}", Names, Presented, TestEndStates.Instance, Shapes)!.NamelessArgs);
        Assert.Single(CensorPlan.Build("{\"body\": \"配列 [ の話\"}", Names, Presented, TestEndStates.Instance, Shapes)!.NamelessArgs);
        Assert.Single(CensorPlan.Build("結果: {\"body\": \"本文\"}", Names, Presented, TestEndStates.Instance, Shapes)!.NamelessArgs);
    }

    [Fact]
    public void 二重バッククオートの引用も封印せず閉じが無くても実行しない()
    {
        var closed = CensorPlan.Build("こう呼ぶよ：``open_shelf {\"seconds\": 5}`` ね。", Names, Presented, TestEndStates.Instance);
        Assert.NotNull(closed);
        Assert.Empty(closed!.EdgeCalls);
        Assert.DoesNotContain("<censored", closed.FencedBody);
        var open = CensorPlan.Build("点検完了だよ。\n``open_shelf {\"seconds\": 5}", Names, Presented, TestEndStates.Instance);
        Assert.NotNull(open);
        Assert.Empty(open!.EdgeCalls);
        Assert.Contains(open.Feedback, f => f.Name == "open_shelf" && f.Status == ToolStatus.Error);
        Assert.Contains("<censored", open.FencedBody);
        var fenced = CensorPlan.Build("やるね。\n```\nnoop {\"reason\": \"x\"}\n```\n以上。", Names, Presented, TestEndStates.Instance);
        Assert.Contains("<censored exec=\"error\">", fenced!.FencedBody);
    }

    [Fact]
    public void バッククオート列は長さごとに対応付けて引用を判定する()
    {
        var inner = CensorPlan.Build("例：``a ` open_shelf {\"seconds\": 5}`` を見て。", Names, Presented, TestEndStates.Instance);
        Assert.NotNull(inner);
        Assert.Empty(inner!.EdgeCalls);
        Assert.DoesNotContain("<censored", inner.FencedBody);
        Assert.Contains("open_shelf", inner.ProseOnly);
        var after = CensorPlan.Build("`x` のあとで open_shelf {\"seconds\": 5} と書く。", Names, Presented, TestEndStates.Instance);
        Assert.Contains("<censored exec=\"error\">", after!.FencedBody);
        var unclosed = CensorPlan.Build("見て：``open_shelf {\"seconds\": 5}` ね。", Names, Presented, TestEndStates.Instance);
        Assert.Empty(unclosed!.EdgeCalls);
        Assert.DoesNotContain("<censored", unclosed.FencedBody);
    }

    [Fact]
    public void インラインバッククオートの既知コールは封印せず未実行フィードバックだけ出す()
    {
        string[] names = ["read_order_evidence", "noop"];
        var answer = "問題ないと判断したよ。@clerk、気になれば `read_order_evidence(event_id=570)` で証拠の記録を改めて見てみて。\n引き続き待ってるよ。";
        var plan = CensorPlan.Build(answer, names, new HashSet<string>(names), TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("read_order_evidence", fb.Name);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
        Assert.DoesNotContain("<censored", plan.FencedBody);
        Assert.Contains("`read_order_evidence(event_id=570)`", plan.FencedBody);
        Assert.Contains("read_order_evidence(event_id=570)", plan.ProseOnly);
        Assert.Equal(0, plan.SealedCount);
    }

    [Fact]
    public void 言語タグ付きフェンス内の既知コールは封印し実行せず失敗した実行として告げる()
    {
        var answer = "こう呼ぶといいよ：\n```python\nopen_shelf(seconds=5)\n```";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("open_shelf", fb.Name);
        Assert.Equal(ToolStatus.Error, fb.Status);
        Assert.StartsWith($"【{CensorPlan.FailedLabel}】", fb.ResultText);
        Assert.Contains("文書例のフェンス", fb.ResultText);
        Assert.Contains("書架はまだ開いていません", fb.ResultText);
        Assert.Contains("<censored exec=\"error\">", plan.FencedBody);
        Assert.DoesNotContain("open_shelf", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
        Assert.Equal(0, plan.QuotedUnsealedCount);
    }

    [Fact]
    public void 印の無い裸の途中コールは従来どおり封印する()
    {
        var answer = "確認したよ。\nopen_shelf {\"seconds\": 30}\nと思ったけど、まずは様子を見るね。";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Contains("<censored exec=\"error\">", plan!.FencedBody);
        Assert.DoesNotContain("open_shelf", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
    }

    [Fact]
    public void バッククオートだけの行の末尾コールは実行されず封印して強く告げる()
    {
        var answer = "点検完了だよ。\n`noop {\"reason\": \"点検完了\"}`";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "noop" && f.Status == ToolStatus.Error && f.ResultText.Contains("バッククオートで囲まれていたため"));
        Assert.Contains("<censored", plan.FencedBody);
        Assert.Equal(1, plan.SealedCount);
    }

    [Fact]
    public void 閉じの無いバッククオートの末尾コールも実行しない()
    {
        var answer = "点検完了だよ。\n`open_shelf {\"seconds\": 5}";
        var plan = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains(plan.Feedback, f => f.Name == "open_shelf" && f.Status == ToolStatus.Error);
        Assert.Contains("<censored", plan.FencedBody);
    }

    [Fact]
    public void 名前なし引数JSONは途中コールを末尾へ昇格させない()
    {
        var answer = "了解しました。\nopen_shelf {\"seconds\": 30}\n\n{\"body\": \"報告です\"}";
        var without = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance);
        var with = CensorPlan.Build(answer, Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(without!.EdgeCalls);
        Assert.Empty(with!.EdgeCalls);
        Assert.Contains(with.Feedback, f => f.Name == "open_shelf" && f.Status == ToolStatus.Error);
        Assert.Single(with.NamelessArgs);
        var head = CensorPlan.Build("{\"body\": \"報告です\"}\nopen_shelf {\"seconds\": 30}\nと思ったけどやめる。", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(head!.EdgeCalls);
    }

    [Fact]
    public void jsonフェンスの完全なエンベロープは末尾なら実行しokで封印する()
    {
        string[] names = ["submit_report", "noop"];
        var answer = "まとめを提出するね。\n```json\n{\"name\": \"submit_report\", \"arguments\": {\"body\": \"【本日のまとめ】問題なし\"}}\n```";
        var plan = CensorPlan.Build(answer, names, new HashSet<string>(names), TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        var call = Assert.Single(plan!.EdgeCalls);
        Assert.Equal("submit_report", call.Name);
        Assert.Contains("問題なし", call.ArgumentsJson);
        Assert.Empty(plan.Feedback);
        Assert.Contains("<censored exec=\"ok\">", plan.FencedBody);
        Assert.Equal("まとめを提出するね。", plan.ProseOnly.Trim());
        var head = CensorPlan.Build("```json\n{\"name\": \"noop\", \"arguments\": {}}\n```\n以上だよ。", names, new HashSet<string>(names), TestEndStates.Instance, Shapes);
        Assert.Single(head!.EdgeCalls);
    }

    [Fact]
    public void jsonフェンスでも途中に置かれた完全なエンベロープは実行せず終状態つきで強く告げ封印する()
    {
        string[] names = ["submit_report", "noop"];
        var answer = "提出するね。\n```json\n{\"name\": \"submit_report\", \"arguments\": {\"body\": \"まとめ\"}}\n```\nこれで提出できたよ！";
        var plan = CensorPlan.Build(answer, names, new HashSet<string>(names), TestEndStates.Instance, Shapes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal("submit_report", fb.Name);
        Assert.Equal(ToolStatus.Error, fb.Status);
        Assert.StartsWith("【エラー・未実行】submit_report は実行されませんでした", fb.ResultText);
        Assert.Contains("本文の途中", fb.ResultText);
        Assert.Contains("報告はまだ提出されていません", fb.ResultText);
        Assert.Contains("tool_calls で submit_report を呼び出してください", fb.ResultText);
        Assert.Contains("noop", fb.ResultText);
        Assert.Contains("\"body\"", fb.ArgsJson);
        Assert.Contains("<censored exec=\"error\">", plan.FencedBody);
        Assert.DoesNotContain("submit_report", plan.ProseOnly);
        Assert.Equal(1, plan.SealedCount);
    }

    [Fact]
    public void jsonフェンスの中でもXML風タグ塊や裸コール形は実行せず封印する()
    {
        var tag = CensorPlan.Build("やるね。\n```json\n<tool_call>{\"name\": \"noop\", \"arguments\": {}}</tool_call>\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(tag);
        Assert.Empty(tag!.EdgeCalls);
        Assert.Contains("<censored", tag.FencedBody);
        var bare = CensorPlan.Build("やるね。\n```json\nnoop {\"reason\": \"x\"}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(bare);
        Assert.Empty(bare!.EdgeCalls);
        Assert.Contains("<censored", bare.FencedBody);
        var xml = CensorPlan.Build("やるね。\n```xml\n<tool_call>{\"name\": \"noop\", \"arguments\": {}}</tool_call>\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(xml!.EdgeCalls);
        Assert.Contains("<censored", xml.FencedBody);
    }

    [Fact]
    public void jsonフェンスの空引数エンベロープは本番相当の形の台帳でも実行される()
    {
        IReadOnlyList<ToolArgShape> real =
        [
            new("noop", new HashSet<string>(), new HashSet<string> { "reason" }),
            new("read_catalog", new HashSet<string>(), new HashSet<string> { "slot", "kind" }),
            new("open_shelf", new HashSet<string> { "seconds" }, new HashSet<string> { "seconds", "slot", "override" }),
        ];
        var noop = CensorPlan.Build("おわり。\n```json\n{\"name\": \"noop\", \"arguments\": {}}\n```", Names, Presented, TestEndStates.Instance, real);
        Assert.Single(noop!.EdgeCalls);
        var read = CensorPlan.Build("見るね。\n```json\n{\"name\": \"read_catalog\", \"arguments\": {}}\n```", Names, Presented, TestEndStates.Instance, real);
        Assert.Single(read!.EdgeCalls);
        var gate = CensorPlan.Build("開けるね。\n```json\n{\"name\": \"open_shelf\", \"arguments\": {}}\n```", Names, Presented, TestEndStates.Instance, real);
        Assert.Empty(gate!.EdgeCalls);
        Assert.Contains(gate.Feedback, f => f.ResultText.Contains("引数が形に合わない"));
        Assert.True(ToolArgShapes.Fits(real, "noop", []));
        Assert.False(ToolArgShapes.Fits(real, "open_shelf", []));
    }

    [Fact]
    public void jsonフェンスの緩い方言や引数がオブジェクトでないエンベロープは実行しない()
    {
        string[] names = ["pause_schedule", "clear_notice", "noop"];
        var presented = new HashSet<string>(names);
        var loose = CensorPlan.Build("止めるね。\n```json\ntool_calls: [{\"name\": \"pause_schedule\", \"arguments\": {}}]\n```", names, presented, TestEndStates.Instance);
        Assert.NotNull(loose);
        Assert.Empty(loose!.EdgeCalls);
        Assert.Contains(loose.Feedback, f => f.Name == "pause_schedule" && f.ResultText.Contains("厳密な JSON"));
        Assert.Contains("<censored", loose.FencedBody);
        var nullArgs = CensorPlan.Build("消すね。\n```json\n{\"name\": \"clear_notice\", \"arguments\": null}\n```", names, presented, TestEndStates.Instance);
        Assert.Empty(nullArgs?.EdgeCalls ?? []);
        var arrayArgs = CensorPlan.Build("消すね。\n```json\n{\"name\": \"clear_notice\", \"arguments\": []}\n```", names, presented, TestEndStates.Instance);
        Assert.Empty(arrayArgs?.EdgeCalls ?? []);
        Assert.Single(CensorPlan.Build("消すね。\n```json\n{\"name\": \"clear_notice\", \"arguments\": {}}\n```", names, presented, TestEndStates.Instance)!.EdgeCalls);
        Assert.Single(CensorPlan.Build("消すね。\n```json\n{\"tool_calls\": [{\"name\": \"clear_notice\", \"arguments\": {}}]}\n```", names, presented, TestEndStates.Instance)!.EdgeCalls);
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "[{\"name\": \"noop\", \"arguments\": {}}]"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "tool_calls: [{\"name\": \"noop\"}]"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"parameters\": 5}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "[]"));
        Assert.Equal("{\"a\": 1}\n", ToolCallText.FenceInner("```json\n{\"a\": 1}\n```"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"tool_calls\": [{\"function\": {\"name\": \"clear_notice\", \"arguments\": \"{}\"}}]}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"tool_calls\": [{\"function\": {\"name\": \"clear_notice\", \"arguments\": {}}}]}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"tool_call\": {\"name\": \"noop\", \"arguments\": []}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names,
            "{\"tool_calls\": [{\"name\": \"noop\", \"arguments\": {}}], \"tool_calls\": [{\"name\": \"clear_notice\", \"arguments\": \"{}\"}]}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"tool_calls\": {\"name\": \"noop\"}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names,
            "{\"function\": {\"function\": {\"function\": {\"function\": {\"function\": {\"function\": {\"name\": \"noop\", \"arguments\": {}}}}}}}}"));
        var wrapped = CensorPlan.Build("消すね。\n```json\n{\"tool_calls\": [{\"function\": {\"name\": \"clear_notice\", \"arguments\": \"{}\"}}]}\n```", names, presented, TestEndStates.Instance);
        Assert.Empty(wrapped?.EdgeCalls ?? []);
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"open_shelf\", \"arguments\": {\"slot\": \"north\", \"slot\": \"south\", \"seconds\": 30}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"arguments\": {\"x\": [{\"a\": 1, \"a\": 2}]}}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"open_shelf\", \"arguments\": {\"slot\": \"north\", \"seconds\": 30}}"));
        var dupArgs = CensorPlan.Build("開けるね。\n```json\n{\"name\": \"open_shelf\", \"arguments\": {\"slot\": \"north\", \"slot\": \"south\", \"seconds\": 30}}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(dupArgs?.EdgeCalls ?? []);
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"post_message\", \"body\": \"報告\", \"attach\": [{\"slot\": \"north\", \"slot\": \"south\"}]}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"open_shelf\", \"seconds\": 5, \"seconds\": 30}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"post_message\", \"body\": \"報告\", \"attach\": [{\"slot\": \"north\"}]}"));
        var dupFlat = CensorPlan.Build("開けるね。\n```json\n{\"name\": \"open_shelf\", \"seconds\": 5, \"seconds\": 30}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(dupFlat?.EdgeCalls ?? []);
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"arguments\": {}, \"tool_calls\": [{\"name\": \"clear_notice\", \"arguments\": {}}]}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"open_shelf\", \"seconds\": 5, \"arguments\": {\"seconds\": 30}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"arguments\": {}, \"parameters\": {}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"tool_name\": \"clear_notice\", \"arguments\": {}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"function\": {\"name\": \"noop\", \"arguments\": {}}, \"tool_call\": {\"name\": \"clear_notice\", \"arguments\": {}}}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"id\": \"c1\", \"type\": \"function\", \"function\": {\"name\": \"noop\", \"arguments\": {}}}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"open_shelf\", \"seconds\": 5}"));
        var mixed = CensorPlan.Build("開けるね。\n```json\n{\"name\": \"open_shelf\", \"seconds\": 5, \"arguments\": {\"seconds\": 30}}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(mixed?.EdgeCalls ?? []);
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"function\": {\"name\": \"open_shelf\", \"arguments\": {\"seconds\": 30}}, \"call\": \"noop\", \"seconds\": 5}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"tool_calls\": [{\"name\": \"noop\", \"arguments\": {}}], \"note\": \"x\"}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"index\": 0, \"id\": \"c1\", \"type\": \"function\", \"function\": {\"name\": \"noop\", \"arguments\": {}}}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{}"));
        var wrappedFlat = CensorPlan.Build("開けるね。\n```json\n{\"function\": {\"name\": \"open_shelf\", \"arguments\": {\"seconds\": 30}}, \"call\": \"noop\", \"seconds\": 5}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Empty(wrappedFlat?.EdgeCalls ?? []);
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"clear_notice\", \"call\": \"noop\"}"));
        Assert.False(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"clear_notice\", \"tool\": \"No-Op\"}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"noop\", \"reason\": \"noop\"}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"name\": \"clear_notice\", \"Reason\": \"noop\"}"));
        Assert.True(ToolCallText.IsStrictJsonEnvelope(names, "{\"call\": \"noop\", \"reason\": \"x\"}"));
        var twoNames = CensorPlan.Build("消すね。\n```json\n{\"name\": \"clear_notice\", \"call\": \"noop\"}\n```", names, presented, TestEndStates.Instance);
        Assert.Empty(twoNames?.EdgeCalls ?? []);
    }

    [Fact]
    public void 見出し方言のフィードバックにもnoopの逃げ道が付く()
    {
        var plan = CensorPlan.Build("#noop\n点検完了だよ。", Names, Presented, TestEndStates.Instance);
        Assert.NotNull(plan);
        var fb = Assert.Single(plan!.Feedback);
        Assert.Contains("noop を呼んでください", fb.ResultText);
    }

    [Fact]
    public void jsonフェンスでも引数が形に合わない値名指しは実行しない()
    {
        var plan = CensorPlan.Build("開けるね。\n```json\n{\"name\": \"open_shelf\", \"arguments\": {\"minutes\": 5}}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        Assert.Contains("<censored", plan.FencedBody);
    }

    [Fact]
    public void pythonフェンスの完全なエンベロープは末尾でも実行しない()
    {
        var plan = CensorPlan.Build("例：\n```python\n{\"name\": \"noop\", \"arguments\": {}}\n```", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal(ToolStatus.Error, fb.Status);
        Assert.Contains("文書例のフェンス", fb.ResultText);
        Assert.Contains("<censored exec=\"error\">", plan.FencedBody);
    }

    [Fact]
    public void インラインバッククオートの引用は従来どおり封印せず柔らかい文面のまま()
    {
        var plan = CensorPlan.Build("気になれば `open_shelf {\"seconds\": 5}` で試して。\n以上。", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
        Assert.StartsWith("【未実行】", fb.ResultText);
        Assert.Contains("引用・例示", fb.ResultText);
        Assert.Contains("noop", fb.ResultText);
        Assert.DoesNotContain("<censored", plan.FencedBody);
        Assert.Equal(1, plan.QuotedUnsealedCount);
    }

    [Fact]
    public void 提示外のツールの完全なエンベロープは強い文面にしない()
    {
        string[] names = ["noop", "run_js"];
        var presented = new HashSet<string> { "noop" };
        var plan = CensorPlan.Build("計算するね。\n{\"name\": \"run_js\", \"arguments\": {\"code\": \"1+1\"}}", names, presented, TestEndStates.Instance);
        Assert.NotNull(plan);
        Assert.Empty(plan!.EdgeCalls);
        var fb = Assert.Single(plan.Feedback);
        Assert.Equal(ToolStatus.Skipped, fb.Status);
    }

    [Fact]
    public void 名前なし引数JSONはフェンスの中なら封印し裸なら封印しない()
    {
        var fenced = CensorPlan.Build("提出するね。\n```json\n{\"body\": \"まとめ\"}\n```\n以上。", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.NotNull(fenced);
        Assert.Single(fenced!.NamelessArgs);
        Assert.Contains("<censored", fenced.FencedBody);
        Assert.Equal(1, fenced.SealedCount);
        Assert.Equal(0, fenced.QuotedUnsealedCount);
        var bare = CensorPlan.Build("提出するね。\n{\"body\": \"まとめ\"}\n以上。", Names, Presented, TestEndStates.Instance, Shapes);
        Assert.Single(bare!.NamelessArgs);
        Assert.DoesNotContain("<censored", bare.FencedBody);
        Assert.Equal(0, bare.SealedCount);
    }
}

