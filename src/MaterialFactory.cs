using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidValheim
{
    /// <summary>
    /// Creates Unity materials for VRM materials using shaders that already ship with the game,
    /// so no shader asset bundle is needed. The shader can be switched at runtime from the menu.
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
            "Legacy Shaders/Transparent/Cutout/Diffuse",
            "Unlit/Texture",
            "Unlit/Transparent Cutout",
            "Mobile/Diffuse",
        };

        private static readonly string[] AutoOrder =
        {
            "Standard",
            "Legacy Shaders/Diffuse",
            "Custom/Creature",
            "Mobile/Diffuse",
            "Unlit/Texture",
        };

        public static List<string> AvailableShaders()
        {
            var list = new List<string> { Auto };
            foreach (var n in KnownShaders)
                if (Shader.Find(n) != null) list.Add(n);
            string cfg = Plugin.ShaderName.Value;
            if (!string.IsNullOrEmpty(cfg) && !list.Contains(cfg) && Shader.Find(cfg) != null) list.Add(cfg);
            return list;
        }

        private static Shader cachedShader;
        private static string cachedFor;

        public static Shader CurrentShader()
        {
            string wanted = Plugin.ShaderName.Value;
            if (cachedShader != null && cachedFor == wanted) return cachedShader;
            Shader s = null;
            if (!string.IsNullOrEmpty(wanted) && wanted != Auto) s = Shader.Find(wanted);
            if (s == null)
                foreach (var n in AutoOrder)
                    if ((s = Shader.Find(n)) != null) break;
            if (s == null)
            {
                // Last resort: whatever the player's own body uses.
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                    if (m && m.shader && m.shader.isSupported) { s = m.shader; break; }
            }
            cachedShader = s;
            cachedFor = wanted;
            Plugin.Log.LogInfo("Using shader '" + (s != null ? s.name : "<none>") + "' for VRoid materials");
            return s;
        }

        public static Material Create(MaterialSource src)
        {
            var m = new Material(CurrentShader()) { name = src.Name };
            Apply(src, m);
            return m;
        }

        public static void ReapplyAll(IEnumerable<LoadedAvatar> avatars)
        {
            cachedShader = null;
            foreach (var a in avatars)
                foreach (var ms in a.Materials)
                    if (ms.Material) Apply(ms, ms.Material);
        }

        private static void Apply(MaterialSource src, Material m)
        {
            var shader = CurrentShader();
            if (shader != null) m.shader = shader;
            m.shaderKeywords = new string[0];

            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", src.MainTex);
            var color = src.BaseColor * Plugin.Brightness.Value;
            color.a = src.BaseColor.a;
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);

            bool standard = shader != null && shader.name == "Standard";
            string mode = src.AlphaMode;
            if (mode == "BLEND" && Plugin.TransparentAsCutout.Value) mode = "MASK";
            float cutoff = src.AlphaMode == "BLEND" ? 0.3f : src.AlphaCutoff;

            if (standard)
            {
                m.SetFloat("_Glossiness", Plugin.Smoothness.Value);
                m.SetFloat("_Metallic", 0f);
                m.SetFloat("_GlossyReflections", 0f);

                if (src.EmissiveTex != null || src.Emissive.maxColorComponent > 0.001f)
                {
                    m.SetTexture("_EmissionMap", src.EmissiveTex);
                    m.SetColor("_EmissionColor", src.Emissive);
                    m.EnableKeyword("_EMISSION");
                    m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                }

                switch (mode)
                {
                    case "MASK":
                        m.SetFloat("_Mode", 1f);
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        m.SetInt("_SrcBlend", (int)BlendMode.One);
                        m.SetInt("_DstBlend", (int)BlendMode.Zero);
                        m.SetInt("_ZWrite", 1);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.SetFloat("_Cutoff", cutoff);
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
            else
            {
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", mode == "OPAQUE" ? 0f : cutoff);
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", Plugin.Smoothness.Value);
                if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", src.DoubleSided && !Plugin.DuplicateDoubleSided.Value ? 0f : 2f);
                m.renderQueue = mode == "OPAQUE" ? -1 : (int)RenderQueue.AlphaTest;
            }
        }
    }
}
