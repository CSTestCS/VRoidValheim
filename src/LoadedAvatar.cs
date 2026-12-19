using System.Collections.Generic;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>A group of model pieces that share one texture. This is the unit the player assigns to equipment slots.</summary>
    internal sealed class AvatarPart
    {
        public string Key;                 // stable id, saved in settings
        public string DisplayName;
        public Texture2D Texture;          // shown as thumbnail in the menu (may be null)
        public readonly List<string> RendererPaths = new List<string>();
        public readonly List<string> MaterialNames = new List<string>();
    }

    internal sealed class SpringJointDef
    {
        public string Path;
        public string TailPath;            // null => virtual tail
        public Vector3 VirtualTailLocal;   // used when TailPath == null
        public float Stiffness = 1f;
        public float GravityPower;
        public Vector3 GravityDir = Vector3.down;
        public float Drag = 0.4f;
        public float HitRadius = 0.02f;
    }

    internal sealed class SpringChainDef
    {
        public readonly List<SpringJointDef> Joints = new List<SpringJointDef>();
        public readonly List<int> ColliderGroups = new List<int>();
    }

    internal sealed class ColliderDef
    {
        public string Path;
        public Vector3 Offset;
        public float Radius;
        public bool IsCapsule;
        public Vector3 Tail;
    }

    internal sealed class BlendBind
    {
        public string RendererPath;
        public int ShapeIndex;
        public float Weight; // 0..100
    }

    internal sealed class LoadedAvatar
    {
        public string FileName;
        public string Title;
        public int VrmVersion;
        public GameObject Template;          // inactive prototype, instantiated per player
        public Avatar Avatar;                // Unity humanoid avatar built from the VRM humanoid map
        public readonly Dictionary<HumanBodyBones, string> HumanBonePaths = new Dictionary<HumanBodyBones, string>();
        public readonly List<AvatarPart> Parts = new List<AvatarPart>();
        public readonly List<SpringChainDef> Springs = new List<SpringChainDef>();
        public readonly List<List<ColliderDef>> ColliderGroups = new List<List<ColliderDef>>();
        public readonly List<BlendBind> Blink = new List<BlendBind>();
        public readonly List<MaterialSource> Materials = new List<MaterialSource>();
        public readonly List<Texture2D> Textures = new List<Texture2D>();

        public void Destroy()
        {
            if (Template) Object.Destroy(Template);
            foreach (var m in Materials)
            {
                if (m.OpaqueMat) Object.Destroy(m.OpaqueMat);
                if (m.AlphaMat) Object.Destroy(m.AlphaMat);
            }
            foreach (var t in Textures) if (t) Object.Destroy(t);
            if (Avatar) Object.Destroy(Avatar);
        }
    }

    /// <summary>What the glTF file says about a material; used to (re)build the Unity material for any shader.</summary>
    internal sealed class MaterialSource
    {
        public string Name;
        public Texture2D MainTex;
        public Color BaseColor = Color.white;
        public string AlphaMode = "OPAQUE";
        public float AlphaCutoff = 0.5f;
        public bool DoubleSided;
        public Texture2D EmissiveTex;
        public Color Emissive = Color.black;
        public bool NeedsAlpha;          // texture alpha must be respected (from the file or detected from the texture)
        public Material OpaqueMat;
        public Material AlphaMat;
    }
}
