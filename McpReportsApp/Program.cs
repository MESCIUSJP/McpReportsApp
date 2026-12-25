using Azure.Identity;
using Azure.Monitor.OpenTelemetry.Exporter;
using Azure.Storage.Blobs;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using McpReportsApp;

// Azure Functions の Isolated Worker 用ホストを作成します。
var builder = FunctionsApplication.CreateBuilder(args);

// ASP.NET Core 統合を有効にし、HTTP ベースの Functions 拡張機能を利用できるようにします。
builder.ConfigureFunctionsWebApplication();

// BlobServiceUri が設定されている場合は、接続文字列ではなくエンドポイントと資格情報チェーンを使います。
var blobServiceUri = builder.Configuration["BlobServiceUri"];
if (!string.IsNullOrWhiteSpace(blobServiceUri))
{
    // 設定ミスのまま別の接続方法へ切り替わらないよう、絶対 HTTP(S) URI であることを確認します。
    if (!Uri.TryCreate(blobServiceUri, UriKind.Absolute, out var serviceUri) ||
        (serviceUri.Scheme != Uri.UriSchemeHttps && serviceUri.Scheme != Uri.UriSchemeHttp))
    {
        throw new InvalidOperationException("BlobServiceUri must be an absolute HTTP or HTTPS URI.");
    }

    // Azure上ではマネージドID、開発環境では利用可能な開発者資格情報を DefaultAzureCredential が選択します。
    builder.Services.AddSingleton(new BlobServiceClient(serviceUri, new DefaultAzureCredential()));
}
else
{
    // BlobServiceUri が未設定の場合は、ローカル実行などで使う接続文字列を利用します。
    var storageConnectionString = builder.Configuration["AzureWebJobsStorage"];
    if (string.IsNullOrWhiteSpace(storageConnectionString))
    {
        throw new InvalidOperationException("Configure BlobServiceUri or AzureWebJobsStorage.");
    }

    builder.Services.AddSingleton(new BlobServiceClient(storageConnectionString));
}

if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
{
    // 接続文字列がある環境だけ Azure Monitor へテレメトリを送信します。
    builder.Services.AddOpenTelemetry()
        .UseFunctionsWorkerDefaults()
        .UseAzureMonitorExporter();
}

builder.Build().Run();
