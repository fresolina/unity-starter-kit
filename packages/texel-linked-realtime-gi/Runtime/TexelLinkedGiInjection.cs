using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // The injection (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each light): each light draws the bake's GI
    // mesh into a target of light texture pixels from its point of view (TexelLinkedGiTexelId.shader), and the update's compute
    // passes add each pixel's flux to the texels, as irradiance, before the bounce.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>Pixels a side of a cube face or a spot light's view.</summary>
        public const int InjectionSize = 128;
        const int MaxSunSize = 2048;
        // A point light's six views lie side by side in one target, three across, and are drawn in one render pass, which a Quest 3 draws
        // a sixth faster than a pass each. TexelLinkedGiUpdate.compute's VIEWS_ACROSS.
        const int ViewsAcross = 3;
        const string TexelIdShaderPath = "TexelLinkedGi/TexelLinkedGiTexelId";
        const float NearPlane = 0.02f;
        const uint NoParent = 0xFFFFFFu;
        // TexelLinkedGiTexelId.shader's pass that draws a blocker: depth only.
        const int BlockerPass = 1;

        // Cube faces: where each looks, and its up.
        static readonly Vector3[] s_faceForward = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        static readonly Vector3[] s_faceUp = { Vector3.up, Vector3.up, Vector3.forward, Vector3.back, Vector3.up, Vector3.up };

        readonly ProfilingSampler _clearDirectSampler = new ProfilingSampler("TexelLinkedGi.ClearDirect");
        readonly ProfilingSampler _clearFluxSampler = new ProfilingSampler("TexelLinkedGi.ClearFlux");
        readonly ProfilingSampler _drawSampler = new ProfilingSampler("TexelLinkedGi.Draw");
        readonly ProfilingSampler _injectSampler = new ProfilingSampler("TexelLinkedGi.Inject");
        readonly ProfilingSampler[] _pushDownSamplers;
        readonly ProfilingSampler _directSampler = new ProfilingSampler("TexelLinkedGi.Direct");
        int _clearDirectKernel;
        int _clearFluxKernel;
        int _injectKernel;
        int _pushDownKernel;
        int _directKernel;
        Mesh _giMesh;
        Material _idMaterial;
        RenderTexture _faceIds;
        RenderTexture _sunIds;
        GraphicsBuffer _pixelTexels;
        GraphicsBuffer _nodeInfo;
        GraphicsBuffer _sides;
        GraphicsBuffer _flux;
        Bounds _bounds;
        float _texelSide;
        int _atlasWidth;
        int _atlasHeight;

        void CreateInjection(TexelLinkedGiData data, int fewestTriangles) {
            _clearDirectKernel = _compute.FindKernel("CSClearDirect");
            _clearFluxKernel = _compute.FindKernel("CSClearFlux");
            _injectKernel = _compute.FindKernel("CSInject");
            _pushDownKernel = _compute.FindKernel("CSPushDown");
            _directKernel = _compute.FindKernel("CSDirect");
            _atlasWidth = Mathf.Max(data.AtlasWidth, 1);
            _atlasHeight = Mathf.Max(data.AtlasHeight, 1);

            // Per light texture pixel, the texel it holds or copies, which light landing there goes to. Not for a hidden pixel whose
            // texel does not see it: sunlight on a buried board's edge lit the logs of a wall 3 m away.
            var pixelTexels = new uint[_atlasWidth * Mathf.Max(data.AtlasHeight, 1)];
            System.Array.Fill(pixelTexels, TexelLinkedGiData.NoNode);
            for (int t = 0; t < data.TexelCount; t++) {
                uint pixel = data.TexelPixels[t];
                pixelTexels[(pixel >> 16) * _atlasWidth + (pixel & 0xFFFFu)] = (uint)t;
            }
            for (int p = 0; p + 1 < data.Padding.Length - data.UnlitCount * 2; p += 2) {
                uint pixel = data.Padding[p];
                pixelTexels[(pixel >> 16) * _atlasWidth + (pixel & 0xFFFFu)] = data.Padding[p + 1];
            }
            _pixelTexels = Buffer(pixelTexels, 4);
            _sides = Buffer(data.TexelSides, 4);

            // Per node, its parent and its level.
            var info = new uint[Mathf.Max(data.NodeCount, 1)];
            System.Array.Fill(info, NoParent);
            for (int level = 0; level < data.LevelCount; level++) {
                for (int node = (int)data.LevelFirst[level]; node < data.LevelFirst[level + 1]; node++) {
                    info[node] = (info[node] & 0xFFFFFFu) | ((uint)level << 24);
                }
            }
            for (int node = data.TexelCount; node < data.NodeCount; node++) {
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    if (data.Child(node, slot, out int child, out _)) {
                        info[child] = (info[child] & 0xFF000000u) | (uint)node;
                    }
                }
            }
            _nodeInfo = Buffer(info, 4);
            // Copied to and from what a light keeps while a leaf moves.
            _flux = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination,
                Mathf.Max(data.NodeCount, 1), 4);
            _buffers.Add(_flux);

            // The GI mesh: three vertices a triangle, positions in the world, in the order of its blocks (TexelLinkedGiBlocks.cs).
            int vertices = data.GiVertexCount;
            var positions = new Vector3[vertices];
            var normals = new Vector3[vertices];
            var atlas = new Vector2[vertices];
            var receiver = new Vector2[vertices];
            var indices = new int[vertices];
            _bounds = vertices > 0 ? new Bounds(data.GiVertices[0], Vector3.zero) : new Bounds();
            int[] order = CreateBlocks(data.GiVertices, vertices, fewestTriangles);
            for (int v = 0; v < vertices; v++) {
                int baked = order[v / 3] * 3 + v % 3;
                Vector4 position = data.GiVertices[baked * 3], place = data.GiVertices[baked * 3 + 1];
                positions[v] = position;
                atlas[v] = place;
                receiver[v] = new Vector2(position.w, 0f);
                normals[v] = data.GiVertices[baked * 3 + 2];
                indices[v] = v;
                _bounds.Encapsulate(positions[v]);
            }
            _giMesh = new Mesh {
                name = "Texel Linked GI mesh",
                indexFormat = vertices > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _giMesh.SetVertices(positions);
            _giMesh.SetNormals(normals);
            _giMesh.SetUVs(0, atlas);
            _giMesh.SetUVs(1, receiver);
            _giMesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            SetBlocks(_giMesh);
            _giMesh.bounds = _bounds;
            _texelSide = RoomTexelSide(data);

            var shader = Resources.Load<Shader>(TexelIdShaderPath);
            if (shader != null) {
                _idMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            _faceIds = IdTarget(InjectionSize * ViewsAcross, InjectionSize * 2);
        }

        // The mean texel of the rooms, as the side of a square. The exterior's, four times as long, count only where there is no room: in the mean
        // they made the sun's view too coarse for the rooms, whose window trims and shelves then got a whole pixel of sun or none.
        static float RoomTexelSide(TexelLinkedGiData data) {
            double area = 0.0, all = 0.0;
            int count = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                all += data.TexelPositions[t].w;
                if (data.TexelRooms[t] < data.RoomCount) {
                    area += data.TexelPositions[t].w;
                    count++;
                }
            }
            return count > 0 ? Mathf.Sqrt((float)(area / count)) : data.TexelCount > 0 ? Mathf.Sqrt((float)(all / data.TexelCount)) : 0.25f;
        }

        static RenderTexture IdTarget(int width, int height) {
            var target = new RenderTexture(new RenderTextureDescriptor(width, height, GraphicsFormat.R32G32B32A32_UInt, GraphicsFormat.D32_SFloat) {
                msaaSamples = 1,
            }) {
                name = "TexelLinkedGi Injection",
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };
            target.Create();
            return target;
        }

        /// <summary>
        /// Records the drawing of lights into <paramref name="direct"/>: each drawn, its flux scattered to the texels and their
        /// direct light summed; in white, or in each light's colour. With no lights, the direct light is cleared.
        /// </summary>
        void RecordDraw(CommandBuffer commands, GraphicsBuffer direct, TexelLinkedGiLights.Source[] sources, bool white) {
            SetInjection(commands);
            commands.SetComputeBufferParam(_compute, _clearDirectKernel, Ids.WritableDirect, direct);
            Dispatch(commands, _clearDirectSampler, _clearDirectKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            if (_idMaterial == null || _giMesh.vertexCount == 0) {
                return;
            }
            foreach (TexelLinkedGiLights.Source source in sources) {
                RecordClearFlux(commands);
                RenderTexture target = DrawViews(commands, source, false, out int slices, out float scale);
                BindInject(commands, target, slices, scale);
                commands.SetComputeVectorParam(_compute, Ids.InjectFirst, Vector4.zero);
                Dispatch(commands, _injectSampler, _injectKernel, CeilDiv(ViewSize(target), PartSize), CeilDiv(ViewSize(target), PartSize), slices);
                RecordFluxToDirect(commands, direct, white ? Color.white : source.Colour, scale);
            }
        }

        void SetInjection(CommandBuffer commands) {
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.NodeCount, NodeCount);
            commands.SetComputeIntParam(_compute, Ids.AtlasWidth, _atlasWidth);
            commands.SetComputeIntParam(_compute, Ids.AtlasHeight, _atlasHeight);
        }

        void RecordClearFlux(CommandBuffer commands) {
            commands.SetComputeBufferParam(_compute, _clearFluxKernel, Ids.Flux, _flux);
            Dispatch(commands, _clearFluxSampler, _clearFluxKernel, CeilDiv(NodeCount, GroupSize), 1, 1);
        }

        // Draws a light's views, or only the parts of them in _parts: the target, its views, and the flux' fixed point scale.
        RenderTexture DrawViews(CommandBuffer commands, TexelLinkedGiLights.Source source, bool parts, out int slices, out float scale) {
            RenderTexture target;
            _drawSampler.Begin(commands);
            if (source.Kind == TexelLinkedGiLights.Kind.Directional) {
                target = DrawSun(commands, source, parts, out float half);
                slices = 1;
                scale = int.MaxValue / (4f * half * half * 1.05f);
            } else {
                target = _faceIds;
                slices = source.Kind == TexelLinkedGiLights.Kind.Point ? 6 : 1;
                DrawFromPoint(commands, source, slices, parts);
                scale = int.MaxValue / (4f * Mathf.PI * 1.05f);
            }
            _drawSampler.End(commands);
            return target;
        }

        // The pixels a side of a view in a target.
        int ViewSize(RenderTexture target) => target == _faceIds ? InjectionSize : target.width;

        // Begins drawing into a target, cleared. What it held is not loaded, and its depth not kept, which a tiled GPU would pay for.
        static void BeginViews(CommandBuffer commands, RenderTexture target) {
            commands.SetRenderTarget(target, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, RenderBufferLoadAction.DontCare,
                RenderBufferStoreAction.DontCare);
            commands.ClearRenderTarget(true, true, Color.clear);
        }

        void BindInject(CommandBuffer commands, RenderTexture target, int slices, float scale) {
            commands.SetComputeTextureParam(_compute, _injectKernel, Ids.InjectIds, target);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.PixelTexels, _pixelTexels);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelPixels, _pixels);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelSides, _sides);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelPositions, _positions);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.NodeInfo, _nodeInfo);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.Flux, _flux);
            commands.SetComputeIntParam(_compute, Ids.IdsSize, ViewSize(target));
            commands.SetComputeIntParam(_compute, Ids.IdsSlices, slices);
            commands.SetComputeFloatParam(_compute, Ids.FluxScale, scale);
        }

        // The scattered flux spread over the texels, and added to the direct light.
        void RecordFluxToDirect(CommandBuffer commands, GraphicsBuffer direct, Color colour, float scale) {
            commands.SetComputeBufferParam(_compute, _pushDownKernel, Ids.NodeChildren, _nodeChildren);
            commands.SetComputeBufferParam(_compute, _pushDownKernel, Ids.Flux, _flux);
            for (int level = _levelFirst.Length - 2; level >= 1; level--) {
                int nodes = _levelFirst[level + 1] - _levelFirst[level];
                if (nodes <= 0) {
                    continue;
                }
                commands.SetComputeIntParam(_compute, Ids.LevelFirst, _levelFirst[level]);
                commands.SetComputeIntParam(_compute, Ids.LevelEnd, _levelFirst[level + 1]);
                Dispatch(commands, _pushDownSamplers[level], _pushDownKernel, CeilDiv(nodes, GroupSize), 1, 1);
            }
            commands.SetComputeBufferParam(_compute, _directKernel, Ids.Flux, _flux);
            commands.SetComputeBufferParam(_compute, _directKernel, Ids.TexelPositions, _positions);
            commands.SetComputeBufferParam(_compute, _directKernel, Ids.WritableDirect, direct);
            commands.SetComputeVectorParam(_compute, Ids.LightColour, colour);
            commands.SetComputeFloatParam(_compute, Ids.FluxScale, scale);
            Dispatch(commands, _directSampler, _directKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
        }

        // The whole angle of a point light's cube face or a spot light's view, in degrees.
        static float ViewAngle(TexelLinkedGiLights.Source source) =>
            source.Kind == TexelLinkedGiLights.Kind.Spot ? Mathf.Clamp(source.SpotAngle, 1f, 179f) : 90f;

        // Where a point light's cube face, or a spot light's view, looks, and its up.
        static void FaceView(TexelLinkedGiLights.Source source, int face, out Vector3 forward, out Vector3 up) {
            bool spot = source.Kind == TexelLinkedGiLights.Kind.Spot;
            forward = spot ? source.Forward : s_faceForward[face];
            up = spot ? Perpendicular(forward) : s_faceUp[face];
        }

        // The geometry and the blockers into a view, the index-th of the target that is set, only within a part of it if one is given.
        void DrawView(CommandBuffer commands, TexelLinkedGiLights.Source source, int index, Matrix4x4 view, Matrix4x4 projection, int size, bool inPart, Vector4 part) {
            float x = index % ViewsAcross * size, y = index / ViewsAcross * size;
            commands.SetViewport(new Rect(x, y, size, size));
            commands.SetViewProjectionMatrices(view, projection);
            commands.EnableScissorRect(inPart ? new Rect(x + part.x, y + part.y, part.z - part.x, part.w - part.y) : new Rect(x, y, size, size));
            DrawInView(commands, source, view, projection, size, inPart, part);
            commands.DisableScissorRect();
        }

        // A point light's six cube faces, or a spot light's one view, into the faces' target; or the parts of them in _parts.
        void DrawFromPoint(CommandBuffer commands, TexelLinkedGiLights.Source source, int faces, bool parts) {
            bool spot = source.Kind == TexelLinkedGiLights.Kind.Spot;
            float range = Mathf.Max(source.Range, 0.01f);
            float fov = ViewAngle(source);
            float tangent = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            // URP's spot attenuation: (cos angle - cos outer) / (cos inner - cos outer), squared.
            float cosOuter = Mathf.Cos(Mathf.Deg2Rad * source.SpotAngle * 0.5f);
            float cosInner = Mathf.Cos(Mathf.Deg2Rad * source.InnerSpotAngle * 0.5f);
            float spotScale = 1f / Mathf.Max(0.001f, cosInner - cosOuter);
            commands.SetGlobalVector(Ids.InjectLight, new Vector4(source.Position.x, source.Position.y, source.Position.z, spot ? 2f : 1f));
            commands.SetGlobalVector(Ids.InjectFade, new Vector4(1f / (range * range), spotScale, -cosOuter * spotScale, 0f));
            commands.SetGlobalVector(Ids.InjectSpot, source.Forward);
            commands.SetGlobalVector(Ids.InjectView, new Vector4(InjectionSize, tangent, 0f, 0f));
            Matrix4x4 projection = Matrix4x4.Perspective(fov, 1f, NearPlane, range);
            BeginViews(commands, _faceIds);
            for (int face = 0; face < faces; face++) {
                if (parts && _parts[face] == Vector4.zero) {
                    continue;
                }
                FaceView(source, face, out Vector3 forward, out Vector3 up);
                DrawView(commands, source, face, View(source.Position, forward, up), projection, InjectionSize, parts, _parts[face]);
            }
        }

        // A directional light's view of the volume, orthographic and about its middle: its up, half its width and depth in
        // metres, and its pixels a side, at least two to a texel of the rooms up to MaxSunSize.
        void SunView(TexelLinkedGiLights.Source source, out Vector3 up, out float half, out float depth, out int size) {
            Vector3 forward = source.Forward, extents = _bounds.extents;
            up = Perpendicular(forward);
            Vector3 right = Vector3.Cross(up, forward);
            half = 0f;
            depth = 0f;
            for (int corner = 0; corner < 8; corner++) {
                Vector3 offset = Vector3.Scale(extents, new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f));
                half = Mathf.Max(half, Mathf.Abs(Vector3.Dot(offset, right)), Mathf.Abs(Vector3.Dot(offset, up)));
                depth = Mathf.Max(depth, Mathf.Abs(Vector3.Dot(offset, forward)));
            }
            half = Mathf.Max(half, 0.01f);
            size = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.CeilToInt(4f * half / Mathf.Max(_texelSide, 0.01f))), InjectionSize, MaxSunSize);
        }

        /// <summary>The side of a pixel of a directional light's view, in metres: for tests.</summary>
        public float SunPixel(Vector3 forward) {
            SunView(TexelLinkedGiLights.Source.Directional(forward, Color.white), out _, out float half, out _, out int size);
            return 2f * half / size;
        }

        RenderTexture DrawSun(CommandBuffer commands, TexelLinkedGiLights.Source source, bool parts, out float half) {
            Vector3 forward = source.Forward;
            SunView(source, out Vector3 up, out half, out float depth, out int size);
            if (_sunIds == null || _sunIds.width != size) {
                if (_sunIds != null) {
                    _sunIds.Release();
                    DestroyObject(_sunIds);
                }
                _sunIds = IdTarget(size, size);
            }
            commands.SetGlobalVector(Ids.InjectLight, new Vector4(forward.x, forward.y, forward.z, 0f));
            commands.SetGlobalVector(Ids.InjectView, new Vector4(size, half, 0f, 0f));
            BeginViews(commands, _sunIds);
            Vector3 eye = _bounds.center - forward * (depth + 1f);
            DrawView(commands, source, 0, View(eye, forward, up), Matrix4x4.Ortho(-half, half, -half, half, 0f, 2f * depth + 2f), size, parts, _parts[0]);
            return _sunIds;
        }

        // A view matrix as Unity's cameras have it: looking down its -z.
        static Matrix4x4 View(Vector3 eye, Vector3 forward, Vector3 up) =>
            Matrix4x4.TRS(eye, Quaternion.LookRotation(forward, up), new Vector3(1f, 1f, -1f)).inverse;

        // A unit vector at right angles to a unit vector: world up, or forward for a vertical one, made perpendicular.
        static Vector3 Perpendicular(Vector3 v) {
            Vector3 candidate = Mathf.Abs(v.y) < 0.99f ? Vector3.up : Vector3.forward;
            return Vector3.Cross(Vector3.Cross(v, candidate), v).normalized;
        }

        void DisposeInjection() {
            if (_giMesh != null) {
                DestroyObject(_giMesh);
            }
            if (_idMaterial != null) {
                DestroyObject(_idMaterial);
            }
            foreach (RenderTexture target in new[] { _faceIds, _sunIds }) {
                if (target != null) {
                    target.Release();
                    DestroyObject(target);
                }
            }
        }

        static void DestroyObject(Object o) {
            if (Application.isPlaying) {
                Object.Destroy(o);
            } else {
                Object.DestroyImmediate(o);
            }
        }
    }
}
