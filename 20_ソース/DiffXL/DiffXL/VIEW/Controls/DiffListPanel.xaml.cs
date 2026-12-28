using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiffXL.LOGIC.Diff;

namespace DiffXL.VIEW.Controls
{
    /// <summary>
    /// 差分一覧の 1 行。PairIndex はストリームペア index（アラインの正本）。
    /// </summary>
    public sealed class DiffListRow
    {
        /// <summary>ストリームペア index。</summary>
        public int PairIndex { get; set; }

        /// <summary>差分の向き。</summary>
        public DiffChangeKind Kind { get; set; }

        /// <summary>種類ラベル（変更 / 左側のみ / 右側のみ / 画像変更 / 背景のみ）。</summary>
        public string KindLabel { get; set; }

        /// <summary>シートラベル。</summary>
        public string SheetLabel { get; set; }

        /// <summary>位置ラベル（行12 / 表 行5 / 画像 など）。</summary>
        public string PositionLabel { get; set; }

        /// <summary>左側の内容要約。</summary>
        public string LeftText { get; set; }

        /// <summary>右側の内容要約。</summary>
        public string RightText { get; set; }

        /// <summary>左側の内容全文（ツールチップ用）。</summary>
        public string LeftFullText { get; set; }

        /// <summary>右側の内容全文（ツールチップ用）。</summary>
        public string RightFullText { get; set; }

        /// <summary>左側に表示する内容があるか（空ツールチップの抑止用）。</summary>
        public bool HasLeftText
        {
            get { return !string.IsNullOrEmpty(LeftFullText); }
        }

        /// <summary>右側に表示する内容があるか（空ツールチップの抑止用）。</summary>
        public bool HasRightText
        {
            get { return !string.IsNullOrEmpty(RightFullText); }
        }

        /// <summary>種類の色帯。</summary>
        public Brush KindBrush
        {
            get
            {
                switch (Kind)
                {
                    case DiffChangeKind.LeftOnly:
                        return DiffListPanel.LeftOnlyBrush;
                    case DiffChangeKind.RightOnly:
                        return DiffListPanel.RightOnlyBrush;
                    default:
                        return DiffListPanel.ChangedBrush;
                }
            }
        }
    }

    /// <summary>
    /// 現在シートの差分をストリームペア順に一覧表示する下部パネル。
    /// 行を選ぶと左右本文・MiniMap が同じペアへ移動する（移動自体は MainWindow が行う）。
    /// 一覧はペア列を読むだけで、再アラインや高さ変更はしない。
    /// </summary>
    public partial class DiffListPanel : UserControl
    {
        /// <summary>変更の色帯（黄土）。</summary>
        internal static readonly Brush ChangedBrush = Frozen(0xFF, 0xD9, 0x77, 0x06);

        /// <summary>左側のみの色帯（青）。</summary>
        internal static readonly Brush LeftOnlyBrush = Frozen(0xFF, 0x25, 0x63, 0xEB);

        /// <summary>右側のみの色帯（緑）。</summary>
        internal static readonly Brush RightOnlyBrush = Frozen(0xFF, 0x05, 0x96, 0x69);

        /// <summary>内容列の最小幅。</summary>
        private const double ContentColumnMinWidth = 240;

        /// <summary>列幅計算で空けておくリスト左右の余白（横スクロールバーの誤表示防止）。</summary>
        private const double ListEdgeAllowance = 8;

        private readonly List<DiffListRow> _allRows = new List<DiffListRow>();
        private DiffChangeFilter _filter = DiffChangeFilter.All;
        private bool _suppressSelectionEvent;

        public DiffListPanel()
        {
            InitializeComponent();
        }

        /// <summary>行が選ばれた（引数は PairIndex）。</summary>
        public event Action<int> RowActivated;

        /// <summary>種類フィルタが変わった。</summary>
        public event Action<DiffChangeFilter> FilterChanged;

        /// <summary>折りたたみが押された。</summary>
        public event Action CollapseRequested;

        /// <summary>現在の種類フィルタ。</summary>
        public DiffChangeFilter Filter
        {
            get { return _filter; }
        }

        /// <summary>
        /// 行一覧を差し替える（フィルタは維持）。
        /// </summary>
        public void SetRows(IList<DiffListRow> rows)
        {
            _allRows.Clear();
            if (rows != null)
            {
                _allRows.AddRange(rows);
            }

            ApplyFilter();
        }

        /// <summary>
        /// フィルタを外から設定する（イベントは出さない）。
        /// </summary>
        public void SetFilter(DiffChangeFilter filter)
        {
            _filter = filter;
            SyncFilterButtons();
            ApplyFilter();
        }

        /// <summary>
        /// PairIndex の行を選択する（RowActivated は出さない）。表示中に行が無ければ何もしない。
        /// </summary>
        public void SelectByPairIndex(int pairIndex)
        {
            var items = RowsList.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var row = items[i] as DiffListRow;
                if (row != null && row.PairIndex == pairIndex)
                {
                    _suppressSelectionEvent = true;
                    try
                    {
                        RowsList.SelectedIndex = i;
                        RowsList.ScrollIntoView(row);
                    }
                    finally
                    {
                        _suppressSelectionEvent = false;
                    }

                    return;
                }
            }
        }

        /// <summary>
        /// ストリームペア列と差分項目から一覧行を作る。
        /// 差分ペア集合は DiffPairNavigator.CollectDiffPairIndices と同じ基準
        /// （Skip ペア ∪ StreamPairIndex 付き非 Structure 項目）で、順序はペア順。
        /// Match ペアに項目が複数あるときは項目ごとに 1 行（PairIndex は同じ）。
        /// </summary>
        public static List<DiffListRow> BuildRows(
            IList<ContentStreamPair> pairs,
            IEnumerable<DiffItem> items,
            string sheetLabel)
        {
            var rows = new List<DiffListRow>();
            if (pairs == null)
            {
                return rows;
            }

            var itemsByPair = new Dictionary<int, List<DiffItem>>();
            if (items != null)
            {
                foreach (DiffItem item in items)
                {
                    if (item == null || item.Kind == DiffKind.Structure || item.StreamPairIndex < 0
                        || item.StreamPairIndex >= pairs.Count)
                    {
                        continue;
                    }

                    List<DiffItem> list;
                    if (!itemsByPair.TryGetValue(item.StreamPairIndex, out list))
                    {
                        list = new List<DiffItem>();
                        itemsByPair[item.StreamPairIndex] = list;
                    }

                    list.Add(item);
                }
            }

            for (int i = 0; i < pairs.Count; i++)
            {
                ContentStreamPair pair = pairs[i];
                if (pair == null)
                {
                    continue;
                }

                List<DiffItem> pairItems;
                itemsByPair.TryGetValue(i, out pairItems);
                bool isSkip = pair.Op != AlignOp.Match;
                if (!isSkip && (pairItems == null || pairItems.Count == 0))
                {
                    continue;
                }

                if (isSkip || pairItems == null || pairItems.Count <= 1)
                {
                    rows.Add(MakeRow(i, pair, pairItems, sheetLabel));
                }
                else
                {
                    foreach (DiffItem item in pairItems)
                    {
                        rows.Add(MakeRow(i, pair, new List<DiffItem> { item }, sheetLabel));
                    }
                }
            }

            return rows;
        }

        private static DiffListRow MakeRow(
            int pairIndex,
            ContentStreamPair pair,
            List<DiffItem> pairItems,
            string sheetLabel)
        {
            DiffChangeKind kind = DiffChangeClassifier.ClassifyPair(pair, pairItems);
            string label;
            switch (kind)
            {
                case DiffChangeKind.LeftOnly:
                    label = "左側のみ";
                    break;
                case DiffChangeKind.RightOnly:
                    label = "右側のみ";
                    break;
                default:
                    label = "変更";
                    if (pairItems != null && pairItems.Count == 1)
                    {
                        if (pairItems[0].Kind == DiffKind.Image)
                        {
                            label = "画像変更";
                        }
                        else if (pairItems[0].Kind == DiffKind.Background)
                        {
                            label = "背景のみ";
                        }
                    }

                    break;
            }

            string leftText = DescribeBlock(pair.Left);
            string rightText = DescribeBlock(pair.Right);
            if (pair.Op == AlignOp.SkipLeft)
            {
                rightText = "（対応なし）";
            }
            else if (pair.Op == AlignOp.SkipRight)
            {
                leftText = "（対応なし）";
            }
            else if (pairItems != null && pairItems.Count == 1
                && !string.IsNullOrEmpty(pairItems[0].Summary)
                && string.IsNullOrEmpty(leftText) && string.IsNullOrEmpty(rightText))
            {
                leftText = pairItems[0].Summary;
            }

            return new DiffListRow
            {
                PairIndex = pairIndex,
                Kind = kind,
                KindLabel = label,
                SheetLabel = sheetLabel ?? string.Empty,
                PositionLabel = PositionLabelOf(pair),
                LeftText = Shorten(leftText),
                RightText = Shorten(rightText),
                LeftFullText = leftText ?? string.Empty,
                RightFullText = rightText ?? string.Empty
            };
        }

        private static string PositionLabelOf(ContentStreamPair pair)
        {
            ContentStreamBlock block = pair.Left ?? pair.Right;
            if (block == null)
            {
                return string.Empty;
            }

            switch (block.Kind)
            {
                case ContentBlockKind.Image:
                    return block.Row > 0
                        ? string.Format(CultureInfo.InvariantCulture, "画像 行{0}", block.Row)
                        : "画像";
                case ContentBlockKind.Shape:
                    return block.Row > 0
                        ? string.Format(CultureInfo.InvariantCulture, "図形 行{0}", block.Row)
                        : "図形";
                case ContentBlockKind.TableHeader:
                    return block.Row > 0
                        ? string.Format(CultureInfo.InvariantCulture, "表 行{0}", block.Row)
                        : "表";
                case ContentBlockKind.TableRow:
                case ContentBlockKind.Table:
                    return block.Row > 0
                        ? string.Format(CultureInfo.InvariantCulture, "表 行{0}", block.Row)
                        : "表";
                default:
                    return block.Row > 0
                        ? string.Format(CultureInfo.InvariantCulture, "行{0}", block.Row)
                        : string.Empty;
            }
        }

        /// <summary>
        /// ブロックの内容全文（セルは " / " 連結）。
        /// </summary>
        private static string DescribeBlock(ContentStreamBlock block)
        {
            if (block == null)
            {
                return string.Empty;
            }

            string text;
            switch (block.Kind)
            {
                case ContentBlockKind.Image:
                    if (block.Image != null && block.Image.PixelWidth > 0)
                    {
                        text = string.Format(
                            CultureInfo.InvariantCulture,
                            "画像 {0}×{1}",
                            block.Image.PixelWidth,
                            block.Image.PixelHeight);
                    }
                    else
                    {
                        text = "画像";
                    }

                    break;
                case ContentBlockKind.Shape:
                    text = block.Shape != null && !string.IsNullOrEmpty(block.Shape.Text)
                        ? block.Shape.Text
                        : "図形";
                    break;
                case ContentBlockKind.Table:
                    text = block.Table != null
                        ? string.Format(
                            CultureInfo.InvariantCulture,
                            "表 {0}行",
                            block.Table.Rows != null ? block.Table.Rows.Count : 0)
                        : "表";
                    break;
                default:
                    text = JoinCells(block.Cells);
                    break;
            }

            return (text ?? string.Empty).Trim();
        }

        /// <summary>
        /// 一覧用の 1 行要約（改行を空白にし、長すぎるものは切り詰める）。
        /// </summary>
        private static string Shorten(string text)
        {
            text = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            if (text.Length > 160)
            {
                text = text.Substring(0, 160) + "…";
            }

            return text;
        }

        private static string JoinCells(IList<CellContent> cells)
        {
            if (cells == null || cells.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            foreach (CellContent cell in cells)
            {
                if (cell == null || string.IsNullOrEmpty(cell.Text))
                {
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append(" / ");
                }

                sb.Append(cell.Text.Trim());
            }

            return sb.ToString();
        }

        private void ApplyFilter()
        {
            var visible = new List<DiffListRow>();
            foreach (DiffListRow row in _allRows)
            {
                if (DiffChangeClassifier.Matches(_filter, row.Kind))
                {
                    visible.Add(row);
                }
            }

            _suppressSelectionEvent = true;
            try
            {
                RowsList.ItemsSource = visible;
            }
            finally
            {
                _suppressSelectionEvent = false;
            }

            CountText.Text = _filter == DiffChangeFilter.All
                ? string.Format(CultureInfo.InvariantCulture, "このシート {0}件", _allRows.Count)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "このシート {0}件（全 {1}件）",
                    visible.Count,
                    _allRows.Count);
        }

        private void SyncFilterButtons()
        {
            FilterAllBtn.IsChecked = _filter == DiffChangeFilter.All;
            FilterChangedBtn.IsChecked = _filter == DiffChangeFilter.Changed;
            FilterLeftOnlyBtn.IsChecked = _filter == DiffChangeFilter.LeftOnly;
            FilterRightOnlyBtn.IsChecked = _filter == DiffChangeFilter.RightOnly;
        }

        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            DiffChangeFilter next = DiffChangeFilter.All;
            if (ReferenceEquals(sender, FilterChangedBtn))
            {
                next = DiffChangeFilter.Changed;
            }
            else if (ReferenceEquals(sender, FilterLeftOnlyBtn))
            {
                next = DiffChangeFilter.LeftOnly;
            }
            else if (ReferenceEquals(sender, FilterRightOnlyBtn))
            {
                next = DiffChangeFilter.RightOnly;
            }

            _filter = next;
            SyncFilterButtons();
            ApplyFilter();
            Action<DiffChangeFilter> handler = FilterChanged;
            if (handler != null)
            {
                handler(_filter);
            }
        }

        private void Collapse_Click(object sender, RoutedEventArgs e)
        {
            Action handler = CollapseRequested;
            if (handler != null)
            {
                handler();
            }
        }

        /// <summary>
        /// 内容 2 列を、固定列を除いた残り幅の半分ずつにする。
        /// </summary>
        private void RowsList_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged)
            {
                return;
            }

            double rest = RowsList.ActualWidth
                - SystemParameters.VerticalScrollBarWidth
                - ListEdgeAllowance
                - ColumnWidth(KindColumn)
                - ColumnWidth(SheetColumn)
                - ColumnWidth(PositionColumn);
            double width = Math.Max(ContentColumnMinWidth, Math.Floor(rest / 2));
            LeftContentColumn.Width = width;
            RightContentColumn.Width = width;
        }

        private static double ColumnWidth(GridViewColumn column)
        {
            return double.IsNaN(column.Width) ? column.ActualWidth : column.Width;
        }

        private void RowsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionEvent)
            {
                return;
            }

            var row = RowsList.SelectedItem as DiffListRow;
            if (row == null)
            {
                return;
            }

            Action<int> handler = RowActivated;
            if (handler != null)
            {
                handler(row.PairIndex);
            }
        }

        private void RowsList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            int delta = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1;
            int next = RowsList.SelectedIndex + delta;
            if (next < 0 || next >= RowsList.Items.Count)
            {
                e.Handled = true;
                return;
            }

            RowsList.SelectedIndex = next;
            RowsList.ScrollIntoView(RowsList.SelectedItem);
            e.Handled = true;
        }

        private static Brush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
