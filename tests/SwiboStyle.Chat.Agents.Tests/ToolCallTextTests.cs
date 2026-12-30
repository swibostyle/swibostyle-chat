using System.Text.Json;

namespace SwiboStyle.Chat.Agents.Tests;

public class ToolCallTextTests
{
    private static readonly string[] Known = ["post_message", "read_messages", "open_shelf"];

    [Fact]
    public void Recovers_bare_name_then_json()
    {
        var calls = ToolCallText.TryParse(
            "post_message {\"body\": \"報告です\", \"channel\": \"#中央図書館\"}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        Assert.Contains("報告です", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_qwen_tool_call_tag()
    {
        var calls = ToolCallText.TryParse(
            "<tool_call>{\"name\": \"open_shelf\", \"arguments\": {\"seconds\": 30}}</tool_call>", Known);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        Assert.Contains("\"seconds\"", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_name_arguments_object()
    {
        var calls = ToolCallText.TryParse(
            "ここで呼びます: {\"name\": \"read_messages\", \"arguments\": {\"limit\": 5}}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("read_messages", call.Name);
        Assert.Contains("\"limit\"", call.ArgumentsJson);
    }

    [Fact]
    public void Arguments_as_json_string_is_unwrapped()
    {
        var calls = ToolCallText.TryParse(
            "{\"name\": \"open_shelf\", \"arguments\": \"{\\\"seconds\\\": 10}\"}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        Assert.Contains("\"seconds\"", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_gemma_tool_name_in_json_array()
    {
        var content =
            "まず確認します。\n\n```json\n[\n  {\n    \"tool_name\": \"get_latest_image\",\n    \"parameters\": { \"slot\": \"入口\" }\n  }\n]\n```";
        var calls = ToolCallText.TryParse(content, ["get_latest_image"]);

        var call = Assert.Single(calls);
        Assert.Equal("get_latest_image", call.Name);
        Assert.Contains("入口", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_gemma_tool_call_key_in_array()
    {
        var content =
            "ログに記録します。\n\n```json\n[\n  {\n    \"tool_call\": \"write_lending_entry\",\n    \"parameters\": { \"body\": \"予約を確認\", \"target\": \"branch\" }\n  }\n]\n```";
        var calls = ToolCallText.TryParse(content, ["write_lending_entry"]);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("予約を確認", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_tool_call_object_form()
    {
        var calls = ToolCallText.TryParse(
            "{\"tool_call\": {\"name\": \"read_messages\", \"arguments\": {\"limit\": 3}}}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("read_messages", call.Name);
        Assert.Contains("\"limit\"", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_openai_nested_function_form()
    {
        var calls = ToolCallText.TryParse(
            "{\"function\": {\"name\": \"read_messages\", \"arguments\": {\"limit\": 3}}}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("read_messages", call.Name);
        Assert.Contains("\"limit\"", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_tool_calls_array_wrapper_with_function_string()
    {
        var content =
            "```json\n[\n  {\n    \"tool_calls\": [\n      {\n        \"function\": \"open_shelf\",\n" +
            "        \"args\": { \"minutes\": 10, \"reason\": \"@manager の指示に基づく緊急整理\" }\n" +
            "      }\n    ]\n  }\n]\n```";
        var calls = ToolCallText.TryParse(content, Known);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        Assert.Contains("\"minutes\"", call.ArgumentsJson);
        Assert.Contains("@manager", call.ArgumentsJson);
    }

    [Fact]
    public void Recovers_angle_call_form_with_bare_keys()
    {
        var calls = ToolCallText.TryParse(
            "記録します。<call>open_shelf{minutes: 5, reason: \"混雑\"}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal(5, args.RootElement.GetProperty("minutes").GetInt32());
    }

    [Fact]
    public void Recovers_single_bare_key_with_raw_text_value()
    {
        var calls = ToolCallText.TryParse(
            "<call>post_message{body:@owner 報告します。\n混雑が継続}", Known);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("@owner 報告します。\n混雑が継続", args.RootElement.GetProperty("body").GetString());
        Assert.Contains("報告します", call.ArgumentsJson);
    }

    [Fact]
    public void Quoted_raw_value_with_newline_drops_outer_quotes()
    {
        var calls = ToolCallText.TryParse(
            "<call>post_message{body:\"1行目\n2行目\"}", Known);

        var call = Assert.Single(calls);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("1行目\n2行目", args.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void Recovers_call_colon_form()
    {
        var calls = ToolCallText.TryParse("call:open_shelf{\"minutes\": 3}", Known);
        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        Assert.Contains("\"minutes\"", call.ArgumentsJson);
    }

    [Fact]
    public void Mangled_quote_tokens_are_repaired_or_emptied()
    {
        var calls = ToolCallText.TryParse(
            "<call>open_shelf{minutes: 5, reason: <|\"|>混雑<|\"|>}<tool_call|>", Known);
        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        using var _ = JsonDocument.Parse(call.ArgumentsJson);
    }

    [Fact]
    public void Plain_answer_is_not_misdetected()
    {
        Assert.Empty(ToolCallText.TryParse("来館は23人で正常です。問題ありません。", Known));
        Assert.Empty(ToolCallText.TryParse("send_email {\"to\": \"x\"}", Known));
        Assert.Empty(ToolCallText.TryParse("post_message で報告するつもりです。", Known));
    }

    [Fact]
    public void Recovers_pythonic_call_from_incident_369()
    {
        var content =
            "はい♪ わかりました！記録しておきます♪\n"
            + "write_lending_entry(entry_type=\"memo\", body=\"【扱う図鑑の状況メモ】\\n・現状：写真により表紙はきれいで、"
            + "立派な蔵書が順調に増えている。\\n・懸念事項：予約状況より本日は最大40件まで増える予報。\", date=\"2026-07-23\", tag=\"観察\")";
        var calls = ToolCallText.TryParse(content, ["write_lending_entry"]);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("memo", args.RootElement.GetProperty("entry_type").GetString());
        Assert.Equal("2026-07-23", args.RootElement.GetProperty("date").GetString());
        Assert.Contains("最大40件", args.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void Recovers_pythonic_call_with_mixed_value_types()
    {
        var calls = ToolCallText.TryParse(
            "open_shelf(minutes=5, override=True, slot='南東の棚 (第2)', reason=\"混雑、高温のため\", note=None)", Known);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal(5, args.RootElement.GetProperty("minutes").GetInt32());
        Assert.True(args.RootElement.GetProperty("override").GetBoolean());
        Assert.Equal("南東の棚 (第2)", args.RootElement.GetProperty("slot").GetString());
        Assert.Equal(JsonValueKind.Null, args.RootElement.GetProperty("note").ValueKind);
    }

    [Fact]
    public void Recovers_pythonic_call_with_raw_newlines_in_string()
    {
        var calls = ToolCallText.TryParse(
            "post_message(body=\"1行目\n2行目\", channel=\"#中央図書館\")", Known);

        var call = Assert.Single(calls);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("1行目\n2行目", args.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void Pythonic_inline_example_is_not_executed_but_flagged()
    {
        var inline = "混雑時は `open_shelf(minutes=5)` を使ってください。";
        Assert.Empty(ToolCallText.TryParse(inline, Known));
        Assert.True(ToolCallText.ContainsPseudoCall(inline, Known));

        var punct = "記録します：write_lending_entry(entry_type=\"memo\", body=\"混雑に注意\")";
        Assert.Empty(ToolCallText.TryParse(punct, ["write_lending_entry"]));
        Assert.True(ToolCallText.ContainsPseudoCall(punct, ["write_lending_entry"]));
    }

    [Fact]
    public void Pythonic_standalone_line_in_fence_is_recovered()
    {
        var calls = ToolCallText.TryParse(
            "記録しますね。\n```tool_code\npost_message(body=\"点検完了\", channel=\"#中央図書館\")\n```", Known);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        Assert.Contains("点検完了", call.ArgumentsJson);
    }

    [Fact]
    public void Pythonic_documentation_fence_is_not_executed_but_flagged()
    {
        var doc = "使い方の例です。\n```python\nopen_shelf(minutes=5, reason=\"example\")\n```\n混雑時にどうぞ。";
        Assert.Empty(ToolCallText.TryParse(doc, Known));
        Assert.True(ToolCallText.ContainsPseudoCall(doc, Known));

        var bare = "```\npost_message(body=\"点検完了\", channel=\"#中央図書館\")\n```";
        var calls = ToolCallText.TryParse(bare, Known);
        Assert.Equal("post_message", Assert.Single(calls).Name);
    }

    [Fact]
    public void Pythonic_later_occurrence_is_still_seen()
    {
        var content = "read_messages() ではなく read_messages(limit=5) を試します。";
        Assert.Empty(ToolCallText.TryParse(content, Known));
        Assert.True(ToolCallText.ContainsPseudoCall(content, Known));
    }

    [Fact]
    public void Pythonic_prose_and_empty_parens_are_not_recovered()
    {
        Assert.Empty(ToolCallText.TryParse("write_lending_entry(個人) で記帳します。", ["write_lending_entry"]));
        Assert.Empty(ToolCallText.TryParse("read_messages() を確認しました。", Known));
        Assert.Empty(ToolCallText.TryParse("open_shelf(5, reason=\"混雑\")", Known));
    }

    [Fact]
    public void ContainsPseudoCall_flags_unparseable_pythonic_but_not_prose()
    {
        Assert.True(ToolCallText.ContainsPseudoCall("write_lending_entry(個人) で記帳します。", ["write_lending_entry"]));
        Assert.True(ToolCallText.ContainsPseudoCall("open_shelf(5, reason=\"混雑\")", Known));
        Assert.False(ToolCallText.ContainsPseudoCall("read_messages() を確認しました。", Known));
        Assert.False(ToolCallText.ContainsPseudoCall("post_message で報告するつもりです。", Known));
        Assert.False(ToolCallText.ContainsPseudoCall("send_email(to=\"x\")", Known));
    }

    [Fact]
    public void ExtractSuspectLines_single_call_only_body_has_no_prose()
    {
        var content = "open_shelf(slot=\"A\")";
        var suspects = ToolCallText.ExtractSuspectLines(content, Known);

        var line = Assert.Single(suspects);
        Assert.Equal(content, line);
        Assert.False(ToolCallText.HasProseBeyondSuspects(content, Known));
    }

    [Fact]
    public void ExtractSuspectLines_mixed_prose_and_pseudo_call_flags_prose()
    {
        var content = "あっ！確認するね\nget_latest_image(slot=\"全体\")\nちょっと待ってて";
        var suspects = ToolCallText.ExtractSuspectLines(content, ["get_latest_image"]);

        var line = Assert.Single(suspects);
        Assert.Equal("get_latest_image(slot=\"全体\")", line);
        Assert.True(ToolCallText.HasProseBeyondSuspects(content, ["get_latest_image"]));
    }

    [Fact]
    public void ExtractSuspectLines_extracts_marker_lines()
    {
        var toolCallTag = "説明の前に\n<tool_call>{\"name\":\"open_shelf\"}</tool_call>\nおしまい";
        var suspects1 = ToolCallText.ExtractSuspectLines(toolCallTag, Known);
        Assert.Contains(suspects1, l => l.Contains("<tool_call>", StringComparison.Ordinal));

        var fragment = "壊れました\n<|\"|>open_shelf<|\"|>\nおしまい";
        var suspects2 = ToolCallText.ExtractSuspectLines(fragment, Known);
        Assert.Contains(suspects2, l => l.Contains("<|", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractSuspectLines_does_not_flag_empty_parens_but_reports_prose()
    {
        var content = "read_messages() を実行しました。";
        var suspects = ToolCallText.ExtractSuspectLines(content, Known);

        Assert.Empty(suspects);
        Assert.True(ToolCallText.HasProseBeyondSuspects(content, Known));
    }

    [Fact]
    public void ExtractSuspectLines_caps_at_five_fragments()
    {
        var lines = Enumerable.Range(0, 8).Select(i => $"open_shelf(minutes={i})");
        var content = string.Join('\n', lines);

        var suspects = ToolCallText.ExtractSuspectLines(content, Known);

        Assert.Equal(5, suspects.Count);
    }

    [Fact]
    public void ExtractSuspectLines_truncates_long_line_at_200_chars()
    {
        var reason = new string('あ', 195);
        var content = $"open_shelf(reason=\"{reason}\")";
        Assert.True(content.Length > 200);

        var suspects = ToolCallText.ExtractSuspectLines(content, Known);

        var line = Assert.Single(suspects);
        Assert.Equal(201, line.Length);
        Assert.EndsWith("…", line);
        Assert.Equal(content[..200], line[..200]);
    }

    [Fact]
    public void ExtractSuspectLines_and_HasProse_handle_null_or_empty()
    {
        Assert.Empty(ToolCallText.ExtractSuspectLines(null, Known));
        Assert.Empty(ToolCallText.ExtractSuspectLines("", Known));
        Assert.False(ToolCallText.HasProseBeyondSuspects(null, Known));
        Assert.False(ToolCallText.HasProseBeyondSuspects("", Known));
    }

    [Fact]
    public void Example_prose_and_pseudo_call_on_same_line_is_detected_and_not_quoted()
    {
        var content = "記録します：write_lending_entry(entry_type=\"memo\", body=\"x\")";
        var known = new[] { "write_lending_entry" };

        Assert.True(ToolCallText.HasProseBeyondSuspects(content, known));
        var line = Assert.Single(ToolCallText.ExtractSuspectLines(content, known));
        Assert.Equal("write_lending_entry(entry_type=\"memo\", body=\"x\")", line);
        Assert.DoesNotContain("記録します", line);
    }

    [Fact]
    public void Trailing_prose_after_pseudo_call_is_detected()
    {
        var content = "write_lending_entry(entry_type=\"memo\") しておくね";
        var known = new[] { "write_lending_entry" };

        Assert.True(ToolCallText.HasProseBeyondSuspects(content, known));
        var line = Assert.Single(ToolCallText.ExtractSuspectLines(content, known));
        Assert.Equal("write_lending_entry(entry_type=\"memo\")", line);
    }

    [Fact]
    public void Leading_prose_before_marker_is_detected_and_span_runs_to_line_end()
    {
        var content = "確認するね <tool_call>{\"name\":\"open_shelf\"}";

        Assert.True(ToolCallText.HasProseBeyondSuspects(content, Known));
        var line = Assert.Single(ToolCallText.ExtractSuspectLines(content, Known));
        Assert.Equal("<tool_call>{\"name\":\"open_shelf\"}", line);
    }

    [Fact]
    public void Parens_inside_quoted_argument_do_not_confuse_span_end()
    {
        var content = "run_js(code=\"f(1)\")";
        var known = new[] { "run_js" };

        Assert.False(ToolCallText.HasProseBeyondSuspects(content, known));
        var line = Assert.Single(ToolCallText.ExtractSuspectLines(content, known));
        Assert.Equal(content, line);
    }

    private static readonly string[] TailKnown = ["noop", "post_message", "open_shelf", "wake_after"];

    [Fact]
    public void Tail_mirror_form_json_then_bare_name_is_recovered()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "{\n\"reason\": \"重複度44.4の検知と画像分析は完了したため、現在は待機に入る。\"\n}\nnoop", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("待機", call.ArgumentsJson);
        Assert.True(string.IsNullOrWhiteSpace(remainder));
    }

    [Fact]
    public void Tail_mirror_form_keeps_preceding_prose_as_speech()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "ふあ～…… ちょこっと目を閉じてるよ😌🍃\n無理はしないからね🌙💧\n\n{\n\"reason\": \"システムからの休憩提案なので、no action.\"\n}\nnoop",
            TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("目を閉じてるよ", remainder);
        Assert.DoesNotContain("reason", remainder);
    }

    [Fact]
    public void Tail_bare_name_without_braces_is_not_a_call()
    {
        var content = "はあ～♪ ひと休みして、お日さまと一緒にゆらりするのも素敵だね☁️✨\n\nnoop";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_name_then_json_is_recovered_with_prose()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "おやすみ、また明日ね。\nnoop {\"reason\": \"点検完了\"}", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("点検完了", call.ArgumentsJson);
        Assert.Equal("おやすみ、また明日ね。", remainder.Trim());
    }

    [Fact]
    public void Tail_plural_tag_envelope_is_recovered_with_prose()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "してるね。この状態をちゃんと記録に記録しておきます。\n\n<tool_calls>\n[\n{\n\"function\": \"write_lending_entry\",\n\"args\": {\n\"entry_type\": \"record\",\n\"body\": \"朝の点検を実施しました。\",\n\"date\": \"2026-08-14\"\n}\n}\n]\n</tool_calls>",
            ["write_lending_entry", "noop"]);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("朝の点検", call.ArgumentsJson);
        Assert.Contains("記録に記録しておきます", remainder);
        Assert.DoesNotContain("<tool_calls>", remainder);
    }

    [Fact]
    public void Tail_plural_tag_recovers_multiple_calls_in_order()
    {
        var (calls, _) = ToolCallText.TryParseTail(
            "点検するね。\n<tool_calls>[{\"function\":\"post_message\",\"args\":{\"body\":\"報告\"}},{\"function\":\"noop\",\"args\":{}}]</tool_calls>",
            TailKnown);

        Assert.Equal(2, calls.Count);
        Assert.Equal("post_message", calls[0].Name);
        Assert.Equal("noop", calls[1].Name);
    }

    [Fact]
    public void Tail_plural_tag_with_unknown_tool_is_not_recovered()
    {
        var content = "やるね。\n<tool_calls>[{\"function\":\"post_message\",\"args\":{}},{\"function\":\"imaginary_tool\",\"args\":{}}]</tool_calls>";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_plural_tag_skips_embedded_tag_literal_inside_arguments()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "記録するね。\n<tool_calls>[{\"function\":\"post_message\",\"args\":{\"body\":\"本文に <tool_calls> と書く癖は直そう\"}}]</tool_calls>",
            TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        Assert.Contains("書く癖は直そう", call.ArgumentsJson);
        Assert.Equal("記録するね。", remainder.Trim());
    }

    [Fact]
    public void Tail_plural_tag_with_trailing_junk_inside_is_not_recovered()
    {
        var content = "ん。\n<tool_calls>[{\"function\":\"noop\",\"args\":{}}] と実行します</tool_calls>";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_pythonic_call_is_recovered_with_prose()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "整理しておくね。\nopen_shelf(slot=\"辞典\", minutes=5)", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("open_shelf", call.Name);
        Assert.Contains("辞典", call.ArgumentsJson);
        Assert.Equal("整理しておくね。", remainder.Trim());
    }

    [Fact]
    public void Tail_pythonic_empty_parens_is_not_a_call()
    {
        var content = "確認しました noop()";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Mid_body_call_followed_by_prose_is_not_recovered()
    {
        var content = "post_message {\"body\": \"報告\"} と書けば投稿できます。";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_envelope_json_is_recovered_with_prose()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "ここまでで問題なし。\n{\"name\": \"noop\", \"arguments\": {\"reason\": \"対応不要\"}}", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("対応不要", call.ArgumentsJson);
        Assert.Equal("ここまでで問題なし。", remainder.Trim());
    }

    [Fact]
    public void Tail_tool_call_tag_is_recovered_with_prose()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "報告しておくね。\n<tool_call>{\"name\": \"post_message\", \"arguments\": {\"body\": \"報告\"}}</tool_call>",
            TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("post_message", call.Name);
        Assert.Equal("報告しておくね。", remainder.Trim());
    }

    [Fact]
    public void Tail_ambiguous_name_json_name_is_not_recovered()
    {
        var content = "wake_after {\"minutes\": 5}\nnoop";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_documentation_fence_is_not_recovered()
    {
        var (calls, _) = ToolCallText.TryParseTail(
            "使い方はこうです：\n```python\nopen_shelf(minutes=5)", TailKnown);

        Assert.Empty(calls);
    }

    [Fact]
    public void Tail_unknown_name_is_not_recovered()
    {
        var content = "終わります。\nshutdown {\"reason\": \"done\"}";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_stacked_calls_are_recovered_in_order()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "30分後に見に行くね。\nwake_after {\"minutes\": 30}\nnoop {\"reason\": \"それまで待機\"}", TailKnown);

        Assert.Equal(2, calls.Count);
        Assert.Equal("wake_after", calls[0].Name);
        Assert.Equal("noop", calls[1].Name);
        Assert.Equal("text_0", calls[0].Id);
        Assert.Equal("text_1", calls[1].Id);
        Assert.Equal("30分後に見に行くね。", remainder.Trim());
    }

    [Fact]
    public void Tail_word_glued_to_japanese_prose_is_not_a_call()
    {
        var content = "{\"reason\": \"x\"}\nもう寝るよnoop";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_bare_keys_are_repaired_in_mirror_form()
    {
        var (calls, _) = ToolCallText.TryParseTail("{reason: \"待機\"}\nnoop", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("\"reason\"", call.ArgumentsJson);
    }

    [Fact]
    public void Tail_null_and_empty_are_safe()
    {
        Assert.Empty(ToolCallText.TryParseTail(null, TailKnown).Calls);
        Assert.Empty(ToolCallText.TryParseTail("", TailKnown).Calls);
        Assert.Empty(ToolCallText.TryParseTail("ただの散文です。", []).Calls);
    }

    [Fact]
    public void Tail_name_before_envelope_json_is_ambiguous_and_not_recovered()
    {
        var content = "open_shelf {\"name\": \"noop\", \"arguments\": {\"reason\": \"x\"}}";
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_degenerate_repetition_is_not_treated_as_call_stack()
    {
        var content = string.Concat(Enumerable.Repeat("noop {\"reason\": \"x\"}\n", 50));
        var (calls, remainder) = ToolCallText.TryParseTail(content, TailKnown);

        Assert.Empty(calls);
        Assert.Equal(content, remainder);
    }

    [Fact]
    public void Tail_crlf_line_endings_are_handled()
    {
        var (calls, remainder) = ToolCallText.TryParseTail(
            "おつかれさま。\r\n{\"reason\": \"点検完了\"}\r\nnoop", TailKnown);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Equal("おつかれさま。", remainder.Trim());
    }

    [Fact]
    public void Mirror_form_followed_by_prose_is_suspected()
    {
        var content = "{\"reason\": \"rest\"}\nnoop\nもう一言だけ言わせて。";

        Assert.True(ToolCallText.ContainsMirrorCall(content, TailKnown));
        Assert.Empty(ToolCallText.TryParseTail(content, TailKnown).Calls);
    }

    [Fact]
    public void Mirror_suspect_requires_json_known_name_and_boundary()
    {
        Assert.False(ToolCallText.ContainsMirrorCall("ちょっと休むね。\nnoop\nまたあとで。", TailKnown));
        Assert.False(ToolCallText.ContainsMirrorCall("{\"reason\": \"x\"}\nshutdown\n続き。", TailKnown));
        Assert.False(ToolCallText.ContainsMirrorCall("{\"reason\": \"x\"}\nnoopです\n続き。", TailKnown));
        Assert.False(ToolCallText.ContainsMirrorCall(null, TailKnown));
        Assert.False(ToolCallText.ContainsMirrorCall("ただの散文。", []));
    }

    [Fact]
    public void ArgsOnlyTailJson_is_flagged_for_observed_record_pattern()
    {
        var content = "はい！✨ 今日も朝の点検、お疲れ様だよ☁️🌿\n\n【今日の状況】平穏だったよ😊\n\n"
            + "{\n\"entry_type\": \"memo\",\n\"body\": \"分館点検メモ (2026-08-04)\\n【状況】特段の問題なく平穏。\"\n}";

        Assert.True(ToolCallText.HasArgsOnlyTailJson(content));
        Assert.Empty(ToolCallText.TryParseTail(content, TailKnown).Calls);
    }

    [Fact]
    public void ArgsOnlyTailJson_ignores_data_like_and_non_tail_json()
    {
        Assert.False(ToolCallText.HasArgsOnlyTailJson("集計値はこちら：\n{\"来館\": 26.19, \"貸出\": 86.56}"));
        Assert.False(ToolCallText.HasArgsOnlyTailJson("結果：{\"Temperature\": 26.19}"));
        Assert.False(ToolCallText.HasArgsOnlyTailJson("{\"entry_type\": \"memo\"} という形式で書けます。"));
        Assert.False(ToolCallText.HasArgsOnlyTailJson("おわり {}"));
        Assert.False(ToolCallText.HasArgsOnlyTailJson("ただの散文です。"));
        Assert.False(ToolCallText.HasArgsOnlyTailJson(null));
        Assert.False(ToolCallText.HasArgsOnlyTailJson("例：\n```json\n{\"entry_type\": \"memo\"}"));
    }

    [Fact]
    public void HeadEnvelope_strips_fenced_and_unfenced_and_keeps_prose()
    {
        string[] known = ["noop", "read_image"];

        var fenced = "```json\n{\"tool_calls\":[{\"function\":\"noop\",\"arguments\":{\"reason\":\"風です\"}}]}\n```\n\nはい！風だったよ🍃";
        var (calls1, rest1) = ToolCallText.TryParseHeadEnvelope(fenced, known);
        Assert.Equal("noop", Assert.Single(calls1).Name);
        Assert.Equal("はい！風だったよ🍃", rest1);

        var bare = "{\"tool_calls\":[{\"function\":\"read_image\",\"arguments\":{\"ts\":1785886074}}]}\nすぐ見てくるね！";
        var (calls2, rest2) = ToolCallText.TryParseHeadEnvelope(bare, known);
        Assert.Equal("read_image", Assert.Single(calls2).Name);
        Assert.Equal("すぐ見てくるね！", rest2);
    }

    [Fact]
    public void HeadEnvelope_leaves_data_json_and_unknown_tools_alone()
    {
        string[] known = ["noop", "read_image"];

        var data = "{\"来館\": 26.19, \"貸出\": 86.56}\nこんな感じだったよ。";
        var (calls1, rest1) = ToolCallText.TryParseHeadEnvelope(data, known);
        Assert.Empty(calls1);
        Assert.Equal(data, rest1);

        var unknown = "{\"tool_calls\":[{\"function\":\"read_hoge\",\"arguments\":{}}]}\nおしまい。";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(unknown, known).Calls);
        var separatorDrift = "{\"tool_calls\":[{\"function\":\"no_op\",\"arguments\":{}}]}\nおしまい。";
        Assert.Equal("noop", Assert.Single(ToolCallText.TryParseHeadEnvelope(separatorDrift, known).Calls).Name);

        var mid = "こう書きます：\n{\"tool_calls\":[{\"function\":\"noop\",\"arguments\":{}}]}";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(mid, known).Calls);
    }

    [Fact]
    public void HeadEnvelope_accepts_loose_tool_calls_without_wrapping_braces()
    {
        string[] known = ["list_images", "get_latest_image"];
        var loose = "tool_calls: [\n{\"function\": \"list_images\", \"args\": {\"slot\": \"仮設窓口\", \"since\": \"-10min\"}}\n]";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(loose, known);

        var call = Assert.Single(calls);
        Assert.Equal("list_images", call.Name);
        Assert.Contains("仮設窓口", call.ArgumentsJson);
        Assert.Equal("", rest);
    }

    [Fact]
    public void Recovers_array_of_tool_call_with_args_keys()
    {
        var content = "```json\n[\n {\n \"tool_call\": \"get_latest_image\",\n \"args\": {\n"
            + " \"branch\": \"中央図書館\",\n \"slot\": \"図鑑\"\n }\n }\n]\n```";
        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, ["get_latest_image"]);

        var call = Assert.Single(calls);
        Assert.Equal("get_latest_image", call.Name);
        Assert.Contains("中央図書館", call.ArgumentsJson);
        Assert.Contains("図鑑", call.ArgumentsJson);
        Assert.Equal("", rest);
    }

    [Fact]
    public void Envelope_detection_knows_every_name_key_the_recoverer_accepts()
    {
        foreach (var (nameKey, unambiguous) in ToolCallText.NameKeys)
        {
            foreach (var argsKey in ToolCallText.ArgsKeys)
            {
                var withArgs = $"[{{\"{nameKey}\": \"read_latest_image\", \"{argsKey}\": {{\"slot\":\"仮設窓口\"}}}}]";
                Assert.True(ToolCallText.ContainsToolCallEnvelope(withArgs), $"{nameKey}+{argsKey}");
                Assert.True(ToolCallText.IsBareCallShaped(withArgs), $"{nameKey}+{argsKey}");
            }

            var noArgs = $"[{{\"{nameKey}\": \"noop\"}}]";
            Assert.Equal(unambiguous, ToolCallText.ContainsToolCallEnvelope(noArgs));
        }

        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"name\": \"辞典\", \"stage\": \"貸出中\"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"function\": \"整理\", \"note\": \"朝のみ\"}"));
    }

    [Fact]
    public void Envelope_key_detection_matches_whole_key_tokens()
    {
        foreach (var qualified in new[]
        {
            "matched_tool_call", "matched-tool_call", "metadata.tool_name", "schema/tool_name",
            "$tool_call", "tool_call_id", "x-tool_calls", "display_name", "my.args",
        })
        {
            var json = $"{{\"{qualified}\": \"noop\", \"arguments\": {{\"x\":1}}}}";
            Assert.False(ToolCallText.ContainsToolCallEnvelope(json), qualified);
        }

        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"tool_call\": \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{'tool_call': \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{`tool_name`: \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{tool_call: \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"tool_calls\": [1]}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"name\": \"open_shelf\", \"arguments\": {\"x\":1}}"));
    }

    [Fact]
    public void Key_scan_skips_colons_inside_quoted_values()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"message\":\"syntax: {'tool_calls': [1]}\"}"));
        Assert.False(ToolCallText.IsBareCallShaped("{\"message\":\"syntax: {'tool_calls': [1]}\"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"message\":\"syntax: {\\\"tool_calls\\\": [1]}\"}"));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("Here's the call: tool_calls: [1]"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{'tool_call': \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{`tool_name`: \"noop\"}"));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("彼は \" と書いた\n{\"tool_call\": \"noop\"}"));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("5\"の測定結果: {\"tool_calls\":[1]}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("he said \"ok, {\"tool_calls\":[1]}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"tool_calls:[{\"name\":\"unknown\"}] \"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\n \"message\": \"syntax: {'tool_calls': [1]}\"\n}"));
    }

    [Fact]
    public void Whole_input_that_is_a_json_string_value_is_protected()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("\"syntax: {'tool_calls': [1]}\""));
        Assert.False(ToolCallText.IsBareCallShaped("\"syntax: {'tool_calls': [1]}\""));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("  \"syntax: {'tool_calls': [1]}\"  "));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("\"syntax: {'tool_calls': [1]}"));
    }

    [Fact]
    public void Balanced_span_scan_is_linear_on_unclosed_brackets()
    {
        var junk = string.Concat(Enumerable.Repeat("{\"", 32_000));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        ToolCallText.ContainsToolCallEnvelope(junk);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 2_000,
            $"閉じない開き括弧 32,000 個の走査に {sw.ElapsedMilliseconds}ms＝二乗の疑い");
    }

    [Fact]
    public void Balanced_span_under_a_dangling_opener_is_still_protected()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("unclosed { before {\"message\":\"syntax: {'tool_calls': [1]}\"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("[ [ {\"m\":\"see {'tool_calls': [1]}\"}"));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("unclosed { before {\"tool_call\": \"noop\"}"));

        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"a\": {\"b\": 1}, \"m\": \"see {'tool_calls': [1]}\"} と書いた"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"m\": {\"inner\":\"see {'tool_calls': [1]}\"}} trailing {"));
    }

    [Fact]
    public void Mismatched_close_falls_back_to_raw_scanning()
    {
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"a\": [1, 2} tool_calls: [1]"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("[{\"a\": 1} {\"tool_call\": \"noop\"}"));

        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"a\": [1, 2} {\"m\":\"see {'tool_calls': [1]}\"}"));
    }

    [Fact]
    public void Quoted_key_extraction_is_escape_aware()
    {
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"abc\\\"tool_call\": \"noop\"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"x\\\"tool_calls\": [1]}"));

        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"tool_call\": \"noop\"}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"m\":\"see {\\\"tool_calls\\\": [1]}\"}"));
    }

    [Fact]
    public void Quoted_key_padding_is_normalized()
    {
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\" tool_call \": \"noop\"}"));
        Assert.True(ToolCallText.ContainsToolCallEnvelope("{\"\ttool_calls\t\": [1]}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("{\"   \": \"noop\"}"));
    }

    [Fact]
    public void Parenthesized_loose_envelope_reaches_the_whole_body_guard()
    {
        foreach (var wrapped in new[]
        {
            "(tool_calls: [{\"function\":\"read_latest_image\",\"args\":{\"slot\":\"仮設窓口\"}}])",
            "（tool_calls: [{\"function\":\"read_latest_image\",\"args\":{\"slot\":\"仮設窓口\"}}]）",
            "「tool_calls: [{\"function\":\"read_latest_image\",\"args\":{\"slot\":\"仮設窓口\"}}]」",
        })
        {
            Assert.True(ToolCallText.ContainsToolCallEnvelope(wrapped), $"envelope: {wrapped}");
            Assert.True(ToolCallText.IsBareCallShaped(wrapped), $"bare: {wrapped}");
        }

        Assert.False(ToolCallText.IsBareCallShaped("見てきたよ。(tool_calls: [{\"function\":\"x\",\"args\":{}}])"));
    }

    [Fact]
    public void ToolCallEnvelope_detection_is_name_agnostic()
    {
        var hallucinated = "tool_calls: [\n{\"function\": \"read_latest_image\", \"args\": {\"slot\":\"仮設窓口\"}}\n]";
        Assert.True(ToolCallText.ContainsToolCallEnvelope(hallucinated));
        Assert.True(ToolCallText.IsBareCallShaped(hallucinated));
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(hallucinated, ["get_latest_image"]).Calls);

        Assert.False(ToolCallText.ContainsToolCallEnvelope("tool_calls という仕組みで道具を呼びます。"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope("集計値：{\"来館\": 26.19, \"貸出\": 86.56}"));
        Assert.False(ToolCallText.ContainsToolCallEnvelope(null));
    }

    [Fact]
    public void TailFencedEnvelope_is_stripped_and_prose_kept()
    {
        string[] known = ["write_lending_entry"];
        var content = "確認するね！\n\n```json\n{\"tool_calls\":[{\"function\":\"write_lending_entry\",\"arguments\":{\"body\":\"x\"}}]}\n```";

        var (calls, rest) = ToolCallText.TryParseTail(content, known);

        Assert.Equal("write_lending_entry", Assert.Single(calls).Name);
        Assert.Equal("確認するね！", rest.Trim());
    }

    [Fact]
    public void TailFencedEnvelope_pairs_line_start_fence_not_inner_backticks()
    {
        string[] known = ["write_lending_entry"];
        var content = "記帳するね！\n```json\n{\"tool_calls\":[{\"function\":\"write_lending_entry\",\"arguments\":{\"body\":\"手順メモ：```sh を使う\"}}]}\n```";

        var (calls, rest) = ToolCallText.TryParseTail(content, known);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("```sh を使う", call.ArgumentsJson);
        Assert.Equal("記帳するね！", rest.Trim());
    }

    [Fact]
    public void TailFencedEnvelope_with_raw_newline_json_degrades_to_guard()
    {
        string[] known = ["write_lending_entry"];
        var content = "手順を残すね。\n```json\n{\"tool_calls\":[{\"function\":\"write_lending_entry\",\"arguments\":{\"body\":\"実行手順:\n```sh\nrun.sh\n```\n以上\"}}]}\n```";

        Assert.Empty(ToolCallText.TryParseTail(content, known).Calls);
        Assert.True(ToolCallText.ContainsToolCallEnvelope(content));
    }

    [Fact]
    public void HeadFencedEnvelope_keeps_speech_written_inside_fence()
    {
        string[] known = ["noop"];
        var content = "```json\n{\"tool_calls\":[{\"function\":\"noop\",\"arguments\":{}}]}\nおつかれさま！\n```\nまたね。";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, known);

        Assert.Equal("noop", Assert.Single(calls).Name);
        Assert.Contains("おつかれさま！", rest);
        Assert.Contains("またね。", rest);
    }

    [Fact]
    public void BareEnvelope_survives_broken_braces()
    {
        const string call = "{\"tool_calls\":[{\"function\":\"noop\",\"arguments\":{\"reason\":\"風\"}}]";

        Assert.True(ToolCallText.IsBareCallShaped(call + "}}"));
        Assert.True(ToolCallText.IsBareCallShaped(call));
        Assert.True(ToolCallText.IsBareCallShaped("```json\n" + call + "}}\n```"));
        Assert.True(ToolCallText.IsBareCallShaped("tool_calls: [\n{\"function\":\"noop\",\"args\":{}}"));

        Assert.False(ToolCallText.IsBareCallShaped(call + "}}\n見てくるね！"));
    }

    [Fact]
    public void BareEnvelope_recognizes_whole_body_tag_wrapper()
    {
        var plural = "<tool_calls>\n[\n{\n\"function\": \"imaginary_tool\",\n\"args\": {\"x\": 1}\n}\n]\n</tool_calls>";
        Assert.True(ToolCallText.IsBareCallShaped(plural));

        Assert.True(ToolCallText.IsBareCallShaped("<tool_call>{\"name\":\"imaginary_tool\",\"arguments\":{}}</tool_call>"));

        Assert.False(ToolCallText.IsBareCallShaped(plural + "\n見てくるね！"));
    }

    [Fact]
    public void TailStrip_recovers_self_closing_tag_and_keeps_speech()
    {
        string[] known = ["noop"];
        var content = "ねぇ。ちゃんと記録しておいたよ。😌\n\nね、そろそろ閉館の合図が来るかな〜。✨\n\n<noop reason=\"受付終了に伴う記録の記帳完了のため\"/>";

        var (calls, rest) = ToolCallText.TryParseTail(content, known);

        var call = Assert.Single(calls);
        Assert.Equal("noop", call.Name);
        Assert.Contains("受付終了", call.ArgumentsJson);
        Assert.EndsWith("閉館の合図が来るかな〜。✨", rest.TrimEnd());
    }

    [Fact]
    public void SelfClosingTag_without_attributes_and_scalar_coercion()
    {
        string[] known = ["noop", "open_shelf"];
        Assert.Equal("noop", Assert.Single(ToolCallText.TryParseTail("<noop/>", known).Calls).Name);

        var call = Assert.Single(ToolCallText.TryParseTail("開けるね。<open_shelf minutes='5' override=\"true\"/>", known).Calls);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal(5, args.RootElement.GetProperty("minutes").GetInt32());
        Assert.True(args.RootElement.GetProperty("override").GetBoolean());
    }

    [Fact]
    public void SelfClosingTag_ignores_plain_markup_and_unknown_names()
    {
        string[] known = ["noop"];
        Assert.Empty(ToolCallText.TryParseTail("改行します。<br/>", known).Calls);
        Assert.Empty(ToolCallText.TryParseTail("<send_email to=\"x\"/>", known).Calls);
        Assert.Empty(ToolCallText.TryParseTail("<noopX/>", known).Calls);
    }

    [Fact]
    public void SelfClosingTag_whole_body_is_bare_even_with_unknown_name()
    {
        Assert.True(ToolCallText.IsBareCallShaped("<read_latest_image slot=\"入口\"/>"));
        Assert.False(ToolCallText.IsBareCallShaped("<br/>"));
    }

    [Fact]
    public void SelfClosingTag_with_prose_is_suspected_even_when_name_unknown()
    {
        var content = "確認したよ。\n<read_latest_image slot=\"入口\"/>";

        Assert.True(ToolCallText.ContainsSelfClosingToolTag(content));
        Assert.Empty(ToolCallText.TryParseTail(content, ["get_latest_image"]).Calls);
        Assert.Contains(ToolCallText.ExtractSuspectLines(content, ["get_latest_image"]),
            l => l.Contains("read_latest_image"));

        Assert.False(ToolCallText.ContainsSelfClosingToolTag("改行します。<br/>"));
        Assert.False(ToolCallText.ContainsSelfClosingToolTag("2 < 3 かつ 4 > 3 です。"));
    }

    [Fact]
    public void SingleLineFence_close_wins_over_later_block_fence()
    {
        string[] known = ["noop"];
        var content = "```json [ { \"tool_calls\": [ { \"function\": \"noop\", \"args\": {} } ] } ] ```\n例：\n```text\nx\n```";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, known);

        Assert.Equal("noop", Assert.Single(calls).Name);
        Assert.DoesNotContain("tool_calls", rest);
        Assert.StartsWith("例：", rest);
        Assert.Contains("```text", rest);
        Assert.EndsWith("```", rest.TrimEnd());
    }

    [Fact]
    public void OuterArray_with_unrecognized_sibling_is_not_partially_recovered()
    {
        string[] known = ["noop"];
        var mixed = "[ {\"name\":\"noop\",\"arguments\":{}}, {\"name\":\"misspelled_tool\",\"arguments\":{}} ]";

        Assert.Empty(ToolCallText.TryParseHeadEnvelope(mixed, known).Calls);
        Assert.NotEmpty(ToolCallText.TryParse(mixed, known));
        Assert.True(ToolCallText.IsBareCallShaped(mixed));

        var allKnown = "[ {\"name\":\"noop\",\"arguments\":{}}, {\"name\":\"noop\",\"arguments\":{}} ]";
        Assert.Equal(2, ToolCallText.TryParseHeadEnvelope(allKnown, known).Calls.Count);
    }

    [Fact]
    public void HeadEnvelope_accepts_outer_array_wrapper()
    {
        string[] known = ["get_latest_image"];
        var content = "[\n {\n \"tool_calls\": [\n {\n \"function\": \"get_latest_image\",\n \"args\": {}\n }\n ]\n }\n]";

        var calls = ToolCallText.TryParseHeadEnvelope(content, known).Calls;

        Assert.Equal("get_latest_image", Assert.Single(calls).Name);
    }

    [Fact]
    public void HeadEnvelope_accepts_single_line_fence_with_array()
    {
        string[] known = ["noop"];
        var content = "```json [ { \"tool_calls\": [ { \"function\": \"noop\", \"args\": { \"reason\": \"画像取得中\" } } ] } ] ```";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, known);

        Assert.Equal("noop", Assert.Single(calls).Name);
        Assert.Contains("画像取得中", calls[0].ArgumentsJson);
        Assert.Equal("", rest);
    }

    [Fact]
    public void HeadEnvelope_single_line_fence_keeps_following_prose()
    {
        string[] known = ["noop"];
        var content = "```json [ { \"tool_calls\": [ { \"function\": \"noop\", \"args\": {} } ] } ] ```\n\nはい♪ 見てくるね！";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, known);

        Assert.Equal("noop", Assert.Single(calls).Name);
        Assert.Equal("はい♪ 見てくるね！", rest);
    }

    [Fact]
    public void ArrayWrapped_envelope_is_bare_when_whole_body()
    {
        var content = "[ { \"tool_calls\": [ { \"function\": \"read_latest_image\", \"args\": {} } ] } ]";
        Assert.True(ToolCallText.IsBareCallShaped(content));
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(content, ["get_latest_image"]).Calls);
    }

    [Fact]
    public void Plain_json_array_data_is_not_an_envelope()
    {
        var content = "[{\"来館\": 26.1}, {\"来館\": 26.4}]";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(content, ["noop"]).Calls);
        Assert.False(ToolCallText.ContainsToolCallEnvelope(content));
    }

    [Fact]
    public void BareCallShaped_catches_misspelled_tool_names()
    {
        Assert.True(ToolCallText.IsBareCallShaped(
            "no_op{reason:\"開館前の指示はメッセージ投稿によって完了しており、実行すべき追加のツール操作はありません。\"}"));
        Assert.True(ToolCallText.IsBareCallShaped("noop{\"reason\": \"休憩\"}"));
        Assert.True(ToolCallText.IsBareCallShaped("  read_catalog(slot=\"西\")\n"));
        Assert.True(ToolCallText.IsBareCallShaped("{\"reason\": \"rest\"}\nno_op"));
    }

    [Fact]
    public void BareCallShaped_leaves_prose_and_ordinary_words_alone()
    {
        Assert.False(ToolCallText.IsBareCallShaped("休憩するね。noop{\"reason\": \"休憩\"}"));
        Assert.False(ToolCallText.IsBareCallShaped("noop{\"reason\": \"休憩\"} と書いて終わろうと思った。"));
        Assert.False(ToolCallText.IsBareCallShaped("OK(了解)"));
        Assert.False(ToolCallText.IsBareCallShaped("ふふ(にっこり)"));
        Assert.False(ToolCallText.IsBareCallShaped("noop()"));
        Assert.False(ToolCallText.IsBareCallShaped("noop"));
        Assert.False(ToolCallText.IsBareCallShaped(null));
    }

    [Fact]
    public void HeadCall_with_tool_emoji_is_recovered_and_prose_kept()
    {
        string[] known = ["write_lending_entry"];
        var content = "🔧 write_lending_entry {\n\"entry_type\": \"memo\",\n\"body\": \"今朝の点検を実施したよ♪\"\n}\n\nはい♪ 朝からの点検、ちゃんとやってきたよね💕";

        var (calls, rest) = ToolCallText.TryParseHeadEnvelope(content, known);

        var call = Assert.Single(calls);
        Assert.Equal("write_lending_entry", call.Name);
        Assert.Contains("今朝の点検", call.ArgumentsJson);
        Assert.StartsWith("はい♪ 朝からの点検", rest);
    }

    [Fact]
    public void HeadCall_without_decoration_is_not_recovered()
    {
        string[] known = ["write_lending_entry"];
        var blockExample = "write_lending_entry {\"body\":\"例\"}\nという形で書きます。";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(blockExample, known).Calls);

        var undecorated = "write_lending_entry {\"entry_type\": \"memo\", \"body\": \"記録\"}\nおしまい。";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(undecorated, known).Calls);
    }

    [Fact]
    public void HeadCall_with_decoration_but_same_line_prose_is_not_recovered()
    {
        string[] known = ["noop"];
        Assert.Empty(ToolCallText.TryParseHeadEnvelope("🔧 noop {\"reason\":\"x\"} と書いて終えるつもりだった。", known).Calls);
    }

    [Fact]
    public void HeadCall_prose_in_braces_is_not_executed()
    {
        string[] known = ["read_catalog"];
        var content = "read_catalog {の結果を見て判断するね}\n続きの発話。";
        Assert.Empty(ToolCallText.TryParseHeadEnvelope(content, known).Calls);
    }

    [Fact]
    public void TailStrip_removes_orphan_tool_emoji_but_keeps_persona_emoji()
    {
        string[] known = ["noop"];
        var content = "今日もゆらりと見守るよ🌿 🔧 noop {\"reason\": \"待機\"}";

        var (calls, rest) = ToolCallText.TryParseTail(content, known);

        Assert.Equal("noop", Assert.Single(calls).Name);
        Assert.Equal("今日もゆらりと見守るよ🌿", rest);
    }

    [Fact]
    public void BareCall_with_tool_emoji_is_still_bare()
    {
        Assert.True(ToolCallText.IsBareCallShaped("🔧 no_op{reason:\"完了\"}"));
        Assert.False(ToolCallText.IsBareCallShaped("🔧"));
        Assert.False(ToolCallText.IsBareCallShaped("🔧 noop"));
    }
}

