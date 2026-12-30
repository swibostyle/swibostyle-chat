# 表への保存

**状態：参加者・グループ・所属・チャンネル・付与の表を実装した（`SwiboStyle.Chat.EntityFrameworkCore`）。メッセージとメンションの表は、まだ。**

## 分け方

- **EF Core の保存は、核の `SwiboStyle.Chat` とは別のパッケージ `SwiboStyle.Chat.EntityFrameworkCore` に置く。** 核は EF Core なしで使える。
  ASP.NET Core Identity が、型の本体と EF Core の保存を別のパッケージに分けているのと同じ形。
- **判定に使う型（`Participant`・`ChannelGrant` などの record）と、表の行の型（`ParticipantRow` など）を分ける。**
  判定の型は変更できない値として持ち、表の行は EF Core が読み書きできるクラスにする。行は `ToParticipant()`・`ToGrant()` のように判定の型へ変える。
  - 付与先（`GrantTarget`）は種類ごとに型が違うので、そのままでは表の一列にできない。表では「種類」と「ID」の二列に分ける。
- **表とマイグレーションの履歴は、アプリの DbContext が持つ。** アプリは `OnModelCreating` で `modelBuilder.ApplyChatModel()` を呼ぶ。部品はマイグレーションを配らない。
- 行の型は `sealed` にしない。アプリは、継承・テーブル分割・シャドウプロパティのいずれかで列を足せる。
- **判定の型で必須の値は、行の型でも `required` にする。** 行の型はクラスなので、書き忘れた値は既定値のまま保存できてしまう。既定値がそのまま安全を外すものが多い：
  - `ParticipantRow.Instance`：書き忘れると `null`（このインスタンスの参加者）になり、他のインスタンスの参加者が「全員」に入る。このインスタンスの参加者でも `null` を明示して書く。
  - `ParticipantRow.IsRetired`：書き忘れると `false` になり、引退者が戻ってくる。
  - `ChannelGrantRow.TargetKind`：列挙型の既定値は「全員」なので、書き忘れると全員への付与になる。
  - `ChannelGrantRow.Level`：書き忘れると「読む」でも「書く」でもない値になる。
  - 各行の `Id` と参照先の ID（所属の `GroupId`・`ParticipantId`、付与の `ChannelId`）：書き忘れると空の ID になり、書き忘れたグループと書き忘れた所属が空の ID どうしで結びつく。
  - `GroupMembershipRow.Role`：書き忘れると「役割なし」になり、ロール宛ての配達から黙って外れる。役割を持たない所属でも `null` を明示して書く。

## 判定は表から読んだうえで、同じ関数に通す

`ChatAccessQueries`（`LevelForAsync`・`RoleHoldersAsync`）は、表から付与と所属を読み、`ChannelAccess` の判定に渡す。
**判定を SQL で書き直さない。** 二つの書き方があると、規則を変えた日に片方だけが取り残される。

## 表で守る約束

規則の一部は、アプリのコードが守るのに頼らず、表の制約としても持つ。

| 約束 | 表の形 |
| --- | --- |
| このインスタンスの参加者のハンドルは一意 | `Handle` の一意の索引（`Instance` が null の行だけ） |
| 同じインスタンスの中で、他のインスタンスの参加者のハンドルは一意 | `(Instance, Handle)` の一意の索引（`Instance` が null でない行だけ） |
| 全員への付与は ID を持たず、参加者とグループへの付与は ID を持つ。知らない種類は入れない | 検査制約 `CK_ChatChannelGrants_Target` |
| 付与の強さは「読む」か「書く」 | 検査制約 `CK_ChatChannelGrants_Level` |
| 一人の参加者は、一つのグループに一度だけ所属する | 所属の主キーが `(GroupId, ParticipantId)` |

- 一意の索引を二つに分けるのは、`Instance` が null の行どうしを、一意性の比較で別物として扱うデータベースがあるため。`(Instance, Handle)` の一つの索引では、同じハンドルのこのインスタンスの参加者が二人入ってしまう。
- 絞り込みと検査制約の SQL は、識別子を二重引用符で囲む。SQLite・PostgreSQL・SQL Server（既定の設定）で通る。
- 付与先の ID には外部キーを張らない（参加者とグループのどちらを指すかが行ごとに違う）。消えたグループを指す付与は、どこにも届かないだけで、誰かを誤って入れることはない。
- 列挙型は文字列で持つ（値の並びを変えても、保存済みの値が別の意味にならない）。
- 参加者は消さない（ID を振り直さないため、引退として残す）。所属から参加者への外部キーは、参加者の削除を止める。

## 採らなかった案

- **判定の record をそのまま EF Core の行にする**：付与先のように種類ごとに型が違う値は、そのままでは列にできない。行の型にアプリが列を足すために `sealed` を外すと、判定の値が変更できる型になる。
- **部品が自分の DbContext とマイグレーションの履歴を持つ**：[全体の構成](architecture.md#表の持ち方)のとおり。
- **SQL で参加の判定を書く**：上の「同じ関数に通す」のとおり。
