# SonarQube 連携設定ガイド

GenJsonConfig における SonarQube (`https://sonarqube.home.internal`) の運用・セットアップ手順です。
構成は AutoDiAttributes に合わせており、**Linux エージェントで実行**します。

## 構成ファイル一覧

| ファイル | 用途 |
| --- | --- |
| `Jenkinsfile` | Jenkins からビルド・単体テスト・SonarQube 解析を実行するための Declarative Pipeline（Linux / `sh`） |
| `SonarQube.Analysis.xml` | `dotnet-sonarscanner` の共通設定（サーバー URL、除外パス、TRX/OpenCover レポートパス） |
| `.config/dotnet-tools.json` | ローカルツールとして `dotnet-sonarscanner` のバージョンを固定 |
| `.sonarlint/GenJsonConfig.json` | Visual Studio（SonarQube for IDE）向け共有 Connected Mode 設定 |
| `.sonarlint/connectedMode.json` | VS Code（SonarQube for IDE）向け共有 Connected Mode 設定 |

- プロジェクトキー: `xm-i_GenJsonConfig`（SonarQube 側でこのキーのプロジェクトを作成する。別のキーにする場合は `Jenkinsfile` と `.sonarlint/*.json` を合わせて変更する）
- 解析対象から除外: 動作確認用デモプロジェクト（`GenJsonConfig.Demo*/**`）、自動生成ファイル（`*.g.cs`）
- カバレッジ計測から除外: 上記に加えてテストプロジェクト（`GenJsonConfig.Tests/**`）
- ジェネレーターはテスト内で実行されるため、`GenJsonConfig.Generators` のカバレッジも計測される
- 既存の GitHub Actions（フォーマットチェック・ビルド/テスト）はそのまま残しており、Jenkins は SonarQube 解析用として追加で動かす

---

## 1. Jenkins 側のセットアップ

### エージェントの要件
`Jenkinsfile` は `agent any` で、Linux ノード（Jenkins コントローラの組み込みノードなど）で実行します。

- **.NET SDK Support** プラグインで、.NET 11 SDK のツールを名前 `.NET11` で登録する（**Manage Jenkins > Tools > .NET SDK installations**）。`Jenkinsfile` は `withDotNet(sdk: '.NET11')` でこのツールを PATH に追加する
  - テスト・デモプロジェクトは `net11.0` のみをターゲットとしているため、AutoDiAttributes 用の `.NET10` ツールではビルドできない
  - 名前を変える場合は `Jenkinsfile` の `withDotNet(sdk: '.NET11')` を合わせて変更する
- **Git**
- **Java は不要**です。`dotnet-sonarscanner` 12 系は、スキャナー用の JRE を SonarQube サーバーから自動で取得します。

### SonarQube 連携設定（プラグインを使う場合・推奨）
AutoDiAttributes で設定済みの内容をそのまま使えます。

1. **SonarQube Scanner** プラグインと、**Manage Jenkins > System > SonarQube servers** の `SonarQube`（`Jenkinsfile` の `withSonarQubeEnv('SonarQube')` と一致）
2. SonarQube 側で、プロジェクトキー `xm-i_GenJsonConfig` のプロジェクトを作成する
3. トークン: 他プロジェクト用の**プロジェクトトークン**ではこのプロジェクトを解析できません。**グローバル解析トークン**またはユーザートークンをサーバー設定に登録するか、プロジェクトごとのトークンを下記「プラグインを使わない場合」の方法で渡してください
4. Pipeline ジョブで本リポジトリの `Jenkinsfile` を指定する（**Branches to build**: `*/master`）

> **Quality Gate によるビルド成否判定**:
> `dotnet-sonarscanner begin` に `/d:sonar.qualitygate.wait=true`（タイムアウト 300 秒）を指定しており、`end` 実行時に Quality Gate の評価完了を待機して、Failed の場合はビルドを失敗させます（Webhook 設定は不要）。

### プラグインを使わず Credentials のみで実行する場合
`Jenkinsfile` 内の `withSonarQubeEnv('SonarQube') { ... }` を、コメントにある `withCredentials([string(credentialsId: 'sonarqube-token', variable: 'SONAR_AUTH_TOKEN')]) { ... }` に差し替えてください。

### 内部 HTTPS 証明書（`PKIX path building failed` 対策）
`https://sonarqube.home.internal` が内部 CA の証明書を使っている場合、スキャナーの Java が証明書を信頼できず `end` ステップで SSL エラーになることがあります。

- **方法 1**: エージェントの Java 用トラストストア（例: Ubuntu の `ca-certificates-java` が管理する `/etc/ssl/certs/java/cacerts`）にルート CA を追加し、`Jenkinsfile` の `environment` にある `SONAR_SCANNER_OPTS` 行を有効化する
- **方法 2**: PKCS#12 形式のトラストストア（`.p12`）を用意し、`dotnet-sonarscanner begin` に `/d:sonar.scanner.truststorePath=...` と `/d:sonar.scanner.truststorePassword=...` を追加する

### GitHub Webhook と Slack 通知
AutoDiAttributes と同じ設定です。

- GitHub の **Settings > Webhooks** に `https://<Jenkinsの公開URL>/github-webhook/` を `push` イベントで登録し、初回のみ手動でビルドする
- ビルド失敗時は Slack（チャンネル ID: `G016QPXM4DR`）に通知する。チャンネルを変える場合は `Jenkinsfile` の `slackSend(...)` の `channel` を変更する

---

## 2. IDE（Visual Studio / VS Code）での Connected Mode 設定

トークンなどの秘密情報はリポジトリに含めていないため、初回のみ各 IDE で自分の SonarQube トークンを登録してください。

- **Visual Studio**: 拡張機能 **SonarQube for Visual Studio** をインストールし、`GenJsonConfig.slnx` を開いて表示される共有バインドの案内に従う（`.sonarlint/GenJsonConfig.json` が自動検出される）
- **VS Code**: **SonarQube for IDE**（`sonarsource.sonarlint-vscode`）をインストールし、`.sonarlint/connectedMode.json` を検出した通知で **Use Configuration** を選ぶ

---

## 3. ローカルからの手動スキャン実行例（動作確認用）

.NET 11 SDK が必要です。

```bash
export SONAR_TOKEN="<あなたのSonarQubeトークン>"

dotnet tool restore
dotnet restore GenJsonConfig.slnx

dotnet tool run dotnet-sonarscanner begin \
  /k:"xm-i_GenJsonConfig" \
  /n:"GenJsonConfig" \
  /s:"$(pwd)/SonarQube.Analysis.xml" \
  /d:sonar.token="$SONAR_TOKEN"

dotnet build GenJsonConfig.slnx -c Release --no-restore

dotnet test GenJsonConfig.Tests/GenJsonConfig.Tests.csproj \
  -c Release \
  --no-build \
  --logger trx \
  --collect "XPlat Code Coverage;Format=opencover" \
  --results-directory ./TestResults

dotnet tool run dotnet-sonarscanner end /d:sonar.token="$SONAR_TOKEN"
```
