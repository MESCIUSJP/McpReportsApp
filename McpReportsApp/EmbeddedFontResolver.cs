using System.Reflection;
using GrapeCity.ActiveReports;
using GrapeCity.Documents.Text;

namespace McpReportsApp;

/// <summary>
/// アセンブリに埋め込んだIPAゴシックをActiveReportsの帳票描画に提供します。
/// </summary>
internal sealed class EmbeddedFontResolver : IFontResolver
{
    private static readonly Font Ipag = LoadFont();
    internal static readonly IFontResolver Instance = new EmbeddedFontResolver();

    /// <summary>
    /// 帳票が要求するフォントに対して、埋め込みIPAゴシックを候補として返します。
    /// このアプリではフォントファミリー名や太字・斜体の指定によらず、IPAゴシックを使用します。
    /// </summary>
    /// <param name="familyName">帳票が要求したフォントファミリー名。</param>
    /// <param name="isBold">帳票が要求した太字スタイル。</param>
    /// <param name="isItalic">帳票が要求した斜体スタイル。</param>
    /// <returns>帳票描画で利用するフォントを含むコレクション。</returns>
    public FontCollection GetFonts(string familyName, bool isBold, bool isItalic)
    {
        var fonts = new FontCollection();
        // 実行環境に日本語フォントがなくても文字を描画できるよう、埋め込みフォントを返します。
        fonts.AppendFonts(new[] { Ipag }, true);
        return fonts;
    }

    /// <summary>
    /// IPAゴシックの埋め込みリソースを読み込み、ActiveReportsで使えるFontに変換します。
    /// </summary>
    /// <returns>埋め込みリソースから生成したIPAゴシック。</returns>
    private static Font LoadFont()
    {
        // リソース名はプロジェクトの既定名前空間と Fonts フォルダー、ファイル名から決まります。
        using var fontStream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("McpReportsApp.Fonts.ipag.ttf")
            ?? throw new InvalidOperationException("Embedded Japanese font 'McpReportsApp.Fonts.ipag.ttf' was not found.");

        return Font.FromStream(fontStream);
    }
}
