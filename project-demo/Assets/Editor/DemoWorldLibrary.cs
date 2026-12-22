using Acurati.StarterKit.Editor;
using UnityEditor;

/// <summary>Play brings the network demo's world up to date with its Rust code first (<c>server/net</c> and <c>server/plugin</c>).</summary>
[InitializeOnLoad]
static class DemoWorldLibrary {
    static DemoWorldLibrary() => new WorldLibraryBuild("lsk_plugin", "lsk-plugin", "../server/plugin/libraries.txt").BuildOnPlay();
}
