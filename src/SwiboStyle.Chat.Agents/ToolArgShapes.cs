using System.Text.Json;

namespace SwiboStyle.Chat.Agents;

/// <summary>道具1つの引数の形（JSON Schema の <c>required</c> と <c>properties</c> のキー）。</summary>
public sealed record ToolArgShape(string Name, IReadOnlySet<string> Required, IReadOnlySet<string> All)
{
    /// <summary>
    /// 名前の無い JSON のキーの集合が、この道具の引数になるか（必須を全部含み、知らないキーを含まない）。空の集合は偽。
    /// </summary>
    public bool Matches(IReadOnlyCollection<string> keys)
    {
        if (keys.Count == 0)
            return false;
        foreach (var r in Required)
            if (!keys.Contains(r))
                return false;
        foreach (var k in keys)
            if (!All.Contains(k))
                return false;
        return true;
    }
}

/// <summary>
/// 登録した道具の引数の形の台帳。見た目の経験則でなくスキーマで、引数の形をしているかを判定する。
/// </summary>
public static class ToolArgShapes
{
    /// <summary>道具の名前とスキーマの組から台帳を作る。スキーマが読めない道具と、引数の無い道具は載せない。</summary>
    public static IReadOnlyList<ToolArgShape> From(IEnumerable<(string Name, object? ParametersSchema)> tools)
    {
        var shapes = new List<ToolArgShape>();
        foreach (var t in tools)
        {
            if (ReadShape(t.Name, t.ParametersSchema) is { } shape)
                shapes.Add(shape);
        }
        return shapes;
    }

    /// <summary>キーの集合が、どれかの道具の形に合うか。台帳が空なら偽。</summary>
    public static bool AnyMatches(IReadOnlyList<ToolArgShape>? shapes, IReadOnlyCollection<string> keys)
    {
        if (shapes is null || shapes.Count == 0)
            return false;
        foreach (var s in shapes)
            if (s.Matches(keys))
                return true;
        return false;
    }

    /// <summary>
    /// 道具 <paramref name="name"/> の形にキーの集合が合うか。台帳に無い道具は、判定材料が無いので真。
    /// <see cref="ToolArgShape.Matches"/> と違い、空の集合を弾かない（必須の無い道具の <c>{}</c> は正しい呼び出し）。
    /// </summary>
    public static bool Fits(IReadOnlyList<ToolArgShape>? shapes, string name, IReadOnlyCollection<string> keys)
    {
        if (shapes is null)
            return true;
        foreach (var s in shapes)
        {
            if (!string.Equals(s.Name, name, StringComparison.Ordinal))
                continue;
            foreach (var r in s.Required)
                if (!keys.Contains(r))
                    return false;
            foreach (var k in keys)
                if (!s.All.Contains(k))
                    return false;
            return true;
        }
        return true;
    }

    /// <summary>道具の引数の並び（<c>seconds*, spot</c>。<c>*</c> は必須）。台帳に無ければ null。</summary>
    public static string? Signature(IReadOnlyList<ToolArgShape>? shapes, string name)
    {
        if (shapes is null)
            return null;
        foreach (var s in shapes)
        {
            if (!string.Equals(s.Name, name, StringComparison.Ordinal))
                continue;
            var parts = s.All.OrderBy(k => s.Required.Contains(k) ? 0 : 1).ThenBy(k => k, StringComparer.Ordinal)
                .Select(k => s.Required.Contains(k) ? k + "*" : k);
            return string.Join(", ", parts);
        }
        return null;
    }

    /// <summary>スキーマをシリアライズして、キーと必須を読む。</summary>
    private static ToolArgShape? ReadShape(string name, object? schema)
    {
        if (schema is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(schema));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
                return null;
            var all = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in props.EnumerateObject())
                all.Add(p.Name);
            if (all.Count == 0)
                return null;
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in req.EnumerateArray())
                    if (r.ValueKind == JsonValueKind.String && r.GetString() is { } s)
                        required.Add(s);
            }
            return new ToolArgShape(name, required, all);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}

