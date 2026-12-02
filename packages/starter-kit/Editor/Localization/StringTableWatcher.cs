using System;
using System.Linq;
using UnityEditor;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Reads the string tables again when a CSV file is imported, so a table edited in a spreadsheet
    /// or text editor shows in the Inspector and the game without restarting the Editor.
    /// </summary>
    class StringTableWatcher : AssetPostprocessor {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) {
            if (imported.Concat(deleted).Any(path => path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))) {
                Localization.NotifyTablesChanged();
            }
        }
    }
}
