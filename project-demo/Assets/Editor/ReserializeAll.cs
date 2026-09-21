using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

/// <summary>
/// Rewrites every asset under Assets/ and every file in ProjectSettings/ with the serializer of the
/// Editor that is currently open, so the YAML checked into the repository matches what this Unity
/// version produces. Assets in immutable packages are left alone: they live in the package cache,
/// not in this project.
/// </summary>
public static class ReserializeAll {
    const string k_LogPrefix = "[ReserializeAll] ";
    const string k_ProjectSettingsFolder = "ProjectSettings";

    [MenuItem("Tools/Reserialize All Assets and Project Settings")]
    public static void Run()
        => Reserialize();

    /// <summary>
    /// Entry point for Unity -batchmode -executeMethod ReserializeAll.RunFromCommandLine.
    /// Exits the Editor itself so the shell sees 0 on success and 1 on failure.
    /// </summary>
    public static void RunFromCommandLine() {
        try {
            Reserialize();
        } catch (Exception e) {
            Debug.LogError(k_LogPrefix + "Failed: " + e);
            EditorApplication.Exit(1);
            return;
        }

        EditorApplication.Exit(0);
    }

    static void Reserialize() {
        if (EditorSettings.serializationMode != SerializationMode.ForceText) {
            Debug.LogWarning(k_LogPrefix + "Asset Serialization mode is " + EditorSettings.serializationMode +
                             ", so some files will be rewritten as binary. Set it to Force Text in " +
                             "Project Settings > Editor to keep the project diffable.");
        }

        Debug.Log(k_LogPrefix + "Reserializing with Unity " + Application.unityVersion + ".");

        // Flush anything already dirty so it doesn't get mistaken for a reserialization change.
        AssetDatabase.SaveAssets();

        var assetPaths = AssetDatabase.GetAllAssetPaths()
            .Where(path => path.StartsWith("Assets/", StringComparison.Ordinal))
            .Where(path => !AssetDatabase.IsValidFolder(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var settingsPaths = GetProjectSettingsPaths();

        var before = HashFiles(assetPaths.SelectMany(path => new[] { path, path + ".meta" })
            .Concat(settingsPaths));

        Debug.Log(k_LogPrefix + "Reserializing " + assetPaths.Length + " assets under Assets/.");
        AssetDatabase.ForceReserializeAssets(assetPaths, ForceReserializeAssetsOptions.ReserializeAssetsAndMetadata);

        Debug.Log(k_LogPrefix + "Reserializing " + settingsPaths.Count + " files in " + k_ProjectSettingsFolder + "/.");
        ReserializeProjectSettings(settingsPaths);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        var changed = HashFiles(before.Keys)
            .Where(entry => !before.TryGetValue(entry.Key, out var hash) || hash != entry.Value)
            .Select(entry => entry.Key)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        foreach (var path in changed)
            Debug.Log(k_LogPrefix + "Rewrote " + path);

        Debug.Log(k_LogPrefix + "Done. " + assetPaths.Length + " assets and " + settingsPaths.Count +
                  " project settings files visited, " + changed.Length + " file(s) changed on disk.");
    }

    /// <summary>Every serialized file in ProjectSettings/, as a project-relative path.</summary>
    static List<string> GetProjectSettingsPaths() {
        var folder = Path.Combine(ProjectRoot, k_ProjectSettingsFolder);

        if (!Directory.Exists(folder)) {
            Debug.LogWarning(k_LogPrefix + "No " + k_ProjectSettingsFolder + " folder next to Assets/.");
            return new List<string>();
        }

        var paths = new List<string>();
        var json = new List<string>();

        foreach (var file in Directory.GetFiles(folder, "*.asset")) {
            // Not every .asset here is a serialized file: XRSettings.asset is plain JSON, which the
            // serializer refuses to load and which carries no version-specific formatting anyway.
            (LooksLikeJson(file) ? json : paths).Add(k_ProjectSettingsFolder + "/" + Path.GetFileName(file));
        }

        if (json.Count > 0)
            Debug.Log(k_LogPrefix + "Left alone, not serialized files: " + string.Join(", ", json));

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <summary>True when the file's first non-whitespace character opens a JSON document.</summary>
    static bool LooksLikeJson(string absolutePath) {
        try {
            using (var reader = new StreamReader(absolutePath)) {
                for (var c = reader.Read(); c >= 0; c = reader.Read()) {
                    if (!char.IsWhiteSpace((char)c))
                        return c == '{' || c == '[';
                }
            }
        } catch (Exception e) {
            Debug.LogWarning(k_LogPrefix + "Could not read " + absolutePath + ": " + e.Message);
        }

        return false;
    }

    static void ReserializeProjectSettings(IEnumerable<string> paths) {
        var singletonTypes = GetScriptableSingletonsByPath();

        foreach (var path in paths) {
            // A ScriptableSingleton owns its file, so it has to be written from the live instance.
            // Deserializing the file again constructs a second one, which Unity reports as
            // "ScriptableSingleton already exists" -- or, if the singleton had not been created
            // yet, silently makes the throwaway copy the instance the Editor goes on using.
            if (singletonTypes.TryGetValue(path, out var singletonType) &&
                TryReserializeSingleton(path, singletonType))
                continue;

            if (TryReserializeThroughAssetDatabase(path))
                continue;

            // Settings Unity doesn't surface through the AssetDatabase: round-trip the raw
            // serialized file instead.
            try {
                var absolutePath = Path.Combine(ProjectRoot, path);
                var objects = InternalEditorUtility.LoadSerializedFileAndForget(absolutePath);

                if (objects == null || objects.Length == 0) {
                    Debug.LogWarning(k_LogPrefix + "Skipped " + path + ": nothing deserialized from it.");
                    continue;
                }

                InternalEditorUtility.SaveToSerializedFileAndForget(objects, absolutePath, true);
            } catch (Exception e) {
                Debug.LogWarning(k_LogPrefix + "Skipped " + path + ": " + e.Message);
            }
        }
    }

    /// <summary>
    /// The ProjectSettings files owned by a <see cref="ScriptableSingleton{T}"/>, keyed by the
    /// project-relative path from the type's <see cref="FilePathAttribute"/>.
    /// </summary>
    static Dictionary<string, Type> GetScriptableSingletonsByPath() {
        var byPath = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        var filePathProperty = typeof(FilePathAttribute).GetProperty("filepath",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        if (filePathProperty == null) {
            Debug.LogWarning(k_LogPrefix + "FilePathAttribute.filepath is gone; settings singletons " +
                             "will be round-tripped through their files instead.");
            return byPath;
        }

        foreach (var type in TypeCache.GetTypesDerivedFrom<ScriptableObject>()) {
            if (type.IsAbstract || type.IsGenericTypeDefinition || ScriptableSingletonBase(type) == null)
                continue;

            var attribute = type.GetCustomAttribute<FilePathAttribute>(true);

            if (attribute == null)
                continue;

            var filePath = (filePathProperty.GetValue(attribute) as string)?.Replace('\\', '/');

            if (!string.IsNullOrEmpty(filePath) &&
                filePath.StartsWith(k_ProjectSettingsFolder + "/", StringComparison.OrdinalIgnoreCase))
                byPath[filePath] = type;
        }

        return byPath;
    }

    /// <summary>The closed ScriptableSingleton&lt;T&gt; a type derives from, or null.</summary>
    static Type ScriptableSingletonBase(Type type) {
        for (var baseType = type.BaseType; baseType != null; baseType = baseType.BaseType) {
            if (baseType.IsGenericType && baseType.GetGenericTypeDefinition() == typeof(ScriptableSingleton<>))
                return baseType;
        }

        return null;
    }

    /// <summary>Writes a settings singleton's file from the instance the Editor is already using.</summary>
    static bool TryReserializeSingleton(string path, Type type) {
        try {
            // Read the backing field rather than the instance property: the property creates the
            // singleton when it doesn't exist yet, and Unity then writes the file itself on every
            // domain reload for the rest of the session. A singleton nobody has asked for is left
            // to the raw round-trip below, which leaves the Editor's state alone.
            var instance = ScriptableSingletonBase(type)
                .GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic)
                ?.GetValue(null) as ScriptableObject;

            if (instance == null)
                return false;

            // Without a MonoScript the file is written with m_Script: {fileID: 0} and Unity cannot
            // resolve the class when it reads it back -- it deserializes to a FallbackEditorWindow
            // and the settings are gone. Leave those files exactly as they are. (Unity 6000.6:
            // Unity.ProjectAuditor.Editor.ProjectAuditorSettings is one.)
            if (MonoScript.FromScriptableObject(instance) == null) {
                Debug.LogWarning(k_LogPrefix + "Left alone, " + type.FullName + " has no MonoScript so " +
                                 path + " cannot be read back once rewritten.");
                return true;
            }

            InternalEditorUtility.SaveToSerializedFileAndForget(
                new[] { instance }, Path.Combine(ProjectRoot, path), true);

            return true;
        } catch (Exception e) {
            Debug.LogWarning(k_LogPrefix + "Could not reserialize " + path + " through " + type.FullName +
                             ": " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// The settings singletons are reachable through the AssetDatabase even though they live
    /// outside Assets/, so marking them dirty and saving them is enough to rewrite the file.
    /// </summary>
    static bool TryReserializeThroughAssetDatabase(string path) {
        try {
            var objects = AssetDatabase.LoadAllAssetsAtPath(path);

            if (objects == null || objects.Length == 0)
                return false;

            foreach (var asset in objects) {
                if (asset == null)
                    continue;

                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssetIfDirty(asset);
            }

            return true;
        } catch {
            return false;
        }
    }

    static string ProjectRoot
        => Directory.GetParent(Application.dataPath).FullName;

    static Dictionary<string, string> HashFiles(IEnumerable<string> paths) {
        var hashes = new Dictionary<string, string>();

        using (var md5 = MD5.Create()) {
            foreach (var path in paths) {
                var absolutePath = Path.Combine(ProjectRoot, path);

                if (!File.Exists(absolutePath))
                    continue;

                hashes[path] = BitConverter.ToString(md5.ComputeHash(File.ReadAllBytes(absolutePath)));
            }
        }

        return hashes;
    }
}
