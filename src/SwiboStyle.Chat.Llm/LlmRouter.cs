using System.Net.Http;
using Microsoft.Extensions.Logging;
using SwiboStyle.Chat.Llm.Health;

namespace SwiboStyle.Chat.Llm;

/// <summary>1 回の呼び出しの結果。Attempts は、この応答までに失敗または見送った候補。</summary>
public sealed record LlmTurn(string ProviderName, string Model, LlmChatResult Result, IReadOnlyList<LlmAttempt>? Attempts = null);

/// <summary>試した候補 1 件の結末。Skipped は呼ばずに見送った候補、Count は続けて同じだった試行の回数。</summary>
public sealed record LlmAttempt(string Provider, string? Model, string Reason, LlmFailureKind? Kind, bool Skipped = false, int Count = 1)
{
    /// <summary>1 行の表記（<c>プロバイダ/モデル: 理由</c>）。</summary>
    public override string ToString()
    {
        var line = Model is null ? $"{Provider}: {Reason}" : $"{Provider}/{Model}: {Reason}";
        return Count > 1 ? $"{line}（{Count}回）" : line;
    }

    /// <summary>失敗の種類の短い名前。</summary>
    public string Label => Skipped ? "見送り" : Kind switch
    {
        LlmFailureKind.Idle => "到達不能",
        LlmFailureKind.Disconnected => "切断",
        LlmFailureKind.Timeout => "無反応",
        LlmFailureKind.Degenerated => "縮退",
        LlmFailureKind.Stalled => "停滞",
        LlmFailureKind.ContextOverflow => "文脈超過",
        LlmFailureKind.HttpStatus => "HTTP エラー",
        LlmFailureKind.Protocol => "プロトコル不整合",
        _ => "その他",
    };
}

/// <summary>
/// プロバイダの到達性と <see cref="RoutingMode"/> でモデルを選ぶルータ。プロバイダを優先度の降順に試し、失敗したら次へ進む。
/// Prefer は選んだモデルを押し通し、どのサーバでも使えなければ Normal に移る。Normal はロード済みのモデルが選んだモデルより上ならそれを使う。Force は移らずにエラーにする。
/// プロバイダを指定すると最初に試し、失敗したら既定の順に移る（Force を除く）。
/// 到達できず WOL の対応時間帯なら、起こして同じプロバイダを再試行する。
/// </summary>
public sealed class LlmRouter(
    LlmProviderRegistry registry,
    ILlmClient client,
    ILlmBudget? budget = null,
    ILoadedModelProbe? probe = null,
    TimeProvider? timeProvider = null,
    IWolSender? wol = null,
    WolPolicy? wolPolicy = null,
    ProviderLeasePool? leasePool = null,
    ProviderHealthRegistry? health = null,
    ProviderHealthOptions? healthOptions = null,
    LlmServerStatsRegistry? stats = null,
    ILogger<LlmRouter>? logger = null,
    IRunnerPresence? runners = null,
    RunnerGracePolicy? runnerGrace = null)
{
    private readonly ILlmBudget _budget = budget ?? NullLlmBudget.Instance;
    private readonly ILoadedModelProbe _probe = probe ?? NullLoadedModelProbe.Instance;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly IWolSender _wol = wol ?? NullWolSender.Instance;
    private readonly WolPolicy _wolPolicy = wolPolicy ?? WolPolicy.Default;
    private readonly IRunnerPresence _runners = runners ?? NullRunnerPresence.Instance;
    private readonly RunnerGracePolicy _runnerGrace = runnerGrace ?? RunnerGracePolicy.Default;
    private readonly long _healthRedWindowSeconds = (healthOptions?.RedWindowMinutes ?? 5) * 60L;

    /// <summary>想定する応答モデルの Rank が smallTierMaxRank 以下か。解決できなければ true。</summary>
    public bool IsSmallTier(RoutingMode mode, string? preferredModel, string? preferredProvider, int smallTierMaxRank)
    {
        var model = ResolveExpectedModel(mode, preferredModel, preferredProvider);
        return model is null || model.Rank <= smallTierMaxRank;
    }

    /// <summary>実効のコンテキスト長。設定が無ければプロバイダに問い合わせ、取れなければ null。</summary>
    public async Task<int?> ResolveContextTokensAsync(string providerName, string modelName, CancellationToken ct = default)
    {
        var provider = registry.Ordered.FirstOrDefault(p => p.Name == providerName);
        if (provider is null)
            return null;
        if (provider.Models.FirstOrDefault(m => m.Name == modelName)?.ContextTokens is int set)
            return set;
        if (client is IModelContextProbe probe)
            return await probe.GetModelContextTokensAsync(provider, modelName, ct);
        return null;
    }

    /// <summary>使う見込みのモデル（ロード済みは考慮しない）。</summary>
    private LlmModelInfo? ResolveExpectedModel(RoutingMode mode, string? prefModel, string? pin)
        => BuildBaseCandidates(mode, requireVision: false, prefModel, pin).FirstOrDefault().Model;

    /// <summary>指定したプロバイダ（無指定なら既定の順）に vision のモデルがあるか。</summary>
    public bool HasVisionCandidate(string? pinnedProvider = null)
    {
        var seq = ResolvePin(pinnedProvider) is { } pinned ? [pinned] : registry.DefaultChain;
        return seq.Any(p => p.HasVision);
    }

    /// <summary>フォールバック先を含めた候補に vision のモデルがあるか。</summary>
    public bool HasVisionCandidate(RoutingMode mode, string? pinnedProvider)
    {
        var pinned = ResolvePin(pinnedProvider);
        if (pinned is null)
            return registry.DefaultChain.Any(p => p.HasVision);
        if (mode == RoutingMode.Force)
            return pinned.HasVision;
        return pinned.HasVision || registry.DefaultChain.Any(p => p.HasVision);
    }

    /// <summary>
    /// チャットを実行し、失敗したら次の候補へ進む。
    /// jsonSchema と toolChoice は、対応するクライアントにだけ渡す。非対応なら通常の呼び出しになる。
    /// tier はリース外の呼び出しの優先度で、Low はプロセス内のプロバイダを使わない。leasedProvider は呼び出し側がリースを持つプロバイダで、最初に試す。
    /// </summary>
    public async Task<LlmTurn> ChatAsync(
        IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolSpec>? tools = null,
        bool requireVision = false,
        RoutingMode mode = RoutingMode.Normal,
        string? preferredModel = null,
        string? preferredProvider = null,
        Action<LlmDelta>? onDelta = null,
        string? reasoningEffort = null,
        CancellationToken ct = default,
        object? jsonSchema = null,
        string? leasedProvider = null,
        WorkTier tier = WorkTier.Medium,
        string purpose = "chat",
        LlmToolChoice? toolChoice = null)
    {
        using var purposeScope = LlmCallScope.EnterPurpose(purpose);

        var candidates = await BuildCandidatesAsync(mode, requireVision, preferredModel, preferredProvider, ct);

        // 到達性の悪い候補を後ろへ回す（除外はしない）。指定したプロバイダは常に先頭。
        if (health is not null)
        {
            var snapshot = health.Snapshot();
            var healthNowUnix = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var healthNowMin = WorkHours.MinuteOfDay(_timeProvider.GetLocalNow());
            var pinnedName = ResolvePin(preferredProvider)?.Name;
            candidates = candidates
                .OrderBy(c =>
                {
                    if (c.Provider.Name == pinnedName)
                        return 0;
                    var color = ProviderHealthStatus.ColorFor(c.Provider, snapshot, healthNowUnix, healthNowMin, _healthRedWindowSeconds);
                    return color is ProviderHealthColor.Red or ProviderHealthColor.Gray ? 2 : 1;
                })
                .ToList();
        }

        // リース済みのプロバイダを最初に試す。候補は限定せず、並べ替えるだけ。
        if (leasedProvider is { Length: > 0 })
            candidates = candidates.OrderBy(c => c.Provider.Name == leasedProvider ? 0 : 1).ToList();

        logger?.LogDebug("候補チェーン: {Chain}", string.Join(" → ", candidates.Select(c => $"{c.Provider.Name}/{c.Model.Name}")));

        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                mode == RoutingMode.Force ? "強制モードの選好モデルが利用できるサーバがありません。"
                : requireVision ? "vision 対応の有効な LLM プロバイダがありません。"
                : "有効な LLM プロバイダがありません。プロバイダを登録してください。");
        }

        Exception? last = null;
        // ライブ表示に失敗した試行の出力が残っているか。次の試行の前に Reset を出す。
        var liveDirty = false;
        // この試行で、呼び出し側へ片を流したか。クライアントが例外に印を付けるかに頼らず、ルータ自身が覚える
        // （印を付け忘れたクライアントの途中出力が、次の候補の出力の前に残るのを防ぐ）。
        var forwarded = false;
        Action<LlmDelta>? trackedDelta = onDelta is null ? null : d =>
        {
            Volatile.Write(ref forwarded, true);
            onDelta(d);
        };
        // コンテキスト超過は最後まで保持し、全滅時の原因にする（呼び出し側が文脈を縮めて再試行できるように）。
        Exception? contextOverflow = null;
        var attempts = new List<LlmAttempt>();
        void RecordAttempt(LlmAttempt entry)
        {
            if (attempts.Count > 0 && attempts[^1] with { Count = entry.Count } == entry)
                attempts[^1] = attempts[^1] with { Count = attempts[^1].Count + 1 };
            else
                attempts.Add(entry);
        }
        void AnnotateLastAttempt(string providerName, string note)
        {
            if (attempts.Count > 0 && attempts[^1].Provider == providerName && !attempts[^1].Skipped)
                attempts[^1] = attempts[^1] with { Reason = $"{attempts[^1].Reason}（{note}）" };
        }
        var nowMin = WorkHours.MinuteOfDay(_timeProvider.GetLocalNow());
        foreach (var (provider, model) in candidates)
        {
            // 文脈超過のあとは、プロセス内の小型モデルへ降格しない。長い文脈が黙って劣化するため。
            if (provider.Kind == LlmProviderKind.Local && contextOverflow is not null)
            {
                RecordAttempt(new(provider.Name, null, "文脈超過のためスキップ（床は文脈長の逃げ場にしない）", null, Skipped: true));
                continue;
            }

            // プロセス内のプロバイダは緊急のフォールバックなので、背景の作業を受けない。
            if (provider.Kind == LlmProviderKind.Local && tier == WorkTier.Low)
            {
                last ??= new InvalidOperationException(
                    $"背景タスク（Low tier）は in-process プロバイダ「{provider.Name}」を使えません（緊急フォールバックの床を塞がない）。");
                RecordAttempt(new(provider.Name, null, "Low tier のためスキップ（床は背景タスクを受けない）", null, Skipped: true));
                continue;
            }

            ProviderLease? callLease;
            try
            {
                callLease = await AcquireCallLeaseAsync(provider, tier, leasedProvider, ct);
            }
            catch (InvalidOperationException ex)
            {
                last = ex;
                RecordAttempt(new(provider.Name, model.Name, Brief(ex.Message), null, Skipped: true));
                continue;
            }
            await using var _ = callLease;

            // 枠は呼ぶ前に予約する。判定と加算を分けると、並行の呼び出しが同じ残りを通る。
            var decision = await _budget.TryReserveAsync(provider.Id, ct);
            if (!decision.Allowed)
            {
                last = new InvalidOperationException(decision.Reason ?? $"プロバイダ「{provider.Name}」はバジェット上限です。");
                RecordAttempt(new(provider.Name, model.Name, "バジェット上限", null, Skipped: true));
                continue;
            }

            // 成功しなければ予約を戻す。解放は、取り消されていないトークンで行う。
            var succeeded = false;
            try
            {
                async Task<LlmTurn?> TryOnceAsync()
                {
                    if (liveDirty)
                    {
                        onDelta?.Invoke(LlmDelta.Reset);
                        liveDirty = false;
                    }
                    Volatile.Write(ref forwarded, false);
                    try
                    {
                        var keepAlive = provider.KeepAliveFor(model);
                        var result = jsonSchema is not null && client is IJsonSchemaClient schemaClient
                            ? await schemaClient.ChatWithJsonSchemaAsync(provider, model.Name, messages, jsonSchema, keepAlive, reasoningEffort, ct)
                            : toolChoice is not null && client is IToolChoiceClient toolChoiceClient
                                ? await toolChoiceClient.ChatStreamAsync(provider, model.Name, messages, tools, keepAlive, reasoningEffort, trackedDelta, toolChoice, ct)
                            : client is ILlmStreamingClient streaming
                                ? await streaming.ChatStreamAsync(provider, model.Name, messages, tools, keepAlive, reasoningEffort, trackedDelta, ct)
                                : await client.ChatAsync(provider, model.Name, messages, tools, keepAlive, ct);
                        health?.ReportCallOk(provider.Name, _timeProvider.GetUtcNow().ToUnixTimeSeconds());
                        if (result.ServerStats is { } serverStats)
                        {
                            stats?.Report(provider.Name, model.Name, purpose, serverStats, _timeProvider.GetUtcNow().ToUnixTimeSeconds());
                            LogServerStats(provider.Name, model.Name, purpose, serverStats);
                        }
                        return new LlmTurn(provider.Name, model.Name, result, attempts.Count > 0 ? attempts.ToArray() : null);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        last = ex;
                        if (Volatile.Read(ref forwarded) || IsStreamedOutput(ex))
                            liveDirty = true;
                        if (IsSlowTimeout(ex))
                            health?.ReportCallSlow(provider.Name, _timeProvider.GetUtcNow().ToUnixTimeSeconds(), Brief(ex.Message));
                        else
                            health?.ReportCallError(provider.Name, _timeProvider.GetUtcNow().ToUnixTimeSeconds(), Brief(ex.Message), reachable: !IsReachabilityFailure(ex));
                        logger?.LogWarning("プロバイダ {Provider}／{Model} の呼び出しに失敗（次の候補へ）：{Message}",
                            provider.Name, model.Name, ex.Message);
                        RecordAttempt(new(provider.Name, model.Name, Brief(ex.Message), FailureKindOf(ex)));
                        if (contextOverflow is null && IsContextOverflow(ex))
                            contextOverflow = ex;
                        return null;
                    }
                }

                // 呼ぶ前の在席を覚える。失敗後の在席だけでは、登録が間に合ったのか、接続済みで別の理由で失敗したのかを区別できない。
                var connectedBefore = provider.Kind == LlmProviderKind.Runner ? _runners.IsConnected(provider.Name) : null;

                if (await TryOnceAsync() is { } turn)
                {
                    succeeded = true;
                    return turn;
                }

                // Runner の再接続を扱う。起動直後と切断の直後は、WOL を送らずに待つ。
                // 接続し直していればすぐに 1 回投げ直す。最初から接続済みで失敗した場合は投げ直さない（重い生成を繰り返さないため）。
                // 切断のあとの再送は、相手に届いたものは 1 回まで。届いたかは、送信の経路が <see cref="LlmRequestException.Dispatched"/> で示す。
                var originDisconnect = IsRunnerDisconnect(last);
                var resentAfterDisconnect = false;
                if (IsReachabilityFailure(last) && provider.Kind == LlmProviderKind.Runner
                    && _runners.IsConnected(provider.Name) is bool connectedNow)
                {
                    var deadline = DateTimeOffset.FromUnixTimeSeconds(_runners.HostStartedTsUnix) + _runnerGrace.StartupGrace;
                    var inStartupGrace = _timeProvider.GetUtcNow() < deadline;
                    var disconnected = IsRunnerDisconnect(last);
                    if (connectedNow && (connectedBefore == false || disconnected))
                    {
                        logger?.LogInformation(disconnected
                            ? "Runner {Provider} は要求の途中で切断されましたが、いま接続しています。待たずに1回だけ投げ直します。"
                            : "Runner {Provider} は呼び出し直後に登録されました。待たずに1回だけ投げ直します。", provider.Name);
                        if (await TryOnceAsync() is { } raced)
                        {
                            succeeded = true;
                            return raced;
                        }
                        resentAfterDisconnect = disconnected && IsDispatched(last);
                    }
                    else if (!connectedNow && (inStartupGrace
                        || (disconnected && !provider.IsWolWindow(nowMin) && _runnerGrace.DisconnectWait > TimeSpan.Zero)))
                    {
                        if (inStartupGrace)
                            logger?.LogInformation(
                                "Runner {Provider} は未接続ですが Host 起動直後（猶予 {Seconds:0} 秒）です。WOL は送らず再接続を待ちます。",
                                provider.Name, _runnerGrace.StartupGrace.TotalSeconds);
                        else
                            logger?.LogInformation(
                                "Runner {Provider} は要求の途中で切断されました。WOL の起床待ちに乗らないため、再接続を最大 {Seconds:0} 秒待ちます。",
                                provider.Name, _runnerGrace.DisconnectWait.TotalSeconds);
                        // 時計を止めたテストでも終わるように、回数にも上限を置く。
                        var budget = inStartupGrace ? _runnerGrace.StartupGrace : _runnerGrace.DisconnectWait;
                        var maxPolls = _runnerGrace.PollInterval > TimeSpan.Zero
                            ? (int)Math.Ceiling(budget / _runnerGrace.PollInterval)
                            : 0;
                        for (var poll = 0; poll < maxPolls
                            && (!inStartupGrace || _timeProvider.GetUtcNow() < deadline)
                            && _runners.IsConnected(provider.Name) == false; poll++)
                        {
                            await Task.Delay(_runnerGrace.PollInterval, ct);
                        }
                        var connectedAfterWait = _runners.IsConnected(provider.Name);
                        if (connectedAfterWait == true)
                        {
                            if (await TryOnceAsync() is { } reconnected)
                            {
                                succeeded = true;
                                return reconnected;
                            }
                            resentAfterDisconnect = originDisconnect && IsDispatched(last);
                        }
                        else if (connectedAfterWait == false && disconnected && !inStartupGrace && maxPolls > 0)
                        {
                            AnnotateLastAttempt(provider.Name,
                                $"再接続を {_runnerGrace.DisconnectWait.TotalSeconds:0} 秒待って戻らず");
                        }
                    }
                }

                // WOL は到達できない失敗のときだけ。
                if (IsReachabilityFailure(last) && provider.WolEnabled && !provider.IsWolWindow(nowMin))
                {
                    logger?.LogInformation("プロバイダ {Provider} は到達不可ですが WOL 対応時間帯外のため送らず、次の候補へ進みます。",
                        provider.Name);
                }
                if (IsReachabilityFailure(last) && provider.IsWolWindow(nowMin) && !resentAfterDisconnect)
                {
                    var (wakeAttempts, wakeInterval) = provider.Kind == LlmProviderKind.Runner
                        ? (_wolPolicy.RunnerAttempts, _wolPolicy.RunnerInterval)
                        : (_wolPolicy.Attempts, _wolPolicy.Interval);
                    logger?.LogInformation("プロバイダ {Provider} は到達不可。WOL を送信し、起床を最大{Seconds:0}秒待ちます。",
                        provider.Name, wakeAttempts * wakeInterval.TotalSeconds);
                    await _wol.SendAsync(provider.WolMac!, provider.WolBroadcast, ct);
                    for (var attempt = 0; attempt < wakeAttempts; attempt++)
                    {
                        await Task.Delay(wakeInterval, ct);
                        if (await TryOnceAsync() is { } retry)
                        {
                            succeeded = true;
                            return retry;
                        }
                        var deliveredResend = originDisconnect && IsDispatched(last);
                        if (!IsReachabilityFailure(last) || IsRunnerDisconnect(last) || deliveredResend)
                            break;
                    }
                }
            }
            finally
            {
                if (!succeeded)
                    await _budget.ReleaseAsync(provider.Id, decision.ReservedDay, CancellationToken.None);
            }
        }

        var summary = attempts.Count > 0 ? $"試行：{string.Join("／", attempts)}" : "";
        throw new InvalidOperationException($"全プロバイダで生成に失敗しました。{summary}", contextOverflow ?? last);
    }

    /// <summary>
    /// リース外のプロバイダの呼び出しを数える。
    /// プロセス内は空きを待つ。HTTP は待たずに数えるだけにする（リースを持ったまま互いの空きを待つとデッドロックするため）。
    /// </summary>
    private async Task<ProviderLease?> AcquireCallLeaseAsync(
        LlmProviderConfig provider, WorkTier tier, string? leasedProvider, CancellationToken ct)
    {
        if (leasePool is null || provider.Name == leasedProvider || provider.Name == ProviderLeaseScope.Current)
            return null;
        var displayActor = ProviderLeaseScope.CurrentActorKey;
        if (provider.Kind == LlmProviderKind.Local)
            return await leasePool.AcquireAsync(tier, [provider.Name], actorKey: null, ct, displayActorKey: displayActor);
        return leasePool.BeginCall(provider.Name, displayActor);
    }

    /// <summary>エラーの本文を 160 文字に縮める。</summary>
    private static string Brief(string message)
    {
        var s = message.ReplaceLineEndings(" ").Trim();
        return s.Length <= 160 ? s : s[..160] + "…";
    }

    private void LogServerStats(string provider, string model, string purpose, OllamaServerStats s)
    {
        if (logger is null)
            return;
        var prefillTokPerSec = s.PromptEvalCount is > 0 && s.PromptEvalDurationNs is > 0
            ? (s.PromptEvalCount.Value / (s.PromptEvalDurationNs.Value / 1_000_000_000.0)).ToString("0.0") : "-";
        var decodeTokPerSec = s.EvalCount is > 0 && s.EvalDurationNs is > 0
            ? (s.EvalCount.Value / (s.EvalDurationNs.Value / 1_000_000_000.0)).ToString("0.0") : "-";
        var loadMs = s.LoadDurationNs is long ld ? (ld / 1_000_000.0).ToString("0.0") : "-";
        logger.LogDebug(
            "LlmRouter: サーバ統計 provider={Provider} model={Model} purpose={Purpose} prefill={Prefill}tok/s decode={Decode}tok/s load={Load}ms prompt_eval_count={PromptEvalCount}",
            provider, model, purpose, prefillTokPerSec, decodeTokPerSec, loadMs, s.PromptEvalCount);
    }

    private static bool IsSlowTimeout(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is LlmRequestException { Kind: LlmFailureKind.Timeout })
                return true;
        return false;
    }

    private static bool IsContextOverflow(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is LlmRequestException { Kind: LlmFailureKind.ContextOverflow })
                return true;
        return false;
    }

    /// <summary>送信のあとで Runner の接続が落ちたか。</summary>
    public static bool IsRunnerDisconnect(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is LlmRequestException { Kind: LlmFailureKind.Disconnected })
                return true;
        }
        return false;
    }

    /// <summary>要求が相手に届いてから失敗したか。</summary>
    public static bool IsDispatched(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is LlmRequestException { Dispatched: true })
                return true;
        }
        return false;
    }

    /// <summary>失敗の前に、出力を途中まで流したか。</summary>
    public static bool IsStreamedOutput(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is LlmRequestException { StreamedOutput: true })
                return true;
        }
        return false;
    }

    /// <summary>記録する失敗の種類。素の接続の失敗は Idle、種類の分からないものは null。</summary>
    public static LlmFailureKind? FailureKindOf(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case LlmRequestException r:
                    return r.Kind;
                case HttpRequestException:
                case TimeoutException:
                case System.Net.Sockets.SocketException:
                    return LlmFailureKind.Idle;
            }
        }
        return null;
    }

    /// <summary>WOL と再試行の対象になる、到達できない失敗か。HTTP のエラーや、応答のあとの打ち切りは含まない。</summary>
    public static bool IsReachabilityFailure(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case LlmRequestException r:
                    return r.Kind is LlmFailureKind.Idle or LlmFailureKind.Disconnected;
                case HttpRequestException:
                case TimeoutException:
                case System.Net.Sockets.SocketException:
                    return true;
            }
        }
        return false;
    }

    /// <summary>モードに従って候補を順に作る。ロード済みのモデルは Normal の候補にだけ反映する。</summary>
    private async Task<List<(LlmProviderConfig Provider, LlmModelInfo Model)>> BuildCandidatesAsync(
        RoutingMode mode, bool requireVision, string? prefModel, string? pin, CancellationToken ct)
    {
        var list = new List<(LlmProviderConfig, LlmModelInfo)>();
        foreach (var (p, baseModel, normal) in BuildBaseCandidates(mode, requireVision, prefModel, pin))
        {
            if (!normal)
            {
                list.Add((p, baseModel));
                continue;
            }
            var loaded = await _probe.GetLoadedAsync(p, ct);
            var hot = p.BestHot(loaded, requireVision);
            list.Add((p, hot is not null && hot.Rank > baseModel.Rank ? hot : baseModel));
        }
        return Dedup(list);
    }

    /// <summary>ロード済みを考慮しない候補の列。Normal は、ロード済みのモデルで置き換えてよい候補。</summary>
    private List<(LlmProviderConfig Provider, LlmModelInfo Model, bool Normal)> BuildBaseCandidates(
        RoutingMode mode, bool requireVision, string? prefModel, string? pin)
    {
        var pinned = ResolvePin(pin);
        // 指定したプロバイダは先頭にし、失敗したら既定の順に移る。Force はそのサーバだけ。
        var primary = pinned is not null ? new[] { pinned } : registry.DefaultChain;

        var list = new List<(LlmProviderConfig, LlmModelInfo, bool)>();

        if (mode is RoutingMode.Prefer or RoutingMode.Force)
        {
            foreach (var p in primary)
            {
                var target = prefModel is { Length: > 0 } ? p.FindModel(prefModel, requireVision) : p.BestModel(requireVision);
                if (target is not null)
                    list.Add((p, target, false));
            }
            if (mode == RoutingMode.Prefer)
                AppendNormalBase(list, primary, requireVision, prefModel);
        }
        else
        {
            AppendNormalBase(list, primary, requireVision, prefModel);
        }

        if (pinned is not null && mode != RoutingMode.Force)
            AppendNormalBase(list, registry.DefaultChain, requireVision, prefModel);

        return list;
    }

    private static void AppendNormalBase(
        List<(LlmProviderConfig, LlmModelInfo, bool)> list, IReadOnlyList<LlmProviderConfig> seq,
        bool requireVision, string? prefModel)
    {
        foreach (var p in seq)
        {
            var baseModel = (prefModel is { Length: > 0 } ? p.FindModel(prefModel, requireVision) : null)
                            ?? p.LeastModel(requireVision);
            if (baseModel is not null)
                list.Add((p, baseModel, true));
        }
    }

    private static List<(LlmProviderConfig Provider, LlmModelInfo Model)> Dedup(
        List<(LlmProviderConfig Provider, LlmModelInfo Model)> list)
    {
        var seen = new HashSet<(int, string)>();
        var result = new List<(LlmProviderConfig, LlmModelInfo)>();
        foreach (var c in list)
            if (seen.Add((c.Provider.Id, c.Model.Name)))
                result.Add(c);
        return result;
    }

    private LlmProviderConfig? ResolvePin(string? pin)
        => pin is { Length: > 0 } ? registry.Ordered.FirstOrDefault(p => p.Name == pin) : null;

    /// <summary>ツール無しの補完。</summary>
    public async Task<LlmCompletion> CompleteAsync(
        IReadOnlyList<LlmChatMessage> messages,
        bool requireVision = false,
        string? preferredModel = null,
        CancellationToken ct = default)
    {
        var turn = await ChatAsync(messages, tools: null, requireVision, RoutingMode.Normal, preferredModel, ct: ct);
        return new LlmCompletion(turn.ProviderName, turn.Model, turn.Result.Content ?? "");
    }
}
