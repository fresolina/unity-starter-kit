using System;

namespace Lotec.StarterKit.Samples {
    // Conditions and actions on a Lock. The key's parts default to the Aimed subject: an entry on
    // the key in hand works on the lock it is pointed at.

    [Serializable, InteractionPart("Lock/Is locked")]
    public class LockIsLocked : ComponentCondition<Lock> {
        protected override bool Check(Lock target, in InteractionContext context) => target.IsLocked;
    }

    /// <summary>The lock is locked and the held key fits it.</summary>
    [Serializable, InteractionPart("Lock/Held key fits")]
    public class HeldKeyFits : ComponentCondition<Lock> {
        public HeldKeyFits() : base(InteractionSubject.Aimed) { }

        protected override bool Check(Lock target, in InteractionContext context) =>
            target.IsLocked && context.Held != null && context.Held.TryGetComponent(out Key key) && target.Fits(key);
    }

    [Serializable, InteractionPart("Lock/Unlock")]
    public class UnlockLock : ComponentAction<Lock> {
        public UnlockLock() : base(InteractionSubject.Aimed) { }

        protected override void Apply(Lock target, in InteractionContext context) => target.Unlock();
    }
}
