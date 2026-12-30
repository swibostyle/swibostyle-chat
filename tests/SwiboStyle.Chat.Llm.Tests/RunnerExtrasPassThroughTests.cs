using System.Text.Json;
using SwiboStyle.Chat.Llm;
using SwiboStyle.Chat.Llm.Runner;

namespace SwiboStyle.Chat.Llm.Tests;

public class RunnerExtrasPassThroughTests
{
    [Fact]
    public void 予約キーはRunnerのもの()
    {
        Assert.Contains("id_slot", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("cache_prompt", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("messages", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("stream", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("return_progress", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("model", LlamaServerClient.ReservedBodyKeys);

        Assert.Contains("tool_choice", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("tools", LlamaServerClient.ReservedBodyKeys);
        Assert.Contains("max_tokens", LlamaServerClient.ReservedBodyKeys);

        Assert.DoesNotContain(RunnerExtras.ResponseFormat, LlamaServerClient.ReservedBodyKeys);
        Assert.DoesNotContain("top_k", LlamaServerClient.ReservedBodyKeys);
        Assert.DoesNotContain("grammar", LlamaServerClient.ReservedBodyKeys);
    }

    [Fact]
    public void 袋は既定で空_従来どおりの呼び出しになる()
    {
        var request = new RunnerChatRequest("m", [], null, null, null, "chat");
        Assert.Null(request.Extras);
        Assert.Null(request.ToolChoice);
    }

    [Fact]
    public void 袋は解釈されずそのまま運ばれる()
    {
        var schema = JsonSerializer.SerializeToElement(new { type = "object" });
        var request = new RunnerChatRequest("m", [], null, null, null, "chat",
            Extras: new Dictionary<string, JsonElement> { [RunnerExtras.ResponseFormat] = schema });

        var carried = Assert.Contains(RunnerExtras.ResponseFormat, (IReadOnlyDictionary<string, JsonElement>)request.Extras!);
        Assert.Equal(JsonValueKind.Object, carried.ValueKind);
        Assert.Equal("object", carried.GetProperty("type").GetString());
    }

    [Fact]
    public void ディスクに触りうる名前は通さない()
    {
        Assert.True(LlamaServerClient.LooksLikeFilesystemKey("slot_save_path"));
        Assert.True(LlamaServerClient.LooksLikeFilesystemKey("grammar_file"));
        Assert.True(LlamaServerClient.LooksLikeFilesystemKey("output_dir"));
        Assert.True(LlamaServerClient.LooksLikeFilesystemKey("OutputPath"));

        Assert.False(LlamaServerClient.LooksLikeFilesystemKey(RunnerExtras.ResponseFormat));
        Assert.False(LlamaServerClient.LooksLikeFilesystemKey("top_k"));
        Assert.False(LlamaServerClient.LooksLikeFilesystemKey("grammar"));
        Assert.False(LlamaServerClient.LooksLikeFilesystemKey("response_fields"));
        Assert.False(LlamaServerClient.LooksLikeFilesystemKey("logit_bias"));
    }

    private sealed record TypedSchema(string Type, string[] Required);

    [Fact]
    public void 封筒は両経路で同じ形になる()
    {
        var envelope = JsonSchemaEnvelope.CreateElement(new TypedSchema("object", ["handoff"]));

        var schema = envelope.GetProperty("json_schema").GetProperty("schema");
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.True(schema.TryGetProperty("required", out _));

        Assert.Equal("json_schema", envelope.GetProperty("type").GetString());
        Assert.Equal("structured_output", envelope.GetProperty("json_schema").GetProperty("name").GetString());
        Assert.True(envelope.GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    [Fact]
    public void 版上げの基準が書かれている()
    {
        Assert.Contains("構造", RunnerContract.VersionBumpCriterion);
        Assert.Contains("Extras", RunnerContract.VersionBumpCriterion);
        Assert.Equal(7, RunnerContract.Version);
    }
}
