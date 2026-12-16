using System;
using System.Reflection;
using HarmonyLib;
using SFS.UI;
using SFS.World;
using SFS.World.Maps;
using UnityEngine;

namespace SFSFlightProgram
{
    public static class DualFlightTimewarpPatch
    {
        static float nextCapLogUnscaledTime = -999f;
        static readonly MethodInfo maxPhysicsIndexGetter = AccessTools.PropertyGetter(typeof(WorldTime), "MaxPhysicsIndex");
        static readonly MethodInfo maxIndexGetter = AccessTools.PropertyGetter(typeof(WorldTime), "MaxIndex");

        internal static int GetMaxPhysicsIndex()
        {
            try
            {
                if (maxPhysicsIndexGetter != null)
                    return (int)maxPhysicsIndexGetter.Invoke(null, null);
            }
            catch { }
            return 2;
        }

        internal static int GetMaxIndex()
        {
            try
            {
                if (maxIndexGetter != null)
                    return (int)maxIndexGetter.Invoke(null, null);
            }
            catch { }
            return 8;
        }

        internal static void SyncPhysicsWarpIndex(WorldTime wt, double speed)
        {
            if (wt == null) return;
            try
            {
                int targetIdx = speed >= 2.5 ? 2 : (speed >= 1.5 ? 1 : 0);
                int maxPhys = GetMaxPhysicsIndex();
                if (maxPhys >= 0 && targetIdx > maxPhys)
                    targetIdx = maxPhys;
                wt.timewarpIndex = Math.Max(0, targetIdx);
            }
            catch { }
        }

        internal static void SyncRailsWarpIndex(WorldTime wt, double speed)
        {
            if (wt == null) return;
            try
            {
                if (speed < 5.0)
                {
                    SyncPhysicsWarpIndex(wt, speed);
                    return;
                }

                int maxPhys = Math.Max(2, GetMaxPhysicsIndex());
                int railsOffset = speed >= 500.0 ? 4
                    : (speed >= 100.0 ? 3
                    : (speed >= 25.0 ? 2 : 1));
                int maxIdx = Math.Max(maxPhys + 1, GetMaxIndex());
                int targetIdx = Math.Min(maxIdx, maxPhys + railsOffset);
                wt.timewarpIndex = Math.Max(maxPhys + 1, targetIdx);
            }
            catch { }
        }

        [HarmonyPatch(typeof(WorldTime), nameof(WorldTime.SetState), new[] { typeof(double), typeof(bool), typeof(bool) })]
        static class WorldTime_SetState_Patch
        {
            static void Prefix(WorldTime __instance, ref double timewarpSpeed, ref bool realtimePhysics)
            {
                try
                {
                    if (!FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                        return;

                    if (!realtimePhysics || timewarpSpeed > 3.0)
                    {
                        timewarpSpeed = (!realtimePhysics || timewarpSpeed >= 5.0)
                            ? 3.0
                            : Math.Max(1.0, Math.Min(3.0, timewarpSpeed));
                        realtimePhysics = true;
                        SyncPhysicsWarpIndex(__instance, timewarpSpeed);
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("DFWarp_SetState", "WorldTime.SetState Prefix error", ex);
                }
            }
        }

        [HarmonyPatch(typeof(WorldTime), nameof(WorldTime.AccelerateTime))]
        static class WorldTime_AccelerateTime_Patch
        {
            static bool Prefix(WorldTime __instance)
            {
                try
                {
                    if (!FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                        return true;

                    WorldTime wt = WorldTime.main ?? __instance;
                    if (wt == null)
                        return true;

                    if (Map.manager != null && Map.manager.timewarpTo != null && Map.manager.timewarpTo.warp != null)
                        return true;

                    if (!wt.realtimePhysics.Value)
                    {
                        SyncPhysicsWarpIndex(wt, 3.0);
                        wt.SetState(3.0, true, false);
                        return false;
                    }

                    if (wt.timewarpSpeed < 1.5)
                    {
                        SyncPhysicsWarpIndex(wt, 2.0);
                        wt.SetState(2.0, true, true);
                        return false;
                    }

                    if (wt.timewarpSpeed < 2.5)
                    {
                        SyncPhysicsWarpIndex(wt, 3.0);
                        wt.SetState(3.0, true, true);
                        return false;
                    }

                    SyncPhysicsWarpIndex(wt, 3.0);
                    if (Time.unscaledTime >= nextCapLogUnscaledTime)
                    {
                        nextCapLogUnscaledTime = Time.unscaledTime + 3.0f;
                        try
                        {
                            MsgDrawer.main?.Log(Localization.T(
                                "Dual-Flight aktif: Timewarp dibatasi ke Physics 3x",
                                "Dual-Flight active: Timewarp capped at 3x Physics"));
                        }
                        catch { }
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("DFWarp_Accel", "WorldTime.AccelerateTime Prefix error", ex);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(WorldTime), nameof(WorldTime.DecelerateTime))]
        static class WorldTime_DecelerateTime_Patch
        {
            static bool Prefix(WorldTime __instance)
            {
                try
                {
                    WorldTime wt = WorldTime.main ?? __instance;
                    if (wt == null)
                        return true;

                    bool clampDualFlight = FlightComputerManager.ShouldClampTimewarpToPhysics3x();
                    bool inPhysicsWarp = wt.realtimePhysics.Value && wt.timewarpSpeed > 1.05;
                    if (!clampDualFlight && !inPhysicsWarp)
                        return true;

                    if (Map.manager != null && Map.manager.timewarpTo != null && Map.manager.timewarpTo.warp != null)
                        return true;

                    if (!wt.realtimePhysics.Value)
                    {
                        SyncPhysicsWarpIndex(wt, 3.0);
                        wt.SetState(3.0, true, true);
                        return false;
                    }

                    if (wt.timewarpSpeed >= 2.5)
                    {
                        SyncPhysicsWarpIndex(wt, 2.0);
                        wt.SetState(2.0, true, true);
                        return false;
                    }

                    if (wt.timewarpSpeed >= 1.5)
                    {
                        SyncPhysicsWarpIndex(wt, 1.0);
                        wt.SetState(1.0, true, true);
                        return false;
                    }

                    wt.timewarpIndex = 0;
                    return true;
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("DFWarp_Decel", "WorldTime.DecelerateTime Prefix error", ex);
                    return true;
                }
            }
        }
    }
}
