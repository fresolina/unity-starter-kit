using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.TestTools;

namespace Acurati.StarterKit.Tests {
    /// <summary>The Input System's update is moved ahead of physics, and nothing else in the frame is touched.</summary>
    public sealed class InputTimingTests {
        static List<Type> Order(PlayerLoopSystem system) {
            var types = new List<Type>();
            void Walk(PlayerLoopSystem at) {
                if (at.type != null) types.Add(at.type);
                foreach (PlayerLoopSystem below in at.subSystemList ?? Array.Empty<PlayerLoopSystem>()) Walk(below);
            }
            Walk(system);
            return types;
        }

        [Test]
        public void Unity_ReadsInputAfterPhysics() {
            // Were this to change, the move would no longer be needed.
            List<Type> order = Order(PlayerLoop.GetDefaultPlayerLoop());
            Assert.Greater(order.IndexOf(typeof(PreUpdate.NewInputUpdate)), order.IndexOf(typeof(FixedUpdate.PhysicsFixedUpdate)));
        }

        [Test]
        public void Move_PutsTheOneInputUpdateRightBeforeTheFixedSteps() {
            PlayerLoopSystem loop = PlayerLoop.GetDefaultPlayerLoop();
            List<Type> before = Order(loop);

            Assert.IsTrue(InputTiming.MoveBeforePhysics(ref loop));

            List<Type> after = Order(loop);
            Assert.AreEqual(1, after.Count(type => type == typeof(PreUpdate.NewInputUpdate)));
            Assert.AreEqual(typeof(FixedUpdate), after[after.IndexOf(typeof(PreUpdate.NewInputUpdate)) + 1]);
            before.Remove(typeof(PreUpdate.NewInputUpdate));
            after.Remove(typeof(PreUpdate.NewInputUpdate));
            CollectionAssert.AreEqual(before, after);
        }

        [Test]
        public void Move_KeepsWhatRunsTheInputUpdate() {
            PlayerLoopSystem loop = PlayerLoop.GetDefaultPlayerLoop();
            PlayerLoopSystem was = Find(loop, typeof(PreUpdate), typeof(PreUpdate.NewInputUpdate));
            InputTiming.MoveBeforePhysics(ref loop);
            PlayerLoopSystem now = Find(loop, typeof(EarlyUpdate), typeof(PreUpdate.NewInputUpdate));
            Assert.AreNotEqual(IntPtr.Zero, was.updateFunction);
            Assert.AreEqual(was.updateFunction, now.updateFunction);
            Assert.AreEqual(was.loopConditionFunction, now.loopConditionFunction);
        }

        [Test]
        public void MoveAgain_ChangesNothing() {
            PlayerLoopSystem loop = PlayerLoop.GetDefaultPlayerLoop();
            InputTiming.MoveBeforePhysics(ref loop);
            List<Type> once = Order(loop);
            Assert.IsFalse(InputTiming.MoveBeforePhysics(ref loop));
            CollectionAssert.AreEqual(once, Order(loop));
        }

        [Test]
        public void ALoopWithoutInput_IsLeftAloneWithAnError() {
            PlayerLoopSystem loop = PlayerLoop.GetDefaultPlayerLoop();
            int late = Array.FindIndex(loop.subSystemList, system => system.type == typeof(PreUpdate));
            loop.subSystemList[late].subSystemList = Array.Empty<PlayerLoopSystem>();
            LogAssert.Expect(LogType.Error, new Regex("no input update"));
            Assert.IsFalse(InputTiming.MoveBeforePhysics(ref loop));
        }

        static PlayerLoopSystem Find(PlayerLoopSystem loop, Type phase, Type system) =>
            loop.subSystemList.First(at => at.type == phase).subSystemList.First(at => at.type == system);
    }
}
