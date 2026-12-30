# ターンの実行の部品（`SwiboStyle.Chat.Agents`）

**状態：一部の部品だけを実装した。ターンを実行する本体は、まだ無い。**

## いま入っているもの

データベースにもメッセージの配送にも触れない、純粋な判断と小道具だけを置いている。
依存するのは `SwiboStyle.Chat.Llm` と、.NET の拡張の抽象だけで、`SwiboStyle.Chat` には依存しない。

| 領域 | 型 | 役割 |
| --- | --- | --- |
| 会話の形 | `ConversationTrim` | 文脈が収まらないときに、最も古い道具の往復を一つ落とし、落としたことを注記で残す |
| | `AnchoredAdmission` | 別のチャンネルの行を、一本にまとめた会話のどこに載せるか |
| | `SystemMarker`・`RuntimeTags`・`CensoredFence` | 実行系が差し込む標識と枠、モデルに見せない区間。偽装を剥がすか封じる |
| | `AgentReply` | 推論と本文を分ける |
| 道具 | `ToolStatus`・`ToolCategory`・`ToolResultStamp` | 実行の結果の区分と分類、結果に添える回数と時刻 |
| | `ToolNameMatch`・`ToolTime`・`IToolBudget` | 名前の揺れの照合、時刻の引数の読み取り、日次の上限の口 |
| 判断 | `FollowThroughGate` | 述べた一手が果たされたか |
| | `NeutralClassifier`・`ToolCallJudge` | 分類の呼び出しと、本文の中の呼び出しらしい塊の判定 |
| | `PendingSignals`・`MentionAging`・`SpeechDedup`・`MemoRelevance` | 起動の理由の選び方、古い呼びかけの注記、言い直しの判定、関係する文書の選び方 |
| 実行中の管理 | `AgentActivity`・`AgentStopRequests`・`AgentThinkingStream` | 処理中の台帳、停止の要求、途中経過の配信（いずれもプロセス内で、保存しない） |
| | `RequestGate`・`PollingBackgroundService`・`JsonScan` | 直列化の門、定周期のサービスの基底、モデルの JSON を読む小道具 |

## 決めたこと

- **判断は、保存や配送から切り離した純粋な関数にする。** 単体で試せて、利用側の保存の形に引きずられない。
- **時計は .NET の `TimeProvider`。** オフセットの無い時刻の引数は、`TimeProvider` の地方時で解釈する。
- **`ToolStatus` の値の名前と並びは変えない。** 利用側が文字列で保存する。
- **結果に添える一行の形は、`ToolResultStamp` と `ConversationTrim` の約束である。** 片方だけ変えると、注記が結果の区分を読めなくなる。
- **モデルに渡す文面は日本語で固定している。** いまは差し替える口が無い。

## まだ無いもの

- 本文に書かれた道具の呼び出しの解析と封印。道具の引数の形の型が要る。
- 返事の投稿先と起床の決定。投稿先の候補の型と、呼び名を中立にする作業が要る。
- 引き継ぎの要約と出来事の年表。要約の保存先の口が要る。
- 道具の interface と実行時の文脈、ターンの実行の本体、起動の収集。

## 採らなかった案

- **ターンの実行の本体をまとめて移す**：データベースと業務の概念が織り込まれたまま移すと、部品が一つのアプリの形になる。
  依存の閉じた部分から移し、残りは口を決めてから移す。
- **独自の時計の interface を持つ**：`TimeProvider` で足りる（[LLM](llm.md) と同じ）。
