using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using FistVR;
using HarmonyLib;
using UnityEngine;

namespace H3MP.Patches
{
    /// <summary>
    /// Guards against game exceptions seen in multiplayer sessions that otherwise abort the rest of the
    /// surrounding work (e.g. H3MP's attachment sync or a sosig's brain update). Each guard swallows only
    /// NullReferenceExceptions from one specific method, logs the first occurrences with the object involved,
    /// and counts the rest. Separate plugin with its own config, so it can never prevent H3MP from loading.
    /// </summary>
    [BepInPlugin(Guid, "H3MP robustness fixes", "1.0.0")]
    [BepInDependency(Mod.pluginGuid, BepInDependency.DependencyFlags.HardDependency)]
    public class RobustnessPlugin : BaseUnityPlugin
    {
        public const string Guid = "VIP.TommySoucy.H3MP.Robustness";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> CfgEnabled;

        private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        private const int DetailedLogs = 5;

        private void Awake()
        {
            Log = Logger;
            CfgEnabled = Config.Bind("Robustness", "Enabled", true,
                "Catch known NullReferenceExceptions in attachment detaching, reflex sight setup and sosig equipment scanning " +
                "so they don't abort the surrounding work. Every caught exception is logged.");
            if (!CfgEnabled.Value)
            {
                Logger.LogInfo("Robustness fixes disabled in config");
                return;
            }

            Harmony harmony = new Harmony(Guid);
            Type[] guards = { typeof(AttachmentDetachGuard), typeof(ReflexSightAwakeGuard), typeof(SosigEquipmentScanGuard) };
            for (int i = 0; i < guards.Length; ++i)
            {
                try
                {
                    harmony.CreateClassProcessor(guards[i]).Patch();
                }
                catch (Exception e)
                {
                    Logger.LogError("Robustness guard " + guards[i].Name + " failed to apply: " + e);
                }
            }
            Logger.LogInfo("Robustness fixes initialized");
        }

        /// <summary>Returns null (swallow) for NullReferenceExceptions, logs the first few with details</summary>
        internal static Exception Handle(string where, Exception exception, string details)
        {
            if (exception == null) return null;
            if (!(exception is NullReferenceException)) return exception;

            int n;
            counts.TryGetValue(where, out n);
            counts[where] = ++n;
            try
            {
                if (Log != null)
                {
                    if (n <= DetailedLogs)
                    {
                        Log.LogWarning("Caught NullReferenceException in " + where + " (" + details + ")" + (n == 1 ? ":\n" + exception.StackTrace : ""));
                    }
                    else if (n == DetailedLogs + 1 || n % 100 == 0)
                    {
                        Log.LogWarning("Caught NullReferenceException in " + where + " " + n + " times so far");
                    }
                }
            }
            catch
            {
                // Logging must never throw from a finalizer
            }
            return null;
        }

        internal static string Name(Component c)
        {
            try
            {
                return c == null ? "null" : c.gameObject.name;
            }
            catch
            {
                return "?";
            }
        }
    }

    /// <summary>
    /// Detaching some attachments throws inside the game's OnDetach. When this happens during H3MP's attachment
    /// sync, the rest of the sync for that attachment (scale, kinematic state, mount bookkeeping) is skipped.
    /// </summary>
    [HarmonyPatch(typeof(FVRFireArmAttachmentInterface), "OnDetach")]
    internal static class AttachmentDetachGuard
    {
        private static Exception Finalizer(Exception __exception, FVRFireArmAttachmentInterface __instance)
        {
            if (__exception == null) return null;
            return RobustnessPlugin.Handle("FVRFireArmAttachmentInterface.OnDetach", __exception,
                "interface " + RobustnessPlugin.Name(__instance) + ", attachment " + (__instance == null ? "?" : RobustnessPlugin.Name(__instance.Attachment)));
        }
    }

    /// <summary>Some reflex sights throw in Awake when spawned (seen with ScopeHAMComboScope4x24 spawned by H3MP)</summary>
    [HarmonyPatch(typeof(ReflexSightController), "Awake")]
    internal static class ReflexSightAwakeGuard
    {
        private static Exception Finalizer(Exception __exception, ReflexSightController __instance)
        {
            if (__exception == null) return null;
            return RobustnessPlugin.Handle("ReflexSightController.Awake", __exception, "object " + RobustnessPlugin.Name(__instance));
        }
    }

    /// <summary>
    /// Sosigs scanning for equipment can hit objects without the expected components and throw, which aborts the
    /// rest of that sosig's brain update. Seen with Rotwieners quest NPCs in multiplayer.
    /// </summary>
    [HarmonyPatch(typeof(Sosig), "EquipmentScanCycle")]
    internal static class SosigEquipmentScanGuard
    {
        private static Exception Finalizer(Exception __exception, Sosig __instance)
        {
            if (__exception == null) return null;
            return RobustnessPlugin.Handle("Sosig.EquipmentScanCycle", __exception, "sosig " + RobustnessPlugin.Name(__instance));
        }
    }
}
