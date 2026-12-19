using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace VRoidValheim
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.vroidvalheim.avatar";
        public const string Name = "VRoid Valheim";
        public const string Version = "1.2.0";

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        internal static string DataFolder;
        internal static string AvatarFolder;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<KeyboardShortcut> MenuKey;
        internal static ConfigEntry<float> GlobalHeight;
        internal static ConfigEntry<bool> ShowOtherPlayers;
        internal static ConfigEntry<VanillaArmorMode> VanillaArmor;
        internal static ConfigEntry<bool> ItemsFollowAvatar;
        internal static ConfigEntry<bool> AutoBlink;
        internal static ConfigEntry<string> ShaderName;
        internal static ConfigEntry<float> Brightness;
        internal static ConfigEntry<float> Smoothness;
        internal static ConfigEntry<TransparencyMode> Transparency;
        internal static ConfigEntry<bool> AutoDetectAlpha;
        internal static ConfigEntry<bool> CullTransparentTriangles;
        internal static ConfigEntry<bool> DuplicateDoubleSided;
        internal static ConfigEntry<float> MenuScale;

        private Harmony harmony;
        private float nextScan;
        private AvatarMenu menu;
        private float worldRetestAt;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            DataFolder = Path.Combine(Paths.ConfigPath, "VRoidValheim");
            AvatarFolder = Path.Combine(DataFolder, "Avatars");
            try
            {
                Directory.CreateDirectory(AvatarFolder);
                string readme = Path.Combine(AvatarFolder, "PUT YOUR .VRM FILES HERE.txt");
                if (!File.Exists(readme))
                    File.WriteAllText(readme,
                        "Copy VRoid Studio avatars (.vrm files exported from VRoid Studio) into this folder,\r\n" +
                        "or use the 'Import .vrm file...' button in the in-game VRoid menu (default key: F8).\r\n");
            }
            catch (Exception e)
            {
                Log.LogWarning("Could not create avatar folder: " + e.Message);
            }

            Enabled = Config.Bind("General", "Enabled", true, "Show VRoid avatars instead of the Viking body.");
            MenuKey = Config.Bind("General", "MenuKey", new KeyboardShortcut(KeyCode.F8), "Key that opens the VRoid avatar menu.");
            MenuScale = Config.Bind("General", "MenuScale", 1f, new ConfigDescription("Size of the in-game menu.", new AcceptableValueRange<float>(0.5f, 3f)));
            GlobalHeight = Config.Bind("Avatar", "GlobalHeightMultiplier", 1f, new ConfigDescription("Extra height multiplier applied to every avatar (1 = same height as the Viking).", new AcceptableValueRange<float>(0.3f, 2f)));
            ShowOtherPlayers = Config.Bind("Avatar", "ShowOtherPlayersAvatars", true, "Show VRoid avatars of other players who use this mod (they need to have the same .vrm file in their avatar folder on your PC too).");
            VanillaArmor = Config.Bind("Avatar", "VanillaArmor", VanillaArmorMode.HideAll, "HideAll: never draw Valheim armor on the avatar. HideAssignedSlots: hide Valheim armor only for slots you assigned avatar parts to. ShowAll: always draw Valheim armor.");
            ItemsFollowAvatar = Config.Bind("Avatar", "ItemsFollowAvatarHands", true, "Move weapons, shields and tools so they sit in the avatar's hands / on its back.");
            AutoBlink = Config.Bind("Avatar", "AutoBlink", true, "Let the avatar blink.");
            ShaderName = Config.Bind("Rendering", "Shader", MaterialFactory.Auto, "Shader used for avatar materials. 'Auto' picks the best one available in the game. Can be changed from the in-game menu.");
            Brightness = Config.Bind("Rendering", "Brightness", 1f, new ConfigDescription("Avatar colour multiplier.", new AcceptableValueRange<float>(0.2f, 2f)));
            Smoothness = Config.Bind("Rendering", "Smoothness", 0.1f, new ConfigDescription("Avatar shininess (0 = matte).", new AcceptableValueRange<float>(0f, 1f)));
            Transparency = Config.Bind("Rendering", "Transparency", TransparencyMode.Auto, "How see-through texture areas (eyelashes, hair tips, eye highlights) are drawn. Auto: sharp cut-out shader if the game supports it, otherwise cut the transparent areas out of the mesh. Cutout: only cut-out. Blend: prefer smooth blending. Mesh: cut transparent areas out of the 3D model (works with any shader). Shader methods are tested in-game before use; if none works, Mesh is used.");
            AutoDetectAlpha = Config.Bind("Rendering", "DetectAlphaFromTextures", true, "Respect texture transparency even for materials the .vrm file marks as opaque.");
            CullTransparentTriangles = Config.Bind("Rendering", "RemoveInvisibleTriangles", true, "Remove triangles that are completely transparent in their texture when loading (requires reloading the avatar).");
            DuplicateDoubleSided = Config.Bind("Rendering", "DoubleSidedFaces", true, "Add back faces for double-sided materials such as hair (requires reloading the avatar).");

            Brightness.SettingChanged += (_, __) => MaterialFactory.ReapplyAll(AvatarLibrary.Loaded);
            Smoothness.SettingChanged += (_, __) => MaterialFactory.ReapplyAll(AvatarLibrary.Loaded);
            ShaderName.SettingChanged += (_, __) => { MaterialFactory.ResetPlan(); AvatarLibrary.ReloadAll(); };
            Transparency.SettingChanged += (_, __) => { MaterialFactory.ResetPlan(); AvatarLibrary.ReloadAll(); };
            AutoDetectAlpha.SettingChanged += (_, __) => AvatarLibrary.ReloadAll();
            CullTransparentTriangles.SettingChanged += (_, __) => AvatarLibrary.ReloadAll();
            DuplicateDoubleSided.SettingChanged += (_, __) => AvatarLibrary.ReloadAll();
            Enabled.SettingChanged += (_, __) => Settings.MarkDirty();
            GlobalHeight.SettingChanged += (_, __) => Settings.MarkDirty();
            ShowOtherPlayers.SettingChanged += (_, __) => Settings.MarkDirty();
            VanillaArmor.SettingChanged += (_, __) => Settings.MarkDirty();

            Settings.Load();

            if (!Valheim.Init()) return;

            harmony = new Harmony(Guid);
            Patches.Apply(harmony);

            menu = gameObject.AddComponent<AvatarMenu>();
            Log.LogInfo($"{Name} {Version} loaded. Avatar folder: {AvatarFolder}");
        }

        private void Update()
        {
            if (menu != null && MenuKey.Value.IsDown()) menu.Toggle();

            // Attach a controller to every player object (local, remote and the main-menu preview).
            if (Time.unscaledTime >= nextScan && Valheim.PlayerType != null)
            {
                nextScan = Time.unscaledTime + 0.5f;
                foreach (var obj in FindObjectsByType(Valheim.PlayerType, FindObjectsSortMode.None))
                {
                    var c = obj as Component;
                    if (c != null && c.GetComponent<AvatarController>() == null)
                        c.gameObject.AddComponent<AvatarController>();
                }
            }
            // The first test may run on the main menu where few game materials are loaded. If it found no
            // transparency shader, test again once in the world, where many more materials exist.
            if (!MaterialFactory.PlannedInWorld && MaterialFactory.IsPlanned && !MaterialFactory.HasAlpha &&
                Transparency.Value != TransparencyMode.Mesh && Valheim.LocalPlayer() != null && Time.unscaledTime > worldRetestAt)
            {
                if (worldRetestAt == 0f) worldRetestAt = Time.unscaledTime + 5f; // let the world finish loading
                else
                {
                    MaterialFactory.ResetPlan();
                    if (MaterialFactory.HasAlpha) AvatarLibrary.ReloadAll();
                }
            }
            Settings.Tick();
        }

        private void OnDestroy()
        {
            Settings.Save();
            harmony?.UnpatchSelf();
        }
    }
}
