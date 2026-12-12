using HarmonyLib;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace TestsEditMode
{
    public class LinuxMetaTextInputWorkaroundTest
    {
        private Harmony harmony;
        private GameObject fieldObject;

        [OneTimeSetUp]
        public void InstallWorkaround()
        {
            harmony = new Harmony("com.caeden117.chromapper.tests.linuxmetatextinput");
            LinuxMetaTextInputWorkaround.Install(harmony);
        }

        [OneTimeTearDown]
        public void UninstallWorkaround() => harmony?.UnpatchSelf();

        [TearDown]
        public void DestroyField() => Object.DestroyImmediate(fieldObject);

        [TestCase('\u0135', "")]
        [TestCase('\u0136', "")]
        [TestCase('A', "A")]
        [TestCase('\u00e9', "\u00e9")]
        public void TextMeshProFiltersOnlyMetaCharacters(char character, string expected)
        {
            fieldObject = new GameObject("TMP text field", typeof(RectTransform));
            var field = fieldObject.AddComponent<TMP_InputField>();

            field.ProcessEvent(CharacterEvent(character));

            Assert.That(field.text, Is.EqualTo(expected));
            field.SetTextWithoutNotify("\u0135\u0136");
            Assert.That(field.text, Is.EqualTo("\u0135\u0136"));
        }

        [TestCase('\u0135', "")]
        [TestCase('\u0136', "")]
        [TestCase('A', "A")]
        [TestCase('\u00e9', "\u00e9")]
        public void LegacyInputFieldFiltersOnlyMetaCharacters(char character, string expected)
        {
            fieldObject = new GameObject("Legacy text field", typeof(RectTransform));
            var label = fieldObject.AddComponent<Text>();
            label.font = AssetDatabase.LoadAssetAtPath<Font>("Assets/_Graphics/Materials/Font/Source/NotoSans-Regular.ttf");
            var field = fieldObject.AddComponent<InputField>();
            field.textComponent = label;

            field.ProcessEvent(CharacterEvent(character));

            Assert.That(field.text, Is.EqualTo(expected));
            field.SetTextWithoutNotify("\u0135\u0136");
            Assert.That(field.text, Is.EqualTo("\u0135\u0136"));
        }

        private static Event CharacterEvent(char character) => new()
        {
            type = EventType.KeyDown,
            character = character
        };
    }
}
