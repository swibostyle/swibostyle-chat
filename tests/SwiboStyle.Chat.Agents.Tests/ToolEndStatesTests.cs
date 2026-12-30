namespace SwiboStyle.Chat.Agents.Tests;

public class ToolEndStatesTests
{
    [Fact]
    public void 終状態の名乗りは表で引き綴りを正規化し表に無ければ汎用文()
    {
        var states = TestEndStates.Instance;
        Assert.Equal("報告はまだ提出されていません", states.Describe("submit_report"));
        Assert.Equal("報告はまだ提出されていません", states.Describe("Submit-Report"));
        Assert.Equal("貸出記録にはまだ記帳されていません", states.Describe("write_lending_entry"));
        Assert.Equal("メモはまだ更新されていません", states.Describe("update_memo"));
        Assert.Equal("まだ手続きを終えていません", states.Describe("check_out"));
        Assert.Equal("read_catalog の効果はまだ何も起きていません", states.Describe("read_catalog"));
        Assert.Equal("submit_report の効果はまだ何も起きていません", ToolEndStates.Empty.Describe("submit_report"));
    }
}
