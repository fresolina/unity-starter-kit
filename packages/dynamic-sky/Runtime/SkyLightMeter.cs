using System;

namespace Acurati.DynamicSky {
    /// <summary>
    /// What the eye adapts to in a view: the light around it, not the brightest thing in sight, nor the darkest. A weighted average of
    /// the view's luminance in stops, in which what is far brighter than the rest (a window seen from a dim room, a flame, a lamp) or
    /// far darker (an unlit room seen from outdoors) counts only as so many stops off, and what is black not at all. A thing pulls by how
    /// much of the view it fills: a window at the edge hardly changes how a room is seen, and one that fills the view is adapted to.
    ///
    /// Arithmetic only, so that it is tested without rendering. <see cref="Add"/> the view's pixels, then read
    /// <see cref="Adapted"/>.
    /// </summary>
    sealed class SkyLightMeter {
        /// <summary>The least light there is, as exposed: what gives no more is black. A half float, as the picture metered holds, goes little lower.</summary>
        public const float Darkest = 1e-6f;

        // Stops from the darkest a pixel counts as to the brightest a half float holds. The first bin holds what is black.
        const float Lowest = -20f, Highest = 17f;
        const int BinsPerStop = 8;
        // The darkest share of the view that does not count. A plain average was ruled by the black pixels of a moonlit room (shadow,
        // and the night outside) and pinned the exposure at its limit, while the few lit ones are what the eye adapts to.
        const float DarkShare = 0.3f;
        // Black does not count either, up to this share of the view: it stays black however far the exposure opens, so counted as dark it opens it all the
        // way and whitens what is lit. Where there is hardly anything else it is simply dark, and the eye adapts to that.
        const float BlackShare = 0.9f;
        // What is more stops darker than the answer than this counts for a part of the rest only. Not for none of it: that has the answer jump
        // where a window comes to fill about half of the view.
        const float DarkLimit = 5f, PartOfTheRest = 0.25f;
        // Of the range above, to find the answer to a thousandth of a stop.
        const int Halvings = 16;

        // Per bin the weight of its pixels, and the sum of their stops times their weight.
        readonly float[] _weights = new float[(int)(Highest - Lowest) * BinsPerStop];
        readonly float[] _sums = new float[(int)(Highest - Lowest) * BinsPerStop];
        float _total;

        public void Clear() {
            Array.Clear(_weights, 0, _weights.Length);
            Array.Clear(_sums, 0, _sums.Length);
            _total = 0f;
        }

        /// <param name="stops">log2 of the pixel's luminance, as exposed; of <see cref="Darkest"/> if it is no brighter.</param>
        /// <param name="weight">How much the pixel counts.</param>
        public void Add(float stops, float weight) {
            int bin = Math.Clamp((int)((stops - Lowest) * BinsPerStop), 0, _weights.Length - 1);
            _weights[bin] += weight;
            _sums[bin] += weight * stops;
            _total += weight;
        }

        /// <summary>
        /// log2 of the luminance the eye adapts to: the average, with whatever lies more than <paramref name="brightLimit"/> stops
        /// above the result counted as lying that far above it. NaN when nothing was added.
        /// </summary>
        public float Adapted(float brightLimit) {
            if (_total <= 0f) {
                return float.NaN;
            }
            // From the dark end, past the share that does not count: the bin it ends in counts in part.
            float skip = Math.Clamp(_weights[0], _total * DarkShare, _total * BlackShare);
            int first = 0;
            while (first < _weights.Length - 1 && skip >= _weights[first]) {
                skip -= _weights[first++];
            }
            // The limits are relative to the answer. It is where the pixels' pulls cancel out, and the higher one looks, the less they pull up.
            float low = Lowest, high = Highest;
            for (int i = 0; i < Halvings; i++) {
                float middle = 0.5f * (low + high);
                if (Pull(middle, first, _weights[first] - skip, brightLimit) > 0f) {
                    low = middle;
                } else {
                    high = middle;
                }
            }
            return 0.5f * (low + high);
        }

        // How the pixels from bin `first` on, of which only so much weight counts, pull up (or, less than 0, down) from an answer of `adapted`.
        float Pull(float adapted, int first, float weightOfFirst, float brightLimit) {
            float pull = 0f;
            for (int bin = first; bin < _weights.Length; bin++) {
                if (_weights[bin] <= 0f) {
                    continue;
                }
                float stops = Math.Min(_sums[bin] / _weights[bin] - adapted, brightLimit);
                if (stops < -DarkLimit) {
                    stops = -DarkLimit + (stops + DarkLimit) * PartOfTheRest;
                }
                pull += stops * (bin == first ? weightOfFirst : _weights[bin]);
            }
            return pull;
        }
    }
}
