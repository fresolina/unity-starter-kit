using System;

namespace Acurati.DynamicSky {
    /// <summary>
    /// What the eye adapts to in a view: the light around it, not the brightest thing in sight, and not the dark. A weighted average of
    /// the view's luminance in stops, in which what is far brighter than the rest (a window seen from a dim room, a flame, a lamp) or
    /// far darker (an unlit room seen from outdoors) counts only as so many stops off. A thing pulls by how much of the view it fills: a
    /// window at the edge hardly changes how a room is seen, and one that fills the view is adapted to. And it pulls by how well the eye
    /// sees it: the exposure does not open for what can hardly be seen, so a dark room stays dark, and a lit one beside it is not
    /// burnt out. With nothing to see at all it rests.
    ///
    /// Arithmetic only, so that it is tested without rendering. <see cref="Add"/> the view's pixels, then read
    /// <see cref="Adapted"/>.
    /// </summary>
    sealed class SkyLightMeter {
        // log2 nits: from less than a picture of half floats holds in the dark, so that the first bin is black, to more than a cloud in the sun.
        const float Lowest = -32f, Highest = 18f;
        const int BinsPerStop = 8;
        // The darkest share of the view that does not count. A plain average was ruled by the black pixels of a moonlit room (shadow,
        // and the night outside), while the few lit ones are what the eye adapts to.
        const float DarkShare = 0.3f;
        // What is more stops darker than the answer than this counts for a part of the rest only. Not for none of it: that has the answer jump
        // where a window comes to fill about half of the view.
        const float DarkLimit = 5f, PartOfTheRest = 0.25f;
        // How much what is too dark to see pulls towards where the exposure rests, against what is seen: enough that a crack of daylight into a black
        // cellar does not set the exposure alone, and so little that a doorway that fills a tenth of the view does.
        const float Rest = 0.05f;
        // Of the range above, to find the answer to a thousandth of a stop.
        const int Halvings = 16;

        // Per bin the weight of its pixels, and the sum of their stops times their weight.
        readonly float[] _weights = new float[(int)(Highest - Lowest) * BinsPerStop];
        readonly float[] _sums = new float[(int)(Highest - Lowest) * BinsPerStop];
        float _total;
        // Of the bins that count: their stops, and how much they pull.
        readonly float[] _stops = new float[(int)(Highest - Lowest) * BinsPerStop];
        readonly float[] _pulls = new float[(int)(Highest - Lowest) * BinsPerStop];

        public void Clear() {
            Array.Clear(_weights, 0, _weights.Length);
            Array.Clear(_sums, 0, _sums.Length);
            _total = 0f;
        }

        /// <param name="stops">log2 of the pixel's luminance in nits; negative infinity for black.</param>
        /// <param name="weight">How much the pixel counts.</param>
        public void Add(float stops, float weight) {
            stops = Math.Max(stops, Lowest);
            int bin = Math.Min((int)((stops - Lowest) * BinsPerStop), _weights.Length - 1);
            _weights[bin] += weight;
            _sums[bin] += weight * stops;
            _total += weight;
        }

        /// <summary>
        /// log2 of the luminance the eye adapts to, in nits: the average, with whatever lies more than <paramref name="brightLimit"/> stops
        /// above the result counted as lying that far above it. NaN when nothing was added.
        /// </summary>
        /// <param name="dark">log2 of the luminance, in nits, of which the eye sees half as well as by day, and to which it adapts where there is no light.</param>
        public float Adapted(float brightLimit, float dark) {
            if (_total <= 0f) {
                return float.NaN;
            }
            // From the dark end, past the share that does not count. Of the rest, what is seen pulls towards its own light and what is not towards the dark's.
            float skip = _total * DarkShare, unseen = 0f;
            int counted = 0;
            for (int bin = 0; bin < _weights.Length; bin++) {
                float weight = _weights[bin] - skip;
                if (weight <= 0f) {
                    skip = -weight;
                    continue;
                }
                skip = 0f;
                float stops = _sums[bin] / _weights[bin], seen = bin == 0 ? 0f : 1f / (1f + MathF.Pow(2f, dark - stops));
                _stops[counted] = stops;
                _pulls[counted++] = weight * seen;
                unseen += weight * (1f - seen);
            }
            // The limits are relative to the answer. It is where the pulls cancel out, and the higher one looks, the less they pull up.
            float low = Lowest, high = Highest;
            for (int i = 0; i < Halvings; i++) {
                float middle = 0.5f * (low + high), pull = Rest * unseen * Limited(dark - middle, brightLimit);
                for (int bin = 0; bin < counted; bin++) {
                    pull += _pulls[bin] * Limited(_stops[bin] - middle, brightLimit);
                }
                if (pull > 0f) {
                    low = middle;
                } else {
                    high = middle;
                }
            }
            return 0.5f * (low + high);
        }

        // How many stops off something counts as that is so many brighter than the answer.
        static float Limited(float stops, float brightLimit) {
            stops = Math.Min(stops, brightLimit);
            return stops < -DarkLimit ? -DarkLimit + (stops + DarkLimit) * PartOfTheRest : stops;
        }
    }
}
