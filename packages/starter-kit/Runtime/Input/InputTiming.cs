using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Acurati.StarterKit {
    /// <summary>
    /// When in the frame the Input System takes in what the devices report. Unity does it after the frame's
    /// physics steps, so that input read in <c>FixedUpdate</c> is a frame old.
    /// </summary>
    public static class InputTiming {
        /// <summary>
        /// Moves the Input System's update ahead of the frame's physics steps, so that <c>FixedUpdate</c> reads
        /// what was pressed since the last frame. It still happens once a frame, before every <c>Update</c>; the
        /// callbacks of actions, which it raises, then come before <c>FixedUpdate</c> too. For games that read
        /// input in <c>FixedUpdate</c>, with the Input System's
        /// <c>Update Mode</c> at its default, Dynamic Update. Call it once, from a
        /// <see cref="RuntimeInitializeOnLoadMethodAttribute"/>; calling it again does nothing.
        /// </summary>
        public static void ReadBeforePhysics() {
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            if (MoveBeforePhysics(ref loop)) PlayerLoop.SetPlayerLoop(loop);
        }

        /// <summary>Moves the input update in <paramref name="loop"/>; returns whether there was anything to move.</summary>
        internal static bool MoveBeforePhysics(ref PlayerLoopSystem loop) {
            int early = IndexOf(loop.subSystemList, typeof(EarlyUpdate));
            int late = IndexOf(loop.subSystemList, typeof(PreUpdate));
            if (early >= 0 && IndexOf(loop.subSystemList[early].subSystemList, typeof(PreUpdate.NewInputUpdate)) >= 0) return false;
            int input = late >= 0 ? IndexOf(loop.subSystemList[late].subSystemList, typeof(PreUpdate.NewInputUpdate)) : -1;
            if (early < 0 || input < 0) {
                Debug.LogError($"{nameof(InputTiming)}: the player loop has no input update to move, so FixedUpdate reads input a frame late.");
                return false;
            }

            // Copies, as the loop may share its lists with whoever else holds it.
            var phases = (PlayerLoopSystem[])loop.subSystemList.Clone();
            var from = new List<PlayerLoopSystem>(phases[late].subSystemList);
            // The last thing before the physics steps.
            var to = new List<PlayerLoopSystem>(phases[early].subSystemList ?? Array.Empty<PlayerLoopSystem>()) { from[input] };
            from.RemoveAt(input);
            phases[late].subSystemList = from.ToArray();
            phases[early].subSystemList = to.ToArray();
            loop.subSystemList = phases;
            return true;
        }

        static int IndexOf(PlayerLoopSystem[] systems, Type type) =>
            systems != null ? Array.FindIndex(systems, system => system.type == type) : -1;
    }
}
