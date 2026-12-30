namespace SwiboStyle.Chat.Llm;

/// <summary>プロバイダのスロット設定。AcceptsBackgroundTasks が false なら <see cref="WorkTier.Low"/> の作業を割り当てない。</summary>
public sealed record ProviderSlotConfig(int MaxConcurrent, bool AcceptsBackgroundTasks);

/// <summary>空きを待つ 1 件。Candidates は試す順。ActorKey は同じ値の同時実行を防ぐ排他の鍵（null は対象外）。DisplayActorKey は表示専用で、付与の判定には使わない。</summary>
public sealed record LeaseWaiter(WorkTier Tier, long Seq, IReadOnlyList<string> Candidates, int? ActorKey = null, int? DisplayActorKey = null);

/// <summary>空きスロットへ待機者を割り付ける純粋な規則。ActorKey の排他も同じ判定に入れる（別のロックにするとロックの順序が逆になりデッドロックしうる）。</summary>
public static class LeaseGranting
{
    /// <summary>
    /// (Tier, Seq) の順に、候補のうち最初に空きがあるプロバイダへ割り当てる。同じ ActorKey が実行中の待機者は飛ばす。
    /// 設定に無いプロバイダ名は数えずに付与する（飛ばすと、待機者が永久に付与されないことがある）。
    /// </summary>
    public static IReadOnlyList<(LeaseWaiter Waiter, string Provider)> Plan(
        IReadOnlyList<LeaseWaiter> waiters,
        IReadOnlyDictionary<string, int> usedSlots,
        IReadOnlyDictionary<string, ProviderSlotConfig> configs,
        IReadOnlySet<int> busyActors)
    {
        var remaining = configs.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.MaxConcurrent - (usedSlots.TryGetValue(kv.Key, out var used) ? used : 0));

        var assignedActors = new HashSet<int>();
        var result = new List<(LeaseWaiter Waiter, string Provider)>();
        foreach (var waiter in waiters.OrderBy(w => w.Tier).ThenBy(w => w.Seq))
        {
            if (waiter.ActorKey is int actorKey && (busyActors.Contains(actorKey) || assignedActors.Contains(actorKey)))
                continue;

            foreach (var candidate in waiter.Candidates)
            {
                if (configs.TryGetValue(candidate, out var config))
                {
                    if (waiter.Tier == WorkTier.Low && !config.AcceptsBackgroundTasks)
                        continue;

                    if (remaining[candidate] <= 0)
                        continue;

                    remaining[candidate]--;
                }

                result.Add((waiter, candidate));
                if (waiter.ActorKey is int assignedActor)
                    assignedActors.Add(assignedActor);
                break;
            }
        }

        return result;
    }
}
