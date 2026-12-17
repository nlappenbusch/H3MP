using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using FistVR;
using HarmonyLib;
using UnityEngine;

namespace H3MPWeaponSync
{
    /// <summary>
    /// Weapon/attachment sync fixes for H3MP, as a separate plugin (own DLL, own config), independent of the
    /// Rotwieners build. Works with any H3MP version and also in single player.
    ///
    /// Fix 1: "orphaned" attachments.
    /// When an attachment sits on a sub mount of another attachment (e.g. a bipod or barrel extension on a rail
    /// adapter) and H3MP detaches the adapter first, the sub mount loses its owner (mount.Parent == null).
    /// Detaching the child afterwards then throws a NullReferenceException in the game's OnDetach
    /// (AttachableBipodInterface: 134 times in one session). The exception aborts H3MP's item update, so the
    /// attachment stays half attached, the rest of that weapon's data is dropped, and it repeats every update:
    /// attachments hang/float or end up on different spots for the other player.
    /// For exactly that state this plugin runs a null safe version of the detach; everything else is vanilla.
    ///
    /// Part 2 (needs H3MP, since 0.2.0): weapon operating-state sync, see State/StateSync.cs.
    /// </summary>
    [BepInPlugin(Guid, "H3MP Weapon Sync", Version)]
    [BepInDependency(H3MPGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class WeaponSyncPlugin : BaseUnityPlugin
    {
        public const string Guid = "nlappenbusch.H3MP.WeaponSync";
        public const string Version = "0.2.0";
        public const string H3MPGuid = "VIP.TommySoucy.H3MP";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> CfgSafeDetach;
        internal static ConfigEntry<bool> CfgDebug;

        private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();

        private void Awake()
        {
            Log = Logger;
            CfgSafeDetach = Config.Bind("Attachments", "SafeOrphanDetach", true,
                "Detach attachments whose mount lost its owner (e.g. bipod on a removed rail adapter) without crashing, " +
                "so H3MP's attachment sync is not aborted.");
            CfgDebug = Config.Bind("Debug", "LogFixes", true,
                "Log every case a fix was applied (first 10 per kind in detail, then every 50th).");

            Harmony harmony = new Harmony(Guid);
            Type[] patches = { typeof(BaseInterfaceOnDetachPatch), typeof(BipodInterfaceOnDetachPatch), typeof(StockOnAttachPatch), typeof(StockOnDetachPatch) };
            for (int i = 0; i < patches.Length; ++i)
            {
                try
                {
                    harmony.CreateClassProcessor(patches[i]).Patch();
                }
                catch (Exception e)
                {
                    Logger.LogError("Patch " + patches[i].Name + " failed: " + e);
                }
            }
            // Weapon operating-state sync needs H3MP; kept out of this method so the plugin also loads without H3MP
            if (Chainloader.PluginInfos.ContainsKey(H3MPGuid))
            {
                try
                {
                    StartStateSync();
                }
                catch (Exception e)
                {
                    Logger.LogError("Weapon state sync could not start: " + e);
                }
            }
            else
            {
                Logger.LogInfo("H3MP not loaded, weapon state sync disabled");
            }
            Logger.LogInfo("H3MP Weapon Sync " + Version + " initialized");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void StartStateSync()
        {
            State.StateSync.Init(Config, Logger, gameObject, Guid + ".state");
        }

        internal static void Note(string kind, string details)
        {
            if (CfgDebug == null || !CfgDebug.Value || Log == null) return;
            int n;
            counts.TryGetValue(kind, out n);
            counts[kind] = ++n;
            if (n <= 10 || n % 50 == 0)
            {
                Log.LogInfo(kind + " #" + n + ": " + details);
            }
        }

        internal static string Name(UnityEngine.Object o)
        {
            return o == null ? "null" : o.name;
        }
    }

    internal static class OrphanDetach
    {
        /// <summary>The attachment's mount (or its root mount) has no owning object anymore</summary>
        public static bool IsOrphaned(FVRFireArmAttachmentInterface iface)
        {
            if (iface == null) return false;
            FVRFireArmAttachment att = iface.Attachment;
            if (att == null) return false;
            FVRFireArmAttachmentMount mount = att.curMount;
            if (mount == null) return false;
            if (mount.Parent == null) return true;
            FVRFireArmAttachmentMount root = mount.GetRootMount();
            return root == null || root.Parent == null;
        }

        /// <summary>Null safe copy of FVRFireArmAttachmentInterface.OnDetach (game version 0.120)</summary>
        public static void SafeBaseOnDetach(FVRFireArmAttachmentInterface iface)
        {
            FVRFireArmAttachment att = iface.Attachment;
            FVRFireArmAttachmentMount mount = att != null ? att.curMount : null;

            MuzzleDevice muzzleDevice = att as MuzzleDevice;
            if (muzzleDevice != null && mount != null)
            {
                try
                {
                    AttachableFirearm af = null;
                    if (mount.AmIOnAnAttachableFirearm(ref af) && af != null)
                    {
                        af.DeRegisterMuzzleDevice(muzzleDevice);
                    }
                    else
                    {
                        FVRFireArmAttachmentMount root = mount.GetRootMount();
                        FVRFireArm fireArm = root != null ? root.Parent as FVRFireArm : null;
                        if (fireArm != null) fireArm.DeRegisterMuzzleDevice(muzzleDevice);
                    }
                }
                catch (Exception e)
                {
                    WeaponSyncPlugin.Note("muzzle deregister failed", e.GetType().Name + " on " + WeaponSyncPlugin.Name(att));
                }
            }

            if (att != null)
            {
                try
                {
                    SM.PlayCoreSoundOverrides(FVRPooledAudioType.GenericClose, att.AudClipDettach, iface.transform.position, new Vector2(0.2f, 0.2f), new Vector2(1f, 1.1f));
                }
                catch (Exception)
                {
                    // Sound only
                }
            }

            if (mount != null && iface.SubMounts != null)
            {
                for (int i = 0; i < iface.SubMounts.Length; i++)
                {
                    FVRFireArmAttachmentMount sub = iface.SubMounts[i];
                    if (sub == null) continue;
                    sub.Parent = null;
                    if (mount.SubMounts == null || !mount.SubMounts.Contains(sub)) continue;
                    mount.SubMounts.Remove(sub);
                    if (mount.Parent != null && sub.AttachmentsList != null)
                    {
                        for (int j = 0; j < sub.AttachmentsList.Count; j++)
                        {
                            if (sub.AttachmentsList[j] != null)
                            {
                                mount.Parent.DeRegisterAttachment(sub.AttachmentsList[j]);
                            }
                        }
                    }
                }
            }

            if (att != null && att.Sensor != null)
            {
                att.Sensor.SetTriggerState(true);
            }
        }
    }

    /// <summary>Base interface (rail adapters, barrel extensions, ...): vanilla unless the mount lost its owner</summary>
    [HarmonyPatch(typeof(FVRFireArmAttachmentInterface), "OnDetach")]
    internal static class BaseInterfaceOnDetachPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(FVRFireArmAttachmentInterface __instance)
        {
            if (!WeaponSyncPlugin.CfgSafeDetach.Value || !OrphanDetach.IsOrphaned(__instance)) return true;
            OrphanDetach.SafeBaseOnDetach(__instance);
            WeaponSyncPlugin.Note("Orphan detach", "attachment " + WeaponSyncPlugin.Name(__instance.Attachment) + " (" + __instance.GetType().Name + ")");
            return false;
        }
    }

    /// <summary>Bipod: same, plus unlinking the bipod from the weapon it was registered on</summary>
    [HarmonyPatch(typeof(AttachableBipodInterface), "OnDetach")]
    internal static class BipodInterfaceOnDetachPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(AttachableBipodInterface __instance)
        {
            if (!WeaponSyncPlugin.CfgSafeDetach.Value || !OrphanDetach.IsOrphaned(__instance)) return true;

            FVRFireArmBipod bipod = __instance.Bipod;
            if (bipod != null)
            {
                try
                {
                    if (bipod.isActiveAndEnabled) bipod.Contract(true);
                }
                catch (Exception)
                {
                    // Visual only
                }
                // The weapon the bipod was registered on is still known through the bipod itself
                FVRPhysicalObject owner = bipod.FireArm;
                if (owner != null && owner.Bipod == bipod) owner.Bipod = null;
                bipod.FireArm = null;
            }
            OrphanDetach.SafeBaseOnDetach(__instance);
            WeaponSyncPlugin.Note("Orphan bipod detach", "attachment " + WeaponSyncPlugin.Name(__instance.Attachment));
            return false;
        }
    }

    /// <summary>Remembers which weapon a stock registered itself on, so an orphaned stock can still unregister</summary>
    [HarmonyPatch(typeof(AttachableStock), "OnAttach")]
    internal static class StockOnAttachPatch
    {
        internal static readonly Dictionary<AttachableStock, FVRFireArm> owners = new Dictionary<AttachableStock, FVRFireArm>();

        private static void Postfix(AttachableStock __instance)
        {
            FVRFireArm fireArm = __instance.Attachment != null && __instance.Attachment.curMount != null ? __instance.Attachment.curMount.Parent as FVRFireArm : null;
            if (fireArm != null) owners[__instance] = fireArm;
        }
    }

    /// <summary>Stock: vanilla does (curMount.Parent as FVRFireArm).StockPos = null, which throws on an orphaned mount</summary>
    [HarmonyPatch(typeof(AttachableStock), "OnDetach")]
    internal static class StockOnDetachPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(AttachableStock __instance)
        {
            FVRFireArm owner;
            StockOnAttachPatch.owners.TryGetValue(__instance, out owner);
            StockOnAttachPatch.owners.Remove(__instance);

            FVRFireArmAttachment att = __instance.Attachment;
            bool unsafeVanilla = att == null || att.curMount == null || !(att.curMount.Parent is FVRFireArm);
            if (!WeaponSyncPlugin.CfgSafeDetach.Value || !unsafeVanilla) return true;

            if (owner != null && owner.StockPos == __instance.Point_Stock)
            {
                owner.StockPos = null;
                owner.HasActiveShoulderStock = false;
            }
            OrphanDetach.SafeBaseOnDetach(__instance);
            WeaponSyncPlugin.Note("Orphan stock detach", "attachment " + WeaponSyncPlugin.Name(att) + " weapon " + WeaponSyncPlugin.Name(owner));
            return false;
        }
    }
}