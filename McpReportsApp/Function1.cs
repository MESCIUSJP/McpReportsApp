using System.Reflection;
using System.Text.Json;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using GrapeCity.ActiveReports;
using GrapeCity.ActiveReports.Export.Pdf.Page;
using GrapeCity.ActiveReports.Rendering.IO;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Extensions.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace McpReportsApp;

public class Function1
{
    private readonly BlobServiceClient _blobServiceClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<Function1> _logger;

    public Function1(
        ILogger<Function1> logger,
        BlobServiceClient blobServiceClient,
        IConfiguration configuration)
    {
        _logger = logger;
        _blobServiceClient = blobServiceClient;
        _configuration = configuration;
    }

    // アセンブリに埋め込んだ帳票レイアウトを、リソース名で読み込みます。
    private const string ReportResourceName = "McpReportsApp.Invoice_bluegray.rdlx";

    // 返却するダウンロードURLは一時的な読み取り権限として扱います。
    private static readonly TimeSpan DownloadLinkLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// 請求書データを帳票に設定して指定されたファイル名のPDFを生成し、ダウンロード情報をMCPツールの結果として返します。
    /// </summary>
    /// <exception cref="ArgumentException">帳票データのJSON文字列が指定されていない場合にスローされます。</exception>
    /// <exception cref="ArgumentException">PDFファイル名が指定されていないか、ファイル名として使用できない形式の場合にスローされます。</exception>
    /// <exception cref="InvalidOperationException">埋め込み帳票テンプレートが見つからない場合にスローされます。</exception>
    [Function(nameof(Function1))]
    public async Task<string> Run(
        [McpToolTrigger("create_report", "請求書の明細データをJSON文字列とPDFファイル名で受け取り、PDFを作成して期限付きのダウンロードURLを返します。")]
        ToolInvocationContext context,
        [McpToolProperty(nameof(datajson), "帳票に設定する請求書データのJSON文字列です。明細行の配列を指定してください。各行はID、BillNo、SlipNo、CustomerID、CustomerName、Products、Number、UnitPrice、Dateを含め、同じ請求書の明細行ではBillNoとCustomerNameを同じ値にしてください。", true)]
        string datajson,
        [McpToolProperty(nameof(fileName), "生成するPDFのファイル名です。パスを含めず、.pdf拡張子を付けて指定してください。例: 請求書_2026-12.pdf", true)]
        string fileName)
    {
        // 帳票レイアウトのデータセットへ渡すJSONが空だと帳票を生成できないため、描画前に検証します。
        if (string.IsNullOrWhiteSpace(datajson))
        {
            throw new ArgumentException("帳票データのJSON文字列（datajson）は必須です。", nameof(datajson));
        }

        // ファイル名はBlob名とContent-Dispositionヘッダーに使うため、前後の空白を除いてから検証します。
        fileName = fileName.Trim();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("PDFファイル名（fileName）は必須です。", nameof(fileName));
        }

        // Blobの保存先はこの値をパスの末尾に使うため、パス区切り文字を許可しません。
        // 引用符や制御文字も許可しないことで、ダウンロード応答ヘッダーへの混入を防ぎます。
        if (!fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains('"')
            || fileName.Any(char.IsControl))
        {
            throw new ArgumentException("PDFファイル名にはパスや引用符、制御文字を含めず、拡張子 .pdf を指定してください。", nameof(fileName));
        }

        // ファイルシステム上の配置場所に依存しないよう、アセンブリに埋め込んだ帳票を読み込みます。
        var assembly = Assembly.GetExecutingAssembly();

        // リソース名は帳票ファイルのビルドアクションと既定の名前空間に対応します。
        using var stream = assembly.GetManifestResourceStream(ReportResourceName)
            ?? throw new InvalidOperationException($"埋め込み帳票テンプレート '{ReportResourceName}' が見つかりません。");

        // RDLX形式の帳票レイアウトを読み込み、パラメーター設定とPDF出力を行います。
        var pageReport = new PageReport(new StreamReader(stream));

        // 帳票で指定された日本語フォントを埋め込みIPAゴシックから解決できるようにします。
        pageReport.FontResolver = new EmbeddedFontResolver();

        // 埋め込み帳票の先頭パラメーターは、請求書明細JSONを受け取る設定です。
        pageReport.Document.Parameters[0].Values[0].Value = datajson;

        // 生成したPDFは一時ファイルを介さずBlob Storageへ送るため、メモリ上の出力先を用意します。
        Settings pdfSetting = new Settings();
        PdfRenderingExtension pdfRenderingExtension = new PdfRenderingExtension();
        MemoryStreamProvider outputProvider = new MemoryStreamProvider();

        // 帳票のページをPDF形式にレンダリングし、出力プロバイダーへ書き込みます。
        pageReport.Document.Render(pdfRenderingExtension, outputProvider, pdfSetting);

        // プロバイダーが保持する主出力ストリームをコピーし、Blobアップロード用のバイト列にします。
        using MemoryStream ms = new MemoryStream();
        outputProvider.GetPrimaryStream().OpenStream().CopyTo(ms);

        // PDFの保存と、MCPクライアントが直接ダウンロードするための期限付きURL発行をまとめて行います。
        var storedReport = await SaveReportAsync(ms.ToArray(), fileName);
        _logger.LogInformation(
            "Created report at blob path {BlobPath} using MCP tool {ToolName}.",
            storedReport.BlobPath,
            context.Name);

        // 呼び出し元がファイル名とURLを扱えるよう、URLの有効期限とBlobの保存先もJSONで返します。
        return JsonSerializer.Serialize(new
        {
            fileName,
            downloadUrl = storedReport.DownloadUrl.AbsoluteUri,
            expiresAtUtc = storedReport.ExpiresAtUtc,
            blobPath = storedReport.BlobPath
        });
    }

    /// <summary>
    /// 生成したPDFをBlob Storageへ保存し、ダウンロード用SAS URLと保存情報をまとめて返します。
    /// </summary>
    /// <param name="pdfBytes">保存するPDFのバイト列。</param>
    /// <param name="fileName">Blob名に使用するPDFファイル名。</param>
    /// <returns>Blobの場所、ダウンロードURL、有効期限を含む帳票情報。</returns>
    private async Task<StoredReport> SaveReportAsync(byte[] pdfBytes, string fileName)
    {
        // 保存先コンテナーは設定で変更でき、未指定の場合はreportsを使用します。
        var containerName = _configuration["ReportsBlobContainer"] ?? "reports";
        var containerClient = _blobServiceClient.GetBlobContainerClient(containerName);
        await containerClient.CreateIfNotExistsAsync();

        // 年月単位の階層で整理し、GUIDを挟むことで同じファイル名の帳票同士が上書きされないようにします。
        var blobName = $"{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid():N}/{fileName}";
        var blobClient = containerClient.GetBlobClient(blobName);
        await blobClient.UploadAsync(
            new BinaryData(pdfBytes),
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/pdf" }
            });

        // PDFを非公開のまま配布できるよう、読み取り専用で有効期限を設けたURLを発行します。
        var expiresAt = DateTimeOffset.UtcNow.Add(DownloadLinkLifetime);
        var downloadUrl = await CreateDownloadUrlAsync(blobClient, expiresAt, fileName);
        return new StoredReport($"{containerName}/{blobName}", downloadUrl, expiresAt);
    }

    /// <summary>
    /// 指定したBlobを読み取るための期限付きSAS URLを作成します。
    /// </summary>
    /// <param name="blobClient">URLの対象となる保存済みBlob。</param>
    /// <param name="expiresAt">SAS URLの有効期限。</param>
    /// <param name="fileName">ダウンロード時に使用するPDFファイル名。</param>
    /// <returns>対象Blobの読み取りに使える期限付きURL。</returns>
    private async Task<Uri> CreateDownloadUrlAsync(BlobClient blobClient, DateTimeOffset expiresAt, string fileName)
    {
        var now = DateTimeOffset.UtcNow;
        // filename*にはUTF-8でエンコードした元の名前を設定し、日本語を扱えないクライアント向けにASCII名も併記します。
        var asciiFallbackFileName = new string(fileName.Select(character => character <= 0x7F ? character : '_').ToArray());
        var encodedFileName = Uri.EscapeDataString(fileName);
        var sasBuilder = new BlobSasBuilder
        {
            BlobContainerName = blobClient.BlobContainerName,
            BlobName = blobClient.Name,
            Resource = "b",
            // クライアントとStorage間の時計のずれを考慮し、有効開始時刻を5分前にします。
            StartsOn = now.AddMinutes(-5),
            ExpiresOn = expiresAt,
            ContentDisposition = $"attachment; filename=\"{asciiFallbackFileName}\"; filename*=UTF-8''{encodedFileName}"
        };
        sasBuilder.SetPermissions(BlobSasPermissions.Read);

        if (blobClient.CanGenerateSasUri)
        {
            // ストレージ共有キーを利用できる接続では、BlobClientから直接SASを作成します。
            return blobClient.GenerateSasUri(sasBuilder);
        }

        // マネージドIDなど共有キーを持たない接続では、ユーザー委任キーでSASを署名します。
        // この操作にはStorage Blob Delegatorロールが必要です。
        var delegationKeyOptions = new BlobGetUserDelegationKeyOptions(expiresAt.AddMinutes(5))
        {
            StartsOn = now.AddMinutes(-5)
        };
        var delegationKeyResponse = await _blobServiceClient.GetUserDelegationKeyAsync(delegationKeyOptions);
        return blobClient.GenerateUserDelegationSasUri(sasBuilder, delegationKeyResponse.Value);
    }

    /// <summary>
    /// 保存した帳票のBlobパス、ダウンロードURL、およびURLの有効期限を保持します。
    /// </summary>
    private sealed record StoredReport(string BlobPath, Uri DownloadUrl, DateTimeOffset ExpiresAtUtc);
}
