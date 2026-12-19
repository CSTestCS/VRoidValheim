using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>
    /// Thin reflection layer over the game's own classes. Using reflection (instead of compiling against
    /// assembly_valheim.dll) keeps the mod working across most game patches; anything missing just degrades gracefully.
    /// </summary>
    internal static class Valheim
    {
        public static Type PlayerType;
        public static Type VisEquipmentType;
        public static Type ZNetViewType;

        private static FieldInfo localPlayerField;
        private static MethodInfo getPlayerName;
        private static FieldInfo nviewField;
        private static MethodInfo nviewIsValid, nviewGetZdo, nviewIsOwner;
        private static MethodInfo zdoSetString, zdoGetString;

        private static readonly Dictionary<string, FieldInfo> visFields = new Dictionary<string, FieldInfo>();

        public const string ZdoKey = "VRoidValheim_Avatar";

        public static bool Init()
        {
            PlayerType = AccessTools.TypeByName("Player");
            VisEquipmentType = AccessTools.TypeByName("VisEquipment");
            ZNetViewType = AccessTools.TypeByName("ZNetView");
            if (PlayerType == null || VisEquipmentType == null)
            {
                Plugin.Log.LogError("Could not find Valheim's Player/VisEquipment classes. Is this Valheim?");
                return false;
            }
            localPlayerField = AccessTools.Field(PlayerType, "m_localPlayer");
            getPlayerName = AccessTools.Method(PlayerType, "GetPlayerName");
            nviewField = AccessTools.Field(PlayerType, "m_nview");
            if (ZNetViewType != null)
            {
                nviewIsValid = AccessTools.Method(ZNetViewType, "IsValid");
                nviewGetZdo = AccessTools.Method(ZNetViewType, "GetZDO");
                nviewIsOwner = AccessTools.Method(ZNetViewType, "IsOwner");
            }
            var zdoType = AccessTools.TypeByName("ZDO");
            if (zdoType != null)
            {
                zdoSetString = AccessTools.Method(zdoType, "Set", new[] { typeof(string), typeof(string) });
                zdoGetString = AccessTools.Method(zdoType, "GetString", new[] { typeof(string), typeof(string) });
            }
            return true;
        }

        public static Component LocalPlayer()
        {
            return localPlayerField?.GetValue(null) as Component;
        }

        public static string PlayerName(Component player)
        {
            try { return getPlayerName?.Invoke(player, null) as string ?? ""; }
            catch { return ""; }
        }

        private static object NView(Component player)
        {
            var nv = nviewField?.GetValue(player);
            if (nv == null && ZNetViewType != null) nv = player.GetComponent(ZNetViewType);
            return nv;
        }

        /// <summary>True when the player object is part of a running network session (not the main menu preview).</summary>
        public static bool IsNetworked(Component player)
        {
            try
            {
                var nv = NView(player);
                return nv != null && nviewIsValid != null && (bool)nviewIsValid.Invoke(nv, null);
            }
            catch { return false; }
        }

        private static object Zdo(Component player)
        {
            try
            {
                var nv = NView(player);
                if (nv == null || nviewIsValid == null || !(bool)nviewIsValid.Invoke(nv, null)) return null;
                return nviewGetZdo?.Invoke(nv, null);
            }
            catch { return null; }
        }

        public static bool IsOwner(Component player)
        {
            try
            {
                var nv = NView(player);
                return nv != null && nviewIsOwner != null && (bool)nviewIsOwner.Invoke(nv, null);
            }
            catch { return false; }
        }

        public static string GetSyncedAvatar(Component player)
        {
            try
            {
                var zdo = Zdo(player);
                if (zdo == null || zdoGetString == null) return null;
                return zdoGetString.Invoke(zdo, new object[] { ZdoKey, "" }) as string;
            }
            catch { return null; }
        }

        public static void SetSyncedAvatar(Component player, string file)
        {
            try
            {
                var zdo = Zdo(player);
                if (zdo == null || zdoSetString == null || !IsOwner(player)) return;
                var current = zdoGetString?.Invoke(zdo, new object[] { ZdoKey, "" }) as string;
                if (current != file) zdoSetString.Invoke(zdo, new object[] { ZdoKey, file ?? "" });
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug("Avatar sync failed: " + e.Message);
            }
        }

        // ------------------------------------------------------------- VisEquipment

        private static FieldInfo VisField(string name)
        {
            if (!visFields.TryGetValue(name, out var f))
                visFields[name] = f = VisEquipmentType != null ? AccessTools.Field(VisEquipmentType, name) : null;
            return f;
        }

        public static T Vis<T>(Component vis, string field) where T : class
        {
            try { return VisField(field)?.GetValue(vis) as T; }
            catch { return null; }
        }

        public static int VisInt(Component vis, string field)
        {
            try
            {
                var f = VisField(field);
                return f != null ? (int)f.GetValue(vis) : 0;
            }
            catch { return 0; }
        }

        public static IEnumerable<GameObject> VisObjects(Component vis, string field)
        {
            object v;
            try { v = VisField(field)?.GetValue(vis); }
            catch { yield break; }
            if (v is GameObject go) { if (go) yield return go; }
            else if (v is IEnumerable list)
                foreach (var o in list)
                    if (o is GameObject g && g) yield return g;
        }

        /// <summary>Hash field that is non-zero while the slot has an item (works for remote players too).</summary>
        public static string HashFieldFor(Slot slot)
        {
            switch (slot)
            {
                case Slot.Helmet: return "m_currentHelmetItemHash";
                case Slot.Chest: return "m_currentChestItemHash";
                case Slot.Legs: return "m_currentLegItemHash";
                case Slot.Shoulders: return "m_currentShoulderItemHash";
                case Slot.Utility: return "m_currentUtilityItemHash";
                case Slot.Trinket: return "m_currentTrinketItemHash";
                case Slot.RightHand: return "m_currentRightItemHash";
                case Slot.LeftHand: return "m_currentLeftItemHash";
                default: return null;
            }
        }

        public static string InstanceFieldFor(Slot slot)
        {
            switch (slot)
            {
                case Slot.Helmet: return "m_helmetItemInstance";
                case Slot.Chest: return "m_chestItemInstances";
                case Slot.Legs: return "m_legItemInstances";
                case Slot.Shoulders: return "m_shoulderItemInstances";
                case Slot.Utility: return "m_utilityItemInstances";
                case Slot.Trinket: return "m_trinketItemInstances";
                default: return null;
            }
        }

        public static readonly Slot[] ArmorSlots = { Slot.Helmet, Slot.Chest, Slot.Legs, Slot.Shoulders, Slot.Utility, Slot.Trinket };
    }
}
