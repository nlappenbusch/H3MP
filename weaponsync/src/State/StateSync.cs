using System;
using BepInEx.Configuration;
using BepInEx.Logging;
using H3MP;
using HarmonyLib;
using UnityEngine;

namespace H3MPWeaponSync.State
{
    /// <summary>
    /// Weapon operating-state sync (needs H3MP): mirrors the "operating state" of firearms (moving parts such as
    /// revolver cylinders, hammers, slides, bolts, charging handles, safeties, levers ...) from the player who
    /// controls a weapon to everyone else.
    ///
    /// Two layers:
    ///  1. Moving-parts mirror (all firearms): every moving child transform referenced by the weapon's
    ///     scripts is sampled on the controller and its local pose is applied on the other clients.
    ///  2. Semantic handlers (Revolver, Handgun, ClosedBoltWeapon): sync the game-logic state behind
    ///     those parts (cylinder locked/unlocked, hammer, safety, slide lock, bolt lock, held slide/bolt
    ///     position) so the weapon behaves correctly when someone else picks it up afterwards.
    ///
    /// Only touched from WeaponSyncPlugin when H3MP is loaded, so the plugin still works without H3MP.
    /// </summary>
    internal static class StateSync
    {
        public const string PacketId = "H3VR_WS";
        public const byte Protocol = 1;

        internal static ManualLogSource Log;

        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<bool> CfgMirror;
        internal static ConfigEntry<bool> CfgRevolver;
        internal static ConfigEntry<bool> CfgHandgun;
        internal static ConfigEntry<bool> CfgClosedBolt;
        internal static ConfigEntry<float> CfgSendHz;
        internal static ConfigEntry<float> CfgKeepalive;
        internal static ConfigEntry<float> CfgSmoothing;
        internal static ConfigEntry<bool> CfgSounds;
        internal static ConfigEntry<bool> CfgDebug;

        internal static void Init(ConfigFile config, ManualLogSource log, GameObject host, string harmonyId)
        {
            Log = log;

            CfgEnabled = config.Bind("StateSync", "Enabled", true, "Sync the operating state of weapons (cylinder, hammer, safety, slide, bolt, levers ...) between players. Needs H3MP.");
            CfgMirror = config.Bind("StateSync", "MirrorMovingParts", true, "Mirror the moving parts (hammer, trigger, cylinder, levers, covers, bolts ...) of ALL firearms visually.");
            CfgRevolver = config.Bind("StateSync", "Revolver", true, "Sync revolver cylinder open/closed, swing-out angle and hammer.");
            CfgHandgun = config.Bind("StateSync", "Handgun", true, "Sync pistol safety, slide lock, slide stop and a slide held by hand.");
            CfgClosedBolt = config.Bind("StateSync", "ClosedBolt", true, "Sync rifle bolt lock, bolt/charging handle held by hand and charging handle rotation.");
            CfgSendHz = config.Bind("StateSync", "SendRateHz", 20f, "How often (per second) changes of your weapons are sent. 5-60.");
            CfgKeepalive = config.Bind("StateSync", "KeepaliveSeconds", 5f, "Full state of weapons you have touched is re-sent this often (for late joiners).");
            CfgSmoothing = config.Bind("StateSync", "Smoothing", 25f, "How fast remote parts move towards the received pose. 0 = snap.");
            CfgSounds = config.Bind("StateSync", "Sounds", true, "Play click sounds (cylinder open/close, hammer cock, safety) for other players' weapons.");
            CfgDebug = config.Bind("StateSync", "DebugLog", false, "Verbose log of sent/received weapon states.");

            Mod.GenericCustomPacketReceived += Net.OnGenericPacket;

            try
            {
                Patches.Apply(new Harmony(harmonyId));
            }
            catch (Exception e)
            {
                Log.LogError("State sync patching failed, freeze of remote slides/bolts disabled: " + e);
            }

            host.AddComponent<StateSyncBehaviour>();
            Log.LogInfo("Weapon state sync active (packet " + PacketId + ", protocol " + Protocol + ")");
        }

        internal static bool Connected
        {
            get { return Mod.managerObject != null; }
        }

        internal static void Debug(string s)
        {
            if (CfgDebug != null && CfgDebug.Value) Log.LogInfo("[state] " + s);
        }
    }

    internal class StateSyncBehaviour : MonoBehaviour
    {
        private float sendTimer;
        private bool wasConnected;

        private void Update()
        {
            if (!StateSync.CfgEnabled.Value) return;

            bool connected = StateSync.Connected;
            if (!connected)
            {
                if (wasConnected)
                {
                    Sync.Reset();
                    wasConnected = false;
                }
                return;
            }
            wasConnected = true;

            float hz = Mathf.Clamp(StateSync.CfgSendHz.Value, 5f, 60f);
            sendTimer += Time.unscaledDeltaTime;
            if (sendTimer < 1f / hz) return;
            sendTimer = 0f;

            try
            {
                Sync.SendTick();
            }
            catch (Exception e)
            {
                StateSync.Log.LogError("SendTick failed: " + e);
            }
        }

        private void LateUpdate()
        {
            if (!StateSync.CfgEnabled.Value || !StateSync.Connected) return;
            try
            {
                Sync.ApplyTick(Time.deltaTime);
            }
            catch (Exception e)
            {
                StateSync.Log.LogError("ApplyTick failed: " + e);
            }
        }

        private void OnDestroy()
        {
            Mod.GenericCustomPacketReceived -= Net.OnGenericPacket;
        }
    }
}
