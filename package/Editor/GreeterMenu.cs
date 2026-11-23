using UnityEditor;
using UnityEngine;

namespace Company.PackageName.Editor {
    /// <summary>Placeholder editor-only code: a menu item that calls into the runtime assembly.</summary>
    static class GreeterMenu {
        [MenuItem("Tools/Package Name/Say Hello")]
        static void SayHello() => Debug.Log(Greeter.Greet("Editor"));
    }
}
