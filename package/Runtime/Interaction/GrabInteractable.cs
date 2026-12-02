using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Acurati.StarterKit {
    /// <summary>
    /// The XRI grab that <see cref="Acurati.StarterKit.Grab"/> adds in VR. It tells its Grab just before a hand
    /// takes the item, ahead of XRI noting where the item was and whether it was kinematic, which
    /// it restores when the item is let go: an item stuck to something can come loose in time.
    /// </summary>
    public class GrabInteractable : XRGrabInteractable {
        internal Grab Owner { get; set; }

        protected override void Grab() {
            if (Owner != null) Owner.NotifyTaking();
            base.Grab();
        }
    }
}
