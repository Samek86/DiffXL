using System;
using System.Globalization;
using System.Text;

namespace DiffXL.LOGIC.Diff
{
    /// <summary>
    /// セルテキストの比較ルール正規化・等価判定。
    /// </summary>
    public static class CellTextComparer
    {
        /// <summary>
        /// 比較ルールに従ってテキストを正規化する。
        /// null は空文字。空白無視は Trim と連続空白の 1 個畳み込み、大小無視は ToUpperInvariant。
        /// </summary>
        /// <param name="text">対象テキスト</param>
        /// <param name="rules">比較ルール（null なら無変換）</param>
        /// <returns>正規化後テキスト</returns>
        public static string Normalize(string text, CompareRules rules)
        {
            string value = text ?? string.Empty;
            if (rules == null)
            {
                return value;
            }

            if (rules.IgnoreWhitespace)
            {
                value = CollapseWhitespace(value.Trim());
            }

            if (rules.IgnoreCase)
            {
                value = value.ToUpperInvariant();
            }

            return value;
        }

        /// <summary>
        /// 左右のセルテキストが比較ルール上等しいか。
        /// </summary>
        /// <param name="left">左テキスト</param>
        /// <param name="right">右テキスト</param>
        /// <param name="rules">比較ルール（null なら完全一致）</param>
        /// <returns>等しければ true</returns>
        public static bool AreEqual(string left, string right, CompareRules rules)
        {
            if (IsDefault(rules))
            {
                return string.Equals(
                    left ?? string.Empty,
                    right ?? string.Empty,
                    StringComparison.Ordinal);
            }

            string l = Normalize(left, rules);
            string r = Normalize(right, rules);

            if (rules.EmptyEqualsZero)
            {
                if (l.Length == 0 && IsNumericZero(r))
                {
                    return true;
                }

                if (r.Length == 0 && IsNumericZero(l))
                {
                    return true;
                }
            }

            double a;
            double b;
            bool lNum = TryParsePlainNumber(l, out a);
            bool rNum = TryParsePlainNumber(r, out b);
            if (lNum && rNum
                && (rules.NumericToleranceAbsolute > 0 || rules.NumericTolerancePercent > 0))
            {
                double diff = Math.Abs(a - b);
                if (diff <= rules.NumericToleranceAbsolute)
                {
                    return true;
                }

                if (rules.NumericTolerancePercent > 0)
                {
                    double max = Math.Max(Math.Abs(a), Math.Abs(b));
                    if (diff <= max * rules.NumericTolerancePercent / 100.0)
                    {
                        return true;
                    }
                }

                // 数値として許容差外なら、正規化テキストが同一の場合だけ等しい
                return string.Equals(l, r, StringComparison.Ordinal);
            }

            return string.Equals(l, r, StringComparison.Ordinal);
        }

        /// <summary>
        /// ルールが null または全項目が既定（無効）なら true。
        /// </summary>
        /// <param name="rules">比較ルール</param>
        /// <returns>既定なら true</returns>
        public static bool IsDefault(CompareRules rules)
        {
            return rules == null
                || (!rules.IgnoreWhitespace
                    && !rules.IgnoreCase
                    && rules.NumericToleranceAbsolute <= 0
                    && rules.NumericTolerancePercent <= 0
                    && !rules.EmptyEqualsZero);
        }

        /// <summary>
        /// 空白を Trim し、連続する空白文字を 1 個の半角空白へ畳み込む。
        /// </summary>
        private static string CollapseWhitespace(string value)
        {
            if (value.Length == 0)
            {
                return value;
            }

            var sb = new StringBuilder(value.Length);
            bool inSpace = false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (!inSpace)
                    {
                        sb.Append(' ');
                        inSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    inSpace = false;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 空文字でなく、単純数値として 0 なら true。
        /// </summary>
        private static bool IsNumericZero(string text)
        {
            double value;
            return text.Length > 0
                && TryParsePlainNumber(text, out value)
                && value == 0.0;
        }

        /// <summary>
        /// 符号・小数点のみの単純な数値として解析する（桁区切り・%・空白は不可）。
        /// </summary>
        private static bool TryParsePlainNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            return double.TryParse(text, style, CultureInfo.InvariantCulture, out value);
        }
    }
}