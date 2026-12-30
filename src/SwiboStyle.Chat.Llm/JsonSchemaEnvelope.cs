using System.Text.Json;
using System.Text.Json.Serialization;

namespace SwiboStyle.Chat.Llm;

/// <summary>構造化出力の <c>response_format</c> を組む唯一の場所。HTTP の経路と Runner の経路が、同じ形と同じ直列化の設定を使う。</summary>
public static class JsonSchemaEnvelope
{
    /// <summary>直列化の設定。</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary><c>response_format</c> の中身。</summary>
    public static object Create(object jsonSchema) => new
    {
        type = "json_schema",
        json_schema = new { name = "structured_output", schema = jsonSchema, strict = true },
    };

    /// <summary>同じ中身を <see cref="JsonElement"/> で返す。</summary>
    public static JsonElement CreateElement(object jsonSchema) =>
        JsonSerializer.SerializeToElement(Create(jsonSchema), Options);
}
