using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public static class MultiRocketPhysicsPatch
    {
        public const double MaxKeepAliveDistanceMeters = 500000.0;

        static readonly MethodInfo setLoadedMethod = AccessTools.Method(typeof(WorldLoader), "SetLoaded", new[] { typeof(bool) });
        static readonly MethodInfo updateLoadingMethod = AccessTools.Method(typeof(WorldLoader), "UpdateLoading", new[] { typeof(Location) });
        static readonly HashSet<int> activeSetLoadedIds = new HashSet<int>();
        static readonly HashSet<int> activePhysicsTransitionIds = new HashSet<int>();

        struct SavedRailsTransitionState
        {
            public int TrackedId;
            public bool HasSavedState;
            public bool WasPhysics;
            public bool TargetPhysics;
            public Rocket Rocket;
            public Location SavedLoc;
            public double PreAp;
            public double PrePe;
            public bool ThrottleZero;
        }

        static Rocket ResolveRocketForLoader(WorldLoader loader)
        {
            if (loader == null)
                return null;

            Rocket r = loader.GetComponent<Rocket>() ?? loader.GetComponentInParent<Rocket>();
            if (r != null)
                return r;

            if (loader.holder != null)
            {
                r = loader.holder.GetComponent<Rocket>() ?? loader.holder.GetComponentInParent<Rocket>();
                if (r != null)
                    return r;
            }

            if (GameManager.main != null && GameManager.main.rockets != null)
            {
                var rockets = GameManager.main.rockets;
                for (int i = 0; i < rockets.Count; i++)
                {
                    Rocket cand = rockets[i];
                    if (cand != null && cand.physics != null && cand.physics.loader == loader)
                        return cand;
                }
            }

            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null) continue;
                Rocket cand = fc.GetControlledRocket();
                if (cand != null && cand.physics != null && cand.physics.loader == loader)
                    return cand;
            }

            return null;
        }

        internal static bool TryCaptureTrueGlobalLocation(
            Rocket rocket,
            bool fromPhysics,
            out Location savedLoc,
            out double ap,
            out double pe,
            out bool throttleZero)
        {
            savedLoc = default(Location);
            ap = 0.0;
            pe = 0.0;
            throttleZero = true;

            if (rocket == null || rocket.location == null)
                return false;

            try
            {
                throttleZero = rocket.throttle == null ||
                               !rocket.throttle.throttleOn.Value ||
                               rocket.throttle.throttlePercent.Value <= 0.005f;

                Location loc = rocket.location.Value;
                SFS.WorldBase.Planet planet = loc.planet;
                if (planet == null && WorldView.main != null)
                    planet = WorldView.main.ViewLocation.planet;

                double worldTime = WorldTime.main != null ? WorldTime.main.worldTime : loc.time;
                Double2 chosenPos = loc.position;
                Double2 chosenVel = loc.velocity;

                if (fromPhysics)
                {
                    bool canReadPhysics = rocket.physics != null &&
                                          rocket.physics.PhysicsMode &&
                                          rocket.rb2d != null &&
                                          WorldView.main != null &&
                                          rocket.gameObject.activeInHierarchy;
                    if (canReadPhysics)
                    {
                        Vector2 localPos = ((I_Physics)rocket).LocalPosition;
                        Vector2 localVel = rocket.rb2d.linearVelocity;
                        Double2 physPos = WorldView.ToGlobalPosition(localPos);
                        Double2 physVel = WorldView.ToGlobalVelocity(localVel);

                        bool localVelZeroed = localVel.sqrMagnitude < 1e-6f &&
                                              (loc.velocity - WorldView.main.velocityOffset.Value).sqrMagnitude > 25.0;
                        bool physPosValid = !double.IsNaN(physPos.x) && !double.IsNaN(physPos.y) &&
                                            !double.IsInfinity(physPos.x) && !double.IsInfinity(physPos.y) &&
                                            physPos.magnitude > 1.0;
                        bool physVelValid = !double.IsNaN(physVel.x) && !double.IsNaN(physVel.y) &&
                                            !double.IsInfinity(physVel.x) && !double.IsInfinity(physVel.y);

                        if (physPosValid && physVelValid && !localVelZeroed)
                        {
                            chosenPos = physPos;
                            chosenVel = physVel;
                        }
                    }
                }
                else
                {
                    if (rocket.physics != null && rocket.physics.trajectory != null && WorldTime.main != null)
                    {
                        try
                        {
                            Location trajLoc = rocket.physics.trajectory.GetLocation(worldTime);
                            if (trajLoc.planet != null &&
                                trajLoc.position.magnitude > 1.0 &&
                                !double.IsNaN(trajLoc.velocity.x) && !double.IsNaN(trajLoc.velocity.y) &&
                                !double.IsInfinity(trajLoc.velocity.x) && !double.IsInfinity(trajLoc.velocity.y))
                            {
                                planet = trajLoc.planet;
                                chosenPos = trajLoc.position;
                                chosenVel = trajLoc.velocity;
                            }
                        }
                        catch { }
                    }
                }

                if (planet == null || chosenPos.magnitude <= 1.0)
                    return false;

                savedLoc = new Location(worldTime, planet, chosenPos, chosenVel);

                double r = chosenPos.magnitude;
                double planetRadius = Math.Max(1.0, planet.Radius);
                double gAtR = SfsReflectionHelper.GetPlanetGravityAtRadius(planet, r, planetRadius);
                SfsReflectionHelper.ComputeOrbitalElements(
                    chosenPos.x, chosenPos.y, chosenVel.x, chosenVel.y,
                    r, planetRadius, gAtR, out ap, out pe);

                try
                {
                    Orbit checkOrbit = Orbit.TryCreateOrbit(savedLoc, false, false, out bool orbitOk);
                    if (orbitOk && checkOrbit != null &&
                        !double.IsNaN(checkOrbit.periapsis) && !double.IsInfinity(checkOrbit.periapsis))
                    {
                        double orbPe = checkOrbit.periapsis - planetRadius;
                        if (!double.IsNaN(orbPe) && !double.IsInfinity(orbPe))
                            pe = orbPe;
                    }
                }
                catch { }

                return true;
            }
            catch
            {
                return false;
            }
        }

        static void ComputeLocationOrbit(Location loc, out double ap, out double pe)
        {
            ap = 0.0;
            pe = 0.0;
            if (loc.planet == null || loc.position.magnitude <= 1.0)
                return;

            double r = loc.position.magnitude;
            double planetRadius = Math.Max(1.0, loc.planet.Radius);
            double gAtR = SfsReflectionHelper.GetPlanetGravityAtRadius(loc.planet, r, planetRadius);
            SfsReflectionHelper.ComputeOrbitalElements(
                loc.position.x, loc.position.y, loc.velocity.x, loc.velocity.y,
                r, planetRadius, gAtR, out ap, out pe);
        }

        internal static void SyncRocketVelocityFromLocation(Rocket rocket, Location savedLoc)
        {
            if (rocket == null || rocket.physics == null || rocket.rb2d == null || WorldView.main == null)
                return;

            rocket.physics.SetLocationAndState(savedLoc, true);
            rocket.rb2d.linearVelocity = (savedLoc.velocity - WorldView.main.velocityOffset.Value).ToVector2;
        }

        static void VerifyAndRestoreRailsTransition(SavedRailsTransitionState state, bool isPhysicsNow)
        {
            if (!state.HasSavedState || state.Rocket == null || state.Rocket.physics == null)
                return;

            Rocket r = state.Rocket;
            string rName = !string.IsNullOrEmpty(r.rocketName) ? r.rocketName : r.name;

            if (state.SavedLoc.planet != null &&
                state.SavedLoc.planet.parentBody != null &&
                !double.IsNaN(state.SavedLoc.planet.SOI) &&
                !double.IsInfinity(state.SavedLoc.planet.SOI) &&
                state.SavedLoc.planet.SOI > state.SavedLoc.planet.Radius &&
                state.SavedLoc.position.magnitude > state.SavedLoc.planet.SOI * 1.15)
            {
                return;
            }

            if (state.WasPhysics && !isPhysicsNow)
            {
                Location postLoc = r.location != null ? r.location.Value : default(Location);
                ComputeLocationOrbit(postLoc, out double postAp, out double postPe);
                double peDiff = Math.Abs(postPe - state.PrePe);
                double velDiff = (postLoc.velocity - state.SavedLoc.velocity).magnitude;

                if (state.ThrottleZero && (peDiff > 2000.0 || velDiff > 50.0))
                {
                    Debug.LogWarning(
                        $"[SFSFlightProgram][BackgroundRails] SanityGuard: orbit drift on '{rName}' (loaded=False) | " +
                        $"pre=(Ap={state.PreAp:0}m Pe={state.PrePe:0}m Spd={state.SavedLoc.velocity.magnitude:0.0}m/s) -> " +
                        $"post=(Ap={postAp:0}m Pe={postPe:0}m Spd={postLoc.velocity.magnitude:0.0}m/s) | restoring saved Location");
                }

                r.physics.SetLocationAndState(state.SavedLoc, false);
                if (r.location != null)
                    r.location.Value = state.SavedLoc;
            }
            else if (!state.WasPhysics && isPhysicsNow)
            {
                bool realtimeActive = WorldTime.main == null || WorldTime.main.realtimePhysics.Value;
                if (!realtimeActive || r.rb2d == null || WorldView.main == null)
                    return;

                if (r.location != null &&
                    r.location.Value.planet != null &&
                    state.SavedLoc.planet != null &&
                    state.SavedLoc.planet != r.location.Value.planet)
                {
                    return;
                }

                Double2 postPos = WorldView.ToGlobalPosition(((I_Physics)r).LocalPosition);
                Double2 postVel = WorldView.ToGlobalVelocity(r.rb2d.linearVelocity);
                Location postLoc = new Location(state.SavedLoc.time, state.SavedLoc.planet, postPos, postVel);
                ComputeLocationOrbit(postLoc, out double postAp, out double postPe);
                double peDiff = Math.Abs(postPe - state.PrePe);
                double velDiff = (postVel - state.SavedLoc.velocity).magnitude;

                if (state.ThrottleZero && (peDiff > 2000.0 || velDiff > 50.0))
                {
                    Debug.LogWarning(
                        $"[SFSFlightProgram][BackgroundRails] SanityGuard: velocity drift on '{rName}' (loaded=True) | " +
                        $"pre=(Ap={state.PreAp:0}m Pe={state.PrePe:0}m Spd={state.SavedLoc.velocity.magnitude:0.0}m/s) -> " +
                        $"post=(Ap={postAp:0}m Pe={postPe:0}m Spd={postVel.magnitude:0.0}m/s) | restoring saved Location");
                }

                SyncRocketVelocityFromLocation(r, state.SavedLoc);
            }
        }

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
            static bool Prefix(WorldLoader __instance, ref bool newValue, out SavedRailsTransitionState __state)
            {
                __state = default(SavedRailsTransitionState);
                try
                {
                    if (__instance == null)
                        return true;

                    int id = __instance.GetInstanceID();
                    if (activeSetLoadedIds.Contains(id))
                        return false;

                    if (!newValue && ShouldKeepLoaderLoaded(__instance))
                    {
                        if (__instance.Loaded)
                            return false;
                        newValue = true;
                    }

                    if (__instance.Loaded != newValue)
                    {
                        activeSetLoadedIds.Add(id);
                        __state.TrackedId = id;

                        Rocket rocket = ResolveRocketForLoader(__instance);
                        bool wasPhys = rocket != null && rocket.physics != null ? rocket.physics.PhysicsMode : __instance.Loaded;
                        if (rocket != null && TryCaptureTrueGlobalLocation(rocket, wasPhys, out Location savedLoc, out double preAp, out double prePe, out bool thrZero))
                        {
                            __state.HasSavedState = true;
                            __state.WasPhysics = wasPhys;
                            __state.TargetPhysics = newValue;
                            __state.Rocket = rocket;
                            __state.SavedLoc = savedLoc;
                            __state.PreAp = preAp;
                            __state.PrePe = prePe;
                            __state.ThrottleZero = thrZero;
                        }
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_SetLoaded", "WorldLoader.SetLoaded Prefix error", ex);
                }
                return true;
            }

            static void Postfix(WorldLoader __instance, bool newValue, SavedRailsTransitionState __state)
            {
                try
                {
                    if (!__state.HasSavedState || __state.Rocket == null || __state.Rocket.physics == null)
                        return;

                    bool targetPhys = newValue && (WorldTime.main == null || WorldTime.main.realtimePhysics.Value);
                    VerifyAndRestoreRailsTransition(__state, targetPhys);
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_SetLoadedPost", "WorldLoader.SetLoaded Postfix error", ex);
                }
            }

            static Exception Finalizer(SavedRailsTransitionState __state, Exception __exception)
            {
                if (__state.TrackedId != 0)
                    activeSetLoadedIds.Remove(__state.TrackedId);
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Physics), nameof(Physics.PhysicsMode), MethodType.Setter)]
        static class Physics_PhysicsMode_Patch
        {
            static bool Prefix(Physics __instance, bool value, out SavedRailsTransitionState __state)
            {
                __state = default(SavedRailsTransitionState);
                try
                {
                    if (__instance == null || __instance.PhysicsMode == value)
                        return true;

                    if (__instance.loader != null && activeSetLoadedIds.Contains(__instance.loader.GetInstanceID()))
                        return true;

                    int physId = __instance.GetInstanceID();
                    if (activePhysicsTransitionIds.Contains(physId))
                        return true;

                    if (__instance.PhysicsObject is Rocket rocket)
                    {
                        activePhysicsTransitionIds.Add(physId);
                        __state.TrackedId = physId;

                        bool wasPhys = __instance.PhysicsMode;
                        if (TryCaptureTrueGlobalLocation(rocket, wasPhys, out Location savedLoc, out double preAp, out double prePe, out bool thrZero))
                        {
                            __state.HasSavedState = true;
                            __state.WasPhysics = wasPhys;
                            __state.TargetPhysics = value;
                            __state.Rocket = rocket;
                            __state.SavedLoc = savedLoc;
                            __state.PreAp = preAp;
                            __state.PrePe = prePe;
                            __state.ThrottleZero = thrZero;
                        }
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_PhysModePre", "Physics.PhysicsMode Prefix error", ex);
                }
                return true;
            }

            static void Postfix(Physics __instance, bool value, SavedRailsTransitionState __state)
            {
                try
                {
                    if (!__state.HasSavedState || __state.Rocket == null || __state.Rocket.physics == null)
                        return;

                    VerifyAndRestoreRailsTransition(__state, value);
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("MRPhysics_PhysModePost", "Physics.PhysicsMode Postfix error", ex);
                }
            }

            static Exception Finalizer(SavedRailsTransitionState __state, Exception __exception)
            {
                if (__state.TrackedId != 0)
                    activePhysicsTransitionIds.Remove(__state.TrackedId);
                return __exception;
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
