using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Pauses player control while something else owns the input, such as an open menu or a
    /// cutscene. Each owner blocks and unblocks for itself, so two overlapping blockers do not
    /// release each other.
    /// </summary>
    public static class GameplayInput {
        static readonly HashSet<object> s_blockers = new();

        public static bool IsBlocked => s_blockers.Count > 0;

        /// <summary>Raised when <see cref="IsBlocked"/> changes.</summary>
        public static event Action<bool> BlockedChanged;

        /// <summary>Pauses player input until <paramref name="owner"/> unblocks; the rig is left as it is.</summary>
        public static void Block(object owner) {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            bool was = IsBlocked;
            s_blockers.Add(owner);
            if (!was) BlockedChanged?.Invoke(true);
        }

        /// <summary>Lifts <paramref name="owner"/>'s block; input returns when no other owner blocks.</summary>
        public static void Unblock(object owner) {
            if (owner == null) return;
            if (!s_blockers.Remove(owner)) return;
            if (!IsBlocked) BlockedChanged?.Invoke(false);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() {
            s_blockers.Clear();
            BlockedChanged = null;
        }
    }
}
