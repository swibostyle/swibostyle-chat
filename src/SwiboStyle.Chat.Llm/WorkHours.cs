namespace SwiboStyle.Chat.Llm;

internal static class WorkHours
{
    /// <summary>その日の分（0–1439）。</summary>
    public static int MinuteOfDay(DateTimeOffset local) => local.Hour * 60 + local.Minute;

    /// <summary>nowMin が帯 [startMin, endMin) に入るか。start &gt; end は日跨ぎ、start == end は帯なし。</summary>
    public static bool IsWithin(int nowMin, int startMin, int endMin)
    {
        if (startMin == endMin)
            return false;
        return startMin < endMin
            ? nowMin >= startMin && nowMin < endMin
            : nowMin >= startMin || nowMin < endMin;
    }
}
