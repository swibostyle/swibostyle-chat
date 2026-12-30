namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>グループの表の行。アプリの「現場」のような概念は、これを継承するか、同じ表に列を足して表す。</summary>
public class GroupRow
{
    /// <summary>ID。</summary>
    public required Guid Id { get; set; }

    /// <summary>名前。</summary>
    public required string Name { get; set; }
}
