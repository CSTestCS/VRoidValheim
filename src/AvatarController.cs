using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>
    /// Attached to every Player object. Hides the vanilla body, shows the chosen VRoid avatar,
    /// copies the game's animation onto it each frame (humanoid retargeting keeps the VRoid proportions),
    /// scales it to the Viking's height and toggles avatar parts according to equipped slots.
    /// </summary>
    internal sealed class AvatarController : MonoBehaviour
    {
        private Component player;
        private Component vis;
        private Animator orgAnim;
        private AnimatorCullingMode orgCulling;

        private string currentFile = "";
        private LoadedAvatar avatar;
        private GameObject instance;
        private HumanPoseHandler orgPose, vrmPose;
        private HumanPose pose;
        private readonly Dictionary<HumanBodyBones, Transform> vrmBones = new Dictionary<HumanBodyBones, Transform>();
        private SpringBones springs;
        private float baseScale = 1f;
        private float lastSettingsCheck = -10f;
        private int settingsRevision = -1;

        // part visibility
        private sealed class PartState
        {
            public AvatarPart Part;
            public readonly List<Renderer> Renderers = new List<Renderer>();
            public bool Visible = true;
        }
        private readonly List<PartState> parts = new List<PartState>();
        private readonly Dictionary<string, float> peekUntil = new Dictionary<string, float>();

        // vanilla renderers we turned off, so we can restore them
        private readonly HashSet<Renderer> hiddenVanilla = new HashSet<Renderer>();
        private int equipSignature;
        private float nextHideCheck;

        // weapon / item attach points that follow the avatar's hands
        private sealed class Attach
        {
            public Transform T;
            public Vector3 Local;
            public HumanBodyBones Bone;
        }
        private readonly List<Attach> attaches = new List<Attach>();

        // blink
        private readonly List<(SkinnedMeshRenderer smr, int index, float weight)> blink = new List<(SkinnedMeshRenderer, int, float)>();
        private float nextBlink;
        private float blinkStart = -1f;

        public static readonly List<AvatarController> All = new List<AvatarController>();

        public LoadedAvatar Avatar => avatar;
        public string CurrentFile => currentFile;
        public Component Player => player;
        public bool IsLocal => IsLocalPlayer();

        private void Awake()
        {
            player = GetComponent(Valheim.PlayerType);
            vis = GetComponent(Valheim.VisEquipmentType);
            All.Add(this);
        }

        private void OnDestroy()
        {
            All.Remove(this);
            Remove();
        }

        private bool IsLocalPlayer()
        {
            var local = Valheim.LocalPlayer();
            if (local != null) return local == player;
            // Main menu character preview: not networked.
            return !Valheim.IsNetworked(player);
        }

        private string DesiredFile()
        {
            string name = Valheim.PlayerName(player);
            if (IsLocalPlayer())
            {
                string f = Settings.AvatarFor(name);
                if (Valheim.IsNetworked(player)) Valheim.SetSyncedAvatar(player, f);
                return f;
            }
            if (!Plugin.ShowOtherPlayers.Value) return "";
            string synced = Valheim.GetSyncedAvatar(player);
            if (!string.IsNullOrEmpty(synced) && AvatarLibrary.Exists(synced)) return synced;
            // Fallback: a per-character mapping you set yourself, or a file named after the character.
            if (!string.IsNullOrEmpty(name))
            {
                if (Settings.PerCharacter.TryGetValue(name, out var mapped) && mapped != Settings.NoneValue && AvatarLibrary.Exists(mapped)) return mapped;
                if (AvatarLibrary.Exists(name + ".vrm")) return name + ".vrm";
            }
            return "";
        }

        private void Update()
        {
            if (player == null || vis == null) return;
            if (Time.unscaledTime - lastSettingsCheck > 1f || settingsRevision != Settings.Revision)
            {
                lastSettingsCheck = Time.unscaledTime;
                string want = Plugin.Enabled.Value ? DesiredFile() : "";
                if (!string.Equals(want, currentFile, StringComparison.OrdinalIgnoreCase)) Apply(want);
                else if (settingsRevision != Settings.Revision && instance != null) ApplyScale();
                settingsRevision = Settings.Revision;
            }
        }

        public void ForceReload()
        {
            string f = currentFile;
            Remove();
            Apply(f);
        }

        private void Apply(string file)
        {
            Remove();
            currentFile = file ?? "";
            if (string.IsNullOrEmpty(currentFile)) return;

            var loaded = AvatarLibrary.Get(currentFile);
            if (loaded == null) return; // error already logged / shown in menu

            orgAnim = FindGameAnimator();
            if (orgAnim == null || orgAnim.avatar == null || !orgAnim.avatar.isHuman)
            {
                Plugin.Log.LogWarning("Player animator is not humanoid – cannot retarget animations.");
                return;
            }

            try
            {
                avatar = loaded;
                instance = Instantiate(loaded.Template);
                instance.name = loaded.Template.name; // must match the name the humanoid Avatar was built with
                instance.transform.position = Vector3.zero;
                instance.transform.rotation = Quaternion.identity;
                instance.transform.localScale = Vector3.one;

                foreach (var kv in loaded.HumanBonePaths)
                {
                    var t = instance.transform.Find(kv.Value);
                    if (t != null) vrmBones[kv.Key] = t;
                }

                // Height: compare skeleton chain lengths (pose independent) of both rigs at unit scale.
                float vrmLen = SkeletonHeight(b => vrmBones.TryGetValue(b, out var t) ? t : null);
                float orgLen = SkeletonHeight(b => orgAnim.GetBoneTransform(b));
                baseScale = vrmLen > 0.01f && orgLen > 0.01f ? orgLen / vrmLen : 1f;

                springs = new SpringBones(instance.transform, loaded);

                instance.transform.SetParent(orgAnim.transform, false);
                instance.transform.localPosition = Vector3.zero;
                instance.transform.localRotation = Quaternion.identity;
                SetLayerRecursive(instance, orgAnim.gameObject.layer);
                ApplyScale();
                instance.SetActive(true);

                orgPose = new HumanPoseHandler(orgAnim.avatar, orgAnim.transform);
                vrmPose = new HumanPoseHandler(loaded.Avatar, instance.transform);

                orgCulling = orgAnim.cullingMode;
                orgAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate; // vanilla renderers are hidden

                foreach (var p in loaded.Parts)
                {
                    var ps = new PartState { Part = p };
                    foreach (var path in p.RendererPaths)
                    {
                        var r = instance.transform.Find(path)?.GetComponent<Renderer>();
                        if (r != null) ps.Renderers.Add(r);
                    }
                    parts.Add(ps);
                }

                foreach (var b in loaded.Blink)
                {
                    var smr = instance.transform.Find(b.RendererPath)?.GetComponent<SkinnedMeshRenderer>();
                    if (smr != null) blink.Add((smr, b.ShapeIndex, b.Weight));
                }
                nextBlink = Time.time + UnityEngine.Random.Range(1f, 4f);

                SetupAttachPoints();
                JoinLodGroup();
                equipSignature = int.MinValue;
                RefreshVanillaVisibility(true);
                Plugin.Log.LogInfo($"Applied VRoid avatar '{loaded.Title}' ({currentFile}) to {Valheim.PlayerName(player)}, scale {baseScale:0.###}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Failed to apply avatar " + currentFile + ": " + e);
                Remove();
                currentFile = file; // don't retry every second
            }
        }

        private void ApplyScale()
        {
            if (instance == null || orgAnim == null) return;
            var s = Settings.For(currentFile);
            float parentScale = Mathf.Abs(orgAnim.transform.lossyScale.y);
            if (parentScale < 1e-4f) parentScale = 1f;
            float world = baseScale * s.Height * Plugin.GlobalHeight.Value;
            instance.transform.localScale = Vector3.one * (world / parentScale);
            instance.transform.localPosition = new Vector3(0f, s.VerticalOffset / parentScale, 0f);
            springs?.Reset();
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform c in go.transform) SetLayerRecursive(c.gameObject, layer);
        }

        private Animator FindGameAnimator()
        {
            foreach (var a in GetComponentsInChildren<Animator>(true))
                if (a.avatar != null && a.avatar.isHuman && a.GetComponentInParent<AvatarController>() == this && !IsUnderInstance(a.transform))
                    return a;
            return null;
        }

        private bool IsUnderInstance(Transform t)
        {
            return instance != null && t.IsChildOf(instance.transform);
        }

        private static float SkeletonHeight(Func<HumanBodyBones, Transform> get)
        {
            float Seg(HumanBodyBones a, HumanBodyBones b)
            {
                var ta = get(a);
                var tb = get(b);
                return ta != null && tb != null ? Vector3.Distance(ta.position, tb.position) : 0f;
            }

            float leg = (Seg(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg) + Seg(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot)
                       + Seg(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg) + Seg(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot)) * 0.5f;

            // hips -> head through whichever spine bones exist
            var chain = new List<Transform>();
            foreach (var b in new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head })
            {
                var t = get(b);
                if (t != null) chain.Add(t);
            }
            float torso = 0f;
            for (int i = 1; i < chain.Count; i++) torso += Vector3.Distance(chain[i - 1].position, chain[i].position);

            // hip joint is below the hips bone; use its vertical-ish offset
            var hips = get(HumanBodyBones.Hips);
            var ul = get(HumanBodyBones.LeftUpperLeg);
            float hipDrop = hips != null && ul != null ? Vector3.Distance(hips.position, ul.position) * 0.5f : 0f;
            return leg + torso + hipDrop;
        }

        // ---------------------------------------------------------------- attach points

        private void SetupAttachPoints()
        {
            attaches.Clear();
            void Add(string field, HumanBodyBones bone)
            {
                var t = Valheim.Vis<Transform>(vis, field);
                if (t == null) return;
                attaches.Add(new Attach { T = t, Local = t.localPosition, Bone = bone });
            }
            Add("m_rightHand", HumanBodyBones.RightHand);
            Add("m_leftHand", HumanBodyBones.LeftHand);
            Add("m_helmet", HumanBodyBones.Head);
            HumanBodyBones back = vrmBones.ContainsKey(HumanBodyBones.UpperChest) && orgAnim.GetBoneTransform(HumanBodyBones.UpperChest) != null
                ? HumanBodyBones.UpperChest : HumanBodyBones.Chest;
            foreach (var f in new[] { "m_backShield", "m_backMelee", "m_backTwohandedMelee", "m_backBow", "m_backTool", "m_backAtgeir" })
                Add(f, back);
        }

        private void RestoreAttachPoints()
        {
            foreach (var a in attaches)
                if (a.T) a.T.localPosition = a.Local;
            attaches.Clear();
        }

        // ---------------------------------------------------------------- per frame

        private void LateUpdate()
        {
            if (instance == null || orgAnim == null) return;
            try
            {
                orgPose.GetHumanPose(ref pose);
                vrmPose.SetHumanPose(ref pose);

                // Make held / sheathed items follow the avatar instead of the hidden Viking skeleton.
                if (Plugin.ItemsFollowAvatar.Value)
                {
                    foreach (var a in attaches)
                    {
                        if (!a.T) continue;
                        a.T.localPosition = a.Local;
                        var ob = orgAnim.GetBoneTransform(a.Bone);
                        if (ob == null || !vrmBones.TryGetValue(a.Bone, out var vb)) continue;
                        a.T.position += vb.position - ob.position;
                    }
                }

                springs?.Update(Time.deltaTime);
                UpdateBlink();
                UpdateEquipment();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Avatar update failed, reverting to vanilla: " + e);
                Remove();
            }
        }

        private void UpdateBlink()
        {
            if (blink.Count == 0 || !Plugin.AutoBlink.Value) return;
            float now = Time.time;
            if (blinkStart < 0f && now >= nextBlink) blinkStart = now;
            float w = 0f;
            if (blinkStart >= 0f)
            {
                float t = (now - blinkStart) / 0.16f;
                if (t >= 1f)
                {
                    blinkStart = -1f;
                    nextBlink = now + UnityEngine.Random.Range(2f, 6f);
                }
                else w = t < 0.5f ? t * 2f : (1f - t) * 2f;
            }
            foreach (var b in blink)
                if (b.smr) b.smr.SetBlendShapeWeight(b.index, b.weight * w);
        }

        private bool Equipped(Slot slot)
        {
            string f = Valheim.HashFieldFor(slot);
            return f != null && Valheim.VisInt(vis, f) != 0;
        }

        private void UpdateEquipment()
        {
            int sig = 17;
            foreach (Slot s in Enum.GetValues(typeof(Slot))) sig = sig * 31 + (Equipped(s) ? 1 : 0);
            sig = sig * 31 + Settings.Revision;

            bool changed = sig != equipSignature;
            equipSignature = sig;
            if (changed || Time.time >= nextHideCheck) RefreshVanillaVisibility(changed);

            var cfg = Settings.For(currentFile);
            float now = Time.unscaledTime;
            foreach (var ps in parts)
            {
                var rule = cfg.Rule(ps.Part.Key);
                bool visible;
                switch (rule.Slot)
                {
                    case Slot.None: visible = true; break;
                    case Slot.Never: visible = false; break;
                    default: visible = Equipped(rule.Slot) ^ rule.HideWhenEquipped; break;
                }
                if (peekUntil.TryGetValue(ps.Part.Key, out float until) && now < until)
                    visible = Mathf.Repeat(now * 4f, 1f) < 0.5f; // flash so the player can find the part
                if (visible == ps.Visible) continue;
                ps.Visible = visible;
                foreach (var r in ps.Renderers) if (r) r.enabled = visible;
            }
        }

        public void Peek(string partKey)
        {
            peekUntil[partKey] = Time.unscaledTime + 2f;
        }

        private void RefreshVanillaVisibility(bool force)
        {
            nextHideCheck = Time.time + 0.5f;
            var toHide = new List<Renderer>();

            var body = Valheim.Vis<SkinnedMeshRenderer>(vis, "m_bodyModel");
            if (body) toHide.Add(body);
            foreach (var go in Valheim.VisObjects(vis, "m_hairItemInstance")) toHide.AddRange(go.GetComponentsInChildren<Renderer>(true));
            foreach (var go in Valheim.VisObjects(vis, "m_beardItemInstance")) toHide.AddRange(go.GetComponentsInChildren<Renderer>(true));

            var cfg = Settings.For(currentFile);
            foreach (var slot in Valheim.ArmorSlots)
            {
                bool hide;
                switch (Plugin.VanillaArmor.Value)
                {
                    case VanillaArmorMode.ShowAll: hide = false; break;
                    case VanillaArmorMode.HideAssignedSlots:
                        hide = false;
                        foreach (var ps in parts)
                            if (cfg.Rule(ps.Part.Key).Slot == slot) { hide = true; break; }
                        break;
                    default: hide = true; break;
                }
                foreach (var go in Valheim.VisObjects(vis, Valheim.InstanceFieldFor(slot)))
                {
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    {
                        if (hide) toHide.Add(r);
                        else if (hiddenVanilla.Remove(r) && r) r.enabled = true;
                    }
                }
            }

            foreach (var r in toHide)
            {
                if (!r || IsUnderInstance(r.transform)) continue;
                if (r.enabled) r.enabled = false;
                hiddenVanilla.Add(r);
            }
        }

        // ---------------------------------------------------------------- teardown

        // ---------------------------------------------------------------- LOD group
        // Valheim hides characters (intro ride, distance culling) through their LODGroup, so the avatar joins it.

        private LODGroup lodGroup;
        private LOD[] originalLods;

        private void JoinLodGroup()
        {
            try
            {
                var body = Valheim.Vis<SkinnedMeshRenderer>(vis, "m_bodyModel");
                lodGroup = null;
                foreach (var g in GetComponentsInChildren<LODGroup>(true))
                {
                    if (body == null) { lodGroup = g; break; }
                    foreach (var lod in g.GetLODs())
                        if (Array.IndexOf(lod.renderers, body) >= 0) { lodGroup = g; break; }
                    if (lodGroup != null) break;
                }
                if (lodGroup == null) return;
                originalLods = lodGroup.GetLODs();
                if (originalLods.Length == 0) { lodGroup = null; return; }
                var lods = lodGroup.GetLODs();
                var mine = instance.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < lods.Length; i++)
                {
                    var list = new List<Renderer>(lods[i].renderers);
                    list.AddRange(mine);
                    lods[i].renderers = list.ToArray();
                }
                lodGroup.SetLODs(lods);
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug("LODGroup integration skipped: " + e.Message);
                lodGroup = null;
            }
        }

        private void LeaveLodGroup()
        {
            try
            {
                if (lodGroup != null && originalLods != null) lodGroup.SetLODs(originalLods);
            }
            catch
            {
                // ignore
            }
            lodGroup = null;
            originalLods = null;
        }

        public void Remove()
        {
            LeaveLodGroup();
            RestoreAttachPoints();
            foreach (var r in hiddenVanilla) if (r) r.enabled = true;
            hiddenVanilla.Clear();
            if (orgAnim != null && instance != null) orgAnim.cullingMode = orgCulling;
            if (instance != null) Destroy(instance);
            instance = null;
            orgPose?.Dispose();
            vrmPose?.Dispose();
            orgPose = vrmPose = null;
            vrmBones.Clear();
            parts.Clear();
            blink.Clear();
            springs = null;
            avatar = null;
            currentFile = "";
        }
    }

    internal enum VanillaArmorMode
    {
        HideAll,
        HideAssignedSlots,
        ShowAll,
    }
}
