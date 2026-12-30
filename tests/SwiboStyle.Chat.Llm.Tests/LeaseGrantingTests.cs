using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Llm.Tests;

public class LeaseGrantingTests
{
    private static readonly IReadOnlyDictionary<string, ProviderSlotConfig> DefaultConfigs =
        new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(MaxConcurrent: 1, AcceptsBackgroundTasks: true),
            ["b"] = new ProviderSlotConfig(MaxConcurrent: 1, AcceptsBackgroundTasks: true),
        };

    private static readonly IReadOnlySet<int> NoBusyActors = new HashSet<int>();

    [Fact]
    public void Tier昇順_同tierはSeq昇順で付与される()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(1, true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Low, Seq: 1, Candidates: ["a"]),
            new LeaseWaiter(WorkTier.Medium, Seq: 2, Candidates: ["a"]),
            new LeaseWaiter(WorkTier.High, Seq: 3, Candidates: ["a"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal(WorkTier.High, plan[0].Waiter.Tier);
    }

    [Fact]
    public void 同tierはFifoでSeqの小さい方から付与される()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(1, true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 5, Candidates: ["a"]),
            new LeaseWaiter(WorkTier.Medium, Seq: 2, Candidates: ["a"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal(2, plan[0].Waiter.Seq);
    }

    [Fact]
    public void LowはBackgroundTasks非対応プロバイダに割り当てられず他候補へ回る()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["fast"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: false),
            ["slow"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Low, Seq: 1, Candidates: ["fast", "slow"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal("slow", plan[0].Provider);
    }

    [Fact]
    public void Lowは他候補が無ければ待機になりPlanの結果に含まれない()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["fast"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: false),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Low, Seq: 1, Candidates: ["fast"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Empty(plan);
    }

    [Fact]
    public void 高のピン先が塞がっていても低は別の空きプロバイダを使える()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["pinned"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: true),
            ["other"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: true),
        };
        var usedSlots = new Dictionary<string, int> { ["pinned"] = 1 };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.High, Seq: 1, Candidates: ["pinned"]),
            new LeaseWaiter(WorkTier.Low, Seq: 2, Candidates: ["other"]),
        };

        var plan = LeaseGranting.Plan(waiters, usedSlots, configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal(WorkTier.Low, plan[0].Waiter.Tier);
        Assert.Equal("other", plan[0].Provider);
    }

    [Fact]
    public void 高と低が同じプロバイダを待つときは高が先に付与される()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["shared"] = new ProviderSlotConfig(1, AcceptsBackgroundTasks: true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Low, Seq: 1, Candidates: ["shared"]),
            new LeaseWaiter(WorkTier.High, Seq: 2, Candidates: ["shared"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal(WorkTier.High, plan[0].Waiter.Tier);
    }

    [Fact]
    public void MaxConcurrentまで同時に付与される()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(2, true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["a"]),
            new LeaseWaiter(WorkTier.Medium, Seq: 2, Candidates: ["a"]),
            new LeaseWaiter(WorkTier.Medium, Seq: 3, Candidates: ["a"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Equal(2, plan.Count);
        Assert.Equal([1L, 2L], plan.Select(p => p.Waiter.Seq).OrderBy(s => s));
    }

    [Fact]
    public void 設定に無いプロバイダ名は無制限に付与される()
    {
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["ghost"]),
            new LeaseWaiter(WorkTier.Medium, Seq: 2, Candidates: ["ghost"]),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), DefaultConfigs, NoBusyActors);

        Assert.Equal(2, plan.Count);
        Assert.All(plan, p => Assert.Equal("ghost", p.Provider));
    }

    [Fact]
    public void 既知候補が満杯でも後続の未知候補には付与される()
    {
        var usedSlots = new Dictionary<string, int> { ["a"] = 1 };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["a", "ghost"]),
        };

        var plan = LeaseGranting.Plan(waiters, usedSlots, DefaultConfigs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal("ghost", plan[0].Provider);
    }

    [Fact]
    public void 空き0なら空の結果になる()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(1, true),
        };
        var usedSlots = new Dictionary<string, int> { ["a"] = 1 };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["a"]),
        };

        var plan = LeaseGranting.Plan(waiters, usedSlots, configs, NoBusyActors);

        Assert.Empty(plan);
    }

    [Fact]
    public void busyActorsに含まれるActorKeyの待機者はスロットを消費せず読み飛ばされる()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(2, true),
        };
        var busyActors = new HashSet<int> { 42 };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["a"], ActorKey: 42),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, busyActors);

        Assert.Empty(plan);
    }

    [Fact]
    public void 同一ActorKeyの2待機者はこのPlan内でも1件しか付与されない()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(5, true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Medium, Seq: 1, Candidates: ["a"], ActorKey: 7),
            new LeaseWaiter(WorkTier.Medium, Seq: 2, Candidates: ["a"], ActorKey: 7),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Single(plan);
        Assert.Equal(1, plan[0].Waiter.Seq);
    }

    [Fact]
    public void 同一ActorKeyがbusyでも別Actorの下位待機者は空きスロットを使える()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(2, true),
        };
        var busyActors = new HashSet<int> { 1 };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.High, Seq: 1, Candidates: ["a"], ActorKey: 1),
            new LeaseWaiter(WorkTier.Low, Seq: 2, Candidates: ["a"], ActorKey: 2),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, busyActors);

        Assert.Single(plan);
        Assert.Equal(2, plan[0].Waiter.ActorKey);
    }

    [Fact]
    public void ActorKeyがnullのタスクは排他対象外で同時に複数付与されうる()
    {
        var configs = new Dictionary<string, ProviderSlotConfig>
        {
            ["a"] = new ProviderSlotConfig(2, true),
        };
        var waiters = new[]
        {
            new LeaseWaiter(WorkTier.Low, Seq: 1, Candidates: ["a"], ActorKey: null),
            new LeaseWaiter(WorkTier.Low, Seq: 2, Candidates: ["a"], ActorKey: null),
        };

        var plan = LeaseGranting.Plan(waiters, new Dictionary<string, int>(), configs, NoBusyActors);

        Assert.Equal(2, plan.Count);
    }
}
