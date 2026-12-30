namespace SwiboStyle.Chat.Llm;

/// <summary>Wake-on-LAN のマジックパケット（102 バイト）を組む。</summary>
public static class WolPacket
{
    /// <summary>MAC アドレスの文字列を 6 バイトにする。形式が違えば <see cref="FormatException"/>。</summary>
    public static byte[] ParseMac(string mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        var hex = mac.Replace(":", "").Replace("-", "").Replace(".", "").Replace(" ", "").Trim();
        if (hex.Length != 12)
            throw new FormatException($"MAC アドレスの形式が不正です: '{mac}'（16進12桁が必要）。");
        var bytes = new byte[6];
        for (var i = 0; i < 6; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                throw new FormatException($"MAC アドレスに16進でない文字があります: '{mac}'。");
        }
        return bytes;
    }

    /// <summary>指定した MAC のマジックパケットを組む。</summary>
    public static byte[] Build(string mac)
    {
        var macBytes = ParseMac(mac);
        var packet = new byte[6 + 16 * 6];
        for (var i = 0; i < 6; i++)
            packet[i] = 0xFF;
        for (var rep = 0; rep < 16; rep++)
            Array.Copy(macBytes, 0, packet, 6 + rep * 6, 6);
        return packet;
    }
}
