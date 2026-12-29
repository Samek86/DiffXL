using System;
using System.Collections.Generic;
using System.Text;

namespace DiffXL.LOGIC.Diff
{
    /// <summary>
    /// テーブル行の系列アラインメント（行 LCS）。
    /// 行キーは各セル Text をタブ結合したもの。背景色は行対応には使わず、セル変更検出側で扱う。
    /// </summary>
    public static class TableRowAligner
    {
        /// <summary>
        /// 行対応の類似度しきい値（これ未満は Match 不可）。
        /// </summary>
        private const double MatchThreshold = 0.5;

        /// <summary>
        /// SkipLeft / SkipRight 1 回あたりのコスト。
        /// </summary>
        private const double SkipCost = 0.4;

        /// <summary>
        /// 左右の行系列をアラインし、Match / SkipLeft / SkipRight のステップ列を返す。
        /// 行キー完全一致は類似度 1。不一致時は非空セル一致割合（双方空欄は除外、比較 2 未満は 0）。
        /// </summary>
        /// <param name="leftRows">左テーブルの行一覧</param>
        /// <param name="rightRows">右テーブルの行一覧</param>
        /// <param name="rules">比較ルール（null なら完全一致）</param>
        /// <returns>先頭から末尾への AlignStep 列</returns>
        public static IList<AlignStep> AlignRows(
            IList<IList<CellContent>> leftRows,
            IList<IList<CellContent>> rightRows,
            CompareRules rules = null)
        {
            IList<IList<CellContent>> left = leftRows ?? Array.Empty<IList<CellContent>>();
            IList<IList<CellContent>> right = rightRows ?? Array.Empty<IList<CellContent>>();

            int n = left.Count;
            int m = right.Count;

            // 行キーを先に計算して比較を高速化
            var leftKeys = new string[n];
            for (int i = 0; i < n; i++)
            {
                leftKeys[i] = MakeRowKey(left[i], rules);
            }

            var rightKeys = new string[m];
            for (int j = 0; j < m; j++)
            {
                rightKeys[j] = MakeRowKey(right[j], rules);
            }

            // 同数かつ全行キー一致なら DP 不要（長大・ほぼ同一表の高速パス）
            if (n == m && n > 0)
            {
                bool allEqual = true;
                for (int i = 0; i < n; i++)
                {
                    if (!string.Equals(leftKeys[i], rightKeys[i], StringComparison.Ordinal))
                    {
                        allEqual = false;
                        break;
                    }
                }

                if (allEqual)
                {
                    var fast = new List<AlignStep>(n);
                    for (int i = 0; i < n; i++)
                    {
                        fast.Add(new AlignStep
                        {
                            Op = AlignOp.Match,
                            LeftIndex = i,
                            RightIndex = i
                        });
                    }

                    return fast;
                }
            }

            return SequenceAligner.Align(
                n,
                m,
                (i, j) => RowSimilarity(left[i], right[j], leftKeys[i], rightKeys[j], rules),
                MatchThreshold,
                SkipCost);
        }

        /// <summary>
        /// キー列で行を対応付け、残りは従来の AlignRows でアラインする。
        /// keyColumns が null または空なら AlignRows の結果をそのまま返す。
        /// キーは keyColumns 位置のセル Text をタブ結合したもの（欠落セルは空文字）。
        /// キーがすべて空の行はキー一致しない。同一キーは出現順（キーごとのキュー）で対応する。
        /// </summary>
        /// <param name="leftRows">左テーブルの行一覧</param>
        /// <param name="rightRows">右テーブルの行一覧</param>
        /// <param name="keyColumns">行内 0 始まりのキー列。null/空ならキー対応しない</param>
        /// <param name="rules">比較ルール（null なら完全一致）</param>
        /// <returns>左行順にマージした AlignStep 列。各左右インデックスはちょうど 1 回ずつ現れる</returns>
        public static IList<AlignStep> AlignRowsByKey(
            IList<IList<CellContent>> leftRows,
            IList<IList<CellContent>> rightRows,
            IList<int> keyColumns,
            CompareRules rules = null)
        {
            if (keyColumns == null || keyColumns.Count == 0)
            {
                return AlignRows(leftRows, rightRows, rules);
            }

            IList<IList<CellContent>> left = leftRows ?? Array.Empty<IList<CellContent>>();
            IList<IList<CellContent>> right = rightRows ?? Array.Empty<IList<CellContent>>();
            int n = left.Count;
            int m = right.Count;

            var keyRightOfLeft = new int[n];
            var keyLeftOfRight = new int[m];
            for (int i = 0; i < n; i++)
            {
                keyRightOfLeft[i] = -1;
            }

            for (int j = 0; j < m; j++)
            {
                keyLeftOfRight[j] = -1;
            }

            // 右行をキーごとの出現順キューへ（空キーは入れない）
            var rightQueues = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int j = 0; j < m; j++)
            {
                string key = MakeKeyColumnKey(right[j], keyColumns, rules);
                if (IsEmptyKey(key))
                {
                    continue;
                }

                Queue<int> q;
                if (!rightQueues.TryGetValue(key, out q))
                {
                    q = new Queue<int>();
                    rightQueues[key] = q;
                }

                q.Enqueue(j);
            }

            for (int i = 0; i < n; i++)
            {
                string key = MakeKeyColumnKey(left[i], keyColumns, rules);
                if (IsEmptyKey(key))
                {
                    continue;
                }

                Queue<int> q;
                if (rightQueues.TryGetValue(key, out q) && q.Count > 0)
                {
                    int r = q.Dequeue();
                    keyRightOfLeft[i] = r;
                    keyLeftOfRight[r] = i;
                }
            }

            var unmatchedLeftRows = new List<IList<CellContent>>();
            var unmatchedLeftMap = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (keyRightOfLeft[i] < 0)
                {
                    unmatchedLeftRows.Add(left[i]);
                    unmatchedLeftMap.Add(i);
                }
            }

            var unmatchedRightRows = new List<IList<CellContent>>();
            var unmatchedRightMap = new List<int>();
            for (int j = 0; j < m; j++)
            {
                if (keyLeftOfRight[j] < 0)
                {
                    unmatchedRightRows.Add(right[j]);
                    unmatchedRightMap.Add(j);
                }
            }

            IList<AlignStep> residualRaw = AlignRows(unmatchedLeftRows, unmatchedRightRows, rules);
            var residual = new List<AlignStep>(residualRaw != null ? residualRaw.Count : 0);
            if (residualRaw != null)
            {
                for (int k = 0; k < residualRaw.Count; k++)
                {
                    AlignStep s = residualRaw[k];
                    if (s == null)
                    {
                        continue;
                    }

                    residual.Add(new AlignStep
                    {
                        Op = s.Op,
                        LeftIndex = s.LeftIndex >= 0 ? unmatchedLeftMap[s.LeftIndex] : -1,
                        RightIndex = s.RightIndex >= 0 ? unmatchedRightMap[s.RightIndex] : -1,
                        IsMoved = false
                    });
                }
            }

            var rightMatched = new bool[m];
            for (int i = 0; i < n; i++)
            {
                if (keyRightOfLeft[i] >= 0)
                {
                    rightMatched[keyRightOfLeft[i]] = true;
                }
            }

            for (int k = 0; k < residual.Count; k++)
            {
                AlignStep s = residual[k];
                if (s.Op == AlignOp.Match && s.RightIndex >= 0 && s.RightIndex < m)
                {
                    rightMatched[s.RightIndex] = true;
                }
            }

            // マージ順（表示は左行順）:
            // 左行を 0..n-1 で歩く。
            // - キー一致行: Match(left, 対応右)。IsMoved = (右 index != 左 index)。
            //   移動した右行は左の相手位置に出す（高さ同期のため各行は 1 回だけ）。
            // - 残余 DP で Match / SkipLeft になった左行: 残余ステップをそのまま出す（IsMoved は false）。
            // - 左行を出す直前に、まだ出していない SkipRight を次の規則で挿入する:
            //   1) 残余 DP がその左行より前に置いた SkipRight（残余順）
            //   2) この左が消費する右 index r より小さい右 index の SkipRight（右 index 順）
            // 左を歩き終えたら、残った SkipRight を残余順、続いて右 index 順で出す。
            var rightEmitted = new bool[m];
            var merged = new List<AlignStep>(n + m);
            int rp = 0;
            for (int i = 0; i < n; i++)
            {
                int consumeR = -1;
                AlignStep residualStep = null;
                if (keyRightOfLeft[i] >= 0)
                {
                    consumeR = keyRightOfLeft[i];
                }
                else
                {
                    while (rp < residual.Count && residual[rp].Op == AlignOp.SkipRight)
                    {
                        AlignStep sr = residual[rp];
                        rp++;
                        if (sr.RightIndex >= 0 && sr.RightIndex < m && !rightEmitted[sr.RightIndex])
                        {
                            merged.Add(sr);
                            rightEmitted[sr.RightIndex] = true;
                        }
                    }

                    if (rp < residual.Count)
                    {
                        residualStep = residual[rp];
                        rp++;
                        if (residualStep.Op == AlignOp.Match)
                        {
                            consumeR = residualStep.RightIndex;
                        }
                    }
                }

                if (consumeR >= 0)
                {
                    for (int j = 0; j < consumeR && j < m; j++)
                    {
                        if (!rightMatched[j] && !rightEmitted[j])
                        {
                            merged.Add(new AlignStep
                            {
                                Op = AlignOp.SkipRight,
                                LeftIndex = -1,
                                RightIndex = j,
                                IsMoved = false
                            });
                            rightEmitted[j] = true;
                        }
                    }
                }

                if (keyRightOfLeft[i] >= 0)
                {
                    merged.Add(new AlignStep
                    {
                        Op = AlignOp.Match,
                        LeftIndex = i,
                        RightIndex = consumeR,
                        IsMoved = consumeR != i
                    });
                }
                else if (residualStep != null)
                {
                    merged.Add(residualStep);
                }
                else
                {
                    merged.Add(new AlignStep
                    {
                        Op = AlignOp.SkipLeft,
                        LeftIndex = i,
                        RightIndex = -1,
                        IsMoved = false
                    });
                }
            }

            while (rp < residual.Count)
            {
                AlignStep s = residual[rp];
                rp++;
                if (s.Op == AlignOp.SkipRight
                    && s.RightIndex >= 0
                    && s.RightIndex < m
                    && !rightEmitted[s.RightIndex])
                {
                    merged.Add(s);
                    rightEmitted[s.RightIndex] = true;
                }
            }

            for (int j = 0; j < m; j++)
            {
                if (!rightMatched[j] && !rightEmitted[j])
                {
                    merged.Add(new AlignStep
                    {
                        Op = AlignOp.SkipRight,
                        LeftIndex = -1,
                        RightIndex = j,
                        IsMoved = false
                    });
                    rightEmitted[j] = true;
                }
            }

            return merged;
        }

        /// <summary>
        /// キー列位置のセル Text を正規化してタブ結合する（欠落セルは空文字）。
        /// </summary>
        private static string MakeKeyColumnKey(
            IList<CellContent> row,
            IList<int> keyColumns,
            CompareRules rules)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < keyColumns.Count; k++)
            {
                if (k > 0)
                {
                    sb.Append('\t');
                }

                int col = keyColumns[k];
                if (row != null && col >= 0 && col < row.Count)
                {
                    sb.Append(CellTextComparer.Normalize(GetText(row[col]), rules));
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// キーがすべて空（空文字またはタブのみ）なら true。
        /// </summary>
        private static bool IsEmptyKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return true;
            }

            for (int i = 0; i < key.Length; i++)
            {
                if (key[i] != '\t')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 2 テーブルのソフト類似度（0..1）。
        /// 行 LCS（AlignRows）で Match した行数 / max(左行数, 右行数)。
        /// 完全一致 Jaccard が低くても、行 ID が揃いセル一部だけ違う表を対応付けられる。
        /// </summary>
        /// <param name="left">左テーブル</param>
        /// <param name="right">右テーブル</param>
        /// <param name="rules">比較ルール（null なら完全一致）</param>
        /// <returns>0..1 の類似度</returns>
        public static double SoftTableSimilarity(
            TableBlock left,
            TableBlock right,
            CompareRules rules = null)
        {
            IList<IList<CellContent>> leftRows =
                left != null && left.Rows != null ? left.Rows : Array.Empty<IList<CellContent>>();
            IList<IList<CellContent>> rightRows =
                right != null && right.Rows != null ? right.Rows : Array.Empty<IList<CellContent>>();

            if (leftRows.Count == 0 && rightRows.Count == 0)
            {
                return 1.0;
            }

            if (leftRows.Count == 0 || rightRows.Count == 0)
            {
                return 0.0;
            }

            IList<AlignStep> steps = AlignRows(leftRows, rightRows, rules);
            int match = 0;
            for (int i = 0; i < steps.Count; i++)
            {
                if (steps[i] != null && steps[i].Op == AlignOp.Match)
                {
                    match++;
                }
            }

            int denom = Math.Max(leftRows.Count, rightRows.Count);
            return denom <= 0 ? 1.0 : (double)match / denom;
        }

        /// <summary>
        /// 行キー = 各セル Text を正規化してタブで結合（null は空文字）。背景は含めない。
        /// </summary>
        internal static string MakeRowKey(IList<CellContent> row, CompareRules rules = null)
        {
            if (row == null || row.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append('\t');
                }

                CellContent cell = row[c];
                sb.Append(CellTextComparer.Normalize(
                    cell != null && cell.Text != null ? cell.Text : string.Empty,
                    rules));
            }

            return sb.ToString();
        }

        /// <summary>
        /// 2 行の類似度（0..1）。キー一致は 1。
        /// 双方空欄は比較に入れない。非空比較が 2 未満なら 0。
        /// 比較ちょうど 2 かつ一致 1 なら 0（2 列 1 セル一致）。それ以外は equal/compared。
        /// </summary>
        private static double RowSimilarity(
            IList<CellContent> leftRow,
            IList<CellContent> rightRow,
            string leftKey,
            string rightKey,
            CompareRules rules)
        {
            if (string.Equals(leftKey, rightKey, StringComparison.Ordinal))
            {
                return 1.0;
            }

            int leftLen = leftRow != null ? leftRow.Count : 0;
            int rightLen = rightRow != null ? rightRow.Count : 0;
            if (leftLen == 0 && rightLen == 0)
            {
                return 1.0;
            }

            int compared = 0;
            int equal = 0;
            int maxCols = Math.Max(leftLen, rightLen);
            for (int c = 0; c < maxCols; c++)
            {
                string lt = c < leftLen ? GetText(leftRow[c]) : string.Empty;
                string rt = c < rightLen ? GetText(rightRow[c]) : string.Empty;
                bool le = string.IsNullOrEmpty(lt);
                bool re = string.IsNullOrEmpty(rt);
                if (le && re)
                {
                    continue;
                }

                compared++;
                if (CellTextComparer.AreEqual(lt, rt, rules))
                {
                    equal++;
                }
            }

            if (compared < 2)
            {
                return 0;
            }

            // 2 列で 1 セル一致は 0（[1,A] vs [2,A]）。4 列で 2 一致 = 0.5 は Match 可。
            if (compared == 2 && equal == 1)
            {
                return 0;
            }

            double positional = (double)equal / compared;

            // 列位置がずれていても内容が同じセルが多ければ同一行とみなす。
            // 例: 説明セルが 2 列ずれ、後半の数値だけ変わった行は
            // 位置一致だけだと 0.36 程度で削除+追加になってしまう。
            // 非空セルの多重集合一致（位置不問）と、長い説明セルの一致を
            // 重く見る長さ重み付き一致の大きい方を使う。
            double bag = BagSimilarity(leftRow, rightRow, rules);
            return Math.Max(positional, bag);
        }

        /// <summary>
        /// 非空セル内容の多重集合一致率（列位置不問）。
        /// 一致したセルの文字数（上限 40）で重み付けした率と、
        /// 単純なセル数一致率の大きい方を返す。
        /// </summary>
        private static double BagSimilarity(
            IList<CellContent> leftRow,
            IList<CellContent> rightRow,
            CompareRules rules)
        {
            var rightCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            int rightNonEmpty = 0;
            double rightWeight = 0;
            if (rightRow != null)
            {
                for (int i = 0; i < rightRow.Count; i++)
                {
                    string t = CellTextComparer.Normalize(GetText(rightRow[i]), rules);
                    if (t.Length == 0)
                    {
                        continue;
                    }

                    rightNonEmpty++;
                    rightWeight += Math.Min(40, t.Length);
                    int c;
                    rightCounts.TryGetValue(t, out c);
                    rightCounts[t] = c + 1;
                }
            }

            int leftNonEmpty = 0;
            double leftWeight = 0;
            int matched = 0;
            double matchedWeight = 0;
            if (leftRow != null)
            {
                for (int i = 0; i < leftRow.Count; i++)
                {
                    string t = CellTextComparer.Normalize(GetText(leftRow[i]), rules);
                    if (t.Length == 0)
                    {
                        continue;
                    }

                    leftNonEmpty++;
                    double w = Math.Min(40, t.Length);
                    leftWeight += w;
                    int c;
                    if (rightCounts.TryGetValue(t, out c) && c > 0)
                    {
                        rightCounts[t] = c - 1;
                        matched++;
                        matchedWeight += w;
                    }
                }
            }

            int maxCount = Math.Max(leftNonEmpty, rightNonEmpty);
            if (maxCount < 2)
            {
                return 0;
            }

            double byCount = (double)matched / maxCount;
            double maxWeight = Math.Max(leftWeight, rightWeight);
            double byWeight = maxWeight > 0 ? matchedWeight / maxWeight : 0;
            return Math.Max(byCount, byWeight);
        }

        /// <summary>
        /// セルの Text（null 安全）。
        /// </summary>
        private static string GetText(CellContent cell)
        {
            return cell != null && cell.Text != null ? cell.Text : string.Empty;
        }
    }
}
