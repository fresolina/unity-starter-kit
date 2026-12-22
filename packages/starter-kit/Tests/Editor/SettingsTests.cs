using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    public class SettingsTests {
        enum Speed { Slow, VeryFast }

        ISettingsStore _previousStore;
        MemorySettingsStore _store;

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            _store = new MemorySettingsStore();
            SettingsRegistry.Store = _store;
        }

        [TearDown]
        public void TearDown() {
            SettingsRegistry.Store = _previousStore;
        }

        [Test]
        public void FloatSettingClampsAndSnapsToStep() {
            var setting = new FloatSetting("test.float", "Float", "Test", 1f, 0f, 2f, 0.25f);
            setting.Value = 0.6f;
            Assert.That(setting.Value, Is.EqualTo(0.5f));
            setting.Value = 5f;
            Assert.That(setting.Value, Is.EqualTo(2f));
            setting.Value = -1f;
            Assert.That(setting.Value, Is.EqualTo(0f));
        }

        [Test]
        public void ValueIsStoredAndReadBack() {
            var setting = new BoolSetting("test.bool", "Bool", "Test", false);
            setting.Value = true;
            var again = new BoolSetting("test.bool", "Bool", "Test", false);
            Assert.That(again.Value, Is.True);
        }

        [Test]
        public void ChangedIsRaisedOnlyForRealChanges() {
            var setting = new FloatSetting("test.changed", "Changed", "Test", 1f, 0f, 2f);
            int changes = 0;
            setting.Changed += _ => changes++;
            setting.Value = 1f;
            setting.Value = 1.5f;
            setting.Value = 1.5f;
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void ResetRemovesStoredValueAndRestoresDefault() {
            var setting = new FloatSetting("test.reset", "Reset", "Test", 1f, 0f, 2f);
            setting.Value = 2f;
            setting.ResetToDefault();
            Assert.That(setting.Value, Is.EqualTo(1f));
            Assert.That(_store.HasKey("test.reset"), Is.False);
        }

        [Test]
        public void ChoiceIndexIsClampedToOptions() {
            var setting = new ChoiceSetting("test.choice", "Choice", "Test", 0, "A", "B", "C");
            setting.Value = 7;
            Assert.That(setting.Value, Is.EqualTo(2));
            Assert.That(setting.ValueText, Is.EqualTo("C"));
        }

        [Test]
        public void EnumIsStoredByName() {
            var setting = new EnumSetting<Speed>("test.enum", "Enum", "Test", Speed.Slow);
            setting.Value = Speed.VeryFast;
            Assert.That(_store.GetString("test.enum", null), Is.EqualTo("VeryFast"));
            Assert.That(setting.ValueText, Is.EqualTo("Very fast"));
            ((IChoiceSetting)setting).Index = 0;
            Assert.That(setting.Value, Is.EqualTo(Speed.Slow));
        }

        [Test]
        public void ChoiceOptionsCanBeLimitedToUsableOnes() {
            var setting = new EnumSetting<Speed>("test.enumAvailable", "Enum", "Test", Speed.Slow) {
                OptionAvailable = speed => speed != Speed.VeryFast,
            };
            IChoiceSetting choice = setting;
            Assert.That(choice.IsOptionAvailable(0), Is.True);
            Assert.That(choice.IsOptionAvailable(System.Array.IndexOf(System.Enum.GetValues(typeof(Speed)), Speed.VeryFast)), Is.False);

            var unfiltered = new ChoiceSetting("test.choiceAvailable", "Choice", "Test", 0, "A", "B");
            Assert.That(((IChoiceSetting)unfiltered).IsOptionAvailable(1), Is.True, "No filter: every option can be picked.");
        }

        [Test]
        public void ChangingStoreReloadsRegisteredSettings() {
            var setting = SettingsRegistry.Register(new BoolSetting("test.reload", "Reload", "Test", false));
            try {
                setting.Value = true;
                SettingsRegistry.Store = new MemorySettingsStore();
                Assert.That(setting.Value, Is.False);
            } finally {
                SettingsRegistry.Unregister(setting);
            }
        }

        [Test]
        public void SaveFlushesOnlyWhenDirty() {
            var setting = new BoolSetting("test.save", "Save", "Test", false);
            SettingsRegistry.Save();
            int before = _store.FlushCount;
            SettingsRegistry.Save();
            Assert.That(_store.FlushCount, Is.EqualTo(before));
            setting.Value = true;
            SettingsRegistry.Save();
            Assert.That(_store.FlushCount, Is.EqualTo(before + 1));
        }

        [Test]
        public void CategoriesKeepRegistrationOrderAndHideInvisible() {
            var a = SettingsRegistry.Register(new BoolSetting("test.cat.a", "A", "Test Zeta", false));
            var b = SettingsRegistry.Register(new BoolSetting("test.cat.b", "B", "Test Alpha", false) { IsVisible = () => false });
            try {
                var categories = SettingsRegistry.GetCategories();
                Assert.That(categories, Does.Contain("Test Zeta"));
                Assert.That(categories, Does.Not.Contain("Test Alpha"));
                Assert.That(SettingsRegistry.GetCategories(visibleOnly: false), Does.Contain("Test Alpha"));
            } finally {
                SettingsRegistry.Unregister(a);
                SettingsRegistry.Unregister(b);
            }
        }

        [Test]
        public void PhonesAndTabletsStartOnTheMobileQualityLevelInABrowser() {
            string[] names = { "Mobile", "PC" };
            Assert.That(StarterKitSettings.FirstQuality(phoneBrowser: true, 1, names), Is.EqualTo(0));
            Assert.That(StarterKitSettings.FirstQuality(phoneBrowser: false, 1, names), Is.EqualTo(1), "a computer keeps the platform's level");
            Assert.That(StarterKitSettings.FirstQuality(phoneBrowser: true, 1, new[] { "Low", "High" }), Is.EqualTo(1), "and so does a project without such a level");
        }

        [Test]
        public void BuiltInSettingsAreRegistered() {
            StarterKitSettings.Initialize();
            Assert.That(SettingsRegistry.Find("starterkit.mouseSensitivity"), Is.SameAs(StarterKitSettings.MouseSensitivity));
            Assert.That(SettingsRegistry.Find("starterkit.controlMode"), Is.SameAs(StarterKitSettings.ControlMode));
        }
    }
}
