using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Acurati.BakedGi;

// Times BakedGiCompose.compute on the open scene's volume: N dispatches, then a readback to wait for the GPU.
public static class ComposeCost {
    public static string Run(int n) {
        var v = Object.FindAnyObjectByType<BakedGiVolume>();
        var f = BindingFlags.NonPublic | BindingFlags.Instance;
        var t = typeof(BakedGiVolume);
        var cs = (ComputeShader)t.GetField("_compute", f).GetValue(v);
        int k = (int)t.GetField("_kernel", f).GetValue(v);
        var images = (GraphicsBuffer)t.GetField("_images", f).GetValue(v);
        var light = (RenderTexture)t.GetField("_light", f).GetValue(v);
        var terms = (Vector4[])t.GetField("_terms", f).GetValue(v);
        int count = (int)t.GetField("_termCount", f).GetValue(v);
        cs.SetBuffer(k, "_Images", images); cs.SetTexture(k, "_Result", light);
        cs.SetVectorArray("_Terms", terms); cs.SetInt("_TermCount", count); cs.SetInts("_Size", light.width, light.height);
        int gx = (light.width + 7) / 8, gy = (light.height + 7) / 8;
        for (int i = 0; i < 5; i++) cs.Dispatch(k, gx, gy, 1);
        AsyncGPUReadback.Request(light, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < n; i++) cs.Dispatch(k, gx, gy, 1);
        AsyncGPUReadback.Request(light, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
        sw.Stop();
        return $"{light.width}x{light.height}, {count} terms, {n} dispatches: {sw.Elapsed.TotalMilliseconds / n:F3} ms each";
    }
}
