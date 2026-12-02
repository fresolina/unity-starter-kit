using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Pauses player control while something else owns the input, such as an open menu or a
    /// cutscene. Each owner blocks and unblocks for itself, so two overlapping blockers do not
    /// release each other. A blocker that needs the mouse pointer (a menu) frees the cursor; one
    /// that does not (a cutscene) keeps it locked and hidden.
    /// </summary>
    public static class GameplayInput {
        static readonly HashSet<object> s_blockers = new();
        static readonly HashSet<object> s_cursorUsers = new();

        public static bool IsBlocked => s_blockers.Count > 0;

        /// <summary>Whether a blocker needs the mouse pointer, so the cursor is freed and shown.</summary>
        public static bool NeedsCursor => s_cursorUsers.Count > 0;

        /// <summary>Raised when <see cref="IsBlocked"/> changes.</summary>
        public static event Action<bool> BlockedChanged;

        /// <summary>Raised when <see cref="NeedsCursor"/> changes.</summary>
        public static event Action<bool> NeedsCursorChanged;

        /// <summary>
        /// Pauses player input until <paramref name="owner"/> unblocks; the rig is left as it is.
        /// Pass <paramref name="needsCursor"/> false when nothing is clicked meanwhile, such as in a
        /// cutscene, so the pointer stays hidden.
        /// </summary>
        public static void Block(object owner, bool needsCursor = true) {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            bool was = IsBlocked;
            bool cursorWas = NeedsCursor;
            s_blockers.Add(owner);
            if (needsCursor) s_cursorUsers.Add(owner);
            else s_cursorUsers.Remove(owner);
            if (!was) BlockedChanged?.Invoke(true);
            if (NeedsCursor != cursorWas) NeedsCursorChanged?.Invoke(NeedsCursor);
        }

        /// <summary>Lifts <paramref name="owner"/>'s block; input returns when no other owner blocks.</summary>
        public static void Unblock(object owner) {
            if (owner == null) return;
            if (!s_blockers.Remove(owner)) return;
            bool cursorWas = NeedsCursor;
            s_cursorUsers.Remove(owner);
            if (!IsBlocked) BlockedChanged?.Invoke(false);
            if (NeedsCursor != cursorWas) NeedsCursorChanged?.Invoke(NeedsCursor);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() {
            s_blockers.Clear();
            s_cursorUsers.Clear();
            BlockedChanged = null;
            NeedsCursorChanged = null;
        }
    }
}
