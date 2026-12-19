using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>A vertex created by <see cref="TriangleCutter"/>: a blend of three original vertices.</summary>
    internal struct VirtualVertex
    {
        public int A, B, C;
        public float WA, WB, WC;
        public Vector2 Uv;
    }

    /// <summary>
    /// Shader-free alpha cut-out. Recursively splits a partly transparent triangle into four, keeps the
    /// solid pieces and drops the transparent ones, down to about one texel. Used when the game has no shader
    /// variant that can discard pixels. Pure math, no game or engine objects, so it can be unit-tested.
    /// </summary>
    internal sealed class TriangleCutter
    {
        private const int MaxDepth = 10;
        private const int R = 1 << MaxDepth;
        public const int Budget = 300000; // max triangles produced per primitive
        private readonly float minEdge;     // smallest piece, in texels

        private readonly Vector2[] uvs;
        private readonly Color32[] px;
        private readonly int w, h;
        private readonly float cut, baseA;
        private readonly int vcount;
        private readonly List<VirtualVertex> virt;
        private readonly Dictionary<long, int> lookup = new Dictionary<long, int>();
        private int ia, ib, ic, triId;
        private Vector2 ua, ub, uc;
        private List<int> output;

        public int Produced { get; private set; }
        public bool OverBudget => Produced >= Budget;

        public TriangleCutter(Vector2[] uvs, Color32[] pixels, int width, int height, float cutoff, float baseAlpha, int vcount, List<VirtualVertex> virt, float minEdgeTexels = 1f)
        {
            minEdge = minEdgeTexels;
            this.uvs = uvs;
            px = pixels;
            w = pixels != null ? width : 1;
            h = pixels != null ? height : 1;
            cut = cutoff;
            baseA = baseAlpha;
            this.vcount = vcount;
            this.virt = virt;
        }

        private float Alpha(Vector2 uv)
        {
            if (px == null) return baseA;
            int x = (int)Math.Floor(uv.x * w) % w; if (x < 0) x += w;
            int y = (int)Math.Floor(uv.y * h) % h; if (y < 0) y += h;
            return px[y * w + x].a / 255f * baseA;
        }

        private Vector2 UvAt(int gi, int gj)
        {
            float fa = (float)gi / R, fb = (float)gj / R;
            return ua * fa + ub * fb + uc * (1f - fa - fb);
        }

        /// <summary>Vertex at barycentric grid point (gi, gj) of the current triangle: A=(R,0), B=(0,R), C=(0,0).</summary>
        private int Vertex(int gi, int gj)
        {
            if (gi == R && gj == 0) return ia;
            if (gi == 0 && gj == R) return ib;
            if (gi == 0 && gj == 0) return ic;
            long key = ((long)triId << 24) | ((long)gi << 12) | (long)gj;
            if (lookup.TryGetValue(key, out int id)) return id;
            float fa = (float)gi / R, fb = (float)gj / R;
            virt.Add(new VirtualVertex { A = ia, B = ib, C = ic, WA = fa, WB = fb, WC = 1f - fa - fb, Uv = UvAt(gi, gj) });
            id = vcount + virt.Count - 1;
            lookup[key] = id;
            return id;
        }

        /// <summary>
        /// Cuts all triangles (flat index list). If the detail would exceed the budget, retries with larger
        /// minimum pieces so quality drops evenly instead of stopping half way.
        /// </summary>
        public static List<int> CutAll(List<int> tris, Vector2[] uvs, Color32[] pixels, int width, int height, float cutoff, float baseAlpha, int vcount, List<VirtualVertex> virt)
        {
            for (float minEdge = 1f; ; minEdge *= 2f)
            {
                virt.Clear();
                var cutter = new TriangleCutter(uvs, pixels, width, height, cutoff, baseAlpha, vcount, virt, minEdge);
                var result = new List<int>();
                for (int t = 0; t + 2 < tris.Count; t += 3) cutter.Cut(tris[t], tris[t + 1], tris[t + 2], result);
                if (!cutter.OverBudget || minEdge >= 64f) return result;
            }
        }

        /// <summary>Appends the kept pieces of triangle (a, b, c) to outList, same winding as the input.</summary>
        public void Cut(int a, int b, int c, List<int> outList)
        {
            ia = a; ib = b; ic = c;
            ua = uvs[a]; ub = uvs[b]; uc = uvs[c];
            triId++;
            output = outList;
            Recurse(R, 0, 0, R, 0, 0, 0);
        }

        private void Emit(int ai, int aj, int bi, int bj, int ci, int cj)
        {
            output.Add(Vertex(ai, aj)); output.Add(Vertex(bi, bj)); output.Add(Vertex(ci, cj));
            Produced++;
        }

        private void Recurse(int ai, int aj, int bi, int bj, int ci, int cj, int depth)
        {
            Vector2 pa = UvAt(ai, aj), pb = UvAt(bi, bj), pc = UvAt(ci, cj);
            var size = new Vector2(w, h);
            float edge = Mathf.Max(Vector2.Scale(pa - pb, size).magnitude, Mathf.Max(Vector2.Scale(pb - pc, size).magnitude, Vector2.Scale(pc - pa, size).magnitude));

            int n = Mathf.Clamp(Mathf.CeilToInt(edge / 1.5f), 1, 12);
            int above = 0, total = 0;
            for (int i = 0; i <= n; i++)
            for (int k = 0; k <= n - i; k++)
            {
                float u = (float)i / n, v = (float)k / n;
                if (Alpha(pa * u + pb * v + pc * (1f - u - v)) >= cut) above++;
                total++;
            }
            if (Alpha((pa + pb + pc) / 3f) >= cut) above++;
            total++;

            if (above == 0) return; // fully transparent
            bool leaf = above == total || depth >= MaxDepth || edge <= minEdge || Produced >= Budget;
            if (leaf)
            {
                if (above * 2 >= total) Emit(ai, aj, bi, bj, ci, cj); // keep pieces that are mostly solid
                return;
            }
            int abi = (ai + bi) / 2, abj = (aj + bj) / 2;
            int bci = (bi + ci) / 2, bcj = (bj + cj) / 2;
            int cai = (ci + ai) / 2, caj = (cj + aj) / 2;
            Recurse(ai, aj, abi, abj, cai, caj, depth + 1);
            Recurse(abi, abj, bi, bj, bci, bcj, depth + 1);
            Recurse(cai, caj, bci, bcj, ci, cj, depth + 1);
            Recurse(abi, abj, bci, bcj, cai, caj, depth + 1);
        }
    }
}
