using SwiboStyle.Chat.Agents;
using static SwiboStyle.Chat.Agents.AnchoredAdmission;

namespace SwiboStyle.Chat.Agents.Tests;

public class AnchoredAdmissionTests
{
    private const long Window = 300;

    private static ChannelRow R(long id, long ts) => new(id, ts);

    private static Dictionary<long, (long Key, bool Backfill)> Map(List<Admitted> plan) =>
        plan.ToDictionary(a => a.RowId, a => (a.Key, a.Backfill));

    [Fact]
    public void 呼びかけの直前のやり取りを起点の位置に差し込み以後は混ぜる()
    {
        var rows = new[] { R(5, 0), R(9, 1000), R(10, 1010), R(12, 1100), R(13, 1200) };
        var anchors = new[] { new Anchor(11, 10, 1011) };

        var plan = Map(Plan(rows, anchors, backfill: 2, Window));

        Assert.Equal((11L, true), plan[9]);
        Assert.Equal((11L, true), plan[10]);
        Assert.False(plan.ContainsKey(5));
        Assert.Equal((12L, false), plan[12]);
        Assert.Equal((13L, false), plan[13]);
    }

    [Fact]
    public void 混ぜる時間を過ぎた行は次の呼びかけで差し込む()
    {
        var rows = new[] { R(10, 1000), R(12, 1100), R(20, 5000), R(30, 6000) };
        var anchors = new[] { new Anchor(11, 10, 1001), new Anchor(31, 30, 6001) };

        var plan = Map(Plan(rows, anchors, backfill: 5, Window));

        Assert.Equal((11L, true), plan[10]);
        Assert.Equal((12L, false), plan[12]);
        Assert.Equal((31L, true), plan[20]);
        Assert.Equal((31L, true), plan[30]);
    }

    [Fact]
    public void 混ぜた行は次の呼びかけで差し込み直さない()
    {
        var rows = new[] { R(10, 1000), R(12, 1100), R(20, 1200) };
        var anchors = new[] { new Anchor(11, 10, 1001), new Anchor(21, 20, 1201) };

        var plan = Plan(rows, anchors, backfill: 5, Window);

        Assert.Single(plan, a => a.RowId == 12);
        Assert.Equal((12L, false), Map(plan)[12]);
        Assert.Equal((20L, false), Map(plan)[20]);
    }

    [Fact]
    public void 古すぎて差し込まなかった行を後の呼びかけで掘り返さない()
    {
        var rows = new[] { R(1, 0), R(2, 1), R(3, 2), R(10, 1000), R(20, 9000) };
        var anchors = new[] { new Anchor(11, 10, 1001), new Anchor(21, 20, 9001) };

        var plan = Map(Plan(rows, anchors, backfill: 1, Window));

        Assert.Equal([10L, 20L], plan.Keys.Order());
    }

    [Fact]
    public void 新しい起点が来ても既に決まった行の扱いは変わらない()
    {
        var rows = new List<ChannelRow> { R(9, 990), R(10, 1000), R(12, 1100), R(15, 4000) };
        var anchors = new List<Anchor> { new(11, 10, 1001) };
        var before = Map(Plan(rows, anchors, backfill: 3, Window));

        rows.Add(R(30, 6000));
        anchors.Add(new Anchor(31, 30, 6001));
        var after = Map(Plan(rows, anchors, backfill: 3, Window));

        foreach (var (id, v) in before)
            Assert.Equal(v, after[id]);
        var newKeys = after.Where(kv => !before.ContainsKey(kv.Key)).Select(kv => kv.Value.Key).ToList();
        Assert.NotEmpty(newKeys);
        Assert.All(newKeys, k => Assert.True(k > before.Values.Max(v => v.Key)));
    }

    [Fact]
    public void 時間を0にすると起点より後ろは全部混ぜる()
    {
        var rows = new[] { R(10, 1000), R(12, 99999) };
        var anchors = new[] { new Anchor(11, 10, 1000) };

        var plan = Map(Plan(rows, anchors, backfill: 3, windowSeconds: 0));

        Assert.Equal((11L, true), plan[10]);
        Assert.Equal((12L, false), plan[12]);
    }

    [Fact]
    public void 参照先は差し込み件数が0でも載る()
    {
        var rows = new[] { R(9, 990), R(10, 1000) };
        var anchors = new[] { new Anchor(11, 10, 1000) };

        var plan = Map(Plan(rows, anchors, backfill: 0, Window));

        Assert.Equal((11L, true), plan[10]);
        Assert.False(plan.ContainsKey(9));
    }

    [Fact]
    public void 参照先が古い起点が後から来ても既に差し込んだ行を奪わない()
    {
        var rows = new List<ChannelRow> { R(10, 900), R(15, 950), R(20, 1000) };
        var anchors = new List<Anchor> { new(100, 20, 1001) };
        var before = Map(Plan(rows, anchors, backfill: 5, Window));

        anchors.Add(new Anchor(200, 10, 1002));
        var after = Map(Plan(rows, anchors, backfill: 5, Window));

        Assert.Equal((100L, true), before[15]);
        Assert.Equal(before, after);
    }

    [Fact]
    public void 先に張られた起点の時間内に来た行は後の起点に移らない()
    {
        var rows = new[] { R(10, 1000), R(12, 1100), R(30, 1150) };
        var anchors = new[] { new Anchor(11, 10, 1001), new Anchor(31, 30, 1151) };

        var plan = Map(Plan(rows, anchors, backfill: 5, Window));

        Assert.Equal((12L, false), plan[12]);
        Assert.Equal((30L, false), plan[30]);
    }
}
