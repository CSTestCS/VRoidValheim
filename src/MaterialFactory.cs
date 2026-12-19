using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidValheim
{
    internal enum TransparencyMode
    {
        Auto,   // alpha-test if the game supports it, otherwise cut the mesh
        Cutout, // only alpha-test (sharp edges)
        Blend,  // prefer alpha-blend (soft edges)
        Mesh,   // never rely on shaders: cut transparent areas out of the mesh
    }

    /// <summary>
    /// Creates Unity materials for VRM materials using shaders that ship with the game (no asset bundle needed).
    ///
    /// Unity strips shader variants that the game never uses, so a shader that exists can still
    /// silently ignore alpha (transparent texels then render black). To avoid that, every candidate is
    /// test-rendered off screen once. Only candidates that really draw the opaque texels and really
    /// skip the transparent ones are used.
    /// </summary>
    internal static class MaterialFactory
    {
        public const string Auto = "Auto";

        private static readonly string[] KnownShaders =
        {
            "Standard",
            "Custom/Creature",
            "Custom/Player",
            "Custom/Piece",
            "Legacy Shaders/Diffuse",
            "Mobile/Diffuse",
            "Unlit/Texture",
        };

        private sealed class Recipe
        {
            public string Name;
            public bool Blend;
            public Func<Material> Make; // returns a configured material without texture
            public bool IsStandard;
        }

        private static bool planned;
        private static Recipe opaqueRecipe, alphaRecipe;
        private static Material opaqueProto, alphaProto;

        public static string OpaqueMethod => opaqueRecipe?.Name ?? "?";
        public static string AlphaMethod => !planned ? "?" : alphaRecipe == null ? "cut out of the mesh (no game shader supports transparency)" : alphaRecipe.Name + (alphaRecipe.Blend ? " (blend)" : " (cutout)");

        /// <summary>True once the test has run while the player was in the world (where most game materials are loaded).</summary>
        public static bool PlannedInWorld { get; private set; }

        /// <summary>True when transparent parts are drawn with alpha blending (meshes are then split into solid + edge triangles).</summary>
        public static bool AlphaIsBlend { get { EnsurePlan(); return alphaRecipe != null && alphaRecipe.Blend; } }
        public static bool HasAlpha { get { EnsurePlan(); return alphaRecipe != null; } }
        public static bool IsPlanned => planned;

        public static List<string> AvailableShaders()
        {
            var list = new List<string> { Auto };
            foreach (var n in KnownShaders)
                if (Shader.Find(n) != null) list.Add(n);
            string cfg = Plugin.ShaderName.Value;
            if (!string.IsNullOrEmpty(cfg) && !list.Contains(cfg) && Shader.Find(cfg) != null) list.Add(cfg);
            return list;
        }

        public static void ResetPlan()
        {
            planned = false;
            opaqueRecipe = alphaRecipe = null;
            if (opaqueProto) UnityEngine.Object.Destroy(opaqueProto);
            if (alphaProto) UnityEngine.Object.Destroy(alphaProto);
            opaqueProto = alphaProto = null;
        }

        // ------------------------------------------------------------------ recipes

        private static void ConfigureStandard(Material m, string mode)
        {
            m.shaderKeywords = new string[0];
            switch (mode)
            {
                case "MASK":
                    m.SetFloat("_Mode", 1f);
                    m.SetOverrideTag("RenderType", "TransparentCutout");
                    m.SetInt("_SrcBlend", (int)BlendMode.One);
                    m.SetInt("_DstBlend", (int)BlendMode.Zero);
                    m.SetInt("_ZWrite", 1);
                    m.EnableKeyword("_ALPHATEST_ON");
                    m.renderQueue = (int)RenderQueue.AlphaTest;
                    break;
                case "BLEND":
                    m.SetFloat("_Mode", 2f);
                    m.SetOverrideTag("RenderType", "Transparent");
                    m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    m.SetInt("_ZWrite", 0);
                    m.EnableKeyword("_ALPHABLEND_ON");
                    m.renderQueue = (int)RenderQueue.Transparent;
                    break;
                default:
                    m.SetFloat("_Mode", 0f);
                    m.SetOverrideTag("RenderType", "");
                    m.SetInt("_SrcBlend", (int)BlendMode.One);
                    m.SetInt("_DstBlend", (int)BlendMode.Zero);
                    m.SetInt("_ZWrite", 1);
                    m.renderQueue = -1;
                    break;
            }
        }

        private static Recipe ShaderRecipe(string shaderName, string mode, bool blend)
        {
            var s = Shader.Find(shaderName);
            if (s == null) return null;
            bool std = shaderName == "Standard";
            return new Recipe
            {
                Name = shaderName,
                Blend = blend,
                IsStandard = std,
                Make = () =>
                {
                    var m = new Material(s);
                    if (std) ConfigureStandard(m, mode);
                    else if (mode == "MASK")
                    {
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        if (m.renderQueue < (int)RenderQueue.AlphaTest) m.renderQueue = (int)RenderQueue.AlphaTest;
                    }
                    return m;
                },
            };
        }

        /// <summary>Copies a material the game itself uses with alpha, so the needed shader variant is certainly in the build.</summary>
        private static Recipe CloneRecipe(Material src, bool blend)
        {
            string label = "game material '" + src.name + "' (" + src.shader.name + ")";
            return new Recipe
            {
                Name = label,
                Blend = blend,
                IsStandard = src.shader.name == "Standard",
                Make = () =>
                {
                    var m = new Material(src);
                    foreach (var prop in m.GetTexturePropertyNames())
                        if (prop != "_MainTex") m.SetTexture(prop, null);
                    foreach (var kw in new[] { "_NORMALMAP", "_EMISSION", "_METALLICGLOSSMAP", "_SPECGLOSSMAP", "_PARALLAXMAP", "_DETAIL_MULX2" })
                        m.DisableKeyword(kw);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
                    return m;
                },
            };
        }

        private static IEnumerable<Recipe> OpaqueCandidates()
        {
            string cfg = Plugin.ShaderName.Value;
            if (!string.IsNullOrEmpty(cfg) && cfg != Auto) yield return ShaderRecipe(cfg, "OPAQUE", false);
            foreach (var n in new[] { "Standard", "Legacy Shaders/Diffuse", "Mobile/Diffuse", "Custom/Creature", "Unlit/Texture", "Sprites/Default" })
                yield return ShaderRecipe(n, "OPAQUE", false);
        }

        private static IEnumerable<Recipe> CutoutCandidates()
        {
            string cfg = Plugin.ShaderName.Value;
            if (!string.IsNullOrEmpty(cfg) && cfg != Auto) yield return ShaderRecipe(cfg, "MASK", false);
            yield return ShaderRecipe("Standard", "MASK", false);
            foreach (var m in GameMaterials(cutout: true)) yield return CloneRecipe(m, false);
            foreach (var n in new[] { "Legacy Shaders/Transparent/Cutout/Diffuse", "Legacy Shaders/Transparent/Cutout/VertexLit", "Unlit/Transparent Cutout" })
                yield return ShaderRecipe(n, "MASK", false);
        }

        private static IEnumerable<Recipe> BlendCandidates()
        {
            yield return ShaderRecipe("Standard", "BLEND", true);
            foreach (var n in new[] { "Legacy Shaders/Transparent/Diffuse", "Legacy Shaders/Transparent/VertexLit", "Unlit/Transparent",
                                      "Sprites/Default", "Legacy Shaders/Particles/Alpha Blended", "Mobile/Particles/Alpha Blended", "UI/Default" })
                yield return ShaderRecipe(n, "BLEND", true);
            foreach (var m in GameMaterials(cutout: false)) yield return CloneRecipe(m, true);
        }

        /// <summary>Loaded game materials that use alpha testing (cutout) or alpha blending, one per shader variant.</summary>
        private static List<Material> GameMaterials(bool cutout)
        {
            var scored = new List<(Material m, int score)>();
            var seen = new HashSet<string>();
            Material[] all;
            try { all = Resources.FindObjectsOfTypeAll<Material>(); }
            catch { return new List<Material>(); }
            foreach (var m in all)
            {
                if (!m || !m.shader || !m.shader.isSupported || !m.HasProperty("_MainTex")) continue;
                if (m.shader.name.StartsWith("Hidden/", StringComparison.Ordinal)) continue;
                string rt = m.GetTag("RenderType", true);
                bool isBlend = m.renderQueue >= 2900 && m.renderQueue < 4000;
                // Any material with a _Cutoff property might alpha-test; the render test decides.
                bool isCutout = m.HasProperty("_Cutoff") && m.renderQueue < 2900;
                if (cutout ? !isCutout : !isBlend) continue;
                string key = m.shader.name + "|" + string.Join(",", m.shaderKeywords);
                if (!seen.Add(key)) continue;
                bool likely = cutout
                    ? m.IsKeywordEnabled("_ALPHATEST_ON") || rt == "TransparentCutout" || (m.renderQueue >= 2400 && m.renderQueue < 2900)
                    : rt == "Transparent";
                bool preferred = m.shader.name == "Standard" || m.shader.name.Contains("Creature") || m.shader.name.Contains("Player");
                scored.Add((m, (likely ? 2 : 0) + (preferred ? 1 : 0)));
            }
            // Most promising first; keep the list short so testing stays quick.
            return scored.OrderByDescending(x => x.score).Take(40).Select(x => x.m).ToList();
        }

        // ------------------------------------------------------------------ planning / probing

        private static void EnsurePlan()
        {
            if (planned) return;
            planned = true;
            PlannedInWorld = Valheim.LocalPlayer() != null;

            foreach (var r in OpaqueCandidates())
            {
                if (r == null) continue;
                if (Probe(r, expectClip: false))
                {
                    opaqueRecipe = r;
                    break;
                }
            }
            bool probingWorks = opaqueRecipe != null;
            if (opaqueRecipe == null)
            {
                // Couldn't verify anything (e.g. no camera support); fall back to the first available shader.
                foreach (var r in OpaqueCandidates()) if (r != null) { opaqueRecipe = r; break; }
                Plugin.Log.LogWarning("No shader passed the render test; using " + opaqueRecipe?.Name);
            }

            var alphaOrder = new List<Recipe>();
            switch (Plugin.Transparency.Value)
            {
                case TransparencyMode.Cutout: alphaOrder.AddRange(CutoutCandidates()); break;
                case TransparencyMode.Blend: alphaOrder.AddRange(BlendCandidates()); alphaOrder.AddRange(CutoutCandidates()); break;
                case TransparencyMode.Mesh: break;
                default: alphaOrder.AddRange(CutoutCandidates()); break; // then mesh cutting (reliable, sharp edges)
            }
            foreach (var r in alphaOrder)
            {
                if (r == null) continue;
                if (Probe(r, expectClip: true))
                {
                    alphaRecipe = r;
                    break;
                }
            }

            if (alphaRecipe == null && !probingWorks && Plugin.Transparency.Value != TransparencyMode.Mesh)
            {
                // The test itself could not run, so nothing was verified; use the standard cut-out setup unverified.
                foreach (var r in CutoutCandidates()) if (r != null) { alphaRecipe = r; break; }
            }

            Plugin.Log.LogInfo("Avatar materials: opaque = " + OpaqueMethod + ", transparency = " + AlphaMethod);
        }

        private const int ProbeLayer = 31;

        /// <summary>
        /// Renders a quad whose texture is opaque red on the left and fully transparent black on the right,
        /// over a green background. Passes if the left is drawn (and not the pink error shader) and,
        /// when expectClip, the right half shows the background.
        /// </summary>
        private static bool Probe(Recipe recipe, bool expectClip)
        {
            Material mat = null;
            GameObject quad = null, camGo = null;
            RenderTexture rt = null;
            Texture2D tex = null, read = null;
            var prevActive = RenderTexture.active;
            try
            {
                mat = recipe.Make();
                if (mat == null || mat.shader == null || !mat.shader.isSupported) return false;

                tex = new Texture2D(8, 8, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                var px = new Color32[64];
                for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    px[y * 8 + x] = x < 4 ? new Color32(255, 0, 0, 255) : new Color32(0, 0, 0, 0);
                tex.SetPixels32(px);
                tex.Apply(false);
                SetCommon(mat, tex, Color.white, expectClip ? 0.5f : 0f, recipe.IsStandard);

                var mesh = new Mesh
                {
                    vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(0.5f, -0.5f, 0) },
                    normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
                    uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) },
                    triangles = new[] { 0, 1, 2, 0, 2, 3 },
                    colors32 = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) },
                };
                var origin = new Vector3(43210f, -7000f, 43210f);
                quad = new GameObject("VRoidValheim_Probe") { hideFlags = HideFlags.HideAndDontSave, layer = ProbeLayer };
                quad.transform.position = origin;
                quad.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = quad.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;

                camGo = new GameObject("VRoidValheim_ProbeCam") { hideFlags = HideFlags.HideAndDontSave };
                camGo.transform.position = origin + new Vector3(0, 0, -1f);
                camGo.transform.rotation = Quaternion.identity;
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = 0.5f;
                cam.aspect = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 3f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 1f, 0f, 1f);
                cam.cullingMask = 1 << ProbeLayer;
                cam.allowHDR = false;
                cam.allowMSAA = false;

                rt = new RenderTexture(32, 32, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cam.targetTexture = rt;
                cam.aspect = 1f;

                // Test with the rendering path the game camera really uses (or both when unknown).
                var paths = new List<RenderingPath>();
                var main = Camera.main;
                if (main != null) paths.Add(main.actualRenderingPath);
                else { paths.Add(RenderingPath.Forward); paths.Add(RenderingPath.DeferredShading); }

                read = new Texture2D(32, 32, TextureFormat.RGBA32, false);
                foreach (var path in paths)
                {
                    cam.renderingPath = path;
                    cam.Render();
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, 32, 32), 0, 0, false);
                    read.Apply(false);
                    RenderTexture.active = prevActive;

                    Color left = read.GetPixel(8, 16);
                    Color right = read.GetPixel(24, 16);
                    bool leftDrawn = !IsBackground(left) && !IsErrorPink(left);
                    bool rightClear = IsBackground(right);
                    bool ok = leftDrawn && (!expectClip || rightClear);
                    Plugin.Log.LogInfo($"Shader test {(ok ? "PASSED" : "failed")}: {recipe.Name}{(expectClip ? (recipe.Blend ? " [blend]" : " [cutout]") : " [opaque]")} ({path}) solid={(Color32)left} transparent={(Color32)right}");
                    if (!ok) return false;
                }
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo("Shader test error for " + recipe.Name + ": " + e.Message);
                return false;
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (quad) { var mf = quad.GetComponent<MeshFilter>(); if (mf && mf.sharedMesh) UnityEngine.Object.Destroy(mf.sharedMesh); UnityEngine.Object.Destroy(quad); }
                if (camGo) UnityEngine.Object.Destroy(camGo);
                if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                if (tex) UnityEngine.Object.Destroy(tex);
                if (read) UnityEngine.Object.Destroy(read);
                if (mat) UnityEngine.Object.Destroy(mat);
            }
        }

        private static bool IsBackground(Color c) => c.g > 0.7f && c.r < 0.3f && c.b < 0.3f;
        private static bool IsErrorPink(Color c) => c.r > 0.7f && c.b > 0.7f && c.g < 0.3f;

        // ------------------------------------------------------------------ creating materials

        public static Material CreateOpaque(MaterialSource src)
        {
            EnsurePlan();
            var m = opaqueRecipe != null ? opaqueRecipe.Make() : new Material(Shader.Find("Standard"));
            m.name = src.Name;
            Apply(src, m, false);
            return m;
        }

        /// <summary>Material that respects the texture alpha. Null if the game has no usable transparency shader.</summary>
        public static Material CreateAlpha(MaterialSource src)
        {
            EnsurePlan();
            if (alphaRecipe == null) return null;
            var m = alphaRecipe.Make();
            m.name = src.Name + "_alpha";
            Apply(src, m, true);
            return m;
        }

        public static void ReapplyAll(IEnumerable<LoadedAvatar> avatars)
        {
            foreach (var a in avatars)
                foreach (var ms in a.Materials)
                {
                    if (ms.OpaqueMat) Apply(ms, ms.OpaqueMat, false);
                    if (ms.AlphaMat) Apply(ms, ms.AlphaMat, true);
                }
        }

        public static float CutoffFor(MaterialSource src)
        {
            return src.AlphaMode == "MASK" ? Mathf.Clamp(src.AlphaCutoff, 0.01f, 0.99f) : 0.5f;
        }

        private static void Apply(MaterialSource src, Material m, bool alpha)
        {
            var color = src.BaseColor * Plugin.Brightness.Value;
            color.a = src.BaseColor.a;
            bool std = m.shader != null && m.shader.name == "Standard";
            SetCommon(m, src.MainTex, color, alpha ? CutoffFor(src) : 0f, std);

            if (std && !alpha && (src.EmissiveTex != null || src.Emissive.maxColorComponent > 0.001f))
            {
                m.SetTexture("_EmissionMap", src.EmissiveTex);
                m.SetColor("_EmissionColor", src.Emissive);
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
        }

        private static void SetCommon(Material m, Texture tex, Color color, float cutoff, bool standard)
        {
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            if (m.HasProperty("_TintColor")) m.SetColor("_TintColor", new Color(0.5f * color.r, 0.5f * color.g, 0.5f * color.b, 0.5f * color.a));
            if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", cutoff);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", Plugin.Smoothness.Value);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            if (standard) m.SetFloat("_GlossyReflections", 0f);
        }
    }
}
