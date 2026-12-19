using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VRoidValheim
{
    internal enum Slot
    {
        None,        // always visible
        Helmet,
        Chest,
        Legs,
        Shoulders,   // capes
        Utility,     // belts
        Trinket,
        RightHand,   // weapon / tool
        LeftHand,    // shield / torch / off-hand
        Never,       // always hidden
    }

    internal sealed class PartRule
    {
        public Slot Slot = Slot.None;
        public bool HideWhenEquipped; // false: shown only while the slot is equipped
    }

    internal sealed class AvatarSettings
    {
        public float Height = 1f;
        public float VerticalOffset = 0f;
        public readonly Dictionary<string, PartRule> Parts = new Dictionary<string, PartRule>();

        public PartRule Rule(string key)
        {
            if (!Parts.TryGetValue(key, out var r)) Parts[key] = r = new PartRule();
            return r;
        }
    }

    /// <summary>Settings stored in BepInEx/config/VRoidValheim/settings.json.</summary>
    internal static class Settings
    {
        public const string NoneValue = "<none>";

        public static string DefaultAvatar = "";
        public static readonly Dictionary<string, string> PerCharacter = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, AvatarSettings> Avatars = new Dictionary<string, AvatarSettings>(StringComparer.OrdinalIgnoreCase);

        private static string FilePath => Path.Combine(Plugin.DataFolder, "settings.json");
        private static bool dirty;
        private static float dirtySince;

        /// <summary>Incremented on every change so controllers know to re-evaluate.</summary>
        public static int Revision;

        public static string AvatarFor(string characterName)
        {
            if (!string.IsNullOrEmpty(characterName) && PerCharacter.TryGetValue(characterName, out var f))
                return f == NoneValue ? "" : f;
            return DefaultAvatar ?? "";
        }

        public static AvatarSettings For(string avatarFile)
        {
            if (string.IsNullOrEmpty(avatarFile)) return new AvatarSettings();
            if (!Avatars.TryGetValue(avatarFile, out var s)) Avatars[avatarFile] = s = new AvatarSettings();
            return s;
        }

        public static void MarkDirty()
        {
            Revision++;
            if (!dirty) dirtySince = UnityEngine.Time.realtimeSinceStartup;
            dirty = true;
        }

        public static void Tick()
        {
            if (dirty && UnityEngine.Time.realtimeSinceStartup - dirtySince > 1f) Save();
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var root = Json.Parse(File.ReadAllText(FilePath)) as Dictionary<string, object>;
                if (root == null) return;
                DefaultAvatar = Json.Str(root, "defaultAvatar", "");
                PerCharacter.Clear();
                foreach (var kv in Json.Obj(root, "perCharacter") ?? new Dictionary<string, object>())
                    if (kv.Value is string s) PerCharacter[kv.Key] = s;
                Avatars.Clear();
                foreach (var kv in Json.Obj(root, "avatars") ?? new Dictionary<string, object>())
                {
                    var a = new AvatarSettings
                    {
                        Height = (float)Json.Num(kv.Value, "height", 1),
                        VerticalOffset = (float)Json.Num(kv.Value, "verticalOffset", 0),
                    };
                    foreach (var p in Json.Obj(kv.Value, "parts") ?? new Dictionary<string, object>())
                    {
                        var rule = new PartRule { HideWhenEquipped = Json.Bool(p.Value, "hideWhenEquipped") };
                        if (Enum.GetNames(typeof(Slot)).Contains(Json.Str(p.Value, "slot", "None")))
                            rule.Slot = (Slot)Enum.Parse(typeof(Slot), Json.Str(p.Value, "slot", "None"));
                        a.Parts[p.Key] = rule;
                    }
                    Avatars[kv.Key] = a;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not read settings.json: " + e.Message);
            }
            Revision++;
        }

        public static void Save()
        {
            dirty = false;
            try
            {
                var avatars = new SortedDictionary<string, object>();
                foreach (var kv in Avatars)
                {
                    var parts = new SortedDictionary<string, object>();
                    foreach (var p in kv.Value.Parts)
                    {
                        if (p.Value.Slot == Slot.None && !p.Value.HideWhenEquipped) continue;
                        parts[p.Key] = new SortedDictionary<string, object>
                        {
                            { "slot", p.Value.Slot.ToString() },
                            { "hideWhenEquipped", p.Value.HideWhenEquipped },
                        };
                    }
                    avatars[kv.Key] = new SortedDictionary<string, object>
                    {
                        { "height", (double)kv.Value.Height },
                        { "verticalOffset", (double)kv.Value.VerticalOffset },
                        { "parts", parts },
                    };
                }
                var root = new SortedDictionary<string, object>
                {
                    { "defaultAvatar", DefaultAvatar ?? "" },
                    { "perCharacter", new SortedDictionary<string, object>(PerCharacter.ToDictionary(k => k.Key, k => (object)k.Value)) },
                    { "avatars", avatars },
                };
                Directory.CreateDirectory(Plugin.DataFolder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(root));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not save settings.json: " + e.Message);
            }
        }
    }
}
