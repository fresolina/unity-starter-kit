using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Where a bake's time goes, as the CPU sees it: elapsed time per stage and per pass. A stage measured inside another
    /// takes its time from it, so the stages sum to no more than the whole. What the GPU does shows as the wait for it; its
    /// own cost per dispatch is under the command buffers' names in a GPU profiler.
    /// </summary>
    sealed class BakedGiBakeTimes {
        /// <summary>A pass of the engine: what it baked and its time per stage, in seconds.</summary>
        internal sealed class Pass {
            public int[] Closed;
            public int[] Sources;
            public readonly Dictionary<string, double> Stages = new Dictionary<string, double>();
        }

        internal readonly struct Scope : IDisposable {
            readonly BakedGiBakeTimes _times;
            public Scope(BakedGiBakeTimes times) => _times = times;
            public void Dispose() {
                _times.Charge();
                _times._open.Pop();
            }
        }

        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Stack<string> _open = new Stack<string>();
        double _since;
        Pass _pass;

        /// <summary>Seconds per stage, each counted once.</summary>
        public readonly Dictionary<string, double> Stages = new Dictionary<string, double>();
        public readonly List<Pass> Passes = new List<Pass>();
        /// <summary>Bytes copied back from the GPU.</summary>
        public long ReadBytes;
        /// <summary>Sources in a state of the doors, and shadow mask tiles: traced, and taken from the last bake.</summary>
        public int Traced, Reused, TilesTraced, TilesReused;

        public double Total => _clock.Elapsed.TotalSeconds;

        /// <summary>Times a stage until the scope is disposed.</summary>
        public Scope Measure(string stage) {
            Charge();
            _open.Push(stage);
            return new Scope(this);
        }

        /// <summary>From here on stages count to this pass too, until the next or <see cref="EndPasses"/>.</summary>
        public void BeginPass(int[] closed, IEnumerable<int> sources) {
            Charge();
            Passes.Add(_pass = new Pass { Closed = closed, Sources = sources.ToArray() });
        }

        /// <summary>Counts time spent on another thread, while the stages here only waited, to a stage.</summary>
        public void Add(string stage, double seconds) {
            Add(Stages, stage, seconds);
            if (_pass != null) {
                Add(_pass.Stages, stage, seconds);
            }
        }

        public void EndPasses() {
            Charge();
            _pass = null;
        }

        /// <summary>Ends the clock: <see cref="Total"/> stays as it is now.</summary>
        public void Stop() => _clock.Stop();

        void Charge() {
            double now = _clock.Elapsed.TotalSeconds;
            if (_open.Count > 0) {
                Add(Stages, _open.Peek(), now - _since);
                if (_pass != null) {
                    Add(_pass.Stages, _open.Peek(), now - _since);
                }
            }
            _since = now;
        }

        static void Add(Dictionary<string, double> stages, string stage, double seconds) {
            stages.TryGetValue(stage, out double total);
            stages[stage] = total + seconds;
        }

        /// <summary>The stages by cost, and a line per pass.</summary>
        public string Report() {
            var text = new StringBuilder();
            double total = Total;
            text.AppendFormat(CultureInfo.InvariantCulture, "{0:F1} s, {1:F1} s of it outside the stages (between Editor updates); " +
                "{2:N1} MB read back.\n", total, total - Stages.Values.Sum(), ReadBytes / (1024.0 * 1024.0));
            text.AppendLine(Line(Stages));
            for (int i = 0; i < Passes.Count; i++) {
                Pass pass = Passes[i];
                text.AppendFormat(CultureInfo.InvariantCulture, "pass {0} [{1}; sources {2}] {3}\n", i + 1,
                    pass.Closed.Length == 0 ? "doors open" : "shut " + string.Join(" ", pass.Closed),
                    string.Join(" ", pass.Sources), Line(pass.Stages));
            }
            return text.ToString();
        }

        static string Line(Dictionary<string, double> stages) => string.Join(", ", stages.OrderByDescending(s => s.Value)
            .Select(s => string.Format(CultureInfo.InvariantCulture, "{0} {1:F2}", s.Key, s.Value)));
    }
}
