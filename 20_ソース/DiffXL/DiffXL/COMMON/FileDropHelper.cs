using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace DiffXL.COMMON
{
    /// <summary>
    /// ドラッグ＆ドロップされたファイルから .xlsx だけを取り出す共通ヘルパー。
    /// </summary>
    public static class FileDropHelper
    {
        /// <summary>
        /// ドロップデータ内の .xlsx ファイルパス一覧（ドロップ順）。無ければ空。
        /// </summary>
        public static List<string> GetDroppedXlsx(DragEventArgs e)
        {
            var result = new List<string>();
            if (e == null || e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return result;
            }

            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null)
            {
                return result;
            }

            foreach (string path in paths)
            {
                if (!string.IsNullOrEmpty(path)
                    && string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(path))
                {
                    result.Add(path);
                }
            }

            return result;
        }

        /// <summary>
        /// DragOver の共通処理。.xlsx が含まれれば Copy、無ければ None。
        /// </summary>
        public static void HandleDragOver(DragEventArgs e)
        {
            if (e == null)
            {
                return;
            }

            e.Effects = GetDroppedXlsx(e).Count > 0
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }
    }
}
