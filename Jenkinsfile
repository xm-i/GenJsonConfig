// GenJsonConfig SonarQube 解析・テスト実行用 Jenkins Declarative Pipeline
// 実行要件:
// - Linux ビルドエージェント（Git が PATH にあること）
// - Jenkins の「.NET SDK Support」プラグインで、.NET 11 SDK のツールを名前 ".NET11" で登録済みであること
//   （Manage Jenkins > Tools > .NET SDK installations）。dotnet はこのツールから PATH に追加される
//   ※ 本リポジトリのテスト・デモプロジェクトは net11.0 のみをターゲットとしているため、.NET 10 SDK ではビルドできない
//   ※ SonarScanner の Java は SonarQube サーバーから自動取得される（エージェントへの Java インストールは不要）
// - Jenkins の「SonarQube Scanner」プラグインでサーバー名 "SonarQube" (URL: https://sonarqube.home.internal) を登録済みであること
//   ※ withSonarQubeEnv を使わず Secret text クレデンシャルのみで実行する場合は、ステージ内のコメント例に切り替えてください
// - GitHub Webhook による自動ビルドを行う場合は、Jenkins に「GitHub」プラグインがインストールされていること
// - 失敗時の Slack 通知を行うため、Jenkins に「Slack Notification」プラグインをインストールし、システム設定（Manage Jenkins > System > Slack）でワークスペース・認証情報を設定済みであること（通知先チャンネル ID: G016QPXM4DR）

pipeline {
  // Windows エージェントは "windows" ラベルのジョブ専用のため、ラベル指定なしで Linux ノードに割り当てる
  agent any

  options {
    // 多重実行によるビルド成果物・.sonarqube 作業フォルダの競合を防止
    disableConcurrentBuilds()
  }

  triggers {
    // GitHub Webhook（/github-webhook/）からの push 通知で自動ビルドを実行
    githubPush()
  }

  environment {
    // SonarQube 側で作成したプロジェクトのキーと一致させる（.sonarlint/*.json も同じ値にする）
    SONAR_PROJECT_KEY = 'xm-i_GenJsonConfig'
    SONAR_PROJECT_NAME = 'GenJsonConfig'
    // dotnet CLI の初回実行メッセージ・テレメトリを抑止
    DOTNET_NOLOGO = 'true'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    // 内部証明書エラー (PKIX path building failed) が発生する場合は、トラストストアを指定してください（詳細は docs/sonarqube.md 参照）
    // SONAR_SCANNER_OPTS = '-Djavax.net.ssl.trustStore=/etc/ssl/certs/java/cacerts -Djavax.net.ssl.trustStorePassword=changeit'
  }

  stages {
    stage('Checkout') {
      steps {
        checkout scm
      }
    }

    stage('SonarQube Analysis & Test') {
      steps {
        // Jenkins「Tools > .NET SDK installations」の Name と一致させる
        // Jenkins「システム設定 > SonarQube servers」の Name と一致させる
        withDotNet(sdk: '.NET11') {
        withSonarQubeEnv('SonarQube') {
          // ※ SonarQube プラグインの withSonarQubeEnv を使わない場合の代替例:
          // withCredentials([string(credentialsId: 'sonarqube-token', variable: 'SONAR_AUTH_TOKEN')]) {
          sh '''#!/usr/bin/env bash
            set -euo pipefail

            # 前回実行時の中間成果物をクリーンアップ
            rm -rf .sonarqube TestResults

            SONAR_HOST="${SONAR_HOST_URL:-https://sonarqube.home.internal}"
            SONAR_HOST="${SONAR_HOST%/}"
            TOKEN="${SONAR_AUTH_TOKEN:-${SONAR_TOKEN:-}}"
            if [ -z "$TOKEN" ]; then
              echo 'SONAR_AUTH_TOKEN (または SONAR_TOKEN) が設定されていません。Jenkins の SonarQube 設定または Credentials を確認してください。' >&2
              exit 1
            fi

            dotnet --info

            # ローカルツール（dotnet-sonarscanner）と NuGet パッケージを復元
            dotnet tool restore
            dotnet restore GenJsonConfig.slnx

            # SonarScanner 開始（Community Build のため sonar.branch.name は指定しない）
            # sonar.qualitygate.wait=true により、end 実行時に Quality Gate 評価完了まで待機し Failed ならビルドを失敗させる
            dotnet tool run dotnet-sonarscanner begin \
              "/k:${SONAR_PROJECT_KEY}" \
              "/n:${SONAR_PROJECT_NAME}" \
              "/s:${WORKSPACE}/SonarQube.Analysis.xml" \
              "/d:sonar.host.url=${SONAR_HOST}" \
              "/d:sonar.token=${TOKEN}" \
              '/d:sonar.qualitygate.wait=true' \
              '/d:sonar.qualitygate.timeout=300'

            # ソリューション全体のビルド（Release）
            dotnet build GenJsonConfig.slnx -c Release --no-restore

            # 単体テスト実行および TRX・OpenCover カバレッジ計測
            dotnet test GenJsonConfig.Tests/GenJsonConfig.Tests.csproj \
              -c Release \
              --no-build \
              --logger 'trx' \
              --collect 'XPlat Code Coverage;Format=opencover' \
              --results-directory ./TestResults

            # 解析結果を SonarQube サーバーへ送信し、Quality Gate 評価完了まで待機（Failed 時は非ゼロ終了）
            dotnet tool run dotnet-sonarscanner end "/d:sonar.token=${TOKEN}"
          '''
          // }
        }
        }
      }
    }

    // 現在は sonar.qualitygate.wait=true により上記ステージ内で Quality Gate 評価まで待機して成否を判定しています
    // Webhook 方式で Quality Gate を独立ステージに分離したい場合は、上記 begin 引数の
    // /d:sonar.qualitygate.wait=true と /d:sonar.qualitygate.timeout=300 を外し、
    // SonarQube 側で Jenkins 向け Webhook を設定したうえで以下のコメントを解除してください
    // stage('Quality Gate') {
    //   steps {
    //     timeout(time: 5, unit: 'MINUTES') {
    //       waitForQualityGate abortPipeline: true
    //     }
    //   }
    // }
  }

  post {
    always {
      archiveArtifacts artifacts: 'TestResults/**', allowEmptyArchive: true
      sh 'rm -rf .sonarqube'
    }

    failure {
      script {
        def buildUrl = env.BUILD_URL ? (env.BUILD_URL.endsWith('/') ? env.BUILD_URL : "${env.BUILD_URL}/") : ''
        def jobInfo = buildUrl ? "<${buildUrl}|${env.JOB_NAME} #${env.BUILD_NUMBER}>" : "${env.JOB_NAME} #${env.BUILD_NUMBER}"
        def consoleInfo = buildUrl ? "\nコンソールログ: <${buildUrl}console|確認する>" : ''
        slackSend(
          channel: 'G016QPXM4DR',
          color: 'danger',
          message: "GenJsonConfig のビルド・テスト・SonarQube 解析に失敗しました。\nジョブ: ${jobInfo}${consoleInfo}"
        )
      }
    }
  }
}
