using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class DegenerationDetectorTests
{
    [Fact]
    public void 実事故の断片反復は縮退()
    {
        var text = string.Concat(Enumerable.Repeat("2thought <channel|>", 50));
        Assert.True(DegenerationDetector.IsDegenerate(text));
    }

    [Fact]
    public void 通常の日本語の自然文は縮退でない()
    {
        var text = "今朝の報告と今日の予定をお伝えします。書架の様子は昨日と変わらず順調で、返却の受付も予定通り済みました。"
            + "午後は利用者が少し増えそうなので、もう一度カウンターの状態を見に行こうと思います。何か気になることがあればいつでも呼んでください。"
            + "閉館まで、館内の見回りをしっかり続けます。引き続きよろしくお願いいたします。";
        Assert.True(text.Length >= 150, $"想定より短い（{text.Length}文字）＝テスト文言の見直しが必要");
        Assert.False(DegenerationDetector.IsDegenerate(text));
    }

    [Fact]
    public void thinkタグは誤検知しない()
    {
        Assert.False(DegenerationDetector.IsDegenerate("<think>検討</think>結論です。"));
    }

    [Fact]
    public void テンプレトークン片が3個以上で縮退()
    {
        Assert.True(DegenerationDetector.IsDegenerate("<|im_start|>user<|im_sep|>こんにちは<|im_end|>"));
    }

    [Fact]
    public void テンプレトークン片が2個以下と自然文は縮退でない()
    {
        var text = "<|im_start|>こんにちは<|im_end|>これは十分に長い自然な日本語の本文です。特に反復も無く、"
            + "普通の会話として成立する内容が続いています。今日は天気も良く、館内の様子も落ち着いています。";
        Assert.False(DegenerationDetector.IsDegenerate(text));
    }

    [Fact]
    public void 周期反復のみでも縮退()
    {
        var text = string.Concat(Enumerable.Repeat("あいう", 60));
        Assert.True(DegenerationDetector.IsDegenerate(text));
    }

    [Fact]
    public void StripTemplateTokensはテンプレ片だけ除去しthinkタグと通常本文は残す()
    {
        var input = "<channel|>本文の前置き<|im_start|>途中<start_of_turn>末尾<think>検討</think>結論です。";
        var stripped = DegenerationDetector.StripTemplateTokens(input);
        Assert.DoesNotContain("<channel|>", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("<|im_start|>", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("<start_of_turn>", stripped, StringComparison.Ordinal);
        Assert.Contains("<think>検討</think>", stripped, StringComparison.Ordinal);
        Assert.Contains("結論です。", stripped, StringComparison.Ordinal);
    }

    [Fact]
    public void Degenerated失敗は到達性失敗でない()
    {
        var ex = new LlmRequestException("生成が縮退しました", LlmFailureKind.Degenerated);
        Assert.False(LlmRouter.IsReachabilityFailure(ex));
    }
}
