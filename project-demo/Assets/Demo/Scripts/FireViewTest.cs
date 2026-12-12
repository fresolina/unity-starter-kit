using System;
using System.Collections;
using Acurati.StarterKit.Samples;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace Acurati.Demo
{
    /// <summary>
    /// A development check of the headset's GPU level: with <c>-fireView</c> (and <c>-demoScene</c> naming a Playground), lights
    /// the fireplace and holds the view in front of it (<c>-fireRamp</c>: also at rising render scales), with foveation on.
    /// The headset logs the GPU level it used in its VrApi lines; this logs what it was asked to render.
    /// </summary>
    public class FireViewTest : MonoBehaviour
    {
        const float StepSeconds = 20f;
        static readonly float[] s_renderScales = { 1f, 1.3f, 1.6f };

        // From the flame: in front of the fireplace and a little above, so that the fire fills the middle of the view.
        [SerializeField] Vector3 _offset = new(0f, 0.15f, -0.55f);

        Transform _eye;
        Vector3 _position;
        Quaternion _rotation;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Launch() {
            if (!Debug.isDebugBuild && !Application.isEditor) return;
            var arguments = Environment.GetCommandLineArgs();
            if (Array.IndexOf(arguments, "-fireView") < 0) return;
            DontDestroyOnLoad(new GameObject("Fire View Test", typeof(FireViewTest)));
        }

        IEnumerator Start() {
            float deadline = Time.realtimeSinceStartup + 45f;
            Flame fire = null;
            Camera camera = null;
            while (fire == null || camera == null || !camera.stereoEnabled) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError("[FireViewTest] Timed out waiting for a fireplace and the XR camera.");
                    yield break;
                }
                yield return null;
                fire = Array.Find(FindObjectsByType<Flame>(), flame => flame.name == "Fireplace");
                camera = Camera.main;
            }

            fire.SetLit(true);
            // Aimed at what is drawn: the fireplace's own origin is inside its bricks.
            Renderer[] parts = Array.FindAll(fire.GetComponentsInChildren<Renderer>(), part => part.transform.parent != null && (part.name == "Fire" || part.transform.parent.name == "Fire"));
            Bounds flames = parts.Length > 0 ? parts[0].bounds : new Bounds(fire.transform.position, Vector3.zero);
            foreach (Renderer part in parts) flames.Encapsulate(part.bounds);
            Debug.Log($"[FireViewTest] flames at {flames.center} size {flames.size}, {parts.Length} renderers");
            _position = flames.center + _offset;
            _rotation = Quaternion.LookRotation(-_offset);
            _eye = camera.transform;
            Application.onBeforeRender += HoldView;

            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            float originalScale = pipeline.renderScale;
            try {
                // With -fireRamp the load rises in steps.
                foreach (float scale in Array.IndexOf(Environment.GetCommandLineArgs(), "-fireRamp") >= 0 ? s_renderScales : new[] { 1f }) {
                    pipeline.renderScale = scale;
                    float end = Time.realtimeSinceStartup + StepSeconds;
                    while (Time.realtimeSinceStartup < end) {
                        yield return new WaitForSecondsRealtime(2f);
                        Debug.Log(FormattableString.Invariant(
                            $"[FireViewTest] renderScale={scale} viewportScale={XRSettings.renderViewportScale:F2} eye={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}"));
                    }
                }
                Debug.Log("[FireViewTest] Done");
            } finally {
                pipeline.renderScale = originalScale;
                Application.onBeforeRender -= HoldView;
            }
        }

        void HoldView() {
            if (_eye == null) return;
            Transform parent = _eye.parent;
            parent.rotation = _rotation * Quaternion.Inverse(_eye.localRotation);
            parent.position += _position - _eye.position;
        }
    }
}
