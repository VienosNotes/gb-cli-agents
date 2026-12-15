# gb — GitBucket CLI 仕様案

2026-12-15 時点の草案。実装候補は F# / .NET。コマンド例は予定するインターフェースを示す。GitBucket 公式 Wiki と上流の `master` を参照した。社内のバージョン、プラグイン、権限設定は未確認。

## 1. 目的と範囲

エージェントと開発者が、ターミナルで課題を選び、実装を PR にして、レビュー結果を残し、リリース対象を整理できるようにする。Git フックや CI からも同じコマンドを非対話で呼べるようにする。

| 優先度 | 対象 |
| --- | --- |
| 初版 | 認証情報の登録・確認・削除、Issue・PR の閲覧、起票、会話、状態変更、PR 編集と差分確認、ラベルの利用、マイルストーン管理、Git タグの参照と作成 |
| 次候補 | 同一接続先でのアカウント切り替え、PR マージ、コメントの編集、汎用の `gb api` |
| オプション | Wiki の閲覧と更新 |

「タグ」はコミットを指す Git タグと解釈する。課題の分類には GitBucket のラベルを使う。リリース記事・添付ファイルの管理、ブランチ操作、管理者向け機能は初版の対象外。

### リポジトリの一覧・詳細・作成・取得

- `gb repo list [OWNER] [-L COUNT] [--json FIELDS]` は本人なら引数を省略して `GET /user/repos`、所有者を明示した場合は `GET /users/{owner}/repos` を使う。サーバーの返却順に既定で最大 10 件表示する。
- `gb repo view [OWNER/REPO] [--json FIELDS]` は位置引数、`GITBUCKET_REPO`、接続先に一致する origin の順で対象を決め、`GET /repos/{owner}/{repo}` を取得する。
- 一覧の JSON は配列、詳細はオブジェクトで返す。共通のフィールドは `name`、`nameWithOwner`、`description`、`isPrivate`（真偽値）、`defaultBranchRef`（ブランチ名の文字列）、`url`、`cloneUrl`。

- `gb repo create [OWNER/]NAME [--private|--public] [-d TEXT] [--add-readme] [--clone]` は [GitBucket のリポジトリ API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiRepositoryControllerBase.scala) を使う。`GET /user` で本人を判定し、個人用は `POST /user/repos`、グループ用は `POST /orgs/{owner}/repos` を呼ぶ。既定は非公開で、README の初期化は明示した場合だけ行う。作成後に URL を表示し、`--clone` があれば続けて取得する。
- `gb repo clone OWNER/REPO [DIRECTORY]` は選択された設置先の `/git/OWNER/REPO.git` を Git で取得し、保存先の絶対パスを表示する。既定の保存先は REPO。既存の空でないディレクトリには書き込まない。API トークンを Git に渡さない。
- `create` と `clone` のリポジトリ名は位置引数のみから決める。作成後の clone が失敗した場合はエラー終了し、作成済みのリポジトリを残す。
- `gb repo create [OWNER/]NAME --source DIR [--remote NAME] [--push]` はローカルの Git 作業ツリーのルートと remote 名（既定は `origin`）の未使用を事前確認する。`--clone`、`--add-readme` との併用は拒否する。`--remote` と `--push` は `--source` を必須とする。
- `--push` はコミット済みのブランチがチェックアウトされていることを作成前に確認する。作成成功後に URL を表示して remote を追加し、指定時のみ同名のブランチに通常の push を行う。タグ、他ブランチ、サブモジュールは送信しない。既存の upstream 設定を維持する。remote 追加や push で失敗しても作成済みのものは削除せず、どの段階で失敗したかを示す。

## 2. 想定する作業

以下は同じリポジトリでの利用例。番号は例示。本文や差分は必要になった時点で取得する。

```sh
# 担当候補を絞り、選んだ課題の背景と会話だけ読む
gb issue list -m v1.2 -l bug -L 5 --json number,title
gb issue view 42 --json title,body,comments
gb issue comment 42 -b '再現を確認しました。修正に着手します。'

# 実装ブランチを push した後で PR を作る
gb pr create -B main -H fix/42 -t '空入力時の例外を修正' -F pr.md

# レビュー対象を絞り、所見を投稿する
gb pr diff 57 --name-only
gb pr diff 57
gb pr comment 57 -F review.md

# マージを確認した後に課題を閉じる
gb issue close 42 -c 'PR #57 で修正し、動作確認済みです。'
```

## 3. 共通の操作と出力

- [gh の引数](https://cli.github.com/manual/gh_issue_list)と[出力形式](https://cli.github.com/manual/gh_help_formatting)に寄せる。完全互換は目指さない。各階層の `--help` に利用可能な操作と短い例を載せる。
- `-t, --title` は件名、`-b, --body` は本文、`-F, --body-file` は UTF-8 ファイル。本文指定は排他で `-F -` のときだけ本文を標準入力から読む。必須項目がなければ質問せず終了。
- 既定は装飾・ページャーなしのテキスト。一覧は番号、状態、件名を中心に 1 件 1 行。作成時は URL、タグ作成時は名前と SHA を返す。診断は標準エラーだけに出す。
- 一覧は `-L, --limit` で最大表示件数を指定（既定 10）。Issue・PR はサーバーのページを順に取得し、条件に合う件数に達するか末尾で終了。`-s, --state open|closed|all` は既定 open。
- 一覧・詳細は `--json number,title` で指定した項目だけを返す。一覧は配列、詳細はオブジェクト、該当なしは空配列。未対応の項目はエラー。共通項目は `number,title,state,url,body,author,labels,milestone,comments` を基本にコマンド別にヘルプで列挙。コメント本文は詳細で `--comments` または JSON の `comments` 指定時だけ取得する。
- JSON は UTF-8 で標準出力に書き出す。状態値は `OPEN` / `CLOSED`、URL はブラウザー用に正規化する。
- JSON の絞り込みや集計は、シェルのパイプで `jq` などに渡して行う。`gb` は jq に依存せず、フィルター式を受け取るオプションも設けない。

```sh
gb pr list --json number,title | jq '.[] | select(.title | contains("修正")) | .number'
gb issue list -R team/app --json number,title | jq -r '.[].title'
git log -1 --pretty=%B | gb issue comment 42 -F -
```

終了コード案は 0 が成功、1 が通信・API・外部コマンド失敗、2 が引数・設定不備、4 が認証失敗。空の一覧は成功。書き込みの応答を受け取れなかった場合は結果不明と明示し、二重投稿を避けるため自動再送しない。

## 4. 認証と接続先

初版は GitBucket の[個人アクセストークン認証](https://github.com/gitbucket/gitbucket/wiki/API-WebHook)を使う。開発端末では利用者が一度だけ登録し、以後はエージェントやフックがトークンを入力せずに操作できるようにする。CI では保存せずに環境変数で渡せる。

### 初回登録と管理

```sh
# ルートに設置された GitBucket に対話でログイン
gb auth login --hostname git.example.jp

# クローン済みのリポジトリで origin から推定した URL を確認
gb auth login

# サブディレクトリに設置された別の接続先に、標準入力から登録
gb auth login --url https://dev.example.jp/gitbucket --with-token < token.txt

# HTTP のみの設置先を明示的に許可
gb auth login --url http://git.example.jp:8080 --allow-http

gb auth status --hostname git.example.jp
gb auth logout --hostname git.example.jp
```

| コマンド | 仕様案 |
| --- | --- |
| `auth login` | `--hostname HOST[:PORT]` は HTTPS のルートを指す。設置パスを含む場合は代わりに `--url URL` を指定。対話時は Account Settings の Applications でのトークン発行を案内し、非表示で入力を受ける。`--with-token` では標準入力から読み取る。いずれも `GET /api/v3/user` で検証し、成功時だけ返されたユーザー名と関連付けて保存する |
| `auth status` | 接続先、ユーザー名、認証元（環境変数・Windows 資格情報マネージャー・平文ファイル・匿名）、認証の成否を表示。保存値や環境変数は `GET /api/v3/user` で検証する。ファイル利用時は保存先を示し、トークン本体は表示しない |
| `auth logout` | 対象の保存済み資格情報とアクティブなユーザーの設定をローカルから削除。サーバー上のトークンは失効しない。`GB_TOKEN` が有効ならその旨を表示する |
| `auth switch --user LOGIN`（次候補） | 同じ接続先に登録した複数のユーザーから、通常利用するアカウントを選ぶ |

対話入力は端末上の `auth login` に限る。端末がなく `--with-token` もない場合は入力を待たずに終了する。`auth status` と `auth logout` は `--hostname` で登録先を選べる。初版は接続先ごとに 1 アカウントを保持し、別ユーザーでの再登録には先に logout を求める。

ログイン先は `--url` または `--hostname`、次に `GB_HOST` を優先する。どちらもない対話時は `git remote get-url --all origin` の取得結果が単一の HTTP(S) URL で、末尾が `/git/OWNER/REPO.git` の場合に限り、その前の部分を候補として確認する。ユーザー情報、クエリ、フラグメントを含む URL は候補にしない。候補がない場合や拒否時は手入力を促し、空入力なら中止する。`--with-token` では推定せず、接続先の明示を必須とする。

### HTTP 接続の許可

既定は HTTPS とし、ループバックでは HTTP も許可する。その他の HTTP 接続ではトークンと通信内容が平文で流れるため、次の条件を適用する。

- `auth login` はトークンを読み取る前に接続先と警告を標準エラーに出力する。`--allow-http` がなければ対話時は別途 HTTP の許可を求める（既定は拒否）。非対話時は `--allow-http` が必須。URL にユーザー情報、クエリ、フラグメントを含めることはできない。
- ログイン成功後は、ポートと設置パスを含む登録済み URL に限り、保存した認証情報で接続できる。`auth logout` で登録を削除すると許可も失効する。
- 匿名アクセスと `GB_TOKEN` による認証にはこの許可を適用しない。

### 接続先とリポジトリの決定

- 設定ファイルにはホスト、ベース URL、ユーザー名、Git の通信方式などの非機密情報だけを保存する。初版はホストとポートの組ごとに 1 つの設置先を登録する。API はベース URL 配下の `/api/v3` を使う。
- 接続先は認証コマンドの明示指定、`GB_HOST`、登録済みの接続先と一致する origin、唯一の登録先の順に決める。origin が未登録・不一致の場合に別の登録先を推測しない。曖昧な場合は終了コード 2 で明示指定を促す。
- `auth` と `repo` 以外では対象を `-R, --repo OWNER/REPO`、`GITBUCKET_REPO`、Git の origin の順で決める。HTTPS、HTTP、SSH の remote に対応し、接続先が一致するときだけパスから推定する。`repo` は第 1 節の位置引数を使う。
- `GB_HOST` は登録済みホスト名または設置先の完全な URL を受け付ける。HTTP では上記の許可条件に従う。未登録の CI 環境ではホスト名だけなら HTTPS のルートとする。CI のシークレット機能で `GB_TOKEN` を注入し、ログイン操作は省略する。

```sh
# CI で GB_TOKEN を注入済みの場合
GB_HOST=https://git.example.jp/gitbucket gb issue list -R team/app --json number,title
```

### 資格情報の保存

`auth login` は OS に応じて PAT を保存し、保存先を表示する。Windows 版と WSL 内の Linux 版は、設定も資格情報も共有しない。

| 実行環境 | 保存先とアクセス制限 |
| --- | --- |
| WSL・Linux・macOS | `~/.gb/credential`。ディレクトリは `0700`、ファイルは `0600`。WSL では Linux 側のホームを使う |
| Windows | Windows 資格情報マネージャーの汎用資格情報。同じ PC の同じユーザーで永続化する（`CRED_PERSIST_LOCAL_MACHINE`） |

- Windows では正規化したベース URL の UTF-8 バイト列から SHA-256 を計算し、`gb:gitbucket:` にその16進表記を付けたターゲット名を使う。コメントに URL、ユーザー名にログイン名、資格情報本体に PAT を保存する。列挙はこの接頭辞に限定する。
- Windows では旧ファイルを読み書きせず、自動移行や平文保存への切り替えも行わない。ストアを利用できない場合はエラーにする。
- WSL・Linux・macOS では UTF-8 の JSON に平文で保存する。シンボリックリンクや不適切な権限を検出した場合は読み書きせず、エラーにする。更新時は同じディレクトリで同等のアクセス制限を持つ一時ファイルを作り、書き込み成功後に置き換える。
- logout は対象の登録だけを削除し、ファイル方式では残りがなければファイルも削除する。同じ OS ユーザーのプロセスは PAT を読み取れるため、エージェントに必要な権限だけを持つアカウントを推奨する。

### 資格情報の選択と保護

1. `GB_TOKEN` があれば優先する。誤送信防止のため `GB_HOST` の明示を必須とし、指定先だけに使う。環境変数の値は永続化しない。
2. 環境変数がなければ、確定したベース URL に一致する登録を OS ごとの保存先から読み取る。
3. 資格情報がない場合は公開情報の読み取りのみ匿名で試す。書き込みには認証を必須とする。指定した資格情報が拒否されたときは別の資格情報や匿名で再試行せず、終了コード 4 を返す。

API リクエストは `Authorization: token …` を使う。トークンをコマンドライン引数、通常の設定ファイル、ログ、診断、出力に含めない。`auth token` は提供しない。認証付きリクエストは別の接続先へリダイレクトしない。

Git の fetch・push と Wiki の操作には既存の Git 認証設定を使用する。API 用トークンを Git URL に埋め込まず、Git を起動するときは子プロセスの環境から `GB_TOKEN` を除外する。エージェント専用アカウントで操作する場合は Git 側の利用者も個別に確認する。

## 5. 操作別の仕様と GitBucket の制約

以下の API パスは `/api/v3/repos/{owner}/{repo}` からの相対表記。公式の[対応 API 一覧](https://github.com/gitbucket/gitbucket/wiki/API-WebHook)では PR 作成は 4.30、PR 更新とマイルストーン管理は 4.35.0 から。初版の検証候補は 4.35.0 以降とし、対応保証は実機検証後に決める。

### Issue とラベル

| コマンド案 | 挙動 |
| --- | --- |
| `issue list [-l LABEL] [-a LOGIN] [-m TITLE]` | 状態、ラベル、担当者、マイルストーンで絞り込む |
| `issue view N [--comments]` | 件名、状態、担当者、本文、必要に応じて会話を表示 |
| `issue create -t TITLE [-b BODY] [-a LOGIN] [-l LABEL] [-m TITLE]` | `POST /issues`。マイルストーン名は一意な番号に解決し、見つからなければ起票前に停止 |
| `issue comment N -b BODY` | `POST /issues/N/comments`。空本文は拒否 |
| `issue close N -c TEXT` / `issue reopen N -c TEXT` | コメント投稿に `?action=close` または `?action=reopen` を付ける。理由を必須とする |
| `label list` / `issue edit N --add-label NAME` / `--remove-label NAME` | 既存ラベルの確認と個別の追加・解除。既存の集合を上書きしない |

[Issue API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiIssueControllerBase.scala)には一般的な Issue 更新の PATCH が見当たらない。初版の `issue edit` は[ラベル操作](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiIssueLabelControllerBase.scala)に限定し、既存の件名・本文・担当者・マイルストーン変更は Web UI に委ねる。

[コメント API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiIssueCommentControllerBase.scala)は権限次第で状態変更だけを無視し得る。close/reopen 後は再取得し、コメントのみ成功した場合はその旨を明示して失敗終了する。

### Pull Request

| コマンド案 | 挙動 |
| --- | --- |
| `pr list` / `pr view N [--comments]` | `GET /pulls` と `GET /pulls/N`。詳細では head と base も表示 |
| `pr create -B BASE -H HEAD -t TITLE [-F FILE]` | push 済みのブランチから `POST /pulls`。初版は同一リポジトリを対象に両ブランチを明示 |
| `pr edit N [--title TITLE] [--body BODY] [--base BASE]` | `PATCH /pulls/N`。未指定の値は維持 |
| `pr close N` / `pr reopen N` | 同じ PATCH で state を変更。マージ済み PR の再オープンは扱わない |
| `pr comment N -b BODY` | Issue と共通のコメント API で PR 全体に投稿 |
| `pr diff N [--name-only]` | ローカル Git で PR の base と head の SHA を使い、共通祖先から head までの差分を出す |

[PR API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiPullRequestControllerBase.scala)ではコミット一覧とマージを確認。差分取得や行単位のレビュー投稿は標準 API 一覧に見当たらない。`pr diff` は対象の clone を必要とし、必要な履歴が不足していれば fetch を案内する。作業ツリーや現在のブランチは変更しない。将来の `pr merge` は確認済み head SHA を `PUT /pulls/N/merge` に渡して更新の取り違えを防ぐ。

### マイルストーン

- `milestone list [--state open|closed|all]`、`milestone view N`、`milestone create -t v1.2 [--due-on YYYY-MM-DD]`、`milestone edit N`、`milestone close N`、`milestone reopen N` を用意する。
- [マイルストーン API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiIssueMilestoneControllerBase.scala)の `/milestones` と `/milestones/N` を使う。更新時は現在値を取得し、件名・説明・期限・状態の未指定項目を保持して PATCH する。
- [入力検証](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/api/CreateAMilestone.scala)では件名は 1〜100 文字で英数字と `- + _ .` のみ。日本語や空白を含む名称の作成・更新には制約がある。既存の日本語名の参照は妨げない。

### Git タグ

- `tag list` と `tag view NAME` は[参照 API](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/controller/api/ApiGitReferenceControllerBase.scala)の `GET /git/ref/tags` と `GET /git/ref/tags/NAME` で名前と SHA を表示する。
- `tag create NAME --target COMMIT_SHA` はサーバー上のコミットの完全な SHA を必須とし、`POST /git/refs` に `refs/tags/NAME` と SHA を渡す。軽量タグのみ。既存タグの移動、削除、署名、リリース作成は行わない。

### Wiki（オプション）

[WikiService](https://github.com/gitbucket/gitbucket/blob/master/src/main/scala/gitbucket/core/service/WikiService.scala)では専用の `.wiki` リポジトリと Markdown ファイルを使用する。標準のページ CRUD API は確認できていない。

`wiki list`、`wiki view Home`、`wiki put Home -F Home.md -m '手順を更新'` を候補とする。既存 Wiki の Git URL と既定ブランチを確認し、一時 clone で対象ページだけをコミットして push する。Git の認証設定を利用し、競合時は強制 push せず停止する。社内環境での clone・push 可否を採用条件とする。

## 6. 実装前に社内環境で確かめること

1. バージョンと権限別に、テスト用リポジトリで Issue 作成、コメント、クローズ、再オープンを一巡できるか。状態変更が拒否された場合も検出できるか。
2. 一覧のページ境界、Issue と PR の区別、担当者・マイルストーンの絞り込みが期待通りか。空の結果でもフックが JSON として読めるか。
3. PR 更新で未指定項目が残るか。差分の対象 SHA と表示ファイルが Web UI と一致するか。
4. マイルストーンの名前制約と期限のタイムゾーン、既存タグへの重複作成拒否、Wiki の Git アクセス権を確認する。
5. Windows と WSL でそれぞれ login → status → logout を試し、保存先とアクセス制限が正しく、片方の削除が他方に影響しないか。登録失敗時に元の資格情報が残るか。
6. CI では GB_TOKEN だけを認証元として、資格情報ファイルを作成せずに利用できるか。異なるホストの origin、無効なトークン、リダイレクトを与え、誤送信・意図しない認証切り替え・ログへの漏えいがないか。
