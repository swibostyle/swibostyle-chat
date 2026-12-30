using System.Net;
using System.Net.Sockets;

namespace SwiboStyle.Chat.Llm;

/// <summary>MAC アドレスを検証して Wake-on-LAN を 1 回だけ送る。動作確認の画面などから使う。</summary>
public static class WolTest
{
    /// <summary>MAC を検証してマジックパケットを送る。戻り値は成否と利用者向けの文面。到達は確認できないので、成功は「送った」の意味。</summary>
    public static async Task<(bool Ok, string Message)> SendAsync(
        IWolSender sender, string? mac, string? broadcast, CancellationToken ct = default)
    {
        var m = mac?.Trim();
        if (string.IsNullOrWhiteSpace(m))
            return (false, "MAC アドレスが未設定です（WOL 無効）。");
        try
        {
            WolPacket.ParseMac(m);
        }
        catch (FormatException ex)
        {
            return (false, ex.Message);
        }
        var bc = string.IsNullOrWhiteSpace(broadcast) ? null : broadcast.Trim();
        // 送信側は IPAddress の解釈に失敗しても例外を投げないので、ここで IPv4 に限って先に弾く。
        if (bc is not null && (!IPAddress.TryParse(bc, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork))
            return (false, $"ブロードキャストアドレスが不正です: '{bc}'（IPv4 で指定してください・例 192.168.1.255）。");
        await sender.SendAsync(m, bc, ct);
        return (true, $"WOL パケットを送信しました（{m} → {bc ?? "255.255.255.255"}）。対象マシンが起きるか確認してください。");
    }
}
