using System;
using System.Collections.Generic;
using HarmonyLib;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.World;

namespace SFSFlightProgram
{
    public static class SeparationEventPatch
    {
        [ThreadStatic]
        static int fairingSplitDepth;

        internal static bool IsFairingSplitActive => fairingSplitDepth > 0;

        public struct SplitState
        {
            public Rocket SourceRocket;
            public Part TriggerPart;
            public bool IsFairing;
            public bool EnteredFairingDepth;
            public int BeforePartCount;
            public int BeforeRocketCount;
        }

        static int GetCurrentRocketCount()
        {
            return (GameManager.main != null && GameManager.main.rockets != null)
                ? GameManager.main.rockets.Count
                : 0;
        }

        static int GetPartCount(Rocket rocket)
        {
            return (rocket != null && rocket.partHolder != null && rocket.partHolder.parts != null)
                ? rocket.partHolder.parts.Count
                : 0;
        }

        [HarmonyPatch(typeof(SplitModule), "Split")]
        static class SplitModule_Split_Patch
        {
            static void Prefix(SplitModule __instance, out SplitState __state)
            {
                __state = default(SplitState);
                try
                {
                    if (__instance == null) return;
                    __state.TriggerPart = __instance.GetComponentInParent<Part>();
                    __state.SourceRocket = __instance.GetComponentInParent<Rocket>() ??
                                           FlightComputer.ResolveRocketForPartStatic(__state.TriggerPart);
                    __state.BeforePartCount = GetPartCount(__state.SourceRocket);
                    __state.BeforeRocketCount = GetCurrentRocketCount();
                    __state.IsFairing = __instance.fairing;
                    if (__state.IsFairing)
                    {
                        fairingSplitDepth++;
                        __state.EnteredFairingDepth = true;
                    }
                }
                catch { }
            }

            static Exception Finalizer(Exception __exception, SplitState __state)
            {
                try
                {
                    if (__state.EnteredFairingDepth && fairingSplitDepth > 0)
                        fairingSplitDepth--;

                    if (__exception == null && (__state.SourceRocket != null || __state.TriggerPart != null))
                    {
                        int afterRocketCount = GetCurrentRocketCount();
                        int afterPartCount = GetPartCount(__state.SourceRocket);
                        bool rocketSplit = afterRocketCount > __state.BeforeRocketCount;
                        bool partDropped = __state.BeforePartCount > 0 && afterPartCount > 0 && afterPartCount < __state.BeforePartCount;

                        if (__state.IsFairing)
                        {
                            FlightComputerManager.NotifyPureFairingSplit(__state.SourceRocket);
                        }
                        else if (rocketSplit || partDropped || __state.TriggerPart != null)
                        {
                            FlightComputerManager.NotifySeparationEvent(__state.SourceRocket, __state.TriggerPart, false, rocketSplit, "SplitModule");
                        }
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_Split", "SplitModule.Split Finalizer error", ex);
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(DetachModule), "Detach")]
        static class DetachModule_Detach_Patch
        {
            static void Prefix(DetachModule __instance, out SplitState __state)
            {
                __state = default(SplitState);
                try
                {
                    if (__instance == null) return;
                    __state.TriggerPart = __instance.GetComponentInParent<Part>();
                    __state.SourceRocket = __instance.GetComponentInParent<Rocket>() ??
                                           FlightComputer.ResolveRocketForPartStatic(__state.TriggerPart);
                    __state.BeforePartCount = GetPartCount(__state.SourceRocket);
                    __state.BeforeRocketCount = GetCurrentRocketCount();
                }
                catch { }
            }

            static void Postfix(DetachModule __instance, SplitState __state)
            {
                try
                {
                    Part part = __state.TriggerPart ?? (__instance != null ? __instance.GetComponentInParent<Part>() : null);
                    Rocket src = __state.SourceRocket ?? (__instance != null ? (__instance.GetComponentInParent<Rocket>() ?? FlightComputer.ResolveRocketForPartStatic(part)) : null);
                    int afterRocketCount = GetCurrentRocketCount();
                    int afterPartCount = GetPartCount(src);
                    bool rocketSplit = afterRocketCount > __state.BeforeRocketCount;
                    bool partDropped = __state.BeforePartCount > 0 && afterPartCount > 0 && afterPartCount < __state.BeforePartCount;

                    if (rocketSplit || partDropped || __state.BeforePartCount == 0)
                        FlightComputerManager.NotifySeparationEvent(src, part, false, rocketSplit, "DetachModule");
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_Detach", "DetachModule.Detach Postfix error", ex);
                }
            }
        }

        public struct DockOccupiedState
        {
            public bool WasOccupied;
            public Rocket SourceRocket;
            public Part TriggerPart;
        }

        [HarmonyPatch(typeof(DockingPortModule), "UpdateOccupied")]
        static class DockingPortModule_UpdateOccupied_Patch
        {
            static void Prefix(DockingPortModule __instance, out DockOccupiedState __state)
            {
                __state = default(DockOccupiedState);
                try
                {
                    if (__instance == null) return;
                    __state.WasOccupied = !object.ReferenceEquals(__instance.isOccupied, null) && __instance.isOccupied.Value;
                    __state.TriggerPart = __instance.GetComponentInParent<Part>();
                    __state.SourceRocket = __instance.GetComponentInParent<Rocket>() ??
                                           FlightComputer.ResolveRocketForPartStatic(__state.TriggerPart);
                }
                catch { }
            }

            static void Postfix(DockingPortModule __instance, DockOccupiedState __state)
            {
                try
                {
                    if (!__state.WasOccupied || __instance == null) return;
                    if (!object.ReferenceEquals(__instance.isOccupied, null) && !__instance.isOccupied.Value)
                    {
                        Part part = __state.TriggerPart ?? __instance.GetComponentInParent<Part>();
                        Rocket src = __state.SourceRocket ?? __instance.GetComponentInParent<Rocket>() ?? FlightComputer.ResolveRocketForPartStatic(part);
                        FlightComputerManager.NotifySeparationEvent(src, part, false, true, "DockingPort");
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_Dock", "DockingPortModule.UpdateOccupied Postfix error", ex);
                }
            }
        }

        [HarmonyPatch(typeof(RocketManager), "CreateRocket_Child")]
        static class RocketManager_CreateRocketChild_Patch
        {
            static void Postfix(Rocket parentRocket, Rocket __result)
            {
                try
                {
                    if (FlightComputerManager.ActiveComputers.Count == 0) return;

                    bool isFairing = IsFairingSplitActive && !RocketContainsControllableProbe(__result);
                    if (isFairing)
                    {
                        FlightComputerManager.NotifyPureFairingSplit(parentRocket);
                        return;
                    }

                    if (parentRocket != null)
                        FlightComputerManager.NotifySeparationEvent(parentRocket, null, false, true, "CreateRocket_Child");
                    if (__result != null && __result != parentRocket)
                        FlightComputerManager.NotifySeparationEvent(__result, null, false, true, "CreateRocket_Child");
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_CreateChild", "RocketManager.CreateRocket_Child Postfix error", ex);
                }
            }
        }

        [HarmonyPatch(typeof(JointGroup), "RecreateRockets")]
        static class JointGroup_RecreateRockets_Patch
        {
            static void Postfix(Rocket rocket, List<Rocket> childRockets)
            {
                try
                {
                    if (FlightComputerManager.ActiveComputers.Count == 0) return;
                    if (childRockets == null || childRockets.Count == 0) return;

                    bool anyNonFairingChild = false;
                    for (int i = 0; i < childRockets.Count; i++)
                    {
                        Rocket child = childRockets[i];
                        if (child == null || child == rocket) continue;
                        bool childIsFairing = IsFairingSplitActive && !RocketContainsControllableProbe(child);
                        if (!childIsFairing)
                        {
                            anyNonFairingChild = true;
                            FlightComputerManager.NotifySeparationEvent(child, null, false, true, "RecreateRockets");
                        }
                    }

                    if (anyNonFairingChild)
                    {
                        if (rocket != null)
                            FlightComputerManager.NotifySeparationEvent(rocket, null, false, true, "RecreateRockets");
                    }
                    else if (IsFairingSplitActive && rocket != null)
                    {
                        FlightComputerManager.NotifyPureFairingSplit(rocket);
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_RecreateRockets", "JointGroup.RecreateRockets Postfix error", ex);
                }
            }
        }

        [HarmonyPatch(typeof(RocketManager), "SpawnRockets")]
        static class RocketManager_SpawnRockets_Patch
        {
            static void Postfix(Rocket[] __result)
            {
                try
                {
                    if (FlightComputerManager.ActiveComputers.Count == 0) return;
                    if (__result == null || __result.Length <= 1) return;

                    for (int i = 0; i < __result.Length; i++)
                    {
                        if (__result[i] != null)
                            FlightComputerManager.NotifySeparationEvent(__result[i], null, false, true, "SpawnRockets");
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SepPatch_SpawnRockets", "RocketManager.SpawnRockets Postfix error", ex);
                }
            }
        }

        static bool RocketContainsControllableProbe(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return false;
            var parts = rocket.partHolder.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                if (ProbeLinkManager.IsControllableProbePart(parts[i]))
                    return true;
            }
            return false;
        }
    }
}
