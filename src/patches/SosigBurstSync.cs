using System;
using BepInEx.Configuration;
using FistVR;
using H3MP.Networking;
using H3MP.Tracking;
using HarmonyLib;

namespace H3MP.Patches
{
    /// <summary>
    /// Makes sosig "bursts" (exploding links) visible to players that do not control the sosig.
    ///
    /// Without this, only the controller saw bursts:
    /// - Rotwieners clears dead zombies after 5 seconds with Sosig.ClearSosig(), which explodes every link.
    ///   H3MP has a SosigClear message for that, but its patch was never registered, so for everyone else the
    ///   corpse simply vanished when the controller destroyed it.
    /// - Link integrity received from the controller was written into the same array it was compared with,
    ///   so changes were never applied, and a link exploding on the controller never exploded for others.
    /// - Hits on a corpse were not predicted, so shooting a dead sosig never made it burst for the shooter.
    /// </summary>
    public static class SosigBurstSync
    {
        internal static ConfigEntry<bool> CfgEnabled;

        public static bool Enabled
        {
            get { return CfgEnabled == null || CfgEnabled.Value; }
        }

        public static void Bind(ConfigFile config)
        {
            CfgEnabled = config.Bind("Sosigs", "SyncBursts", true,
                "Show sosig bursts (exploding body parts, Rotwieners corpse clearing) to every player, not only to the " +
                "player who controls the sosig. Also lets hits on corpses make them burst, like in single player.");
        }

        public static void Patch(Harmony harmony)
        {
            try
            {
                harmony.Patch(AccessTools.Method(typeof(Sosig), "ClearSosig"), new HarmonyMethod(typeof(SosigBurstSync), "ClearSosigPrefix"));
            }
            catch (Exception e)
            {
                Mod.LogError("SosigBurstSync: could not patch Sosig.ClearSosig: " + e);
            }
        }

        private static TrackedSosig GetTracked(Sosig sosig)
        {
            if (sosig == null) return null;
            TrackedSosig tracked;
            if (GameManager.trackedSosigBySosig.TryGetValue(sosig, out tracked)) return tracked;
            return sosig.GetComponent<TrackedSosig>();
        }

        /// <summary>Controller clears a sosig: tell everyone else so it bursts for them too (destruction itself stays H3MP's normal path)</summary>
        private static void ClearSosigPrefix(Sosig __instance)
        {
            try
            {
                if (!Enabled || SosigPatch.sosigClearSkip > 0 || Mod.managerObject == null) return;
                TrackedSosig tracked = GetTracked(__instance);
                if (tracked == null || tracked.data == null || tracked.data.trackedID < 0 || tracked.data.controller != GameManager.ID) return;

                if (ThreadManager.host)
                {
                    ServerSend.SosigClear(tracked.data.trackedID);
                }
                else
                {
                    ClientSend.SosigClear(tracked.data.trackedID);
                }
                if (SosigDeathPrediction.DebugLog) SosigDeathPrediction.Log("CLEAR sent | sosig " + tracked.data.trackedID);
            }
            catch (Exception e)
            {
                Mod.LogError("SosigBurstSync: sending clear failed: " + e);
            }
        }

        /// <summary>Received a clear for a sosig: explode all remaining links locally, visual only. The controller destroys the sosig.</summary>
        public static void BurstRemote(Sosig sosig, int trackedID)
        {
            if (sosig == null) return;
            int count = 0;
            for (int i = 0; i < sosig.Links.Count; ++i)
            {
                SosigLink link = sosig.Links[i];
                if (link != null && !link.IsExploded)
                {
                    ExplodeLocally(link, Damage.DamageClass.Abstract);
                    ++count;
                }
            }
            if (SosigDeathPrediction.DebugLog) SosigDeathPrediction.Log("CLEAR received | sosig " + trackedID + " | burst " + count + " links");
        }

        /// <summary>
        /// Apply link integrity received from the controller. Explodes links that are at or below zero there.
        /// Replaces H3MP's loop that compared the array with itself.
        /// </summary>
        public static void ApplyReceivedIntegrity(TrackedSosigData data, Sosig sosig, float[] previous, float[] current)
        {
            if (sosig == null || current == null) return;
            for (int i = 0; i < sosig.Links.Count && i < current.Length; ++i)
            {
                SosigLink link = sosig.Links[i];
                if (link == null || link.IsExploded) continue;
                float received = current[i];
                if (previous != null && i < previous.Length && previous[i] == received) continue;

                link.m_integrity = SosigDeathPrediction.ReceivedIntegrity(data, link, received);
                if (Enabled && received <= 0f)
                {
                    if (SosigDeathPrediction.DebugLog) SosigDeathPrediction.Log("LINK SYNC exploded | sosig " + data.trackedID + " link " + i + " received integrity " + received.ToString("0.0"));
                    ExplodeLocally(link, Damage.DamageClass.Projectile);
                }
                else
                {
                    sosig.UpdateRendererOnLink(i);
                }
            }
        }

        /// <summary>Explode a link on a sosig we don't control, without sending anything (the controller already did/does it)</summary>
        public static void ExplodeLocally(SosigLink link, Damage.DamageClass damClass)
        {
            ++SosigLinkActionPatch.skipLinkExplodes;
            ++SosigPatch.sosigDiesSkip;
            ++SosigPatch.sosigSetBodyStateSkip;
            ++SosigHandDropPatch.skip;
            ++SosigSlotDetachPatch.skip;
            try
            {
                link.LinkExplodes(damClass);
            }
            catch (Exception e)
            {
                Mod.LogError("SosigBurstSync: local link explosion failed: " + e);
            }
            finally
            {
                --SosigSlotDetachPatch.skip;
                --SosigHandDropPatch.skip;
                --SosigPatch.sosigSetBodyStateSkip;
                --SosigPatch.sosigDiesSkip;
                --SosigLinkActionPatch.skipLinkExplodes;
            }
        }
    }
}