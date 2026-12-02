using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// Builds test geometry in the active scene (EditMode tests run in an untitled one) and destroys it after each test:
    /// static boxes from Unity's cube, whose UV1 has a chart per face, and a volume around them.
    /// </summary>
    abstract class TracedGiTestScene {
        readonly List<Object> _created = new List<Object>();

        readonly List<Light> _switchedOff = new List<Light>();

        // The scene a test runs in may hold lights of its own (a new scene's default directional light): off during each
        // test, so only the lights a test makes light anything, and on again afterwards.
        [SetUp]
        public void SwitchOffOtherLights() {
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)) {
                if (light.enabled) {
                    light.enabled = false;
                    _switchedOff.Add(light);
                }
            }
        }

        [TearDown]
        public void DestroyCreated() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            foreach (Light light in _switchedOff) {
                if (light != null) {
                    light.enabled = true;
                }
            }
            _switchedOff.Clear();
        }

        /// <summary>Destroys the object after the test.</summary>
        protected T Track<T>(T created) where T : Object {
            _created.Add(created);
            return created;
        }

        /// <summary>A static box (Contribute Global Illumination) of URP Lit in the colour given, without a collider.</summary>
        protected GameObject Box(string name, Vector3 centre, Vector3 size, Color? colour = null, PrimitiveType shape = PrimitiveType.Cube) {
            GameObject box = Track(GameObject.CreatePrimitive(shape));
            box.name = name;
            box.transform.position = centre;
            box.transform.localScale = size;
            Object.DestroyImmediate(box.GetComponent<Collider>());
            GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI);
            Material material = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            material.SetColor("_BaseColor", colour ?? Color.gray);
            box.GetComponent<MeshRenderer>().sharedMaterial = material;
            return box;
        }

        /// <summary>An inactive volume at the origin, so it neither loads nor binds anything until a test enables it.</summary>
        protected TracedGiVolume Volume(Vector3 size) {
            GameObject go = Track(new GameObject("Traced GI Volume"));
            go.SetActive(false);
            var volume = go.AddComponent<TracedGiVolume>();
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = size;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return volume;
        }

        /// <summary>Two closed rooms side by side, sharing a wall, on one floor slab: walls 10 cm thick, 2.5 m tall.</summary>
        protected void TwoRooms() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 4f));
            Box("Ceiling", new Vector3(0f, 2.55f, 0f), new Vector3(8.2f, 0.1f, 4.2f));
            Box("North", new Vector3(0f, 1.2f, 2.05f), new Vector3(8.2f, 2.6f, 0.1f));
            Box("South", new Vector3(0f, 1.2f, -2.05f), new Vector3(8.2f, 2.6f, 0.1f));
            Box("West", new Vector3(-4.05f, 1.2f, 0f), new Vector3(0.1f, 2.6f, 4f));
            Box("East", new Vector3(4.05f, 1.2f, 0f), new Vector3(0.1f, 2.6f, 4f));
            Box("Middle", new Vector3(0.37f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f));
        }

        /// <summary>As <see cref="TwoRooms"/>, the middle wall with a doorway 1 m wide and 2 m high (z -0.5 to 0.5).</summary>
        protected void TwoRoomsWithADoor() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 4f));
            Box("Ceiling", new Vector3(0f, 2.55f, 0f), new Vector3(8.2f, 0.1f, 4.2f));
            Box("North", new Vector3(0f, 1.2f, 2.05f), new Vector3(8.2f, 2.6f, 0.1f));
            Box("South", new Vector3(0f, 1.2f, -2.05f), new Vector3(8.2f, 2.6f, 0.1f));
            Box("West", new Vector3(-4.05f, 1.2f, 0f), new Vector3(0.1f, 2.6f, 4f));
            Box("East", new Vector3(4.05f, 1.2f, 0f), new Vector3(0.1f, 2.6f, 4f));
            Box("Middle north", new Vector3(0.37f, 1.25f, 1.25f), new Vector3(0.1f, 2.5f, 1.5f));
            Box("Middle south", new Vector3(0.37f, 1.25f, -1.25f), new Vector3(0.1f, 2.5f, 1.5f));
            Box("Lintel", new Vector3(0.37f, 2.25f, 0f), new Vector3(0.1f, 0.5f, 1f));
        }
    }
}
