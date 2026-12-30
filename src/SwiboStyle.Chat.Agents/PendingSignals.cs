namespace SwiboStyle.Chat.Agents;

/// <summary>未処理の合図から、起動の理由を選ぶ。緊急があれば緊急をすべて束ね、無ければ最新の一件を選ぶ。</summary>
public static class PendingSignals
{
    /// <summary>未処理の合図一件。</summary>
    public readonly record struct Item(long TsUnix, long Id, bool Urgent);

    /// <summary>
    /// 選んだ結果。TriggerIds は起動の理由にする合図、TriggerTs は優先度に使う時刻、
    /// SnapshotTs は未処理全体の最新の時刻（読み取り位置はここまでしか進めない。実行中に届いた合図を読み飛ばさないため）。
    /// </summary>
    public readonly record struct Selection(IReadOnlyList<long> TriggerIds, long TriggerTs, long SnapshotTs, bool Urgent);

    /// <summary>時刻と Id の昇順に並んだ未処理の合図から選ぶ。空なら null。</summary>
    public static Selection? Select(IReadOnlyList<Item> pending)
    {
        if (pending.Count == 0)
            return null;

        var snapshotTs = pending[^1].TsUnix;
        var urgent = pending.Where(p => p.Urgent).ToList();
        if (urgent.Count > 0)
            return new Selection(urgent.Select(u => u.Id).ToArray(), urgent[0].TsUnix, snapshotTs, true);

        var newest = pending[^1];
        return new Selection([newest.Id], newest.TsUnix, snapshotTs, false);
    }
}
