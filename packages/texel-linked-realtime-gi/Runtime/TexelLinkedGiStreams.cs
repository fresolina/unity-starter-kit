using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Gives each receiver the UV1 the bake laid out for it (TexelLinkedGiData.ReceiverUvs), as a vertex stream of its own over the
    /// mesh's: renderers that share a mesh can differ, and no mesh changes. In the Editor the streams are on the renderers only while
    /// something renders, so that scenes are saved, and baked, without them.
    /// </summary>
    sealed class TexelLinkedGiStreams {
        struct Entry {
            public MeshRenderer Receiver;
            /// <summary>Its place in the volume's receivers.</summary>
            public int Index;
            public Mesh Stream;
            /// <summary>The stream that was on the renderer before.</summary>
            public Mesh Before;
        }

        readonly Entry[] _entries;
#if UNITY_EDITOR
        // Contexts within contexts: a camera that renders while another does.
        int _depth;
#endif

        /// <summary>Makes the streams, and numbers the receivers that get one, from 1, for the shader; the others keep URP's ambient light.</summary>
        public TexelLinkedGiStreams(MeshRenderer[] receivers, TexelLinkedGiData data) {
            var entries = new List<Entry>(receivers.Length);
            for (int i = 0; i < receivers.Length && i + 1 < data.ReceiverUvFirst.Length; i++) {
                MeshRenderer receiver = receivers[i];
                int first = (int)data.ReceiverUvFirst[i], count = (int)data.ReceiverUvFirst[i + 1] - first;
                if (receiver == null || !receiver.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                    continue;
                }
                if (receiver.isPartOfStaticBatch) {
                    Debug.LogWarning($"{receiver.name} is statically batched, which drops the vertex stream its Texel Linked GI light needs: turn off its "
                        + "Batching Static. It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                if (filter.sharedMesh.vertexCount != count) {
                    Debug.LogWarning($"{receiver.name}'s mesh has changed since Texel Linked GI was baked: bake again. It keeps URP's ambient light "
                        + "until then.", receiver);
                    continue;
                }
                var stream = new Mesh { name = $"{receiver.name} (Texel Linked GI UV1)", hideFlags = HideFlags.DontSave };
                stream.SetVertexBufferParams(count, new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 2));
                stream.SetVertexBufferData(data.ReceiverUvs, first, 0, count);
                stream.UploadMeshData(true);
                receiver.SetShaderUserValue((uint)i + 1u);
                entries.Add(new Entry { Receiver = receiver, Index = i, Stream = stream });
            }
            _entries = entries.ToArray();
#if UNITY_EDITOR
            RenderPipelineManager.beginContextRendering += Begin;
            RenderPipelineManager.endContextRendering += End;
#else
            PutOn();
#endif
        }

        /// <summary>The receivers that got a stream, and their places in the volume's receivers: those that read its light.</summary>
        public IEnumerable<(MeshRenderer receiver, int index)> Readers {
            get {
                foreach (Entry entry in _entries) {
                    yield return (entry.Receiver, entry.Index);
                }
            }
        }

        public void Release() {
#if UNITY_EDITOR
            RenderPipelineManager.beginContextRendering -= Begin;
            RenderPipelineManager.endContextRendering -= End;
            if (_depth > 0) {
                TakeOff();
            }
            _depth = 0;
#else
            TakeOff();
#endif
            foreach (Entry entry in _entries) {
                if (entry.Receiver != null) {
                    entry.Receiver.SetShaderUserValue(0u);
                }
                if (Application.isPlaying) {
                    Object.Destroy(entry.Stream);
                } else {
                    Object.DestroyImmediate(entry.Stream);
                }
            }
        }

#if UNITY_EDITOR
        void Begin(ScriptableRenderContext context, List<Camera> cameras) {
            if (_depth++ == 0) {
                PutOn();
            }
        }

        void End(ScriptableRenderContext context, List<Camera> cameras) {
            if (_depth > 0 && --_depth == 0) {
                TakeOff();
            }
        }
#endif

        void PutOn() {
            for (int i = 0; i < _entries.Length; i++) {
                if (_entries[i].Receiver != null) {
                    _entries[i].Before = _entries[i].Receiver.additionalVertexStreams;
                    _entries[i].Receiver.additionalVertexStreams = _entries[i].Stream;
                }
            }
        }

        void TakeOff() {
            for (int i = 0; i < _entries.Length; i++) {
                // One that something else has put on meanwhile stays.
                if (_entries[i].Receiver != null && _entries[i].Receiver.additionalVertexStreams == _entries[i].Stream) {
                    _entries[i].Receiver.additionalVertexStreams = _entries[i].Before;
                }
                _entries[i].Before = null;
            }
        }
    }
}
