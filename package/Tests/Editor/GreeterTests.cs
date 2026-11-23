using NUnit.Framework;

namespace Company.PackageName.Tests {
    public class GreeterTests {
        [Test]
        public void GreetIncludesTheName() {
            Assert.That(Greeter.Greet("World"), Is.EqualTo("Hello, World!"));
        }
    }
}
