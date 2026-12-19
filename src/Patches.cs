using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace VRoidValheim
{
    /// <summary>
    /// Small, optional patches so the in-game menu gets a free mouse cursor and doesn't move the character.
    /// Every patch is looked up by name and skipped if the game changed.
    /// </summary>
    internal static class Patches
    {
        public static void Apply(Harmony h)
        {
            TryPatch(h, "GameCamera:UpdateMouseCapture", prefix: nameof(MouseCapturePrefix));
            TryPatch(h, "PlayerController:TakeInput", postfix: nameof(BlockInputPostfix));
            TryPatch(h, "Player:TakeInput", postfix: nameof(BlockInputPostfix));
            TryPatch(h, "ZInput:GetMouseScrollWheel", postfix: nameof(ScrollPostfix));
        }

        private static void TryPatch(Harmony h, string target, string prefix = null, string postfix = null)
        {
            try
            {
                var m = AccessTools.Method(target);
                if (m == null)
                {
                    Plugin.Log.LogDebug("Patch target not found (ok): " + target);
                    return;
                }
                h.Patch(m,
                    prefix: prefix != null ? new HarmonyMethod(typeof(Patches), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(Patches), postfix) : null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Could not patch " + target + ": " + e.Message);
            }
        }

        private static bool MouseCapturePrefix()
        {
            if (!AvatarMenu.IsOpen) return true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            return false;
        }

        private static void BlockInputPostfix(ref bool __result)
        {
            if (AvatarMenu.IsOpen) __result = false;
        }

        private static void ScrollPostfix(ref float __result)
        {
            if (AvatarMenu.IsOpen) __result = 0f;
        }
    }
}
