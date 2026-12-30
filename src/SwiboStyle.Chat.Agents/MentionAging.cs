namespace SwiboStyle.Chat.Agents;

/// <summary>呼びかけの古さから、モデルに添える注記を組む。</summary>
public static class MentionAging
{
    /// <summary>古さがしきい値（分）以上なら注記を返す。未満、またはしきい値が 0 以下なら null。</summary>
    public static string? Notice(long ageSeconds, int thresholdMinutes)
    {
        if (thresholdMinutes <= 0)
            return null;
        if (ageSeconds / 60 < thresholdMinutes)
            return null;
        return $"（この呼びかけは{AgeLabel(ageSeconds)}のものです。状況が変わって解決済みなら、無理に対応せず流してかまいません。）";
    }

    /// <summary>古さ（秒）を、粗い刻みの言葉にする。</summary>
    public static string AgeLabel(long ageSeconds)
    {
        var ageMin = ageSeconds / 60;
        if (ageMin < 5)
            return "たった今";
        if (ageMin < 120)
            return "少し前";
        if (ageMin < 1440)
            return $"約{ageMin / 60}時間前";
        var days = ageMin / 1440;
        return days < 60 ? $"約{days}日前" : $"約{days / 30}ヶ月前";
    }
}
