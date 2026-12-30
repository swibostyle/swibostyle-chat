using System.Text.Json;

namespace SwiboStyle.Chat.Agents.Tests;

public class DoubleEscapeNoteTests
{
    private static string For(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return DoubleEscapeNote.For(doc.RootElement);
    }

    [Fact]
    public void 実際の改行が無く文字どおりのバックスラッシュnが並ぶ本文は告げる()
    {
        var note = For("""{"body": "【本日の振り返り】\\n良かった点 (K)\\n- 連続する混雑…移行します。\""}""");
        Assert.Contains("二重エスケープの疑い", note);
        Assert.Contains("「\\n」が 2 個", note);
        Assert.Contains("届いた本文は書き換えていません", note);
    }

    [Theory]
    [InlineData("""{"body": "C:\\nothing のフォルダを見た"}""")]
    [InlineData("""{"body": "一行目\n二行目\\nと書いた\\nつもり"}""")]
    [InlineData("""{"body": "改行の無い短い本文"}""")]
    [InlineData("""{"topic": "a\\nb\\nc", "slot": "x"}""")]
    [InlineData("""["body"]""")]
    public void それ以外は何も足さない(string json) => Assert.Equal("", For(json));

    [Fact]
    public void 器のキーは大文字小文字を問わない()
        => Assert.Contains("二重エスケープの疑い", For("""{"Message": "a\\nb\\nc"}"""));
}

