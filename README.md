# Azure Functionsで動作するActiveReports MCPツール

このアプリは.NET 10 Isolated Workerを使用したAzure Functionsアプリです。Functions MCP拡張機能を通じて`create_report`ツールを公開します。ツールは請求書明細を受け取り、JSON文字列として埋め込み帳票`Invoice_bluegray.rdlx`のパラメーターに設定してPDFを生成します。生成したPDFは非公開のBlob Storageに保存し、15分で有効期限が切れる読み取り専用のダウンロードURLを返します。帳票生成にHTTPトリガーは使用せず、MCPを呼び出し口とします。

帳票生成処理はテンプレートの`Function1.cs`にまとめています。`EmbeddedFontResolver.cs`は埋め込み日本語フォントをActiveReportsに提供し、`Program.cs`はFunctionsホストとBlob Storageクライアントを設定します。

## ローカルでの実行

1. `McpReportsApp/McpReportsApp.csproj`を復元してビルドします。
2. Blob Storageを有効にしたAzuriteを起動します。既存の`local.settings.json`では、FunctionsホストとBlobクライアントの両方が`AzureWebJobsStorage=UseDevelopmentStorage=true`を使用するよう設定されています。
3. Azure Functions Core Toolsでアプリを起動します。MCP Streamable HTTPエンドポイントは`/runtime/webhooks/mcp`です。付属の起動プロファイルを使う場合は`http://localhost:7029/runtime/webhooks/mcp`でアクセスできます。
4. `datajson`と`fileName`を指定して`create_report`を呼び出します。`datajson`には請求書明細の配列を表すJSON文字列を指定します。各明細には、埋め込み帳票のデータソースに対応する`ID`、`BillNo`、`SlipNo`、`CustomerID`、`CustomerName`、`Products`、`Number`、`UnitPrice`、`Date`を含めてください。`fileName`には`.pdf`拡張子を含むPDFファイル名（例：`請求書_2026-12.pdf`）を指定し、パスは含めないでください。

呼び出しごとに一意のBlobパスを割り当てるため、後続の呼び出しで既存の帳票が上書きされることはありません。指定された`fileName`はBlob名とダウンロード時のファイル名に使用されます。日本語名はUTF-8で指定し、古いクライアント向けにはASCIIの代替名も設定します。ツールの結果には`fileName`、`blobPath`、`downloadUrl`、`expiresAtUtc`が含まれます。`downloadUrl`は一時的なベアラーリンクです。意図された呼び出し元以外に共有したり、ログへ出力したりしないでください。

## Azureの設定

`BlobServiceUri`にストレージアカウントのBlobエンドポイントを設定し、Function AppでマネージドIDを有効にしてください。帳票のアップロードとユーザー委任SAS URLの署名に必要な権限として、マネージドIDにストレージアカウントまたは対象コンテナーの**Storage Blob Data Contributor**と、ストレージアカウントの**Storage Blob Delegator**を付与します。Functionsホスト用の`AzureWebJobsStorage`は別途設定してください。`ReportsBlobContainer`は省略可能で、省略時は`reports`を使用します。

ローカルで実行する場合は、アプリの起動前にAzuriteを起動してください。Azureへデプロイする場合はコンテナーを非公開に保ちます。このツールが許可するのは、個別のBlobに対する15分間の読み取りアクセスのみです。

## ActiveReportsのライセンス

Azure Functionsアプリでは、`sa3client`で生成したライセンスファイルをアプリケーションに埋め込む必要があります。このプロジェクトには`McpReportsApp.sa3licx`を埋め込みリソースとして含めています。`GenerateArLicense`は`false`に設定し、通常のビルド時に行われるライセンスの自動生成を無効にしています。

ライセンスファイルを再生成する場合は、Azure Functions向けの有効なライセンスが登録された環境で、プロジェクトディレクトリから次のコマンドを実行してください。

```powershell
sa3client lc -p "ARPJ(20.0.0.0)" -t "McpReportsApp.dll" -o "McpReportsApp.sa3licx"
```

Azure Functionsで利用する配布ライセンスについては、ActiveReportsのライセンス手順を確認してください。
