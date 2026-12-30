# 第三者のライセンス

このプロジェクトの一部として配るコードとパッケージと、そのライセンス。

設計のときに参照しただけで、プロジェクトに含まれないものは [REFERENCES.md](REFERENCES.md) に書きます。

## ライブラリと一緒に配るもの

各パッケージが依存するもの。核の `SwiboStyle.Chat` は、まだ何にも依存しない。

| 部品 | 版 | ライセンス | 使い道 |
| --- | --- | --- | --- |
| [Microsoft.EntityFrameworkCore.Relational](https://github.com/dotnet/efcore)（と、それが依存する Microsoft.EntityFrameworkCore） | 10.0.16 | MIT | 表の設定と問い合わせ |
| [Microsoft.Extensions.Http](https://github.com/dotnet/runtime)（と、それが依存する Microsoft.Extensions の Configuration・DependencyInjection・Diagnostics・Logging・Options・Primitives） | 10.0.16 | MIT | `SwiboStyle.Chat.Llm` の HTTP クライアント、DI、設定、ログ |
| [Microsoft.Extensions.Hosting.Abstractions](https://github.com/dotnet/runtime)（と、それが依存する Microsoft.Extensions の Configuration・DependencyInjection・Diagnostics・FileProviders・Logging の Abstractions） | 10.0.16 | MIT | `SwiboStyle.Chat.Agents` の定周期のサービス |

## ビルドとテストにだけ使うもの

| 部品 | 版 | ライセンス | 使い道 |
| --- | --- | --- | --- |
| [Microsoft.EntityFrameworkCore.Sqlite](https://github.com/dotnet/efcore)（Microsoft.Data.Sqlite を含む） | 10.0.16 | MIT | テストでメモリ上の SQLite に表を作る |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw)（`bundle_e_sqlite3`・`core`・`lib.e_sqlite3`・`provider.e_sqlite3`）、中に [SQLite](https://www.sqlite.org/) | 2.1.14 | Apache-2.0（SQLite：パブリックドメイン） | テストで SQLite を動かす |
| [Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) | 18.13.0 | MIT | テストを走らせる |
| [xunit](https://github.com/xunit/xunit) | 2.9.3 | Apache-2.0 | テストを書く |
| [xunit.runner.visualstudio](https://github.com/xunit/visualstudio.xunit) | 4.0.2 | Apache-2.0 | テストを走らせる |
