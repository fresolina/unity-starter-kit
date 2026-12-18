using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Builds scenes for the tests in code: slabs of the built-in cube with generated lightmap UVs, rooms, openings and a
    /// volume, all destroyed again on <see cref="Dispose"/>.
    /// </summary>
    sealed class TestScene : IDisposable {
        readonly List<Object> _created = new List<Object>();

        public TexelLinkedGiVolume Volume { get; private set; }

        /// <summary>A material of Texel Linked GI/Lit with a grey albedo and emission, as the bake reads them.</summary>
        public Material Material(float albedo, float emission = 0f) {
            var material = new Material(Shader.Find("Texel Linked GI/Lit"));
            _created.Add(material);
            material.SetColor("_BaseColor", Stored(albedo));
            if (emission > 0f) {
                material.SetColor("_EmissionColor", Stored(emission));
                material.EnableKeyword("_EMISSION");
            }
            return material;
        }

        /// <summary>A static box of the given size, centred at the position.</summary>
        public GameObject Slab(Vector3 position, Vector3 size, Material material) {
            var go = new GameObject("Slab");
            _created.Add(go);
            go.transform.position = position;
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Vector3[] corners = cube.vertices;
            for (int i = 0; i < corners.Length; i++) {
                corners[i] = Vector3.Scale(corners[i], size);
            }
            var mesh = new Mesh { vertices = corners, normals = cube.normals, uv = cube.uv, triangles = cube.triangles };
            UnwrapParam.SetDefaults(out UnwrapParam settings);
            settings.packMargin = 0.1f;
            Unwrapping.GenerateSecondaryUVSet(mesh, settings);
            mesh.RecalculateBounds();
            _created.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
            return go;
        }

        public void Room(string name, Vector3 position, Vector3 size) {
            var go = new GameObject(name);
            _created.Add(go);
            go.transform.position = position;
            go.AddComponent<TexelLinkedGiRoom>().SetBox(Vector3.zero, size);
        }

        /// <summary>An opening whose bottom edge's middle is at the position, facing along outward.</summary>
        public TexelLinkedGiOpening Opening(Vector3 bottom, Vector3 outward, Vector2 size, float depth, bool door = false) {
            var go = new GameObject(door ? "Door" : "Opening");
            _created.Add(go);
            go.transform.position = bottom;
            TexelLinkedGiOpening opening = go.AddComponent<TexelLinkedGiOpening>();
            opening.Kind = door ? TexelLinkedGiOpening.OpeningKind.Door : TexelLinkedGiOpening.OpeningKind.Opening;
            opening.Set(Vector3.zero, outward, size, depth);
            return opening;
        }

        /// <summary>A door's leaf: a box of the given size centred at the position, not static, so the bake leaves it out.</summary>
        public MeshRenderer Leaf(Vector3 position, Vector3 size, Material material) {
            var go = new GameObject("Leaf");
            _created.Add(go);
            go.transform.position = position;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }

        public TexelLinkedGiVolume MakeVolume(Vector3 position, Vector3 size, float texelSize = 0.25f, int rays = 512, float exteriorTexelSize = 1f) {
            var go = new GameObject("Texel Linked GI Volume");
            _created.Add(go);
            go.transform.position = position;
            Volume = go.AddComponent<TexelLinkedGiVolume>();
            var serialized = new SerializedObject(Volume);
            serialized.FindProperty("_size").vector3Value = size;
            serialized.FindProperty("_texelSize").floatValue = texelSize;
            serialized.FindProperty("_exteriorTexelSize").floatValue = exteriorTexelSize;
            serialized.FindProperty("_raysPerTexel").intValue = rays;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return Volume;
        }

        /// <summary>
        /// Two rooms 2 m inside around a centre, west and east of a 0.1 m wall at x = 0 with a doorway 0.8 m wide and 1.8 m
        /// high, a door, every other side closed; the floor's top is at the centre's height.
        /// </summary>
        public TexelLinkedGiOpening TwoRooms(Vector3 centre, Material material) {
            Slab(centre + new Vector3(0f, -0.05f, 0f), new Vector3(4.3f, 0.1f, 2.2f), material);
            Slab(centre + new Vector3(0f, 2.05f, 0f), new Vector3(4.3f, 0.1f, 2.2f), material);
            Slab(centre + new Vector3(-2.1f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f), material);
            Slab(centre + new Vector3(2.1f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f), material);
            Slab(centre + new Vector3(0f, 1f, -1.05f), new Vector3(4.3f, 2f, 0.1f), material);
            Slab(centre + new Vector3(0f, 1f, 1.05f), new Vector3(4.3f, 2f, 0.1f), material);
            Slab(centre + new Vector3(0f, 1f, -0.7f), new Vector3(0.1f, 2f, 0.6f), material);
            Slab(centre + new Vector3(0f, 1f, 0.7f), new Vector3(0.1f, 2f, 0.6f), material);
            Slab(centre + new Vector3(0f, 1.9f, 0f), new Vector3(0.1f, 0.2f, 0.8f), material);
            Room("West", centre + new Vector3(-1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Room("East", centre + new Vector3(1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
            TexelLinkedGiOpening door = Opening(centre, Vector3.right, new Vector2(0.8f, 1.8f), 0.1f, door: true);
            MakeVolume(centre + new Vector3(0f, 1f, 0f), new Vector3(6f, 4f, 4f));
            return door;
        }

        public void Dispose() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
        }

        // The colour a material stores for a grey the shader (and so the bake) reads as the value: in a linear project
        // Unity converts material colours from gamma, in a gamma one it doesn't.
        static Color Stored(float value) {
            var colour = new Color(value, value, value);
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.gamma : colour;
        }
    }
}
