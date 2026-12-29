using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using DiffXL.LOGIC.Diff;

/// <summary>
/// アラインメント回帰スモーク。
/// SequenceAligner / TableRowAligner / ContentStreamBuilder の対応列と、
/// 帯 DP がフル DP と同じステップ列を返すことを確認する。
/// </summary>
class Program
{
    static int Main(string[] args)
    {
        int fail = 0;
        fail += Scenario1RightInsertThree();
        fail += Scenario2LeftMiddleDelete();
        fail += Scenario3AlternatingInsertDelete();
        fail += Scenario4TableInsertAndCellChange();
        fail += Scenario5TableDeleteRematch();
        fail += Scenario6ShiftedMemoLayout();
        fail += Scenario7MixedStreamInsertedImage();
        fail += Scenario8BandDpEquivalence();
        fail += Scenario9PerformanceSanity();
        fail += Scenario10KeyAlignmentReorder();
        fail += Scenario11KeyAlignmentDuplicatesInsertEmpty();
        fail += Scenario12EmptyKeyColumnsEqualsAlignRows();
        fail += Scenario13PrecancelledCompareThrows();
        fail += Scenario14CompareRulesNormalization();
        fail += Scenario15ShiftedDescriptionRowMatch();

        if (fail > 0)
        {
            Console.WriteLine("FAIL AlignmentRegressionSmoke fails=" + fail);
            return 1;
        }

        Console.WriteLine("PASS AlignmentRegressionSmoke");
        return 0;
    }

    /// <summary>
    /// 右中央に 3 行挿入 → Match*, SkipRight x3, Match*。
    /// </summary>
    static int Scenario1RightInsertThree()
    {
        string[] left = { "A", "B", "C", "D", "E", "F" };
        string[] right = { "A", "B", "C", "X", "Y", "Z", "D", "E", "F" };
        IList<AlignStep> steps = AlignExact(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1),
            Step(AlignOp.Match, 2, 2),
            Step(AlignOp.SkipRight, -1, 3),
            Step(AlignOp.SkipRight, -1, 4),
            Step(AlignOp.SkipRight, -1, 5),
            Step(AlignOp.Match, 3, 6),
            Step(AlignOp.Match, 4, 7),
            Step(AlignOp.Match, 5, 8)
        };
        return ExpectSteps("scenario1 right-insert-3", steps, expected);
    }

    /// <summary>
    /// 左中央の削除 → SkipLeft。
    /// </summary>
    static int Scenario2LeftMiddleDelete()
    {
        string[] left = { "A", "B", "C", "D", "E", "F" };
        string[] right = { "A", "B", "D", "E", "F" };
        IList<AlignStep> steps = AlignExact(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1),
            Step(AlignOp.SkipLeft, 2, -1),
            Step(AlignOp.Match, 3, 2),
            Step(AlignOp.Match, 4, 3),
            Step(AlignOp.Match, 5, 4)
        };
        return ExpectSteps("scenario2 left-middle-delete", steps, expected);
    }

    /// <summary>
    /// 挿入と削除が交互に現れる。
    /// </summary>
    static int Scenario3AlternatingInsertDelete()
    {
        string[] left = { "A", "X", "C", "Y", "E" };
        string[] right = { "A", "B", "C", "D", "E" };
        IList<AlignStep> steps = AlignExact(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.SkipRight, -1, 1),
            Step(AlignOp.SkipLeft, 1, -1),
            Step(AlignOp.Match, 2, 2),
            Step(AlignOp.SkipRight, -1, 3),
            Step(AlignOp.SkipLeft, 3, -1),
            Step(AlignOp.Match, 4, 4)
        };
        return ExpectSteps("scenario3 alternating-insert-delete", steps, expected);
    }

    /// <summary>
    /// 4 列表で右中央に行挿入し、後続行の 1 セルを変更。挿入は SkipRight、変更行は Match のまま。
    /// </summary>
    static int Scenario4TableInsertAndCellChange()
    {
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row4(1, "A0", "B0", "C0", "D0"),
            Row4(2, "A1", "B1", "C1", "D1"),
            Row4(3, "A2", "B2", "C2", "D2"),
            Row4(4, "A3", "B3", "C3", "D3"),
            Row4(5, "A4", "B4", "C4", "D4")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row4(1, "A0", "B0", "C0", "D0"),
            Row4(2, "A1", "B1", "C1", "D1"),
            Row4(3, "INS", "ERT", "ROW", "XX"),
            Row4(4, "A2", "B2", "C2", "D2"),
            Row4(5, "A3", "CHANGED", "C3", "D3"),
            Row4(6, "A4", "B4", "C4", "D4")
        };

        IList<AlignStep> steps = TableRowAligner.AlignRows(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1),
            Step(AlignOp.SkipRight, -1, 2),
            Step(AlignOp.Match, 2, 3),
            Step(AlignOp.Match, 3, 4),
            Step(AlignOp.Match, 4, 5)
        };
        return ExpectSteps("scenario4 table-insert-and-cell-change", steps, expected);
    }

    /// <summary>
    /// 右から行削除 → SkipLeft のあと後続行が再 Match。
    /// </summary>
    static int Scenario5TableDeleteRematch()
    {
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row4(1, "A0", "B0", "C0", "D0"),
            Row4(2, "A1", "B1", "C1", "D1"),
            Row4(3, "A2", "B2", "C2", "D2"),
            Row4(4, "A3", "B3", "C3", "D3"),
            Row4(5, "A4", "B4", "C4", "D4")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row4(1, "A0", "B0", "C0", "D0"),
            Row4(2, "A1", "B1", "C1", "D1"),
            Row4(3, "A3", "B3", "C3", "D3"),
            Row4(4, "A4", "B4", "C4", "D4")
        };

        IList<AlignStep> steps = TableRowAligner.AlignRows(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1),
            Step(AlignOp.SkipLeft, 2, -1),
            Step(AlignOp.Match, 3, 2),
            Step(AlignOp.Match, 4, 3)
        };
        return ExpectSteps("scenario5 table-delete-rematch", steps, expected);
    }

    /// <summary>
    /// 同一メモ行が右で 2 行ずれ、右に余分な loose 行がある。
    /// GetOrBuildLayout の公開 API で、ずれたメモは Match、余分行は SkipRight を確認する。
    /// </summary>
    static int Scenario6ShiftedMemoLayout()
    {
        ContentStreamBuilder.ClearLayoutCache();

        var left = new SheetContent
        {
            Name = "L",
            LooseCells = new List<CellContent>
            {
                Cell(1, 1, "HeaderTitle"),
                Cell(5, 2, "MemoShiftedSameText")
            }
        };
        var right = new SheetContent
        {
            Name = "R",
            LooseCells = new List<CellContent>
            {
                Cell(1, 1, "HeaderTitle"),
                Cell(7, 2, "MemoShiftedSameText"),
                Cell(10, 1, "ExtraLooseOnlyOnRight")
            }
        };

        ContentStreamLayout layout = ContentStreamBuilder.GetOrBuildLayout(left, right);
        IList<ContentStreamPair> pairs = layout != null ? layout.Pairs : null;
        if (pairs == null)
        {
            Console.WriteLine("FAIL scenario6 layout pairs null");
            return 1;
        }

        int fail = 0;
        bool memoMatched = false;
        bool extraSkip = false;
        bool headerMatched = false;
        for (int i = 0; i < pairs.Count; i++)
        {
            ContentStreamPair p = pairs[i];
            if (p == null)
            {
                continue;
            }

            if (p.Op == AlignOp.Match
                && p.Left != null && p.Right != null
                && p.Left.Kind == ContentBlockKind.LooseRow
                && p.Right.Kind == ContentBlockKind.LooseRow
                && LooseText(p.Left) == "MemoShiftedSameText"
                && LooseText(p.Right) == "MemoShiftedSameText"
                && p.Left.Row == 5
                && p.Right.Row == 7)
            {
                memoMatched = true;
            }

            if (p.Op == AlignOp.Match
                && p.Left != null && p.Right != null
                && LooseText(p.Left) == "HeaderTitle"
                && LooseText(p.Right) == "HeaderTitle")
            {
                headerMatched = true;
            }

            if (p.Op == AlignOp.SkipRight
                && p.Right != null
                && LooseText(p.Right) == "ExtraLooseOnlyOnRight")
            {
                extraSkip = true;
            }
        }

        if (!headerMatched)
        {
            Console.WriteLine("FAIL scenario6 header not Match");
            fail++;
        }

        if (!memoMatched)
        {
            Console.WriteLine("FAIL scenario6 shifted memo not paired as Match");
            DumpPairs(pairs);
            fail++;
        }

        if (!extraSkip)
        {
            Console.WriteLine("FAIL scenario6 extra loose row not SkipRight");
            DumpPairs(pairs);
            fail++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario6 shifted-memo-layout");
        }

        return fail;
    }

    /// <summary>
    /// テーブル＋画像＋loose 行。右の Match の間に画像挿入 → 挿入画像は SkipRight、他は Match。
    /// 同一 ContentHash は一致、異なる hash（かつファイル名も異なる）は非一致。
    /// </summary>
    static int Scenario7MixedStreamInsertedImage()
    {
        ContentStreamBuilder.ClearLayoutCache();

        var left = new SheetContent
        {
            Name = "L",
            LooseCells = new List<CellContent>
            {
                Cell(1, 1, "MixedTitle"),
                Cell(20, 1, "MixedFooter")
            },
            Images = new List<EmbeddedImage>
            {
                Img("hash-keep", "keep.png", 3)
            },
            Tables = new List<TableBlock>
            {
                MixedTable("Tmix", 10)
            }
        };
        var right = new SheetContent
        {
            Name = "R",
            LooseCells = new List<CellContent>
            {
                Cell(1, 1, "MixedTitle"),
                Cell(20, 1, "MixedFooter")
            },
            Images = new List<EmbeddedImage>
            {
                Img("hash-keep", "keep.png", 3),
                Img("hash-insert", "insert.png", 6)
            },
            Tables = new List<TableBlock>
            {
                MixedTable("Tmix", 10)
            }
        };

        ContentStreamLayout layout = ContentStreamBuilder.BuildLayout(left, right);
        IList<ContentStreamPair> pairs = layout != null ? layout.Pairs : null;
        if (pairs == null)
        {
            Console.WriteLine("FAIL scenario7 layout pairs null");
            return 1;
        }

        int fail = 0;
        int skipRight = 0;
        int match = 0;
        bool insertSkip = false;
        for (int i = 0; i < pairs.Count; i++)
        {
            ContentStreamPair p = pairs[i];
            if (p == null)
            {
                Console.WriteLine("FAIL scenario7 null pair at " + i);
                fail++;
                continue;
            }

            if (p.Op == AlignOp.Match)
            {
                match++;
            }
            else if (p.Op == AlignOp.SkipRight)
            {
                skipRight++;
                if (p.Right != null
                    && p.Right.Kind == ContentBlockKind.Image
                    && p.Right.Image != null
                    && p.Right.Image.ContentHash == "hash-insert")
                {
                    insertSkip = true;
                }
            }
            else
            {
                Console.WriteLine("FAIL scenario7 unexpected op " + p.Op + " at " + i);
                fail++;
            }
        }

        if (!insertSkip)
        {
            Console.WriteLine("FAIL scenario7 inserted image not SkipRight");
            DumpPairs(pairs);
            fail++;
        }

        if (skipRight != 1)
        {
            Console.WriteLine("FAIL scenario7 expected SkipRight x1 actual=" + skipRight);
            DumpPairs(pairs);
            fail++;
        }

        if (match != pairs.Count - 1)
        {
            Console.WriteLine("FAIL scenario7 expected Match elsewhere match=" + match + " pairs=" + pairs.Count);
            DumpPairs(pairs);
            fail++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario7 mixed-stream-inserted-image pairs=" + pairs.Count);
        }

        return fail;
    }

    /// <summary>
    /// 帯 DP とスモーク内フル DP のステップ列一致。
    /// 2200 前後は (n+1)*(m+1) &gt; 4_000_000 なので Align は帯 DP を使う。
    /// </summary>
    static int Scenario8BandDpEquivalence()
    {
        int fail = 0;
        int caseIndex = 0;

        // 20 ケース: 植え付け完全一致 + ランダム挿入削除
        for (int t = 0; t < 20; t++)
        {
            int seed = 1000 + t * 17;
            int common = 2080 + (t % 9) * 10;
            int insL = (t * 3) % 47;
            int insR = (t * 5) % 53;
            int[] left;
            int[] right;
            PlantExact(common, insL, insR, seed, out left, out right);
            fail += CompareBandToFull(
                caseIndex,
                left,
                right,
                0.5,
                0.4,
                seed,
                common,
                insL,
                insR);
            caseIndex++;
        }

        // 5 ケース: 類似度 {0, 0.6, 0.8, 1.0}、閾値 0.5 の上下
        double[] qualities = { 0.6, 0.8, 1.0, 0.6, 0.8 };
        for (int t = 0; t < 5; t++)
        {
            int seed = 5000 + t * 31;
            int common = 2100 + t * 8;
            int insL = 12 + t * 4;
            int insR = 18 + t * 3;
            int[] leftFam;
            int[] rightFam;
            double[] leftQ;
            double[] rightQ;
            PlantQuality(common, insL, insR, seed, qualities[t], out leftFam, out rightFam, out leftQ, out rightQ);
            fail += CompareBandToFullQuality(
                caseIndex,
                leftFam,
                rightFam,
                leftQ,
                rightQ,
                0.5,
                0.4,
                seed,
                common,
                insL,
                insR,
                qualities[t]);
            caseIndex++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario8 band-dp-equivalence cases=" + caseIndex);
        }

        return fail;
    }

    /// <summary>
    /// 5000x5000 植え付け一致が完了し、ステップ数が妥当であること。時間は表示のみ。
    /// </summary>
    static int Scenario9PerformanceSanity()
    {
        int[] left;
        int[] right;
        PlantExact(5000, 0, 0, 42, out left, out right);

        var sw = Stopwatch.StartNew();
        IList<AlignStep> steps = SequenceAligner.Align(
            left.Length,
            right.Length,
            (i, j) => left[i] == right[j] ? 1.0 : 0.0,
            0.5,
            0.4);
        sw.Stop();

        Console.WriteLine("scenario9 elapsedMs=" + sw.ElapsedMilliseconds + " steps=" + (steps != null ? steps.Count : -1));

        int fail = 0;
        if (steps == null)
        {
            Console.WriteLine("FAIL scenario9 steps null");
            return 1;
        }

        if (steps.Count != 5000)
        {
            Console.WriteLine("FAIL scenario9 expected 5000 Match steps actual=" + steps.Count);
            fail++;
        }
        else
        {
            for (int k = 0; k < steps.Count; k++)
            {
                AlignStep s = steps[k];
                if (s.Op != AlignOp.Match || s.LeftIndex != k || s.RightIndex != k)
                {
                    Console.WriteLine(string.Format(
                        "FAIL scenario9 step[{0}] expected Match L={0} R={0} actual {1} L={2} R={3}",
                        k, s.Op, s.LeftIndex, s.RightIndex));
                    fail++;
                    break;
                }
            }
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario9 performance-sanity");
        }

        return fail;
    }

    /// <summary>
    /// キー列あり: 右で行が 1,2,3,4 → 1,3,2,4 に入れ替わる。
    /// 全 Match、入れ替わった行だけ IsMoved、Skip なし。
    /// キー列なしは従来 AlignRows。順序保存 DP では
    /// Match(0,0), SkipRight(1)=右の「3」, Match(1,2)=左「2」↔右「2」,
    /// SkipLeft(2)=左の「3」, Match(3,3)。
    /// 根拠: 行キー完全一致の類似度 1、SkipCost 0.4。
    /// 経路 A（0-0, 1-2, 3-3 と Skip 2 回）と経路 B（0-0, 2-1, 3-3 と Skip 2 回）は
    /// 同スコア 2.2。バックトラックは末尾 (4,4) から Match を優先するため
    /// 先に Match(3,3) を取り、続いて SkipLeft(2) → Match(1,2) → SkipRight(1) → Match(0,0)
    /// となる（AlignFull の同点規則: Match &gt;= best、SkipRight は SkipLeft より真に大きいときのみ）。
    /// </summary>
    static int Scenario10KeyAlignmentReorder()
    {
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row2(1, "1", "A"),
            Row2(2, "2", "B"),
            Row2(3, "3", "C"),
            Row2(4, "4", "D")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row2(1, "1", "A"),
            Row2(2, "3", "C"),
            Row2(3, "2", "B"),
            Row2(4, "4", "D")
        };

        int[] keys = { 0 };
        IList<AlignStep> keyed = TableRowAligner.AlignRowsByKey(left, right, keys);
        AlignStep[] expectedKeyed =
        {
            StepMoved(AlignOp.Match, 0, 0, false),
            StepMoved(AlignOp.Match, 1, 2, true),
            StepMoved(AlignOp.Match, 2, 1, true),
            StepMoved(AlignOp.Match, 3, 3, false)
        };
        int fail = ExpectStepsMoved("scenario10 key-reorder", keyed, expectedKeyed);

        int skip = 0;
        if (keyed != null)
        {
            for (int i = 0; i < keyed.Count; i++)
            {
                if (keyed[i] != null && keyed[i].Op != AlignOp.Match)
                {
                    skip++;
                }
            }
        }

        if (skip != 0)
        {
            Console.WriteLine("FAIL scenario10 key-reorder expected no Skip actualSkip=" + skip);
            fail++;
        }

        IList<AlignStep> noKey = TableRowAligner.AlignRowsByKey(left, right, null);
        IList<AlignStep> today = TableRowAligner.AlignRows(left, right);
        AlignStep[] expectedNoKey =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.SkipRight, -1, 1),
            Step(AlignOp.Match, 1, 2),
            Step(AlignOp.SkipLeft, 2, -1),
            Step(AlignOp.Match, 3, 3)
        };
        fail += ExpectSteps("scenario10 no-key AlignRowsByKey", noKey, expectedNoKey);
        fail += ExpectSteps("scenario10 no-key AlignRows today", today, expectedNoKey);

        if (fail == 0)
        {
            Console.WriteLine("OK scenario10 key-alignment-reorder");
        }

        return fail;
    }

    /// <summary>
    /// 重複キー + 右挿入行 + 空キー行。
    /// 各左右 index はちょうど 1 回。挿入行は SkipRight。重複キーは出現順で Match。
    /// </summary>
    static int Scenario11KeyAlignmentDuplicatesInsertEmpty()
    {
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row2(1, "A", "v1"),
            Row2(2, "A", "v2"),
            Row2(3, "", "emptyL"),
            Row2(4, "B", "v3")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row2(1, "A", "v1"),
            Row2(2, "NEW", "ins"),
            Row2(3, "A", "v2"),
            Row2(4, "", "emptyR"),
            Row2(5, "B", "v3")
        };

        int[] keys = { 0 };
        IList<AlignStep> steps = TableRowAligner.AlignRowsByKey(left, right, keys);
        int fail = 0;
        if (steps == null)
        {
            Console.WriteLine("FAIL scenario11 steps null");
            return 1;
        }

        fail += ExpectIndexCoverage("scenario11", steps, left.Count, right.Count);

        bool insertSkip = false;
        int firstALeft = -1;
        int firstARight = -1;
        int secondALeft = -1;
        int secondARight = -1;
        for (int i = 0; i < steps.Count; i++)
        {
            AlignStep s = steps[i];
            if (s == null)
            {
                continue;
            }

            if (s.Op == AlignOp.SkipRight && s.RightIndex == 1)
            {
                insertSkip = true;
            }

            if (s.Op == AlignOp.Match && s.LeftIndex == 0)
            {
                firstALeft = s.LeftIndex;
                firstARight = s.RightIndex;
            }

            if (s.Op == AlignOp.Match && s.LeftIndex == 1)
            {
                secondALeft = s.LeftIndex;
                secondARight = s.RightIndex;
            }
        }

        if (!insertSkip)
        {
            Console.WriteLine("FAIL scenario11 inserted row not SkipRight");
            DumpSteps(" actual", steps);
            fail++;
        }

        if (firstARight != 0 || secondARight != 2)
        {
            Console.WriteLine(string.Format(
                "FAIL scenario11 duplicate keys not occurrence order firstR={0} secondR={1} firstL={2} secondL={3}",
                firstARight, secondARight, firstALeft, secondALeft));
            DumpSteps(" actual", steps);
            fail++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario11 key-duplicates-insert-empty");
        }

        return fail;
    }

    /// <summary>
    /// KeyColumns 空（null および空リスト）は AlignRows とステップ単位で一致する。
    /// </summary>
    static int Scenario12EmptyKeyColumnsEqualsAlignRows()
    {
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row4(1, "1", "A", "x", "p"),
            Row4(2, "2", "B", "y", "q"),
            Row4(3, "9", "Z", "z", "r"),
            Row4(4, "3", "C", "w", "s")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row4(1, "1", "A", "x", "p"),
            Row4(2, "INS", "Q", "q", "t"),
            Row4(3, "2", "B", "CHANGED", "q"),
            Row4(4, "3", "C", "w", "s")
        };

        IList<AlignStep> baseline = TableRowAligner.AlignRows(left, right);
        IList<AlignStep> nullKeys = TableRowAligner.AlignRowsByKey(left, right, null);
        IList<AlignStep> emptyKeys = TableRowAligner.AlignRowsByKey(left, right, new int[0]);

        int fail = 0;
        if (!StepsEqual(baseline, nullKeys))
        {
            Console.WriteLine("FAIL scenario12 null KeyColumns != AlignRows");
            DumpSteps(" baseline", baseline);
            DumpSteps(" nullKeys", nullKeys);
            fail++;
        }

        if (!StepsEqual(baseline, emptyKeys))
        {
            Console.WriteLine("FAIL scenario12 empty KeyColumns != AlignRows");
            DumpSteps(" baseline", baseline);
            DumpSteps(" emptyKeys", emptyKeys);
            fail++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario12 empty-keycolumns-equals-alignrows");
        }

        return fail;
    }

    /// <summary>
    /// 事前キャンセル済みトークンで DiffEngine.Compare は OperationCanceledException を投げる。
    /// 存在しないパスでも、検証より先にキャンセルを見るので FileNotFound にはならない。
    /// </summary>
    static int Scenario13PrecancelledCompareThrows()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = new CompareOptions { CancellationToken = cts.Token };
        try
        {
            new DiffEngine().Compare("no-such-left.xlsx", "no-such-right.xlsx", options);
            Console.WriteLine("FAIL scenario13 expected OperationCanceledException");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("OK scenario13 precancelled-compare-throws");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL scenario13 unexpected " + ex.GetType().FullName + ": " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// 比較ルールの正規化・等価判定（空白/大小/数値許容差/空欄=0）と AlignRows への適用。
    /// </summary>
    static int Scenario14CompareRulesNormalization()
    {
        int fail = 0;
        var allOff = new CompareRules();
        var whitespace = new CompareRules { IgnoreWhitespace = true };
        var ignoreCase = new CompareRules { IgnoreCase = true };
        var absolute = new CompareRules { NumericToleranceAbsolute = 0.1 };
        var percent = new CompareRules { NumericTolerancePercent = 1.0 };
        var emptyZero = new CompareRules { EmptyEqualsZero = true };

        // 既定は従来どおり完全一致
        fail += ExpectBool("scenario14 default null", CellTextComparer.AreEqual("1.0", "1", null), false);
        fail += ExpectBool("scenario14 default off", CellTextComparer.AreEqual("1.0", "1", allOff), false);
        fail += ExpectBool("scenario14 default null text", CellTextComparer.AreEqual(null, "", null), true);

        // 空白/大小
        fail += ExpectBool("scenario14 whitespace", CellTextComparer.AreEqual(" a  b\t", "a b", whitespace), true);
        fail += ExpectBool("scenario14 whitespace off", CellTextComparer.AreEqual(" a  b\t", "a b", allOff), false);
        fail += ExpectBool("scenario14 case", CellTextComparer.AreEqual("AbC", "aBc", ignoreCase), true);
        fail += ExpectBool("scenario14 case off", CellTextComparer.AreEqual("AbC", "aBc", allOff), false);

        // 数値許容差
        fail += ExpectBool("scenario14 abs hit", CellTextComparer.AreEqual("1.0", "1.05", absolute), true);
        fail += ExpectBool("scenario14 abs miss", CellTextComparer.AreEqual("1.0", "1.2", absolute), false);
        fail += ExpectBool("scenario14 percent hit", CellTextComparer.AreEqual("100", "101", percent), true);
        fail += ExpectBool("scenario14 percent miss", CellTextComparer.AreEqual("100", "102", percent), false);
        fail += ExpectBool("scenario14 tolerance zero keeps text", CellTextComparer.AreEqual("1.0", "1", emptyZero), false);
        fail += ExpectBool("scenario14 non numeric", CellTextComparer.AreEqual("abc", "abd", absolute), false);

        // 空欄 = 0
        fail += ExpectBool("scenario14 empty zero", CellTextComparer.AreEqual("", "0", emptyZero), true);
        fail += ExpectBool("scenario14 zero empty decimal", CellTextComparer.AreEqual("0.0", "", emptyZero), true);
        fail += ExpectBool("scenario14 negative zero", CellTextComparer.AreEqual("-0", "", emptyZero), true);
        fail += ExpectBool("scenario14 empty one", CellTextComparer.AreEqual("", "1", emptyZero), false);
        fail += ExpectBool("scenario14 zero not negative zero", CellTextComparer.AreEqual("0", "-0", emptyZero), false);
        fail += ExpectBool("scenario14 empty zero off", CellTextComparer.AreEqual("", "0", allOff), false);

        // Normalize / IsDefault
        fail += ExpectBool("scenario14 normalize null", CellTextComparer.Normalize(null, null) == "", true);
        fail += ExpectBool("scenario14 normalize identity", CellTextComparer.Normalize(" A ", null) == " A ", true);
        fail += ExpectBool("scenario14 normalize whitespace", CellTextComparer.Normalize("  A \t B ", whitespace) == "A B", true);
        fail += ExpectBool("scenario14 isdefault null", CellTextComparer.IsDefault(null), true);
        fail += ExpectBool("scenario14 isdefault off", CellTextComparer.IsDefault(allOff), true);
        fail += ExpectBool("scenario14 isdefault on", CellTextComparer.IsDefault(whitespace), false);

        // AlignRows: 空白差だけの行が Match する
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            Row2(1, "A", "x"),
            Row2(2, "B", "y")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            Row2(1, " A ", "x "),
            Row2(2, "B", " y")
        };
        IList<AlignStep> steps = TableRowAligner.AlignRows(left, right, whitespace);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1)
        };
        fail += ExpectSteps("scenario14 whitespace AlignRows", steps, expected);

        IList<AlignStep> defaultSteps = TableRowAligner.AlignRows(left, right);
        if (defaultSteps != null && defaultSteps.Count == 2
            && defaultSteps[0] != null && defaultSteps[0].Op == AlignOp.Match
            && defaultSteps[1] != null && defaultSteps[1].Op == AlignOp.Match)
        {
            Console.WriteLine("FAIL scenario14 default AlignRows should not match whitespace variants");
            fail++;
        }

        if (fail == 0)
        {
            Console.WriteLine("OK scenario14 compare-rules-normalization");
        }

        return fail;
    }

    static int ExpectBool(string name, bool actual, bool expected)
    {
        if (actual == expected)
        {
            return 0;
        }

        Console.WriteLine("FAIL " + name + " expected=" + expected + " actual=" + actual);
        return 1;
    }

    static int CompareBandToFull(
        int caseIndex,
        int[] left,
        int[] right,
        double threshold,
        double skipCost,
        int seed,
        int common,
        int insL,
        int insR)
    {
        Func<int, int, double> sim = (i, j) => left[i] == right[j] ? 1.0 : 0.0;
        long cells = (long)(left.Length + 1) * (right.Length + 1);
        if (cells <= 4000000L)
        {
            Console.WriteLine(string.Format(
                "FAIL scenario8 case={0} cells={1} not above 4_000_000 (band DP would not run)",
                caseIndex, cells));
            return 1;
        }

        IList<AlignStep> actual = SequenceAligner.Align(left.Length, right.Length, sim, threshold, skipCost);
        IList<AlignStep> reference = AlignFullReference(left.Length, right.Length, sim, threshold, skipCost);
        if (!StepsEqual(actual, reference))
        {
            Console.WriteLine(string.Format(
                "FAIL scenario8 case={0} seed={1} common={2} insL={3} insR={4} n={5} m={6} thr={7} skip={8}",
                caseIndex, seed, common, insL, insR, left.Length, right.Length, threshold, skipCost));
            DumpSteps(" actual", actual);
            DumpSteps(" reference", reference);
            return 1;
        }

        return 0;
    }

    static int CompareBandToFullQuality(
        int caseIndex,
        int[] leftFam,
        int[] rightFam,
        double[] leftQ,
        double[] rightQ,
        double threshold,
        double skipCost,
        int seed,
        int common,
        int insL,
        int insR,
        double quality)
    {
        Func<int, int, double> sim = (i, j) =>
        {
            if (leftFam[i] == rightFam[j] && leftFam[i] < 1000000)
            {
                double q = leftQ[i] < rightQ[j] ? leftQ[i] : rightQ[j];
                return q;
            }

            return 0.0;
        };

        long cells = (long)(leftFam.Length + 1) * (rightFam.Length + 1);
        if (cells <= 4000000L)
        {
            Console.WriteLine(string.Format(
                "FAIL scenario8 quality case={0} cells={1} not above 4_000_000 (band DP would not run)",
                caseIndex, cells));
            return 1;
        }

        IList<AlignStep> actual = SequenceAligner.Align(leftFam.Length, rightFam.Length, sim, threshold, skipCost);
        IList<AlignStep> reference = AlignFullReference(leftFam.Length, rightFam.Length, sim, threshold, skipCost);
        if (!StepsEqual(actual, reference))
        {
            Console.WriteLine(string.Format(
                "FAIL scenario8 quality case={0} seed={1} common={2} insL={3} insR={4} n={5} m={6} quality={7} thr={8}",
                caseIndex, seed, common, insL, insR, leftFam.Length, rightFam.Length, quality, threshold));
            DumpSteps(" actual", actual);
            DumpSteps(" reference", reference);
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// 従来フル DP のコピー（漸化式・同点規則はオリジナルと同一）。
    /// </summary>
    static IList<AlignStep> AlignFullReference(
        int n,
        int m,
        Func<int, int, double> similarity,
        double matchThreshold,
        double skipCost)
    {
        var score = new double[n + 1, m + 1];
        var prev = new byte[n + 1, m + 1];

        score[0, 0] = 0.0;
        prev[0, 0] = 0;

        for (int i = 1; i <= n; i++)
        {
            score[i, 0] = -skipCost * i;
            prev[i, 0] = 2;
        }

        for (int j = 1; j <= m; j++)
        {
            score[0, j] = -skipCost * j;
            prev[0, j] = 3;
        }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                double best = score[i - 1, j] - skipCost;
                byte bestOp = 2;

                double skipRightScore = score[i, j - 1] - skipCost;
                if (skipRightScore > best)
                {
                    best = skipRightScore;
                    bestOp = 3;
                }

                double sim = similarity(i - 1, j - 1);
                if (sim >= matchThreshold)
                {
                    double matchScore = score[i - 1, j - 1] + sim;
                    if (matchScore >= best)
                    {
                        best = matchScore;
                        bestOp = 1;
                    }
                }

                score[i, j] = best;
                prev[i, j] = bestOp;
            }
        }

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
                break;
            }
        }

        reverse.Reverse();
        return reverse;
    }

    static void PlantExact(int common, int insL, int insR, int seed, out int[] left, out int[] right)
    {
        var rng = new Random(seed);
        var leftList = new List<int>(common + insL);
        var rightList = new List<int>(common + insR);
        int nextId = 1;
        int extra = 1000000;
        int remainL = insL;
        int remainR = insR;
        for (int k = 0; k < common; k++)
        {
            while (remainL > 0 && rng.NextDouble() < 0.12)
            {
                leftList.Add(extra);
                extra++;
                remainL--;
            }

            while (remainR > 0 && rng.NextDouble() < 0.12)
            {
                rightList.Add(extra);
                extra++;
                remainR--;
            }

            leftList.Add(nextId);
            rightList.Add(nextId);
            nextId++;
        }

        while (remainL > 0)
        {
            leftList.Add(extra);
            extra++;
            remainL--;
        }

        while (remainR > 0)
        {
            rightList.Add(extra);
            extra++;
            remainR--;
        }

        left = leftList.ToArray();
        right = rightList.ToArray();
    }

    static void PlantQuality(
        int common,
        int insL,
        int insR,
        int seed,
        double quality,
        out int[] leftFam,
        out int[] rightFam,
        out double[] leftQ,
        out double[] rightQ)
    {
        int[] left;
        int[] right;
        PlantExact(common, insL, insR, seed, out left, out right);
        leftFam = left;
        rightFam = right;
        leftQ = new double[left.Length];
        rightQ = new double[right.Length];
        var rng = new Random(seed + 91);
        double[] above = { 0.6, 0.8, 1.0 };
        var qualityById = new Dictionary<int, double>();
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] >= 1000000)
            {
                leftQ[i] = 0.0;
            }
            else
            {
                // 植え付け一致の類似度は閾値 0.5 超の 0.6/0.8/1.0
                double q = rng.Next(4) == 0 ? quality : above[rng.Next(above.Length)];
                leftQ[i] = q;
                qualityById[left[i]] = q;
            }
        }

        for (int j = 0; j < right.Length; j++)
        {
            double q;
            if (right[j] < 1000000 && qualityById.TryGetValue(right[j], out q))
            {
                rightQ[j] = q;
            }
            else
            {
                rightQ[j] = 0.0;
            }
        }
    }

    static IList<AlignStep> AlignExact(string[] left, string[] right)
    {
        return SequenceAligner.Align(
            left.Length,
            right.Length,
            (i, j) => string.Equals(left[i], right[j], StringComparison.Ordinal) ? 1.0 : 0.0,
            0.5,
            0.4);
    }

    static int ExpectSteps(string name, IList<AlignStep> actual, AlignStep[] expected)
    {
        if (actual == null)
        {
            Console.WriteLine("FAIL " + name + " steps null");
            return 1;
        }

        if (actual.Count != expected.Length)
        {
            Console.WriteLine("FAIL " + name + " count expected=" + expected.Length + " actual=" + actual.Count);
            DumpSteps(" actual", actual);
            return 1;
        }

        int fail = 0;
        for (int k = 0; k < expected.Length; k++)
        {
            AlignStep a = actual[k];
            AlignStep e = expected[k];
            if (a.Op != e.Op || a.LeftIndex != e.LeftIndex || a.RightIndex != e.RightIndex)
            {
                Console.WriteLine(string.Format(
                    "FAIL {0} [{1}] expected {2} L={3} R={4} actual {5} L={6} R={7}",
                    name, k, e.Op, e.LeftIndex, e.RightIndex, a.Op, a.LeftIndex, a.RightIndex));
                fail++;
            }
        }

        if (fail == 0)
        {
            Console.WriteLine("OK " + name);
        }
        else
        {
            DumpSteps(" actual", actual);
        }

        return fail;
    }

    static int ExpectStepsMoved(string name, IList<AlignStep> actual, AlignStep[] expected)
    {
        int fail = ExpectSteps(name, actual, expected);
        if (actual == null || expected == null || actual.Count != expected.Length)
        {
            return fail == 0 ? 1 : fail;
        }

        for (int k = 0; k < expected.Length; k++)
        {
            if (actual[k] == null || actual[k].IsMoved != expected[k].IsMoved)
            {
                Console.WriteLine(string.Format(
                    "FAIL {0} [{1}] IsMoved expected {2} actual {3}",
                    name,
                    k,
                    expected[k].IsMoved,
                    actual[k] != null && actual[k].IsMoved));
                fail++;
            }
        }

        return fail;
    }

    static int ExpectIndexCoverage(string name, IList<AlignStep> steps, int leftCount, int rightCount)
    {
        var leftSeen = new bool[leftCount];
        var rightSeen = new bool[rightCount];
        int fail = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            AlignStep s = steps[i];
            if (s == null)
            {
                Console.WriteLine("FAIL " + name + " null step at " + i);
                fail++;
                continue;
            }

            if (s.LeftIndex >= 0)
            {
                if (s.LeftIndex >= leftCount || leftSeen[s.LeftIndex])
                {
                    Console.WriteLine("FAIL " + name + " left index " + s.LeftIndex + " duplicate or out of range");
                    fail++;
                }
                else
                {
                    leftSeen[s.LeftIndex] = true;
                }
            }

            if (s.RightIndex >= 0)
            {
                if (s.RightIndex >= rightCount || rightSeen[s.RightIndex])
                {
                    Console.WriteLine("FAIL " + name + " right index " + s.RightIndex + " duplicate or out of range");
                    fail++;
                }
                else
                {
                    rightSeen[s.RightIndex] = true;
                }
            }
        }

        for (int i = 0; i < leftCount; i++)
        {
            if (!leftSeen[i])
            {
                Console.WriteLine("FAIL " + name + " left index " + i + " missing");
                fail++;
            }
        }

        for (int j = 0; j < rightCount; j++)
        {
            if (!rightSeen[j])
            {
                Console.WriteLine("FAIL " + name + " right index " + j + " missing");
                fail++;
            }
        }

        return fail;
    }

    static bool StepsEqual(IList<AlignStep> a, IList<AlignStep> b)
    {
        if (a == null || b == null || a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Op != b[i].Op || a[i].LeftIndex != b[i].LeftIndex || a[i].RightIndex != b[i].RightIndex)
            {
                return false;
            }
        }

        return true;
    }

    static void DumpSteps(string label, IList<AlignStep> steps)
    {
        if (steps == null)
        {
            Console.WriteLine(label + " null");
            return;
        }

        Console.WriteLine(label + " count=" + steps.Count);
        int limit = steps.Count < 40 ? steps.Count : 40;
        for (int k = 0; k < limit; k++)
        {
            AlignStep s = steps[k];
            Console.WriteLine(string.Format("  [{0}] {1} L={2} R={3}", k, s.Op, s.LeftIndex, s.RightIndex));
        }
    }

    static void DumpPairs(IList<ContentStreamPair> pairs)
    {
        if (pairs == null)
        {
            Console.WriteLine(" pairs null");
            return;
        }

        Console.WriteLine(" pairs=" + pairs.Count);
        for (int i = 0; i < pairs.Count; i++)
        {
            ContentStreamPair p = pairs[i];
            if (p == null)
            {
                Console.WriteLine("  [" + i + "] null");
                continue;
            }

            string lk = p.Left == null ? "-" : (p.Left.Kind + ":" + BlockLabel(p.Left));
            string rk = p.Right == null ? "-" : (p.Right.Kind + ":" + BlockLabel(p.Right));
            Console.WriteLine(string.Format("  [{0}] {1} L={2} R={3}", i, p.Op, lk, rk));
        }
    }

    static string BlockLabel(ContentStreamBlock b)
    {
        if (b == null)
        {
            return string.Empty;
        }

        if (b.Kind == ContentBlockKind.LooseRow)
        {
            return "R" + b.Row + ":" + LooseText(b);
        }

        if (b.Kind == ContentBlockKind.Image && b.Image != null)
        {
            return b.Image.ContentHash ?? string.Empty;
        }

        return b.Id ?? string.Empty;
    }

    static string LooseText(ContentStreamBlock b)
    {
        if (b == null || b.Cells == null || b.Cells.Count == 0 || b.Cells[0] == null)
        {
            return string.Empty;
        }

        return b.Cells[0].Text ?? string.Empty;
    }

    static AlignStep Step(AlignOp op, int left, int right)
    {
        return new AlignStep
        {
            Op = op,
            LeftIndex = left,
            RightIndex = right
        };
    }

    static AlignStep StepMoved(AlignOp op, int left, int right, bool moved)
    {
        return new AlignStep
        {
            Op = op,
            LeftIndex = left,
            RightIndex = right,
            IsMoved = moved
        };
    }

    /// <summary>
    /// 説明セルが列ずれし後半の数値だけ変わった行は、削除+追加ではなく
    /// 同一行 Match になる（実ファイル報告の再現）。
    /// </summary>
    static int Scenario15ShiftedDescriptionRowMatch()
    {
        string desc = "【統合・整備層】名寄せ・クレンジング・MDMによる統合処理の開発";
        IList<IList<CellContent>> left = new List<IList<CellContent>>
        {
            WideRow(1, "15", "データレイク", "Snowflake", "Silver層構築（低）", "", "", "", desc, "70", "17.5", "17.5"),
            WideRow(2, "", "データレイク", "Snowflake", "Silver層構築（中）", "", "", "", desc, "100", "25", "50"),
            WideRow(3, "16", "データレイク", "Snowflake", "Gold層構築", "", "", "", "【活用層】BI・生成AI", "20", "5", "10")
        };
        IList<IList<CellContent>> right = new List<IList<CellContent>>
        {
            WideRow(1, "15", "データレイク", "Snowflake", "Silver層構築（低）", "", desc, "35", "8.75", "8.75", "", ""),
            WideRow(2, "", "データレイク", "Snowflake", "Silver層構築（中）", "", desc, "50", "12.5", "25", "", ""),
            WideRow(3, "16", "データレイク", "Snowflake", "Gold層構築", "", "", "", "【活用層】BI・生成AI", "20", "5", "10")
        };

        IList<AlignStep> steps = TableRowAligner.AlignRows(left, right);
        AlignStep[] expected =
        {
            Step(AlignOp.Match, 0, 0),
            Step(AlignOp.Match, 1, 1),
            Step(AlignOp.Match, 2, 2)
        };
        return ExpectSteps("scenario15 shifted-description-row-match", steps, expected);
    }

    static IList<CellContent> WideRow(int row, params string[] texts)
    {
        var cells = new List<CellContent>();
        for (int i = 0; i < texts.Length; i++)
        {
            cells.Add(Cell(row, i + 1, texts[i]));
        }

        return cells;
    }

    static IList<CellContent> Row2(int row, string a, string b)
    {
        return new List<CellContent>
        {
            Cell(row, 1, a),
            Cell(row, 2, b)
        };
    }

    static IList<CellContent> Row4(int row, string a, string b, string c, string d)
    {
        return new List<CellContent>
        {
            Cell(row, 1, a),
            Cell(row, 2, b),
            Cell(row, 3, c),
            Cell(row, 4, d)
        };
    }

    static CellContent Cell(int row, int col, string text)
    {
        return new CellContent
        {
            Address = "R" + row + "C" + col,
            Row = row,
            Column = col,
            Text = text,
            BackgroundArgb = null,
            HasAnyBorder = false
        };
    }

    static EmbeddedImage Img(string hash, string fileName, int row)
    {
        return new EmbeddedImage
        {
            ContentHash = hash,
            FileName = fileName,
            AnchorRow = row,
            AnchorColumn = 1,
            Anchor = new AnchorRect { RowStart = row, RowEnd = row, ColStart = 1, ColEnd = 2 }
        };
    }

    static TableBlock MixedTable(string id, int rowStart)
    {
        return new TableBlock
        {
            Id = id,
            RowStart = rowStart,
            RowEnd = rowStart + 1,
            ColStart = 1,
            ColEnd = 2,
            Rows = new List<IList<CellContent>>
            {
                new List<CellContent> { Cell(rowStart, 1, "H1"), Cell(rowStart, 2, "H2") },
                new List<CellContent> { Cell(rowStart + 1, 1, "V1"), Cell(rowStart + 1, 2, "V2") }
            }
        };
    }
}
