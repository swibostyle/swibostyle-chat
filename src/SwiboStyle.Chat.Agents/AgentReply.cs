using SwiboStyle.Chat.Llm;

namespace SwiboStyle.Chat.Agents;

/// <summary>モデルの出力から、推論（思考タグの中身）と本文を分ける。閉じタグが無ければ、開始タグより後ろを推論とする。</summary>
public static class AgentReply
{
    /// <summary>思考タグを除いた本文。</summary>
    public static string Clean(string raw) => ThinkTags.Strip(raw);

    /// <summary>推論（思考タグの中身を連結したもの）と本文に分ける。</summary>
    public static (string Reasoning, string Answer) Split(string raw) => ThinkTags.Split(raw);
}
