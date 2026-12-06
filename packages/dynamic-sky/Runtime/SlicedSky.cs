using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky {
    /// <summary>
    /// A picture of the sky that is drawn a step a frame (Docs/dynamic-sky/design.md, Caches): there is a front, which is
    /// shown, and a back, which is drawn in steps from one <see cref="SkySnapshot"/> and swapped to the front when the
    /// last step is done. Nothing is drawn while the sky stands still. When the sky jumps, the front is drawn again at once.
    /// </summary>
    abstract class SlicedSky : IDisposable {
        readonly CommandBuffer _commands;
        SkySnapshot _front, _back;
        bool _hasFront;
        int _step = -1;
        float _lastStart = float.NegativeInfinity;

        protected readonly Material Material;

        protected SlicedSky(Material material, string name) {
            Material = material;
            _commands = new CommandBuffer { name = name };
        }

        /// <summary>How many times a picture was finished: what a test reads to see what was drawn.</summary>
        public int Builds { get; private set; }

        /// <summary>The snapshot the front was drawn from.</summary>
        public SkySnapshot Front => _front;

        protected int FrontIndex { get; private set; }

        public abstract int Steps { get; }

        /// <summary>Records one step of drawing the picture of the index, 0 or 1.</summary>
        protected abstract void Record(CommandBuffer commands, int index, int step, in SkySnapshot snapshot);

        /// <summary>Draws the whole front at once unless it already shows this sky, or only on a jump if not forced.</summary>
        public void Sync(in SkySnapshot now, bool exact) {
            if (!_hasFront || (exact ? !_front.Same(now) : _front.JumpedTo(now))) {
                Rebuild(now);
            }
        }

        public void Rebuild(in SkySnapshot now) {
            Draw(FrontIndex, 0, Steps, now);
            _front = now;
            _hasFront = true;
            _step = -1;
            _lastStart = Time.realtimeSinceStartup;
            Builds++;
        }

        /// <summary>
        /// One frame's work: the next step of the back, or, if the sky has changed and the interval has passed (or the sun
        /// is moving fast), the first step of a new one.
        /// </summary>
        public void Step(in SkySnapshot now, float interval) {
            if (!_hasFront || _front.JumpedTo(now)) {
                Rebuild(now);
                return;
            }
            if (_step < 0) {
                bool due = Time.realtimeSinceStartup - _lastStart >= interval || _front.SunMovedTo(now) > 0.25f;
                if (!due || _front.Same(now)) {
                    return;
                }
                _back = now;
                _step = 0;
                _lastStart = Time.realtimeSinceStartup;
            }
            Draw(1 - FrontIndex, _step, 1, _back);
            if (++_step >= Steps) {
                FrontIndex = 1 - FrontIndex;
                _front = _back;
                _step = -1;
                Builds++;
            }
        }

        void Draw(int index, int first, int count, in SkySnapshot snapshot) {
            snapshot.ApplyTo(Material);
            _commands.Clear();
            _commands.BeginSample(_commands.name);
            for (int s = first; s < first + count; s++) {
                Record(_commands, index, s, snapshot);
            }
            _commands.EndSample(_commands.name);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        /// <summary>Forgets what was drawn: the next frame draws it all again.</summary>
        protected void Forget() {
            _hasFront = false;
            _step = -1;
        }

        protected static void Release(RenderTexture texture) {
            if (texture == null) {
                return;
            }
            texture.Release();
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(texture);
            } else {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        public virtual void Dispose() => _commands.Release();
    }
}
