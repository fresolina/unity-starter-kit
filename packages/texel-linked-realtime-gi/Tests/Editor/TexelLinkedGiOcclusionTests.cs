using System;
using System.Collections.Generic;
using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Contact occlusion (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion): what the bake traces next to a wall, the
    /// pages it is kept in, and how Texel Linked GI/Lit applies it.
    /// </summary>
    public class TexelLinkedGiOcclusionTests {
        static readonly Vector3 s_centre = new Vector3(300f, 5f, -700f);

        TestScene _scene;
        readonly List<Object> _created = new List<Object>();
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            foreach (GraphicsBuffer buffer in _buffers) {
                buffer.Release();
            }
            _buffers.Clear();
            TexelLinkedGiVolume.BindGlobals();
        }

        [Test]
        public void TheFloorBesideAWallDarkensTowardsIt() {
            // A wall 20 cm thick standing on a floor slab, off the texel grid: the floor's points in front of it read as open
            // as cosine-weighted rays of 12 cm, each blocking by 1 - t / 12 cm, find an endless wall at their distance.
            const float wallX = 0.37f, face = wallX - 0.1f, radius = 0.12f;
            Material grey = _scene.Material(0.5f);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f), grey);
            _scene.Slab(s_centre + new Vector3(wallX, 0.5f, 0f), new Vector3(0.2f, 1f, 2f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(6f, 3f, 6f), rays: 64);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume);
            Assert.That(result.AoPoints, Is.Not.Null, "traced on the GPU");
            Vector3 origin = s_centre + new Vector3(0f, 1f, 0f);
            int checkedPoints = 0;
            float worst = 0f;
            string worstAt = "";
            for (int i = 0; i < result.AoPoints.Length; i++) {
                Vector4 point = result.AoPoints[i];
                Vector3 p = (Vector3)point + origin - s_centre;
                if (point.w == 0f || Mathf.Abs(p.y) > 1e-3f || Mathf.Abs(p.z) > 0.7f || p.x > face || p.x < face - 0.2f) {
                    continue;
                }
                float d = face - p.x;
                if (d < 0.005f || result.AoOpen[i] < 0f) {
                    continue;
                }
                float expected = OpenBesideAWall(d, radius);
                float error = Mathf.Abs(result.AoOpen[i] - expected);
                if (error > worst) {
                    worst = error;
                    worstAt = $"{d * 100f:F1} cm from the wall: {result.AoOpen[i]:F3} for {expected:F3}";
                }
                checkedPoints++;
            }
            Assert.That(checkedPoints, Is.GreaterThan(100), "points on the floor in front of the wall");
            Assert.That(worst, Is.LessThan(0.05f), worstAt);
            Assert.That(OpenBesideAWall(0.02f, radius), Is.LessThan(OpenBesideAWall(0.1f, radius)), "darker towards the wall");
            TexelLinkedGiData data = result.Data;
            Assert.That(data.AoCount, Is.GreaterThan(0), "the floor at the wall keeps occlusion");
            Assert.That(data.AoCount, Is.LessThan(data.TexelCount / 2), "the open floor keeps none");
        }

        [Test]
        public void PagedOcclusionReadsAsTheDenseTextureDoes() {
            // 3 x 2 blocks of light pixels, with occlusion in the corners, on both sides of block edges and in one middle
            // (Baked GI's test).
            const int width = 24, height = 16, side = TexelLinkedGiData.AoSide, page = TexelLinkedGiOcclusion.PageSide;
            var places = new (int x, int y)[] { (0, 0), (23, 15), (7, 3), (8, 3), (16, 8), (12, 4) };
            var random = new System.Random(1);
            uint[] pixels = places.Select(p => (uint)(p.x | p.y << 16)).ToArray();
            byte[] blocks = Enumerable.Range(0, places.Length * side * side).Select(_ => (byte)random.Next(200)).ToArray();
            byte[] dense = Enumerable.Repeat((byte)255, width * side * height * side).ToArray();
            for (int i = 0; i < places.Length; i++) {
                for (int j = 0; j < side * side; j++) {
                    dense[(places[i].y * side + j / side) * width * side + places[i].x * side + j % side] = blocks[i * side * side + j];
                }
            }
            Texture2D texture = TexelLinkedGiOcclusion.Pages(pixels, blocks, width, height, true, out uint[] table);
            _created.Add(texture);
            byte[] paged = texture.GetPixelData<byte>(0).ToArray();
            int wide = texture.width / page;

            static float Sample(byte[] values, int width, float x, float y) {
                int height = values.Length / width;
                float u = x - 0.5f, v = y - 0.5f;
                int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v);
                float At(int i, int j) => values[Mathf.Clamp(j, 0, height - 1) * width + Mathf.Clamp(i, 0, width - 1)];
                return Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), u - x0), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), u - x0), v - y0);
            }
            // As TexelLinkedGiAo in TexelLinkedGiLit.hlsl, at places an eighth of an occlusion value apart over the texture.
            for (float y = 0f; y <= height; y += 1f / 32f) {
                for (float x = 0f; x <= width; x += 1f / 32f) {
                    int bx = (int)(Mathf.Min(x, width - 0.5f) / 8f), by = (int)(Mathf.Min(y, height - 0.5f) / 8f);
                    uint at = table[by * 3 + bx];
                    float value = 255f;
                    if (at != 0) {
                        int p = (int)at - 1;
                        value = Sample(paged, texture.width, p % wide * page + 1 + (x - bx * 8) * side, p / wide * page + 1 + (y - by * 8) * side);
                    }
                    float expected = Sample(dense, width * side, x * side, y * side);
                    if (Mathf.Abs(expected - value) > 0.01f) {
                        Assert.Fail($"at light pixel {x}, {y}: {value} for {expected}");
                    }
                }
            }
        }

        [Test]
        public void AnOpenBlockTakesNoPage() {
            // One pixel with occlusion in the corner of 3 x 2 blocks: its own block takes a page, the five others none.
            var block = Enumerable.Repeat((byte)100, TexelLinkedGiData.AoSide * TexelLinkedGiData.AoSide).ToArray();
            Texture2D texture = TexelLinkedGiOcclusion.Pages(new[] { 0u }, block, 24, 16, false, out uint[] table);
            _created.Add(texture);
            Assert.That(table, Is.EqualTo(new uint[] { 1, 0, 0, 0, 0, 0 }));
            Assert.That(texture.width, Is.EqualTo(TexelLinkedGiOcclusion.PageSide), "one page");
        }

        [Test]
        public void ABrightCornerIsLighterThanADarkOne() {
            // The same occlusion, 0.5 raised to the strength 2, under a white and a black surface: the white one bounces light
            // back out of its corner (the multi-bounce fit), the black one keeps all of it.
            const float ao = 128f / 255f;
            float white = IndirectOcclusion(0.9f, ao, 1u), black = IndirectOcclusion(0.1f, ao, 1u);
            Assert.That(white, Is.EqualTo(MultiBounce(ao * ao, 0.9f)).Within(0.03f), "the white surface");
            Assert.That(black, Is.EqualTo(MultiBounce(ao * ao, 0.1f)).Within(0.03f), "the black surface");
            Assert.That(white, Is.GreaterThan(black + 0.05f));
        }

        [Test]
        public void ProbeReadersAreNotDarkened() {
            // A renderer without a rect reads URP's ambient probe: contact occlusion leaves it as it is.
            const float ao = 64f / 255f;
            Assert.That(IndirectOcclusion(0.5f, ao, 0u), Is.EqualTo(1f).Within(0.01f));
        }

        // How Texel Linked GI/Lit darkens a quad's indirect diffuse light, with its whole light texture under contact occlusion
        // of the given value: the change of its colour between two lights, against the change without occlusion. A user
        // value of 0 makes it a probe reader, whose light is URP's ambient probe; then the comparison is with the occlusion off.
        float IndirectOcclusion(float albedo, float ao, uint userValue) {
            Material material = _scene.Material(albedo);
            material.SetFloat("_Smoothness", 0f);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _created.Add(quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            Mesh mesh = Object.Instantiate(quad.GetComponent<MeshFilter>().sharedMesh);
            _created.Add(mesh);
            mesh.uv2 = mesh.uv;
            quad.GetComponent<MeshFilter>().sharedMesh = mesh;
            quad.transform.position = s_centre + new Vector3(0f, 0f, 2f);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.SetShaderUserValue(userValue);
            var rects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);
            _buffers.Add(rects);
            rects.SetData(new[] { Vector4.zero, new Vector4(1f, 1f, 0f, 0f) });
            var light = new Texture2D(4, 4, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Bilinear };
            _created.Add(light);
            const int lightSide = 4, side = TexelLinkedGiData.AoSide;
            var pixels = new uint[lightSide * lightSide];
            for (int p = 0; p < pixels.Length; p++) {
                pixels[p] = (uint)(p % lightSide | (p / lightSide) << 16);
            }
            byte[] blocks = Enumerable.Repeat((byte)Mathf.RoundToInt(ao * 255f), pixels.Length * side * side).ToArray();
            Texture2D pages = TexelLinkedGiOcclusion.Pages(pixels, blocks, lightSide, lightSide, false, out uint[] table);
            _created.Add(pages);
            var tableBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, table.Length, 4);
            _buffers.Add(tableBuffer);
            tableBuffer.SetData(table);
            var cameraObject = new GameObject("Camera");
            _created.Add(cameraObject);
            var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _created.Add(target);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.transform.position = s_centre;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.fieldOfView = 20f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.targetTexture = target;
            Shader.SetGlobalBuffer("_TexelLinkedGiRects", rects);
            Shader.SetGlobalInteger("_TexelLinkedGiRectCount", 2);
            // No readers, but a buffer: a draw whose shader has one unbound does not draw.
            Shader.SetGlobalBuffer("_TexelLinkedGiReaders", rects);
            Shader.SetGlobalInteger("_TexelLinkedGiReaderCount", 0);
            Shader.SetGlobalInteger("_TexelLinkedGiReflectionsFollowLight", 0);
            Shader.SetGlobalTexture("_TexelLinkedGiLight", light);
            Shader.SetGlobalTexture("_TexelLinkedGiAo", pages);
            Shader.SetGlobalBuffer("_TexelLinkedGiAoTable", tableBuffer);
            Shader.SetGlobalVector("_TexelLinkedGiAoSize", new Vector4(lightSide, lightSide, 1f / pages.width, 1f / pages.height));
            Shader.SetGlobalInteger("_TexelLinkedGiAoBlocksWide", TexelLinkedGiOcclusion.BlocksWide(lightSide));
            Shader.SetGlobalInteger("_TexelLinkedGiAoPagesWide", pages.width / TexelLinkedGiOcclusion.PageSide);
            Shader.SetGlobalFloat("_TexelLinkedGiAoStrength", 2f);
            Shader.SetGlobalFloat("_TexelLinkedGiAoDirect", 0f);
            Shader.EnableKeyword(TexelLinkedGiVolume.Keyword);
            float Change(uint on) {
                Shader.SetGlobalInteger("_TexelLinkedGiAoOn", (int)on);
                if (userValue == 0u) {
                    // A probe reader: its light is the ambient probe's, which a render cannot change, so the change is
                    // between the occlusion on and off with the probe as it is.
                    return Render(camera, light, 0.25f);
                }
                return Render(camera, light, 0.5f) - Render(camera, light, 0.25f);
            }
            float off = Change(0u), on = Change(1u);
            // The next call's quad stands where this one did.
            Object.DestroyImmediate(quad);
            Object.DestroyImmediate(cameraObject);
            return on / off;
        }

        // The GTAO paper's fit, as TexelLinkedGiMultiBounce does it, averaged over the colours as TexelLinkedGiAoFactor does.
        static float MultiBounce(float ao, float albedo) {
            float a = 2.0404f * albedo - 0.3324f, b = -4.7951f * albedo + 0.6417f, c = 2.7552f * albedo + 0.6903f;
            return Mathf.Max(ao, ((ao * a + b) * ao + c) * ao);
        }

        // How open a point on a floor is to cosine-weighted rays as long as the radius, beside an endless wall at the given
        // distance, each blocking by 1 - t / radius: by integration over the hemisphere.
        static float OpenBesideAWall(float distance, float radius) {
            const int steps = 400;
            double blocked = 0.0;
            for (int i = 0; i < steps; i++) {
                for (int j = 0; j < steps; j++) {
                    float u1 = (i + 0.5f) / steps, u2 = (j + 0.5f) / steps;
                    float x = Mathf.Sqrt(u1) * Mathf.Cos(2f * Mathf.PI * u2);
                    if (x <= 0f) {
                        continue;
                    }
                    float t = distance / x;
                    if (t < radius) {
                        blocked += 1.0 - t / radius;
                    }
                }
            }
            return 1f - (float)(blocked / (steps * steps));
        }

        // The quad's colour at the middle of the view with the light texture filled with the given light, linear.
        static float Render(Camera camera, Texture2D light, float value) {
            var fill = new Color[light.width * light.height];
            Array.Fill(fill, new Color(value, value, value, 1f));
            light.SetPixels(fill);
            light.Apply();
            camera.Render();
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = camera.targetTexture;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
            RenderTexture.active = active;
            float red = pixel.GetPixel(0, 0).r;
            Object.DestroyImmediate(pixel);
            return red;
        }
    }
}
