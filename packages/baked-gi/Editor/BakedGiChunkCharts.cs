using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    // What room chunks need of a build (Runtime/BakedGiChunks.cs): each chart's rect in the light texture and an ID of its
    // geometry, the same wherever the chart is listed or packed.
    static class BakedGiChunkCharts {
        internal static List<BakedGiChunks.Chart> Of(BakedGiData data) {
            var texels = data.Charts.Select(_ => new List<string>()).ToArray();
            for (int t = 0; t < data.TexelCount; t++) {
                int first = t * BakedGiData.MaxSamplePoints;
                Vector3Int at = Vector3Int.RoundToInt(data.SamplePositions[first] * 1000f);
                Vector3Int facing = Vector3Int.RoundToInt(data.SampleNormals[first] * 100f);
                texels[data.RecordChart[t]].Add($"{data.TexelCells[t]} {at} {facing}");
            }
            var charts = new List<BakedGiChunks.Chart>();
            for (int c = 0; c < data.Charts.Length; c++) {
                if (texels[c].Count == 0) continue; // Nothing of it is lit.
                BakedGiData.Chart chart = data.Charts[c];
                string key = string.Join(";", texels[c].OrderBy(s => s, StringComparer.Ordinal));
                charts.Add(new BakedGiChunks.Chart {
                    Id = BakedGiBake.Hash(Encoding.UTF8.GetBytes(key)),
                    Rect = new RectInt(chart.AtlasX - BakedGiData.Gutter, chart.AtlasY - BakedGiData.Gutter,
                        chart.Width * chart.ScaleX + 2 * BakedGiData.Gutter, chart.Height * chart.ScaleY + 2 * BakedGiData.Gutter),
                });
            }
            return charts;
        }
    }
}
