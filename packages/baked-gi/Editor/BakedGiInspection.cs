using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Editor {
    // All indices refer to the saved build. A trace cell of -1 means trace the scene, not necessarily exterior.
    sealed class BakedGiInspection {
        internal readonly BakedGiData Data;
        internal readonly bool[] SharedChart;
        internal readonly bool[] MixedDonor;
        internal readonly bool[] Unresolved;
        internal int MixedPixels { get; }
        internal int SharedCount { get; }
        internal int UnresolvedCount { get; }

        internal BakedGiInspection(BakedGiData data) {
            Data = data;
            SharedChart = new bool[data.Charts.Length];
            MixedDonor = new bool[data.TexelCount];
            Unresolved = new bool[data.TexelCount];
            var sites = new HashSet<int>(data.ProbeCell);
            var first = new int[data.Charts.Length];
            Array.Fill(first, -1);
            for (int t = 0; t < data.TexelCount; t++) {
                ushort owner = data.RoomSurfaceIds[t];
                int chart = data.RecordChart[t];
                if (owner != BakedGiData.RoomExterior && (owner == 0 || owner > data.CellNames.Length || !sites.Contains(owner - 1))) {
                    Unresolved[t] = true;
                    UnresolvedCount++;
                }
                if (first[chart] < 0) first[chart] = owner;
                if (first[chart] != owner && !SharedChart[chart]) {
                    SharedChart[chart] = true;
                    SharedCount++;
                }
            }
            // Refine blends up to four samples. PixelRooms chooses a single owner by largest weight.
            for (int i = 0; i < data.Refined.Length; i += BakedGiData.RefinedStride) {
                int firstDonor = -1;
                bool mixed = false;
                for (int k = 0; k < 4; k++) {
                    int t = Donor(i, k);
                    if (t < 0) continue;
                    if (firstDonor < 0) firstDonor = t;
                    if (data.RoomSurfaceIds[t] != data.RoomSurfaceIds[firstDonor]) mixed = true;
                }
                if (!mixed) continue;
                MixedPixels++;
                for (int k = 0; k < 4; k++) {
                    int t = Donor(i, k);
                    if (t >= 0) MixedDonor[t] = true;
                }
            }

            int Donor(int i, int k) => ((data.Refined[i + 5] >> (8 * k)) & 255) == 0
                ? -1 : (int)data.Refined[i + 1 + k];
        }

        internal string Summary => $"{Data.TexelCount:N0} texels · {SharedCount:N0} of {Data.Charts.Length:N0} charts span rooms · " +
            $"{MixedPixels:N0} refined pixels mix rooms · {UnresolvedCount:N0} unresolved assignments";

        internal enum View { Off, Ownership, Charts, Exterior, Conflicts, AtlasDensity, Portals, Source, Door, ShadowMask, StoredVariants }
        View _view;
        BakedGiBake _bake;
        int _choice;
        bool _open = true;
        float[] _values;
        int _picked = -1;
        readonly Dictionary<Color, Vector3[]> _lines = new Dictionary<Color, Vector3[]>();

        internal void Inspector(BakedGiVolume volume, Action repaint) {
            View view = (View)EditorGUILayout.EnumPopup("Inspect geometry", _view);
            bool changed = view != _view;
            if (changed) _choice = 0;
            BakedGiBake bake = null;
            if (view >= View.Source) {
                if (volume.Bake == null || BakedGiBaker.StaleReasons(volume).Count > 0) {
                    EditorGUILayout.HelpBox("Bake the current geometry and lights before inspecting stored lighting.", MessageType.Info);
                    view = View.Off;
                } else {
                    bake = BakedGiBaker.Read(volume.Bake);
                    string Lamp(int i) => $"{i} · {volume.BakedLights[i].name}";
                    string[] options = view switch {
                        View.Source => bake.Layers.Select(l => l.Source == BakedGiBake.Source.Light ? Lamp(l.Index) : $"{l.Source} {l.Index}").ToArray(),
                        View.Door => bake.SwitchNames,
                        View.ShadowMask => bake.MaskLamps.Select(Lamp).ToArray(),
                        _ => null,
                    };
                    EditorGUI.BeginChangeCheck();
                    if (options != null && options.Length == 0) {
                        EditorGUILayout.HelpBox("This bake has no entries for this view.", MessageType.Info);
                        view = View.Off;
                    } else if (options != null) {
                        _choice = EditorGUILayout.Popup("Show", Mathf.Min(_choice, options.Length - 1), options);
                        if (view == View.Source) {
                            int layer = Mathf.Clamp(_choice, 0, bake.Layers.Length - 1);
                            EditorGUILayout.LabelField("Bake time", BakedGiBakeCosts.Describe(BakedGiBakeCosts.Load(volume.Bake),
                                BakedGiBaker.DataHash(volume.Bake), layer), EditorStyles.wordWrappedLabel);
                            var parts = bake.Parts.Where(p => p.Layer == layer).ToArray();
                            EditorGUILayout.LabelField("Stored", $"{parts.Length} rooms, {parts.Sum(p => p.VariantCount)} variants");
                        }
                        if (view != View.Door) _open = EditorGUILayout.Toggle("All doors open", _open);
                    }
                    changed |= EditorGUI.EndChangeCheck();
                }
            }
            if (changed || _bake != bake || view != _view) {
                _bake = bake;
                _view = view;
                _picked = -1;
                _values = view >= View.Source ? Values(Data, bake, view, _choice, _open) : null;
                BuildLines();
                SceneView.RepaintAll();
                repaint();
            }
            if (_view == View.Off) return;
            EditorGUILayout.HelpBox(Summary, MixedPixels + UnresolvedCount > 0 ? MessageType.Warning : MessageType.Info);
            string hint = _view switch {
                View.Conflicts => "Red marks mixed donors or unresolved assignments. Amber marks other samples on shared charts. These are candidates for inspection.",
                View.AtlasDensity => "Blue to red shows increasing atlas pixels per texel.",
                View.Portals => "Arrows show the saved inside and outside assignments.",
                View.Charts => "Each chart has its own color.",
                View.Source => "Peak RGB of the unit response at each texel's atlas origin. Red is the maximum. All doors are open or all closed.",
                View.Door => "Red marks atlas blocks storing lighting or mask variants for this switch.",
                View.ShadowMask => "White is visible and black is shadowed at the atlas sample. All doors are open or all closed.",
                View.StoredVariants => "Red marks the most stored light variants per block. This measures storage, not GPU time.",
                _ => "Exterior samples are white. Interior colors identify room cells.",
            };
            EditorGUILayout.HelpBox(hint + (_view == View.Portals ? "" : " Shift-click a sample in the Scene view."), MessageType.None);
            if (_view == View.Conflicts && _lines.Count > 0 && GUILayout.Button("Next suspect chart")) {
                int current = _picked < 0 ? -1 : Data.RecordChart[_picked];
                int next = -1;
                for (int candidate = 0; candidate < Data.TexelCount; candidate++) {
                    if (!Visible(candidate)) continue;
                    int chartId = Data.RecordChart[candidate];
                    int rank = chartId > current ? chartId : chartId + Data.Charts.Length;
                    if (next < 0 || rank < next || (rank == next && (MixedDonor[candidate] || Unresolved[candidate]))) {
                        next = rank;
                        _picked = candidate;
                    }
                }
                SceneView.RepaintAll();
            }
            if (_picked < 0) return;
            int t = _picked, chart = Data.RecordChart[t];
            BakedGiData.Chart c = Data.Charts[chart];
            MeshRenderer renderer = volume.Receivers[c.Receiver];
            string issue = Unresolved[t] ? (Data.RoomSurfaceIds[t] == 0 || Data.RoomSurfaceIds[t] > Data.CellNames.Length
                ? "Invalid owner ID" : "Missing room probe") : MixedDonor[t] ? "Mixed donor" :
                SharedChart[chart] ? "Shared chart" : "Single owner";
            EditorGUILayout.ObjectField("Receiver", renderer, typeof(MeshRenderer), true);
            EditorGUILayout.LabelField("Room", Owner(t));
            EditorGUILayout.LabelField("Trace", Data.TexelCell[t] < 0 ? "Whole scene" : Cell(Data.TexelCell[t]));
            EditorGUILayout.LabelField("Chart / texel", $"{chart} / {t}   ({c.ScaleX} × {c.ScaleY} pixels)");
            EditorGUILayout.LabelField("Ownership", issue);
            if (_values != null) EditorGUILayout.LabelField("Sample value", _values[t].ToString("G5"));
            if (SceneView.lastActiveSceneView != null && GUILayout.Button("Frame sample")) SceneView.lastActiveSceneView.Frame(new Bounds(Point(t), Vector3.one), false);
        }

        internal static float[] Values(BakedGiData data, BakedGiBake bake, View view, int choice, bool open) {
            var values = new float[data.TexelCount];
            var parts = new Dictionary<int, List<(BakedGiBake.Part part, int offset)>>();
            foreach (var part in bake.Parts) {
                if (view == View.Source && part.Layer != choice) continue;
                if (view == View.Door && !part.Switches.Contains(choice)) continue;
                for (int i = 0; i < part.Blocks.Length; i++) {
                    int index = part.Blocks[i];
                    if (!parts.TryGetValue(index, out var list)) parts[index] = list = new List<(BakedGiBake.Part, int)>();
                    list.Add((part, i * BakedGiBake.BlockPixels));
                }
            }
            var masks = bake.MaskBlocks.ToDictionary(m => m.Block);
            for (int t = 0; t < values.Length; t++) {
                uint pixel = data.TexelPixels[t];
                int x = BakedGiData.PixelX(pixel), y = BakedGiData.PixelY(pixel);
                int block = y / 8 * bake.BlocksWide + x / 8;
                int lane = y % 8 * 8 + x % 8;
                parts.TryGetValue(block, out var list);
                masks.TryGetValue(block, out var mask);
                if (view == View.Door) {
                    values[t] = list != null || (mask != null && mask.Switches.Contains(choice)) ? 1 : 0;
                } else if (view == View.StoredVariants) {
                    values[t] = list?.Sum(entry => entry.part.VariantCount) ?? 0;
                } else if (view == View.Source && list != null) {
                    foreach (var (part, offset) in list) {
                        var pixels = part.Pixels[open ? part.VariantCount - 1 : 0];
                        Vector3 light = BakedGiPacking.Unpack(pixels[offset + lane]);
                        values[t] += Mathf.Max(light.x, Mathf.Max(light.y, light.z));
                    }
                } else if (view == View.ShadowMask && mask != null) {
                    int channel = Array.IndexOf(mask.Lamps, (ushort)(choice + 1));
                    if (channel < 0) continue;
                    int at = (y % 8 * 4 + 3) * BakedGiBake.MaskTileSide + x % 8 * 4 + 3;
                    values[t] = mask.Tiles.Length == 0 ? ((mask.Constant >> (8 * channel)) & 255) / 255f
                        : mask.Tiles[open ? mask.Tiles.Length - 1 : 0][at * 4 + channel] / 255f;
                }
            }
            return values;
        }

        string Cell(int i) => i < 0 ? "Exterior" : i < Data.CellNames.Length ? $"{Data.CellNames[i]} [{i}]" : "Unknown";
        string Owner(int t) => Data.RoomSurfaceIds[t] == BakedGiData.RoomExterior ? "Exterior" :
            Data.RoomSurfaceIds[t] == 0 ? "Unknown" : Cell(Data.RoomSurfaceIds[t] - 1);
        Vector3 Point(int t) => Data.SamplePositions[t * BakedGiData.MaxSamplePoints];

        bool Visible(int t) => Data.TexelSampleCount[t] > 0 && (_view switch {
            View.Exterior => Data.RoomSurfaceIds[t] == BakedGiData.RoomExterior,
            View.Conflicts => MixedDonor[t] || Unresolved[t] || SharedChart[Data.RecordChart[t]],
            _ => true,
        });

        void BuildLines() {
            _lines.Clear();
            if (_view == View.Off || _view == View.Portals) return;
            var groups = new Dictionary<Color, List<Vector3>>();
            float peak = _values == null || _values.Length == 0 ? 1f : Mathf.Max(1e-10f, _values.Max());
            for (int t = 0; t < Data.TexelCount; t++) {
                if (!Visible(t)) continue;
                int id = Data.RecordChart[t];
                BakedGiData.Chart chart = Data.Charts[id];
                int owner = Data.RoomSurfaceIds[t];
                Color color = _view switch {
                    View.ShadowMask => Color.Lerp(Color.black, Color.white, _values[t]),
                    View.Source or View.StoredVariants or View.Door => Color.Lerp(Color.blue, Color.red, Mathf.Round(64 * Mathf.Sqrt(_values[t] / peak)) / 64f),
                    View.Conflicts => MixedDonor[t] || Unresolved[t] ? Color.red : Color.yellow,
                    View.Charts => Tint(id),
                    View.AtlasDensity => Color.Lerp(Color.blue, Color.red, Mathf.Log(chart.ScaleX * chart.ScaleY, 2f) / 10f),
                    _ => owner == BakedGiData.RoomExterior ? Color.white : Tint(owner - 1),
                };
                if (!groups.TryGetValue(color, out var lines)) groups[color] = lines = new List<Vector3>();
                Vector3 p = Point(t);
                lines.Add(p);
                lines.Add(p + Data.SampleNormals[t * BakedGiData.MaxSamplePoints] * (Data.TexelSize * 0.35f));
            }
            foreach (var group in groups) _lines[group.Key] = group.Value.ToArray();

            static Color Tint(int i) => Color.HSVToRGB(Mathf.Repeat(i * 0.618034f, 1f), 0.85f, 1f);
        }

        internal void Draw(BakedGiVolume volume, Action repaint) {
            if (_view == View.Off) return;
            Event e = Event.current;
            if (_view == View.Portals) {
                if (e.type != EventType.Repaint) return;
                if (Data.Layout != null) {
                    using var saved = new Handles.DrawingScope(Color.cyan);
                    foreach (var portal in Data.Layout.Portals) {
                        Handles.DrawWireCube(portal.Bounds.center, portal.Bounds.size);
                        Handles.ArrowHandleCap(0, portal.Bounds.center, Quaternion.LookRotation(portal.Outward), 0.6f, EventType.Repaint);
                        Handles.Label(portal.Bounds.center, $"{Cell(portal.From)} → {Cell(portal.To == Data.Layout.Exterior ? -1 : portal.To)}");
                    }
                    return;
                }
                for (int i = 0; i < Data.Doorways.Length && i < volume.Switches.Count; i++) {
                    var door = volume.Switches[i];
                    if (door == null) continue;
                    var d = Data.Doorways[i];
                    Bounds box = door.ClosedSlab();
                    using var scope = new Handles.DrawingScope(Color.cyan);
                    Handles.DrawWireCube(box.center, box.size);
                    Handles.ArrowHandleCap(0, box.center, Quaternion.LookRotation((Vector3)d.Plane), 0.6f, EventType.Repaint);
                    Handles.Label(box.center, $"{Cell(d.Cell)} → {Cell(d.OtherCell)}");
                }
                return;
            }
            if (e.shift && !e.alt && e.type == EventType.MouseDown && e.button == 0) {
                float best = 12f * 12f;
                _picked = -1;
                for (int t = 0; t < Data.TexelCount; t++) {
                    if (!Visible(t)) continue;
                    Vector3 screen = HandleUtility.WorldToGUIPointWithDepth(Point(t));
                    float distance = ((Vector2)screen - e.mousePosition).sqrMagnitude;
                    if (screen.z > 0 && distance < best) {
                        _picked = t;
                        best = distance;
                    }
                }
                e.Use();
                repaint();
                SceneView.RepaintAll();
            }
            if (e.type != EventType.Repaint) return;
            CompareFunction previous = Handles.zTest;
            try {
                Handles.zTest = CompareFunction.LessEqual;
                foreach (var group in _lines) {
                    using var scope = new Handles.DrawingScope(group.Key);
                    Handles.DrawLines(group.Value);
                }
            } finally {
                Handles.zTest = previous;
            }
            if (_picked >= 0) {
                Vector3 p = Point(_picked);
                Handles.Label(p, $"{Owner(_picked)} · chart {Data.RecordChart[_picked]} · texel {_picked}");
            }
        }
    }
}
