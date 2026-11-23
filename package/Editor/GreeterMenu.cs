using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Editor {
    /// <summary>Placeholder editor-only code: a menu item that calls into the runtime assembly.</summary>
    static class GreeterMenu {
        [MenuItem("Tools/Simple GI/Say Hello")]
        static void SayHello() => Debug.Log(Greeter.Greet("Editor"));
    }
}
