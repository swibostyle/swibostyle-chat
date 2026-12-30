namespace SwiboStyle.Chat.Agents.Tests;

internal static class TestEndStates
{
    public static ToolEndStates Instance { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["submitreport"] = "報告はまだ提出されていません",
        ["writelendingentry"] = "貸出記録にはまだ記帳されていません",
        ["updatememo"] = "メモはまだ更新されていません",
        ["openshelf"] = "書架はまだ開いていません",
        ["checkout"] = "まだ手続きを終えていません",
    });
}
