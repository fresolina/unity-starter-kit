using System;

namespace Lotec.StarterKit.Samples {
    /// <summary>The "Show actions you cannot do yet" setting is on. A typed check on a typed setting.</summary>
    [Serializable, InteractionPart("Settings/Show unavailable actions")]
    public class ShowUnavailableActions : IInteractionCondition {
        public bool IsMet(in InteractionContext context) => SampleSettings.ShowUnavailableActions.Value;
    }
}
