using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // Drawing a light again after a door's leaf moved (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each
    // light). A light keeps its flux from all of its view but the part the leaf moves in, and only that part is drawn and
    // scattered again. The flux is summed in whole numbers, so the light is the same to the last bit as when all is drawn.
    sealed partial class TexelLinkedGiRuntime {
        // The parts of a view are whole groups of CSInject, so that its two parts share no pixel and miss none.
        const int PartSize = 8;
        // How far around where a leaf was and is the part drawn again reaches, as a share of the leaf's largest side: the
        // further, the fewer times a swing outgrows it, and the more is drawn each time.
        const float PartMargin = 0.25f;

        // Per cube face, or the one view: the pixels drawn again, from (xy) up to (zw); empty where the leaf is not in view.
        readonly Vector4[] _parts = new Vector4[6];
        readonly Vector3[] _corners = new Vector3[8];

        /// <summary>Lights drawn again only where a leaf moved: for tests and the cost script.</summary>
        public int PartDraws { get; private set; }

        /// <summary>
        /// Draws a light again where a leaf moved, its old place and its new one in <see cref="DrawnLight.Moved"/>; false when that is not
        /// in the light's view, and its light stays.
        /// </summary>
        bool RecordLeafMoved(CommandBuffer commands, DrawnLight light) {
            TexelLinkedGiLights.Source source = light.Source;
            if (!FindParts(source, light.Moved)) {
                light.HasMoved = false;
                return false;
            }
            bool kept = light.HasRest && Contains(light.Part, light.Moved);
            if (!kept) {
                // What is kept is made anew, without all that a leaf has moved in here: the next swing then finds it made.
                Bounds part = light.Moved;
                part.Expand(2f * PartMargin * Mathf.Max(part.size.x, part.size.y, part.size.z));
                if (light.HasRest && light.Part.Intersects(part)) {
                    part.Encapsulate(light.Part);
                }
                light.Part = part;
            }
            FindParts(source, light.Part);
            light.HasMoved = false;

            commands.SetComputeBufferParam(_compute, _clearDirectKernel, Ids.WritableDirect, light.Direct);
            SetInjection(commands);
            Dispatch(commands, _clearDirectSampler, _clearDirectKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            if (_idMaterial == null || _giMesh.vertexCount == 0) {
                return true;
            }
            if (!kept) {
                RecordClearFlux(commands);
            }
            RenderTexture target = DrawViews(commands, source, kept, out int slices, out float scale);
            BindInject(commands, target, slices, scale);
            if (kept) {
                commands.CopyBuffer(light.Rest, _flux);
            } else {
                light.Rest ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination,
                    Mathf.Max(NodeCount, 1), 4) { name = "TexelLinkedGi Light Rest" };
                commands.SetComputeVectorArrayParam(_compute, Ids.InjectParts, _parts);
                commands.SetComputeVectorParam(_compute, Ids.InjectFirst, new Vector4(0f, 0f, 0f, 1f));
                Dispatch(commands, _injectSampler, _injectKernel, CeilDiv(ViewSize(target), PartSize), CeilDiv(ViewSize(target), PartSize), slices);
                commands.CopyBuffer(_flux, light.Rest);
                light.HasRest = true;
            }
            for (int slice = 0; slice < slices; slice++) {
                Vector4 part = _parts[slice];
                if (part.z > part.x && part.w > part.y) {
                    commands.SetComputeVectorParam(_compute, Ids.InjectFirst, new Vector4(part.x, part.y, slice, 0f));
                    Dispatch(commands, _injectSampler, _injectKernel, (int)(part.z - part.x) / PartSize, (int)(part.w - part.y) / PartSize, 1);
                }
            }
            RecordFluxToDirect(commands, light.Direct, Color.white, scale);
            if (kept) {
                PartDraws++;
            } else {
                Draws++;
            }
            return true;
        }

        // The pixels of each of a light's views that a box in the world can cover, in whole groups; whether there are any.
        bool FindParts(TexelLinkedGiLights.Source source, Bounds box) {
            System.Array.Clear(_parts, 0, _parts.Length);
            for (int corner = 0; corner < 8; corner++) {
                _corners[corner] = box.center + Vector3.Scale(box.extents, new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f));
            }
            if (source.Kind == TexelLinkedGiLights.Kind.Directional) {
                SunView(source, out Vector3 up, out float half, out _, out int size);
                _parts[0] = Part(_bounds.center, source.Forward, up, half, size, false);
                return _parts[0].z > _parts[0].x && _parts[0].w > _parts[0].y;
            }
            bool any = false;
            int faces = source.Kind == TexelLinkedGiLights.Kind.Point ? 6 : 1;
            float tangent = Mathf.Tan(ViewAngle(source) * 0.5f * Mathf.Deg2Rad);
            for (int face = 0; face < faces; face++) {
                FaceView(source, face, out Vector3 forward, out Vector3 up);
                _parts[face] = Part(source.Position, forward, up, tangent, InjectionSize, true);
                any |= _parts[face].z > _parts[face].x && _parts[face].w > _parts[face].y;
            }
            return any;
        }

        // The pixels of one view that the box of _corners covers: its corners before the near plane, and where its edges cross
        // that plane, are the corners of all of it that the view can show.
        Vector4 Part(Vector3 eye, Vector3 forward, Vector3 up, float half, int size, bool perspective) {
            Vector3 right = Vector3.Cross(up, forward);
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = -min;
            for (int a = 0; a < 8; a++) {
                Vector3 from = InView(_corners[a]);
                if (!perspective || from.z >= NearPlane) {
                    Add(from);
                }
                for (int axis = 1; perspective && axis < 8; axis <<= 1) {
                    if ((a & axis) != 0) {
                        continue;
                    }
                    Vector3 to = InView(_corners[a | axis]);
                    if ((from.z < NearPlane) != (to.z < NearPlane)) {
                        Vector3 crossing = Vector3.Lerp(from, to, (NearPlane - from.z) / (to.z - from.z));
                        crossing.z = NearPlane;
                        Add(crossing);
                    }
                }
            }
            if (min.x > max.x) {
                return Vector4.zero;
            }
            // A pixel more on every side, for the rounding of this and of the rasterizer.
            float x0 = Group(min.x, -1f, false), y0 = Group(min.y, -1f, false), x1 = Group(max.x, 1f, true), y1 = Group(max.y, 1f, true);
            return x1 > x0 && y1 > y0 ? new Vector4(x0, y0, x1, y1) : Vector4.zero;

            Vector3 InView(Vector3 point) => new Vector3(Vector3.Dot(point - eye, right), Vector3.Dot(point - eye, up), Vector3.Dot(point - eye, forward));

            void Add(Vector3 point) {
                Vector2 at = new Vector2(point.x, point.y) / (half * (perspective ? point.z : 1f));
                min = Vector2.Min(min, at);
                max = Vector2.Max(max, at);
            }

            float Group(float at, float more, bool end) {
                float pixel = Mathf.Clamp((at * 0.5f + 0.5f) * size + more, 0f, size) / PartSize;
                return (end ? Mathf.Ceil(pixel) : Mathf.Floor(pixel)) * PartSize;
            }
        }

        static bool Contains(Bounds outer, Bounds inner) => outer.Contains(inner.min) && outer.Contains(inner.max);
    }
}
