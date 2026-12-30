# LLM のプロバイダとルーティング

`SwiboStyle.Chat.Llm` は、LLM のプロバイダの登録、呼び出すモデルの選択、失敗したときの切り替えを受け持つ。
`SwiboStyle.Chat` には依存せず、単独で使える。

## 入っているもの

| 領域 | 中身 |
| --- | --- |
| クライアント | OpenAI 互換の API と Ollama の API の呼び出し、ストリーミング、ツール呼び出し、構造化出力 |
| ルータ | プロバイダの優先度、モデルの選び方（通常・優先・強制）、失敗したときの次の候補、Wake-on-LAN |
| 打ち切り | 最初のトークンまでと、その後の無音の上限。思考の暴走と、生成の縮退の検出 |
| 同時実行 | プロバイダごとのスロットと優先度（`ProviderLeasePool`） |
| 疎通 | 呼び出しの成否とプローブから表示の色を導く台帳 |
| 別プロセスの実行機 | 通信の契約（`Runner` 名前空間）と、llama-server を呼ぶクライアント |
| 小型モデル | プロセス内で動かすモデルの口、文脈の縮約 |

## 選択の考え方

- **到達性とモデルの選択を分ける。** どのサーバを試すかは優先度と失敗で決め、どのモデルを使うかはモードで決める。
- **通常モードは、ロード済みのモデルを活かす。** GPU のモデルの入れ替えは時間がかかる。
- **失敗は種類を持つ。** 眠っている機械は起こす。応答のある失敗は、起こさずに次へ進む。コンテキスト超過は、呼び出し側が文脈を縮めて再試行する。
- **モードは利用側が決める。** 参加者の役割などからモードを導く規則は製品の方針なので、ルータは `RoutingMode` だけを受け取る。
  指定したプロバイダが既定の順から外してあるかは、`LlmProviderRegistry.Ordered` の `ExcludeFromDefaultRouting` で分かる。

## 利用側が用意するもの

`AddSwiboChatLlm` で登録する。

| 口 | 役割 | 用意しないとき |
| --- | --- | --- |
| `LlmProviderRegistry.ReplaceAll` | プロバイダの一覧を流し込む。API の鍵は平文で渡す | 呼び出せるプロバイダが無い |
| `ILlmBudget` | プロバイダごとの呼び出し回数の上限 | 上限なし |
| `IWolSender` | Wake-on-LAN の送信 | 何も送らない |
| `ILocalLlmClient` | プロセス内のモデル | `Local` のプロバイダは使えない |
| `IRunnerLlmClient` | 別プロセスの実行機への送信 | `Runner` のプロバイダは使えない |
| `IRunnerPresence` | 実行機が接続中か | 再接続を待たない |
| `ILoadedModelProbe` | ロード済みのモデル | Ollama に問い合わせる |
| `LocalFallbackPromptOptions` | 小型モデルへの固定の指示と、してはいけない推論の例 | 一般的な指示だけ |
| `TimeProvider` | 時計 | `TimeProvider.System` |

- **秘密の保管は利用側が持つ。** 鍵の暗号化の形式や鍵の置き場所は、アプリの保存の仕方で決まる。
- **Wake-on-LAN の時間帯は、`TimeProvider` の地方時で判定する。** サーバの地方時と違う時間帯で判定したいときは、`TimeProvider` を差し替える。
- 予算の実装を後から登録して上書きしてもよい。

## 設定

`AddSwiboChatLlm` には、この層の設定の節を渡す（例：`configuration.GetSection("SwiboChat:Llm")`）。節の名前は利用側が決める。すでに動いているアプリは、設定の鍵や環境変数の名前を変えずに済む。
値が無ければ、コードの既定値を使う。下の表は、渡した節の中の名前。

| 節 | 鍵 |
| --- | --- |
| `Thinking` | `ThinkingCharBudget`、`ThinkingBudgetSeconds` |
| `Timeouts` | `FirstTokenSeconds`、`IdleSeconds` |
| `Wol` | `Attempts`、`IntervalSeconds`、`RunnerAttempts`、`RunnerIntervalSeconds` |
| `Runner` | `StartupGraceSeconds`、`PresencePollSeconds` |
| `Health` | `Enabled`、`IntervalSeconds`、`RedWindowMinutes`、`ProbeTimeoutSeconds` |

## 別プロセスの実行機との契約

実行機は、別の機械で、別の時に更新される。そのため次の約束を置く。

- 型や意味が変わるときは `RunnerContract.Version` を上げ、版が違う接続は登録時に拒む。食い違いを、黙った読み違いにしない。
- llama-server へ渡す引数が増えるだけなら、版を上げない。`RunnerChatRequest.Extras` に載せ、実行機は解釈せずに送る。
- 鍵を読む環境変数の名前は `RunnerContract.TokenEnvVar`。名前を変えると、配置済みの実行機が接続できなくなる。

## まだ無いもの

- プロセス内でモデルを動かす実装（`ILocalLlmClient`）。重いネイティブの依存があるので、入れるなら別のパッケージにする。
- 実行機のプログラムと、それを受ける側の実装（ASP.NET Core に依存する）。
- **一台の実行機を複数のアプリで使うときの、鍵の分け方。** 実行機は、要求の `ActorKey` でスロットと KV キャッシュの退避ファイルを分ける。
  アプリはそれぞれ自分の参加者の番号を鍵にするので、二つのアプリが同じ番号を送ると、別の参加者が同じスロットとキャッシュを取り合う。
  送る側で、アプリごとのオフセット（鍵に足す値）を設定できるようにする。受ける側の実装を入れるときに、一緒に作る。
  [ワークモード](work-mode.md#要約を文脈のどこに置くか)の「機密の起動とそれ以外でキャッシュを分ける」も、同じ鍵の組み立てで扱う。

## 採らなかった案

- **`SwiboStyle.Chat` の参加者の型を使う**：ルータが要るのは、モードと排他の鍵だけである。依存させると、チャットを使わないアプリが LLM の層だけを使えない。
- **独自の時計の interface を持つ**：.NET の `TimeProvider` で足りる。
- **秘密の暗号化を一緒に持つ**：ルータは使わない。鍵の形式が、部品の互換の約束になってしまう。
- **小型モデル向けの指示を固定する**：してはいけない推論の例は、アプリの扱う内容で変わる。
