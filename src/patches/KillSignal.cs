using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using FistVR;
using HarmonyLib;
using UnityEngine;

namespace H3MP.Patches
{
    /// <summary>
    /// Clear feedback when a sosig you hit dies. In Rotwieners most zombies die by bleeding out on the
    /// controller a moment after falling over, and a knocked down zombie looks exactly like a dead one,
    /// so players keep shooting corpses. This plays a short two tone beep (and optionally a small mustard
    /// burst at the head) once when a sosig dies that the local player hit within the last few seconds,
    /// no matter whether the death was predicted locally or received from the controller.
    /// "Hit by the local player" = damage that reached SosigLink.Damage locally, not damage forwarded by
    /// another player (H3MP only lets the controller of a firearm apply its projectile damage).
    /// Separate plugin with its own config, so it can never prevent H3MP from loading.
    /// </summary>
    [BepInPlugin(Guid, "H3MP kill signal", "1.0.0")]
    [BepInDependency(Mod.pluginGuid, BepInDependency.DependencyFlags.HardDependency)]
    public class KillSignalPlugin : BaseUnityPlugin
    {
        public const string Guid = "VIP.TommySoucy.H3MP.KillSignal";

        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<float> CfgVolume;
        internal static ConfigEntry<bool> CfgEffect;
        internal static ConfigEntry<float> CfgWindow;

        internal static KillSignalPlugin instance;

        private static readonly Dictionary<Sosig, float> lastHitByMe = new Dictionary<Sosig, float>();
        private static readonly HashSet<Sosig> signaled = new HashSet<Sosig>();
        private static float nextCleanup;

        private AudioSource source;
        private AudioClip clip;

        private void Awake()
        {
            instance = this;
            CfgEnabled = Config.Bind("KillSignal", "Enabled", true, "Play a short signal when a sosig you hit dies.");
            CfgVolume = Config.Bind("KillSignal", "Volume", 0.6f, "Volume of the signal (0 to 1).");
            CfgEffect = Config.Bind("KillSignal", "Effect", true, "Also show a small mustard burst at the sosig's head.");
            CfgWindow = Config.Bind("KillSignal", "WindowSeconds", 10f, "A death counts as yours if you hit the sosig within this many seconds before it died.");

            if (!CfgEnabled.Value)
            {
                Logger.LogInfo("Kill signal disabled in config");
                return;
            }

            try
            {
                clip = MakeClip();
                source = gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f; // 2D: always audible, independent of where the sosig is
                source.priority = 0;

                Harmony harmony = new Harmony(Guid);
                harmony.CreateClassProcessor(typeof(KillSignalHitPatch)).Patch();
                harmony.CreateClassProcessor(typeof(KillSignalDiesPatch)).Patch();
                Logger.LogInfo("Kill signal initialized");
            }
            catch (Exception e)
            {
                Logger.LogError("Kill signal failed to initialize: " + e);
            }
        }

        /// <summary>Two short rising beeps</summary>
        private static AudioClip MakeClip()
        {
            const int rate = 44100;
            float[] tones = { 1175f, 1568f };
            float[] lengths = { 0.06f, 0.09f };
            const float gap = 0.025f;
            int total = (int)(rate * (lengths[0] + gap + lengths[1]));
            float[] data = new float[total];
            int pos = 0;
            for (int t = 0; t < tones.Length; ++t)
            {
                int n = (int)(rate * lengths[t]);
                for (int i = 0; i < n && pos + i < total; ++i)
                {
                    float env = Mathf.Min(1f, i / (rate * 0.004f)) * Mathf.Min(1f, (n - i) / (rate * 0.012f));
                    data[pos + i] = Mathf.Sin(2f * Mathf.PI * tones[t] * i / rate) * 0.5f * env;
                }
                pos += n + (int)(rate * gap);
            }
            AudioClip c = AudioClip.Create("H3MPKillSignal", total, 1, rate, false);
            c.SetData(data, 0);
            return c;
        }

        internal static void RegisterHit(Sosig sosig)
        {
            if (sosig == null) return;
            lastHitByMe[sosig] = Time.time;

            if (Time.time > nextCleanup)
            {
                nextCleanup = Time.time + 30f;
                List<Sosig> old = new List<Sosig>();
                foreach (KeyValuePair<Sosig, float> kv in lastHitByMe)
                {
                    if (kv.Key == null || Time.time - kv.Value > 60f) old.Add(kv.Key);
                }
                for (int i = 0; i < old.Count; ++i) lastHitByMe.Remove(old[i]);
                signaled.RemoveWhere(s => s == null);
            }
        }

        internal static void OnDied(Sosig sosig)
        {
            float t;
            if (sosig == null || instance == null || !lastHitByMe.TryGetValue(sosig, out t)) return;
            if (Time.time - t > CfgWindow.Value || !signaled.Add(sosig)) return;
            lastHitByMe.Remove(sosig);
            instance.Signal(sosig);
        }

        private void Signal(Sosig sosig)
        {
            try
            {
                if (source != null && clip != null)
                {
                    source.PlayOneShot(clip, Mathf.Clamp01(CfgVolume.Value));
                }

                if (CfgEffect.Value && sosig.DamageFX_SmallMustardBurst != null)
                {
                    Transform at = sosig.Links.Count > 0 && sosig.Links[0] != null ? sosig.Links[0].transform : sosig.transform;
                    ++Mod.skipAllInstantiates;
                    try
                    {
                        GameObject fx = Instantiate(sosig.DamageFX_SmallMustardBurst, at.position, Quaternion.LookRotation(Vector3.up));
                        Destroy(fx, 5f);
                    }
                    finally
                    {
                        --Mod.skipAllInstantiates;
                    }
                }

                if (SosigDeathPrediction.DebugLog)
                {
                    SosigDeathPrediction.Log("KILL signal for " + sosig.name);
                }
            }
            catch (Exception e)
            {
                Logger.LogWarning("Kill signal failed: " + e.Message);
            }
        }
    }

    /// <summary>Remember sosigs hit by the local player (runs before H3MP's own damage prefix)</summary>
    [HarmonyPatch(typeof(SosigLink), "Damage")]
    internal static class KillSignalHitPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(SosigLink __instance)
        {
            // skip > 0: damage forwarded by another player, or our own predicted copy of a hit already counted
            if (SosigLinkDamagePatch.skip > 0 || __instance == null) return;
            Sosig s = __instance.S;
            if (s != null && s.BodyState != Sosig.SosigBodyState.Dead)
            {
                KillSignalPlugin.RegisterHit(s);
            }
        }
    }

    /// <summary>Every death path (local, predicted, received from the controller) ends in Sosig.SosigDies</summary>
    [HarmonyPatch(typeof(Sosig), "SosigDies")]
    internal static class KillSignalDiesPatch
    {
        private static void Postfix(Sosig __instance)
        {
            try
            {
                KillSignalPlugin.OnDied(__instance);
            }
            catch
            {
                // Never break a death
            }
        }
    }
}
