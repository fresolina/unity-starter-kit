using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// Whether a screen position is on the UI, for input that otherwise acts on the world.
    /// <see cref="EventSystem.IsPointerOverGameObject()"/> does not answer that: once a scene has a world-space UI
    /// Toolkit panel, its <see cref="WorldDocumentRaycaster"/> reports a hit for every collider, so the floor and the
    /// walls would count as UI. Such a hit counts here only on a panel with something that takes the pointer: a sign
    /// whose elements all ignore picking is part of the world.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class UiHit {
        static readonly List<RaycastResult> s_hits = new();

        public static bool At(Vector2 screenPosition) {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) return false;
            eventSystem.RaycastAll(new PointerEventData(eventSystem) { position = screenPosition }, s_hits);
            bool over = false;
            foreach (RaycastResult hit in s_hits) {
                if (hit.module is not WorldDocumentRaycaster || IsPanelAt(screenPosition, hit.distance)) {
                    over = true;
                    break;
                }
            }
            s_hits.Clear();
            return over;
        }

        static bool IsPanelAt(Vector2 screenPosition, float distance) {
            Camera camera = Camera.main;
            if (camera == null) return false;
            Ray ray = camera.ScreenPointToRay(screenPosition);
            foreach (RaycastHit hit in Physics.RaycastAll(ray, distance + 0.05f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide)) {
                UIDocument document = hit.collider.GetComponentInParent<UIDocument>();
                if (document != null && TakesPointer(document.rootVisualElement)) return true;
            }
            return false;
        }

        static bool TakesPointer(VisualElement root) =>
            root != null && (root.pickingMode == PickingMode.Position
                || root.Query<VisualElement>().Where(e => e.pickingMode == PickingMode.Position).First() != null);
    }
}
