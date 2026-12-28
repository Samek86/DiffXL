using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiffXL.COMMON;
using DiffXL.LOGIC.Diff;
using DiffXL.VIEW;
using DiffXL.VIEW.Controls;

namespace DiffXL
{
    /// <summary>
    /// メインウィンドウの自動ライブテスト部分。
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// コマンドライン --auto-live-test によるライブ検証（比較・MiniMap・強調・設定）。
        /// </summary>
        private async System.Threading.Tasks.Task RunAutoLiveTestAsync()
        {
            var auto = App.AutoTest;
            int failures = 0;
            try
            {
                auto.WriteLine("BEGIN auto-live-test");
                string left = auto.LeftPath;
                string right = auto.RightPath;
                if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)
                    || !File.Exists(left) || !File.Exists(right))
                {
                    auto.WriteLine("FAIL missing sample paths");
                    failures++;
                }
                else
                {
                    auto.WriteLine("COMPARE start");
                    await OpenAndCompareAsync(left, right, resetOptions: true);
                    var result = _session.LastResult;
                    if (result == null || !string.IsNullOrEmpty(result.ErrorMessage))
                    {
                        auto.WriteLine("FAIL compare: " + (result != null ? result.ErrorMessage : "null result"));
                        failures++;
                    }
                    else
                    {
                        int text = result.Items.Count(i => i.Kind == DiffKind.Text);
                        int image = result.Items.Count(i => i.Kind == DiffKind.Image);
                        int imageOnlyL = result.Items.Count(i => i.Kind == DiffKind.ImageOnlyLeft);
                        int imageOnlyR = result.Items.Count(i => i.Kind == DiffKind.ImageOnlyRight);
                        int structure = result.Items.Count(i => i.Kind == DiffKind.Structure);
                        auto.WriteLine("COMPARE_OK count=" + result.Items.Count
                            + " text=" + text + " image=" + image
                            + " imageOnlyL=" + imageOnlyL + " imageOnlyR=" + imageOnlyR
                            + " structure=" + structure
                            + " elapsedMs=" + (int)result.Elapsed.TotalMilliseconds);
                        if (result.Items.Count == 0)
                        {
                            auto.WriteLine("FAIL empty compare result");
                            failures++;
                        }

                        // 大画像サンプル向け: 画像系差分が1件以上あることをログ（ハード失敗にはしない）
                        int imageRelated = image + imageOnlyL + imageOnlyR;
                        if (imageRelated > 0)
                        {
                            auto.WriteLine("IMAGE_DIFFS_OK related=" + imageRelated);
                        }
                    }

                    // 差分強調トグル（IsChecked 変更で Checked/Unchecked が走る）
                    bool before = _highlightController != null && _highlightController.IsVisible;
                    BtnHighlightToggle.IsChecked = false;
                    bool mid = _highlightController != null && _highlightController.IsVisible;
                    BtnHighlightToggle.IsChecked = true;
                    bool after = _highlightController != null && _highlightController.IsVisible;
                    auto.WriteLine("HIGHLIGHT before=" + before + " off=" + mid + " on=" + after);
                    if (mid)
                    {
                        auto.WriteLine("FAIL highlight did not turn off");
                        failures++;
                    }
                    else if (!after)
                    {
                        auto.WriteLine("FAIL highlight did not turn on");
                        failures++;
                    }
                    else
                    {
                        auto.WriteLine("HIGHLIGHT_OK");
                    }

                    bool contentScrollSample = IsContentScrollSamplePath(left) || IsContentScrollSamplePath(right);
                    bool contentDiffSample = IsContentDiffSamplePath(left) || IsContentDiffSamplePath(right);
                    auto.WriteLine("SAMPLE_MODE " + (contentDiffSample
                        ? "content_diff"
                        : (contentScrollSample ? "content_scroll" : "full_feature")));

                    // content_diff: 内容ストリーム + MiniMap 専用検証（スクリーンショット付き）
                    if (contentDiffSample)
                    {
                        failures += await VerifyContentDiffMiniMapLiveAsync(auto);
                        auto.WriteLine(failures == 0 ? "AUTO_LIVE_PASS" : "AUTO_LIVE_FAIL count=" + failures);
                        return;
                    }

                    // MiniMap ジャンプ: わざと別シートにいる状態から、差分アイテムのシートへ飛ぶ
                    DiffItem jumpItem = null;
                    if (_session.LastResult != null)
                    {
                        if (!contentScrollSample)
                        {
                            // 長い一覧のテキスト差分を優先（行番号が大きく変化が分かりやすい）
                            jumpItem = _session.LastResult.Items
                                .FirstOrDefault(i => i.Kind == DiffKind.Text
                                    && string.Equals(i.SheetLeft, "長い一覧", StringComparison.OrdinalIgnoreCase)
                                    && TextDiffService.ParseAnchorRow(i.AddressLeft ?? i.AddressRight) >= 10);
                        }

                        if (jumpItem == null)
                        {
                            jumpItem = _session.LastResult.Items
                                .FirstOrDefault(i => i.Kind == DiffKind.Text
                                    && TextDiffService.ParseAnchorRow(i.AddressLeft ?? i.AddressRight) >= 5);
                        }

                        if (jumpItem == null)
                        {
                            jumpItem = _session.LastResult.Items.FirstOrDefault(i => i.Kind == DiffKind.Text);
                        }
                    }

                    // わざと別シート（表紙）に寄せてから MiniMap にシート切替させる
                    try
                    {
                        LeftPane.TrySelectSheet("表紙");
                        RightPane.TrySelectSheet("表紙");
                        auto.WriteLine("SHEET 表紙 pre-activated (to verify MiniMap sheet switch)");
                    }
                    catch (Exception ex)
                    {
                        auto.WriteLine("SHEET_ACTIVATE_WARN " + ex.Message);
                    }

                    int targetLeftRow = jumpItem != null
                        ? Math.Max(1, TextDiffService.ParseAnchorRow(jumpItem.AddressLeft))
                        : 5;
                    if (targetLeftRow < 2)
                    {
                        targetLeftRow = Math.Max(1, TextDiffService.ParseAnchorRow(
                            jumpItem != null ? (jumpItem.AddressLeft ?? jumpItem.AddressRight) : null));
                        if (targetLeftRow < 2)
                        {
                            targetLeftRow = 5;
                        }
                    }

                    int targetRightRow = jumpItem != null
                        ? TextDiffService.ParseAnchorRow(jumpItem.AddressRight)
                        : 0;
                    if (targetRightRow <= 0 && _scrollSync != null)
                    {
                        targetRightRow = _scrollSync.MapLeftToRight(targetLeftRow);
                    }

                    if (targetRightRow <= 0)
                    {
                        targetRightRow = targetLeftRow;
                    }

                    string expectSheet = jumpItem != null
                        ? (jumpItem.SheetLeft ?? jumpItem.SheetRight ?? string.Empty)
                        : (contentScrollSample ? "SC_画像ギャップ" : "長い一覧");

                    OnMiniMapNavigate(0.55, jumpItem);

                    // MiniMap 経由の Goto 結果を確認（再 Goto はせず、状態を読む）
                    int lsr = 0, rsr = 0, sc;
                    bool lOk = LeftPane.IsOpen
                        && LeftPane.TryGetScroll(out lsr, out sc);
                    bool rOk = RightPane.IsOpen
                        && RightPane.TryGetScroll(out rsr, out sc);

                    // シートが切り替わっているか（Combo 表示）
                    string leftSheetUi = LeftPane.SelectedSheetName ?? string.Empty;
                    string rightSheetUi = RightPane.SelectedSheetName ?? string.Empty;

                    int mapExpectR = _scrollSync != null ? _scrollSync.MapLeftToRight(lsr) : lsr;
                    auto.WriteLine("MINIMAP targetSheet=" + expectSheet
                        + " targetL=" + targetLeftRow + " targetR=" + targetRightRow
                        + " Lsheet=" + leftSheetUi + " Rsheet=" + rightSheetUi
                        + " Lsr=" + lsr + " Rsr=" + rsr
                        + " mapR=" + mapExpectR
                        + " status=" + StatusText.Text);

                    bool sheetOk = string.IsNullOrEmpty(expectSheet)
                        || (string.Equals(leftSheetUi, expectSheet, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(rightSheetUi, expectSheet, StringComparison.OrdinalIgnoreCase));
                    bool rowOk;
                    if (contentScrollSample)
                    {
                        // content_scroll: 左右が Map 整合（±2）＋左がターゲット付近
                        bool mapAligned = lOk && rOk
                            && Math.Abs(mapExpectR - rsr) <= 2;
                        bool nearTarget = Math.Abs(lsr - targetLeftRow) <= 3
                            && Math.Abs(rsr - targetRightRow) <= 3;
                        rowOk = mapAligned && nearTarget;
                        if (mapAligned)
                        {
                            auto.WriteLine("MINIMAP_MAP_ALIGN ok |MapL2R(Lsr)-Rsr|="
                                + Math.Abs(mapExpectR - rsr));
                        }
                        else
                        {
                            auto.WriteLine("MINIMAP_MAP_ALIGN fail |MapL2R(Lsr)-Rsr|="
                                + Math.Abs(mapExpectR - rsr)
                                + " (expect<=2)");
                        }
                    }
                    else
                    {
                        // full_feature 回帰: 従来 ±3 行
                        rowOk = lOk && rOk
                            && Math.Abs(lsr - targetLeftRow) <= 3
                            && Math.Abs(rsr - targetLeftRow) <= 3;
                    }

                    if (!sheetOk)
                    {
                        auto.WriteLine("FAIL minimap sheet switch expect=" + expectSheet
                            + " got L=" + leftSheetUi + " R=" + rightSheetUi);
                        failures++;
                    }
                    else if (!rowOk)
                    {
                        auto.WriteLine("FAIL minimap/goto accuracy");
                        failures++;
                    }
                    else
                    {
                        auto.WriteLine("MINIMAP_OK");
                    }

                    // 追加: 複数シートの差分マーカーを順にジャンプ（対話クリック相当）
                    if (_session.LastResult != null)
                    {
                        string[] probeSheets = contentScrollSample
                            ? new[] { "SC_画像ギャップ", "SC_テキスト挿入", "SC_大画像span", "SC_同順異内容", "表紙" }
                            : new[] { "売上サマリ", "製品カタログ", "長い一覧", "表紙" };
                        string parkSheet = contentScrollSample ? "表紙" : "レイアウト確認";
                        int multiOk = 0;
                        int multiTry = 0;
                        foreach (string sheetName in probeSheets)
                        {
                            DiffItem it = _session.LastResult.Items.FirstOrDefault(i =>
                                i.Kind == DiffKind.Text
                                && string.Equals(i.SheetLeft, sheetName, StringComparison.OrdinalIgnoreCase)
                                && TextDiffService.ParseAnchorRow(i.AddressLeft ?? i.AddressRight) > 0);
                            if (it == null)
                            {
                                continue;
                            }

                            multiTry++;
                            // 毎回別シートから飛ぶ
                            LeftPane.TrySelectSheet(parkSheet);
                            RightPane.TrySelectSheet(parkSheet);
                            OnMiniMapNavigate(0.4, it);
                            int expectL = TextDiffService.ParseAnchorRow(it.AddressLeft);
                            if (expectL <= 0)
                            {
                                expectL = TextDiffService.ParseAnchorRow(it.AddressRight);
                            }

                            int expectR = TextDiffService.ParseAnchorRow(it.AddressRight);
                            if (expectR <= 0 && _scrollSync != null)
                            {
                                expectR = _scrollSync.MapLeftToRight(expectL);
                            }

                            if (expectR <= 0)
                            {
                                expectR = expectL;
                            }

                            int gl = 0, gr = 0, gc;
                            LeftPane.TryGetScroll(out gl, out gc);
                            RightPane.TryGetScroll(out gr, out gc);
                            string ls = LeftPane.SelectedSheetName ?? string.Empty;
                            string rs = RightPane.SelectedSheetName ?? string.Empty;
                            bool okSheet = string.Equals(ls, sheetName, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(rs, sheetName, StringComparison.OrdinalIgnoreCase);
                            bool okRow;
                            if (contentScrollSample)
                            {
                                int mapped = _scrollSync != null ? _scrollSync.MapLeftToRight(gl) : gl;
                                okRow = Math.Abs(gl - expectL) <= 3
                                    && Math.Abs(gr - expectR) <= 3
                                    && Math.Abs(mapped - gr) <= 2;
                            }
                            else
                            {
                                okRow = Math.Abs(gl - expectL) <= 3 && Math.Abs(gr - expectL) <= 3;
                            }

                            auto.WriteLine("MINIMAP_MULTI sheet=" + sheetName
                                + " expectL=" + expectL + " expectR=" + expectR
                                + " Lsheet=" + ls + " Rsheet=" + rs + " Lsr=" + gl + " Rsr=" + gr
                                + " ok=" + (okSheet && okRow));
                            if (okSheet && okRow)
                            {
                                multiOk++;
                            }
                        }

                        auto.WriteLine("MINIMAP_MULTI_SUMMARY ok=" + multiOk + "/" + multiTry);
                        if (multiTry > 0 && multiOk < multiTry)
                        {
                            auto.WriteLine("FAIL minimap multi-sheet coverage");
                            failures++;
                        }
                        else if (multiTry > 0)
                        {
                            auto.WriteLine("MINIMAP_MULTI_OK");
                        }
                    }

                    // シート同期: 左だけターゲットシートに変えると右も追従するか
                    string syncTarget = contentScrollSample ? "SC_画像ギャップ" : "長い一覧";
                    try
                    {
                        LeftPane.TrySelectSheet("表紙");
                        RightPane.TrySelectSheet("表紙");
                        // ユーザー操作相当: SheetChangedByUser を経由
                        OnLeftSheetChangedByUser(syncTarget);
                        // Combo も合わせる（TrySelectSheet はイベントを飛ばないので明示）
                        LeftPane.TrySelectSheet(syncTarget);
                        string ls = LeftPane.SelectedSheetName ?? string.Empty;
                        string rs = RightPane.SelectedSheetName ?? string.Empty;
                        auto.WriteLine("SHEET_SYNC after L→" + syncTarget + " Lsheet=" + ls + " Rsheet=" + rs);
                        if (!string.Equals(ls, syncTarget, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(rs, syncTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            auto.WriteLine("FAIL sheet sync L→R");
                            failures++;
                        }
                        else
                        {
                            auto.WriteLine("SHEET_SYNC_OK");
                        }

                        // ツールバーコンボが埋まること
                        int pairCount = PairSheetCombo != null ? PairSheetCombo.Items.Count : 0;
                        auto.WriteLine("PAIR_COMBO count=" + pairCount);
                        if (pairCount < 1)
                        {
                            auto.WriteLine("FAIL pair sheet combo empty");
                            failures++;
                        }
                    }
                    catch (Exception exSheet)
                    {
                        auto.WriteLine("FAIL sheet sync " + exSheet.Message);
                        failures++;
                    }

                    // 再比較（実ボタン経路）
                    try
                    {
                        await RunCompareOnlyAsync();
                        int afterCount = _session.LastResult != null ? _session.LastResult.Items.Count : 0;
                        auto.WriteLine("RECOMPARE_OK count=" + afterCount);
                        if (afterCount == 0)
                        {
                            auto.WriteLine("FAIL recompare empty");
                            failures++;
                        }
                    }
                    catch (Exception exRe)
                    {
                        auto.WriteLine("FAIL recompare " + exRe.Message);
                        failures++;
                    }

                    // 設定: 実際の SettingsWindow + ShowDialog 経路（BtnSettings と同型）
                    string prevColor = AppSettings.Current.Diff != null
                        ? AppSettings.Current.Diff.HighlightColor
                        : "#FFFF00";
                    double prevOpacity = AppSettings.Current.Diff != null
                        ? AppSettings.Current.Diff.HighlightOpacity
                        : 0.5;
                    try
                    {
                        var settingsWin = new SettingsWindow { Owner = this };
                        auto.WriteLine("SETTINGS_OPEN_OK constructed SettingsWindow");
                        Log.Info("SETTINGS_OPEN_OK SettingsWindow constructed for ShowDialog");

                        // ContentRendered 後に UI 値を変え、保存ボタンと同じ経路で閉じる
                        settingsWin.ContentRendered += (s, ev) =>
                        {
                            try
                            {
                                settingsWin.SetHighlightUi("#FFCC00", 0.6);
                                bool saved = settingsWin.TrySaveAndClose();
                                auto.WriteLine("SETTINGS_DIALOG_SAVE saved=" + saved);
                            }
                            catch (Exception exSave)
                            {
                                auto.WriteLine("SETTINGS_DIALOG_SAVE_ERR " + exSave.Message);
                                Log.Exception(exSave);
                                try { settingsWin.Close(); } catch { /* ignore */ }
                            }
                        };

                        bool? dlgResult = settingsWin.ShowDialog();
                        auto.WriteLine("SETTINGS_DIALOG result=" + dlgResult
                            + " SavedProp=" + settingsWin.Saved);

                        // BtnSettings_Click 後処理と同じ反映
                        if (dlgResult == true || settingsWin.Saved)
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

                        AppSettings.Load();
                        bool setOk = AppSettings.Current.Diff != null
                            && AppSettings.Current.Diff.HighlightColor != null
                            && AppSettings.Current.Diff.HighlightColor.IndexOf("FFCC00", StringComparison.OrdinalIgnoreCase) >= 0
                            && (dlgResult == true || settingsWin.Saved);
                        auto.WriteLine("SETTINGS_SAVE_OK=" + setOk
                            + " color=" + (AppSettings.Current.Diff != null ? AppSettings.Current.Diff.HighlightColor : "null")
                            + " via=SettingsWindow.ShowDialog");
                        if (!setOk)
                        {
                            auto.WriteLine("FAIL settings dialog open/save");
                            failures++;
                        }
                        else
                        {
                            auto.WriteLine("SETTINGS_OPEN_OK");
                        }
                    }
                    catch (Exception exSettings)
                    {
                        auto.WriteLine("FAIL SETTINGS_OPEN " + exSettings.Message);
                        Log.Exception(exSettings);
                        failures++;
                    }

                    // 復元（API ではなく再度ダイアログ保存と同じ Save 経路）
                    try
                    {
                        var restoreWin = new SettingsWindow { Owner = this };
                        restoreWin.ContentRendered += (s, ev) =>
                        {
                            restoreWin.SetHighlightUi(prevColor ?? "#FFFF00", prevOpacity > 0 ? prevOpacity : 0.5);
                            restoreWin.TrySaveAndClose();
                        };
                        restoreWin.ShowDialog();
                        auto.WriteLine("SETTINGS_RESTORED color=" + (AppSettings.Current.Diff != null ? AppSettings.Current.Diff.HighlightColor : "?"));
                    }
                    catch (Exception exRestore)
                    {
                        auto.WriteLine("SETTINGS_RESTORE_WARN " + exRestore.Message);
                        AppSettings.Current.Diff.HighlightColor = prevColor ?? "#FFFF00";
                        AppSettings.Current.Diff.HighlightOpacity = 0.5;
                        AppSettings.Save();
                    }

                    // リサイズ
                    double h0 = LeftPane.ActualHeight;
                    Width = Math.Max(Width + 80, 1200);
                    Height = Math.Max(Height + 80, 800);
                    await System.Threading.Tasks.Task.Delay(400);
                    LeftPane.UpdateLayout();
                    auto.WriteLine("RESIZE leftH0=" + h0 + " leftH1=" + LeftPane.ActualHeight
                        + " hostAttachedL=" + (LeftPane.IsOpen));

                    // ---- 内容ベース縦スクロール同期の検証 ----
                    try
                    {
                        failures += await VerifyContentScrollSyncAsync(auto);
                    }
                    catch (Exception exScroll)
                    {
                        auto.WriteLine("FAIL content-scroll " + exScroll.Message);
                        Log.Exception(exScroll);
                        failures++;
                    }
                }

                auto.WriteLine("FAILURES=" + failures);
                auto.WriteLine(failures == 0 ? "AUTO_LIVE_PASS" : "AUTO_LIVE_FAIL");
            }
            catch (Exception ex)
            {
                Log.Exception(ex);
                auto.WriteLine("EXCEPTION " + ex);
                failures = 99;
                auto.WriteLine("AUTO_LIVE_FAIL");
            }
            finally
            {
                if (auto.QuitWhenDone)
                {
                    try
                    {
                        CloseCompareWorkspace();
                    }
                    catch
                    {
                        // ignore
                    }

                    Application.Current.Shutdown(failures == 0 ? 0 : 1);
                }
            }
        }

        /// <summary>
        /// content_scroll 専用サンプルかどうか（パス名で判定）。
        /// </summary>
        private static bool IsContentScrollSamplePath(string path)
        {
            return !string.IsNullOrEmpty(path)
                && path.IndexOf("content_scroll", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// content_diff 専用サンプルかどうか（パス名で判定）。
        /// </summary>
        private static bool IsContentDiffSamplePath(string path)
        {
            return !string.IsNullOrEmpty(path)
                && path.IndexOf("content_diff", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// エビデンス用スクリーンショットを保存する。
        /// </summary>
        private void CaptureEvidenceShot(string evidenceDir, string fileName)
        {
            try
            {
                if (string.IsNullOrEmpty(evidenceDir))
                {
                    return;
                }

                Directory.CreateDirectory(evidenceDir);
                UpdateLayout();
                Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
                double w = Math.Max(1, ActualWidth);
                double h = Math.Max(1, ActualHeight);
                var rtb = new RenderTargetBitmap(
                    (int)Math.Ceiling(w),
                    (int)Math.Ceiling(h),
                    96,
                    96,
                    PixelFormats.Pbgra32);
                rtb.Render(this);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                string path = Path.Combine(evidenceDir, fileName);
                using (var fs = File.Create(path))
                {
                    encoder.Save(fs);
                }

                Log.Info("screenshot saved " + path);
            }
            catch (Exception ex)
            {
                Log.Debug("screenshot fail: " + ex.Message);
            }
        }

        /// <summary>
        /// content_diff 向け: 統一ストリーム・左右スクロール同期・MiniMap ジャンプをライブ検証する。
        /// </summary>
        private async System.Threading.Tasks.Task<int> VerifyContentDiffMiniMapLiveAsync(AutoLiveTestOptions auto)
        {
            int failures = 0;
            string evidenceDir = null;
            if (!string.IsNullOrEmpty(auto.ReportPath))
            {
                evidenceDir = Path.Combine(
                    Path.GetDirectoryName(auto.ReportPath) ?? ".",
                    "screenshots");
                Directory.CreateDirectory(evidenceDir);
            }

            auto.WriteLine("CONTENT_DIFF_VERIFY begin");
            // レイアウトを十分に取る（ScrollableHeight=0 を避ける）
            try
            {
                WindowState = WindowState.Maximized;
                Width = Math.Max(Width, 1400);
                Height = Math.Max(Height, 900);
            }
            catch
            {
                // ignore
            }

            await System.Threading.Tasks.Task.Delay(300);
            UpdateLayout();
            CaptureEvidenceShot(evidenceDir, "01_after_compare.png");

            DiffResult result = _session != null ? _session.LastResult : null;
            if (result == null || result.Items == null || result.Items.Count == 0)
            {
                auto.WriteLine("FAIL no result items");
                return 1;
            }

            // 1) シート切替: 差分のあるシートへ
            // 画像が多いシートを優先（ストリームが長くスクロール可能）
            string[] probeSheets = { "S_Img8v9", "S_ImgPartial", "S_TableDel", "S_Bg", "S_TableCell", "S_Common" };
            string workSheet = null;
            DiffItem workItem = null;
            foreach (string sn in probeSheets)
            {
                DiffItem it = result.Items.FirstOrDefault(i =>
                    i != null
                    && (string.Equals(i.SheetLeft, sn, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(i.SheetRight, sn, StringComparison.OrdinalIgnoreCase)));
                if (it != null)
                {
                    workSheet = sn;
                    workItem = it;
                    break;
                }
            }

            if (workSheet == null)
            {
                workItem = result.Items.FirstOrDefault(i => i != null && i.Kind != DiffKind.Structure);
                workSheet = workItem != null
                    ? (workItem.SheetLeft ?? workItem.SheetRight)
                    : null;
            }

            if (string.IsNullOrEmpty(workSheet))
            {
                auto.WriteLine("FAIL no probe sheet");
                return 1;
            }

            LeftPane.TrySelectSheet(workSheet);
            RightPane.TrySelectSheet(workSheet);
            RefreshMiniMapForCurrentSheet();
            await System.Threading.Tasks.Task.Delay(400);
            Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
            await System.Threading.Tasks.Task.Delay(200);

            string ls = LeftPane.SelectedSheetName ?? string.Empty;
            string rs = RightPane.SelectedSheetName ?? string.Empty;
            auto.WriteLine("SHEET work=" + workSheet + " L=" + ls + " R=" + rs);
            if (!string.Equals(ls, workSheet, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(rs, workSheet, StringComparison.OrdinalIgnoreCase))
            {
                auto.WriteLine("FAIL sheet select");
                failures++;
            }

            CaptureEvidenceShot(evidenceDir, "02_sheet_" + workSheet + ".png");

            // 2) 内容ストリームが左右に載っているか
            int leftPairs = LeftPane != null && LeftPane.ContentHostControl != null
                ? LeftPane.ContentHostControl.PairCount
                : 0;
            int rightPairs = RightPane != null && RightPane.ContentHostControl != null
                ? RightPane.ContentHostControl.PairCount
                : 0;
            auto.WriteLine("STREAM pairs L=" + leftPairs + " R=" + rightPairs);
            if (leftPairs <= 0 || rightPairs <= 0)
            {
                auto.WriteLine("FAIL empty content stream");
                failures++;
            }

            // 3) 左右スクロール同期（スクロール可能な場合）と選択 index 同期
            int maxPairs = Math.Max(leftPairs, rightPairs);
            int midIndex = Math.Max(0, maxPairs / 2);
            int lastIndex = Math.Max(0, maxPairs - 1);
            bool leftScrollable = LeftPane != null
                && LeftPane.ContentHostControl != null
                && LeftPane.ContentHostControl.PairCount > 3;
            auto.WriteLine("SCROLL_CAPABLE pairs=" + maxPairs + " mid=" + midIndex);

            // index ジャンプで左右が同じ SelectedPairIndex になること
            bool idxJumpL = LeftPane != null && LeftPane.ScrollContentToPairIndex(lastIndex);
            bool idxJumpR = RightPane != null && RightPane.ScrollContentToPairIndex(lastIndex);
            await System.Threading.Tasks.Task.Delay(250);
            int selL = LeftPane != null && LeftPane.ContentHostControl != null
                ? LeftPane.ContentHostControl.SelectedPairIndex
                : -1;
            int selR = RightPane != null && RightPane.ContentHostControl != null
                ? RightPane.ContentHostControl.SelectedPairIndex
                : -1;
            auto.WriteLine("PAIR_SELECT last=" + lastIndex
                + " selL=" + selL + " selR=" + selR
                + " jumpL=" + idxJumpL + " jumpR=" + idxJumpR);
            if (selL != lastIndex || selR != lastIndex)
            {
                auto.WriteLine("FAIL pair index select");
                failures++;
            }
            else
            {
                auto.WriteLine("PAIR_SELECT_OK");
            }

            // 比率同期（スクロール可能なとき）
            _syncingContentScroll = false;
            if (LeftPane != null)
            {
                LeftPane.SetContentScrollRatio(0.0);
            }

            if (RightPane != null)
            {
                RightPane.SetContentScrollRatio(0.0);
            }

            await System.Threading.Tasks.Task.Delay(100);
            if (LeftPane != null)
            {
                LeftPane.SetContentScrollRatio(0.75);
                OnLeftContentScrollRatioChanged(0.75);
            }

            await System.Threading.Tasks.Task.Delay(200);
            double lr = LeftPane != null ? LeftPane.GetContentScrollRatio() : -1;
            double rr = RightPane != null ? RightPane.GetContentScrollRatio() : -1;
            auto.WriteLine("SCROLL_SYNC L=" + lr.ToString("0.###", CultureInfo.InvariantCulture)
                + " R=" + rr.ToString("0.###", CultureInfo.InvariantCulture)
                + " scrollable=" + leftScrollable);
            if (leftScrollable)
            {
                if (Math.Abs(lr - rr) > 0.1)
                {
                    auto.WriteLine("FAIL scroll sync |L-R|="
                        + Math.Abs(lr - rr).ToString("0.###", CultureInfo.InvariantCulture));
                    failures++;
                }
                else if (lr < 0.3)
                {
                    auto.WriteLine("FAIL scroll did not move L=" + lr.ToString("0.###", CultureInfo.InvariantCulture));
                    failures++;
                }
                else
                {
                    auto.WriteLine("SCROLL_SYNC_OK");
                }
            }
            else
            {
                // 短いシートは index 同期で代替済み
                auto.WriteLine("SCROLL_SYNC_SKIP short stream (pair select covers sync)");
            }

            CaptureEvidenceShot(evidenceDir, "03_scroll_sync.png");

            // 4) MiniMap: 現在シート差分が 1 件以上あること
            var sheetItems = result.Items
                .Where(i => i != null && ItemBelongsToFocusSheet(i, workSheet))
                .ToList();
            auto.WriteLine("MINIMAP_ITEMS sheet=" + workSheet + " count=" + sheetItems.Count);
            if (sheetItems.Count == 0)
            {
                // Structure のみのシートを避けて別シートを探す
                foreach (string sn in probeSheets)
                {
                    var alt = result.Items.Where(i => i != null && ItemBelongsToFocusSheet(i, sn)).ToList();
                    if (alt.Count > 0)
                    {
                        workSheet = sn;
                        sheetItems = alt;
                        LeftPane.TrySelectSheet(workSheet);
                        RightPane.TrySelectSheet(workSheet);
                        RefreshMiniMapForCurrentSheet();
                        await System.Threading.Tasks.Task.Delay(300);
                        auto.WriteLine("MINIMAP_ITEMS fallback sheet=" + workSheet + " count=" + sheetItems.Count);
                        break;
                    }
                }
            }

            if (sheetItems.Count == 0)
            {
                auto.WriteLine("FAIL minimap no items for sheet");
                failures++;
            }

            // 5) MiniMap ジャンプ: 各差分へ飛んで左右のストリーム比率が揃うこと
            int jumpOk = 0;
            int jumpTry = 0;
            int shot = 0;
            foreach (DiffItem it in sheetItems.Take(6))
            {
                jumpTry++;
                // 一度端へ
                if (LeftPane != null)
                {
                    LeftPane.SetContentScrollRatio(0.0);
                }

                if (RightPane != null)
                {
                    RightPane.SetContentScrollRatio(0.0);
                }

                await System.Threading.Tasks.Task.Delay(100);

                OnMiniMapNavigate(0.5, it);
                // BeginInvoke Loaded 待ち
                await System.Threading.Tasks.Task.Delay(500);
                Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
                await System.Threading.Tasks.Task.Delay(200);

                double jl = LeftPane != null ? LeftPane.GetContentScrollRatio() : -1;
                double jr = RightPane != null ? RightPane.GetContentScrollRatio() : -1;
                int idxL = LeftPane != null ? LeftPane.FindContentPairIndex(it) : -1;
                int idxR = RightPane != null ? RightPane.FindContentPairIndex(it) : -1;
                int selL2 = LeftPane != null && LeftPane.ContentHostControl != null
                    ? LeftPane.ContentHostControl.SelectedPairIndex
                    : -1;
                int selR2 = RightPane != null && RightPane.ContentHostControl != null
                    ? RightPane.ContentHostControl.SelectedPairIndex
                    : -1;
                bool ratioAligned = Math.Abs(jl - jr) <= 0.15;
                // 成功条件: 左右の選択 index が一致し、かつ解決した index と一致（または両方 -1 で比率一致）
                bool selectionOk = selL2 >= 0 && selL2 == selR2
                    && (idxL < 0 || selL2 == idxL || Math.Abs(selL2 - idxL) <= 1);
                bool ok = ratioAligned && (selectionOk || (idxL >= 0 && idxR >= 0 && idxL == idxR));
                auto.WriteLine("MINIMAP_JUMP kind=" + it.Kind
                    + " summary=" + (it.Summary ?? string.Empty).Replace('\n', ' ')
                    + " idxL=" + idxL + " idxR=" + idxR
                    + " selL=" + selL2 + " selR=" + selR2
                    + " L=" + jl.ToString("0.###", CultureInfo.InvariantCulture)
                    + " R=" + jr.ToString("0.###", CultureInfo.InvariantCulture)
                    + " ok=" + ok);
                if (ok)
                {
                    jumpOk++;
                }

                shot++;
                CaptureEvidenceShot(evidenceDir, string.Format(
                    CultureInfo.InvariantCulture,
                    "04_minimap_jump_{0:00}_{1}.png",
                    shot,
                    it.Kind));
            }

            auto.WriteLine("MINIMAP_JUMP_SUMMARY ok=" + jumpOk + "/" + jumpTry);
            if (jumpTry == 0 || jumpOk < Math.Max(1, jumpTry - 1))
            {
                // 1 件までは許容、大半失敗は NG
                auto.WriteLine("FAIL minimap jump coverage");
                failures++;
            }
            else
            {
                auto.WriteLine("MINIMAP_JUMP_OK");
            }

            // 6) 比率クリック相当（item null）
            OnMiniMapNavigate(0.85, null);
            await System.Threading.Tasks.Task.Delay(400);
            Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
            await System.Threading.Tasks.Task.Delay(150);
            double rl = LeftPane != null ? LeftPane.GetContentScrollRatio() : -1;
            double rr2 = RightPane != null ? RightPane.GetContentScrollRatio() : -1;
            auto.WriteLine("MINIMAP_RATIO_CLICK L=" + rl.ToString("0.###", CultureInfo.InvariantCulture)
                + " R=" + rr2.ToString("0.###", CultureInfo.InvariantCulture));
            if (Math.Abs(rl - rr2) > 0.12)
            {
                auto.WriteLine("FAIL minimap ratio click sync");
                failures++;
            }
            else if (rl < 0.5)
            {
                // 0.85 へ飛んだはず
                auto.WriteLine("WARN ratio click may not have moved far enough L=" + rl.ToString("0.###", CultureInfo.InvariantCulture));
            }
            else
            {
                auto.WriteLine("MINIMAP_RATIO_OK");
            }

            CaptureEvidenceShot(evidenceDir, "05_minimap_ratio.png");

            // 7) ハイライト ON/OFF（画像領域）
            BtnHighlightToggle.IsChecked = false;
            await System.Threading.Tasks.Task.Delay(100);
            CaptureEvidenceShot(evidenceDir, "06_highlight_off.png");
            BtnHighlightToggle.IsChecked = true;
            await System.Threading.Tasks.Task.Delay(100);
            CaptureEvidenceShot(evidenceDir, "07_highlight_on.png");
            CaptureEvidenceShot(evidenceDir, "99_final.png");

            auto.WriteLine("CONTENT_DIFF_VERIFY done failures=" + failures
                + " evidence=" + (evidenceDir ?? "(none)"));
            return failures;
        }

        /// <summary>
        /// 内容ベース縦スクロール同期と横の 1:1 同期を検証する。
        /// content_scroll サンプル時は expected 駆動の SC_画像ギャップ ライブ検証へ分岐する。
        /// </summary>
        private async System.Threading.Tasks.Task<int> VerifyContentScrollSyncAsync(AutoLiveTestOptions auto)
        {
            if (_scrollSync == null || _session.LastResult == null)
            {
                auto.WriteLine("FAIL content-scroll: scrollSync or result null");
                return 1;
            }

            bool contentScroll = IsContentScrollSamplePath(auto.LeftPath)
                || IsContentScrollSamplePath(auto.RightPath);
            if (contentScroll)
            {
                return await VerifyContentScrollPerfectLiveAsync(auto);
            }

            return await VerifyContentScrollFullFeatureAsync(auto);
        }

        /// <summary>
        /// content_scroll 専用: Alignments >= 4、SC_画像ギャップ の hold/resync 実スクロール、横 1:1。
        /// </summary>
        private async System.Threading.Tasks.Task<int> VerifyContentScrollPerfectLiveAsync(AutoLiveTestOptions auto)
        {
            int failures = 0;
            int alignments = _session.LastResult.Alignments != null
                ? _session.LastResult.Alignments.Count
                : 0;
            ContentScrollMapSet maps = ContentScrollMapSet.FromAlignments(_session.LastResult.Alignments);
            int mapCount = maps != null ? maps.Count : 0;
            auto.WriteLine("CONTENT_SCROLL_PERFECT maps=" + mapCount + " alignments=" + alignments);
            if (alignments < 4)
            {
                auto.WriteLine("FAIL content_scroll Alignments.Count expected >= 4 got " + alignments);
                failures++;
            }

            const string gapSheet = "SC_画像ギャップ";
            LeftPane.TrySelectSheet(gapSheet);
            RightPane.TrySelectSheet(gapSheet);
            RefreshScrollSyncActiveSheets();
            await System.Threading.Tasks.Task.Delay(300);

            ContentScrollMap gapMap = _scrollSync.ActiveMap;
            auto.WriteLine("GAP_MAP " + (gapMap != null ? gapMap.Describe() : "null"));
            if (gapMap == null || !gapMap.IsContentBased)
            {
                auto.WriteLine("FAIL SC_画像ギャップ map not content-based");
                failures++;
            }
            else
            {
                // expected: L5→5, R9 max≤7, L8→12, R12→8
                int mL5 = gapMap.MapLeftToRight(5);
                int mR9 = gapMap.MapRightToLeft(9);
                int mL8 = gapMap.MapLeftToRight(8);
                int mR12 = gapMap.MapRightToLeft(12);
                auto.WriteLine("GAP_MAP_POINTS L5→R" + mL5 + " R9→L" + mR9
                    + " L8→R" + mL8 + " R12→L" + mR12);
                if (mL5 != 5)
                {
                    auto.WriteLine("FAIL map L5 expect 5 got " + mL5);
                    failures++;
                }

                if (mR9 > 7)
                {
                    auto.WriteLine("FAIL map R9 hold expectOtherMax=7 got " + mR9);
                    failures++;
                }

                if (mL8 != 12)
                {
                    auto.WriteLine("FAIL map L8 expect 12 got " + mL8);
                    failures++;
                }

                if (mR12 != 8)
                {
                    auto.WriteLine("FAIL map R12 expect 8 got " + mR12);
                    failures++;
                }
            }

            // 画像対応: L5↔R5 exact, L8↔R12 exact, rightOnly R8
            SheetAlignment gapAl = _session.LastResult.Alignments != null
                ? _session.LastResult.Alignments.FirstOrDefault(a =>
                    string.Equals(a.LeftSheet, gapSheet, StringComparison.OrdinalIgnoreCase))
                : null;
            if (gapAl == null || gapAl.Images == null)
            {
                auto.WriteLine("FAIL SC_画像ギャップ Images missing");
                failures++;
            }
            else
            {
                bool p5 = gapAl.Images.Any(c => c.IsPaired && c.IsExactHashMatch
                    && ImageRowStart(c.Left) == 5 && ImageRowStart(c.Right) == 5);
                bool p812 = gapAl.Images.Any(c => c.IsPaired && c.IsExactHashMatch
                    && ImageRowStart(c.Left) == 8 && ImageRowStart(c.Right) == 12);
                bool onlyR8 = gapAl.Images.Any(c => c.IsRightOnly && ImageRowStart(c.Right) == 8);
                auto.WriteLine("GAP_IMAGES p5=" + p5 + " p8_12=" + p812 + " onlyR8=" + onlyR8);
                if (!p5 || !p812 || !onlyR8)
                {
                    auto.WriteLine("FAIL SC_画像ギャップ imagePairs mismatch");
                    failures++;
                }
            }

            // 実スクロール: 右 only 画像 RowStart=8（中央）→ 左 hold <=7
            // expected R9 max<=7; ライブは R8 付近でも hold
            _scrollSync.Suspend();
            try
            {
                const int rightOnlyRow = 8;
                const int expectLeftMax = 7;
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(rightOnlyRow, 1);
                }

                await System.Threading.Tasks.Task.Delay(200);
                int mappedLeft = _scrollSync.MapRightToLeft(rightOnlyRow);
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(mappedLeft, 1);
                }

                await System.Threading.Tasks.Task.Delay(400);
                int lr = 0, rr = 0, c;
                bool lok = LeftPane.TryGetScroll(out lr, out c);
                bool rok = RightPane.TryGetScroll(out rr, out c);
                auto.WriteLine("GAP_SCROLL_RIGHT_ONLY Lsr=" + lr + " Rsr=" + rr
                    + " mappedL=" + mappedLeft + " lok=" + lok + " rok=" + rok);
                if (!rok || Math.Abs(rr - rightOnlyRow) > 2)
                {
                    auto.WriteLine("FAIL right scroll to only-image row " + rightOnlyRow);
                    failures++;
                }
                else if (!lok || lr > expectLeftMax)
                {
                    auto.WriteLine("FAIL left should hold <= " + expectLeftMax
                        + " while right at only image (L=" + lr + ")");
                    failures++;
                }
                else
                {
                    auto.WriteLine("GAP_RIGHT_ONLY_SCROLL_OK");
                }

                // same_B: 右 row12 → 左 row8（±2）
                const int sameBRight = 12;
                const int sameBLeft = 8;
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(sameBRight, 1);
                }

                int mappedLeftB = _scrollSync.MapRightToLeft(sameBRight);
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(mappedLeftB, 1);
                }

                await System.Threading.Tasks.Task.Delay(400);
                lok = LeftPane.TryGetScroll(out lr, out c);
                rok = RightPane.TryGetScroll(out rr, out c);
                auto.WriteLine("GAP_SCROLL_SAME_B Lsr=" + lr + " Rsr=" + rr + " mappedL=" + mappedLeftB);
                if (!lok || !rok
                    || Math.Abs(lr - sameBLeft) > 2
                    || Math.Abs(rr - sameBRight) > 2)
                {
                    auto.WriteLine("FAIL resync at same_B L" + sameBLeft + "↔R" + sameBRight
                        + " got L=" + lr + " R=" + rr);
                    failures++;
                }
                else
                {
                    auto.WriteLine("GAP_SAME_B_SCROLL_OK");
                }
            }
            finally
            {
                _scrollSync.NotifyExternalScroll(
                    LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                    RightPane != null ? RightPane.LastKnownScrollRow : 1);
                _scrollSync.Resume();
            }

            // UX light: StatusLine 非空 + JumpHint 経路（ギャップ→Equal Apply）
            try
            {
                await System.Threading.Tasks.Task.Delay(150);
                // 右のみ帯 → same_B で Publish（COM なしでも State 更新）
                _scrollSync.ApplyDrivenByRight(9, 1);
                await System.Threading.Tasks.Task.Delay(50);
                SyncSessionState gapState = _scrollSync.CurrentState;
                auto.WriteLine("STATUS_LINE_GAP " + (gapState != null
                    ? (gapState.StatusLine ?? "(null)")
                    : "(no state)"));
                if (gapState == null || string.IsNullOrEmpty(gapState.StatusLine))
                {
                    auto.WriteLine("FAIL StatusLine empty after right-only Apply");
                    failures++;
                }
                else
                {
                    auto.WriteLine("STATUS_LINE_OK");
                }

                _scrollSync.ApplyDrivenByRight(12, 1);
                await System.Threading.Tasks.Task.Delay(50);
                SyncSessionState jumpState = _scrollSync.CurrentState;
                string jh = jumpState != null ? jumpState.JumpHint : null;
                auto.WriteLine("JUMP_HINT_PATH JumpHint=" + (jh ?? "(null)")
                    + " Status=" + (jumpState != null ? (jumpState.StatusLine ?? "(null)") : "n/a")
                    + " Kind=" + (jumpState != null ? jumpState.SegmentKind.ToString() : "n/a"));
                if (jumpState == null || string.IsNullOrEmpty(jumpState.StatusLine))
                {
                    auto.WriteLine("FAIL StatusLine empty after resync Apply");
                    failures++;
                }
                else
                {
                    auto.WriteLine("JUMP_HINT_PATH_OK status_nonempty");
                    if (!string.IsNullOrEmpty(jh))
                    {
                        auto.WriteLine("JUMP_HINT_SET " + jh);
                    }
                }
            }
            catch (Exception ex)
            {
                auto.WriteLine("FAIL StatusLine/JumpHint light check: " + ex.Message);
                failures++;
            }

            // 横: SC_横同期 で col=5 1:1
            LeftPane.TrySelectSheet("SC_横同期");
            RightPane.TrySelectSheet("SC_横同期");
            RefreshScrollSyncActiveSheets();
            await System.Threading.Tasks.Task.Delay(200);
            _scrollSync.Suspend();
            try
            {
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(5, 5);
                }

                await System.Threading.Tasks.Task.Delay(200);
                int mappedR = _scrollSync.MapLeftToRight(5);
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(mappedR, 5);
                }

                await System.Threading.Tasks.Task.Delay(400);
                int lr2 = 0, lc2 = 0, rr2 = 0, rc2 = 0;
                bool lok2 = LeftPane.TryGetScroll(out lr2, out lc2);
                bool rok2 = RightPane.TryGetScroll(out rr2, out rc2);
                auto.WriteLine("HSCROLL L=" + lr2 + "," + lc2 + " R=" + rr2 + "," + rc2 + " mappedR=" + mappedR);
                if (!lok2 || !rok2 || lc2 != 5 || rc2 != 5)
                {
                    auto.WriteLine("FAIL horizontal scroll columns not 1:1");
                    failures++;
                }
                else
                {
                    auto.WriteLine("HSCROLL_OK");
                }
            }
            finally
            {
                _scrollSync.NotifyExternalScroll(
                    LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                    RightPane != null ? RightPane.LastKnownScrollRow : 1);
                _scrollSync.Resume();
            }

            auto.WriteLine(failures == 0
                ? "CONTENT_SCROLL_PERFECT_OK"
                : "CONTENT_SCROLL_PERFECT_FAIL failures=" + failures);
            return failures;
        }

        private static int ImageRowStart(EmbeddedImage img)
        {
            if (img == null)
            {
                return -1;
            }

            if (img.Anchor != null && img.Anchor.RowStart >= 1)
            {
                return img.Anchor.RowStart;
            }

            return img.AnchorRow > 0 ? img.AnchorRow : -1;
        }

        /// <summary>
        /// full_feature 向け: 製品カタログ / ずれ試験 / 横 1:1。
        /// </summary>
        private async System.Threading.Tasks.Task<int> VerifyContentScrollFullFeatureAsync(AutoLiveTestOptions auto)
        {
            int failures = 0;

            // マップが比較結果に載っていること（Alignments 優先）
            ContentScrollMapSet maps = ContentScrollMapSet.FromAlignments(_session.LastResult.Alignments);
            if (maps.Count == 0)
            {
                maps = _session.LastResult.ScrollMaps;
            }

            int mapCount = maps != null ? maps.Count : 0;
            auto.WriteLine("CONTENT_SCROLL maps=" + mapCount
                + " alignments=" + (_session.LastResult.Alignments != null ? _session.LastResult.Alignments.Count : 0));
            if (mapCount < 1)
            {
                auto.WriteLine("FAIL content-scroll maps empty");
                failures++;
            }

            // --- 製品カタログ: 画像対応（左 row4↔右4, 左8↔右8、片側のみはギャップ）---
            LeftPane.TrySelectSheet("製品カタログ");
            RightPane.TrySelectSheet("製品カタログ");
            RefreshScrollSyncActiveSheets();
            await System.Threading.Tasks.Task.Delay(300);

            ContentScrollMap catalogMap = _scrollSync.ActiveMap;
            auto.WriteLine("CATALOG_MAP " + (catalogMap != null ? catalogMap.Describe() : "null"));
            if (catalogMap == null || !catalogMap.IsContentBased)
            {
                auto.WriteLine("FAIL catalog map not content-based");
                failures++;
            }
            else
            {
                // 同一画像: 左4 → 右4、左8 → 右8
                int r4 = catalogMap.MapLeftToRight(4);
                int r8 = catalogMap.MapLeftToRight(8);
                int l4 = catalogMap.MapRightToLeft(4);
                int l8 = catalogMap.MapRightToLeft(8);
                auto.WriteLine("CATALOG_MAP_POINTS L4→R" + r4 + " L8→R" + r8 + " R4→L" + l4 + " R8→L" + l8);

                if (r4 != 4 || l4 != 4)
                {
                    auto.WriteLine("FAIL catalog map first image not aligned L4↔R4");
                    failures++;
                }

                if (r8 != 8 || l8 != 8)
                {
                    auto.WriteLine("FAIL catalog map last image not aligned L8↔R8");
                    failures++;
                }

                // 右のみ画像 (row7): 左はホールド（再同期 row8 より前。理想は 5〜6）
                int holdAtRightOnly = catalogMap.MapRightToLeft(7);
                auto.WriteLine("CATALOG_RIGHT_ONLY R7→L" + holdAtRightOnly);
                if (holdAtRightOnly >= 7)
                {
                    auto.WriteLine("FAIL right-only image should hold left BEFORE row7 (got " + holdAtRightOnly + ")");
                    failures++;
                }

                // 左のみ画像 (row6): 右はホールド（row7 の右のみより前）
                int holdAtLeftOnly = catalogMap.MapLeftToRight(6);
                auto.WriteLine("CATALOG_LEFT_ONLY L6→R" + holdAtLeftOnly);
                if (holdAtLeftOnly >= 7)
                {
                    auto.WriteLine("FAIL left-only image should hold right BEFORE row7 (got " + holdAtLeftOnly + ")");
                    failures++;
                }
            }

            // 実スクロール: 右を row7（片側のみ）へ → 左は 8 未満に留まる
            _scrollSync.Suspend();
            try
            {
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(7, 1);
                }

                await System.Threading.Tasks.Task.Delay(200);
                int mappedLeft = _scrollSync.MapRightToLeft(7);
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(mappedLeft, 1);
                }

                await System.Threading.Tasks.Task.Delay(400);
                int lr = 0, rr = 0, c;
                bool lok = LeftPane.TryGetScroll(out lr, out c);
                bool rok = RightPane.TryGetScroll(out rr, out c);
                auto.WriteLine("CATALOG_SCROLL_RIGHT_ONLY Lsr=" + lr + " Rsr=" + rr + " mappedL=" + mappedLeft
                    + " lok=" + lok + " rok=" + rok);
                if (!rok || Math.Abs(rr - 7) > 2)
                {
                    auto.WriteLine("FAIL right scroll to row7");
                    failures++;
                }
                else if (!lok || lr >= 7)
                {
                    // 右だけ画像のあいだ、左は行7未満に留まり「空白が続く」状態
                    auto.WriteLine("FAIL left should hold before row7 while right at right-only image (L=" + lr + ")");
                    failures++;
                }
                else
                {
                    auto.WriteLine("CATALOG_RIGHT_ONLY_SCROLL_OK");
                }

                // 同一画像 row8 で再同期
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(8, 1);
                }

                int mappedLeft8 = _scrollSync.MapRightToLeft(8);
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(mappedLeft8, 1);
                }

                await System.Threading.Tasks.Task.Delay(400);
                lok = LeftPane.TryGetScroll(out lr, out c);
                rok = RightPane.TryGetScroll(out rr, out c);
                auto.WriteLine("CATALOG_SCROLL_MATCH Lsr=" + lr + " Rsr=" + rr + " mappedL=" + mappedLeft8);
                if (!lok || !rok || Math.Abs(lr - 8) > 2 || Math.Abs(rr - 8) > 2)
                {
                    auto.WriteLine("FAIL resync at matching image row8");
                    failures++;
                }
                else
                {
                    auto.WriteLine("CATALOG_MATCH_SCROLL_OK");
                }
            }
            finally
            {
                _scrollSync.NotifyExternalScroll(
                    LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                    RightPane != null ? RightPane.LastKnownScrollRow : 1);
                _scrollSync.Resume();
            }

            // --- ずれ試験: 右に挿入行あり。S10「結果を記録する」は 左14 ↔ 右16 ---
            LeftPane.TrySelectSheet("ずれ試験");
            RightPane.TrySelectSheet("ずれ試験");
            RefreshScrollSyncActiveSheets();
            await System.Threading.Tasks.Task.Delay(300);
            ContentScrollMap shiftMap = _scrollSync.ActiveMap;
            auto.WriteLine("SHIFT_MAP " + (shiftMap != null ? shiftMap.Describe() : "null"));
            if (shiftMap != null && shiftMap.IsContentBased)
            {
                // 左 row14 = S10 → 右は挿入のぶん下がって 16
                int rForL14 = shiftMap.MapLeftToRight(14);
                int lForR16 = shiftMap.MapRightToLeft(16);
                // 右の挿入行 (S03a at row8) では左をホールド
                int lForR8 = shiftMap.MapRightToLeft(8);
                auto.WriteLine("SHIFT_MAP_POINTS L14→R" + rForL14 + " R16→L" + lForR16 + " R8→L" + lForR8);
                if (Math.Abs(rForL14 - 16) > 1 || Math.Abs(lForR16 - 14) > 1)
                {
                    auto.WriteLine("FAIL shift map S10 should align L14↔R16 (content)");
                    failures++;
                }
                else if (lForR8 >= 14)
                {
                    auto.WriteLine("FAIL shift map insert row should hold left before late anchors");
                    failures++;
                }
                else
                {
                    auto.WriteLine("SHIFT_MAP_OK");
                }
            }
            else
            {
                auto.WriteLine("FAIL shift map not content-based");
                failures++;
            }

            // --- 横スクロール: 列は 1:1 ---
            LeftPane.TrySelectSheet("長い一覧");
            RightPane.TrySelectSheet("長い一覧");
            RefreshScrollSyncActiveSheets();
            await System.Threading.Tasks.Task.Delay(200);
            _scrollSync.Suspend();
            try
            {
                if (LeftPane.IsOpen)
                {
                    LeftPane.TrySetScroll(10, 5);
                }

                await System.Threading.Tasks.Task.Delay(200);
                // 同期サービス相当: 横は同列、縦はマップ
                int mappedR = _scrollSync.MapLeftToRight(10);
                if (RightPane.IsOpen)
                {
                    RightPane.TrySetScroll(mappedR, 5);
                }

                await System.Threading.Tasks.Task.Delay(400);
                int lr2 = 0, lc2 = 0, rr2 = 0, rc2 = 0;
                bool lok2 = LeftPane.TryGetScroll(out lr2, out lc2);
                bool rok2 = RightPane.TryGetScroll(out rr2, out rc2);
                auto.WriteLine("HSCROLL L=" + lr2 + "," + lc2 + " R=" + rr2 + "," + rc2 + " mappedR=" + mappedR);
                if (!lok2 || !rok2 || lc2 != 5 || rc2 != 5)
                {
                    auto.WriteLine("FAIL horizontal scroll columns not 1:1");
                    failures++;
                }
                else
                {
                    auto.WriteLine("HSCROLL_OK");
                }
            }
            finally
            {
                _scrollSync.NotifyExternalScroll(
                    LeftPane != null ? LeftPane.LastKnownScrollRow : 1,
                    RightPane != null ? RightPane.LastKnownScrollRow : 1);
                _scrollSync.Resume();
            }

            auto.WriteLine(failures == 0 ? "CONTENT_SCROLL_OK" : "CONTENT_SCROLL_FAIL failures=" + failures);
            return failures;
        }
    }
}
