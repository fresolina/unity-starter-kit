using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// What the last bake of a volume on this machine took, per source, kept under Library beside the preview. The times are
    /// keyed by the bake file's hash, and a source by its layer in that bake.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class BakedGiBakeCosts {
        [Serializable]
        internal sealed class Source {
            /// <summary>The passes that traced this source, and their whole time.</summary>
            public int Passes;
            public double Seconds;
            /// <summary>Each of those passes' time divided by the sources it traced together.</summary>
            public double Share;
            /// <summary>The most sources any of those passes traced.</summary>
            public int Together;
        }

        [Serializable]
        internal sealed class Record {
            public ulong Bake;
            public double Seconds;
            public Source[] Sources;
        }

        static Record s_loaded;
        static string s_loadedPath;

        static string PathOf(TextAsset bake) =>
            $"Library/BakedGI/{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(bake))}.times.json";

        internal static Record Of(BakedGiBakeTimes times, ulong bake, int layers) {
            var record = new Record { Bake = bake, Seconds = times.Total, Sources = new Source[layers] };
            for (int layer = 0; layer < layers; layer++) {
                var source = record.Sources[layer] = new Source();
                foreach (BakedGiBakeTimes.Pass pass in times.Passes) {
                    if (!pass.Sources.Contains(layer)) {
                        continue;
                    }
                    double seconds = pass.Stages.Values.Sum();
                    source.Passes++;
                    source.Seconds += seconds;
                    source.Share += seconds / pass.Sources.Length;
                    source.Together = Math.Max(source.Together, pass.Sources.Length);
                }
            }
            return record;
        }

        // Losing the times must not fail a bake that is already saved.
        internal static void Save(TextAsset bake, BakedGiBakeTimes times, int layers) {
            string path = PathOf(bake);
            s_loadedPath = null;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonUtility.ToJson(Of(times, BakedGiBaker.DataHash(bake), layers)));
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                Debug.LogWarning($"Baked GI could not keep the bake's times in {path}. {e.Message}");
            }
        }

        /// <summary>The times kept for a bake asset, whichever bake they are of; null when there are none.</summary>
        internal static Record Load(TextAsset bake) {
            string path = PathOf(bake);
            if (path != s_loadedPath) {
                s_loadedPath = path;
                try {
                    s_loaded = File.Exists(path) ? JsonUtility.FromJson<Record>(File.ReadAllText(path)) : null;
                } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) {
                    s_loaded = null;
                }
            }
            return s_loaded;
        }

        /// <summary>The whole bake's time, or why there is none.</summary>
        internal static string Total(Record record, ulong bake) =>
            Unusable(record, bake) ?? string.Format(CultureInfo.InvariantCulture, "{0:F1} s", record.Seconds);

        /// <summary>One source's time, or why there is none.</summary>
        internal static string Describe(Record record, ulong bake, int layer) {
            string unusable = Unusable(record, bake);
            if (unusable != null) {
                return unusable;
            }
            if (record.Sources == null || layer >= record.Sources.Length || record.Sources[layer].Passes == 0) {
                return "not recorded for this source";
            }
            Source source = record.Sources[layer];
            string passes = source.Passes == 1 ? "1 pass" : $"{source.Passes} passes";
            return source.Together == 1
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1} s in {1}", source.Seconds, passes)
                : string.Format(CultureInfo.InvariantCulture, "{0:F1} s in {1} shared by up to {2} sources; even share {3:F1} s",
                    source.Seconds, passes, source.Together, source.Share);
        }

        static string Unusable(Record record, ulong bake) =>
            record == null ? "unavailable: bake on this machine to measure it"
            : record.Bake != bake ? "stale: measured for another bake" : null;
    }
}
