using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiffXL.COMMON;
using DiffXL.LOGIC;
using DiffXL.LOGIC.Diff;
using DiffXL.VIEW;
using DiffXL.VIEW.Controls;
using DiffXL.VIEW.Dialogs;
using CompareOptions = DiffXL.LOGIC.Diff.CompareOptions;

namespace DiffXL
{
    /// <summary>
    /// メインウィンドウ。起動選択・比較・同期・MiniMap を統合する。
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>
        /// 比較セッション。
        /// </summary>
        private readonly CompareSession _session = new CompareSession();

        /// <summary>
        /// 差分強調。
        /// </summary>
        private DiffHighlightController _highlightController;

        /// <summary>
        /// スクロール同期。
        /// </summary>
        private ScrollSyncService _scrollSync;

        /// <summary>
        /// 差分一覧パネル表示中か。
        /// </summary>
        private bool _diffListVisible = true;

        /// <summary>
        /// 折りたたみ前の差分一覧行の高さ。
        /// </summary>
        private double _diffListHeight = 200;

        /// <summary>
        /// シート内検索のヒットペア index 列。
        /// </summary>
        private readonly List<int> _searchHits = new List<int>();

        /// <summary>
        /// シート内検索の現在位置（_searchHits 内 index、-1 は未移動）。
        /// </summary>
        private int _searchPos = -1;

        /// <summary>
        /// 比較中断用トークンソース（比較中のみ非 null）。
        /// </summary>
        private System.Threading.CancellationTokenSource _compareCts;

        /// <summary>
        /// シート左右同期の再入防止。
        /// </summary>
        private bool _syncingSheets;

        /// <summary>
        /// 種類フィルタ左右同期の再入防止。
        /// </summary>
        private bool _syncingKindFilter;

        /// <summary>
        /// ツールバーのシート対応コンボ更新中。
        /// </summary>
        private bool _suppressPairComboEvent;

        /// <summary>
        /// ペインへのドロップまたは「開く」で、その側のファイルだけ差し替えて再比較する。
        /// </summary>
        private async void OnPaneFileDropped(bool isLeft, string path)
        {
            if (string.IsNullOrEmpty(path) || _session.IsBusy)
            {
                return;
            }

            if (isLeft)
            {
                _session.LeftPath = path;
                LeftPane.OpenFile(path);
                if (LeftPane.IsOpen)
                {
                    await RunCompareOnlyAsync();
                }
            }
            else
            {
                _session.RightPath = path;
                RightPane.OpenFile(path);
                if (RightPane.IsOpen)
                {
                    await RunCompareOnlyAsync();
                }
            }
        }

        private void OnDropRejected(string message)
        {
            if (StatusText != null)
            {
                StatusText.Text = message;
            }
        }

        /// <summary>
        /// 差分強調トグルの再入防止。
        /// </summary>
        private bool _updatingHighlightToggle;

        /// <summary>
        /// ホイールメッセージフィルタ登録済み。
        /// </summary>
        private bool _wheelFilterAttached;

        /// <summary>
        /// パン中（中ボタン or Alt+左ドラッグ）。
        /// </summary>
        private bool _isPanning;

        /// <summary>
        /// パン開始時のスクリーン座標。
        /// </summary>
        private Point _panLastScreen;

        /// <summary>
        /// パン対象ペイン（null なら左右両方）。
        /// </summary>
        private WorkbookPane _panPrimaryPane;

        /// <summary>
        /// MiniMap 用ビューポート定期ポーリング。
        /// </summary>
        private DispatcherTimer _viewportTimer;

        /// <summary>
        /// 低レベル マウスフック（クリックなしホイール用）。
        /// </summary>
        private IntPtr _mouseHook = IntPtr.Zero;

        /// <summary>
        /// フックコールバック保持（GC 防止）。
        /// </summary>
        private NativeInput.LowLevelMouseProc _mouseHookProc;

        /// <summary>
        /// 前回 MiniMap に出した左行（重複更新抑制）。
        /// </summary>
        private int _lastMiniMapLeftRow = -1;

        /// <summary>
        /// 前回 MiniMap に出した右行（重複更新抑制）。
        /// </summary>
        private int _lastMiniMapRightRow = -1;

        /// <summary>
        /// 前回 MiniMap に出したシート。
        /// </summary>
        private string _lastMiniMapSheet = string.Empty;

        /// <summary>
        /// コンストラクタ。
        /// </summary>
        public MainWindow()
        {
            InitializeComponent();
            LeftPane.OpenFailed += OnPaneOpenFailed;
            RightPane.OpenFailed += OnPaneOpenFailed;
            LeftPane.OpenSucceeded += OnPaneOpened;
            RightPane.OpenSucceeded += OnPaneOpened;
            LeftPane.SheetChangedByUser += OnLeftSheetChangedByUser;
            RightPane.SheetChangedByUser += OnRightSheetChangedByUser;
            // イベント駆動の即時同期（ポーリングは保険）
            LeftPane.ScrollInteracted += OnLeftPaneScrollInteracted;
            RightPane.ScrollInteracted += OnRightPaneScrollInteracted;
            // 内容ストリーム（統一リスト）の左右スクロール同期
            LeftPane.ContentScrollRatioChanged += OnLeftContentScrollRatioChanged;
            RightPane.ContentScrollRatioChanged += OnRightContentScrollRatioChanged;
            // 横スクロールも同じ位置へ同期
            if (LeftPane.ContentHostControl != null)
            {
                LeftPane.ContentHostControl.HorizontalScrollOffsetChanged += OnLeftHorizontalScrollChanged;
            }

            if (RightPane.ContentHostControl != null)
            {
                RightPane.ContentHostControl.HorizontalScrollOffsetChanged += OnRightHorizontalScrollChanged;
            }
            if (LeftPane.ContentHostControl != null)
            {
                LeftPane.ContentHostControl.KindFilterChanged += OnContentKindFilterChanged;
                LeftPane.ContentHostControl.ContentLoaded += RefreshDiffList;
            }

            if (RightPane.ContentHostControl != null)
            {
                RightPane.ContentHostControl.KindFilterChanged += OnContentKindFilterChanged;
                RightPane.ContentHostControl.ContentLoaded += RefreshDiffList;
            }

            Startup.StartCompareRequested += OnStartCompareRequested;
            if (DiffList != null)
            {
                DiffList.RowActivated += OnDiffListRowActivated;
                DiffList.FilterChanged += OnDiffChangeFilterChanged;
                DiffList.CollapseRequested += () => SetDiffListVisible(false);
            }

            if (LeftPane != null)
            {
                LeftPane.FileDropped += path => OnPaneFileDropped(isLeft: true, path: path);
                LeftPane.DropRejected += OnDropRejected;
            }

            if (RightPane != null)
            {
                RightPane.FileDropped += path => OnPaneFileDropped(isLeft: false, path: path);
                RightPane.DropRejected += OnDropRejected;
            }
            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
        }

        /// <summary>
        /// 起動時初期化。
        /// </summary>
        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _scrollSync = new ScrollSyncService
            {
                Enabled = AppSettings.Current.Ui == null || AppSettings.Current.Ui.SyncScroll
            };
            _scrollSync.StateChanged += OnScrollSyncStateChanged;
            ApplySyncStatusUi(_scrollSync.CurrentState);

            // 差分印は MiniMap のみ（左右ガターは廃止）
            _highlightController = new DiffHighlightController(MiniMap);

            bool highlightOn = AppSettings.Current.Diff == null || AppSettings.Current.Diff.HighlightEnabled;
            _updatingHighlightToggle = true;
            try
            {
                BtnHighlightToggle.IsChecked = highlightOn;
            }
            finally
            {
                _updatingHighlightToggle = false;
            }

            _highlightController.SetVisible(highlightOn);
            UpdateHighlightToggleCaption();
            ApplyImageHighlightVisible(highlightOn);
            _highlightController.VisibilityChanged += visible =>
            {
                // 画像ペアの枠・塗りも再比較なしで ON/OFF
                ApplyImageHighlightVisible(visible);
                if (visible)
                {
                    RefreshMiniMapForCurrentSheet();
                }

                if (_updatingHighlightToggle)
                {
                    return;
                }

                _updatingHighlightToggle = true;
                try
                {
                    if (BtnHighlightToggle.IsChecked != visible)
                    {
                        BtnHighlightToggle.IsChecked = visible;
                    }

                    UpdateHighlightToggleCaption();
                }
                finally
                {
                    _updatingHighlightToggle = false;
                }
            };

            MiniMap.NavigateRequested += OnMiniMapNavigate;
            MiniMap.ScrubStarted += OnMiniMapScrubStarted;
            MiniMap.ScrubEnded += OnMiniMapScrubEnded;
            AttachMouseWheelFilter();
            AttachLowLevelMouseHook();
            StartViewportTimer();

            // Excel は必須ではない（内容ビューで比較結果を表示）
            ShowStartup();

            if (App.AutoTest != null && App.AutoTest.Enabled)
            {
                // 起動 UI 経路を自動で駆動
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(async () => await RunAutoLiveTestAsync()));
            }
        }


        /// <summary>
        /// 起動画面から比較開始。
        /// </summary>
        private async void OnStartCompareRequested(string leftPath, string rightPath)
        {
            await OpenAndCompareAsync(leftPath, rightPath, resetOptions: true);
        }

        /// <summary>
        /// 再比較。
        /// </summary>
        private async void BtnRecompare_Click(object sender, RoutedEventArgs e)
        {
            if (!_session.HasBothPaths)
            {
                MessageBox.Show("比較対象ファイルがありません。", Common.AppDisplayName);
                return;
            }

            await RunCompareOnlyAsync();
        }

        /// <summary>
        /// シート対応。
        /// </summary>
        private async void BtnSheetMap_Click(object sender, RoutedEventArgs e)
        {
            if (!LeftPane.IsOpen || !RightPane.IsOpen)
            {
                MessageBox.Show("左右のブックを開いてから実行してください。", Common.AppDisplayName);
                return;
            }

            IReadOnlyList<string> leftSheets = LeftPane.GetSheetNames();
            IReadOnlyList<string> rightSheets = RightPane.GetSheetNames();
            if ((leftSheets == null || leftSheets.Count == 0) && _session.LastResult != null && _session.LastResult.LeftContent != null)
            {
                leftSheets = _session.LastResult.LeftContent.Sheets
                    .Where(s => s != null && !string.IsNullOrEmpty(s.Name))
                    .Select(s => s.Name)
                    .ToList();
            }

            if ((rightSheets == null || rightSheets.Count == 0) && _session.LastResult != null && _session.LastResult.RightContent != null)
            {
                rightSheets = _session.LastResult.RightContent.Sheets
                    .Where(s => s != null && !string.IsNullOrEmpty(s.Name))
                    .Select(s => s.Name)
                    .ToList();
            }

            if (leftSheets == null || leftSheets.Count == 0 || rightSheets == null || rightSheets.Count == 0)
            {
                MessageBox.Show("シート一覧を取得できません。先に比較を実行してください。", Common.AppDisplayName);
                return;
            }

            IList<SheetPair> existing = null;
            if (_session.Options != null && _session.Options.ManualSheetPairs != null
                && _session.Options.ManualSheetPairs.Count > 0)
            {
                existing = _session.Options.ManualSheetPairs;
            }
            else if (_session.LastResult != null)
            {
                existing = GetActiveSheetPairs(_session.LastResult);
            }

            var dialog = new SheetMapDialog(leftSheets.ToList(), rightSheets.ToList(), existing) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                if (dialog.ResetToSameName)
                {
                    _session.Options.ManualSheetPairs = null;
                }
                else if (dialog.ResultPairs != null)
                {
                    _session.Options.ManualSheetPairs = dialog.ResultPairs;
                }

                await RunCompareOnlyAsync();
            }
        }

        /// <summary>
        /// 左右ペインの現在選択を ManualSheetPairs にして再比較する。
        /// </summary>
        private async void BtnCompareCurrentPair_Click(object sender, RoutedEventArgs e)
        {
            if (!_session.HasBothPaths)
            {
                MessageBox.Show("比較対象ファイルがありません。", Common.AppDisplayName);
                return;
            }

            string left = LeftPane != null ? LeftPane.SelectedSheetName : null;
            string right = RightPane != null ? RightPane.SelectedSheetName : null;
            if (string.IsNullOrEmpty(left) && string.IsNullOrEmpty(right))
            {
                MessageBox.Show("左右のどちらかのシートを選択してください。", Common.AppDisplayName);
                return;
            }

            // 片側のみも許可（Structure + 片側表示）
            _session.Options.ManualSheetPairs = new List<SheetPair>
            {
                new SheetPair
                {
                    LeftSheet = left,
                    RightSheet = right,
                    IsManual = true
                }
            };

            StatusText.Text = string.Format(
                CultureInfo.InvariantCulture,
                "手動ペアで再比較: {0} ↔ {1}",
                string.IsNullOrEmpty(left) ? "（なし）" : left,
                string.IsNullOrEmpty(right) ? "（なし）" : right);
            Log.Info("この組み合わせで比較 L=" + (left ?? "") + " R=" + (right ?? ""));
            await RunCompareOnlyAsync();
        }

        /// <summary>
        /// 手動ピン適用後、指定シートの Match + SheetAlignment のみ再構築する。
        /// </summary>
        private void RebuildSheetAlignmentForPins(
            string leftSheet,
            string rightSheet,
            IList<EmbeddedImage> leftImages,
            IList<EmbeddedImage> rightImages)
        {
            DiffResult result = _session.LastResult;
            if (result == null)
            {
                return;
            }

            IList<ManualImagePin> sheetPins = GetPinsForSheet(leftSheet, rightSheet);
            IList<ImageCorrespondence> corr = ImageCorrespondenceService.Match(
                leftImages, rightImages, sheetPins);

            List<CellValue> leftCells = new List<CellValue>();
            List<CellValue> rightCells = new List<CellValue>();
            try
            {
                if (!string.IsNullOrEmpty(_session.LeftPath) && File.Exists(_session.LeftPath))
                {
                    using (var reader = XlsxPackageReader.Open(_session.LeftPath))
                    {
                        leftCells = reader.EnumerateCells(leftSheet).ToList();
                    }
                }

                if (!string.IsNullOrEmpty(_session.RightPath) && File.Exists(_session.RightPath))
                {
                    using (var reader = XlsxPackageReader.Open(_session.RightPath))
                    {
                        rightCells = reader.EnumerateCells(rightSheet).ToList();
                    }
                }
            }
            catch (Exception cellEx)
            {
                Log.Debug("ピン後セル再読込スキップ: " + cellEx.Message);
            }

            SheetAlignment rebuilt = SheetAlignmentBuilder.Build(
                leftSheet, rightSheet, leftCells, rightCells, corr);

            if (result.Alignments == null)
            {
                result.Alignments = new List<SheetAlignment>();
            }

            bool replaced = false;
            for (int i = 0; i < result.Alignments.Count; i++)
            {
                SheetAlignment a = result.Alignments[i];
                if (a == null)
                {
                    continue;
                }

                if (string.Equals(a.LeftSheet, leftSheet, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.RightSheet, rightSheet, StringComparison.OrdinalIgnoreCase))
                {
                    result.Alignments[i] = rebuilt;
                    replaced = true;
                    break;
                }
            }

            if (!replaced)
            {
                result.Alignments.Add(rebuilt);
            }

            // ScrollMaps も Alignments から再構成
            result.ScrollMaps = ContentScrollMapSet.FromAlignments(result.Alignments)
                ?? new ContentScrollMapSet();

            ApplyContentScrollMaps(result);
            Log.Info(string.Format(
                CultureInfo.InvariantCulture,
                "画像ピン適用: {0}/{1} pins={2} corr={3}",
                leftSheet,
                rightSheet,
                sheetPins != null ? sheetPins.Count : 0,
                corr != null ? corr.Count : 0));
        }

        private List<ManualImagePin> GetPinsForSheet(string leftSheet, string rightSheet)
        {
            if (_session.Options == null || _session.Options.ManualImagePins == null)
            {
                return new List<ManualImagePin>();
            }

            return _session.Options.ManualImagePins
                .Where(p => p != null
                    && string.Equals(p.LeftSheet, leftSheet, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.RightSheet, rightSheet, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static List<EmbeddedImage> CollectSideImages(
            IList<ImageCorrespondence> images,
            bool left)
        {
            var list = new List<EmbeddedImage>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (images == null)
            {
                return list;
            }

            foreach (ImageCorrespondence c in images)
            {
                if (c == null)
                {
                    continue;
                }

                EmbeddedImage img = left ? c.Left : c.Right;
                if (img == null)
                {
                    continue;
                }

                string key = !string.IsNullOrEmpty(img.ContentHash)
                    ? "h:" + img.ContentHash
                    : "p:" + (img.ExtractedPath ?? img.FileName ?? Guid.NewGuid().ToString());
                if (seen.Add(key))
                {
                    list.Add(img);
                }
            }

            return list;
        }

        /// <summary>
        /// 差分強調トグル（Checked/Unchecked のみ。Click 併用は再入で StackOverflow になり得る）。
        /// MiniMap と画像ハイライト（赤枠＋黄塗り）を再比較なしで切替。
        /// </summary>
        private void BtnHighlightToggle_CheckedChanged(object sender, RoutedEventArgs e)
        {
            if (_updatingHighlightToggle || _highlightController == null)
            {
                return;
            }

            _updatingHighlightToggle = true;
            try
            {
                bool on = BtnHighlightToggle.IsChecked == true;
                _highlightController.SetVisible(on);
                ApplyImageHighlightVisible(on);
                if (on)
                {
                    RefreshMiniMapForCurrentSheet();
                }

                UpdateHighlightToggleCaption();
                StatusText.Text = on
                    ? "差分印: MiniMap（現在シート）/ 画像ハイライト表示"
                    : "差分印: 非表示（結果・画像は保持）";
            }
            finally
            {
                _updatingHighlightToggle = false;
            }
        }

        /// <summary>
        /// 左右 ContentPane の差分強調（画像枠・セル黄ハイライト）を切替（再比較不要）。
        /// </summary>
        /// <param name="visible">枠・塗り・セル黄を出すなら true</param>
        private void ApplyImageHighlightVisible(bool visible)
        {
            try
            {
                if (LeftPane != null && LeftPane.ContentHostControl != null)
                {
                    LeftPane.ContentHostControl.SetHighlightVisible(visible);
                }

                if (RightPane != null && RightPane.ContentHostControl != null)
                {
                    RightPane.ContentHostControl.SetHighlightVisible(visible);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("ApplyImageHighlightVisible: " + ex.Message);
            }
        }

        /// <summary>
        /// 設定変更後に画像ハイライト色・線幅を再適用する。
        /// </summary>
        private void RefreshImageHighlightStyleFromSettings()
        {
            try
            {
                if (LeftPane != null && LeftPane.ContentHostControl != null)
                {
                    LeftPane.ContentHostControl.RefreshImageHighlightStyle();
                }

                if (RightPane != null && RightPane.ContentHostControl != null)
                {
                    RightPane.ContentHostControl.RefreshImageHighlightStyle();
                }
            }
            catch (Exception ex)
            {
                Log.Debug("RefreshImageHighlightStyleFromSettings: " + ex.Message);
            }
        }

        /// <summary>
        /// 埋め込み Excel 上のホイールを COM スクロールへ（HwndHost は WPF イベントを受け取らない）。
        /// </summary>
        private void AttachMouseWheelFilter()
        {
            if (_wheelFilterAttached)
            {
                return;
            }

            ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
            _wheelFilterAttached = true;
        }

        private void DetachMouseWheelFilter()
        {
            if (!_wheelFilterAttached)
            {
                return;
            }

            ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
            _wheelFilterAttached = false;
        }

        private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
        {
            if (handled)
            {
                return;
            }

            // 比較画面で左右が開いているときだけ
            if (MainCompareRoot == null || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return;
            }

            if ((LeftPane == null || !LeftPane.IsOpen) && (RightPane == null || !RightPane.IsOpen))
            {
                return;
            }

            // --- 中ボタン / Alt+左 でドラッグパン ---
            if (TryHandlePanMessage(ref msg, ref handled))
            {
                return;
            }

            bool isVWheel = msg.message == NativeInput.WM_MOUSEWHEEL;
            bool isHWheel = msg.message == NativeInput.WM_MOUSEHWHEEL;
            if (!isVWheel && !isHWheel)
            {
                return;
            }

            int wheelDelta = unchecked((short)((msg.wParam.ToInt64() >> 16) & 0xFFFF));
            if (wheelDelta == 0)
            {
                return;
            }

            // Shift+縦ホイール → 横スクロール（一般的な UI 慣習）
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            bool horizontal = isHWheel || (isVWheel && shift);

            NativeInput.POINT pt;
            if (!NativeInput.GetCursorPos(out pt))
            {
                return;
            }

            var screen = new Point(pt.X, pt.Y);
            try
            {
                WorkbookPane pane = HitTestPane(screen);
                if (pane != null)
                {
                    // ScrollInteracted → ApplyDrivenBy* が同一 UI スレッドで相手側をマップ同期
                    if (pane.TryScrollByWheelDelta(wheelDelta, horizontal))
                    {
                        handled = true;
                        UpdateMiniMapViewportFromScroll(
                            LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                            RightPane != null ? RightPane.LastKnownScrollRow : 1);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("wheel filter: " + ex.Message);
            }
        }

        /// <summary>
        /// スレッド メッセージ経路のパン（LL フックと併用）。
        /// </summary>
        private bool TryHandlePanMessage(ref MSG msg, ref bool handled)
        {
            int m = msg.message;
            NativeInput.POINT pt;
            if (!NativeInput.GetCursorPos(out pt))
            {
                return false;
            }

            // 中 / 右 / Alt+左
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
            if (m == NativeInput.WM_MBUTTONDOWN || m == NativeInput.WM_RBUTTONDOWN
                || (m == NativeInput.WM_LBUTTONDOWN && alt))
            {
                BeginPanAtScreen(pt.X, pt.Y, m == NativeInput.WM_RBUTTONDOWN);
                if (_isPanning)
                {
                    handled = true;
                    return true;
                }

                return false;
            }

            if (!_isPanning)
            {
                return false;
            }

            if (m == NativeInput.WM_MBUTTONUP || m == NativeInput.WM_RBUTTONUP || m == NativeInput.WM_LBUTTONUP)
            {
                EndPan();
                handled = true;
                return true;
            }

            if (m == NativeInput.WM_MOUSEMOVE)
            {
                ContinuePanAtScreen(pt.X, pt.Y);
                handled = true;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 本文スクロール位置を MiniMap の青帯（表示範囲）へ反映する。
        /// 左右行は内容マップ対応のまま渡し、ラベルは L{n} · R{m}。
        /// </summary>
        private void UpdateMiniMapViewportFromScroll(int leftRow, int rightRow)
        {
            if (MiniMap == null)
            {
                return;
            }

            int lr = leftRow > 0 ? leftRow : rightRow;
            int rr = rightRow > 0 ? rightRow : leftRow;
            if (lr < 1)
            {
                lr = 1;
            }

            if (rr < 1)
            {
                rr = lr;
            }

            string sheet = LeftPane != null && !string.IsNullOrEmpty(LeftPane.SelectedSheetName)
                ? LeftPane.SelectedSheetName
                : (RightPane != null ? RightPane.SelectedSheetName : string.Empty);
            sheet = sheet ?? string.Empty;

            // 同じ位置の連続更新はスキップ（描画負荷低減）
            if (lr == _lastMiniMapLeftRow
                && rr == _lastMiniMapRightRow
                && string.Equals(sheet, _lastMiniMapSheet, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _lastMiniMapLeftRow = lr;
            _lastMiniMapRightRow = rr;
            _lastMiniMapSheet = sheet;

            // シート帯 + 左右対応行で青帯を置く
            MiniMap.SetViewportMapped(sheet, lr, rr, visibleRows: 28);

            if (LeftPane != null && leftRow > 0)
            {
                LeftPane.NoteScrollRow(leftRow);
            }

            if (RightPane != null && rightRow > 0)
            {
                RightPane.NoteScrollRow(rightRow);
            }
        }

        /// <summary>
        /// シート名と行から MiniMap 上の OrderHint を推定する。
        /// </summary>
        private double EstimateOrderHintForViewport(string sheetName, int row)
        {
            row = Math.Max(1, row);
            if (_session.LastResult != null && _session.LastResult.Items != null && _session.LastResult.Items.Count > 0)
            {
                // 同じシートの差分の OrderHint からシート帯を推定
                var onSheet = _session.LastResult.Items
                    .Where(i => i != null
                        && (string.Equals(i.SheetLeft, sheetName, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(i.SheetRight, sheetName, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (onSheet.Count > 0)
                {
                    double minHint = onSheet.Min(i => Math.Abs(i.OrderHint));
                    // シート内オフセット（1000 刻みの下位）を行で上書き
                    double baseBand = Math.Floor(minHint / 1000.0) * 1000.0;
                    return baseBand + row;
                }
            }

            // シート対応のインデックスから推定
            IList<SheetPair> pairs = GetActiveSheetPairs(_session.LastResult);
            for (int i = 0; i < pairs.Count; i++)
            {
                SheetPair p = pairs[i];
                if (p == null)
                {
                    continue;
                }

                if (string.Equals(p.LeftSheet, sheetName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.RightSheet, sheetName, StringComparison.OrdinalIgnoreCase))
                {
                    return (i + 1) * 1000.0 + row;
                }
            }

            return row;
        }

        private void MainWindow_Closed(object sender, EventArgs e)
        {
            DetachMouseWheelFilter();
            DetachLowLevelMouseHook();
            StopViewportTimer();
        }

        /// <summary>
        /// 本文 ScrollRow を定期取得して MiniMap 青帯を追従させる。
        /// </summary>
        private void StartViewportTimer()
        {
            if (_viewportTimer != null)
            {
                return;
            }

            _viewportTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _viewportTimer.Tick += ViewportTimer_Tick;
            _viewportTimer.Start();
        }

        private void StopViewportTimer()
        {
            if (_viewportTimer == null)
            {
                return;
            }

            _viewportTimer.Tick -= ViewportTimer_Tick;
            _viewportTimer.Stop();
            _viewportTimer = null;
        }

        private void ViewportTimer_Tick(object sender, EventArgs e)
        {
            if (MainCompareRoot == null || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return;
            }

            if ((LeftPane == null || !LeftPane.IsOpen) && (RightPane == null || !RightPane.IsOpen))
            {
                return;
            }

            try
            {
                int lr = LeftPane != null ? LeftPane.LastKnownScrollRow : 1;
                int rr = RightPane != null ? RightPane.LastKnownScrollRow : 1;
                int lc = 1, rc = 1;
                bool any = false;

                if (LeftPane != null && LeftPane.IsOpen)
                {
                    if (LeftPane.TryGetScroll(out lr, out lc))
                    {
                        LeftPane.NoteScroll(lr, lc);
                        any = true;
                    }
                }

                if (RightPane != null && RightPane.IsOpen)
                {
                    if (RightPane.TryGetScroll(out rr, out rc))
                    {
                        RightPane.NoteScroll(rr, rc);
                        any = true;
                    }
                }

                if (any)
                {
                    UpdateMiniMapViewportFromScroll(lr, rr);
                }


            }
            catch (Exception ex)
            {
                Log.Debug("ViewportTimer: " + ex.Message);
            }
        }

        /// <summary>
        /// クリックなしでもホイールを拾う低レベル フック。
        /// </summary>
        private void AttachLowLevelMouseHook()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                return;
            }

            _mouseHookProc = LowLevelMouseHookCallback;
            using (var curProcess = System.Diagnostics.Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                IntPtr hMod = NativeInput.GetModuleHandle(curModule != null ? curModule.ModuleName : null);
                _mouseHook = NativeInput.SetWindowsHookEx(NativeInput.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
            }

            if (_mouseHook == IntPtr.Zero)
            {
                Log.Debug("LowLevel mouse hook のインストールに失敗しました。");
            }
        }

        private void DetachLowLevelMouseHook()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                NativeInput.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }

            _mouseHookProc = null;
        }

        private IntPtr LowLevelMouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode < NativeInput.HC_ACTION)
                {
                    return NativeInput.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                IntPtr fg = NativeInput.GetForegroundWindow();
                uint pid;
                NativeInput.GetWindowThreadProcessId(fg, out pid);
                if (pid != (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
                {
                    return NativeInput.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }

                var hs = (NativeInput.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(
                    lParam, typeof(NativeInput.MSLLHOOKSTRUCT));
                int x = hs.pt.X;
                int y = hs.pt.Y;
                int msg = wParam.ToInt32();

                // ホイール
                if (msg == NativeInput.WM_MOUSEWHEEL || msg == NativeInput.WM_MOUSEHWHEEL)
                {
                    int wheelDelta = unchecked((short)((hs.mouseData >> 16) & 0xFFFF));
                    bool horizontal = msg == NativeInput.WM_MOUSEHWHEEL
                        || (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        HandleWheelAtScreen(x, y, wheelDelta, horizontal);
                    }));
                }
                // 中ボタン パン / 右ボタンドラッグ パン（Excel セル選択と衝突しにくい）
                else if (msg == NativeInput.WM_MBUTTONDOWN || msg == NativeInput.WM_RBUTTONDOWN)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        BeginPanAtScreen(x, y, msg == NativeInput.WM_RBUTTONDOWN);
                    }));
                }
                else if (msg == NativeInput.WM_MOUSEMOVE && _isPanning)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ContinuePanAtScreen(x, y);
                    }));
                }
                else if (msg == NativeInput.WM_MBUTTONUP || msg == NativeInput.WM_RBUTTONUP || msg == NativeInput.WM_LBUTTONUP)
                {
                    if (_isPanning)
                    {
                        Dispatcher.BeginInvoke(new Action(EndPan));
                    }
                }
            }
            catch
            {
                // フック内で落とさない
            }

            return NativeInput.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        /// <summary>
        /// 左右どちらに乗っているか（両方ヒット時は X で判定）。
        /// </summary>
        private WorkbookPane HitTestPane(Point screen)
        {
            bool hitL = LeftPane != null && LeftPane.IsOpen && LeftPane.ContainsScreenPoint(screen);
            bool hitR = RightPane != null && RightPane.IsOpen && RightPane.ContainsScreenPoint(screen);
            if (hitL && hitR)
            {
                double mid = (LeftPane.GetScreenCenterX() + RightPane.GetScreenCenterX()) / 2.0;
                return screen.X <= mid ? LeftPane : RightPane;
            }

            if (hitL)
            {
                return LeftPane;
            }

            if (hitR)
            {
                return RightPane;
            }

            return null;
        }

        private void HandleWheelAtScreen(int screenX, int screenY, int wheelDelta, bool horizontal)
        {
            if (MainCompareRoot == null || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return;
            }

            if (wheelDelta == 0)
            {
                return;
            }

            var screen = new Point(screenX, screenY);
            try
            {
                WorkbookPane pane = HitTestPane(screen);
                if (pane == null)
                {
                    return;
                }
                // ScrollInteracted → ApplyDrivenBy* が内容マップで相手側を即時同期
                if (pane.TryScrollByWheelDelta(wheelDelta, horizontal))
                {
                    UpdateMiniMapViewportFromScroll(
                        LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                        RightPane != null ? RightPane.LastKnownScrollRow : 1);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("HandleWheelAtScreen: " + ex.Message);
            }
        }

        /// <summary>
        /// 左ペインのホイール操作後: 内容マップで右へ即時同期。
        /// </summary>
        private void OnLeftPaneScrollInteracted(WorkbookPane pane, int row, int col, bool horizontal)
        {
            if (_scrollSync == null || (_session != null && _session.IsBusy))
            {
                return;
            }

            try
            {
                // 横も列 1:1 で Apply（マップは縦のみ）。COM 連打は Service 側 16ms coalesce
                _scrollSync.ApplyDrivenByLeft(row, col);
                if (RightPane != null && _scrollSync.CurrentState != null
                    && !_scrollSync.SheetsUnpaired)
                {
                    RightPane.NoteScroll(
                        _scrollSync.CurrentState.RightRow,
                        _scrollSync.CurrentState.RightCol);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("OnLeftPaneScrollInteracted: " + ex.Message);
            }
        }

        /// <summary>
        /// 右ペインのホイール操作後: 内容マップで左へ即時同期。
        /// </summary>
        private void OnRightPaneScrollInteracted(WorkbookPane pane, int row, int col, bool horizontal)
        {
            if (_scrollSync == null || (_session != null && _session.IsBusy))
            {
                return;
            }

            try
            {
                _scrollSync.ApplyDrivenByRight(row, col);
                if (LeftPane != null && _scrollSync.CurrentState != null
                    && !_scrollSync.SheetsUnpaired)
                {
                    LeftPane.NoteScroll(
                        _scrollSync.CurrentState.LeftRow,
                        _scrollSync.CurrentState.LeftCol);
                }
            }
            catch (Exception ex)
            {
                Log.Debug("OnRightPaneScrollInteracted: " + ex.Message);
            }
        }

        private void BeginPanAtScreen(int screenX, int screenY, bool rightButton)
        {
            if (MainCompareRoot == null || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return;
            }

            var screen = new Point(screenX, screenY);
            WorkbookPane pane = HitTestPane(screen);
            if (pane == null)
            {
                return;
            }

            _isPanning = true;
            _panLastScreen = screen;
            _panPrimaryPane = pane;
            try
            {
                var helper = new WindowInteropHelper(this);
                if (helper.Handle != IntPtr.Zero)
                {
                    NativeInput.SetCapture(helper.Handle);
                }
            }
            catch
            {
                // ignore
            }

            StatusText.Text = rightButton
                ? "パン中…（右ドラッグで縦横移動）"
                : "パン中…（中ドラッグで縦横移動）";
        }

        private void ContinuePanAtScreen(int screenX, int screenY)
        {
            if (!_isPanning || _panPrimaryPane == null)
            {
                return;
            }

            var screen = new Point(screenX, screenY);
            double dx = screen.X - _panLastScreen.X;
            double dy = screen.Y - _panLastScreen.Y;
            if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1)
            {
                return;
            }

            _panLastScreen = screen;
            try
            {
                _panPrimaryPane.TryPanByPixels(dx, dy);
                if (_scrollSync != null && _scrollSync.Enabled)
                {
                    WorkbookPane other = _panPrimaryPane == LeftPane ? RightPane : LeftPane;
                    if (other != null && other.IsOpen)
                    {
                        other.TryPanByPixels(dx, dy);
                    }
                }

                UpdateMiniMapViewportFromScroll(
                    LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                    RightPane != null ? RightPane.LastKnownScrollRow : 1);
            }
            catch (Exception ex)
            {
                Log.Debug("ContinuePan: " + ex.Message);
            }
        }

        private void EndPan()
        {
            if (!_isPanning)
            {
                return;
            }

            _isPanning = false;
            _panPrimaryPane = null;
            try { NativeInput.ReleaseCapture(); } catch { /* ignore */ }
            StatusText.Text = "パン終了";
        }

        /// <summary>
        /// 設定。
        /// </summary>
        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            var win = new SettingsWindow { Owner = this };
            if (win.ShowDialog() == true)
            {
                if (_highlightController != null)
                {
                    _highlightController.RefreshStyleFromSettings();
                    bool on = AppSettings.Current.Diff != null && AppSettings.Current.Diff.HighlightEnabled;
                    BtnHighlightToggle.IsChecked = on;
                    _highlightController.SetVisible(on);
                    ApplyImageHighlightVisible(on);
                    RefreshImageHighlightStyleFromSettings();
                    UpdateHighlightToggleCaption();
                }

                if (_scrollSync != null)
                {
                    _scrollSync.Enabled = AppSettings.Current.Ui == null || AppSettings.Current.Ui.SyncScroll;
                    _scrollSync.RefreshPollIntervalFromSettings();
                }

                MiniMap.RefreshStyle();
                StatusText.Text = "設定を保存しました。";
            }
        }

        /// <summary>
        /// ScrollSyncService の状態変化 → 再同期トースト + ステータス。
        /// </summary>
        private void OnScrollSyncStateChanged(SyncSessionState state)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ShowSyncToastIfNeeded(state);
                    ApplySyncStatusUi(state);
                }));
                return;
            }

            ShowSyncToastIfNeeded(state);
            ApplySyncStatusUi(state);
        }

        /// <summary>
        /// フッタ SyncStatusText を状態に合わせる。
        /// </summary>
        private void ApplySyncStatusUi(SyncSessionState state)
        {
            if (state == null)
            {
                return;
            }

            string line = string.IsNullOrEmpty(state.StatusLine) ? "同期 —" : state.StatusLine;
            // 再同期ジャンプの通知は浮動トーストではなく下部ステータスバーに出す
            bool showHint = true;
            try
            {
                if (AppSettings.Current != null && AppSettings.Current.Ui != null)
                {
                    showHint = AppSettings.Current.Ui.ShowSyncToastOnJump;
                }
            }
            catch
            {
                showHint = true;
            }

            if (showHint && !string.IsNullOrEmpty(state.JumpHint))
            {
                line = line + "（" + state.JumpHint + "）";
            }

            if (SyncStatusText != null)
            {
                SyncStatusText.Text = line;
            }

            if (SyncStatusPanel != null)
            {
                string tip = line;
                if (!string.IsNullOrEmpty(state.JumpHint))
                {
                    tip = line + Environment.NewLine + state.JumpHint;
                }

                SyncStatusPanel.ToolTip = tip;
            }
        }

        /// <summary>
        /// 旧・浮動トースト通知。現在は ApplySyncStatusUi が下部ステータスバーに表示する。
        /// </summary>
        private void ShowSyncToastIfNeeded(SyncSessionState state)
        {
            // 意図的に何もしない（警告・通知は下部ステータスバーに集約）
        }

        /// <summary>
        /// 最初の画面へ戻る。
        /// </summary>
        private void BtnBackToStart_Click(object sender, RoutedEventArgs e)
        {
            CloseCompareWorkspace();
            ShowStartup();
        }

        /// <summary>
        /// ウィンドウサイズ変更（内容ビューは WPF レイアウトに追随）。
        /// </summary>
        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // no-op: ContentPane はレイアウト自動追従
        }

        /// <summary>
        /// 最大化／復元時。
        /// </summary>
        private void Window_StateChanged(object sender, EventArgs e)
        {
            // no-op: ContentPane はレイアウト自動追従
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F8)
            {
                bool prev = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                MoveToDiff(prev ? -1 : 1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.H && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                BtnHighlightToggle.IsChecked = BtnHighlightToggle.IsChecked != true;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                SetDiffListVisible(!_diffListVisible);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                ShowSearchBar();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (LoadingMask != null && LoadingMask.Visibility == Visibility.Visible)
                {
                    CancelCompare();
                    e.Handled = true;
                    return;
                }

                if (SearchBar != null && SearchBar.Visibility == Visibility.Visible)
                {
                    HideSearchBar();
                    e.Handled = true;
                    return;
                }
            }

            // PageUp/PageDown / Ctrl+矢印 → スクロール + ScrollInteracted → ApplyDriven
            if (TryHandleKeyboardScroll(e))
            {
                return;
            }
        }

        private void BtnPrevDiff_Click(object sender, RoutedEventArgs e)
        {
            MoveToDiff(-1);
        }

        private void BtnNextDiff_Click(object sender, RoutedEventArgs e)
        {
            MoveToDiff(1);
        }

        /// <summary>
        /// 左右 ContentPane に同じ種類フィルタを入れる。
        /// </summary>
        private void OnContentKindFilterChanged(StreamKindFilter filter)
        {
            if (_syncingKindFilter)
            {
                return;
            }

            _syncingKindFilter = true;
            try
            {
                ContentPane left = LeftPane != null ? LeftPane.ContentHostControl : null;
                ContentPane right = RightPane != null ? RightPane.ContentHostControl : null;
                if (left != null)
                {
                    left.KindFilter = filter;
                }

                if (right != null)
                {
                    right.KindFilter = filter;
                }

                if (MiniMap != null)
                {
                    MiniMap.KindFilter = filter;
                }
            }
            finally
            {
                _syncingKindFilter = false;
            }
        }

        /// <summary>
        /// 現在の VerticalOffset に対応するペアから、次／前の差分へジャンプする。端では循環。
        /// </summary>
        private void MoveToDiff(int delta)
        {
            ContentPane left = LeftPane != null ? LeftPane.ContentHostControl : null;
            ContentPane right = RightPane != null ? RightPane.ContentHostControl : null;
            ContentPane host = left ?? right;
            if (host == null)
            {
                if (StatusText != null)
                {
                    StatusText.Text = "差分なし";
                }

                return;
            }

            IList<int> indices = host.GetDiffPairIndices();
            if (indices == null || indices.Count == 0)
            {
                if (StatusText != null)
                {
                    StatusText.Text = "差分なし";
                }

                return;
            }

            int current = host.GetPairIndexAtVerticalOffset();
            int next = DiffPairNavigator.PickNextDiffPairIndex(indices, current, delta);
            if (next < 0)
            {
                if (StatusText != null)
                {
                    StatusText.Text = "差分なし";
                }

                return;
            }

            JumpToPairIndex(next);

            if (StatusText != null)
            {
                int pos = 1;
                for (int i = 0; i < indices.Count; i++)
                {
                    if (indices[i] == next)
                    {
                        pos = i + 1;
                        break;
                    }
                }

                StatusText.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "差分 {0}/{1}",
                    pos,
                    indices.Count);
            }
        }

        /// <summary>
        /// 左右本文と MiniMap を同じペアへ移動し、差分一覧の選択も合わせる。
        /// F8・差分一覧クリック・検索ジャンプの共通経路。
        /// </summary>
        private void JumpToPairIndex(int pairIndex)
        {
            ContentPane left = LeftPane != null ? LeftPane.ContentHostControl : null;
            ContentPane right = RightPane != null ? RightPane.ContentHostControl : null;
            _syncingContentScroll = true;
            try
            {
                if (left != null)
                {
                    left.ScrollToPairIndex(pairIndex);
                    left.HighlightPairIndex(pairIndex);
                }

                if (right != null)
                {
                    right.ScrollToPairIndex(pairIndex);
                    right.HighlightPairIndex(pairIndex);
                }

                PushMiniMapViewport();
            }
            finally
            {
                _syncingContentScroll = false;
            }

            if (DiffList != null)
            {
                DiffList.SelectByPairIndex(pairIndex);
            }
        }

        private void OnDiffListRowActivated(int pairIndex)
        {
            JumpToPairIndex(pairIndex);
            if (StatusText != null)
            {
                StatusText.Text = "準備完了";
            }
        }

        /// <summary>
        /// 差分一覧の向きフィルタを F8（左右 ContentPane）と MiniMap にも適用する。
        /// </summary>
        private void OnDiffChangeFilterChanged(DiffChangeFilter filter)
        {
            ContentPane left = LeftPane != null ? LeftPane.ContentHostControl : null;
            ContentPane right = RightPane != null ? RightPane.ContentHostControl : null;
            if (left != null)
            {
                left.ChangeFilter = filter;
            }

            if (right != null)
            {
                right.ChangeFilter = filter;
            }

            if (MiniMap != null)
            {
                MiniMap.ChangeFilter = filter;
            }
        }

        private void BtnDiffListToggle_CheckedChanged(object sender, RoutedEventArgs e)
        {
            SetDiffListVisible(BtnDiffListToggle.IsChecked == true);
        }

        /// <summary>
        /// 差分一覧パネルの表示／折りたたみ。折りたたみ時は行高を覚えて 0 にする。
        /// </summary>
        private void SetDiffListVisible(bool visible)
        {
            _diffListVisible = visible;
            if (BtnDiffListToggle != null && BtnDiffListToggle.IsChecked != visible)
            {
                BtnDiffListToggle.IsChecked = visible;
            }

            if (DiffListRow == null || DiffListSplitterRow == null)
            {
                return;
            }

            if (visible)
            {
                DiffListRow.MinHeight = 80;
                DiffListRow.Height = new GridLength(Math.Max(80, _diffListHeight));
                DiffListSplitterRow.Height = new GridLength(4);
                if (DiffList != null)
                {
                    DiffList.Visibility = Visibility.Visible;
                }

                if (DiffListSplitter != null)
                {
                    DiffListSplitter.Visibility = Visibility.Visible;
                }
            }
            else
            {
                if (DiffListRow.Height.IsAbsolute && DiffListRow.Height.Value > 0)
                {
                    _diffListHeight = DiffListRow.Height.Value;
                }

                DiffListRow.MinHeight = 0;
                DiffListRow.Height = new GridLength(0);
                DiffListSplitterRow.Height = new GridLength(0);
                if (DiffList != null)
                {
                    DiffList.Visibility = Visibility.Collapsed;
                }

                if (DiffListSplitter != null)
                {
                    DiffListSplitter.Visibility = Visibility.Collapsed;
                }
            }
        }

        /// <summary>
        /// 現在シートの差分一覧を再構築する。正本は本文と同じストリームペア列。
        /// </summary>
        private void RefreshDiffList()
        {
            if (DiffList == null)
            {
                return;
            }

            ContentPane host = LeftPane != null && LeftPane.ContentHostControl != null
                ? LeftPane.ContentHostControl
                : (RightPane != null ? RightPane.ContentHostControl : null);
            if (host == null || host.Pairs == null || host.Pairs.Count == 0)
            {
                DiffList.SetRows(new List<DiffListRow>());
                return;
            }

            string leftSheet = LeftPane != null ? LeftPane.SelectedSheetName : null;
            string rightSheet = RightPane != null ? RightPane.SelectedSheetName : null;
            string sheetLabel;
            if (!string.IsNullOrEmpty(leftSheet) && !string.IsNullOrEmpty(rightSheet)
                && !string.Equals(leftSheet, rightSheet, StringComparison.Ordinal))
            {
                sheetLabel = leftSheet + " ↔ " + rightSheet;
            }
            else
            {
                sheetLabel = leftSheet ?? rightSheet ?? string.Empty;
            }

            DiffList.SetRows(DiffListPanel.BuildRows(host.Pairs, host.SheetDiffs, sheetLabel));
        }

        // ---- シート内検索 (Ctrl+F) ----

        private void ShowSearchBar()
        {
            if (SearchBar == null || MainCompareRoot == null
                || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return;
            }

            SearchBar.Visibility = Visibility.Visible;
            if (SearchBox != null)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }

            UpdateSearchHits();
        }

        private void HideSearchBar()
        {
            if (SearchBar != null)
            {
                SearchBar.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            ShowSearchBar();
        }

        private void BtnSearchClose_Click(object sender, RoutedEventArgs e)
        {
            HideSearchBar();
        }

        private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _searchPos = -1;
            UpdateSearchHits();
        }

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                bool prev = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                MoveSearch(prev ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                HideSearchBar();
                e.Handled = true;
            }
        }

        private void BtnSearchNext_Click(object sender, RoutedEventArgs e)
        {
            MoveSearch(1);
        }

        private void BtnSearchPrev_Click(object sender, RoutedEventArgs e)
        {
            MoveSearch(-1);
        }

        /// <summary>
        /// 現在シートのストリーム全体（左右ブロックのセル・図形テキスト）を部分一致検索する。
        /// 表示中ペアだけでなく全ペアが対象。
        /// </summary>
        private void UpdateSearchHits()
        {
            _searchHits.Clear();
            string query = SearchBox != null ? (SearchBox.Text ?? string.Empty).Trim() : string.Empty;
            ContentPane host = LeftPane != null && LeftPane.ContentHostControl != null
                ? LeftPane.ContentHostControl
                : (RightPane != null ? RightPane.ContentHostControl : null);
            if (query.Length > 0 && host != null && host.Pairs != null)
            {
                for (int i = 0; i < host.Pairs.Count; i++)
                {
                    ContentStreamPair pair = host.Pairs[i];
                    if (pair == null)
                    {
                        continue;
                    }

                    if (BlockContains(pair.Left, query) || BlockContains(pair.Right, query))
                    {
                        _searchHits.Add(i);
                    }
                }
            }

            UpdateSearchCountText();
        }

        /// <summary>
        /// ブロック自身の内容に query が含まれるか。
        /// 展開後の表行・見出しも Table（表全体）を参照しているため、表全体を調べるのは
        /// 未展開の Table ブロックだけにする（行は自分の Cells だけで判定する）。
        /// </summary>
        private static bool BlockContains(ContentStreamBlock block, string query)
        {
            if (block == null)
            {
                return false;
            }

            if (block.Cells != null)
            {
                foreach (CellContent cell in block.Cells)
                {
                    if (cell != null && cell.Text != null
                        && cell.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            if (block.Shape != null && block.Shape.Text != null
                && block.Shape.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (block.Kind == ContentBlockKind.Table && block.Table != null && block.Table.Rows != null)
            {
                foreach (IList<CellContent> row in block.Table.Rows)
                {
                    if (row == null)
                    {
                        continue;
                    }

                    foreach (CellContent cell in row)
                    {
                        if (cell != null && cell.Text != null
                            && cell.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private void MoveSearch(int delta)
        {
            if (_searchHits.Count == 0)
            {
                UpdateSearchHits();
                if (_searchHits.Count == 0)
                {
                    UpdateSearchCountText();
                    return;
                }
            }

            if (_searchPos < 0)
            {
                _searchPos = delta >= 0 ? 0 : _searchHits.Count - 1;
            }
            else
            {
                _searchPos = (_searchPos + delta + _searchHits.Count) % _searchHits.Count;
            }

            JumpToPairIndex(_searchHits[_searchPos]);
            UpdateSearchCountText();
        }

        private void UpdateSearchCountText()
        {
            if (SearchCountText == null)
            {
                return;
            }

            string query = SearchBox != null ? (SearchBox.Text ?? string.Empty).Trim() : string.Empty;
            if (query.Length == 0)
            {
                SearchCountText.Text = string.Empty;
            }
            else if (_searchHits.Count == 0)
            {
                SearchCountText.Text = "見つかりません";
            }
            else if (_searchPos >= 0)
            {
                SearchCountText.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}/{1} 件",
                    _searchPos + 1,
                    _searchHits.Count);
            }
            else
            {
                SearchCountText.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} 件",
                    _searchHits.Count);
            }
        }

        // ---- 比較中断 ----

        private void BtnCancelCompare_Click(object sender, RoutedEventArgs e)
        {
            CancelCompare();
        }

        private void CancelCompare()
        {
            System.Threading.CancellationTokenSource cts = _compareCts;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        /// <summary>
        /// PageUp/PageDown および Ctrl+矢印でペインをスクロールし、イベント駆動同期を走らせる。
        /// </summary>
        private bool TryHandleKeyboardScroll(KeyEventArgs e)
        {
            if (MainCompareRoot == null || MainCompareRoot.Visibility != Visibility.Visible)
            {
                return false;
            }

            // 入力欄にフォーカス中は横取りしない
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused != null)
            {
                if (focused is System.Windows.Controls.TextBox
                    || focused is System.Windows.Controls.PasswordBox
                    || focused is System.Windows.Controls.ComboBox
                    || focused is System.Windows.Controls.Primitives.TextBoxBase)
                {
                    return false;
                }
            }

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            int wheelDelta = 0;
            bool horizontal = false;

            if (key == Key.PageDown)
            {
                // 約 15 行分下へ（ホイール 5 ノッチ × 3 行）
                wheelDelta = -120 * 5;
            }
            else if (key == Key.PageUp)
            {
                wheelDelta = 120 * 5;
            }
            else if (ctrl)
            {
                if (key == Key.Down)
                {
                    wheelDelta = -120 * 2;
                }
                else if (key == Key.Up)
                {
                    wheelDelta = 120 * 2;
                }
                else if (key == Key.Right)
                {
                    wheelDelta = -120 * 2;
                    horizontal = true;
                }
                else if (key == Key.Left)
                {
                    wheelDelta = 120 * 2;
                    horizontal = true;
                }
            }

            if (wheelDelta == 0)
            {
                return false;
            }

            WorkbookPane pane = ResolveKeyboardScrollPane();
            if (pane == null || !pane.IsOpen)
            {
                return false;
            }

            if (pane.TryScrollByWheelDelta(wheelDelta, horizontal))
            {
                e.Handled = true;
                return true;
            }

            return false;
        }

        /// <summary>
        /// キーボード操作対象ペイン（カーソル下 → 直近 DriveSide → 左 → 右）。
        /// </summary>
        private WorkbookPane ResolveKeyboardScrollPane()
        {
            try
            {
                NativeInput.POINT pt;
                if (NativeInput.GetCursorPos(out pt))
                {
                    WorkbookPane under = HitTestPane(new Point(pt.X, pt.Y));
                    if (under != null && under.IsOpen)
                    {
                        return under;
                    }
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                if (_scrollSync != null
                    && _scrollSync.CurrentState != null
                    && _scrollSync.CurrentState.DriveSide == SyncDriveSide.Right
                    && RightPane != null
                    && RightPane.IsOpen)
                {
                    return RightPane;
                }
            }
            catch
            {
                // ignore
            }

            if (LeftPane != null && LeftPane.IsOpen)
            {
                return LeftPane;
            }

            if (RightPane != null && RightPane.IsOpen)
            {
                return RightPane;
            }

            return null;
        }

        /// <summary>
        /// 内容ストリーム同期の再入防止。
        /// </summary>
        private bool _syncingContentScroll;

        /// <summary>MiniMap ドラッグ中。</summary>
        private bool _miniMapScrubbing;

        /// <summary>Rendering フック済み。</summary>
        private bool _miniMapFrameHooked;

        /// <summary>次フレームで本文へ反映する。</summary>
        private bool _miniMapApplyPending;

        /// <summary>MiniMap 目標スクロール比率。</summary>
        private double _miniMapTargetRatio;

        /// <summary>ドラッグ中の最寄り差分（確定時ハイライト用）。</summary>
        private DiffItem _miniMapTargetItem;

        /// <summary>
        /// 左右 ratio 同期の無視閾値（これ未満の差は再適用しない＝微小振動防止）。
        /// </summary>
        private const double ContentScrollRatioEpsilon = 0.0005;

        /// <summary>
        /// 本文のスクロール位置と可視比率を MiniMap 青帯へ渡す。
        /// </summary>
        private void PushMiniMapViewport()
        {
            if (MiniMap == null)
            {
                return;
            }

            double ratio = 0;
            double fraction = 1;
            if (LeftPane != null)
            {
                ratio = LeftPane.GetContentScrollRatio();
                fraction = LeftPane.GetContentVisibleFraction();
            }
            else if (RightPane != null)
            {
                ratio = RightPane.GetContentScrollRatio();
                fraction = RightPane.GetContentVisibleFraction();
            }

            MiniMap.SetContentViewport(ratio, fraction);
        }

        /// <summary>
        /// 左内容ストリームのスクロール → 右へ比率同期。
        /// </summary>
        private void OnLeftContentScrollRatioChanged(double ratio)
        {
            if (_syncingContentScroll)
            {
                return;
            }

            if (AppSettings.Current.Ui != null && !AppSettings.Current.Ui.SyncScroll)
            {
                PushMiniMapViewport();
                return;
            }

            if (RightPane != null
                && Math.Abs(RightPane.GetContentScrollRatio() - ratio) < ContentScrollRatioEpsilon)
            {
                // 相手は既に十分近い。MiniMap 青帯だけ追従。
                PushMiniMapViewport();
                return;
            }

            _syncingContentScroll = true;
            try
            {
                if (RightPane != null)
                {
                    RightPane.SetContentScrollRatio(ratio);
                }

                PushMiniMapViewport();
            }
            finally
            {
                _syncingContentScroll = false;
            }
        }

        /// <summary>
        /// 右内容ストリームのスクロール → 左へ比率同期。
        /// </summary>
        private void OnRightContentScrollRatioChanged(double ratio)
        {
            if (_syncingContentScroll)
            {
                return;
            }

            if (AppSettings.Current.Ui != null && !AppSettings.Current.Ui.SyncScroll)
            {
                PushMiniMapViewport();
                return;
            }

            if (LeftPane != null
                && Math.Abs(LeftPane.GetContentScrollRatio() - ratio) < ContentScrollRatioEpsilon)
            {
                PushMiniMapViewport();
                return;
            }

            _syncingContentScroll = true;
            try
            {
                if (LeftPane != null)
                {
                    LeftPane.SetContentScrollRatio(ratio);
                }

                PushMiniMapViewport();
            }
            finally
            {
                _syncingContentScroll = false;
            }
        }

        /// <summary>横スクロール同期の再入防止。</summary>
        private bool _syncingHorizontalScroll;

        /// <summary>
        /// 左の横スクロール → 右へ同じオフセットで同期。
        /// </summary>
        private void OnLeftHorizontalScrollChanged(double offset)
        {
            SyncHorizontalScroll(RightPane, offset);
        }

        /// <summary>
        /// 右の横スクロール → 左へ同じオフセットで同期。
        /// </summary>
        private void OnRightHorizontalScrollChanged(double offset)
        {
            SyncHorizontalScroll(LeftPane, offset);
        }

        private void SyncHorizontalScroll(DiffXL.VIEW.Controls.WorkbookPane pane, double offset)
        {
            if (_syncingHorizontalScroll || pane == null)
            {
                return;
            }

            if (AppSettings.Current.Ui != null && !AppSettings.Current.Ui.SyncScroll)
            {
                return;
            }

            if (pane.ContentHostControl == null)
            {
                return;
            }

            _syncingHorizontalScroll = true;
            try
            {
                pane.ContentHostControl.SetHorizontalScrollOffset(offset);
            }
            finally
            {
                _syncingHorizontalScroll = false;
            }
        }

        /// <summary>
        /// MiniMap ドラッグ開始。
        /// </summary>
        private void OnMiniMapScrubStarted()
        {
            _miniMapScrubbing = true;
        }

        /// <summary>
        /// MiniMap ドラッグ終了。最終位置をフル描画で確定する。
        /// </summary>
        private void OnMiniMapScrubEnded()
        {
            _miniMapScrubbing = false;
            _miniMapApplyPending = false;
            UnhookMiniMapScrubFrame();
            ApplyMiniMapTarget(
                ContentScrollApplyMode.ScrubEnd,
                applyHighlight: true,
                updateStatus: true);
            PushMiniMapViewport();
        }

        /// <summary>
        /// MiniMap クリック／ドラッグ。青帯は即時、本文はフレーム統合（ドラッグ中は Scrub）。
        /// マーカー指定かつ非スクラブなら ScrollToDiffItem で pair へジャンプ。
        /// </summary>
        private void OnMiniMapNavigate(double ratio, DiffItem item)
        {
            _miniMapTargetRatio = Math.Max(0, Math.Min(1, ratio));
            _miniMapTargetItem = item;

            if (_miniMapScrubbing)
            {
                // 青帯は軽量なので常に即時（リアルタイム感の主観）
                try
                {
                    if (MiniMap != null)
                    {
                        MiniMap.SetContentViewportRatio(_miniMapTargetRatio);
                    }
                }
                catch (Exception ex)
                {
                    Log.Exception(ex);
                }

                _miniMapApplyPending = true;
                HookMiniMapScrubFrame();
                return;
            }

            if (item != null && TryJumpToMiniMapDiffItem(item))
            {
                return;
            }

            // スクラブ外の比率クリック
            ApplyMiniMapTarget(
                ContentScrollApplyMode.Normal,
                applyHighlight: true,
                updateStatus: true);
        }

        /// <summary>
        /// MiniMap マーカーから DiffItem の pair へジャンプする。失敗時は false（比率適用へ）。
        /// </summary>
        private bool TryJumpToMiniMapDiffItem(DiffItem item)
        {
            if (item == null)
            {
                return false;
            }

            _syncingContentScroll = true;
            try
            {
                bool leftOk = LeftPane != null && LeftPane.ScrollContentToDiffItem(item);
                bool rightOk = RightPane != null && RightPane.ScrollContentToDiffItem(item);
                if (!leftOk && !rightOk)
                {
                    return false;
                }

                int idx = -1;
                if (LeftPane != null)
                {
                    idx = LeftPane.FindContentPairIndex(item);
                }

                if (idx < 0 && RightPane != null)
                {
                    idx = RightPane.FindContentPairIndex(item);
                }

                if (idx >= 0)
                {
                    if (LeftPane != null && LeftPane.ContentHostControl != null)
                    {
                        LeftPane.ContentHostControl.HighlightPairIndex(idx);
                    }

                    if (RightPane != null && RightPane.ContentHostControl != null)
                    {
                        RightPane.ContentHostControl.HighlightPairIndex(idx);
                    }
                }

                PushMiniMapViewport();
                if (StatusText != null)
                {
                    string hint = item.Summary ?? item.Kind.ToString();
                    StatusText.Text = "MiniMap → " + hint;
                }

                return true;
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
                if (StatusText != null)
                {
                    StatusText.Text = "MiniMap 例外: " + ex.Message;
                }

                return false;
            }
            finally
            {
                _syncingContentScroll = false;
            }
        }

        private void HookMiniMapScrubFrame()
        {
            if (_miniMapFrameHooked)
            {
                return;
            }

            CompositionTarget.Rendering += OnMiniMapScrubFrame;
            _miniMapFrameHooked = true;
        }

        private void UnhookMiniMapScrubFrame()
        {
            if (!_miniMapFrameHooked)
            {
                return;
            }

            CompositionTarget.Rendering -= OnMiniMapScrubFrame;
            _miniMapFrameHooked = false;
        }

        private void OnMiniMapScrubFrame(object sender, EventArgs e)
        {
            if (!_miniMapApplyPending)
            {
                if (!_miniMapScrubbing)
                {
                    UnhookMiniMapScrubFrame();
                }

                return;
            }

            if (!_miniMapScrubbing)
            {
                // Ended が先に処理済み
                _miniMapApplyPending = false;
                UnhookMiniMapScrubFrame();
                return;
            }

            _miniMapApplyPending = false;
            ApplyMiniMapTarget(
                ContentScrollApplyMode.Scrub,
                applyHighlight: false,
                updateStatus: false);
        }

        /// <summary>
        /// 目標 ratio を左右内容へ適用する。
        /// </summary>
        private void ApplyMiniMapTarget(
            ContentScrollApplyMode mode,
            bool applyHighlight,
            bool updateStatus)
        {
            double r = _miniMapTargetRatio;
            _syncingContentScroll = true;
            try
            {
                if (LeftPane != null)
                {
                    LeftPane.SetContentScrollRatio(r, mode);
                }

                if (RightPane != null)
                {
                    RightPane.SetContentScrollRatio(r, mode);
                }

                if (MiniMap != null)
                {
                    MiniMap.SetContentViewportRatio(r);
                }

                if (applyHighlight && _miniMapTargetItem != null)
                {
                    int idx = -1;
                    if (LeftPane != null)
                    {
                        idx = LeftPane.FindContentPairIndex(_miniMapTargetItem);
                    }

                    if (idx < 0 && RightPane != null)
                    {
                        idx = RightPane.FindContentPairIndex(_miniMapTargetItem);
                    }

                    if (idx >= 0)
                    {
                        if (LeftPane != null && LeftPane.ContentHostControl != null)
                        {
                            LeftPane.ContentHostControl.HighlightPairIndex(idx);
                        }

                        if (RightPane != null && RightPane.ContentHostControl != null)
                        {
                            RightPane.ContentHostControl.HighlightPairIndex(idx);
                        }
                    }
                }

                if (updateStatus && StatusText != null)
                {
                    int pct = (int)Math.Round(r * 100);
                    DiffItem item = _miniMapTargetItem;
                    string hint = item != null ? (item.Summary ?? item.Kind.ToString()) : string.Empty;
                    StatusText.Text = "MiniMap スクロール " + pct + "%"
                        + (string.IsNullOrEmpty(hint) ? string.Empty : " · " + hint);
                }
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
                if (StatusText != null)
                {
                    StatusText.Text = "MiniMap 例外: " + ex.Message;
                }
            }
            finally
            {
                _syncingContentScroll = false;
            }
        }

        /// <summary>
        /// ファイルを開いて比較する（Excel COM 不要。内容ビューへ表示）。
        /// </summary>
        private async Task OpenAndCompareAsync(string leftPath, string rightPath, bool resetOptions)
        {
            if (resetOptions)
            {
                _session.Options = new CompareOptions();
            }

            _session.LeftPath = leftPath;
            _session.RightPath = rightPath;

            ShowLoading("比較を準備しています...");
            try
            {
                ShowMainCompare();
                // パス設定のみ（Excel 埋め込みはしない）
                LeftPane.OpenFile(leftPath);
                RightPane.OpenFile(rightPath);
                if (!LeftPane.IsOpen || !RightPane.IsOpen)
                {
                    HideLoading();
                    return;
                }

                AttachScrollSync();
                await RunCompareOnlyAsync(showLoading: false);
            }
            finally
            {
                HideLoading();
            }
        }

        /// <summary>
        /// 設定の比較ルールとキー列を比較オプションへ反映する。
        /// </summary>
        private static void ApplyCompareSettings(CompareOptions options)
        {
            if (options == null)
            {
                return;
            }

            DiffSettings d = AppSettings.Current != null ? AppSettings.Current.Diff : null;
            if (d == null)
            {
                options.Rules = null;
                options.KeyColumns = null;
                return;
            }

            options.Rules = new CompareRules
            {
                IgnoreWhitespace = d.IgnoreWhitespace,
                IgnoreCase = d.IgnoreCase,
                NumericToleranceAbsolute = d.NumericToleranceAbsolute,
                NumericTolerancePercent = d.NumericTolerancePercent,
                EmptyEqualsZero = d.EmptyEqualsZero
            };
            options.KeyColumns = ParseKeyColumns(d.KeyColumnsText);
        }

        /// <summary>
        /// "1,2" 形式（1 始まり）を 0 始まり列 index 一覧へ。空・不正のみなら null。
        /// </summary>
        private static List<int> ParseKeyColumns(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var result = new List<int>();
            foreach (string part in text.Split(new[] { ',', ' ', '、' },
                StringSplitOptions.RemoveEmptyEntries))
            {
                int value;
                if (int.TryParse(part.Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out value)
                    && value >= 1 && value <= 1024)
                {
                    int index = value - 1;
                    if (!result.Contains(index))
                    {
                        result.Add(index);
                    }
                }
            }

            return result.Count > 0 ? result : null;
        }

        /// <summary>
        /// 比較エンジンのみ実行する。
        /// </summary>
        private async Task RunCompareOnlyAsync(bool showLoading = true)
        {
            if (_session.IsBusy || !_session.HasBothPaths)
            {
                return;
            }

            if (!File.Exists(_session.LeftPath) || !File.Exists(_session.RightPath))
            {
                MessageBox.Show("比較対象ファイルが見つかりません。", Common.AppDisplayName);
                return;
            }

            _session.IsBusy = true;
            if (_scrollSync != null)
            {
                _scrollSync.IsBusy = true;
            }

            if (showLoading)
            {
                ShowLoading("比較中...");
            }

            StatusText.Text = "比較中...";
            var progress = new Progress<string>(msg =>
            {
                LoadingDetail.Text = msg;
                StatusText.Text = msg;
            });

            DiffResult result = null;
            _compareCts = new System.Threading.CancellationTokenSource();
            try
            {
                string left = _session.LeftPath;
                string right = _session.RightPath;
                CompareOptions options = _session.Options;
                if (options != null)
                {
                    options.LazySheets = true;
                    var combo = PairSheetCombo != null
                        ? PairSheetCombo.SelectedItem as SheetPairComboItem
                        : null;
                    if (combo != null
                        && (!string.IsNullOrEmpty(combo.LeftSheet) || !string.IsNullOrEmpty(combo.RightSheet)))
                    {
                        options.FocusPair = new SheetPair
                        {
                            LeftSheet = combo.LeftSheet,
                            RightSheet = combo.RightSheet
                        };
                    }

                    options.CancellationToken = _compareCts.Token;
                    ApplyCompareSettings(options);
                }

                result = await Task.Run(() => new DiffEngine().Compare(left, right, options, progress));
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = _session.LastResult != null
                    ? "比較を中断しました（前回の結果を表示中）"
                    : "比較を中断しました";
                return;
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
                MessageBox.Show("比較に失敗しました: " + ex.Message, Common.AppDisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _session.IsBusy = false;
                if (_scrollSync != null)
                {
                    _scrollSync.IsBusy = false;
                }

                if (showLoading)
                {
                    HideLoading();
                }

                if (_compareCts != null)
                {
                    _compareCts.Dispose();
                    _compareCts = null;
                }
            }

            if (result == null)
            {
                return;
            }

            _session.LastResult = result;
            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                StatusText.Text = "比較エラー: " + result.ErrorMessage;
                StatusDiffText.Text = "差分 —";
                MessageBox.Show(result.ErrorMessage, Common.AppDisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (_highlightController != null)
            {
                _highlightController.Apply(result);
                // 強調が OFF なら ON に戻して見えるようにする（初回比較時）
                if (!_highlightController.IsVisible)
                {
                    BtnHighlightToggle.IsChecked = true;
                    _highlightController.SetVisible(true);
                    UpdateHighlightToggleCaption();
                }
            }

            RebuildPairSheetCombo(result);
            BindContentPanes(result);
            ApplyContentScrollMaps(result);
            RefreshMiniMapForCurrentSheet();
            // レイアウト確定後にもう一度
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (_highlightController != null)
                    {
                        _highlightController.Apply(result);
                    }

                    SyncPairComboSelectionFromPanes();
                    BindContentPanes(result);
                    ApplyContentScrollMaps(result);
                    RefreshMiniMapForCurrentSheet();
                }));
            UpdateDiffStatus(result);
            StatusText.Text = FormatCompareStatus(result);
        }

        /// <summary>
        /// 段階時間つきの比較完了ステータス。
        /// </summary>
        private string FormatCompareStatus(DiffResult result)
        {
            if (result == null)
            {
                return "比較完了";
            }

            CompareTimings t = result.Timings ?? new CompareTimings();
            string phases = string.Format(
                CultureInfo.InvariantCulture,
                "読込{0} 表{1} 画像{2} 配置{3}",
                t.ReadMs,
                t.TableMs,
                t.ImageMs,
                t.LayoutMs);
            string lazy = result.IsLazy ? " / このシートのみ" : string.Empty;
            return string.Format(
                CultureInfo.InvariantCulture,
                "比較完了 {0} ms ({1}){2} / 強調:{3} / 同期:{4}",
                t.TotalMs > 0 ? t.TotalMs : (int)result.Elapsed.TotalMilliseconds,
                phases,
                lazy,
                _highlightController != null && _highlightController.IsVisible ? "ON" : "OFF",
                _scrollSync != null && _scrollSync.Enabled ? "ON" : "OFF");
        }

        /// <summary>
        /// 遅延比較で未読のペアなら追加比較して再バインドする。
        /// </summary>
        private async System.Threading.Tasks.Task EnsureSheetPairComparedAsync(string leftSheet, string rightSheet)
        {
            if (_session == null || _session.LastResult == null || !_session.LastResult.IsLazy)
            {
                return;
            }

            if (string.IsNullOrEmpty(leftSheet) || string.IsNullOrEmpty(rightSheet))
            {
                return;
            }

            if (DiffEngine.IsPairCompared(_session.LastResult, leftSheet, rightSheet))
            {
                return;
            }

            if (_session.IsBusy || !_session.HasBothPaths)
            {
                return;
            }

            _session.IsBusy = true;
            ShowLoading("シートを比較しています...");
            StatusText.Text = "シート比較中: " + leftSheet + " ↔ " + rightSheet;
            var progress = new Progress<string>(msg =>
            {
                LoadingDetail.Text = msg;
                StatusText.Text = msg;
            });
            _compareCts = new System.Threading.CancellationTokenSource();
            try
            {
                DiffResult acc = _session.LastResult;
                string left = _session.LeftPath;
                string right = _session.RightPath;
                CompareOptions options = _session.Options;
                if (options != null)
                {
                    options.CancellationToken = _compareCts.Token;
                    ApplyCompareSettings(options);
                }

                var pair = new SheetPair { LeftSheet = leftSheet, RightSheet = rightSheet };
                await Task.Run(() => new DiffEngine().CompareSheetPair(
                    acc, left, right, pair, options, progress));
                BindContentPanes(acc);
                RefreshMiniMapForCurrentSheet();
                UpdateDiffStatus(acc);
                StatusText.Text = FormatCompareStatus(acc);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = _session.LastResult != null
                    ? "比較を中断しました（前回の結果を表示中）"
                    : "比較を中断しました";
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
                StatusText.Text = "シート比較失敗: " + ex.Message;
            }
            finally
            {
                _session.IsBusy = false;
                HideLoading();
                if (_compareCts != null)
                {
                    _compareCts.Dispose();
                    _compareCts = null;
                }
            }
        }

        /// <summary>
        /// 比較結果の LeftContent / RightContent を左右 ContentPane にバインドする。
        /// 既定はシート対応の先頭（または各ブックの先頭シート）。
        /// </summary>
        private void BindContentPanes(DiffResult result)
        {
            if (result == null)
            {
                return;
            }

            // 新旧シートで共有レイアウトが混ざらないようキャッシュを破棄
            ContentStreamBuilder.ClearLayoutCache();

            IList<int> keyColumns = _session != null && _session.Options != null
                ? _session.Options.KeyColumns
                : null;
            CompareRules rules = _session != null && _session.Options != null
                ? _session.Options.Rules
                : null;
            if (LeftPane != null)
            {
                LeftPane.KeyColumns = keyColumns;
                LeftPane.Rules = rules;
            }

            if (RightPane != null)
            {
                RightPane.KeyColumns = keyColumns;
                RightPane.Rules = rules;
            }

            // 展開済みレイアウト構築 → Attach → 同一 pair の片側 Text を 1 件に
            DiffResultLinker.AttachExpandedLayouts(result, keyColumns, rules);
            DiffResultLinker.MergeOneSidedTextsOnSamePair(result);

            string leftPreferred = null;
            string rightPreferred = null;
            IList<SheetPair> pairs = GetActiveSheetPairs(result);
            if (pairs != null && pairs.Count > 0 && pairs[0] != null)
            {
                leftPreferred = pairs[0].LeftSheet;
                rightPreferred = pairs[0].RightSheet;
            }

            // ツールバーコンボ選択があれば優先
            var comboItem = PairSheetCombo != null ? PairSheetCombo.SelectedItem as SheetPairComboItem : null;
            if (comboItem != null)
            {
                if (!string.IsNullOrEmpty(comboItem.LeftSheet))
                {
                    leftPreferred = comboItem.LeftSheet;
                }

                if (!string.IsNullOrEmpty(comboItem.RightSheet))
                {
                    rightPreferred = comboItem.RightSheet;
                }
            }

            if (LeftPane != null)
            {
                LeftPane.LoadWorkbookContent(
                    result.LeftContent,
                    result.Items,
                    isLeft: true,
                    leftPreferred,
                    result.RightContent,
                    rightPreferred);
            }

            if (RightPane != null)
            {
                RightPane.LoadWorkbookContent(
                    result.RightContent,
                    result.Items,
                    isLeft: false,
                    rightPreferred,
                    result.LeftContent,
                    leftPreferred);
            }

            // 現在のハイライトトグル状態を画像ペアに反映（再比較不要の前提を維持）
            bool hlOn = _highlightController == null || _highlightController.IsVisible;
            ApplyImageHighlightVisible(hlOn);

            // 「この側になし」行高を相手コンテンツ行に揃える（レイアウト確定後）
            ScheduleContentPairHeightSync();
        }

        /// <summary>
        /// 左右 ContentPane の同一ストリーム行の高さを max に揃える（次フレーム）。
        /// </summary>
        private void ScheduleContentPairHeightSync()
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    try
                    {
                        ContentPane left = LeftPane != null ? LeftPane.ContentHostControl : null;
                        ContentPane right = RightPane != null ? RightPane.ContentHostControl : null;
                        ContentPane.SyncPairHeights(left, right);
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("SyncPairHeights: " + ex.Message);
                    }
                }));
        }

        /// <summary>
        /// 比較結果の内容スクロールマップを ScrollSync に適用する。
        /// 優先: Alignments[].ScrollMap。なければ ScrollMaps。
        /// </summary>
        private void ApplyContentScrollMaps(DiffResult result)
        {
            if (_scrollSync == null)
            {
                return;
            }

            ContentScrollMapSet maps = null;
            if (result != null && result.Alignments != null && result.Alignments.Count > 0)
            {
                maps = ContentScrollMapSet.FromAlignments(result.Alignments);
            }

            if ((maps == null || maps.Count == 0) && result != null && result.ScrollMaps != null)
            {
                maps = result.ScrollMaps;
            }

            _scrollSync.SetContentMaps(maps != null && maps.Count > 0 ? maps : null);
            RefreshScrollSyncActiveSheets();
        }

        /// <summary>
        /// 表示中シートに合わせて内容マップを切り替える。
        /// MiniMap にもアクティブ Alignment を渡す。
        /// </summary>
        private void RefreshScrollSyncActiveSheets()
        {
            string leftSheet = LeftPane != null ? LeftPane.SelectedSheetName : null;
            string rightSheet = RightPane != null ? RightPane.SelectedSheetName : null;
            if (_scrollSync != null)
            {
                _scrollSync.SetActiveSheets(leftSheet, rightSheet);
            }

            ApplyMiniMapAlignmentForSheets(leftSheet, rightSheet);
        }

        /// <summary>
        /// 指定シートペアの Alignment / ActiveMap を MiniMap に渡す。
        /// </summary>
        private void ApplyMiniMapAlignmentForSheets(string leftSheet, string rightSheet)
        {
            if (MiniMap == null)
            {
                return;
            }

            SheetAlignment alignment = FindAlignmentForSheets(leftSheet, rightSheet);
            if (alignment != null)
            {
                MiniMap.SetAlignment(alignment);
                return;
            }

            // Alignment が無い場合は ActiveMap を直接渡す
            if (_scrollSync != null && _scrollSync.ActiveMap != null)
            {
                MiniMap.SetScrollMap(_scrollSync.ActiveMap);
            }
            else
            {
                MiniMap.SetScrollMap(null);
            }
        }

        /// <summary>
        /// 比較結果からシートペアに対応する Alignment を探す。
        /// </summary>
        private SheetAlignment FindAlignmentForSheets(string leftSheet, string rightSheet)
        {
            IList<SheetAlignment> alignments = _session != null && _session.LastResult != null
                ? _session.LastResult.Alignments
                : null;
            if (alignments == null || alignments.Count == 0)
            {
                return null;
            }

            foreach (SheetAlignment a in alignments)
            {
                if (a == null)
                {
                    continue;
                }

                bool leftOk = string.IsNullOrEmpty(leftSheet)
                    || string.Equals(a.LeftSheet, leftSheet, StringComparison.OrdinalIgnoreCase);
                bool rightOk = string.IsNullOrEmpty(rightSheet)
                    || string.Equals(a.RightSheet, rightSheet, StringComparison.OrdinalIgnoreCase);
                if (leftOk && rightOk)
                {
                    return a;
                }
            }

            if (!string.IsNullOrEmpty(leftSheet))
            {
                foreach (SheetAlignment a in alignments)
                {
                    if (a != null && string.Equals(a.LeftSheet, leftSheet, StringComparison.OrdinalIgnoreCase))
                    {
                        return a;
                    }
                }
            }

            if (!string.IsNullOrEmpty(rightSheet))
            {
                foreach (SheetAlignment a in alignments)
                {
                    if (a != null && string.Equals(a.RightSheet, rightSheet, StringComparison.OrdinalIgnoreCase))
                    {
                        return a;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 左ペインのシート変更。ツールバーと同じ SheetPairs で右も合わせる。
        /// </summary>
        private void OnLeftSheetChangedByUser(string leftSheet)
        {
            if (_syncingSheets || string.IsNullOrEmpty(leftSheet))
            {
                return;
            }

            string pairedRight = ResolvePairedSheet(leftSheet, fromLeft: true);
            string rightSheet = null;
            _syncingSheets = true;
            try
            {
                if (!string.IsNullOrEmpty(pairedRight) && RightPane != null && RightPane.IsOpen)
                {
                    RightPane.TrySelectSheet(pairedRight);
                }

                rightSheet = RightPane != null ? RightPane.SelectedSheetName : null;
                if (LeftPane != null)
                {
                    LeftPane.SetPartnerPreferredSheet(rightSheet);
                }

                if (RightPane != null)
                {
                    RightPane.SetPartnerPreferredSheet(leftSheet);
                }

                SyncPairComboSelectionFromPanes();
                RefreshScrollSyncActiveSheets();
                RefreshMiniMapForCurrentSheet();
                ScheduleContentPairHeightSync();

                if (!string.IsNullOrEmpty(rightSheet))
                {
                    StatusText.Text = "シート切替: " + leftSheet + " ↔ " + rightSheet;
                }
                else
                {
                    StatusText.Text = "シート切替: 左=" + leftSheet + "（片側）· MiniMap 更新";
                }

                Log.Info("シート同期 L: " + leftSheet + " (R=" + (rightSheet ?? "") + ")");
            }
            finally
            {
                _syncingSheets = false;
            }

            _ = EnsureSheetPairComparedAsync(leftSheet, rightSheet);
        }

        /// <summary>
        /// 右ペインのシート変更。ツールバーと同じ SheetPairs で左も合わせる。
        /// </summary>
        private void OnRightSheetChangedByUser(string rightSheet)
        {
            if (_syncingSheets || string.IsNullOrEmpty(rightSheet))
            {
                return;
            }

            string pairedLeft = ResolvePairedSheet(rightSheet, fromLeft: false);
            string leftSheet = null;
            _syncingSheets = true;
            try
            {
                if (!string.IsNullOrEmpty(pairedLeft) && LeftPane != null && LeftPane.IsOpen)
                {
                    LeftPane.TrySelectSheet(pairedLeft);
                }

                leftSheet = LeftPane != null ? LeftPane.SelectedSheetName : null;
                if (RightPane != null)
                {
                    RightPane.SetPartnerPreferredSheet(leftSheet);
                }

                if (LeftPane != null)
                {
                    LeftPane.SetPartnerPreferredSheet(rightSheet);
                }

                SyncPairComboSelectionFromPanes();
                RefreshScrollSyncActiveSheets();
                RefreshMiniMapForCurrentSheet();
                ScheduleContentPairHeightSync();

                if (!string.IsNullOrEmpty(leftSheet))
                {
                    StatusText.Text = "シート切替: " + leftSheet + " ↔ " + rightSheet;
                }
                else
                {
                    StatusText.Text = "シート切替: 右=" + rightSheet + "（片側）· MiniMap 更新";
                }

                Log.Info("シート同期 R: " + rightSheet + " (L=" + (leftSheet ?? "") + ")");
            }
            finally
            {
                _syncingSheets = false;
            }

            _ = EnsureSheetPairComparedAsync(leftSheet, rightSheet);
        }

        /// <summary>
        /// ツールバーの対応シートコンボ変更 → 左右まとめて切替 → MiniMap をそのシートのみ再構築。
        /// </summary>
        private void PairSheetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_suppressPairComboEvent || _syncingSheets)
            {
                return;
            }

            var item = PairSheetCombo.SelectedItem as SheetPairComboItem;
            if (item == null)
            {
                return;
            }

            _syncingSheets = true;
            try
            {
                if (!string.IsNullOrEmpty(item.LeftSheet) && LeftPane.IsOpen)
                {
                    LeftPane.TrySelectSheet(item.LeftSheet);
                }

                if (!string.IsNullOrEmpty(item.RightSheet) && RightPane.IsOpen)
                {
                    RightPane.TrySelectSheet(item.RightSheet);
                }

                // 片側ペア: 片方だけ選択
                if (LeftPane != null)
                {
                    LeftPane.SetPartnerPreferredSheet(item.RightSheet);
                }

                if (RightPane != null)
                {
                    RightPane.SetPartnerPreferredSheet(item.LeftSheet);
                }

                StatusText.Text = "シート切替: " + item.Display;
                Log.Info("シート同期 ツールバー: " + item.Display);
                RefreshScrollSyncActiveSheets();
                RefreshMiniMapForCurrentSheet();
                ScheduleContentPairHeightSync();
            }
            finally
            {
                _syncingSheets = false;
            }

            _ = EnsureSheetPairComparedAsync(item.LeftSheet, item.RightSheet);
        }

        /// <summary>
        /// MiniMap をフォーカス中シート（左優先、なければ右）の差分だけに差し替える。
        /// 左右が未対応の別シートでも、相手シートのマーカーは出さない。
        /// </summary>
        private void RefreshMiniMapForCurrentSheet()
        {
            RefreshDiffList();
            if (MiniMap == null)
            {
                return;
            }

            if (_highlightController != null && !_highlightController.IsVisible)
            {
                MiniMap.SetDiffs(Enumerable.Empty<DiffItem>());
                return;
            }

            DiffResult result = _session != null ? _session.LastResult : null;
            if (result == null || result.Items == null)
            {
                MiniMap.Clear();
                return;
            }

            string leftSheet = LeftPane != null ? LeftPane.SelectedSheetName : null;
            string rightSheet = RightPane != null ? RightPane.SelectedSheetName : null;
            // フォーカスシート = 左があれば左、なければ右（現在シートのみ）
            string focusSheet = !string.IsNullOrEmpty(leftSheet)
                ? leftSheet
                : (rightSheet ?? string.Empty);

            var filtered = new List<DiffItem>();
            if (!string.IsNullOrEmpty(focusSheet))
            {
                foreach (DiffItem item in result.Items)
                {
                    if (item != null && ItemBelongsToFocusSheet(item, focusSheet))
                    {
                        filtered.Add(item);
                    }
                }
            }

            MiniMap.SetCurrentSheet(focusSheet, filtered);
            PushMiniMapViewport();
            _lastMiniMapSheet = focusSheet ?? string.Empty;
            _lastMiniMapLeftRow = -1;
            _lastMiniMapRightRow = -1;
        }

        /// <summary>
        /// 差分がフォーカスシートに属するか（SheetLeft または SheetRight が一致）。
        /// </summary>
        private static bool ItemBelongsToFocusSheet(DiffItem item, string focusSheet)
        {
            if (item == null || string.IsNullOrEmpty(focusSheet))
            {
                return false;
            }

            if (string.Equals(item.SheetLeft, focusSheet, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(item.SheetRight, focusSheet, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 比較結果のシート対応からツールバーコンボを組み立てる（片側 Structure も含む）。
        /// </summary>
        private void RebuildPairSheetCombo(DiffResult result)
        {
            _suppressPairComboEvent = true;
            try
            {
                PairSheetCombo.Items.Clear();
                var seenLeft = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenRight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                IList<SheetPair> pairs = GetActiveSheetPairs(result);
                foreach (SheetPair pair in pairs)
                {
                    if (pair == null)
                    {
                        continue;
                    }

                    string left = pair.LeftSheet ?? string.Empty;
                    string right = pair.RightSheet ?? string.Empty;
                    if (string.IsNullOrEmpty(left) && string.IsNullOrEmpty(right))
                    {
                        continue;
                    }

                    PairSheetCombo.Items.Add(new SheetPairComboItem(left, right));
                    if (!string.IsNullOrEmpty(left))
                    {
                        seenLeft.Add(left);
                    }

                    if (!string.IsNullOrEmpty(right))
                    {
                        seenRight.Add(right);
                    }
                }

                // Structure（片側のみシート）をコンボへ
                if (result != null && result.Items != null)
                {
                    foreach (DiffItem item in result.Items)
                    {
                        if (item == null || item.Kind != DiffKind.Structure)
                        {
                            continue;
                        }

                        if (!string.IsNullOrEmpty(item.SheetLeft) && string.IsNullOrEmpty(item.SheetRight)
                            && !seenLeft.Contains(item.SheetLeft))
                        {
                            PairSheetCombo.Items.Add(new SheetPairComboItem(item.SheetLeft, string.Empty));
                            seenLeft.Add(item.SheetLeft);
                        }
                        else if (!string.IsNullOrEmpty(item.SheetRight) && string.IsNullOrEmpty(item.SheetLeft)
                            && !seenRight.Contains(item.SheetRight))
                        {
                            PairSheetCombo.Items.Add(new SheetPairComboItem(string.Empty, item.SheetRight));
                            seenRight.Add(item.SheetRight);
                        }
                    }
                }

                PairSheetCombo.IsEnabled = PairSheetCombo.Items.Count > 0;
                SyncPairComboSelectionFromPanes();
            }
            finally
            {
                _suppressPairComboEvent = false;
            }
        }

        /// <summary>
        /// 現在の左右選択に合わせてツールバーコンボの選択を合わせる。
        /// </summary>
        private void SyncPairComboSelectionFromPanes()
        {
            if (PairSheetCombo == null || PairSheetCombo.Items.Count == 0)
            {
                return;
            }

            string left = LeftPane.SelectedSheetName;
            string right = RightPane.SelectedSheetName;
            _suppressPairComboEvent = true;
            try
            {
                int found = -1;
                for (int i = 0; i < PairSheetCombo.Items.Count; i++)
                {
                    var item = PairSheetCombo.Items[i] as SheetPairComboItem;
                    if (item == null)
                    {
                        continue;
                    }

                    bool leftMatch = string.IsNullOrEmpty(left)
                        || string.Equals(item.LeftSheet, left, StringComparison.OrdinalIgnoreCase);
                    bool rightMatch = string.IsNullOrEmpty(right)
                        || string.Equals(item.RightSheet, right, StringComparison.OrdinalIgnoreCase);
                    if (leftMatch && rightMatch)
                    {
                        found = i;
                        break;
                    }
                }

                if (found < 0 && !string.IsNullOrEmpty(left))
                {
                    for (int i = 0; i < PairSheetCombo.Items.Count; i++)
                    {
                        var item = PairSheetCombo.Items[i] as SheetPairComboItem;
                        if (item != null && string.Equals(item.LeftSheet, left, StringComparison.OrdinalIgnoreCase))
                        {
                            found = i;
                            break;
                        }
                    }
                }

                if (found >= 0)
                {
                    PairSheetCombo.SelectedIndex = found;
                }
            }
            finally
            {
                _suppressPairComboEvent = false;
            }
        }

        /// <summary>
        /// シート対応一覧（比較結果 → 手動 → 同名自動）。
        /// </summary>
        private IList<SheetPair> GetActiveSheetPairs(DiffResult result)
        {
            if (result != null && result.SheetPairs != null && result.SheetPairs.Count > 0)
            {
                return result.SheetPairs;
            }

            if (_session.Options != null && _session.Options.ManualSheetPairs != null
                && _session.Options.ManualSheetPairs.Count > 0)
            {
                return _session.Options.ManualSheetPairs;
            }

            // 同名シートの交差（内容モデル）
            var pairs = new List<SheetPair>();
            IReadOnlyList<string> leftNames = LeftPane != null ? LeftPane.GetSheetNames() : null;
            IReadOnlyList<string> rightNames = RightPane != null ? RightPane.GetSheetNames() : null;

            if (leftNames != null && leftNames.Count > 0 && rightNames != null && rightNames.Count > 0)
            {
                var rightSet = new HashSet<string>(
                    rightNames,
                    StringComparer.OrdinalIgnoreCase);
                foreach (string name in leftNames)
                {
                    if (rightSet.Contains(name))
                    {
                        pairs.Add(new SheetPair { LeftSheet = name, RightSheet = name });
                    }
                }
            }

            return pairs;
        }

        /// <summary>
        /// 一方のシート名から対応するもう一方を解決する。
        /// </summary>
        private string ResolvePairedSheet(string sheetName, bool fromLeft)
        {
            if (string.IsNullOrEmpty(sheetName))
            {
                return null;
            }

            IList<SheetPair> pairs = GetActiveSheetPairs(_session.LastResult);
            foreach (SheetPair pair in pairs)
            {
                if (pair == null)
                {
                    continue;
                }

                if (fromLeft
                    && string.Equals(pair.LeftSheet, sheetName, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.RightSheet;
                }

                if (!fromLeft
                    && string.Equals(pair.RightSheet, sheetName, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.LeftSheet;
                }
            }

            // 同名が相手側にあれば使う
            WorkbookPane other = fromLeft ? RightPane : LeftPane;
            if (other != null)
            {
                foreach (string name in other.GetSheetNames())
                {
                    if (string.Equals(name, sheetName, StringComparison.OrdinalIgnoreCase))
                    {
                        return name;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// ツールバー用シート対応アイテム。
        /// </summary>
        private sealed class SheetPairComboItem
        {
            public SheetPairComboItem(string leftSheet, string rightSheet)
            {
                LeftSheet = leftSheet ?? string.Empty;
                RightSheet = rightSheet ?? string.Empty;
                if (string.IsNullOrEmpty(LeftSheet))
                {
                    Display = "（右）" + RightSheet;
                }
                else if (string.IsNullOrEmpty(RightSheet))
                {
                    Display = "（左）" + LeftSheet;
                }
                else if (string.Equals(LeftSheet, RightSheet, StringComparison.OrdinalIgnoreCase))
                {
                    Display = LeftSheet;
                }
                else
                {
                    Display = LeftSheet + " ↔ " + RightSheet;
                }
            }

            public string LeftSheet { get; private set; }

            public string RightSheet { get; private set; }

            public string Display { get; private set; }

            public override string ToString()
            {
                return Display;
            }
        }

        /// <summary>
        /// 差分ステータス文言を更新する。
        /// </summary>
        private void UpdateDiffStatus(DiffResult result)
        {
            int changed = 0;
            int leftOnly = 0;
            int rightOnly = 0;
            int image = 0;
            int structure = 0;
            if (result != null && result.Items != null)
            {
                foreach (DiffItem item in result.Items)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    if (item.Kind == DiffKind.Structure)
                    {
                        structure++;
                        continue;
                    }

                    if (item.Kind == DiffKind.Image)
                    {
                        image++;
                    }

                    switch (DiffChangeClassifier.ClassifyItem(item))
                    {
                        case DiffChangeKind.LeftOnly:
                            leftOnly++;
                            break;
                        case DiffChangeKind.RightOnly:
                            rightOnly++;
                            break;
                        default:
                            changed++;
                            break;
                    }
                }
            }

            int total = changed + leftOnly + rightOnly + structure;
            StatusDiffText.Text = string.Format(
                CultureInfo.InvariantCulture,
                "ブック全体: 合計 {0}　変更 {1}　左側のみ {2}　右側のみ {3}　画像 {4}　構造 {5}",
                total,
                changed,
                leftOnly,
                rightOnly,
                image,
                structure);
        }

        /// <summary>
        /// スクロール同期を左右内容ビューに接続する。
        /// </summary>
        private void AttachScrollSync()
        {
            if (_scrollSync == null)
            {
                return;
            }

            _scrollSync.ViewportChanged -= OnScrollViewportChanged;

            if (LeftPane.IsOpen && RightPane.IsOpen)
            {
                _scrollSync.Attach();
                _scrollSync.Enabled = AppSettings.Current.Ui == null || AppSettings.Current.Ui.SyncScroll;
                _scrollSync.ViewportChanged += OnScrollViewportChanged;
            }
            else
            {
                _scrollSync.Detach();
            }
        }

        /// <summary>
        /// 本文スクロール → MiniMap 同期。
        /// </summary>
        private void OnScrollViewportChanged(int leftRow, int rightRow)
        {
            try
            {
                UpdateMiniMapViewportFromScroll(leftRow, rightRow);
            }
            catch (Exception ex)
            {
                Log.Debug("OnScrollViewportChanged: " + ex.Message);
            }
        }

        private void OnPaneOpened()
        {
            AttachScrollSync();
        }

        private void OnPaneOpenFailed(string message)
        {
            HideLoading();
            StatusText.Text = message;
            MessageBox.Show(message, Common.AppDisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void ShowStartup()
        {
            Startup.Visibility = Visibility.Visible;
            Startup.Reset();
            MainCompareRoot.Visibility = Visibility.Collapsed;
            StatusText.Text = "ファイルを選択してください";
            StatusDiffText.Text = "差分 —";
        }

        private void ShowMainCompare()
        {
            Startup.Visibility = Visibility.Collapsed;
            MainCompareRoot.Visibility = Visibility.Visible;
        }

        private void CloseCompareWorkspace()
        {
            _suppressPairComboEvent = true;
            try
            {
                if (PairSheetCombo != null)
                {
                    PairSheetCombo.Items.Clear();
                    PairSheetCombo.IsEnabled = false;
                }
            }
            finally
            {
                _suppressPairComboEvent = false;
            }

            if (_scrollSync != null)
            {
                _scrollSync.Detach();
            }

            LeftPane.CloseFile();
            RightPane.CloseFile();
            if (_highlightController != null)
            {
                _highlightController.ClearResult();
            }

            MiniMap.Clear();
            _session.Reset();
        }

        private void ShowLoading(string detail)
        {
            LoadingDetail.Text = detail ?? string.Empty;
            LoadingMask.Visibility = Visibility.Visible;
        }

        private void HideLoading()
        {
            LoadingMask.Visibility = Visibility.Collapsed;
        }

        private void UpdateHighlightToggleCaption()
        {
            bool on = BtnHighlightToggle.IsChecked == true;
            // Content 全体を差し替えるとアイコンが消えるため、ラベル Text のみ更新する
            if (BtnHighlightToggleLabel != null)
            {
                BtnHighlightToggleLabel.Text = on ? "差分強調 ON" : "差分強調 OFF";
            }

            if (BtnHighlightToggleIcon != null)
            {
                BtnHighlightToggleIcon.Kind = on
                    ? MahApps.Metro.IconPacks.PackIconPhosphorIconsKind.HighlighterCircle
                    : MahApps.Metro.IconPacks.PackIconPhosphorIconsKind.EyeSlash;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            try
            {
                CloseCompareWorkspace();
                if (_scrollSync != null)
                {
                    _scrollSync.StateChanged -= OnScrollSyncStateChanged;
                    _scrollSync.Dispose();
                    _scrollSync = null;
                }
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
            }
        }
    }
}
