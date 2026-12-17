using System.Collections.Generic;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    // Walls: where they visibly end, what they meet, and how courses and bricks run round them.
    static partial class SurfaceFitter {
        /// <summary>
        /// A wall built of boxes often runs on, hidden, into the wall it meets at an inner corner. Where another wall
        /// stands out from this one close to an end, and faces the rest of it, the visible wall ends there.
        /// </summary>
        static void TrimHiddenEnds(List<Run> walls) {
            foreach (Run wall in walls) {
                foreach (Run other in walls) {
                    float facing = Vector3.Dot(other.Normal, wall.Across);
                    if (other == wall || Mathf.Abs(facing) < 0.5f || Overlap(wall, other) < 0.5f * (wall.Max.y - wall.Min.y)) {
                        continue;
                    }
                    // The other wall must start at this wall's plane and stand out in front of it.
                    float nearest = float.MaxValue, furthest = float.MinValue, at = 0f;
                    foreach (Vector3 point in other.Points) {
                        float out_ = Vector3.Dot(point, wall.Normal) - wall.Depth;
                        if (Mathf.Abs(out_) < nearest) {
                            nearest = Mathf.Abs(out_);
                            at = Vector3.Dot(point, wall.Across);
                        }
                        furthest = Mathf.Max(furthest, out_);
                    }
                    if (nearest > Near || furthest < 0.01f) {
                        continue;
                    }
                    if (facing > 0f && at - wall.Min.x > Near && at - wall.Min.x < HiddenEnd && at < wall.To) {
                        wall.From = Mathf.Max(wall.From, at);
                        wall.EndFrom = 1;
                    } else if (facing < 0f && wall.Max.x - at > Near && wall.Max.x - at < HiddenEnd && at > wall.From) {
                        wall.To = Mathf.Min(wall.To, at);
                        wall.EndTo = 1;
                    }
                }
            }
        }

        // How much of their heights two walls share.
        static float Overlap(Run a, Run b) => Mathf.Min(a.Max.y, b.Max.y) - Mathf.Max(a.Min.y, b.Min.y);

        // The place of a wall's end, seen from above.
        static Vector2 End(Run wall, float across) {
            Vector3 p = wall.Normal * wall.Depth + wall.Across * across;
            return new Vector2(p.x, p.z);
        }

        // Pairs each wall's right end, as seen from its front, with the left end of the wall that goes on from it.
        static void ConnectCorners(List<Run> walls) {
            foreach (Run wall in walls) {
                Vector2 end = End(wall, wall.To);
                Run best = null;
                foreach (Run other in walls) {
                    if (other == wall || other.Group != wall.Group || other.Left != null
                        || Mathf.Abs(Vector3.Dot(wall.Normal, other.Normal)) > 0.99f || Overlap(wall, other) < Near
                        || Vector2.Distance(end, End(other, other.From)) > Near) {
                        continue;
                    }
                    if (best == null || Overlap(wall, other) > Overlap(wall, best)) {
                        best = other;
                    }
                }
                if (best == null) {
                    continue;
                }
                wall.Right = best;
                best.Left = wall;
                // An inner corner where the other wall comes out in front of this one.
                float middle = 0f;
                foreach (Vector3 point in best.Points) {
                    middle += Vector3.Dot(point, wall.Normal) - wall.Depth;
                }
                wall.EndTo = best.EndFrom = middle > 0f ? 1 : -1;
            }
        }

        // Whole steps for each wall, where stretching them that much is allowed.
        static void CountSteps(List<Run> walls) {
            foreach (Run wall in walls) {
                float length = wall.To - wall.From;
                int steps = Mathf.RoundToInt((length - Joints(wall)) / wall.Pattern.Step.x);
                wall.Steps = steps;
                wall.Whole = steps >= 1 && Mathf.Abs(Stretch(wall, steps) - 1f) <= wall.Pattern.MaxStretch.x;
            }
        }

        // What the ends add to whole steps: a joint less between two free ends, one more between two inner corners.
        static float Joints(Run wall) => (wall.EndFrom + wall.EndTo) * wall.Pattern.Gap / 2f;

        static float Stretch(Run wall, int steps) => (wall.To - wall.From) / (steps * wall.Pattern.Step.x + Joints(wall));

        /// <summary>
        /// Chooses which walls start with a whole piece in the even courses and which with a half, so that where one wall
        /// ends a course with a whole brick, the next starts it with that brick's short side. Round a closed building with
        /// an odd count, one wall gets a step more or less.
        /// </summary>
        static void Interlock(List<Run> walls) {
            foreach (Run wall in walls) {
                if (wall.Done || !wall.Whole || wall.Alternation == 0f) {
                    continue;
                }
                Run first = wall;
                while (Linked(first.Left, first) && first.Left != wall) {
                    first = first.Left;
                }
                var chain = new List<Run>();
                for (Run next = first; next != null && !next.Done; next = Linked(next, next.Right) ? next.Right : null) {
                    next.Done = true;
                    chain.Add(next);
                }
                bool closed = Linked(chain[chain.Count - 1], first) && chain[chain.Count - 1].Right == first;
                int turns = 0;
                foreach (Run run in chain) {
                    turns += run.Steps + 1;
                }
                if (closed && turns % 2 != 0) {
                    Even(chain);
                }
                for (int i = 1; i < chain.Count; i++) {
                    chain[i].Phase = (chain[i - 1].Phase + chain[i - 1].Steps + 1) % 2;
                }
            }
        }

        // Whether bricks can interlock between a wall and the one that goes on from it.
        static bool Linked(Run left, Run right) =>
            left != null && right != null && left.Right == right && left.Whole && right.Whole && left.Alternation > 0f;

        // Gives one wall of a closed chain a step more or less, where that stretches it least and within the limit.
        static void Even(List<Run> chain) {
            Run best = null;
            int bestSteps = 0;
            float bestStretch = float.MaxValue;
            foreach (Run run in chain) {
                foreach (int steps in new[] { run.Steps - 1, run.Steps + 1 }) {
                    float off = Mathf.Abs(Stretch(run, steps) - 1f);
                    if (steps >= 1 && off <= run.Pattern.MaxStretch.x && off < bestStretch) {
                        best = run;
                        bestSteps = steps;
                        bestStretch = off;
                    }
                }
            }
            // With no wall long enough to take it, one corner does not interlock.
            if (best != null) {
                best.Steps = bestSteps;
            }
        }

        // Courses start at the lowest wall's foot and are shared by all walls of a group. Where the walls all reach the
        // same height they are stretched to end with a whole course there.
        static Dictionary<int, (float, float)> Courses(List<Run> walls) {
            var result = new Dictionary<int, (float, float)>();
            foreach (Run wall in walls) {
                if (result.ContainsKey(wall.Group)) {
                    continue;
                }
                float bottom = float.MaxValue, low = float.MaxValue, top = float.MinValue;
                foreach (Run other in walls) {
                    if (other.Group == wall.Group) {
                        bottom = Mathf.Min(bottom, other.Min.y);
                        low = Mathf.Min(low, other.Max.y);
                        top = Mathf.Max(top, other.Max.y);
                    }
                }
                float stretch = 1f;
                SurfacePattern pattern = wall.Pattern;
                int courses = Mathf.RoundToInt((top - bottom + pattern.Gap) / pattern.Step.y);
                if (top - low < Near && courses >= 1) {
                    float fitted = (top - bottom) / (courses * pattern.Step.y - pattern.Gap);
                    if (Mathf.Abs(fitted - 1f) <= pattern.MaxStretch.y) {
                        stretch = fitted;
                    }
                }
                result.Add(wall.Group, (bottom, stretch));
            }
            return result;
        }

        // A wall's pattern across, from its visible start.
        static Axis Along(Run wall, float random) {
            SurfacePattern pattern = wall.Pattern;
            float period = pattern.Period.x;
            float shift = period > 0f ? Mathf.Floor(random * Mathf.Round(pattern.TileSize.x / period)) * period : 0f;
            // At an inner corner the pattern starts with the joint, at any other end with the piece.
            float edge = -wall.EndFrom * pattern.Gap / 2f;
            if (wall.Whole) {
                return new Axis { Start = shift + wall.Phase * wall.Alternation + edge, Stretch = Stretch(wall, wall.Steps) };
            }
            float inner = (wall.EndFrom + 1) * pattern.Gap / 2f;
            float length = wall.To - wall.From - inner - (wall.EndTo + 1) * pattern.Gap / 2f;
            return new Axis { Start = shift + CutStart(length, pattern.Step.x, pattern.Gap) - inner, Stretch = 1f };
        }

        // Notes the wall for drawing, and the edges inside it that cut through pieces.
        static void Describe(Run wall, Axis u, Axis v, float bottom, IReadOnlyList<Piece> pieces, Vector3[][] points,
            Report report) {
            float step = wall.Pattern.Step.x, gap = wall.Pattern.Gap;
            report.Walls.Add(new Wall {
                Normal = wall.Normal, Across = wall.Across, Up = wall.Up, Depth = wall.Depth,
                From = wall.From, To = wall.To, Bottom = wall.Min.y, Top = wall.Max.y,
                Steps = wall.Whole ? wall.Steps : 0,
                Step = step * u.Stretch, Course = wall.Pattern.Step.y * v.Stretch,
                FirstStep = wall.From + (Mathf.Ceil(u.Start / step) * step - u.Start) * u.Stretch,
            });
            var seen = new HashSet<int>();
            foreach (Face face in wall.Faces) {
                foreach (int vertex in face.Corners) {
                    Vector3 point = points[face.Piece][vertex];
                    float across = Vector3.Dot(point, wall.Across);
                    if (across - wall.From < HiddenEnd / 2f || wall.To - across < HiddenEnd / 2f
                        || !seen.Add(Mathf.RoundToInt(across / Near))) {
                        continue;
                    }
                    // An edge belongs at a piece's end: half a joint to either side of a step.
                    float at = u.Start + (across - wall.From) / u.Stretch;
                    float off = Mathf.Min(Mathf.Abs(Mathf.Repeat(at - gap / 2f + step / 2f, step) - step / 2f),
                        Mathf.Abs(Mathf.Repeat(at + gap / 2f + step / 2f, step) - step / 2f)) * u.Stretch;
                    if (off > Missed) {
                        report.Misses.Add(new Miss { Piece = face.Piece, Position = point, Metres = off });
                    }
                }
            }
        }
    }
}
