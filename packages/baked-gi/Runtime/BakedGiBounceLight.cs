using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// Gives a light that was not baked, such as a carried flashlight or candle, bounced light in the room it is in
    /// (Docs/baked-gi/design.md, Bounce of a carried light): an even fill from the light's colour and intensity and the
    /// room's size and surface colours, on that room's surfaces only. The light's Indirect Multiplier scales it. Not for a
    /// Mixed light, whose bounce the bake holds.
    /// </summary>
    [AddComponentMenu("Rendering/Baked GI Bounce Light")]
    [RequireComponent(typeof(Light))]
    public sealed class BakedGiBounceLight : MonoBehaviour {
    }
}
