using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// <see cref="RoomGenerator"/> in a window: a list of box rooms with their openings, made into meshes by
    /// <b>Generate</b>. The list stays with the window while it is open.
    /// </summary>
    public sealed class RoomGeneratorWindow : EditorWindow {
        [SerializeField, Tooltip("Where the rooms are made; the scene's root when empty. Positions are in its space.")]
        Transform _parent;
        [SerializeField, Tooltip("A project folder to save the meshes in, such as Assets/Rooms; the scene keeps them when empty.")]
        string _meshFolder = "";
        [SerializeField, Min(0f), Tooltip("Space between faces in the light map UVs (UV1), in metres of surface.")]
        float _chartGap = RoomGenerator.DefaultChartGap;
        [SerializeField] List<RoomGenerator.Room> _rooms = new List<RoomGenerator.Room> { new RoomGenerator.Room { Name = "Room 1" } };
        Vector2 _scroll;

        [MenuItem("Window/Acurati Starter Kit/Room Generator")]
        static void Open() => GetWindow<RoomGeneratorWindow>("Room Generator");

        void OnGUI() {
            EditorGUILayout.HelpBox("Each room gets its own floor, walls and ceiling as plain meshes. Rooms side by side stand " +
                "both walls' thicknesses apart: walls back to back are joined, and an opening in one is cut through both. " +
                "Generate replaces rooms of the same name.", MessageType.None);
            var serialized = new SerializedObject(this);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.PropertyField(serialized.FindProperty(nameof(_parent)));
            EditorGUILayout.PropertyField(serialized.FindProperty(nameof(_meshFolder)));
            EditorGUILayout.PropertyField(serialized.FindProperty(nameof(_chartGap)));
            EditorGUILayout.PropertyField(serialized.FindProperty(nameof(_rooms)), true);
            serialized.ApplyModifiedProperties();
            EditorGUILayout.EndScrollView();

            using (new EditorGUILayout.HorizontalScope()) {
                if (GUILayout.Button(new GUIContent("Add Room East",
                        "A room beside the last one, to its east, with a doorway into it."))) {
                    AddRoomEast();
                }
                if (GUILayout.Button("Generate")) {
                    Generate();
                }
            }
        }

        void AddRoomEast() {
            Undo.RecordObject(this, "Add Room");
            var room = new RoomGenerator.Room { Name = $"Room {_rooms.Count + 1}" };
            if (_rooms.Count > 0) {
                RoomGenerator.Room last = _rooms[_rooms.Count - 1];
                room.Position = last.Position + Vector3.right * ((last.Size.x + room.Size.x) * 0.5f + last.Wall + room.Wall);
                room.Wall = last.Wall;
                room.Floor = last.Floor;
                room.Ceiling = last.Ceiling;
                room.FloorMaterial = last.FloorMaterial;
                room.WallMaterial = last.WallMaterial;
                room.CeilingMaterial = last.CeilingMaterial;
                room.Openings.Add(RoomGenerator.Opening.Door(RoomGenerator.Side.West));
            }
            _rooms.Add(room);
        }

        void Generate() {
            try {
                GameObject[] made = RoomGenerator.Generate(_rooms, _parent, string.IsNullOrWhiteSpace(_meshFolder) ? null : _meshFolder, _chartGap);
                Selection.objects = made;
            } catch (InvalidOperationException e) {
                EditorUtility.DisplayDialog("Room Generator", e.Message, "OK");
            }
        }
    }
}
