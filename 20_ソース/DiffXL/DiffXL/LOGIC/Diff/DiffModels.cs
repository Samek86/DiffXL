using System;
using System.Collections.Generic;
using System.Threading;

namespace DiffXL.LOGIC.Diff
{
    /// <summary>
    /// 差分の種類。
    /// </summary>
    public enum DiffKind
    {
        /// <summary>セルテキスト差分。</summary>
        Text,

        /// <summary>画像内容差分。</summary>
        Image,

        /// <summary>左のみに存在する画像。</summary>
        ImageOnlyLeft,

        /// <summary>右のみに存在する画像。</summary>
        ImageOnlyRight,

        /// <summary>シート構成などの構造差分。</summary>
        Structure,

        /// <summary>セル背景色差分。</summary>
        Background,

        /// <summary>テーブル行の削除（左のみ）。</summary>
        TableRowDelete,

        /// <summary>テーブル行の挿入（右のみ）。</summary>
        TableRowInsert,

        /// <summary>テーブル内セルの内容変更。</summary>
        TableCellChange,

        /// <summary>キー一致で対応したテーブル行の移動。</summary>
        TableRowMove,

        /// <summary>図形内容差分。</summary>
        Shape,

        /// <summary>左のみに存在する図形。</summary>
        ShapeOnlyLeft,

        /// <summary>右のみに存在する図形。</summary>
        ShapeOnlyRight
    }

    /// <summary>
    /// 1 件の差分。
    /// </summary>
    public sealed class DiffItem
    {
        /// <summary>
        /// 差分の種類。
        /// </summary>
        public DiffKind Kind { get; set; }

        /// <summary>
        /// 左シート名。
        /// </summary>
        public string SheetLeft { get; set; }

        /// <summary>
        /// 右シート名。
        /// </summary>
        public string SheetRight { get; set; }

        /// <summary>
        /// 左セル番地など（例: B12）。
        /// </summary>
        public string AddressLeft { get; set; }

        /// <summary>
        /// 右セル番地など。
        /// </summary>
        public string AddressRight { get; set; }

        /// <summary>
        /// 要約メッセージ。
        /// </summary>
        public string Summary { get; set; }

        /// <summary>
        /// 左画像のキャッシュパス。
        /// </summary>
        public string LeftImagePath { get; set; }

        /// <summary>
        /// 右画像のキャッシュパス。
        /// </summary>
        public string RightImagePath { get; set; }

        /// <summary>
        /// 差分マスク画像パス。
        /// </summary>
        public string DiffMaskPath { get; set; }

        /// <summary>
        /// 行方向の目安（MiniMap 用。大きいほど下）。
        /// </summary>
        public double OrderHint { get; set; }

        /// <summary>
        /// 画像ローカル座標のハイライト領域一覧（ピクセル）。
        /// </summary>
        public List<HighlightRegion> HighlightRegions { get; set; } = new List<HighlightRegion>();

        /// <summary>
        /// 左テーブル ID。
        /// </summary>
        public string TableIdLeft { get; set; }

        /// <summary>
        /// 右テーブル ID。
        /// </summary>
        public string TableIdRight { get; set; }

        /// <summary>
        /// 左テーブル内の行インデックス（0 始まり。不明時は null）。
        /// </summary>
        public int? RowIndexLeft { get; set; }

        /// <summary>
        /// 右テーブル内の行インデックス（0 始まり。不明時は null）。
        /// </summary>
        public int? RowIndexRight { get; set; }

        /// <summary>
        /// 左セル背景色（#AARRGGBB。なしは null）。
        /// </summary>
        public string BackgroundLeft { get; set; }

        /// <summary>
        /// 右セル背景色（#AARRGGBB。なしは null）。
        /// </summary>
        public string BackgroundRight { get; set; }

        /// <summary>内容ストリームのペア index。未割当は -1。</summary>
        public int StreamPairIndex { get; set; } = -1;
    }

    /// <summary>
    /// 1 回の比較結果。
    /// </summary>
    public sealed class DiffResult
    {
        /// <summary>
        /// 差分一覧。
        /// </summary>
        public List<DiffItem> Items { get; set; } = new List<DiffItem>();

        /// <summary>
        /// 比較に使用したシート対応。
        /// </summary>
        public List<SheetPair> SheetPairs { get; set; } = new List<SheetPair>();

        /// <summary>
        /// 左ファイルパス。
        /// </summary>
        public string LeftPath { get; set; }

        /// <summary>
        /// 右ファイルパス。
        /// </summary>
        public string RightPath { get; set; }

        /// <summary>
        /// 比較に要した時間。
        /// </summary>
        public TimeSpan Elapsed { get; set; }

        /// <summary>
        /// エラーメッセージ（致命的失敗時）。
        /// </summary>
        public string ErrorMessage { get; set; }

        /// <summary>
        /// 比較に使用したキャッシュディレクトリ。
        /// </summary>
        public string CacheDirectory { get; set; }

        /// <summary>
        /// 縦スクロール用の内容対応マップ（シートごと）。
        /// </summary>
        public ContentScrollMapSet ScrollMaps { get; set; } = new ContentScrollMapSet();

        /// <summary>
        /// シートごとの統合対応（画像対応 + スクロールマップ）。
        /// </summary>
        public IList<SheetAlignment> Alignments { get; set; } = new List<SheetAlignment>();

        /// <summary>
        /// 左ブックの正規化内容（内容ベース比較用。未設定可）。
        /// </summary>
        public WorkbookContent LeftContent { get; set; }

        /// <summary>
        /// 右ブックの正規化内容（内容ベース比較用。未設定可）。
        /// </summary>
        public WorkbookContent RightContent { get; set; }

        /// <summary>
        /// 段階別所要時間（読込・表・画像・配置）。
        /// </summary>
        public CompareTimings Timings { get; set; } = new CompareTimings();

        /// <summary>
        /// 内容を比較済みのシートペアキー（"左\t右"）。
        /// </summary>
        public List<string> ComparedPairKeys { get; set; } = new List<string>();

        /// <summary>
        /// UI がシート遅延比較を使ったか（状態表示用）。
        /// </summary>
        public bool IsLazy { get; set; }
    }

    /// <summary>
    /// 比較の段階別ミリ秒。
    /// </summary>
    public sealed class CompareTimings
    {
        /// <summary>xlsx 抽出・モデル構築。</summary>
        public long ReadMs { get; set; }

        /// <summary>セル袋＋表 LCS。</summary>
        public long TableMs { get; set; }

        /// <summary>画像 DP＋視覚比較＋図形。</summary>
        public long ImageMs { get; set; }

        /// <summary>ストリーム Attach／マージ。</summary>
        public long LayoutMs { get; set; }

        /// <summary>初回 Realize（UI）。未計測は -1。</summary>
        public long RealizeMs { get; set; } = -1;

        /// <summary>Compare 全体。</summary>
        public long TotalMs { get; set; }
    }

    /// <summary>
    /// 左右シートの対応。
    /// </summary>
    public sealed class SheetPair
    {
        /// <summary>
        /// 左シート名。
        /// </summary>
        public string LeftSheet { get; set; }

        /// <summary>
        /// 右シート名。
        /// </summary>
        public string RightSheet { get; set; }

        /// <summary>
        /// 手動対応かどうか。
        /// </summary>
        public bool IsManual { get; set; }
    }

    /// <summary>
    /// 比較オプション。
    /// </summary>
    public sealed class CompareOptions
    {
        /// <summary>
        /// 手動シート対応（null なら同名自動）。
        /// </summary>
        public List<SheetPair> ManualSheetPairs { get; set; }

        /// <summary>
        /// 左アンカーセル（例: A10）。未指定可。
        /// </summary>
        public string AnchorLeftAddress { get; set; }

        /// <summary>
        /// 右アンカーセル。未指定可。
        /// </summary>
        public string AnchorRightAddress { get; set; }

        /// <summary>
        /// 手動画像対応ピン（null または空なら自動マッチのみ）。
        /// </summary>
        public List<ManualImagePin> ManualImagePins { get; set; }

        /// <summary>
        /// true なら FocusPair（無ければ先頭ペア）だけ内容比較する。
        /// 既定 false（全シート。ContentDiffSmoke 互換）。
        /// </summary>
        public bool LazySheets { get; set; }

        /// <summary>
        /// LazySheets 時に先に比較するペア。null なら対応の先頭。
        /// </summary>
        public SheetPair FocusPair { get; set; }

        /// <summary>
        /// テーブル行対応に使うキー列（行内 0 始まり）。null または空なら従来の順序保存アラインのみ。
        /// </summary>
        public List<int> KeyColumns { get; set; }

        /// <summary>
        /// 比較中断トークン。既定は None（中断しない）。
        /// </summary>
        public CancellationToken CancellationToken { get; set; }

        /// <summary>
        /// 比較ルール（空白無視など）。後続チャンクで消費する。未設定可。
        /// </summary>
        public CompareRules Rules { get; set; }
    }

    /// <summary>
    /// 比較ルール。既定はすべてオフ／0（後続チャンクで適用。ここではモデルのみ）。
    /// </summary>
    public sealed class CompareRules
    {
        /// <summary>空白を無視して比較する。</summary>
        public bool IgnoreWhitespace { get; set; }

        /// <summary>大文字小文字を無視して比較する。</summary>
        public bool IgnoreCase { get; set; }

        /// <summary>数値の絶対許容差。0 なら無効。</summary>
        public double NumericToleranceAbsolute { get; set; }

        /// <summary>数値の相対許容差（パーセント）。0 なら無効。</summary>
        public double NumericTolerancePercent { get; set; }

        /// <summary>空欄と 0 を同一視する。</summary>
        public bool EmptyEqualsZero { get; set; }
    }

    /// <summary>
    /// 左右画像の手動ピン留め（強制ペア）。
    /// </summary>
    public sealed class ManualImagePin
    {
        /// <summary>左シート名。</summary>
        public string LeftSheet { get; set; }

        /// <summary>右シート名。</summary>
        public string RightSheet { get; set; }

        /// <summary>左画像 ContentHash（優先キー）。</summary>
        public string LeftImageHash { get; set; }

        /// <summary>右画像 ContentHash（優先キー）。</summary>
        public string RightImageHash { get; set; }
    }

    /// <summary>
    /// セルの表示値。
    /// </summary>
    public sealed class CellValue
    {
        /// <summary>
        /// A1 形式アドレス。
        /// </summary>
        public string Address { get; set; }

        /// <summary>
        /// 表示テキスト。
        /// </summary>
        public string Text { get; set; }

        /// <summary>
        /// 行番号（1 始まり）。
        /// </summary>
        public int Row { get; set; }

        /// <summary>
        /// 列番号（1 始まり）。
        /// </summary>
        public int Column { get; set; }
    }

    /// <summary>
    /// 埋め込み画像。
    /// </summary>
    public sealed class EmbeddedImage
    {
        /// <summary>
        /// パッケージ内の元パス（例: xl/media/image1.png）。
        /// </summary>
        public string PackagePath { get; set; }

        /// <summary>
        /// ファイル名。
        /// </summary>
        public string FileName { get; set; }

        /// <summary>
        /// 抽出先フルパス。
        /// </summary>
        public string ExtractedPath { get; set; }

        /// <summary>
        /// 関連シート名（不明な場合は null）。
        /// </summary>
        public string SheetName { get; set; }

        /// <summary>
        /// 簡易コンテンツハッシュ（十六進）。
        /// </summary>
        public string ContentHash { get; set; }

        /// <summary>
        /// 画像幅（不明時は 0）。
        /// </summary>
        public int PixelWidth { get; set; }

        /// <summary>
        /// 画像高さ（不明時は 0）。
        /// </summary>
        public int PixelHeight { get; set; }

        /// <summary>
        /// ファイルサイズ（バイト。不明時は 0）。
        /// </summary>
        public long FileSizeBytes { get; set; }

        /// <summary>
        /// シート上のアンカー行（1 始まり。drawing の from/row + 1。不明時は 0）。
        /// 互換用。実体は <see cref="Anchor"/>.RowStart と同期させる。
        /// </summary>
        public int AnchorRow { get; set; }

        /// <summary>
        /// シート上のアンカー列（1 始まり。drawing の from/col + 1。不明時は 0）。
        /// 互換用。実体は <see cref="Anchor"/>.ColStart と同期させる。
        /// </summary>
        public int AnchorColumn { get; set; }

        /// <summary>
        /// 占有セル矩形（from〜to。1 始まり inclusive）。不明時は null。
        /// </summary>
        public AnchorRect Anchor { get; set; }
    }

    /// <summary>
    /// シート対応の結果（対応ペアと片側のみシート）。
    /// </summary>
    public sealed class SheetMatchResult
    {
        /// <summary>
        /// 対応したシートペア。
        /// </summary>
        public List<SheetPair> Pairs { get; set; } = new List<SheetPair>();

        /// <summary>
        /// 左のみのシート名。
        /// </summary>
        public List<string> LeftOnlySheets { get; set; } = new List<string>();

        /// <summary>
        /// 右のみのシート名。
        /// </summary>
        public List<string> RightOnlySheets { get; set; } = new List<string>();
    }

    /// <summary>
    /// 差分の向き（変更 / 左側のみ / 右側のみ）。一覧・フィルタ・集計で共通に使う。
    /// </summary>
    public enum DiffChangeKind
    {
        /// <summary>両側にあって内容が違う。</summary>
        Changed,

        /// <summary>左側ファイルにのみある。</summary>
        LeftOnly,

        /// <summary>右側ファイルにのみある。</summary>
        RightOnly
    }

    /// <summary>
    /// 差分種類フィルタ（すべて / 変更 / 左側のみ / 右側のみ）。
    /// </summary>
    public enum DiffChangeFilter
    {
        /// <summary>すべて。</summary>
        All = 0,

        /// <summary>変更のみ。</summary>
        Changed = 1,

        /// <summary>左側のみ。</summary>
        LeftOnly = 2,

        /// <summary>右側のみ。</summary>
        RightOnly = 3
    }

    /// <summary>
    /// DiffItem / ストリームペアを差分の向きへ分類する共通ヘルパー。
    /// 正本は StreamPairIndex で、ここでは分類だけを行う（再アラインしない）。
    /// </summary>
    public static class DiffChangeClassifier
    {
        /// <summary>
        /// 1 件の DiffItem の向き。片側のみ系 Kind はその向き、それ以外は変更。
        /// テキスト差分は Summary の片側表記でも判定する（DiffResultLinker と同じ基準）。
        /// </summary>
        public static DiffChangeKind ClassifyItem(DiffItem item)
        {
            if (item == null)
            {
                return DiffChangeKind.Changed;
            }

            switch (item.Kind)
            {
                case DiffKind.ImageOnlyLeft:
                case DiffKind.ShapeOnlyLeft:
                case DiffKind.TableRowDelete:
                    return DiffChangeKind.LeftOnly;
                case DiffKind.ImageOnlyRight:
                case DiffKind.ShapeOnlyRight:
                case DiffKind.TableRowInsert:
                    return DiffChangeKind.RightOnly;
            }

            // テキスト差分は番地の有無で判定（DiffResultLinker.IsLeftOnlyText と同じ基準）
            if (item.Kind == DiffKind.Text
                && !string.IsNullOrEmpty(item.AddressLeft)
                && string.IsNullOrEmpty(item.AddressRight))
            {
                return DiffChangeKind.LeftOnly;
            }

            if (item.Kind == DiffKind.Text
                && !string.IsNullOrEmpty(item.AddressRight)
                && string.IsNullOrEmpty(item.AddressLeft))
            {
                return DiffChangeKind.RightOnly;
            }

            return DiffChangeKind.Changed;
        }

        /// <summary>
        /// ストリームペアの向き。SkipLeft は左側のみ、SkipRight は右側のみ。
        /// Match ペアは、そのペアに属する DiffItem の向きで決める
        /// （変更が 1 件でもあれば変更、片側のみだけならその向き、無ければ変更扱い）。
        /// </summary>
        public static DiffChangeKind ClassifyPair(
            ContentStreamPair pair,
            IEnumerable<DiffItem> pairItems)
        {
            if (pair != null && pair.Op == AlignOp.SkipLeft)
            {
                return DiffChangeKind.LeftOnly;
            }

            if (pair != null && pair.Op == AlignOp.SkipRight)
            {
                return DiffChangeKind.RightOnly;
            }

            bool hasLeft = false;
            bool hasRight = false;
            if (pairItems != null)
            {
                foreach (DiffItem item in pairItems)
                {
                    if (item == null || item.Kind == DiffKind.Structure)
                    {
                        continue;
                    }

                    DiffChangeKind kind = ClassifyItem(item);
                    if (kind == DiffChangeKind.Changed)
                    {
                        return DiffChangeKind.Changed;
                    }

                    if (kind == DiffChangeKind.LeftOnly)
                    {
                        hasLeft = true;
                    }
                    else
                    {
                        hasRight = true;
                    }
                }
            }

            if (hasLeft && !hasRight)
            {
                return DiffChangeKind.LeftOnly;
            }

            if (hasRight && !hasLeft)
            {
                return DiffChangeKind.RightOnly;
            }

            return DiffChangeKind.Changed;
        }

        /// <summary>
        /// フィルタに一致するか。
        /// </summary>
        public static bool Matches(DiffChangeFilter filter, DiffChangeKind kind)
        {
            switch (filter)
            {
                case DiffChangeFilter.Changed:
                    return kind == DiffChangeKind.Changed;
                case DiffChangeFilter.LeftOnly:
                    return kind == DiffChangeKind.LeftOnly;
                case DiffChangeFilter.RightOnly:
                    return kind == DiffChangeKind.RightOnly;
                default:
                    return true;
            }
        }
    }
}
