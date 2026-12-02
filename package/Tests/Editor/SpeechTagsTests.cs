using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    public class SpeechTagsTests {
        [TestCase("Hello there.", "Hello there.")]
        [TestCase("[sighs] Fine.", "Fine.")]
        [TestCase("Fine. [sighs]", "Fine.")]
        [TestCase("Ha! [laughs] That's funny.", "Ha! That's funny.")]
        [TestCase("Ha [laughs]!", "Ha!")]
        [TestCase("[excited][laughing] Ha!", "Ha!")]
        [TestCase("Hej[skrattar] då", "Hej då")]
        [TestCase("First [pause]\nSecond", "First\nSecond")]
        [TestCase("你好[笑]。", "你好。")]
        public void TagsAreLeftOut(string text, string shown) => Assert.That(SpeechTags.Strip(text), Is.EqualTo(shown));

        [TestCase(@"Press \[E\] to open.", "Press [E] to open.")]
        [TestCase(@"\[sighs] [sighs]", "[sighs]")]
        [TestCase(@"C:\Games", @"C:\Games")]
        [TestCase(@"Ends with \", @"Ends with \")]
        public void EscapedBracketsAreShown(string text, string shown) => Assert.That(SpeechTags.Strip(text), Is.EqualTo(shown));

        [TestCase("A [ alone", "A [ alone")]
        [TestCase("Not [closed\nhere]", "Not [closed\nhere]")]
        [TestCase("A ] alone", "A ] alone")]
        [TestCase("", "")]
        [TestCase(null, null)]
        public void BracketsThatAreNotTagsAreShown(string text, string shown) => Assert.That(SpeechTags.Strip(text), Is.EqualTo(shown));
    }
}
