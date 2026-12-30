using SwiboStyle.Chat.Agents;

namespace SwiboStyle.Chat.Agents.Tests;

public class SystemMarkerTests
{
    [Theory]
    [InlineData("[SYSTEM REMINDER] 本文")]
    [InlineData("[system reminder] 本文")]
    [InlineData("[SYSTEM_REMINDER] 本文")]
    [InlineData("[ SYSTEM  REMINDER ] 本文")]
    public void Strip_removes_marker_variants(string input)
    {
        var stripped = SystemMarker.Strip(input);
        Assert.DoesNotContain("SYSTEM", stripped, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("本文", stripped);
    }

    [Fact]
    public void Strip_does_not_remove_ordinary_bracket_text()
    {
        Assert.Equal("[画像1枚] 届きました", SystemMarker.Strip("[画像1枚] 届きました"));
    }

    [Fact]
    public void Strip_collapses_leftover_spaces_from_mid_sentence_marker()
    {
        var s = SystemMarker.Strip("前置き [SYSTEM REMINDER] 後置き");
        Assert.Equal("前置き 後置き", s);
    }

    [Fact]
    public void Prefix_prepends_marker()
    {
        Assert.Equal("[SYSTEM REMINDER] 本文", SystemMarker.Prefix("本文"));
    }

    [Fact]
    public void Strip_removes_template_token_fragments()
    {
        var s = SystemMarker.Strip("<channel|>本文<|im_start|>です");
        Assert.DoesNotContain("<channel|>", s, StringComparison.Ordinal);
        Assert.DoesNotContain("<|im_start|>", s, StringComparison.Ordinal);
        Assert.Equal("本文です", s);
    }
}
