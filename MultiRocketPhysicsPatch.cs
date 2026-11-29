using System;
using System.Reflection;
using HarmonyLib;
using SFS.World;

namespace SFSFlightProgram
{
    public static class MultiRocketPhysicsPatch
    {
        public const double MaxKeepAliveDistanceMeters = 500000.0;

        static readonly MethodInfo setLoadedMethod = AccessTools.Method(typeof(WorldLoader), "SetLoaded", new[] { typeof(bool) });
        static readonly MethodInfo updateLoadingMethod = AccessTools.Method(typeof(WorldLoader), "UpdateLoading", new[] { typeof(Location) });

        internal static bool ShouldKeepLoaderLoaded(WorldLoader loader)
        {
            if (loader == null)
                return false;

            if (!FlightComputerManager.TryGetKeepAliveRocketForLoader(loader, out Rocket rocket))
                return false;

            if (rocket == null || WorldView.main == null)
                return false;

            Location viewLoc = WorldView.main.ViewLocation;
            if (rocket.location == null ||
                object.ReferenceEquals(rocket.location.planet, null) ||
                object.ReferenceEquals(rocket.location.position, null))
            {
                return false;
            }

            var rocketPlanet = rocket.location.planet.Value;
            if (rocketPlanet == null || viewLoc.planet == null || rocketPlanet != viewLoc.planet)
                return false;

            Double2 diff = rocket.location.position.Value - viewLoc.position;
            return diff.Mag_LessThan(MaxKeepAliveDistanceMeters);
        }

        internal static void RefreshLoaderVanillaState(Rocket rocket)
        {
            try
            {
                if (rocket == null || rocket.physics == null || rocket.physics.loader == null || WorldView.main == null)
                    return;
                updateLoadingMethod?.Invoke(rocket.physics.loader, new object[] { WorldView.main.ViewLocation });
            }
            catch { }
        }

        internal static void EnsureLoaderLoaded(Rocket rocket)
        {
            try
            {
                if (rocket == null || rocket.physics == null || rocket.physics.loader == null)
                    return;
                if (!rocket.physics.loader.Loaded && ShouldKeepLoaderLoaded(rocket.physics.loader))
                    setLoadedMethod?.Invoke(rocket.physics.loader, new object[] { true });
            }
            catch { }
        }

        [HarmonyPatch(typeof(WorldLoader), "SetLoaded", new[] { typeof(bool) })]
        static class WorldLoader_SetLoaded_Patch
        {
            static bool Prefix(WorldLoader __instance, ref bool newValue)
            {
                try
                {
                    if (!newValue && ShouldKeepLoaderLoaded(__instance))
                    {
                        if (__instance.Loaded)
                            return false;
                        newValue = true;
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_SetLoaded", "WorldLoader.SetLoaded Prefix error", ex);
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(WorldLoader), "UpdateLoading", new[] { typeof(Location) })]
        static class WorldLoader_UpdateLoading_Patch
        {
            static void Postfix(WorldLoader __instance)
            {
                try
                {
                    if (__instance != null && !__instance.Loaded && ShouldKeepLoaderLoaded(__instance))
                    {
                        setLoadedMethod?.Invoke(__instance, new object[] { true });
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_UpdateLoading", "WorldLoader.UpdateLoading Postfix error", ex);
                }
            }
        }
    }
}
