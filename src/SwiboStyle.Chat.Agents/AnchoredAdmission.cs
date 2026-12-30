namespace SwiboStyle.Chat.Agents;

/// <summary>
/// 別のチャンネルの行を、一本にまとめた会話のどの位置に載せるかを決める。
/// 行の扱いは後から変わらない（まとめた会話は後ろに足すだけになり、モデルの前方一致キャッシュが保たれる）。
/// </summary>
public static class AnchoredAdmission
{
    /// <summary>起点。Id は起点の行、ReferencedId は起点が指すチャンネルの行、TsUnix は起点の時刻。</summary>
    public sealed record Anchor(long Id, long ReferencedId, long TsUnix);

    /// <summary>チャンネルの一行。</summary>
    public sealed record ChannelRow(long Id, long TsUnix);

    /// <summary>載せる行。Key は並び順の鍵、Backfill は起点の直前に差し込む行か。</summary>
    public sealed record Admitted(long RowId, long Key, bool Backfill);

    /// <summary>
    /// 一つのチャンネルの行と起点から、載せる行を決める。
    /// backfill は起点ごとに差し込む最大の件数（参照先は 0 以下でも載せる）。windowSeconds は起点の後の行を混ぜる時間（0 以下なら時間で切らない）。
    /// </summary>
    public static List<Admitted> Plan(IReadOnlyList<ChannelRow> rows, IReadOnlyList<Anchor> anchors, int backfill, long windowSeconds)
    {
        var ordered = rows.DistinctBy(r => r.Id).OrderBy(r => r.Id).ToList();
        var points = anchors.DistinctBy(a => a.Id).OrderBy(a => a.Id).ToList();
        var result = new List<Admitted>();
        // 起点は張られた順（Id 順）に処理し、まだ誰のものでもない行だけを取る。参照先の Id は単調とは限らないので、
        // 後から来た起点が、決まった行の鍵を変えないようにする。
        var claimed = new HashSet<long>();
        foreach (var a in points)
        {
            var candidates = ordered.Where(r => r.Id <= a.ReferencedId && !claimed.Contains(r.Id)).ToList();
            var take = Math.Max(0, backfill);
            for (var i = 0; i < candidates.Count; i++)
            {
                claimed.Add(candidates[i].Id);
                if (i >= candidates.Count - take || candidates[i].Id == a.ReferencedId)
                    result.Add(new Admitted(candidates[i].Id, a.Id, Backfill: true));
            }
            foreach (var r in ordered)
            {
                if (r.Id <= a.ReferencedId || claimed.Contains(r.Id))
                    continue;
                if (windowSeconds > 0 && r.TsUnix > a.TsUnix + windowSeconds)
                    continue;
                claimed.Add(r.Id);
                result.Add(new Admitted(r.Id, Math.Max(r.Id, a.Id), Backfill: false));
            }
        }
        return result;
    }
}
