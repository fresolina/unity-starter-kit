using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.TestTools;

namespace Lotec.StarterKit.Tests {
    public class SaveGameTests {
        enum Mood { Calm, Angry }
        // The same names in another order, as after members were inserted or moved.
        enum MoodReordered { Angry, Sleepy, Calm }

        [Serializable]
        struct Stack {
            public string item;
            public int count;
        }

        [Serializable]
        class Quest {
            public string name;
            public List<string> steps = new();
        }

        class BaseState {
            [Saved] int _visits;

            public int Visits { get => _visits; set => _visits = value; }
        }

        class State : BaseState {
            [Saved] bool _open;
            [Saved, FormerlySerializedAs("_label")] string _title;
            [field: Saved] public float Speed { get; set; }
            int _notSaved;

            public bool Open { get => _open; set => _open = value; }
            public string Title { get => _title; set => _title = value; }
            public int NotSaved { get => _notSaved; set => _notSaved = value; }
        }

        GameObject _root;
        ISaveStorage _previousStorage;

        [SetUp]
        public void SetUp() {
            // A unique root, so ids do not depend on what else the open scene holds.
            _root = new GameObject("Save Tests " + Guid.NewGuid().ToString("N"));
            _previousStorage = SaveGame.Storage;
            SaveGame.Storage = new MemorySaveStorage();
        }

        [TearDown]
        public void TearDown() {
            SaveGame.Storage = _previousStorage;
            UnityEngine.Object.DestroyImmediate(_root);
        }

        GameObject Child(string name, GameObject parent = null) {
            var go = new GameObject(name);
            go.transform.SetParent((parent != null ? parent : _root).transform, false);
            return go;
        }

        SceneSaveables Register() {
            var scene = new SceneSaveables("Test");
            scene.Add(_root);
            return scene;
        }

        static ObjectState StateOf(SceneState scene, string id) => scene.objects.Find(o => o.id == id);

        static List<string> ChildrenOf(ObjectState state) {
            PartState part = state.parts.Find(p => p.type == typeof(SaveChildrenActive).FullName);
            return part.fields.ConvertAll(f => f.name);
        }

        // Ids

        [Test]
        public void IdIsThePathInTheSceneWithRepeatedNamesNumbered() {
            GameObject level = Child("Level");
            Saveable lamp = Child("Lamp", Child("Room", level)).AddComponent<Saveable>();
            Saveable first = Child("Crate", level).AddComponent<Saveable>();
            Saveable second = Child("Crate", level).AddComponent<Saveable>();

            Assert.That(lamp.Id, Is.EqualTo(_root.name + "/Level/Room/Lamp"));
            Assert.That(first.Id, Is.EqualTo(_root.name + "/Level/Crate"));
            Assert.That(second.Id, Is.EqualTo(_root.name + "/Level/Crate#2"));
        }

        [Test]
        public void TypedIdWinsAndARepeatedOneIsNumbered() {
            Saveable a = Child("A").AddComponent<Saveable>();
            Saveable b = Child("B").AddComponent<Saveable>();
            SetId(a, "chest");
            SetId(b, "chest");

            LogAssert.Expect(LogType.Warning, new Regex("saved as 'chest'.*'chest#2'"));
            SceneSaveables scene = Register();

            Assert.That(a.Id, Is.EqualTo("chest"));
            Assert.That(b.Id, Is.EqualTo("chest#2"));
            Assert.That(scene.Find("chest#2"), Is.SameAs(b));
        }

        [Test]
        public void IdIsFixedWhenTheSceneIsListed() {
            GameObject room = Child("Room");
            Saveable candle = Child("Candle", room).AddComponent<Saveable>();
            SceneSaveables scene = Register();

            // Picked up: held items move under the player.
            candle.transform.SetParent(Child("Hold Anchor").transform, true);

            Assert.That(candle.Id, Is.EqualTo(_root.name + "/Room/Candle"));
            Assert.That(scene.Capture().objects[0].id, Is.EqualTo(_root.name + "/Room/Candle"));
        }

        // What a Saveable saves

        [Test]
        public void ChildrenOnOffAndPositionComeBack() {
            GameObject lamp = Child("Lamp");
            lamp.AddComponent<Saveable>();
            GameObject light = Child("Light", lamp);
            Child("Model", lamp);
            SceneSaveables scene = Register();

            light.SetActive(false);
            lamp.transform.SetPositionAndRotation(new Vector3(1f, 2f, 3f), Quaternion.Euler(0f, 90f, 0f));
            SceneState saved = scene.Capture();

            light.SetActive(true);
            lamp.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            scene.Apply(saved);

            Assert.That(light.activeSelf, Is.False);
            Assert.That(lamp.transform.position, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(Quaternion.Angle(lamp.transform.rotation, Quaternion.Euler(0f, 90f, 0f)), Is.LessThan(0.01f));
        }

        [Test]
        public void PartsLeftOutAreNotSaved() {
            GameObject player = Child("Player");
            var saveable = player.AddComponent<Saveable>();
            saveable.Parts.Clear();
            saveable.Parts.Add(new SaveFields());
            GameObject rig = Child("Flat Rig", player);
            SceneSaveables scene = Register();

            ObjectState state = scene.Capture().objects[0];
            Assert.That(state.parts.Count, Is.EqualTo(1));

            rig.SetActive(false);
            player.transform.position = Vector3.one;
            scene.Apply(new SceneState { name = "Test", objects = { state } });
            Assert.That(rig.activeSelf, Is.False, "The switcher decides which rig is on, not the save.");
            Assert.That(player.transform.position, Is.EqualTo(Vector3.one));
        }

        [Test]
        public void OnlyTheListedChildrenAreSaved() {
            GameObject stove = Child("Stove");
            var saveable = stove.AddComponent<Saveable>();
            GameObject fire = Child("Fire", stove);
            GameObject smoke = Child("Smoke", stove);
            saveable.Parts.Clear();
            saveable.Parts.Add(new SaveChildrenActive { Only = { fire } });
            SceneSaveables scene = Register();

            fire.SetActive(false);
            smoke.SetActive(false);
            SceneState saved = scene.Capture();
            fire.SetActive(true);
            smoke.SetActive(true);
            scene.Apply(saved);

            Assert.That(fire.activeSelf, Is.False);
            Assert.That(smoke.activeSelf, Is.True, "Not listed, so not saved.");
        }

        [Test]
        public void LocalPositionFollowsTheParent() {
            GameObject shelf = Child("Shelf");
            GameObject book = Child("Book", shelf);
            var saveable = book.AddComponent<Saveable>();
            saveable.Parts.Clear();
            saveable.Parts.Add(new SavePosition { Local = true });
            book.transform.localPosition = new Vector3(0f, 1f, 0f);
            SceneSaveables scene = Register();

            SceneState saved = scene.Capture();
            shelf.transform.position = new Vector3(5f, 0f, 0f);
            book.transform.localPosition = Vector3.zero;
            scene.Apply(saved);

            Assert.That(book.transform.localPosition, Is.EqualTo(new Vector3(0f, 1f, 0f)));
            Assert.That(book.transform.position, Is.EqualTo(new Vector3(5f, 1f, 0f)));
        }

        [Test]
        public void SaveWithoutAPartLoadsWhatItHas() {
            GameObject lamp = Child("Lamp");
            lamp.AddComponent<Saveable>();
            GameObject light = Child("Light", lamp);
            SceneSaveables scene = Register();

            // An older save, made before the lamp had parts: only whether it exists and is on.
            light.SetActive(false);
            scene.Apply(new SceneState { name = "Test", objects = { new ObjectState { id = _root.name + "/Lamp" } } });

            Assert.That(lamp.activeSelf, Is.True);
            Assert.That(light.activeSelf, Is.False, "Nothing saved for the children: the scene's state stays.");
        }

        [Test]
        public void ObjectItselfComesBackSwitchedOff() {
            GameObject key = Child("Key");
            key.AddComponent<Saveable>();
            SceneSaveables scene = Register();

            key.SetActive(false);
            SceneState saved = scene.Capture();
            key.SetActive(true);
            scene.Apply(saved);

            Assert.That(key.activeSelf, Is.False);
        }

        [Test]
        public void NestedSaveableSavesItself() {
            GameObject table = Child("Table");
            table.AddComponent<Saveable>();
            GameObject candle = Child("Candle", table);
            candle.AddComponent<Saveable>();
            Child("Flame", candle);
            SceneSaveables scene = Register();

            SceneState saved = scene.Capture();

            Assert.That(scene.Count, Is.EqualTo(2));
            Assert.That(ChildrenOf(StateOf(saved, _root.name + "/Table")), Is.Empty);
            Assert.That(ChildrenOf(StateOf(saved, _root.name + "/Table/Candle")), Is.EqualTo(new[] { "Flame" }));
        }

        [Test]
        public void DestroyedObjectStaysDestroyed() {
            Child("Key").AddComponent<Saveable>();
            Child("Door").AddComponent<Saveable>();
            SceneSaveables scene = Register();

            // The key was used up.
            UnityEngine.Object.DestroyImmediate(_root.transform.Find("Key").gameObject);
            SceneState saved = scene.Capture();
            Assert.That(StateOf(saved, _root.name + "/Key").destroyed, Is.True);

            // Next time the game runs, the level has its key again until the save is applied.
            Child("Key").AddComponent<Saveable>();
            SceneSaveables fresh = Register();
            fresh.Apply(saved);

            Assert.That(_root.transform.Find("Key"), Is.Null);
            Assert.That(_root.transform.Find("Door"), Is.Not.Null);
        }

        [Test]
        public void DisabledSaveableIsLeftOut() {
            Child("Crate").AddComponent<Saveable>().enabled = false;
            Assert.That(Register().Capture().objects, Is.Empty);
        }

        [Test]
        public void SavedFieldsOfComponentsComeBack() {
            // PlayerSaveState keeps the player's spot in saved fields; with no rig, the object's.
            GameObject player = Child("Player");
            player.AddComponent<PlayerSaveState>();
            player.transform.position = new Vector3(1f, 0f, 2f);
            SceneSaveables scene = Register();

            SceneState saved = scene.Capture();
            FieldInfo feet = typeof(PlayerSaveState).GetField("_feet", BindingFlags.Instance | BindingFlags.NonPublic);
            feet.SetValue(player.GetComponent<PlayerSaveState>(), Vector3.zero);
            scene.Apply(saved);

            Assert.That(feet.GetValue(player.GetComponent<PlayerSaveState>()), Is.EqualTo(new Vector3(1f, 0f, 2f)));
        }

        [Test]
        public void DescriptionComesBack() {
            GameObject fireplace = Child("Fireplace");
            fireplace.AddComponent<Saveable>().Parts.Add(new SaveDescription());
            var interactable = fireplace.AddComponent<Interactable>();
            interactable.Description = "Cold.";
            SceneSaveables scene = Register();

            interactable.Description = "Warm.";
            SceneState saved = scene.Capture();
            interactable.Description = "Cold.";
            scene.Apply(saved);

            Assert.That(interactable.Description, Is.EqualTo("Warm."));
        }

        [Test]
        public void PickedComponentIsTheOneSaved() {
            GameObject sign = Child("Sign");
            var saveable = sign.AddComponent<Saveable>();
            var front = sign.AddComponent<Interactable>();
            var back = Child("Back", sign).AddComponent<Interactable>();
            saveable.Parts.Clear();
            saveable.Parts.Add(new SaveDescription { Component = back });
            front.Description = "Front.";
            back.Description = "Scratched.";
            SceneSaveables scene = Register();

            SceneState saved = scene.Capture();
            front.Description = "";
            back.Description = "";
            scene.Apply(saved);

            Assert.That(back.Description, Is.EqualTo("Scratched."));
            Assert.That(front.Description, Is.Empty, "Not the picked one.");
        }

        [Test]
        public void StateSurvivesJson() {
            GameObject lamp = Child("Lamp");
            lamp.AddComponent<Saveable>().Parts.Add(new SaveDescription());
            lamp.AddComponent<Interactable>().Description = "On.";
            GameObject light = Child("Light", lamp);
            SceneSaveables scene = Register();

            var file = new SaveFile { version = 1, scenes = { scene.Capture() } };
            string json = JsonUtility.ToJson(file);
            light.SetActive(false);
            lamp.GetComponent<Interactable>().Description = "Off.";
            scene.Apply(JsonUtility.FromJson<SaveFile>(json).scenes[0]);

            Assert.That(light.activeSelf, Is.True);
            Assert.That(lamp.GetComponent<Interactable>().Description, Is.EqualTo("On."));
        }

        // Fields

        [Test]
        public void SavedFieldsAreFoundWithTheirOldNames() {
            SavedFields fields = SavedFields.Of(typeof(State));
            var names = new List<string>();
            for (int i = 0; i < fields.Count; i++) names.Add(fields.NameOf(i));

            Assert.That(names, Is.EquivalentTo(new[] { "_open", "_title", "<Speed>k__BackingField", "_visits" }));
            Assert.That(fields.Find("_label"), Is.SameAs(fields.Find("_title")), "Saves from before the rename.");
            Assert.That(fields.Find("_notSaved"), Is.Null);
        }

        [Test]
        public void FieldsOfAnObjectRoundTrip() {
            var state = new State { Open = true, Title = "Cellar", Speed = 2.5f, Visits = 3, NotSaved = 7 };
            SavedFields fields = SavedFields.Of(typeof(State));
            var saved = new List<FieldState>();
            for (int i = 0; i < fields.Count; i++) {
                var field = new FieldState { name = fields.NameOf(i) };
                Assert.That(SavedValues.TryWrite(fields[i].GetValue(state), fields[i].FieldType, field, null), Is.True);
                saved.Add(field);
            }

            var loaded = new State();
            foreach (FieldState field in saved) {
                var info = fields.Find(field.name);
                Assert.That(SavedValues.TryRead(field, info.FieldType, null, out object value), Is.True);
                info.SetValue(loaded, value);
            }

            Assert.That(loaded.Open, Is.True);
            Assert.That(loaded.Title, Is.EqualTo("Cellar"));
            Assert.That(loaded.Speed, Is.EqualTo(2.5f));
            Assert.That(loaded.Visits, Is.EqualTo(3));
            Assert.That(loaded.NotSaved, Is.Zero);
        }

        [Test]
        public void ValuesRoundTrip() {
            Assert.That(RoundTrip(true), Is.True);
            Assert.That(RoundTrip(-42), Is.EqualTo(-42));
            Assert.That(RoundTrip(long.MaxValue), Is.EqualTo(long.MaxValue));
            Assert.That(RoundTrip(0.1f), Is.EqualTo(0.1f), "Floats keep every bit.");
            Assert.That(RoundTrip(1.0 / 3.0), Is.EqualTo(1.0 / 3.0));
            Assert.That(RoundTrip('x'), Is.EqualTo('x'));
            Assert.That(RoundTrip("a \"quoted\"\nline"), Is.EqualTo("a \"quoted\"\nline"));
            Assert.That(RoundTrip(Mood.Angry), Is.EqualTo(Mood.Angry));
            Assert.That(RoundTrip(new Vector3(1.5f, -2f, 3f)), Is.EqualTo(new Vector3(1.5f, -2f, 3f)));
            Assert.That(RoundTrip(new Color(0.1f, 0.2f, 0.3f, 0.4f)), Is.EqualTo(new Color(0.1f, 0.2f, 0.3f, 0.4f)));
            Quaternion turn = Quaternion.Euler(10f, 20f, 30f);
            Assert.That(Quaternion.Angle(RoundTrip(turn), turn), Is.LessThan(0.01f));

            Stack stack = RoundTrip(new Stack { item = "apple", count = 3 });
            Assert.That(stack.item, Is.EqualTo("apple"));
            Assert.That(stack.count, Is.EqualTo(3));
            Quest quest = RoundTrip(new Quest { name = "Escape", steps = { "Find the key", "Open the door" } });
            Assert.That(quest.name, Is.EqualTo("Escape"));
            Assert.That(quest.steps, Is.EqualTo(new[] { "Find the key", "Open the door" }));
        }

        [Test]
        public void NullsComeBackAsUnitySerializesThem() {
            Assert.That(RoundTrip<string>(null), Is.EqualTo(""), "Like a serialized string.");
            Assert.That(RoundTrip<Quest>(null), Is.Null);
        }

        [Test]
        public void ArraysAndListsRoundTrip() {
            Assert.That(RoundTrip(new[] { 3, 1, 2 }), Is.EqualTo(new[] { 3, 1, 2 }));
            Assert.That(RoundTrip(new List<string> { "key", "", "lamp oil" }), Is.EqualTo(new List<string> { "key", "", "lamp oil" }));
            Assert.That(RoundTrip(new List<int>()), Is.Empty);
            List<Stack> inventory = RoundTrip(new List<Stack> { new() { item = "apple", count = 2 }, new() { item = "pear", count = 1 } });
            Assert.That(inventory.Count, Is.EqualTo(2));
            Assert.That(inventory[1].item, Is.EqualTo("pear"));
        }

        [Test]
        public void EnumsAreSavedByName() {
            var field = new FieldState { name = "mood" };
            SavedValues.TryWrite(Mood.Calm, typeof(Mood), field, null);
            Assert.That(field.value, Is.EqualTo("Calm"));
            Assert.That(SavedValues.TryRead(field, typeof(MoodReordered), null, out object value), Is.True);
            Assert.That(value, Is.EqualTo(MoodReordered.Calm));

            field.value = "Gone";
            Assert.That(SavedValues.TryRead(field, typeof(Mood), null, out _), Is.False, "A removed member keeps the field as it is.");
        }

        [Test]
        public void UnsupportedTypesAreSkipped() {
            var field = new FieldState { name = "lookup" };
            Assert.That(SavedValues.TryWrite(new Dictionary<string, int>(), typeof(Dictionary<string, int>), field, null), Is.False);
            Assert.That(SavedValues.TryWrite(new List<int[]>(), typeof(List<int[]>), field, null), Is.False);
            Assert.That(SavedValues.TryWrite(null, typeof(Material), field, null), Is.False, "Assets have no Saveable to find them by.");
        }

        [Test]
        public void ReferencesAreSavedAsTheTargetsSaveable() {
            GameObject door = Child("Door");
            door.AddComponent<Saveable>();
            var interactable = door.AddComponent<Interactable>();
            SceneSaveables scene = Register();

            var field = new FieldState { name = "target" };
            Assert.That(SavedValues.TryWrite(interactable, typeof(Interactable), field, null), Is.True);
            var reference = JsonUtility.FromJson<SavedReference>(field.value);
            Assert.That(reference.scene, Is.EqualTo("Test"));
            Assert.That(reference.id, Is.EqualTo(_root.name + "/Door"));

            Saveable Resolve(string sceneName, string id) => sceneName == scene.SceneName ? scene.Find(id) : null;
            Assert.That(SavedValues.TryRead(field, typeof(Interactable), Resolve, out object component), Is.True);
            Assert.That(component, Is.SameAs(interactable));
            Assert.That(SavedValues.TryRead(field, typeof(GameObject), Resolve, out object go), Is.True);
            Assert.That(go, Is.SameAs(door));
            Assert.That(SavedValues.TryRead(field, typeof(Rigidbody), Resolve, out object missing), Is.True);
            Assert.That(missing, Is.Null, "The door has no Rigidbody.");
        }

        [Test]
        public void ReferenceToObjectWithoutSaveableIsSavedEmpty() {
            GameObject rock = Child("Rock");
            var field = new FieldState { name = "target" };

            LogAssert.Expect(LogType.Warning, new Regex("refers to Rock, which has no Saveable"));
            Assert.That(SavedValues.TryWrite(rock, typeof(GameObject), field, null), Is.True);
            Assert.That(field.value, Is.Empty);
            Assert.That(SavedValues.TryRead(field, typeof(GameObject), (_, _) => null, out object value), Is.True);
            Assert.That(value, Is.Null);
        }

        [Test]
        public void RecordKeepsValuesByKey() {
            var fields = new List<FieldState>();
            var record = new SaveRecord(fields, null, null);
            record.Write("speed", 1.5f);
            record.Write("names", new List<string> { "a", "b" });

            var again = new SaveRecord(fields, null, null);
            Assert.That(again.TryRead("speed", out float speed), Is.True);
            Assert.That(speed, Is.EqualTo(1.5f));
            Assert.That(again.TryRead("names", out List<string> names), Is.True);
            Assert.That(names, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(again.Has("missing"), Is.False);
            Assert.That(again.TryRead("missing", out int missing), Is.False);
            Assert.That(missing, Is.Zero);
        }

        // Storage and the API

        [Test]
        public void FileStorageWritesReplacesAndDeletes() {
            string folder = Path.Combine(Path.GetTempPath(), "SaveGameTests " + Guid.NewGuid().ToString("N"));
            var storage = new FileSaveStorage(folder);
            try {
                Assert.That(storage.Exists("slot/1"), Is.False);
                Assert.That(storage.Read("slot/1"), Is.Null);
                storage.Write("slot/1", "first");
                storage.Write("slot/1", "second");
                Assert.That(storage.Exists("slot/1"), Is.True);
                Assert.That(storage.Read("slot/1"), Is.EqualTo("second"));
                Assert.That(Path.GetFileName(storage.PathOf("slot/1")), Is.EqualTo("slot_1.json"));
                Assert.That(Directory.GetFiles(folder), Has.Length.EqualTo(1), "No temporary file is left behind.");
                storage.Delete("slot/1");
                Assert.That(storage.Exists("slot/1"), Is.False);
            } finally {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Test]
        public void LoadingNothingChangesNothing() {
            Assert.That(SaveGame.HasSave("empty"), Is.False);
            LogAssert.Expect(LogType.Warning, new Regex("Nothing is saved in 'empty'"));
            Assert.That(SaveGame.Load("empty"), Is.False);
            Assert.That(SaveGame.IsLoading, Is.False);
        }

        [Test]
        public void LoadingAnUnreadableSaveChangesNothing() {
            SaveGame.Storage.Write("future", "{\"version\":99}");
            LogAssert.Expect(LogType.Error, new Regex("'future' is not a saved game"));
            Assert.That(SaveGame.Load("future"), Is.False);
            Assert.That(SaveGame.IsLoading, Is.False);

            SaveGame.Delete("future");
            Assert.That(SaveGame.HasSave("future"), Is.False);
        }

        static T RoundTrip<T>(T value) {
            var field = new FieldState { name = "value" };
            Assert.That(SavedValues.TryWrite(value, typeof(T), field, null), Is.True, $"{typeof(T).Name} can be saved");
            Assert.That(SavedValues.TryRead(field, typeof(T), null, out object read), Is.True, $"{typeof(T).Name} can be read");
            return (T)read;
        }

        static void SetId(Saveable saveable, string id) {
            var serialized = new SerializedObject(saveable);
            serialized.FindProperty("_id").stringValue = id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
