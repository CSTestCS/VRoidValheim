using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidValheim
{
    /// <summary>
    /// Self contained loader for VRM 0.x and VRM 1.0 files (binary glTF 2.0) as exported by VRoid Studio.
    /// Builds a Unity hierarchy with skinned meshes, a Unity humanoid Avatar, spring bone and blink data.
    /// </summary>
    internal sealed class VrmLoader
    {
        private const uint GlbMagic = 0x46546C67;   // "glTF"
        private const uint ChunkJson = 0x4E4F534A;  // "JSON"
        private const uint ChunkBin = 0x004E4942;   // "BIN\0"

        private Dictionary<string, object> gltf;
        private readonly List<byte[]> buffers = new List<byte[]>();
        private string baseDir;
        private int flipAxis;        // component negated to go from glTF (right handed) to Unity (left handed)
        private int vrmVersion;

        private readonly List<object> nodesJson = new List<object>();
        private Transform[] nodes;
        private Texture2D[] images;
        private MaterialSource[] materials;
        private readonly Dictionary<int, List<string>> meshRendererPaths = new Dictionary<int, List<string>>();
        private GameObject root;
        private LoadedAvatar result;

        public static LoadedAvatar Load(string path)
        {
            return new VrmLoader().LoadInternal(path);
        }

        private LoadedAvatar LoadInternal(string path)
        {
            baseDir = Path.GetDirectoryName(path);
            ReadContainer(File.ReadAllBytes(path));

            var ext = Json.Obj(gltf, "extensions");
            if (Json.Has(ext, "VRMC_vrm")) vrmVersion = 1;
            else if (Json.Has(ext, "VRM")) vrmVersion = 0;
            else throw new Exception("This file has no VRM humanoid data (is it really a .vrm exported from VRoid Studio?)");

            // VRM 0.x models face -Z in glTF space (UniVRM converts by negating Z),
            // VRM 1.0 models face +Z (converted by negating X). Either way the result faces +Z in Unity.
            flipAxis = vrmVersion == 0 ? 2 : 0;

            result = new LoadedAvatar
            {
                FileName = Path.GetFileName(path),
                VrmVersion = vrmVersion,
            };
            result.Title = vrmVersion == 0
                ? Json.Str(Json.Obj(Json.Obj(ext, "VRM"), "meta"), "title")
                : Json.Str(Json.Obj(Json.Obj(ext, "VRMC_vrm"), "meta"), "name");
            if (string.IsNullOrEmpty(result.Title)) result.Title = Path.GetFileNameWithoutExtension(path);

            root = new GameObject("VRoidAvatar_" + Path.GetFileNameWithoutExtension(path));
            root.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(root);
            result.Template = root;

            try
            {
                BuildNodes();
                images = new Texture2D[(Json.Arr(gltf, "images") ?? new List<object>()).Count];
                LoadMaterials();
                BuildMeshes();
                AssignMaterials();
                BuildHumanoid();
                if (vrmVersion == 0) ReadVrm0Secondary(); else ReadVrm1Springs();
                ReadBlink();
                BuildParts();

                // Free CPU copies of textures now that alpha-based triangle culling is done.
                foreach (var t in result.Textures) if (t) t.Apply(true, true);
            }
            catch
            {
                result.Destroy();
                throw;
            }
            return result;
        }

        // ----------------------------------------------------------------- container

        private void ReadContainer(byte[] data)
        {
            if (data.Length >= 12 && BitConverter.ToUInt32(data, 0) == GlbMagic)
            {
                int length = (int)BitConverter.ToUInt32(data, 8);
                int pos = 12;
                byte[] bin = null;
                string json = null;
                while (pos + 8 <= Math.Min(length, data.Length))
                {
                    int chunkLen = (int)BitConverter.ToUInt32(data, pos);
                    uint chunkType = BitConverter.ToUInt32(data, pos + 4);
                    pos += 8;
                    if (chunkType == ChunkJson) json = Encoding.UTF8.GetString(data, pos, chunkLen);
                    else if (chunkType == ChunkBin)
                    {
                        bin = new byte[chunkLen];
                        Buffer.BlockCopy(data, pos, bin, 0, chunkLen);
                    }
                    pos += chunkLen;
                }
                if (json == null) throw new Exception("GLB file has no JSON chunk");
                gltf = (Dictionary<string, object>)Json.Parse(json);
                var bufs = Json.Arr(gltf, "buffers") ?? new List<object>();
                for (int i = 0; i < bufs.Count; i++)
                {
                    string uri = Json.Str(bufs[i], "uri");
                    buffers.Add(uri == null && i == 0 ? bin : LoadUri(uri));
                }
            }
            else
            {
                // Plain .gltf text with embedded or side-by-side buffers.
                gltf = (Dictionary<string, object>)Json.Parse(Encoding.UTF8.GetString(data));
                foreach (var b in Json.Arr(gltf, "buffers") ?? new List<object>())
                    buffers.Add(LoadUri(Json.Str(b, "uri")));
            }
        }

        private byte[] LoadUri(string uri)
        {
            if (uri == null) return new byte[0];
            if (uri.StartsWith("data:", StringComparison.Ordinal))
            {
                int comma = uri.IndexOf(',');
                return Convert.FromBase64String(uri.Substring(comma + 1));
            }
            return File.ReadAllBytes(Path.Combine(baseDir, Uri.UnescapeDataString(uri)));
        }

        private ArraySegment<byte> BufferViewData(int bufferViewIndex, out int stride)
        {
            var bv = Json.Arr(gltf, "bufferViews")[bufferViewIndex];
            var buf = buffers[Json.Int(bv, "buffer", 0)];
            int offset = Json.Int(bv, "byteOffset", 0);
            int length = Json.Int(bv, "byteLength", buf.Length - offset);
            stride = Json.Int(bv, "byteStride", 0);
            return new ArraySegment<byte>(buf, offset, length);
        }

        // ----------------------------------------------------------------- accessors

        private static int ComponentCount(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                case "MAT2": return 4;
                case "MAT3": return 9;
                case "MAT4": return 16;
                default: throw new Exception("Unknown accessor type " + type);
            }
        }

        private static int ComponentSize(int componentType)
        {
            switch (componentType)
            {
                case 5120: case 5121: return 1;
                case 5122: case 5123: return 2;
                case 5125: case 5126: return 4;
                default: throw new Exception("Unknown component type " + componentType);
            }
        }

        private static double ReadComponent(byte[] b, int offset, int componentType, bool normalized)
        {
            switch (componentType)
            {
                case 5120: { sbyte v = (sbyte)b[offset]; return normalized ? Math.Max(v / 127.0, -1.0) : v; }
                case 5121: { byte v = b[offset]; return normalized ? v / 255.0 : v; }
                case 5122: { short v = BitConverter.ToInt16(b, offset); return normalized ? Math.Max(v / 32767.0, -1.0) : v; }
                case 5123: { ushort v = BitConverter.ToUInt16(b, offset); return normalized ? v / 65535.0 : v; }
                case 5125: return BitConverter.ToUInt32(b, offset);
                case 5126: return BitConverter.ToSingle(b, offset);
            }
            return 0;
        }

        /// <summary>Reads any accessor into a flat double array (count * components), including sparse data.</summary>
        private double[] ReadAccessor(int index, out int components)
        {
            var acc = Json.Arr(gltf, "accessors")[index];
            int count = Json.Int(acc, "count", 0);
            components = ComponentCount(Json.Str(acc, "type"));
            int ct = Json.Int(acc, "componentType", 5126);
            bool normalized = Json.Bool(acc, "normalized");
            int csize = ComponentSize(ct);
            var result = new double[count * components];

            int bvIndex = Json.Int(acc, "bufferView", -1);
            if (bvIndex >= 0)
            {
                var seg = BufferViewData(bvIndex, out int stride);
                if (stride == 0) stride = csize * components;
                int start = seg.Offset + Json.Int(acc, "byteOffset", 0);
                for (int i = 0; i < count; i++)
                {
                    int ofs = start + i * stride;
                    for (int c = 0; c < components; c++)
                        result[i * components + c] = ReadComponent(seg.Array, ofs + c * csize, ct, normalized);
                }
            }

            var sparse = Json.Obj(acc, "sparse");
            if (sparse != null)
            {
                int scount = Json.Int(sparse, "count", 0);
                var idx = Json.Obj(sparse, "indices");
                var val = Json.Obj(sparse, "values");
                var iseg = BufferViewData(Json.Int(idx, "bufferView", 0), out _);
                var vseg = BufferViewData(Json.Int(val, "bufferView", 0), out _);
                int ict = Json.Int(idx, "componentType", 5125);
                int isize = ComponentSize(ict);
                int istart = iseg.Offset + Json.Int(idx, "byteOffset", 0);
                int vstart = vseg.Offset + Json.Int(val, "byteOffset", 0);
                for (int s = 0; s < scount; s++)
                {
                    int target = (int)ReadComponent(iseg.Array, istart + s * isize, ict, false);
                    for (int c = 0; c < components; c++)
                        result[target * components + c] = ReadComponent(vseg.Array, vstart + (s * components + c) * csize, ct, normalized);
                }
            }
            return result;
        }

        private Vector3[] ReadVec3(int accessor, bool isDirectionOrPosition = true)
        {
            var d = ReadAccessor(accessor, out int n);
            var r = new Vector3[d.Length / n];
            for (int i = 0; i < r.Length; i++)
            {
                var v = new Vector3((float)d[i * n], (float)d[i * n + 1], (float)d[i * n + 2]);
                r[i] = isDirectionOrPosition ? FlipVec(v) : v;
            }
            return r;
        }

        private int[] ReadInts(int accessor)
        {
            var d = ReadAccessor(accessor, out _);
            var r = new int[d.Length];
            for (int i = 0; i < d.Length; i++) r[i] = (int)d[i];
            return r;
        }

        // ----------------------------------------------------------------- coordinate conversion

        private Vector3 FlipVec(Vector3 v)
        {
            v[flipAxis] = -v[flipAxis];
            return v;
        }

        private Quaternion FlipQuat(Quaternion q)
        {
            // A rotation axis is a pseudo vector: mirrored and negated.
            if (flipAxis == 0) return new Quaternion(q.x, -q.y, -q.z, q.w);
            return new Quaternion(-q.x, -q.y, q.z, q.w);
        }

        private Matrix4x4 FlipMatrix(Matrix4x4 m)
        {
            for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
            {
                bool neg = (r == flipAxis) ^ (c == flipAxis);
                if (neg) m[r, c] = -m[r, c];
            }
            return m;
        }

        private static Matrix4x4 MatrixFromArray(double[] d, int start)
        {
            var m = new Matrix4x4();
            for (int i = 0; i < 16; i++) m[i] = (float)d[start + i]; // both column major
            return m;
        }

        // ----------------------------------------------------------------- nodes

        private void BuildNodes()
        {
            var nodeList = Json.Arr(gltf, "nodes") ?? new List<object>();
            nodesJson.AddRange(nodeList);
            nodes = new Transform[nodeList.Count];
            var usedNames = new HashSet<string> { root.name };

            for (int i = 0; i < nodeList.Count; i++)
            {
                string name = Json.Str(nodeList[i], "name");
                if (string.IsNullOrEmpty(name)) name = "node_" + i;
                string unique = name;
                int k = 1;
                while (!usedNames.Add(unique)) unique = name + "_" + (k++);
                nodes[i] = new GameObject(unique).transform;
            }

            var parent = new int[nodeList.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = -1;
            for (int i = 0; i < nodeList.Count; i++)
            {
                var ch = Json.Arr(nodeList[i], "children");
                if (ch == null) continue;
                foreach (var c in ch) parent[(int)(double)c] = i;
            }

            for (int i = 0; i < nodeList.Count; i++)
            {
                var t = nodes[i];
                t.SetParent(parent[i] >= 0 ? nodes[parent[i]] : root.transform, false);
                var n = nodeList[i];
                var matrix = Json.Floats(n, "matrix");
                if (matrix != null && matrix.Length == 16)
                {
                    var m = new Matrix4x4();
                    for (int j = 0; j < 16; j++) m[j] = matrix[j];
                    m = FlipMatrix(m);
                    t.localPosition = m.GetColumn(3);
                    var sx = ((Vector3)m.GetColumn(0)).magnitude;
                    var sy = ((Vector3)m.GetColumn(1)).magnitude;
                    var sz = ((Vector3)m.GetColumn(2)).magnitude;
                    if (Vector3.Dot(Vector3.Cross(m.GetColumn(0), m.GetColumn(1)), m.GetColumn(2)) < 0) sx = -sx;
                    t.localScale = new Vector3(sx, sy, sz);
                    var fwd = (Vector3)m.GetColumn(2);
                    var up = (Vector3)m.GetColumn(1);
                    t.localRotation = fwd.sqrMagnitude > 0 && up.sqrMagnitude > 0 ? Quaternion.LookRotation(fwd, up) : Quaternion.identity;
                }
                else
                {
                    var tr = Json.Floats(n, "translation");
                    var ro = Json.Floats(n, "rotation");
                    var sc = Json.Floats(n, "scale");
                    if (tr != null) t.localPosition = FlipVec(new Vector3(tr[0], tr[1], tr[2]));
                    if (ro != null)
                    {
                        var q = FlipQuat(new Quaternion(ro[0], ro[1], ro[2], ro[3]));
                        // normalise defensively
                        float len = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                        t.localRotation = len > 1e-6f ? new Quaternion(q.x / len, q.y / len, q.z / len, q.w / len) : Quaternion.identity;
                    }
                    if (sc != null) t.localScale = new Vector3(sc[0], sc[1], sc[2]);
                }
            }
        }

        private string PathOf(Transform t)
        {
            var parts = new List<string>();
            while (t != null && t != root.transform)
            {
                parts.Add(t.name);
                t = t.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        // ----------------------------------------------------------------- images / materials

        private readonly HashSet<int> triedImages = new HashSet<int>();

        /// <summary>Decodes an image the first time a material uses it (normal maps etc. are never decoded).</summary>
        private Texture2D Image(int i)
        {
            var imgs = Json.Arr(gltf, "images") ?? new List<object>();
            if (i < 0 || i >= imgs.Count) return null;
            if (!triedImages.Add(i)) return images[i];
            {
                try
                {
                    byte[] bytes;
                    int bv = Json.Int(imgs[i], "bufferView", -1);
                    if (bv >= 0)
                    {
                        var seg = BufferViewData(bv, out _);
                        bytes = new byte[seg.Count];
                        Buffer.BlockCopy(seg.Array, seg.Offset, bytes, 0, seg.Count);
                    }
                    else bytes = LoadUri(Json.Str(imgs[i], "uri"));

                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, false);
                    if (!ImageConversion.LoadImage(tex, bytes, false))
                    {
                        Plugin.Log.LogWarning($"Could not decode image {i} in {result.FileName}");
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }
                    string name = Json.Str(imgs[i], "name");
                    tex.name = string.IsNullOrEmpty(name) ? "image_" + i : name;
                    tex.wrapMode = TextureWrapMode.Repeat;
                    tex.filterMode = FilterMode.Trilinear;
                    tex.anisoLevel = 4;
                    images[i] = tex;
                    result.Textures.Add(tex);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Image {i} failed to load: {e.Message}");
                }
            }
            return images[i];
        }

        private Texture2D TextureFromInfo(object texInfo)
        {
            if (texInfo == null) return null;
            int ti = Json.Int(texInfo, "index", -1);
            var textures = Json.Arr(gltf, "textures");
            if (ti < 0 || textures == null || ti >= textures.Count) return null;
            int src = Json.Int(textures[ti], "source", -1);
            return Image(src);
        }

        private void LoadMaterials()
        {
            var mats = Json.Arr(gltf, "materials") ?? new List<object>();
            materials = new MaterialSource[mats.Count];
            for (int i = 0; i < mats.Count; i++)
            {
                var m = mats[i];
                var pbr = Json.Obj(m, "pbrMetallicRoughness");
                var ms = new MaterialSource
                {
                    Name = Json.Str(m, "name") ?? "material_" + i,
                    MainTex = TextureFromInfo(Json.Obj(pbr, "baseColorTexture")),
                    AlphaMode = Json.Str(m, "alphaMode", "OPAQUE"),
                    AlphaCutoff = (float)Json.Num(m, "alphaCutoff", 0.5),
                    DoubleSided = Json.Bool(m, "doubleSided"),
                    EmissiveTex = TextureFromInfo(Json.Obj(m, "emissiveTexture")),
                };
                var bc = Json.Floats(pbr, "baseColorFactor");
                if (bc != null && bc.Length >= 4) ms.BaseColor = new Color(bc[0], bc[1], bc[2], bc[3]);
                var em = Json.Floats(m, "emissiveFactor");
                if (em != null && em.Length >= 3) ms.Emissive = new Color(em[0], em[1], em[2]);
                ApplyVrm0MaterialProperties(ms, i);
                ms.NeedsAlpha = ms.AlphaMode != "OPAQUE" || ms.BaseColor.a < 0.999f;
                materials[i] = ms;
                result.Materials.Add(ms);
            }
        }

        /// <summary>
        /// VRM 0.x keeps the real MToon render mode in extensions.VRM.materialProperties; some exporters
        /// leave the glTF alphaMode at OPAQUE, so trust the MToon settings when they say otherwise.
        /// </summary>
        private void ApplyVrm0MaterialProperties(MaterialSource ms, int index)
        {
            if (vrmVersion != 0) return;
            var props = Json.Arr(Json.Obj(Json.Obj(gltf, "extensions"), "VRM"), "materialProperties");
            if (props == null) return;
            object p = null;
            foreach (var cand in props)
                if (Json.Str(cand, "name") == ms.Name) { p = cand; break; }
            if (p == null && index < props.Count) p = props[index];
            if (p == null) return;

            string shader = Json.Str(p, "shader") ?? "";
            var floats = Json.Obj(p, "floatProperties");
            string mode = null;
            if (shader.Contains("MToon") && Json.Has(floats, "_BlendMode"))
            {
                int bm = (int)Json.Num(floats, "_BlendMode");
                mode = bm == 1 ? "MASK" : bm >= 2 ? "BLEND" : null;
            }
            else if (shader.Contains("Cutout")) mode = "MASK";
            else if (shader.Contains("Transparent")) mode = "BLEND";
            if (mode != null && ms.AlphaMode == "OPAQUE")
            {
                ms.AlphaMode = mode;
                if (mode == "MASK" && Json.Has(floats, "_Cutoff")) ms.AlphaCutoff = (float)Json.Num(floats, "_Cutoff", 0.5);
            }
        }

        private void CreateUnityMaterials(MaterialSource ms)
        {
            if (ms.OpaqueMat == null) ms.OpaqueMat = MaterialFactory.CreateOpaque(ms);
            if (ms.NeedsAlpha && ms.AlphaMat == null) ms.AlphaMat = MaterialFactory.CreateAlpha(ms);
        }

        private MaterialSource defaultMaterial;
        private MaterialSource MaterialAt(int index)
        {
            if (index >= 0 && index < materials.Length) return materials[index];
            if (defaultMaterial == null)
            {
                defaultMaterial = new MaterialSource { Name = "default" };
                result.Materials.Add(defaultMaterial);
            }
            return defaultMaterial;
        }

        // ----------------------------------------------------------------- meshes

        private readonly Dictionary<string, AvatarPart> partsByKey = new Dictionary<string, AvatarPart>();
        private readonly List<string> partOrder = new List<string>();
        private int rendererCounter;

        private void BuildMeshes()
        {
            var meshes = Json.Arr(gltf, "meshes") ?? new List<object>();
            var skins = Json.Arr(gltf, "skins") ?? new List<object>();

            for (int ni = 0; ni < nodesJson.Count; ni++)
            {
                int meshIndex = Json.Int(nodesJson[ni], "mesh", -1);
                if (meshIndex < 0 || meshIndex >= meshes.Count) continue;
                int skinIndex = Json.Int(nodesJson[ni], "skin", -1);
                var meshJson = meshes[meshIndex];

                Transform[] bones = null;
                Matrix4x4[] bindposes = null;
                if (skinIndex >= 0 && skinIndex < skins.Count)
                {
                    var skin = skins[skinIndex];
                    var joints = Json.Arr(skin, "joints");
                    bones = joints.Select(j => nodes[(int)(double)j]).ToArray();
                    bindposes = new Matrix4x4[bones.Length];
                    int ibm = Json.Int(skin, "inverseBindMatrices", -1);
                    if (ibm >= 0)
                    {
                        var d = ReadAccessor(ibm, out _);
                        for (int b = 0; b < bones.Length; b++) bindposes[b] = FlipMatrix(MatrixFromArray(d, b * 16));
                    }
                    else
                    {
                        for (int b = 0; b < bones.Length; b++)
                            bindposes[b] = bones[b].worldToLocalMatrix * root.transform.localToWorldMatrix;
                    }
                }

                var targetNames = Json.Arr(Json.Obj(meshJson, "extras"), "targetNames");
                var prims = Json.Arr(meshJson, "primitives") ?? new List<object>();
                for (int pi = 0; pi < prims.Count; pi++)
                {
                    try
                    {
                        BuildPrimitive(ni, meshIndex, Json.Str(meshJson, "name") ?? nodes[ni].name, prims[pi], pi, bones, bindposes, targetNames);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning($"Skipping primitive {pi} of mesh {meshIndex}: {e.Message}");
                    }
                }
            }
        }

        private void BuildPrimitive(int nodeIndex, int meshIndex, string meshName, object prim, int primIndex,
            Transform[] bones, Matrix4x4[] bindposes, List<object> targetNames)
        {
            int mode = Json.Int(prim, "mode", 4);
            if (mode != 4) return; // only triangle lists are used by VRoid

            var attrs = Json.Obj(prim, "attributes");
            int posAcc = Json.Int(attrs, "POSITION", -1);
            if (posAcc < 0) return;

            var positions = ReadVec3(posAcc);
            int vcount = positions.Length;
            Vector3[] normals = Json.Has(attrs, "NORMAL") ? ReadVec3(Json.Int(attrs, "NORMAL")) : null;
            Vector2[] uvs = null;
            if (Json.Has(attrs, "TEXCOORD_0"))
            {
                var d = ReadAccessor(Json.Int(attrs, "TEXCOORD_0"), out int n);
                uvs = new Vector2[vcount];
                for (int i = 0; i < vcount; i++) uvs[i] = new Vector2((float)d[i * n], 1f - (float)d[i * n + 1]);
            }
            double[] jointsD = null, weightsD = null;
            int jn = 0, wn = 0;
            if (bones != null && Json.Has(attrs, "JOINTS_0") && Json.Has(attrs, "WEIGHTS_0"))
            {
                jointsD = ReadAccessor(Json.Int(attrs, "JOINTS_0"), out jn);
                weightsD = ReadAccessor(Json.Int(attrs, "WEIGHTS_0"), out wn);
            }

            int[] indices;
            int idxAcc = Json.Int(prim, "indices", -1);
            if (idxAcc >= 0) indices = ReadInts(idxAcc);
            else
            {
                indices = new int[vcount];
                for (int i = 0; i < vcount; i++) indices[i] = i;
            }

            var matSrc = MaterialAt(Json.Int(prim, "material", -1));

            // Sort triangles by how their texture alpha looks: invisible, solid, or partly transparent.
            bool blendPlan = MaterialFactory.AlphaIsBlend;
            var classes = ClassifyTriangles(indices, uvs, matSrc, blendPlan);
            // No shader in the game can do transparency: cut the transparent areas out of the mesh itself.
            bool geometryCut = classes != null && !MaterialFactory.HasAlpha;
            var virt = new List<VirtualVertex>();
            var toCut = new List<int>();
            var mainList = new List<int>(indices.Length);
            var edgeList = new List<int>();
            bool anyNonSolid = false;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                byte cls = classes != null ? classes[t / 3] : (byte)1;
                if (cls != 1) anyNonSolid = true;
                if (cls == 0 && (Plugin.CullTransparentTriangles.Value || geometryCut)) continue; // fully transparent: not needed at all
                if (cls == 2 && geometryCut)
                {
                    toCut.Add(indices[t]); toCut.Add(indices[t + 1]); toCut.Add(indices[t + 2]);
                    continue;
                }
                var target = blendPlan && cls != 1 ? edgeList : mainList;
                target.Add(indices[t]); target.Add(indices[t + 1]); target.Add(indices[t + 2]);
            }
            if (toCut.Count > 0)
            {
                var cutPx = AlphaPixels(matSrc.MainTex);
                mainList.AddRange(TriangleCutter.CutAll(toCut, uvs, cutPx, cutPx != null ? matSrc.MainTex.width : 1, cutPx != null ? matSrc.MainTex.height : 1,
                    MaterialFactory.CutoffFor(matSrc), matSrc.BaseColor.a, vcount, virt));
            }
            if (anyNonSolid && Plugin.AutoDetectAlpha.Value) matSrc.NeedsAlpha = true;
            if (blendPlan && edgeList.Count > 0) matSrc.NeedsAlpha = true;
            indices = mainList.Concat(edgeList).ToArray();
            int mainTriCount = mainList.Count / 3;

            if (indices.Length < 3) return;

            // Compact: VRoid primitives share one big vertex buffer, keep only what this primitive uses.
            var remap = new Dictionary<int, int>();
            var used = new List<int>();
            for (int i = 0; i < indices.Length; i++)
            {
                if (!remap.TryGetValue(indices[i], out int ni))
                {
                    ni = used.Count;
                    remap[indices[i]] = ni;
                    used.Add(indices[i]);
                }
            }
            int nv = used.Count;
            bool doubleSided = matSrc.DoubleSided && Plugin.DuplicateDoubleSided.Value;
            int total = doubleSided ? nv * 2 : nv;

            // Vertices with index >= vcount were created by the triangle cutter and are blends of three originals.
            Vector3 V3(Vector3[] arr, int o)
            {
                if (o < vcount) return arr[o];
                var vv = virt[o - vcount];
                return arr[vv.A] * vv.WA + arr[vv.B] * vv.WB + arr[vv.C] * vv.WC;
            }
            BoneWeight BW(int o)
            {
                if (o < vcount) return MakeBoneWeight(jointsD, jn, weightsD, wn, o, bones.Length);
                var vv = virt[o - vcount];
                return BlendBoneWeights(
                    MakeBoneWeight(jointsD, jn, weightsD, wn, vv.A, bones.Length), vv.WA,
                    MakeBoneWeight(jointsD, jn, weightsD, wn, vv.B, bones.Length), vv.WB,
                    MakeBoneWeight(jointsD, jn, weightsD, wn, vv.C, bones.Length), vv.WC);
            }

            var vPos = new Vector3[total];
            var vNorm = normals != null ? new Vector3[total] : null;
            var vUv = uvs != null ? new Vector2[total] : null;
            var vBw = jointsD != null ? new BoneWeight[total] : null;
            for (int i = 0; i < nv; i++)
            {
                int o = used[i];
                vPos[i] = V3(positions, o);
                if (vNorm != null) vNorm[i] = o < vcount ? normals[o] : V3(normals, o).normalized;
                if (vUv != null) vUv[i] = o < vcount ? uvs[o] : virt[o - vcount].Uv;
                if (vBw != null) vBw[i] = BW(o);
            }
            if (doubleSided)
            {
                for (int i = 0; i < nv; i++)
                {
                    vPos[nv + i] = vPos[i];
                    if (vNorm != null) vNorm[nv + i] = -vNorm[i];
                    if (vUv != null) vUv[nv + i] = vUv[i];
                    if (vBw != null) vBw[nv + i] = vBw[i];
                }
            }

            // Submesh 0: solid triangles; submesh 1: partly transparent ones (only when alpha blending is used).
            int[] BuildTris(int from, int count)
            {
                var tl = new int[(doubleSided ? 2 : 1) * count * 3];
                for (int k = 0; k < count; k++)
                {
                    int t = from + k;
                    int a = remap[indices[t * 3]], b = remap[indices[t * 3 + 1]], c = remap[indices[t * 3 + 2]];
                    // Mirroring the axis flips the handedness, so reverse winding.
                    tl[k * 3] = a; tl[k * 3 + 1] = c; tl[k * 3 + 2] = b;
                    if (doubleSided)
                    {
                        int o = (count + k) * 3;
                        tl[o] = nv + a; tl[o + 1] = nv + b; tl[o + 2] = nv + c;
                    }
                }
                return tl;
            }
            int triCount = indices.Length / 3;
            var mainTris = BuildTris(0, mainTriCount);
            var edgeTris = BuildTris(mainTriCount, triCount - mainTriCount);
            bool split = edgeTris.Length > 0;

            var mesh = new Mesh { name = meshName + "_" + primIndex };
            if (total > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vPos;
            if (vNorm != null) mesh.normals = vNorm;
            if (vUv != null) mesh.uv = vUv;
            // White vertex colours: some fallback shaders (sprite/particle/UI) multiply by them.
            var white = new Color32[total];
            for (int i = 0; i < total; i++) white[i] = new Color32(255, 255, 255, 255);
            mesh.colors32 = white;
            if (vBw != null)
            {
                mesh.boneWeights = vBw;
                mesh.bindposes = bindposes;
            }
            if (split)
            {
                mesh.subMeshCount = 2;
                mesh.SetTriangles(mainTris, 0);
                mesh.SetTriangles(edgeTris, 1);
            }
            else mesh.triangles = mainTris;
            if (vNorm == null) mesh.RecalculateNormals();

            // Morph targets (blend shapes) – needed for blinking.
            var targets = Json.Arr(prim, "targets");
            if (targets != null)
            {
                var names = new HashSet<string>();
                for (int ti = 0; ti < targets.Count; ti++)
                {
                    var dPos = new Vector3[total];
                    var dNorm = new Vector3[total];
                    int tp = Json.Int(targets[ti], "POSITION", -1);
                    int tn = Json.Int(targets[ti], "NORMAL", -1);
                    if (tp >= 0)
                    {
                        var p = ReadVec3(tp);
                        for (int i = 0; i < nv; i++) dPos[i] = V3(p, used[i]);
                    }
                    if (tn >= 0)
                    {
                        var p = ReadVec3(tn);
                        for (int i = 0; i < nv; i++) dNorm[i] = V3(p, used[i]);
                    }
                    if (doubleSided)
                        for (int i = 0; i < nv; i++) { dPos[nv + i] = dPos[i]; dNorm[nv + i] = -dNorm[i]; }

                    string name = targetNames != null && ti < targetNames.Count && targetNames[ti] is string s ? s : "blendshape_" + ti;
                    string unique = name;
                    int k = 1;
                    while (!names.Add(unique)) unique = name + "_" + (k++);
                    mesh.AddBlendShapeFrame(unique, 100f, dPos, dNorm, null);
                }
            }
            mesh.RecalculateBounds();

            var go = new GameObject("VRV_Part_" + (rendererCounter++) + "_" + Sanitize(matSrc.Name));
            Transform parentT = bones != null ? root.transform : nodes[nodeIndex];
            go.transform.SetParent(parentT, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            pendingMaterials.Add((smr, matSrc, split, mainTris.Length > 0));
            smr.updateWhenOffscreen = true;
            smr.shadowCastingMode = ShadowCastingMode.On;
            smr.receiveShadows = true;
            if (bones != null)
            {
                smr.bones = bones;
                smr.rootBone = bones.Length > 0 ? bones[0] : null;
            }

            string path = PathOf(go.transform);
            if (!meshRendererPaths.TryGetValue(meshIndex, out var list)) meshRendererPaths[meshIndex] = list = new List<string>();
            list.Add(path);

            // Group by texture – this is what the player assigns to equipment slots.
            string key = matSrc.MainTex != null ? "tex:" + matSrc.MainTex.name : "mat:" + matSrc.Name;
            if (!partsByKey.TryGetValue(key, out var part))
            {
                part = new AvatarPart
                {
                    Key = key,
                    Texture = matSrc.MainTex,
                    DisplayName = matSrc.MainTex != null ? matSrc.MainTex.name : matSrc.Name,
                };
                partsByKey[key] = part;
                partOrder.Add(key);
            }
            part.RendererPaths.Add(path);
            if (!part.MaterialNames.Contains(matSrc.Name)) part.MaterialNames.Add(matSrc.Name);
        }

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }

        private static BoneWeight MakeBoneWeight(double[] j, int jn, double[] w, int wn, int v, int boneCount)
        {
            var idx = new int[4];
            var wt = new float[4];
            for (int k = 0; k < 4; k++)
            {
                idx[k] = k < jn ? (int)j[v * jn + k] : 0;
                wt[k] = k < wn ? (float)w[v * wn + k] : 0f;
                if (idx[k] < 0 || idx[k] >= boneCount) { idx[k] = 0; wt[k] = 0; }
            }
            // sort descending by weight
            for (int a = 0; a < 3; a++)
            for (int b = a + 1; b < 4; b++)
                if (wt[b] > wt[a])
                {
                    (wt[a], wt[b]) = (wt[b], wt[a]);
                    (idx[a], idx[b]) = (idx[b], idx[a]);
                }
            float sum = wt[0] + wt[1] + wt[2] + wt[3];
            if (sum <= 1e-6f) { wt[0] = 1f; sum = 1f; }
            return new BoneWeight
            {
                boneIndex0 = idx[0], weight0 = wt[0] / sum,
                boneIndex1 = idx[1], weight1 = wt[1] / sum,
                boneIndex2 = idx[2], weight2 = wt[2] / sum,
                boneIndex3 = idx[3], weight3 = wt[3] / sum,
            };
        }

        // ----------------------------------------------------------------- alpha analysis

        private readonly List<(SkinnedMeshRenderer smr, MaterialSource ms, bool split, bool hasMain)> pendingMaterials =
            new List<(SkinnedMeshRenderer, MaterialSource, bool, bool)>();
        private readonly Dictionary<Texture2D, Color32[]> alphaPixels = new Dictionary<Texture2D, Color32[]>();

        /// <summary>Pixels of a texture that contains transparency, or null if it is fully opaque.</summary>
        private Color32[] AlphaPixels(Texture2D tex)
        {
            if (tex == null) return null;
            if (alphaPixels.TryGetValue(tex, out var px)) return px;
            px = null;
            try
            {
                if (tex.isReadable)
                {
                    var all = tex.GetPixels32();
                    for (int i = 0; i < all.Length; i++)
                        if (all[i].a < 250) { px = all; break; }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug("Cannot read alpha of " + tex.name + ": " + e.Message);
            }
            alphaPixels[tex] = px;
            return px;
        }

        /// <summary>
        /// Per triangle: 0 = completely transparent, 1 = solid, 2 = partly transparent.
        /// Null when the material has no transparency at all.
        /// </summary>
        private byte[] ClassifyTriangles(int[] indices, Vector2[] uvs, MaterialSource m, bool blendPlan)
        {
            float baseA = m.BaseColor.a;
            var px = AlphaPixels(m.MainTex);
            if (uvs == null || (px == null && baseA >= 0.999f)) return null;

            int w = px != null ? m.MainTex.width : 1, h = px != null ? m.MainTex.height : 1;
            float cut = MaterialFactory.CutoffFor(m);
            float low = blendPlan ? 0.02f : cut;
            float high = blendPlan ? 0.98f : cut;

            float Alpha(Vector2 uv)
            {
                if (px == null) return baseA;
                int x = (int)Math.Floor(uv.x * w) % w; if (x < 0) x += w;
                int y = (int)Math.Floor(uv.y * h) % h; if (y < 0) y += h;
                return px[y * w + x].a / 255f * baseA;
            }

            var result = new byte[indices.Length / 3];
            var size = new Vector2(w, h);
            for (int t = 0; t < result.Length; t++)
            {
                Vector2 a = uvs[indices[t * 3]], b = uvs[indices[t * 3 + 1]], c = uvs[indices[t * 3 + 2]];
                float edge = Mathf.Max(Vector2.Scale(a - b, size).magnitude, Mathf.Max(Vector2.Scale(b - c, size).magnitude, Vector2.Scale(c - a, size).magnitude));
                int n = Mathf.Clamp(Mathf.CeilToInt(edge / 2f), 1, 32); // roughly one sample every 2 texels
                float minA = Alpha((a + b + c) / 3f), maxA = minA;
                for (int i = 0; i <= n && !(minA < low && maxA >= high); i++)
                for (int k = 0; k <= n - i; k++)
                {
                    float u = (float)i / n, v = (float)k / n;
                    float al = Alpha(a * u + b * v + c * (1f - u - v));
                    if (al < minA) minA = al;
                    if (al > maxA) maxA = al;
                }
                result[t] = maxA < low ? (byte)0 : minA >= high ? (byte)1 : (byte)2;
            }
            return result;
        }

        private static BoneWeight BlendBoneWeights(BoneWeight a, float wa, BoneWeight b, float wb, BoneWeight c, float wc)
        {
            var acc = new Dictionary<int, float>();
            void Add(int bone, float w) { if (w <= 0f) return; acc.TryGetValue(bone, out float cur); acc[bone] = cur + w; }
            foreach (var (bw, f) in new[] { (a, wa), (b, wb), (c, wc) })
            {
                Add(bw.boneIndex0, bw.weight0 * f); Add(bw.boneIndex1, bw.weight1 * f);
                Add(bw.boneIndex2, bw.weight2 * f); Add(bw.boneIndex3, bw.weight3 * f);
            }
            var top = acc.OrderByDescending(kv => kv.Value).Take(4).ToList();
            float sum = top.Sum(kv => kv.Value);
            if (sum <= 1e-6f) return a;
            var r = new BoneWeight();
            if (top.Count > 0) { r.boneIndex0 = top[0].Key; r.weight0 = top[0].Value / sum; }
            if (top.Count > 1) { r.boneIndex1 = top[1].Key; r.weight1 = top[1].Value / sum; }
            if (top.Count > 2) { r.boneIndex2 = top[2].Key; r.weight2 = top[2].Value / sum; }
            if (top.Count > 3) { r.boneIndex3 = top[3].Key; r.weight3 = top[3].Value / sum; }
            return r;
        }

        private void AssignMaterials()
        {
            bool blendPlan = MaterialFactory.AlphaIsBlend;
            foreach (var p in pendingMaterials)
            {
                CreateUnityMaterials(p.ms);
                var alpha = p.ms.AlphaMat != null ? p.ms.AlphaMat : p.ms.OpaqueMat;
                if (blendPlan)
                    p.smr.sharedMaterials = p.split ? new[] { p.ms.OpaqueMat, alpha } : new[] { p.ms.OpaqueMat };
                else
                    p.smr.sharedMaterial = p.ms.NeedsAlpha ? alpha : p.ms.OpaqueMat;
            }
            pendingMaterials.Clear();
        }

        // ----------------------------------------------------------------- humanoid

        private static readonly string[] Sides = { "left", "right" };

        /// <summary>Converts a VRM humanoid bone name to Unity's HumanTrait bone name.</summary>
        private string UnityHumanName(string vrmName)
        {
            if (string.IsNullOrEmpty(vrmName)) return null;
            foreach (var side in Sides)
            {
                if (!vrmName.StartsWith(side, StringComparison.Ordinal)) continue;
                string rest = vrmName.Substring(side.Length); // e.g. ThumbProximal
                string sideCap = side == "left" ? "Left" : "Right";
                string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
                foreach (var f in fingers)
                {
                    if (!rest.StartsWith(f, StringComparison.Ordinal)) continue;
                    string seg = rest.Substring(f.Length); // Proximal/Intermediate/Distal/Metacarpal
                    if (f == "Thumb" && vrmVersion == 1)
                    {
                        // VRM 1.0 renamed thumb bones: Metacarpal/Proximal/Distal => Unity Proximal/Intermediate/Distal
                        if (seg == "Metacarpal") seg = "Proximal";
                        else if (seg == "Proximal") seg = "Intermediate";
                    }
                    return sideCap + " " + f + " " + seg;
                }
                return sideCap + rest;
            }
            if (vrmName == "jaw") return null; // jaw retargeting tends to open mouths oddly
            return char.ToUpperInvariant(vrmName[0]) + vrmName.Substring(1);
        }

        private void BuildHumanoid()
        {
            var ext = Json.Obj(gltf, "extensions");
            var boneMap = new Dictionary<string, Transform>(); // unity human name -> transform
            if (vrmVersion == 0)
            {
                var hb = Json.Arr(Json.Obj(Json.Obj(ext, "VRM"), "humanoid"), "humanBones") ?? new List<object>();
                foreach (var b in hb)
                {
                    string hn = UnityHumanName(Json.Str(b, "bone"));
                    int node = Json.Int(b, "node", -1);
                    if (hn != null && node >= 0 && node < nodes.Length) boneMap[hn] = nodes[node];
                }
            }
            else
            {
                var hb = Json.Obj(Json.Obj(Json.Obj(ext, "VRMC_vrm"), "humanoid"), "humanBones") ?? new Dictionary<string, object>();
                foreach (var kv in hb)
                {
                    string hn = UnityHumanName(kv.Key);
                    int node = Json.Int(kv.Value, "node", -1);
                    if (hn != null && node >= 0 && node < nodes.Length) boneMap[hn] = nodes[node];
                }
            }

            var validNames = new HashSet<string>(HumanTrait.BoneName);
            var human = new List<HumanBone>();
            foreach (var kv in boneMap)
            {
                if (!validNames.Contains(kv.Key))
                {
                    Plugin.Log.LogDebug("Ignoring unknown humanoid bone " + kv.Key);
                    continue;
                }
                var h = new HumanBone { boneName = kv.Value.name, humanName = kv.Key };
                h.limit.useDefaultValues = true;
                human.Add(h);
            }

            var skeleton = new List<SkeletonBone>();
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                skeleton.Add(new SkeletonBone
                {
                    name = t.name,
                    position = t.localPosition,
                    rotation = t.localRotation,
                    scale = t.localScale,
                });
            }

            var desc = new HumanDescription
            {
                human = human.ToArray(),
                skeleton = skeleton.ToArray(),
                upperArmTwist = 0.5f,
                lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f,
                lowerLegTwist = 0.5f,
                armStretch = 0.05f,
                legStretch = 0.05f,
                feetSpacing = 0f,
                hasTranslationDoF = false,
            };

            var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
            avatar.name = result.Title + "_Avatar";
            if (!avatar.isValid || !avatar.isHuman)
                throw new Exception("Could not build a humanoid avatar from this VRM (missing required humanoid bones?)");
            result.Avatar = avatar;

            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var hbb = (HumanBodyBones)i;
                if (boneMap.TryGetValue(BoneNameFor(hbb), out var t)) result.HumanBonePaths[hbb] = PathOf(t);
            }
        }

        /// <summary>HumanBodyBones enum value to HumanTrait name (they differ only in spacing for fingers).</summary>
        internal static string BoneNameFor(HumanBodyBones b)
        {
            string s = b.ToString();
            foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            {
                int i = s.IndexOf(f, StringComparison.Ordinal);
                if (i > 0) return s.Substring(0, i) + " " + f + " " + s.Substring(i + f.Length);
            }
            return s;
        }

        // ----------------------------------------------------------------- spring bones

        private Vector3 SecondaryVec(object o, bool isArrayForm)
        {
            Vector3 v;
            if (isArrayForm)
            {
                var a = o as List<object>;
                if (a == null || a.Count < 3) return Vector3.zero;
                v = new Vector3((float)(double)a[0], (float)(double)a[1], (float)(double)a[2]);
                return FlipVec(v); // VRM 1.0 stores glTF space
            }
            // VRM 0.x stores these vectors already in Unity space.
            return new Vector3((float)Json.Num(o, "x"), (float)Json.Num(o, "y"), (float)Json.Num(o, "z"));
        }

        private void ReadVrm0Secondary()
        {
            var sec = Json.Obj(Json.Obj(Json.Obj(gltf, "extensions"), "VRM"), "secondaryAnimation");
            if (sec == null) return;

            foreach (var cg in Json.Arr(sec, "colliderGroups") ?? new List<object>())
            {
                var list = new List<ColliderDef>();
                int node = Json.Int(cg, "node", -1);
                if (node >= 0 && node < nodes.Length)
                    foreach (var c in Json.Arr(cg, "colliders") ?? new List<object>())
                        list.Add(new ColliderDef
                        {
                            Path = PathOf(nodes[node]),
                            Offset = SecondaryVec(Json.Obj(c, "offset"), false),
                            Radius = (float)Json.Num(c, "radius", 0.05),
                        });
                result.ColliderGroups.Add(list);
            }

            foreach (var g in Json.Arr(sec, "boneGroups") ?? new List<object>())
            {
                var gravDirObj = Json.Obj(g, "gravityDir");
                var proto = new SpringJointDef
                {
                    Stiffness = (float)Json.Num(g, "stiffiness", Json.Num(g, "stiffness", 1)),
                    GravityPower = (float)Json.Num(g, "gravityPower", 0),
                    GravityDir = gravDirObj != null ? SecondaryVec(gravDirObj, false) : Vector3.down,
                    Drag = (float)Json.Num(g, "dragForce", 0.4),
                    HitRadius = (float)Json.Num(g, "hitRadius", 0.02),
                };
                var colliderGroups = (Json.Arr(g, "colliderGroups") ?? new List<object>()).Select(x => (int)(double)x).ToList();
                foreach (var b in Json.Arr(g, "bones") ?? new List<object>())
                {
                    int ni = (int)(double)b;
                    if (ni < 0 || ni >= nodes.Length) continue;
                    var chain = new SpringChainDef();
                    chain.ColliderGroups.AddRange(colliderGroups);
                    AddVrm0Recursive(chain, nodes[ni], proto);
                    if (chain.Joints.Count > 0) result.Springs.Add(chain);
                }
            }
        }

        private void AddVrm0Recursive(SpringChainDef chain, Transform t, SpringJointDef proto)
        {
            var def = new SpringJointDef
            {
                Path = PathOf(t),
                Stiffness = proto.Stiffness,
                GravityPower = proto.GravityPower,
                GravityDir = proto.GravityDir,
                Drag = proto.Drag,
                HitRadius = proto.HitRadius,
            };
            // skip renderer objects we created
            Transform firstChild = null;
            foreach (Transform c in t)
                if (!c.name.StartsWith("VRV_Part_", StringComparison.Ordinal)) { firstChild = c; break; }

            if (firstChild != null) def.TailPath = PathOf(firstChild);
            else
            {
                var delta = t.position - (t.parent != null ? t.parent.position : t.position);
                var childPos = t.position + (delta.sqrMagnitude > 0 ? delta.normalized : Vector3.down) * 0.07f;
                def.VirtualTailLocal = t.InverseTransformPoint(childPos);
            }
            chain.Joints.Add(def);
            foreach (Transform c in t)
                if (!c.name.StartsWith("VRV_Part_", StringComparison.Ordinal)) AddVrm0Recursive(chain, c, proto);
        }

        private void ReadVrm1Springs()
        {
            var sb = Json.Obj(Json.Obj(gltf, "extensions"), "VRMC_springBone");
            if (sb == null) return;

            var colliders = new List<ColliderDef>();
            foreach (var c in Json.Arr(sb, "colliders") ?? new List<object>())
            {
                int node = Json.Int(c, "node", -1);
                var shape = Json.Obj(c, "shape");
                ColliderDef def = null;
                if (node >= 0 && node < nodes.Length)
                {
                    var sphere = Json.Obj(shape, "sphere");
                    var capsule = Json.Obj(shape, "capsule");
                    if (sphere != null)
                        def = new ColliderDef { Path = PathOf(nodes[node]), Offset = SecondaryVec(Json.Arr(sphere, "offset"), true), Radius = (float)Json.Num(sphere, "radius") };
                    else if (capsule != null)
                        def = new ColliderDef
                        {
                            Path = PathOf(nodes[node]),
                            Offset = SecondaryVec(Json.Arr(capsule, "offset"), true),
                            Radius = (float)Json.Num(capsule, "radius"),
                            IsCapsule = true,
                            Tail = SecondaryVec(Json.Arr(capsule, "tail"), true),
                        };
                }
                colliders.Add(def);
            }
            foreach (var g in Json.Arr(sb, "colliderGroups") ?? new List<object>())
            {
                var list = new List<ColliderDef>();
                foreach (var ci in Json.Arr(g, "colliders") ?? new List<object>())
                {
                    int i = (int)(double)ci;
                    if (i >= 0 && i < colliders.Count && colliders[i] != null) list.Add(colliders[i]);
                }
                result.ColliderGroups.Add(list);
            }

            foreach (var s in Json.Arr(sb, "springs") ?? new List<object>())
            {
                var joints = Json.Arr(s, "joints") ?? new List<object>();
                var chain = new SpringChainDef();
                chain.ColliderGroups.AddRange((Json.Arr(s, "colliderGroups") ?? new List<object>()).Select(x => (int)(double)x));
                for (int i = 0; i < joints.Count; i++)
                {
                    int node = Json.Int(joints[i], "node", -1);
                    if (node < 0 || node >= nodes.Length) continue;
                    var t = nodes[node];
                    var gd = Json.Arr(joints[i], "gravityDir");
                    var def = new SpringJointDef
                    {
                        Path = PathOf(t),
                        Stiffness = (float)Json.Num(joints[i], "stiffness", 1),
                        GravityPower = (float)Json.Num(joints[i], "gravityPower", 0),
                        GravityDir = gd != null ? SecondaryVec(gd, true) : Vector3.down,
                        Drag = (float)Json.Num(joints[i], "dragForce", 0.5),
                        HitRadius = (float)Json.Num(joints[i], "hitRadius", 0),
                    };
                    if (i + 1 < joints.Count)
                    {
                        int next = Json.Int(joints[i + 1], "node", -1);
                        if (next >= 0 && next < nodes.Length) def.TailPath = PathOf(nodes[next]);
                    }
                    else
                    {
                        // Last joint is only a tail in VRM 1.0 – no simulation.
                        continue;
                    }
                    chain.Joints.Add(def);
                }
                if (chain.Joints.Count > 0) result.Springs.Add(chain);
            }
        }

        // ----------------------------------------------------------------- blink expression

        private void ReadBlink()
        {
            var ext = Json.Obj(gltf, "extensions");
            if (vrmVersion == 0)
            {
                var groups = Json.Arr(Json.Obj(Json.Obj(ext, "VRM"), "blendShapeMaster"), "blendShapeGroups");
                if (groups == null) return;
                foreach (var g in groups)
                {
                    string preset = (Json.Str(g, "presetName") ?? "").ToLowerInvariant();
                    if (preset != "blink") continue;
                    foreach (var b in Json.Arr(g, "binds") ?? new List<object>())
                        AddBlinkBind(Json.Int(b, "mesh", -1), Json.Int(b, "index", -1), (float)Json.Num(b, "weight", 100));
                    break;
                }
            }
            else
            {
                var blink = Json.Obj(Json.Obj(Json.Obj(Json.Obj(ext, "VRMC_vrm"), "expressions"), "preset"), "blink");
                if (blink == null) return;
                foreach (var b in Json.Arr(blink, "morphTargetBinds") ?? new List<object>())
                {
                    int node = Json.Int(b, "node", -1);
                    int mesh = node >= 0 && node < nodesJson.Count ? Json.Int(nodesJson[node], "mesh", -1) : -1;
                    AddBlinkBind(mesh, Json.Int(b, "index", -1), (float)Json.Num(b, "weight", 1) * 100f);
                }
            }
        }

        private void AddBlinkBind(int mesh, int index, float weight)
        {
            if (mesh < 0 || index < 0 || !meshRendererPaths.TryGetValue(mesh, out var paths)) return;
            foreach (var p in paths)
            {
                var smr = root.transform.Find(p)?.GetComponent<SkinnedMeshRenderer>();
                if (smr == null || smr.sharedMesh == null || index >= smr.sharedMesh.blendShapeCount) continue;
                result.Blink.Add(new BlendBind { RendererPath = p, ShapeIndex = index, Weight = weight });
            }
        }

        private void BuildParts()
        {
            foreach (var k in partOrder) result.Parts.Add(partsByKey[k]);
        }
    }
}
