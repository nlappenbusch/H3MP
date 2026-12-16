using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using FistVR;
using H3MP.Tracking;
using UnityEngine;

namespace H3MP.Patches
{
    /// <summary>
    /// Client side prediction of sosig damage for players that do not control the sosig.
    ///
    /// Normally H3MP forwards damage on a sosig we don't control to its controller and waits for the result,
    /// so for the shooter the sosig keeps walking/attacking for a full round trip before it dies.
    /// With prediction the damage is still forwarded (the controller stays authoritative), but it is also run
    /// through the game's own damage code locally. If that destroys the head/torso, the sosig dies right away
    /// and H3MP's normal SosigDies message makes it die for everyone else too.
    ///
    /// Notes:
    /// - Link integrity and mustard of non controlled sosigs are kept in sync by H3MP, so the prediction also
    ///   accounts for damage dealt by other players.
    /// - Bleeding only runs on the controller, so bleed outs are never predicted.
    /// - Joint severing and hit decals are not sent from a prediction, the controller's result handles those.
    /// </summary>
    public static class SosigDeathPrediction
    {
        /// <summary>For how long after a predicted hit a received (older) link integrity may not raise ours</summary>
        public const float IntegrityHoldTime = 1.5f;

        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<bool> CfgDebug;

        private static ManualLogSource log;

        public static bool DebugLog
        {
            get { return CfgDebug != null && CfgDebug.Value; }
        }

        // > 0 while predicted damage is being processed
        private static int predicting;

        public static bool Enabled
        {
            get { return CfgEnabled == null || CfgEnabled.Value; }
        }

        public static bool Predicting
        {
            get { return predicting > 0; }
        }

        public static void Bind(ConfigFile config)
        {
            CfgEnabled = config.Bind("Sosigs", "PredictDamage", true,
                "Process hits on sosigs controlled by another player locally too, so a lethal hit kills the sosig immediately " +
                "instead of after a network round trip. The controller stays authoritative for everything else.");
            CfgDebug = config.Bind("Sosigs", "PredictDamageDebugLog", true,
                "Write one log line per hit on a sosig: what the shooter predicted and what the controller computed " +
                "(log source 'H3MP Sosigs' in LogOutput.log). For testing, turn off when not needed.");
        }

        /// <summary>Called after the damage has been forwarded to the controller</summary>
        public static void Predict(SosigLink link, Damage d, TrackedSosig trackedSosig)
        {
            if (!Enabled || link == null || d == null || trackedSosig == null || trackedSosig.data == null)
            {
                if (DebugLog && link != null && d != null) Log("SKIP " + (!Enabled ? "disabled" : "no tracking data") + " | " + Describe(link) + " | " + Describe(d));
                return;
            }

            Sosig sosig = link.S;
            // Corpses are predicted too (when burst sync is on): like in single player, hits on a dead sosig still damage its
            // links and can make them burst. The game's damage code skips everything but link integrity for dead sosigs.
            bool skipDead = sosig != null && sosig.BodyState == Sosig.SosigBodyState.Dead && !SosigBurstSync.Enabled;
            if (sosig == null || trackedSosig.data.trackedID == -1 || link.IsExploded || skipDead)
            {
                if (DebugLog)
                {
                    string why = sosig == null ? "no sosig" : trackedSosig.data.trackedID == -1 ? "no tracked ID yet" : link.IsExploded ? "link already exploded" : "already dead";
                    Log("SKIP " + why + " | sosig " + trackedSosig.data.trackedID + " ctrl " + trackedSosig.data.controller + " | " + Describe(link) + " | " + Describe(d));
                }
                return;
            }

            string before = DebugLog ? Describe(link) : null;

            if (trackedSosig.sosigData != null)
            {
                trackedSosig.sosigData.lastPredictedDamageTime = Time.time;
            }

            ++predicting;
            ++SosigLinkDamagePatch.skip;
            ++SosigPatch.sosigRequestHitDecalSkip;
            try
            {
                link.Damage(d);
                if (DebugLog)
                {
                    Log("PREDICT sosig " + trackedSosig.data.trackedID + " ctrl " + trackedSosig.data.controller + " | " + Describe(d) +
                        " | before: " + before + " | after: " + Describe(link) + Outcome(sosig, link));
                }
            }
            catch (Exception e)
            {
                Mod.LogError("Sosig damage prediction failed: " + e);
            }
            finally
            {
                --SosigPatch.sosigRequestHitDecalSkip;
                --SosigLinkDamagePatch.skip;
                --predicting;
            }
        }

        /// <summary>
        /// Integrity received from the controller can be older than our prediction (the controller has not processed
        /// our latest hit yet). Shortly after a predicted hit, keep the lower of the two values.
        /// </summary>
        public static float ReceivedIntegrity(TrackedSosigData data, SosigLink link, float received)
        {
            if (Enabled && data != null && link != null && Time.time - data.lastPredictedDamageTime < IntegrityHoldTime)
            {
                if (DebugLog && link.m_integrity < received)
                {
                    Log("KEEP predicted integrity " + link.m_integrity.ToString("0.0") + " instead of received " + received.ToString("0.0") + " | " + Describe(link));
                }
                return Mathf.Min(received, link.m_integrity);
            }
            return received;
        }

        /// <summary>Controller side: state before applying damage forwarded by another player (null when debug log is off)</summary>
        public static string BeforeControllerDamage(SosigLink link)
        {
            return DebugLog && link != null ? Describe(link) : null;
        }

        /// <summary>Controller side: log what forwarded damage did</summary>
        public static void AfterControllerDamage(string before, int trackedID, SosigLink link, Damage d)
        {
            if (before == null || link == null) return;
            Log("CONTROLLER sosig " + trackedID + " | " + Describe(d) + " | before: " + before + " | after: " + Describe(link) + Outcome(link.S, link));
        }

        private static string Outcome(Sosig sosig, SosigLink link)
        {
            string s = "";
            if (link != null && link.IsExploded) s += " => LINK EXPLODED";
            if (sosig != null && sosig.BodyState == Sosig.SosigBodyState.Dead) s += " => DEAD";
            return s;
        }

        private static string Describe(SosigLink link)
        {
            if (link == null) return "link gone";
            Sosig s = link.S;
            int index = s != null ? s.Links.IndexOf(link) : -1;
            return "link " + index + "/" + link.BodyPart + " integrity " + link.m_integrity.ToString("0.0") + (link.IsExploded ? " exploded" : "") +
                (s == null ? "" : " mustard " + s.Mustard.ToString("0") + " state " + s.BodyState + (s.m_isUnconscious ? " unconscious" : ""));
        }

        private static string Describe(Damage d)
        {
            if (d == null) return "no damage";
            return d.Class + " kinetic " + d.Dam_TotalKinetic.ToString("0") + " (pierce " + d.Dam_Piercing.ToString("0") + ", blunt " + d.Dam_Blunt.ToString("0") +
                ", cut " + d.Dam_Cutting.ToString("0") + ") thermal " + d.Dam_Thermal.ToString("0") + " iff " + d.Source_IFF;
        }

        internal static void Log(string message)
        {
            try
            {
                if (log == null) log = BepInEx.Logging.Logger.CreateLogSource("H3MP Sosigs");
                log.LogInfo(message);
            }
            catch
            {
                // Logging must never break damage processing
            }
        }
    }
}
