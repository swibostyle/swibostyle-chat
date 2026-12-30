namespace SwiboStyle.Chat.Llm.Runner;

/// <summary>
/// スロットが画像や音声のトークンを持っていて退避や消去ができない、という古い llama-server の制約（HTTP 501）。
/// 呼び出し側は失敗ではなく既知の制約として扱う。
/// </summary>
public sealed class LlamaSlotHasMediaException(string message) : Exception(message);
