using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class WolTestHelperTests
{
    private sealed class RecordingWol : IWolSender
    {
        public int Calls;
        public string? Mac;
        public string? Broadcast;
        public Task SendAsync(string mac, string? broadcast, CancellationToken ct = default)
        {
            Calls++;
            Mac = mac;
            Broadcast = broadcast;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task 有効なMACは送信して成功メッセージを返す()
    {
        var wol = new RecordingWol();
        var (ok, msg) = await WolTest.SendAsync(wol, " AA:BB:CC:DD:EE:FF ", "192.168.1.255");
        Assert.True(ok);
        Assert.Equal(1, wol.Calls);
        Assert.Equal("AA:BB:CC:DD:EE:FF", wol.Mac);
        Assert.Equal("192.168.1.255", wol.Broadcast);
        Assert.Contains("192.168.1.255", msg);
    }

    [Fact]
    public async Task ブロードキャスト空は既定255を表示しbroadcastはnullで送る()
    {
        var wol = new RecordingWol();
        var (ok, msg) = await WolTest.SendAsync(wol, "AABBCCDDEEFF", "   ");
        Assert.True(ok);
        Assert.Null(wol.Broadcast);
        Assert.Contains("255.255.255.255", msg);
    }

    [Fact]
    public async Task MAC未設定は送信せず失敗を返す()
    {
        var wol = new RecordingWol();
        var (ok, _) = await WolTest.SendAsync(wol, "   ", null);
        Assert.False(ok);
        Assert.Equal(0, wol.Calls);
    }

    [Fact]
    public async Task 不正なMACは送信せず失敗を返す()
    {
        var wol = new RecordingWol();
        var (ok, msg) = await WolTest.SendAsync(wol, "ZZ:XX", null);
        Assert.False(ok);
        Assert.Equal(0, wol.Calls);
        Assert.Contains("MAC", msg);
    }

    [Fact]
    public async Task 不正なブロードキャストは送信せず失敗を返す()
    {
        var wol = new RecordingWol();
        var (ok, msg) = await WolTest.SendAsync(wol, "AABBCCDDEEFF", "not-an-ip");
        Assert.False(ok);
        Assert.Equal(0, wol.Calls);
        Assert.Contains("ブロードキャスト", msg);
    }

    [Fact]
    public async Task IPv6ブロードキャストは送信せず失敗を返す()
    {
        var wol = new RecordingWol();
        var (ok, _) = await WolTest.SendAsync(wol, "AABBCCDDEEFF", "ff02::1");
        Assert.False(ok);
        Assert.Equal(0, wol.Calls);
    }
}
