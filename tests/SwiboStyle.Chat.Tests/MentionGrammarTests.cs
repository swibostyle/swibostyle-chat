using SwiboStyle.Chat.Mentions;

namespace SwiboStyle.Chat.Tests;

public class MentionGrammarTests
{
    private static (string Handle, string? Instance)[] Parsed(string text) =>
        [.. MentionGrammar.Parse(text).Select(t => (t.Handle, t.Instance))];

    [Theory]
    [InlineData("@keiri", "keiri")]
    [InlineData("@keiri 確認お願いします", "keiri")]
    [InlineData("お願い @keiri", "keiri")]
    [InlineData("おはよう@keiri", "keiri")]
    [InlineData("（@keiri）", "keiri")]
    [InlineData("「@keiri」", "keiri")]
    [InlineData("@keiri.", "keiri")]
    [InlineData("@keiri、", "keiri")]
    [InlineData("@everyone", "everyone")]
    [InlineData("@keiri-san", "keiri")]
    public void ReadsALocalHandle(string text, string handle)
    {
        Assert.Equal([(handle, (string?)null)], Parsed(text));
    }

    [Theory]
    [InlineData("@keiri@example", "keiri", "example")]
    [InlineData("@keiri@example です", "keiri", "example")]
    [InlineData("おはよう@keiri@example", "keiri", "example")]
    [InlineData("@keiri@my-office", "keiri", "my-office")]
    [InlineData("@keiri@my_office", "keiri", "my_office")]
    [InlineData("@keiri@example.", "keiri", "example")]
    public void ReadsAQualifiedHandle(string text, string handle, string instance)
    {
        Assert.Equal([(handle, (string?)instance)], Parsed(text));
    }

    [Theory]
    [InlineData("name@example")]
    [InlineData("name@example.com")]
    [InlineData("first.last@example")]
    [InlineData("a+tag@example")]
    [InlineData("a-b@example")]
    [InlineData("a_b@example")]
    [InlineData("1@example")]
    public void DoesNotReadAnEmailAddress(string text)
    {
        Assert.Empty(MentionGrammar.Parse(text));
    }

    [Theory]
    [InlineData("@keiri@")]
    [InlineData("@keiri@ です")]
    [InlineData("@keiri@-x")]
    [InlineData("@keiri@example@other")]
    [InlineData("@keiri.example")]
    [InlineData("@keiri@example.com")]
    [InlineData("@keiri@example-")]
    [InlineData("@keiri@example_")]
    [InlineData("@keiri@example-@other")]
    public void DoesNotCutATokenShort(string text)
    {
        Assert.Empty(MentionGrammar.Parse(text));
    }

    [Theory]
    [InlineData("@")]
    [InlineData("@ keiri")]
    [InlineData("@@")]
    [InlineData("")]
    public void FindsNothingWithoutAHandle(string text)
    {
        Assert.Empty(MentionGrammar.Parse(text));
    }

    [Fact]
    public void ReadsSeveralInOrder()
    {
        Assert.Equal(
            [("keiri", (string?)null), ("owner", (string?)"example"), ("everyone", (string?)null)],
            Parsed("@keiri と @owner@example、それと @everyone へ"));
    }

    [Fact]
    public void ReportsWhereEachTokenIs()
    {
        const string text = "連絡 @keiri@example へ";
        var token = Assert.Single(MentionGrammar.Parse(text));

        Assert.Equal("@keiri@example", text.Substring(token.Start, token.Length));
        Assert.True(token.IsQualified);
    }

    [Fact]
    public void KeepsTheSpellingAsWritten()
    {
        var token = Assert.Single(MentionGrammar.Parse("@Keiri@Example"));

        Assert.Equal("Keiri", token.Handle);
        Assert.Equal("Example", token.Instance);
    }

    [Fact]
    public void ReadsAMentionAfterAnotherMark()
    {
        Assert.Equal([("keiri", (string?)null)], Parsed("@@keiri"));
    }
}
