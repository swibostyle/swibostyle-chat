namespace SwiboStyle.Chat.Llm;

/// <summary>
/// 本文にもツールにも達しない思考を、分量と時間から打ち切るかどうか判定する。
/// 分量が主な条件。時間だけでは、遅いのか暴走しているのか区別できないため。
/// </summary>
public static class ThinkingWatchdog
{
    /// <summary>時間の条件を効かせ始める分量の、charBudget に対する比。</summary>
    public const double TimeGateCharRatio = 0.5;

    /// <summary>思考が暴走しているか。chars は思考の文字数、elapsed は最初のトークンからの経過。</summary>
    public static bool Spiralled(int chars, TimeSpan elapsed, int charBudget, TimeSpan timeBudget)
    {
        if (charBudget > 0 && chars > charBudget)
            return true;
        if (timeBudget <= TimeSpan.Zero || elapsed <= timeBudget)
            return false;
        // 文字数の予算が無効（0 以下）なら、時間だけで切る。
        return charBudget <= 0 || chars > charBudget * TimeGateCharRatio;
    }
}
