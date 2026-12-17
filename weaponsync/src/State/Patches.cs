using System;
using FistVR;
using HarmonyLib;

namespace H3MPWeaponSync.State
{
    /// <summary>
    /// While another player holds or locks the slide / bolt / charging handle of a weapon, the remote copy
    /// must not run its own spring physics (it would snap forward and fire slide events). These prefixes
    /// place the part where the controller has it instead. When nothing is overridden the game runs normally,
    /// so shots still cycle the action and eject casings like before.
    /// </summary>
    internal static class Patches
    {
        internal static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(HandgunSlide), "UpdateSlide"), prefix: new HarmonyMethod(typeof(Patches), nameof(SlidePrefix)));
            harmony.Patch(AccessTools.Method(typeof(ClosedBolt), "UpdateBolt"), prefix: new HarmonyMethod(typeof(Patches), nameof(BoltPrefix)));
            harmony.Patch(AccessTools.Method(typeof(ClosedBoltHandle), "UpdateHandle"), prefix: new HarmonyMethod(typeof(Patches), nameof(HandlePrefix)));
        }

        private static bool SlidePrefix(HandgunSlide __instance)
        {
            try
            {
                RemoteState rs;
                if (!StateSync.CfgHandgun.Value || !Sync.TryGetRemote(__instance.Handgun, out rs) || !rs.SlideOverride) return true;
                HandgunHandler.PlaceSlide(__instance, rs);
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static bool BoltPrefix(ClosedBolt __instance)
        {
            try
            {
                RemoteState rs;
                if (!StateSync.CfgClosedBolt.Value || !Sync.TryGetRemote(__instance.Weapon, out rs) || !rs.BoltOverride) return true;
                ClosedBoltHandler.PlaceBolt(__instance, rs);
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static bool HandlePrefix(ClosedBoltHandle __instance)
        {
            try
            {
                RemoteState rs;
                if (!StateSync.CfgClosedBolt.Value || !Sync.TryGetRemote(__instance.Weapon, out rs) || !rs.HandleOverride) return true;
                ClosedBoltHandler.PlaceHandle(__instance, rs);
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
