using System;
using System.Collections.Generic;

namespace DiffXL.LOGIC.Diff
{
    /// <summary>
    /// 左右系列の汎用 DP アラインメント（Match / SkipLeft / SkipRight）。
    /// 類似度行列と閾値に基づき、挿入・削除を許した最適対応を求める。
    /// </summary>
    public static class SequenceAligner
    {
        /// <summary>
        /// フル DP を使うセル数上限。(n+1)*(m+1) がこれ以下なら帯 DP にしない。
        /// </summary>
        private const long FullDpCellLimit = 4_000_000;

        /// <summary>
        /// 帯半幅の初期下限。
        /// </summary>
        private const int InitialBandHalfWidthMin = 32;

        /// <summary>
        /// 左右長差に足す帯半幅の余裕。
        /// </summary>
        private const int InitialBandSlack = 16;

        /// <summary>
        /// 左系列長 leftCount × 右系列長 rightCount の類似度（0..1）と閾値で編集アラインメントを行う。
        /// Match の報酬は similarity、Skip は固定コスト skipCost。
        /// similarity &lt; matchThreshold のペアは Match 不可。
        /// セル数が大きいときは帯 DP を使い、正しさゲートを満たすときだけ採用する（結果はフル DP と同一）。
        /// </summary>
        /// <param name="leftCount">左系列の要素数（0 以上）</param>
        /// <param name="rightCount">右系列の要素数（0 以上）</param>
        /// <param name="similarity">(leftIndex, rightIndex) → 類似度 0..1</param>
        /// <param name="matchThreshold">この値未満の類似度では Match しない</param>
        /// <param name="skipCost">SkipLeft / SkipRight 1 回あたりのコスト（既定 0.4）</param>
        /// <returns>先頭から末尾への AlignStep 列</returns>
        public static IList<AlignStep> Align(
            int leftCount,
            int rightCount,
            Func<int, int, double> similarity,
            double matchThreshold,
            double skipCost = 0.4)
        {
            if (leftCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(leftCount));
            }

            if (rightCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rightCount));
            }

            if (similarity == null)
            {
                throw new ArgumentNullException(nameof(similarity));
            }

            int n = leftCount;
            int m = rightCount;

            // 帯 DP の正しさゲートは skipCost >= 0 を前提とする。負ならフル DP。
            if (skipCost < 0 || (long)(n + 1) * (m + 1) <= FullDpCellLimit)
            {
                return AlignFull(n, m, similarity, matchThreshold, skipCost);
            }

            return AlignBanded(n, m, similarity, matchThreshold, skipCost);
        }

        /// <summary>
        /// フル DP。漸化式と同点規則は従来の Align と同一。
        /// </summary>
        private static IList<AlignStep> AlignFull(
            int n,
            int m,
            Func<int, int, double> similarity,
            double matchThreshold,
            double skipCost)
        {
            // score[i,j] = 左 0..i-1 と右 0..j-1 をアラインした最大スコア
            var score = new double[n + 1, m + 1];
            // バックトラック用: 0=開始, 1=Match, 2=SkipLeft, 3=SkipRight
            var prev = new byte[n + 1, m + 1];

            score[0, 0] = 0.0;
            prev[0, 0] = 0;

            for (int i = 1; i <= n; i++)
            {
                score[i, 0] = -skipCost * i;
                prev[i, 0] = 2; // SkipLeft
            }

            for (int j = 1; j <= m; j++)
            {
                score[0, j] = -skipCost * j;
                prev[0, j] = 3; // SkipRight
            }

            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    // 既定は SkipLeft（同点時は Match を優先するため後で上書き）
                    double best = score[i - 1, j] - skipCost;
                    byte bestOp = 2; // SkipLeft

                    double skipRightScore = score[i, j - 1] - skipCost;
                    if (skipRightScore > best)
                    {
                        best = skipRightScore;
                        bestOp = 3; // SkipRight
                    }

                    double sim = similarity(i - 1, j - 1);
                    if (sim >= matchThreshold)
                    {
                        // matchReward = similarity
                        double matchScore = score[i - 1, j - 1] + sim;
                        // 同点では Match を優先（安定した対応を残す）
                        if (matchScore >= best)
                        {
                            best = matchScore;
                            bestOp = 1; // Match
                        }
                    }

                    score[i, j] = best;
                    prev[i, j] = bestOp;
                }
            }

            // バックトラック（末尾から先頭へ）
            var reverse = new List<AlignStep>(n + m);
            int ci = n;
            int cj = m;
            while (ci > 0 || cj > 0)
            {
                byte op = prev[ci, cj];
                if (op == 1)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.Match,
                        LeftIndex = ci - 1,
                        RightIndex = cj - 1
                    });
                    ci--;
                    cj--;
                }
                else if (op == 2)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.SkipLeft,
                        LeftIndex = ci - 1,
                        RightIndex = -1
                    });
                    ci--;
                }
                else if (op == 3)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.SkipRight,
                        LeftIndex = -1,
                        RightIndex = cj - 1
                    });
                    cj--;
                }
                else
                {
                    // 防御: 到達不能だがループ防止
                    break;
                }
            }

            reverse.Reverse();
            return reverse;
        }

        /// <summary>
        /// 帯 DP。半幅 W を広げながら、正しさゲートを満たす帯内最適解を返す。
        /// </summary>
        private static IList<AlignStep> AlignBanded(
            int n,
            int m,
            Func<int, int, double> similarity,
            double matchThreshold,
            double skipCost)
        {
            int w = Math.Max(InitialBandHalfWidthMin, Math.Abs(n - m) + InitialBandSlack);
            int maxDim = Math.Max(n, m);

            while (true)
            {
                if (w >= maxDim)
                {
                    return AlignFull(n, m, similarity, matchThreshold, skipCost);
                }

                // 2W+1 が int に収まらない幅はフル DP へ退避
                if (w > (int.MaxValue - 1) / 2)
                {
                    return AlignFull(n, m, similarity, matchThreshold, skipCost);
                }

                IList<AlignStep> steps;
                double bestScore;
                bool reachable;
                AlignBandOnce(
                    n,
                    m,
                    similarity,
                    matchThreshold,
                    skipCost,
                    w,
                    out steps,
                    out bestScore,
                    out reachable);

                // (n,m) が帯内で到達不能なら幅を広げる（W >= |n-m| なら通常起きないが防御）
                if (reachable)
                {
                    // 帯の外へ一度でも出る経路は、左右の対応回数（Match）が高々
                    // min(n,m)-(W+1) 回しか取れない。Match 報酬は契約上 0..1 なので、
                    // そのような経路のスコアは
                    //   exitBound = (1 + 2*skipCost) * max(0, min(n,m)-(W+1)) - skipCost*(n+m)
                    // を超えられない。帯内最適スコア S が exitBound より真に大きければ、
                    // 大域最適（同点含む）は帯の外へ出る経路では達成できず、帯内だけを
                    // 見た最適経路がフル DP の最適経路と一致する。
                    // 漸化式と同点規則（Match >= best、SkipRight は SkipLeft より真に大きいときのみ）
                    // もフル DP と同一なので、採用したステップ列はフル DP と同一になる。
                    int remain = Math.Min(n, m) - (w + 1);
                    if (remain < 0)
                    {
                        remain = 0;
                    }

                    double exitBound = (1.0 + 2.0 * skipCost) * remain - skipCost * ((double)n + (double)m);
                    if (bestScore > exitBound + 1e-9)
                    {
                        return steps;
                    }
                }

                if (w > int.MaxValue / 2)
                {
                    return AlignFull(n, m, similarity, matchThreshold, skipCost);
                }

                w *= 2;
            }
        }

        /// <summary>
        /// 半幅 W の帯 DP を 1 回実行する。帯外セルは到達不能（-∞）。
        /// スコアは 2 行ローリング、バックトラックは [i, j-i+W] の byte 配列。
        /// </summary>
        private static void AlignBandOnce(
            int n,
            int m,
            Func<int, int, double> similarity,
            double matchThreshold,
            double skipCost,
            int w,
            out IList<AlignStep> steps,
            out double bestScore,
            out bool reachable)
        {
            steps = new List<AlignStep>();
            bestScore = double.NegativeInfinity;
            reachable = false;

            int bandCols = (2 * w) + 1;
            // バックトラック用: 0=開始, 1=Match, 2=SkipLeft, 3=SkipRight。列は j-i+W。
            var prev = new byte[n + 1, bandCols];
            var prevRow = new double[m + 1];
            var currRow = new double[m + 1];

            for (int j = 0; j <= m; j++)
            {
                prevRow[j] = double.NegativeInfinity;
            }

            prevRow[0] = 0.0;
            prev[0, w] = 0;

            int jInitMax = Math.Min(m, w);
            for (int j = 1; j <= jInitMax; j++)
            {
                prevRow[j] = -skipCost * j;
                prev[0, j + w] = 3; // SkipRight
            }

            for (int i = 1; i <= n; i++)
            {
                for (int j = 0; j <= m; j++)
                {
                    currRow[j] = double.NegativeInfinity;
                }

                if (i <= w)
                {
                    currRow[0] = -skipCost * i;
                    prev[i, 0 - i + w] = 2; // SkipLeft
                }

                int jStart = Math.Max(1, i - w);
                int jEnd = Math.Min(m, i + w);
                for (int j = jStart; j <= jEnd; j++)
                {
                    // 既定は SkipLeft（同点時は Match を優先するため後で上書き）
                    // 帯外の前任は -∞ のため、到達不能セルからは遷移しない
                    double best = prevRow[j] - skipCost;
                    byte bestOp = 2; // SkipLeft

                    double skipRightScore = currRow[j - 1] - skipCost;
                    if (skipRightScore > best)
                    {
                        best = skipRightScore;
                        bestOp = 3; // SkipRight
                    }

                    double sim = similarity(i - 1, j - 1);
                    if (sim >= matchThreshold)
                    {
                        // matchReward = similarity
                        double matchScore = prevRow[j - 1] + sim;
                        // 同点では Match を優先（安定した対応を残す）
                        if (matchScore >= best)
                        {
                            best = matchScore;
                            bestOp = 1; // Match
                        }
                    }

                    currRow[j] = best;
                    prev[i, j - i + w] = bestOp;
                }

                double[] swap = prevRow;
                prevRow = currRow;
                currRow = swap;
            }

            bestScore = prevRow[m];
            if (double.IsNegativeInfinity(bestScore) || double.IsNaN(bestScore))
            {
                return;
            }

            var reverse = new List<AlignStep>(n + m);
            int ci = n;
            int cj = m;
            while (ci > 0 || cj > 0)
            {
                int bandIndex = cj - ci + w;
                if (bandIndex < 0 || bandIndex >= bandCols)
                {
                    return;
                }

                byte op = prev[ci, bandIndex];
                if (op == 1)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.Match,
                        LeftIndex = ci - 1,
                        RightIndex = cj - 1
                    });
                    ci--;
                    cj--;
                }
                else if (op == 2)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.SkipLeft,
                        LeftIndex = ci - 1,
                        RightIndex = -1
                    });
                    ci--;
                }
                else if (op == 3)
                {
                    reverse.Add(new AlignStep
                    {
                        Op = AlignOp.SkipRight,
                        LeftIndex = -1,
                        RightIndex = cj - 1
                    });
                    cj--;
                }
                else
                {
                    return;
                }
            }

            reverse.Reverse();
            steps = reverse;
            reachable = true;
        }
    }
}
