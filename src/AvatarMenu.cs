using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>In-game window (default F8): pick avatar, adjust size, assign avatar parts to equipment slots.</summary>
    internal sealed class AvatarMenu : MonoBehaviour
    {
        public static bool IsOpen;

        private Rect window = new Rect(60, 60, 560, 680);
        private int tab;
        private Vector2 scrollFiles, scrollParts, scrollDisplay;
        private bool applyToAll;
        private string message = "";
        private float messageUntil;
        private GUIStyle wrapStyle, smallStyle, headerStyle, selectedStyle;

        private static readonly string[] Tabs = { "Avatar", "Equipment parts", "Display" };

        public void Toggle()
        {
            IsOpen = !IsOpen;
            if (IsOpen) AvatarLibrary.Files(true);
        }

        private static AvatarController LocalController()
        {
            var local = Valheim.LocalPlayer();
            foreach (var c in AvatarController.All)
                if (c && c.Player && (local != null ? c.Player == local : c.IsLocal)) return c;
            return null;
        }

        private void Show(string msg)
        {
            message = msg;
            messageUntil = Time.unscaledTime + 6f;
        }

        private void Update()
        {
            if (IsOpen)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        private void OnGUI()
        {
            if (!IsOpen) return;
            if (wrapStyle == null)
            {
                wrapStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
                smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
                headerStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, fontSize = 14 };
                selectedStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold };
                selectedStyle.normal.textColor = new Color(1f, 0.85f, 0.4f);
                selectedStyle.hover.textColor = selectedStyle.normal.textColor;
            }

            float scale = Mathf.Max(0.5f, Screen.height / 1080f * Plugin.MenuScale.Value);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            window = GUILayout.Window(0x56524F, window, DrawWindow, Plugin.Name + " " + Plugin.Version + "   (" + Plugin.MenuKey.Value + " to close)");
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            tab = GUILayout.Toolbar(tab, Tabs);
            GUILayout.Space(6);
            var ctrl = LocalController();

            switch (tab)
            {
                case 0: DrawAvatarTab(ctrl); break;
                case 1: DrawPartsTab(ctrl); break;
                default: DrawDisplayTab(ctrl); break;
            }

            if (Time.unscaledTime < messageUntil && !string.IsNullOrEmpty(message))
            {
                GUILayout.Space(4);
                GUILayout.Label(message, wrapStyle);
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close")) IsOpen = false;
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }

        // ------------------------------------------------------------------ avatar tab

        private void DrawAvatarTab(AvatarController ctrl)
        {
            string charName = ctrl != null ? Valheim.PlayerName(ctrl.Player) : "";
            GUILayout.Label(ctrl == null
                ? "No character found yet. Open this menu on the character select screen or in game."
                : "Character: " + (string.IsNullOrEmpty(charName) ? "(unnamed)" : charName), headerStyle);

            string selected = Settings.AvatarFor(charName);
            if (ctrl != null)
            {
                if (ctrl.Avatar != null) GUILayout.Label("Showing: " + ctrl.Avatar.Title + "  (" + ctrl.CurrentFile + ")");
                else if (!string.IsNullOrEmpty(selected) && AvatarLibrary.Errors.TryGetValue(selected, out var err))
                    GUILayout.Label("Could not load " + selected + ": " + err, wrapStyle);
                else if (string.IsNullOrEmpty(selected)) GUILayout.Label("Showing: vanilla Viking");
                else GUILayout.Label("Loading " + selected + "...");
            }

            GUILayout.Space(6);
            applyToAll = GUILayout.Toggle(applyToAll, " Use my choice for all of my characters");

            scrollFiles = GUILayout.BeginScrollView(scrollFiles, GUILayout.Height(260));
            if (GUILayout.Button("Vanilla Viking (no avatar)", string.IsNullOrEmpty(selected) ? selectedStyle : GUI.skin.button))
                Select(charName, "");
            var files = AvatarLibrary.Files();
            if (files.Count == 0)
                GUILayout.Label("No .vrm files yet. Click 'Import .vrm file...' below, or copy files into the avatar folder.", wrapStyle);
            foreach (var f in files)
            {
                bool isSel = string.Equals(f, selected, StringComparison.OrdinalIgnoreCase);
                if (GUILayout.Button((isSel ? "► " : "") + f, isSel ? selectedStyle : GUI.skin.button))
                    Select(charName, f);
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Import .vrm file...")) Import(charName);
            if (GUILayout.Button("Open avatar folder")) OpenFolder();
            if (GUILayout.Button("Refresh")) Refresh();
            GUILayout.EndHorizontal();

            if (ctrl != null && ctrl.Avatar != null)
            {
                var s = Settings.For(ctrl.CurrentFile);
                GUILayout.Space(10);
                GUILayout.Label("Size (this avatar)", headerStyle);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Height  x" + s.Height.ToString("0.00"), GUILayout.Width(150));
                float h = GUILayout.HorizontalSlider(s.Height, 0.5f, 1.5f);
                if (GUILayout.Button("Reset", GUILayout.Width(60))) h = 1f;
                GUILayout.EndHorizontal();
                if (Math.Abs(h - s.Height) > 0.0001f) { s.Height = Mathf.Round(h * 100f) / 100f; Settings.MarkDirty(); }

                GUILayout.BeginHorizontal();
                GUILayout.Label("Raise/lower  " + s.VerticalOffset.ToString("+0.00;-0.00") + " m", GUILayout.Width(150));
                float v = GUILayout.HorizontalSlider(s.VerticalOffset, -0.3f, 0.3f);
                if (GUILayout.Button("Reset", GUILayout.Width(60))) v = 0f;
                GUILayout.EndHorizontal();
                if (Math.Abs(v - s.VerticalOffset) > 0.0001f) { s.VerticalOffset = Mathf.Round(v * 100f) / 100f; Settings.MarkDirty(); }
                GUILayout.Label("1.00 = same height as your Viking. Proportions are always kept from the VRoid model.", smallStyle);
            }
        }

        private void Select(string charName, string file)
        {
            if (applyToAll || string.IsNullOrEmpty(charName))
            {
                Settings.DefaultAvatar = file;
                Settings.PerCharacter.Clear();
            }
            else
            {
                Settings.PerCharacter[charName] = string.IsNullOrEmpty(file) ? Settings.NoneValue : file;
            }
            Settings.MarkDirty();
            Settings.Save();
        }

        private void Import(string charName)
        {
            string path = FileDialog.OpenVrm(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string name = Path.GetFileName(path);
                string dest = Path.Combine(Plugin.AvatarFolder, name);
                if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, dest, true);
                AvatarLibrary.Files(true);
                AvatarLibrary.Reload(name);
                Select(charName, name);
                Show("Imported " + name + ".");
            }
            catch (Exception e)
            {
                Show("Import failed: " + e.Message);
            }
        }

        private void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(Plugin.AvatarFolder);
                Application.OpenURL("file:///" + Plugin.AvatarFolder.Replace('\\', '/'));
                Show("Avatar folder: " + Plugin.AvatarFolder);
            }
            catch (Exception e)
            {
                Show("Avatar folder: " + Plugin.AvatarFolder + " (" + e.Message + ")");
            }
        }

        private void Refresh()
        {
            AvatarLibrary.Files(true);
            var failed = AvatarLibrary.Errors.Keys.ToList();
            AvatarLibrary.ClearErrors();
            foreach (var c in AvatarController.All)
                if (c && c.Avatar == null && !string.IsNullOrEmpty(c.CurrentFile)) c.Remove();
            Settings.MarkDirty();
            Show(failed.Count > 0 ? "List refreshed, retrying " + string.Join(", ", failed.ToArray()) : "List refreshed.");
        }

        // ------------------------------------------------------------------ parts tab

        private static string SlotLabel(Slot s)
        {
            switch (s)
            {
                case Slot.None: return "Always visible";
                case Slot.Helmet: return "Helmet";
                case Slot.Chest: return "Chest armor";
                case Slot.Legs: return "Leg armor";
                case Slot.Shoulders: return "Cape";
                case Slot.Utility: return "Belt / utility";
                case Slot.Trinket: return "Trinket";
                case Slot.RightHand: return "Weapon / tool (right hand)";
                case Slot.LeftHand: return "Shield / torch (left hand)";
                case Slot.Never: return "Always hidden";
                default: return s.ToString();
            }
        }

        private void DrawPartsTab(AvatarController ctrl)
        {
            if (ctrl == null || ctrl.Avatar == null)
            {
                GUILayout.Label("Choose an avatar on the Avatar tab first.", wrapStyle);
                return;
            }
            GUILayout.Label("Each row is one texture of your VRoid model. Link it to an equipment slot to make that part " +
                            "of the model appear (or disappear) when you equip something in that slot. " +
                            "'Find' makes the part flash on your character.", smallStyle);
            var cfg = Settings.For(ctrl.CurrentFile);
            int slotCount = Enum.GetValues(typeof(Slot)).Length;

            scrollParts = GUILayout.BeginScrollView(scrollParts, GUILayout.ExpandHeight(true));
            foreach (var part in ctrl.Avatar.Parts)
            {
                var rule = cfg.Rule(part.Key);
                GUILayout.BeginHorizontal(GUI.skin.box);
                var r = GUILayoutUtility.GetRect(64, 64, GUILayout.Width(64), GUILayout.Height(64));
                if (part.Texture != null) GUI.DrawTexture(r, part.Texture, ScaleMode.ScaleToFit, true);
                else GUI.Box(r, "no\ntexture");

                GUILayout.BeginVertical();
                GUILayout.Label(part.DisplayName, headerStyle);
                GUILayout.Label(string.Join(", ", part.MaterialNames.ToArray()), smallStyle);

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("◄", GUILayout.Width(28)))
                {
                    rule.Slot = (Slot)(((int)rule.Slot + slotCount - 1) % slotCount);
                    Settings.MarkDirty();
                }
                GUILayout.Label(SlotLabel(rule.Slot), GUI.skin.box, GUILayout.Width(200));
                if (GUILayout.Button("►", GUILayout.Width(28)))
                {
                    rule.Slot = (Slot)(((int)rule.Slot + 1) % slotCount);
                    Settings.MarkDirty();
                }
                if (GUILayout.Button("Find", GUILayout.Width(50))) ctrl.Peek(part.Key);
                GUILayout.EndHorizontal();

                if (rule.Slot != Slot.None && rule.Slot != Slot.Never)
                {
                    int mode = rule.HideWhenEquipped ? 1 : 0;
                    int newMode = GUILayout.Toolbar(mode, new[] { "Show when equipped", "Hide when equipped" });
                    if (newMode != mode)
                    {
                        rule.HideWhenEquipped = newMode == 1;
                        Settings.MarkDirty();
                    }
                }
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUILayout.Label("Tip: use 'Hide when equipped' + Helmet on hair parts so hair doesn't poke through hats.", smallStyle);
        }

        // ------------------------------------------------------------------ display tab

        private void DrawDisplayTab(AvatarController ctrl)
        {
            scrollDisplay = GUILayout.BeginScrollView(scrollDisplay, GUILayout.ExpandHeight(true));

            Plugin.Enabled.Value = GUILayout.Toggle(Plugin.Enabled.Value, " Mod enabled (show VRoid avatars)");
            Plugin.ShowOtherPlayers.Value = GUILayout.Toggle(Plugin.ShowOtherPlayers.Value, " Show other players' VRoid avatars (if you have their .vrm)");
            Plugin.ItemsFollowAvatar.Value = GUILayout.Toggle(Plugin.ItemsFollowAvatar.Value, " Weapons and shields follow the avatar's hands");
            Plugin.AutoBlink.Value = GUILayout.Toggle(Plugin.AutoBlink.Value, " Blinking");

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Valheim armor meshes:", GUILayout.Width(170));
            var modes = Enum.GetNames(typeof(VanillaArmorMode));
            int cur = (int)Plugin.VanillaArmor.Value;
            int sel = GUILayout.Toolbar(cur, new[] { "Hide all", "Hide assigned slots", "Show all" });
            if (sel != cur) Plugin.VanillaArmor.Value = (VanillaArmorMode)sel;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("All avatars height  x" + Plugin.GlobalHeight.Value.ToString("0.00"), GUILayout.Width(170));
            float gh = GUILayout.HorizontalSlider(Plugin.GlobalHeight.Value, 0.5f, 1.5f);
            if (Math.Abs(gh - Plugin.GlobalHeight.Value) > 0.0001f) Plugin.GlobalHeight.Value = Mathf.Round(gh * 100f) / 100f;
            GUILayout.EndHorizontal();

            GUILayout.Space(10);
            GUILayout.Label("Look", headerStyle);
            var shaders = MaterialFactory.AvailableShaders();
            int si = Math.Max(0, shaders.IndexOf(Plugin.ShaderName.Value));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Shader:", GUILayout.Width(170));
            if (GUILayout.Button("◄", GUILayout.Width(28))) Plugin.ShaderName.Value = shaders[(si + shaders.Count - 1) % shaders.Count];
            GUILayout.Label(Plugin.ShaderName.Value, GUI.skin.box, GUILayout.Width(220));
            if (GUILayout.Button("►", GUILayout.Width(28))) Plugin.ShaderName.Value = shaders[(si + 1) % shaders.Count];
            GUILayout.EndHorizontal();
            GUILayout.Label("If the avatar looks wrong (too dark, pink, see-through), try another shader.", smallStyle);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Brightness  " + Plugin.Brightness.Value.ToString("0.00"), GUILayout.Width(170));
            float b = GUILayout.HorizontalSlider(Plugin.Brightness.Value, 0.2f, 2f);
            if (Math.Abs(b - Plugin.Brightness.Value) > 0.005f) Plugin.Brightness.Value = Mathf.Round(b * 100f) / 100f;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Shininess  " + Plugin.Smoothness.Value.ToString("0.00"), GUILayout.Width(170));
            float sm = GUILayout.HorizontalSlider(Plugin.Smoothness.Value, 0f, 1f);
            if (Math.Abs(sm - Plugin.Smoothness.Value) > 0.005f) Plugin.Smoothness.Value = Mathf.Round(sm * 100f) / 100f;
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Transparency:", GUILayout.Width(170));
            int tm = (int)Plugin.Transparency.Value;
            int ntm = GUILayout.Toolbar(tm, new[] { "Auto", "Sharp", "Smooth", "Cut mesh" });
            if (ntm != tm) Plugin.Transparency.Value = (TransparencyMode)ntm;
            GUILayout.EndHorizontal();
            GUILayout.Label("In use: " + MaterialFactory.AlphaMethod, smallStyle);
            GUILayout.Label("Sharp = cut-out shader, Smooth = blended edges, Cut mesh = removes see-through areas from the 3D model (works on every PC).", smallStyle);
            GUILayout.Label("Surfaces: " + MaterialFactory.OpaqueMethod, smallStyle);

            bool det = GUILayout.Toggle(Plugin.AutoDetectAlpha.Value, " Detect transparency from textures");
            bool cull = GUILayout.Toggle(Plugin.CullTransparentTriangles.Value, " Remove invisible triangles");
            bool dbl = GUILayout.Toggle(Plugin.DuplicateDoubleSided.Value, " Double-sided hair/clothes");
            if (det != Plugin.AutoDetectAlpha.Value) Plugin.AutoDetectAlpha.Value = det;
            if (cull != Plugin.CullTransparentTriangles.Value) Plugin.CullTransparentTriangles.Value = cull;
            if (dbl != Plugin.DuplicateDoubleSided.Value) Plugin.DuplicateDoubleSided.Value = dbl;

            GUILayout.Space(6);
            if (ctrl != null && ctrl.Avatar != null && GUILayout.Button("Reload avatar from disk"))
            {
                AvatarLibrary.Reload(ctrl.CurrentFile);
                Show("Reloaded.");
            }

            GUILayout.Space(10);
            GUILayout.Label("Avatar folder:", headerStyle);
            GUILayout.Label(Plugin.AvatarFolder, smallStyle);
            GUILayout.EndScrollView();
        }
    }
}
