# gb

GitBucket のリポジトリ、Issue、PR をターミナル、エージェント、Git フックから扱う F# / .NET 10 製 CLI。必要な情報だけをテキストまたは JSON で取得できます。

## ビルド

.NET 10 SDK でリポジトリのルートから実行します。Git の操作には PATH 上の `git` が必要です。

```sh
dotnet build
dotnet run --project src -- --help
```

単体で配布するには対象 OS に合わせて発行し、出力先の `gb` または `gb.exe` を PATH の通った場所に配置します。

```sh
# Windows x64
dotnet publish src/gb.fsproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64

# WSL / Linux x64
dotnet publish src/gb.fsproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o publish/linux-x64
```

## ログインと最初の操作

GitBucket の Account Settings → Applications で個人アクセストークンを発行します。設置先の URL は `/api/v3` を付けずに指定します。既定では HTTPS を使用し、ループバックのみ HTTP も許可します。

```sh
gb auth login --url https://git.example.jp/gitbucket
gb auth status --hostname git.example.jp
gb issue list -R team/app -L 5
```

Windows では資格情報マネージャーの「汎用資格情報」に保存します。WSL・Linux・macOS では `~/.gb/credential` に平文で保存します。同じ OS ユーザーのプロセスから読み取れるので、必要な権限に限定したアカウントを使用してください。`gb auth logout --hostname git.example.jp` はローカルの登録だけを削除します。

**旧 Windows 版からの更新時は再ログインが必要です。** 旧ファイル `%USERPROFILE%\.gb\credential` は自動移行も削除もしません。各接続先に再ログインし、`gb auth status` で `Windows Credential Manager` と表示されることを確認してから、不要になった旧ファイルを削除してください。旧トークンを使わない場合は GitBucket 側でも失効させてください。

Windows の別ユーザーで動くサンドボックスからは本人の登録を利用できません。Win32 エラー 1312 が出た場合は、ログインに使った Windows ユーザーの通常の端末で実行してください。資格情報マネージャーの利用に失敗しても平文保存には切り替わりません。

CI では `GB_HOST` に設置先の完全な URL、`GB_TOKEN` にシークレットを設定します。この場合、通常操作では保存済みの認証情報を読み書きしません。公開情報の読み取りには匿名でも利用できます。

Issue や PR などの対象は `-R OWNER/REPO`、`GITBUCKET_REPO`、登録先に対応する Git の origin の順で選びます。別の Git サーバーの clone 内で使うときは `GB_HOST` と `-R` を両方指定してください。`gb repo` は下記の位置引数を使います。

### HTTP のみのサーバーに接続する場合

**HTTP ではトークンと通信内容が暗号化されません。** 信頼できるネットワークで HTTPS を利用できない場合に限り、ログイン時に `--allow-http` を指定してください。以下は PowerShell で接続先を明示する例です。

```powershell
$env:GB_HOST = "http://git.example.jp:8080"
gb auth login --url $env:GB_HOST --allow-http
gb auth status
gb issue list -R team/app -L 5
```

許可は登録した URL に限り、`gb auth logout` で解除されます。通常の操作ではフラグは不要です。再ログイン時は再度指定してください。`GB_TOKEN` を使う場合、ループバック以外では登録済みの接続先でも HTTPS が必要です。

## リポジトリの一覧と詳細

```sh
gb repo list
gb repo list team -L 30 --json nameWithOwner,description,isPrivate,url
gb repo view team/app
gb repo view --json defaultBranchRef,cloneUrl
```

`repo list` は自分のリポジトリを既定で最大 10 件表示します。ユーザー名やグループ名を指定すると、その所有者の閲覧可能なリポジトリを表示します。`-L` で上限を変更できます。

`repo view` は指定した `OWNER/REPO` の詳細を表示します。省略すると `GITBUCKET_REPO`、現在の clone の origin の順で対象を決めます。別の Git サーバーの clone 内で使う場合は、`GB_HOST` と `OWNER/REPO` を明示してください。

どちらも `--json` で `name`、`nameWithOwner`、`description`、`isPrivate`、`defaultBranchRef`、`url`、`cloneUrl` を選べます。`defaultBranchRef` は `main` などの文字列です。

## リポジトリの作成と clone

```sh
# 自分の非公開リポジトリを作成し、README で初期化して clone
gb repo create my-app --add-readme --clone

# 作成権限のあるグループに公開リポジトリを作成
gb repo create team/demo --public -d 'サンプルアプリ'

# 既存リポジトリを取得。保存先を省略すると app ディレクトリに入る
gb repo clone team/app
gb repo clone team/app ./local-app
```

`create` は既定で非公開（`--private`）です。`--public` を指定した場合だけ公開します。`--add-readme` を省略すると空のリポジトリを作成します。所有者を省略するか自分のログイン名を指定すると個人用、それ以外はグループ用です。

両コマンドとも対象は位置引数で指定し、`-R` と `GITBUCKET_REPO` は使いません。接続先を明示するときは `GB_HOST` を設定してください。作成には API の認証、clone には Git 側の認証を使います。保存先には新規または空のディレクトリを指定できます。作成後に clone だけ失敗した場合は、表示された URL を確認して `gb repo clone OWNER/REPO` で再試行してください。

### 既存のローカルリポジトリを GitBucket に登録する

```sh
# 現在の Git 作業ツリーのルートで実行。origin を追加し、現在のブランチを送信
gb repo create my-app --source=. --remote=origin --push

# 既存の origin を残し、別名の remote だけを追加
gb repo create team/tool --source=./tool --remote=bucket
```

`--source` は Git 作業ツリーのルートを指定します。`--remote` の既定値は `origin` です。同名の remote がすでにある場合はサーバー上で作成する前に停止します。`--clone`、`--add-readme` とは併用できません。

`--push` を付けた場合だけ、現在のブランチのコミット履歴を Git の認証で送信します。未コミットの変更、ほかのブランチ、タグは送りません。コミットがない場合や HEAD がブランチを指していない場合は作成前に停止します。push だけ失敗した場合、リポジトリと remote は残ります。接続先と現在のブランチを確認し、たとえば `git push origin HEAD` で再試行してください。

## コマンド例

```sh
gb issue list -m v1.2 -l bug --json number,title
gb issue view 42 --comments
gb issue create -t '空入力で例外' -F issue.md -l bug
gb issue edit 42 --add-label confirmed
gb issue close 42 -c '修正を確認しました'
gb label list
gb milestone create -t v1.2 --due-on 2027-01-31
gb pr create -B main -H fix/42 -t '空入力を処理' -F pr.md
gb pr diff 57 --name-only
gb pr comment 57 -F review.md
gb pr list --json number,title | jq -r '.[].title'
gb tag list
gb wiki view Home
```

- `gb issue --help` で操作一覧、`gb issue view --help` で指定可能な JSON 項目を確認できます。`--json` はカンマ区切りの項目指定が必須です。jq はパイプで使う場合のみ必要です。
- 本文は `-b TEXT`、`-F FILE`、標準入力の `-F -` から選択します。一覧は既定 10 件。終了コードは成功 0、通信・操作失敗 1、引数・設定エラー 2、認証失敗 4 です。
- Issue の編集は既存ラベルの追加・解除に限定しています。PR 差分には両ブランチの履歴がある clone が必要です。タグ作成は `gb tag create v1.2 --target <40桁のSHA>` で軽量タグだけを扱います。
- Wiki は実験的な機能です。既存の `<設置先>/git/OWNER/REPO.wiki.git` を一時 clone します。`gb wiki put Home -F Home.md -m '更新'` は対象の Markdown を置換して push します。Git 側の認証とコミット用のユーザー設定が必要です。
- 詳細な設計と将来の候補は[仕様書](docs/spec.md)を参照してください。社内 GitBucket のバージョンや権限による差は実機での確認が必要です。

## エージェント用スキル

[gb スキル](skills/gb/SKILL.md)を配布用に同梱しています。Codex で使う場合は `gb` を PATH に配置し、`skills/gb` ディレクトリごと利用先の `.agents/skills/gb` またはユーザーの `~/.codex/skills/gb` にコピーしてください。

`$gb を使って未解決の Issue を 5 件、番号と件名だけ表示して` のように依頼できます。誤操作や想定外の結果があった場合は、解決済みでもエージェントが会話内で「gb フィードバック」として報告します。

## 結合テスト

`dotnet build` 後に `dotnet fsi tests/wiki.fsx` を実行すると、ローカルの Git リポジトリを使って Wiki の一覧、取得、更新、同じ内容の再送、一時クローンの削除を確認できます。実際の GitBucket への接続は不要です。

Windows では `dotnet build` 後に `dotnet fsi tests/windows-credentials.fsx` を実行します。ループバックの模擬サーバーと一時的な汎用資格情報を使って登録、参照、更新、削除を確認します。

Linux・WSL・macOS で `dotnet build` 後に `python3 tests/test_gb.py -v` を実行します。Python 3.9 以上の標準ライブラリ、ループバック HTTP、一時ホームと Git リポジトリを使用します。別のビルドを検証するときは `GB_TEST_BINARY` に実行ファイルを指定します。
