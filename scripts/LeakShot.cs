using System.IO;
using UnityEngine;
using UnityEngine.Rendering.Universal;

// Renders the play mode scene from a pose to a PNG, with the sun on or off: tells a shadow map leak (gone with the sun off)
// from a baked one.
public static class LeakShot {
    public static string Run(string path, float x, float y, float z, float yaw, float pitch, bool sun) {
        var sunLight = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)[0];
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)) if (l.type == LightType.Directional) sunLight = l;
        bool was = sunLight.enabled;
        sunLight.enabled = sun;
        var go = new GameObject("LeakShot");
        var cam = go.AddComponent<Camera>();
        go.AddComponent<UniversalAdditionalCameraData>();
        cam.transform.SetPositionAndRotation(new Vector3(x, y, z), Quaternion.Euler(pitch, yaw, 0f));
        cam.fieldOfView = 60f; cam.nearClipPlane = 0.05f;
        var rt = new RenderTexture(960, 540, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(960, 540, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 960, 540), 0, 0);
        File.WriteAllBytes(path, tex.EncodeToPNG());
        RenderTexture.active = null;
        Object.Destroy(go); Object.Destroy(rt); Object.Destroy(tex);
        sunLight.enabled = was;
        return $"sun {sunLight.name} {(sun ? "on" : "off")} -> {path}";
    }
}
