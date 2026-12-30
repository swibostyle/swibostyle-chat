using System.Text.Json;

namespace SwiboStyle.Chat.Agents;

/// <summary>モデルが返した JSON を緩く読む小道具。</summary>
public static class JsonScan
{
    /// <summary>真偽値を、"true" や "yes"、1 や 0 の形も受けて読む。</summary>
    public static bool TryBool(JsonElement e, out bool value)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.True: value = true; return true;
            case JsonValueKind.False: value = false; return true;
            case JsonValueKind.Number when e.TryGetInt32(out var n): value = n != 0; return true;
            case JsonValueKind.String:
                var t = e.GetString()?.Trim().ToLowerInvariant();
                if (t is "true" or "yes" or "1") { value = true; return true; }
                if (t is "false" or "no" or "0") { value = false; return true; }
                break;
        }
        value = false;
        return false;
    }

    /// <summary>テキスト中の、括弧の釣り合ったトップレベルのオブジェクトを順に返す。文字列の中の波括弧は数えない。</summary>
    public static IEnumerable<string> JsonObjects(string text)
    {
        var depth = 0;
        var start = -1;
        var inString = false;
        var escape = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }
            switch (c)
            {
                case '"': inString = true; break;
                case '{':
                    if (depth == 0) start = i;
                    depth++;
                    break;
                case '}':
                    if (depth > 0 && --depth == 0 && start >= 0)
                        yield return text[start..(i + 1)];
                    break;
            }
        }
    }
}
