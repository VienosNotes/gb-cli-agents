# gb — GitBucket CLI

[![CI](https://github.com/VienosNotes/gb-cli-agents/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/VienosNotes/gb-cli-agents/actions/workflows/ci.yml)

[GitBucket](https://github.com/gitbucket/gitbucket) のリポジトリ、Issue、プルリクエストをターミナルから操作できる CLI です。GitHub CLI（`gh`）に似たコマンドで、Issue の検索から PR の作成、差分の確認まで進められます。
コーディングエージェントから GitBucket を気分よく操作するために作りました。

```sh
gb issue list -R team/app -l bug -L 5
gb pr view 57 --comments
gb repo view --json defaultBranchRef,cloneUrl
```

[インストール](#インストール) · [クイックスタート](#クイックスタート) · [使い方](#使い方) · [認証と環境変数](#認証と環境変数) · [AI エージェントで使う](#ai-エージェントで使う)

## インストール

ソースからビルドするには [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) と Git が必要です。

```sh
git clone https://github.com/VienosNotes/gb-cli-agents.git
cd gb-cli-agents
```

お使いの環境に合わせて、次のいずれかを実行します。

```sh
# Windows x64
dotnet publish src/gb.fsproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/win-x64

# Linux x64 / WSL
dotnet publish src/gb.fsproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o publish/linux-x64
```

出力先の `gb.exe` または `gb` を PATH の通ったディレクトリに置いてください。`gb -v` または `gb --version` でバージョンとビルド時のコミットハッシュを、`gb --help` でコマンド一覧を確認できます。

## クイックスタート

GitBucket の **Account Settings → Applications** で個人アクセストークンを発行します。以下の URL と `team/app` は、ご自身の環境に置き換えてください。URL の末尾に `/api/v3` は不要です。

すでに GitBucket からクローンしている場合は、そのディレクトリで次のコマンドを実行します。

```sh
gb auth login
```

`origin` に `https://git.example.jp/gitbucket/git/team/app.git` のような URL が1つだけ登録されていると、`https://git.example.jp/gitbucket` が候補に表示されます。接続先を確認してからトークンを入力してください。候補を断った場合や SSH などで推定できない場合は、URL を手入力できます。

これからクローンする場合は、リポジトリを保存したい場所で接続先を指定してログインします。

```sh
# プロンプトにトークンを入力
gb auth login --url https://git.example.jp/gitbucket
gb auth status --hostname git.example.jp

# リポジトリを探して手元に取得
gb repo list team
gb repo clone team/app
cd app

# 未解決の Issue とオープン中の PR を確認
gb issue list
gb pr list
```

クローンしたディレクトリでは Git の `origin` から対象を判定します。別のリポジトリを操作するときは `gb issue list -R team/other` のように指定できます。clone や push には Git 側の認証設定を使います。

## 使い方

### リポジトリ

```sh
# 自分のリポジトリを一覧表示
gb repo list

# リポジトリの説明、公開範囲、既定ブランチ、URL を確認
gb repo view team/app

# README 付きのリポジトリを作成してクローン
gb repo create my-app --add-readme --clone

# 既存のローカルリポジトリを登録し、現在のブランチを push
gb repo create team/tool --source=./tool --remote=origin --push
```

`gb repo list` でオーナーを省略すると、ログイン中のユーザーのリポジトリを取得します。

新規リポジトリは**既定で非公開**です。公開する場合は `--public` を指定します。名前に `team/` のようなグループ名を付けると、そのグループに作成できます。

`--source` には Git 作業ツリーのルートを指定します。既存の `origin` を残す場合は `--remote=bucket` など別の名前を使ってください。`--push` を省略すると、リポジトリの作成と remote の追加だけを行います。

### Issue

```sh
gb issue list -l bug -m v1.2
gb issue view 42 --comments
gb issue create -t '空入力で保存に失敗する' -F issue.md -l bug
gb issue edit 42 --add-label confirmed
gb issue close 42 -c '修正を確認しました'
```

担当者は起票時に `gb issue create -t '空入力で保存に失敗する' -a LOGIN` で指定できます。`gb issue edit` は既存ラベルの追加・解除のみ対応しています。作成後の担当者、タイトル、本文、マイルストーンの変更には GitBucket の Web 画面を使ってください。

Issue や PR の本文は `-b '本文'` で直接入力するほか、`-F ファイル名` でファイルから、`-F -` で標準入力から読み込めます。

### プルリクエスト

```sh
gb pr create -B main -H fix/42 -t '空入力を処理する' -F pr.md
gb pr view 57 --comments
gb pr diff 57 --name-only
gb pr comment 57 -b '変更内容を確認しました'
```

`-B` はマージ先、`-H` は変更を含むブランチです。`gb pr diff` は両ブランチの履歴を取得済みのローカルリポジトリで実行してください。

### ラベル・マイルストーン・タグ・Wiki

| 操作 | コマンド |
| --- | --- |
| ラベルを一覧表示 | `gb label list` |
| 期限付きのマイルストーンを作成 | `gb milestone create -t v1.2 --due-on 2027-01-31` |
| タグを一覧表示 | `gb tag list` |
| Wiki ページを表示 | `gb wiki view Home` |
| Wiki ページをファイルの内容で更新 | `gb wiki put Home -F Home.md -m '手順を更新'` |

Wiki は実験的な機能です。更新には Git の認証とコミット用のユーザー設定が必要です。

### JSON 出力とヘルプ

一覧は既定で最大 10 件です。`-L` で件数を変更し、`--json` で必要な項目をカンマ区切りで指定できます。

```sh
gb issue list -L 30 --json number,title,url
gb repo list team --json nameWithOwner,isPrivate
gb pr list --json number,title | jq -r '.[].title'
```

各コマンドの `--help` で、利用できるオプションと JSON の項目を確認できます。

```sh
gb --help
gb repo --help
gb issue view --help
```

## GitBucket のバージョンに依存する既知の問題

### オーナーを省略すると `gb repo list` が 404 を返す

[GitBucket の API 一覧](https://github.com/gitbucket/gitbucket/wiki/API-WebHook)では、ログイン中のユーザーのリポジトリ一覧を取得する API について、4.48.0 での発生と 4.49.0 での修正が記載されています。該当する場合は `gb repo list OWNER` の `OWNER` に自分のログイン名または対象のグループ名を指定してください。

### `gb pr edit` が成功しても本文が更新されない

[GitBucket 4.48.0 の実装](https://github.com/gitbucket/gitbucket/blob/4.48.0/src/main/scala/gitbucket/core/service/PullRequestService.scala)では、本文だけを送ると URL が表示されても変更が反映されず、タイトルだけを送ると本文が消えるおそれがあります。該当する環境では Web 画面で編集してください。CLI で編集した場合は `gb pr view 57 --json title,body` で両方を確認できます。

## 認証と環境変数

| 変数 | 用途 |
| --- | --- |
| `GB_HOST` | GitBucket の接続先。例：`https://git.example.jp/gitbucket` |
| `GB_TOKEN` | 保存済みの認証情報に代えて使うトークン。`GB_HOST` の指定が必要です。 |
| `GITBUCKET_REPO` | 既定の `OWNER/REPO`。`-R` で指定した値が優先されます。 |

CI では `GB_TOKEN` をシークレットとして設定すると、`gb auth login` を省略できます。別の Git サーバーの作業ディレクトリから操作する場合は、`GB_HOST` と対象リポジトリの両方を指定してください。

`auth login` は `--url` または `--hostname`、次に `GB_HOST` を優先します。`--with-token` で標準入力からトークンを渡す場合は、いずれかで接続先を明示してください。非対話時は `origin` から推定しません。

`gb auth login` で登録したトークンは、Windows では資格情報マネージャーに、Linux・WSL・macOS では `~/.gb/credential` に**平文で保存**されます。`gb auth logout --hostname git.example.jp` でローカルの登録を削除できます。トークン自体の失効は GitBucket 側で行ってください。

<details>
<summary>HTTP のみのサーバーに接続する場合</summary>

HTTP ではトークンと通信内容が暗号化されません。信頼できるネットワークで HTTPS を利用できない場合に限り、対話時の確認に `y` と答えてください。Enter だけでは接続しません。非対話時は `--allow-http` が必要です（ループバックを除く）。

```sh
gb auth login --url http://git.example.jp:8080 --allow-http
```

許可は登録した URL に限り、ログアウトすると解除されます。`GB_TOKEN` を使う場合はループバック以外で HTTPS が必要です。

</details>

## AI エージェントで使う

[Agent Skills](https://agentskills.io/) に対応したエージェントで使える [gb スキル](skills/gb/SKILL.md) を同梱しています。`skills/gb` ディレクトリの代表的な配置先は次のとおりです。

| エージェント | プロジェクト単位 | ユーザー単位 |
| --- | --- | --- |
| Codex | `.agents/skills/gb/` | `~/.agents/skills/gb/` |
| Claude Code | `.claude/skills/gb/` | `~/.claude/skills/gb/` |
