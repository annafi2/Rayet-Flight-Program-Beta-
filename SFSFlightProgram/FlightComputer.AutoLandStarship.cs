using System;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        bool landDeorbitAlignActive = false;
        bool landAutoOrbitalWarpActive = false;
        bool landAutoPhysWarpActive = false;
        double landStarshipAlignStartRad = 1.55;
        double landStarshipIgniteArcRad = 1.15;
        double landStarshipProbeTravelArcRad = 0.85;
        double landStarshipMinSafeArc = 0.35;
        bool landStarshipProbeValid = false;
        float landLastStarshipProbeTime = -999f;
        double landLastFlipTriggerAlt = 1050.0;
        float landFlipElapsed = 0f;
        float landStarshipPitchSlewVel = 0f;
        float landLastBellyGlideLogTime = -999f;
        double smoothedAutoLandBellyTrimDeg = 0.0;
#pragma warning disable 0414
        bool landFlipGimbalAssistLatched = false;
#pragma warning restore 0414
        bool starshipFinalBurnCommitted = false;
        double landStarshipOptDeorbitPe = -5000.0;
        double landStarshipPredFlipSpeed = 0.0;
        bool landStarshipDeorbitPlanLogged = false;
        double landLastPredVxAtFlip = 0.0;
        double landLastPredVyAtFlip = 0.0;

        static float SmoothStep01(float edge0, float edge1, float x)
        {
            float denom = edge1 - edge0;
            if (Mathf.Abs(denom) < 1e-5f)
                return x >= edge1 ? 1f : 0f;
            float t = Mathf.Clamp01((x - edge0) / denom);
            return t * t * (3f - 2f * t);
        }

        double GetStarshipBellyDragFactor(bool applyOnlineCalibration)
        {
            double baseBelly = 1.5 * Math.Max(0.25, cachedBellyDragArea);
            if (!applyOnlineCalibration) return baseBelly;
            double scale = Math.Max(AutoLandTuning.BellyflopDragScaleMin, Math.Min(AutoLandTuning.BellyflopDragScaleMax, landDragScaleFactor));
            return baseBelly * scale;
        }

        double GetStarshipTailDragFactor(bool applyOnlineCalibration)
        {
            double baseTail = 1.5 * Math.Max(0.25, cachedTailDragArea);
            if (!applyOnlineCalibration) return baseTail;
            double scale = Math.Max(AutoLandTuning.DragScaleMin, Math.Min(AutoLandTuning.DragScaleMax, landDragScaleFactor));
            return baseTail * scale;
        }

        int ResolveBellySign(double vH, float retroPitch)
        {
            if (cachedHeatShieldSide != 0)
                return cachedHeatShieldSide;

            if (!landBellySignLocked)
            {
                if (Math.Abs(vH) > 12.0)
                {
                    landBellySign = vH >= 0.0 ? 1 : -1;
                    landBellySignLocked = true;
                }
                else
                {
                    return retroPitch <= 0f ? 1 : -1;
                }
            }
            return landBellySign;
        }

        internal static double GetStarshipReentryAlignAlt(bool hasAtmo, double atmoHeight)
        {
            return hasAtmo ? (atmoHeight + Math.Max(6000.0, 0.25 * atmoHeight)) : 0.0;
        }

        static string FormatBellyflopDebugText(
            string phaseTag,
            double agl,
            double predErr,
            float actPitch,
            float tgtPitch,
            double flipAlt,
            float thr01)
        {
            var wt = SFS.World.WorldTime.main;
            string physTag = (wt != null && wt.realtimePhysics.Value && wt.timewarpSpeed > 1.01)
                ? $" [Phys {wt.timewarpSpeed:0}x]"
                : "";
            return $"{phaseTag}{physTag} | AGL:{SfsReflectionHelper.FormatMeters(agl)} | Err:{SfsReflectionHelper.FormatMeters(predErr)} | P:{actPitch:0.#}/{tgtPitch:0.#}° | Flip:{SfsReflectionHelper.FormatMeters(flipAlt)} | Thr:{Mathf.Clamp01(thr01) * 100f:0}%";
        }

        static void LogStarshipDeorbitExit(
            string reason,
            double altSeaLevel,
            double ap,
            double pe,
            double predictedError,
            double trueOvershootMeters,
            double targetAheadRad,
            double impactTravelArcRad,
            double dragScale)
        {
            string ovStr = double.IsInfinity(trueOvershootMeters) || double.IsNaN(trueOvershootMeters)
                ? "Inf"
                : $"{trueOvershootMeters:0}m";
            string apStr = double.IsInfinity(ap) || double.IsNaN(ap) ? "Inf" : $"{ap:0}m";
            Debug.Log($"[SFSFlightProgram][Starship] DeorbitExit: reason={reason} | Alt={altSeaLevel:0}m | Ap={apStr} | Pe={pe:0}m | Err={predictedError:0}m | trueOvershootM={ovStr} | targetAheadDeg={targetAheadRad * (180.0 / Math.PI):0.0}° | impactArcDeg={impactTravelArcRad * (180.0 / Math.PI):0.0}° | D={dragScale:0.00}");
        }

        static void SyncRailsWarpIndex(SFS.World.WorldTime wt, double speed)
        {
            DualFlightTimewarpPatch.SyncRailsWarpIndex(wt, speed);
        }

        static double SnapSfsWarpTier(double rawCap)
        {
            if (rawCap >= 200.0) return 200.0;
            if (rawCap >= 100.0) return 100.0;
            if (rawCap >= 50.0) return 50.0;
            if (rawCap >= 25.0) return 25.0;
            if (rawCap >= 10.0) return 10.0;
            if (rawCap >= 5.0) return 5.0;
            if (rawCap >= 3.0) return 3.0;
            if (rawCap >= 2.0) return 2.0;
            return 1.0;
        }

        void ForceStarshipRealtimeWarp(SFS.World.WorldTime wt, double speedLimit)
        {
            if (wt == null) return;
            bool needStop = speedLimit <= 1.01;
            if (needStop ? (landAutoOrbitalWarpActive || !wt.realtimePhysics.Value || wt.timewarpSpeed > 1.01)
                         : (!wt.realtimePhysics.Value || wt.timewarpSpeed > speedLimit + 0.01))
            {
                try
                {
                    if (needStop)
                    {
                        wt.StopTimewarp(false);
                    }
                    else
                    {
                        double clampedPhys = Math.Max(1.0, Math.Min(speedLimit, wt.timewarpSpeed));
                        DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, clampedPhys);
                        wt.SetState(clampedPhys, true, false);
                    }
                }
                catch
                {
                    try { wt.StopTimewarp(false); } catch { }
                }
                landDerivInitialized = false;
                landVertDerivSeeded = false;
                landPrevVelSeeded = false;
                landUnpoweredAtmoTimer = 0f;
            }
            landAutoOrbitalWarpActive = false;
        }

        internal void LogStarshipBackgroundRailsState(Rocket rocket, bool loaded)
        {
            if (rocket == null || rocket.location == null) return;
            try
            {
                Location loc = rocket.location.Value;
                Double2 pos = (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                    ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                    : loc.position;
                Double2 vel = (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                    ? WorldView.ToGlobalVelocity(rocket.rb2d.linearVelocity)
                    : loc.velocity;
                double r = pos.magnitude;
                double planetRadius = loc.planet != null ? Math.Max(1.0, loc.planet.Radius) : Math.Max(1.0, r - loc.Height);
                double alt = r >= 1.0 ? (r - planetRadius) : loc.Height;
                double gAtR = SfsReflectionHelper.GetPlanetGravityAtRadius(loc.planet, Math.Max(1.0, r), planetRadius);
                SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, Math.Max(1.0, r), planetRadius, gAtR, out double ap, out double pe);
                Debug.Log($"[SFSFlightProgram][Starship] BackgroundRails: loaded={loaded} | Alt={alt:0}m | Ap={ap:0}m | Pe={pe:0}m | Spd={vel.magnitude:0.0}m/s");
            }
            catch { }
        }

        internal void StepUnloadedBackgroundStarshipWatchdog(Rocket rocket)
        {
            if (rocket == null || rocket.location == null || !autoLandActive || landCompleted)
                return;

            if (!wasUnloadedBackgroundRails)
            {
                wasUnloadedBackgroundRails = true;
                LogStarshipBackgroundRailsState(rocket, false);
            }

            Location loc = rocket.location.Value;
            SFS.WorldBase.Planet planet = loc.planet;
            Double2 pos = loc.position;
            Double2 vel = loc.velocity;
            double r = pos.magnitude;
            if (r < 1.0) return;

            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - loc.Height);
            double altSeaLevel = r - planetRadius;
            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            double twHeight = 0.0;
            try
            {
                if (planet != null && planet.data != null && planet.data.basics != null)
                    twHeight = Math.Max(0.0, planet.data.basics.timewarpHeight);
            }
            catch { }

            Double2 upD = new Double2(pos.x / r, pos.y / r);
            Double2 rightD = new Double2(upD.y, -upD.x);
            double vH = Double2.Dot(vel, rightD);
            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(landTargetAngleRad - rocketAngleRad) * travelAngleSign;
            if (targetAheadRad < 0.0)
                targetAheadRad += 2.0 * Math.PI;

            double omega = Math.Max(1e-5, Math.Abs(vH) / r);
            double warpSpeed = SFS.World.WorldTime.main != null ? Math.Max(1.0, SFS.World.WorldTime.main.timewarpSpeed) : 1.0;
            double wakeLeadSec = Math.Max(30.0, warpSpeed * Math.Max(0.02, (double)Time.unscaledDeltaTime) * 6.0 + 20.0);

            if (landPhase == LandingPhase.OrbitalDeorbit && !landDeorbitBurnActive)
            {
                bool inAlignArc = targetAheadRad >= landStarshipMinSafeArc &&
                                  targetAheadRad <= landStarshipAlignStartRad + 0.08 &&
                                  targetAheadRad < Math.PI * 1.65;
                double radToAlign = targetAheadRad >= landStarshipAlignStartRad
                    ? (targetAheadRad - landStarshipAlignStartRad)
                    : ((targetAheadRad + 2.0 * Math.PI) - landStarshipAlignStartRad);
                double timeToAlignSec = inAlignArc ? 0.0 : (radToAlign / omega);

                if (inAlignArc ||
                    timeToAlignSec <= wakeLeadSec ||
                    altSeaLevel <= Math.Max(atmoHeight, twHeight) + 2500.0)
                {
                    landDeorbitAlignActive = true;
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(rocket);
                }
                else if (CanUpdateDetailText())
                {
                    CurrentDetailText = $"Orbit [Rails] | T-Align:{timeToAlignSec:0}s | Alt:{SfsReflectionHelper.FormatMeters(altSeaLevel)}";
                }
            }
            else if (landPhase == LandingPhase.BellyflopCoast)
            {
                if (altSeaLevel <= GetStarshipReentryAlignAlt(hasAtmo, atmoHeight) + 2500.0)
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(rocket);
            }
        }

        static void GetStarshipOrbitAndCoastWarpAlts(
            SFS.WorldBase.Planet planet,
            bool hasAtmo,
            double atmoHeight,
            out double orbitSafeWarpAlt,
            out double coastStopAlt,
            out double reentryAlignAlt)
        {
            double twHeight = 0.0;
            try
            {
                if (planet != null && planet.data != null && planet.data.basics != null)
                    twHeight = Math.Max(0.0, planet.data.basics.timewarpHeight);
            }
            catch { }
            reentryAlignAlt = GetStarshipReentryAlignAlt(hasAtmo, atmoHeight);
            orbitSafeWarpAlt = Math.Max(twHeight, hasAtmo ? Math.Max(0.0, atmoHeight) : 0.0) + 400.0;
            coastStopAlt = Math.Max(orbitSafeWarpAlt, reentryAlignAlt);
        }

        static double ComputePlanetDeorbitPeTarget(PlanetAeroProfile aeroProfile, double planetRadius, double atmoHeight)
        {
            if (!aeroProfile.IsThinAtmosphere)
                return -atmoHeight * 0.25;
            double thinFrac = Math.Max(0.0, Math.Min(1.0, 1.0 - aeroProfile.AeroIndex / 0.35));
            double peDepthFrac = 0.06 + 0.06 * thinFrac; // -0.06*R to -0.12*R (~10-20 km below surface on Mars)
            return -planetRadius * peDepthFrac;
        }

        void EvaluateStarshipDeorbitWindow(
            Rocket rocket,
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            double r,
            double planetRadius,
            double g,
            double vH,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVel,
            bool forceRecompute,
            out bool probeHits,
            out double probeTravelArcRad,
            out double alignStartRad,
            out double igniteArcRad,
            out double minSafeDeorbitArc,
            out double omega)
        {
            RefreshLandingComponentCache(rocket);
            double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
            omega = Math.Max(1e-5, Math.Abs(vH) / Math.Max(1.0, r));

            if (!landStarshipProbeValid)
            {
                landStarshipAlignStartRad = 1.55;
                landStarshipIgniteArcRad = 1.15;
                landStarshipProbeTravelArcRad = 0.85;
                landStarshipMinSafeArc = 0.35;
                landLastStarshipProbeTime = -999f;
            }

            if (forceRecompute || !landStarshipProbeValid || (Time.unscaledTime - landLastStarshipProbeTime >= 0.25f))
            {
                Vector2 thrustAxis = GetRocketThrustAxis(rocket);
                ComputeActiveEnginePhysics(
                    rocket, thrustAxis,
                    out double activeMaxThrustForce, out double activeMaxAccel,
                    out double activeMaxMassFlow, out _,
                    out double liveMass, out double availableFuelMass,
                    out int activeEngCount, out _);
                double planMaxThrust = activeMaxThrustForce;
                double planMaxAccel = activeMaxAccel;
                double planMaxMdot = activeMaxMassFlow;
                if (activeEngCount == 0 || planMaxAccel <= 0.01)
                {
                    ComputePotentialEnginePhysics(
                        rocket, thrustAxis, liveMass,
                        out double potThrust, out double potAccel, out double potMdot, out int potCount);
                    if (potCount > 0 && potAccel > planMaxAccel)
                    {
                        planMaxThrust = potThrust;
                        planMaxAccel = potAccel;
                        planMaxMdot = potMdot;
                    }
                }
                ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);

                double minSimMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
                double bellyK = GetStarshipBellyDragFactor(true);
                double tailK = GetStarshipTailDragFactor(true);
                double flipAltForProbe = Math.Max(420.0, landLastFlipTriggerAlt);
                PlanetAeroProfile aeroProfile = ComputePlanetAeroProfile(planet, liveMass, bellyK, planMaxAccel);
                bool thinAtmo = aeroProfile.IsThinAtmosphere;

                bool hits;
                double pArcRad;
                double dvProbe;
                double optPe = ComputePlanetDeorbitPeTarget(aeroProfile, planetRadius, atmoHeight);
                double predFlipSpd = 0.0;

                if (hasAtmo && atmoHeight > 100.0)
                {
                    hits = SolveShallowBellyflopDeorbitPe(
                        planet, pos, vel, planetRadius, landTargetTerrainHeight,
                        liveMass, bellyK, tailK, hasAtmo, atmoHeight, minHeatVel,
                        flipAltForProbe, travelAngleSign,
                        planMaxThrust, planMaxMdot, minSimMass,
                        out optPe, out pArcRad, out dvProbe, out predFlipSpd);
                }
                else
                {
                    double mu = g * r * r;
                    double vNow = Math.Max(0.1, vel.magnitude);
                    double rPeVac = Math.Max(planetRadius * 0.72, planetRadius - planetRadius * 0.08);
                    double aVac = 0.5 * (r + rPeVac);
                    double vTarget = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aVac))));
                    dvProbe = Math.Max(10.0, Math.Min(vNow * 0.45, vNow - vTarget));
                    Double2 trialVel = vNow > 1.0
                        ? new Double2(vel.x * ((vNow - dvProbe) / vNow), vel.y * ((vNow - dvProbe) / vNow))
                        : vel;

                    hits = PredictBallisticImpactWithArcAndFlipVel(
                        planet, pos, trialVel, planetRadius, landTargetTerrainHeight,
                        liveMass, bellyK, tailK, false, 0.0, minHeatVel,
                        flipAltForProbe, travelAngleSign,
                        out _, out pArcRad, out _, out _, out _,
                        out double vxF, out double vyF,
                        planMaxThrust, planMaxMdot, minSimMass,
                        false, 0.0, false);
                    predFlipSpd = Math.Sqrt(vxF * vxF + vyF * vyF);
                }

                if (hits && pArcRad <= Math.PI * 1.35)
                {
                    landStarshipOptDeorbitPe = optPe;
                    landStarshipPredFlipSpeed = predFlipSpd;
                    if (!landStarshipDeorbitPlanLogged)
                    {
                        landStarshipDeorbitPlanLogged = true;
                        Debug.Log($"[SFSFlightProgram][Starship] BellyDeorbitPlan: body={aeroProfile.BodyName} | optPe={optPe:0}m | probeArcDeg={pArcRad * (180.0 / Math.PI):0.#}° | predFlipSpd={predFlipSpd:0}m/s");
                    }

                    double planAccel = planMaxAccel > 0.5 ? planMaxAccel : Math.Max(g * 1.5, 10.0);
                    double tBurnEst = dvProbe / planAccel;
                    double omegaDegPerSec = omega * (180.0 / Math.PI);
                    double halfBurnArcDeg = Math.Min(10.0, Math.Max(0.5, 0.5 * tBurnEst * omegaDegPerSec));
                    double halfBurnArcRad = halfBurnArcDeg * (Math.PI / 180.0);
                    double alignArcLeadDeg = Math.Max(4.0, Math.Min(14.0, 35.0 * omegaDegPerSec));
                    double alignArcLeadRad = alignArcLeadDeg * (Math.PI / 180.0);
                    double rawIgniteArc = Math.Max(0.12, pArcRad + halfBurnArcRad);
                    double minSafe;
                    if (hasAtmo)
                    {
                        double minDegFloor = thinAtmo ? 22.0 : 65.0;
                        double minArcFrac = thinAtmo ? 0.55 : 0.65;
                        double rawShallowMinRad = Math.Max(minDegFloor * (Math.PI / 180.0), rawIgniteArc * minArcFrac);
                        minSafe = Math.Min(rawShallowMinRad, Math.Max(0.15, rawIgniteArc * 0.85));
                    }
                    else
                    {
                        minSafe = Math.Max(0.12, Math.Min(0.45, pArcRad * 0.45));
                    }

                    landStarshipProbeTravelArcRad = pArcRad;
                    landStarshipMinSafeArc = minSafe;
                    landStarshipIgniteArcRad = Math.Max(minSafe + 0.02, rawIgniteArc);
                    landStarshipAlignStartRad = landStarshipIgniteArcRad + alignArcLeadRad;
                    landStarshipProbeValid = true;
                }
                else
                {
                    landStarshipProbeValid = false;
                }
                landLastStarshipProbeTime = Time.unscaledTime;
            }

            probeHits = landStarshipProbeValid;
            probeTravelArcRad = landStarshipProbeTravelArcRad;
            alignStartRad = landStarshipAlignStartRad;
            igniteArcRad = landStarshipIgniteArcRad;
            minSafeDeorbitArc = landStarshipMinSafeArc;
        }

        void StepStarshipTimewarpGuard(Rocket rocket, bool allowAutoStepUp)
        {
            if (!autoLandActive || landCompleted || rocket == null || SFS.World.WorldTime.main == null)
                return;

            if (allowAutoStepUp && (!IsPlayerFocusedRocket(rocket) || FlightComputerManager.AnyOtherComputerNeedsRealtime(this)))
                allowAutoStepUp = false;

            RefreshLandingComponentCache(rocket);

            if (!landPhaseInitialized)
            {
                landAutoPhysWarpActive = false;
                if (landLastFlipTriggerAlt < 850.0 || landLastFlipTriggerAlt > 1500.0)
                    landLastFlipTriggerAlt = 1050.0;
            }

            var wt = SFS.World.WorldTime.main;
            Location loc = rocket.location.Value;
            SFS.WorldBase.Planet planet = loc.planet;
            Double2 pos = loc.position;
            Double2 vel = loc.velocity;
            double r = pos.magnitude;
            if (r < 1.0)
                return;

            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - loc.Height);
            double altSeaLevel = r - planetRadius;
            double surfH = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(pos.y, pos.x)) : 0.0;
            double approxAGL = Math.Max(0.0, altSeaLevel - surfH - 4.0);
            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            double g = planet != null ? planet.GetGravity(r) : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01)
                g = 9.8;

            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out double reentryAlignAlt);

            bool ultraSensitivePhase = landPhase == LandingPhase.BellyflopFlip ||
                                       landPhase == LandingPhase.LandingBurn ||
                                       landPhase == LandingPhase.TerminalAlignment ||
                                       landPhase == LandingPhase.TouchdownSettle;
            if (ultraSensitivePhase)
            {
                if (landAutoOrbitalWarpActive || landAutoPhysWarpActive)
                {
                    ForceStarshipRealtimeWarp(wt, 1.0);
                    landAutoPhysWarpActive = false;
                }
                else
                {
                    ForceStarshipRealtimeWarp(wt, 3.0);
                }
                return;
            }

            if (landPhase == LandingPhase.BellyflopGlide)
            {
                if (landAutoOrbitalWarpActive)
                    ForceStarshipRealtimeWarp(wt, 1.0);

                if (approxAGL <= landLastFlipTriggerAlt + 450.0)
                {
                    if (landAutoPhysWarpActive)
                    {
                        ForceStarshipRealtimeWarp(wt, 1.0);
                        landAutoPhysWarpActive = false;
                    }
                    else
                    {
                        ForceStarshipRealtimeWarp(wt, 3.0);
                    }
                    return;
                }

                if (!hasAtmo || altSeaLevel > atmoHeight)
                {
                    ForceStarshipRealtimeWarp(wt, 3.0);
                    return;
                }

                if (!wt.realtimePhysics.Value)
                {
                    try { wt.SetState(1.0, true, false); }
                    catch { ForceStarshipRealtimeWarp(wt, 1.0); }
                    landPrevVelSeeded = false;
                    landUnpoweredAtmoTimer = 0f;
                }

                Vector2 localUpW = new Vector2((float)(pos.x / r), (float)(pos.y / r));
                Vector2 thrustAxisW = GetRocketThrustAxis(rocket);
                float currentPitchW = Vector2.SignedAngle(thrustAxisW, localUpW);
                float glideAttErr = landBurnPitchInit ? Mathf.Abs(Mathf.DeltaAngle(currentPitchW, targetFixedPitch)) : 99f;
                float angVelAbs = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                bool enginesOff = rocket.throttle == null || !rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value <= 0.005f;

                if (!enginesOff || glideAttErr > 14.0f || angVelAbs > 10.0f)
                {
                    if (landAutoPhysWarpActive && wt.timewarpSpeed > 1.01)
                    {
                        try { wt.SetState(1.0, true, false); }
                        catch { ForceStarshipRealtimeWarp(wt, 1.0); }
                    }
                    else
                    {
                        ForceStarshipRealtimeWarp(wt, 3.0);
                    }
                }
                else if (allowAutoStepUp && landBurnPitchInit && glideAttErr < 8.0f && angVelAbs < 5.0f)
                {
                    if (!wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - 3.0) > 0.05)
                    {
                        try
                        {
                            wt.SetState(3.0, true, false);
                        }
                        catch { }
                    }
                    landAutoPhysWarpActive = true;
                }
                else
                {
                    ForceStarshipRealtimeWarp(wt, 3.0);
                }
                return;
            }

            if (landBellyDeorbitDone && altSeaLevel <= reentryAlignAlt)
            {
                if (landAutoOrbitalWarpActive)
                    ForceStarshipRealtimeWarp(wt, 1.0);
                else
                    ForceStarshipRealtimeWarp(wt, 3.0);
                return;
            }

            if (landPhase == LandingPhase.OrbitalDeorbit && (landDeorbitAlignActive || landDeorbitBurnActive))
            {
                if (landAutoOrbitalWarpActive)
                    ForceStarshipRealtimeWarp(wt, 1.0);
                else
                    ForceStarshipRealtimeWarp(wt, 3.0);
                return;
            }

            Double2 upD = new Double2(pos.x / r, pos.y / r);
            Double2 rightD = new Double2(upD.y, -upD.x);
            double vV = Double2.Dot(vel, upD);
            double vH = Double2.Dot(vel, rightD);
            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            Vector2 localUp = upD.ToVector2;
            Vector2 velF = vel.ToVector2;
            Vector2 thrustAxis = GetRocketThrustAxis(rocket);
            float currentPitch = Vector2.SignedAngle(thrustAxis, localUp);
            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;

            bool isOrbitWait = !landBellyDeorbitDone && (landPhase == LandingPhase.OrbitalDeorbit || !landPhaseInitialized);
            double activeSafeWarpAlt = isOrbitWait ? orbitSafeWarpAlt : coastStopAlt;
            double timeToEventSec = 0.0;
            bool isOrbitWaitMode = false;

            if (isOrbitWait)
            {
                isOrbitWaitMode = true;
                double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
                double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(landTargetAngleRad - rocketAngleRad) * travelAngleSign;
                if (targetAheadRad < 0.0)
                    targetAheadRad += 2.0 * Math.PI;

                double approxOmega = Math.Max(1e-5, Math.Abs(vH) / r);
                double approxRadToAlign = targetAheadRad >= landStarshipAlignStartRad
                    ? (targetAheadRad - landStarshipAlignStartRad)
                    : ((targetAheadRad + 2.0 * Math.PI) - landStarshipAlignStartRad);
                bool closeWindow = !landStarshipProbeValid || (approxRadToAlign / approxOmega) <= 45.0;

                EvaluateStarshipDeorbitWindow(
                    rocket, planet, pos, vel, r, planetRadius, g, vH,
                    hasAtmo, atmoHeight, 250.0, closeWindow,
                    out _, out _, out double alignStart, out _, out double minSafe, out double omega);

                SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out _, out double peWarp);
                double effMinSafe = (hasAtmo && peWarp > atmoHeight * 0.5) ? minSafe : Math.Min(minSafe, 0.35);
                bool inAlignNow = targetAheadRad >= effMinSafe && targetAheadRad <= alignStart && targetAheadRad < Math.PI * 1.65;
                double radToAlign = targetAheadRad >= alignStart
                    ? (targetAheadRad - alignStart)
                    : ((targetAheadRad + 2.0 * Math.PI) - alignStart);
                timeToEventSec = inAlignNow ? 0.0 : Math.Max(0.0, radToAlign / omega);

                if (inAlignNow || timeToEventSec <= 5.0)
                {
                    if (inAlignNow)
                        landDeorbitAlignActive = true;
                    if (landAutoOrbitalWarpActive || !wt.realtimePhysics.Value)
                        ForceStarshipRealtimeWarp(wt, 1.0);
                    else
                        ForceStarshipRealtimeWarp(wt, 3.0);
                    return;
                }
            }
            else if (landPhase == LandingPhase.BellyflopCoast || (landBellyDeorbitDone && altSeaLevel > coastStopAlt))
            {
                timeToEventSec = ComputeBallisticTimeToAltitude(planet, pos, vel, planetRadius, coastStopAlt);
            }
            else
            {
                if (landAutoOrbitalWarpActive || !wt.realtimePhysics.Value)
                    ForceStarshipRealtimeWarp(wt, 1.0);
                else
                    ForceStarshipRealtimeWarp(wt, 3.0);
                return;
            }

            double maxWarpCap = SFS.World.WorldTime.MaxTimewarpSpeed;
            if (double.IsNaN(maxWarpCap) || double.IsInfinity(maxWarpCap) || maxWarpCap < 1.0)
                maxWarpCap = 200.0;
            double hardCap = Math.Min(200.0, maxWarpCap);

            double stopLeadSec = isOrbitWaitMode ? 10.0 : 15.0;
            double tierMax;
            if (timeToEventSec > 320.0) tierMax = 200.0;
            else if (timeToEventSec > 170.0) tierMax = 100.0;
            else if (timeToEventSec > 85.0) tierMax = 50.0;
            else if (timeToEventSec > 42.0) tierMax = 25.0;
            else if (timeToEventSec > 22.0) tierMax = 10.0;
            else if (timeToEventSec > (isOrbitWaitMode ? 14.0 : 17.0)) tierMax = 5.0;
            else if (timeToEventSec > stopLeadSec) tierMax = 2.0;
            else tierMax = 1.0;

            double dtFrame = Math.Max(0.016, Math.Min(0.15, (double)Time.unscaledDeltaTime));
            double oneFrameSafe = timeToEventSec / (dtFrame * 4.0);
            double allowedMax = SnapSfsWarpTier(Math.Min(hardCap, Math.Min(tierMax, oneFrameSafe)));

            if (altSeaLevel <= activeSafeWarpAlt || timeToEventSec <= stopLeadSec || allowedMax < 2.0)
            {
                if (landAutoOrbitalWarpActive || !wt.realtimePhysics.Value)
                    ForceStarshipRealtimeWarp(wt, 1.0);
                else
                    ForceStarshipRealtimeWarp(wt, 3.0);
                if (isOrbitWaitMode && timeToEventSec <= 10.0 && altSeaLevel > orbitSafeWarpAlt)
                    landDeorbitAlignActive = true;
                else if (!isOrbitWaitMode && (altSeaLevel <= coastStopAlt || (timeToEventSec <= 15.0 && vV < 0.0)))
                {
                    landPhase = LandingPhase.BellyflopGlide;
                    landBurnPitchInit = false;
                }
                return;
            }

            bool throttleZero = rocket.throttle == null ||
                                !rocket.throttle.throttleOn.Value ||
                                rocket.throttle.throttlePercent.Value <= 0.005f;
            bool dualFlightClamp3x = FlightComputerManager.ShouldClampTimewarpToPhysics3x();
            bool currentlyRails = !wt.realtimePhysics.Value;
            double curWarp = wt.timewarpSpeed;
            bool canEnterRails = SFS.World.WorldTime.CanTimewarp(false, false, out _) ||
                                 (wt.realtimePhysics.Value && altSeaLevel > activeSafeWarpAlt && throttleZero);
            bool wantStepUp = !dualFlightClamp3x &&
                              allowAutoStepUp &&
                              throttleZero &&
                              altSeaLevel > activeSafeWarpAlt &&
                              canEnterRails;

            if (!isOrbitWaitMode && !currentlyRails && wantStepUp)
            {
                float tgtCoastPre = ComputeBellyflopGlidePitch(
                    velF, localUp, ResolveBellySign(vH, retroDeg),
                    altSeaLevel, approxAGL, landLastFlipTriggerAlt,
                    atmoHeight, atmoHeight * 0.333, vel.magnitude, 220.0,
                    0.0, 0.0, vH, 0f, 0f, true, out _);
                float coastAlignErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, tgtCoastPre));
                float coastAngVel = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                if (coastAlignErr > 8.0f || coastAngVel > 4.0f)
                    wantStepUp = false;
            }

            double stepUp5Threshold = isOrbitWaitMode ? 16.0 : 19.0;
            double stepUp2Threshold = stopLeadSec + 1.0;

            if (dualFlightClamp3x)
            {
                ForceStarshipRealtimeWarp(wt, 3.0);
                landAutoOrbitalWarpActive = false;
            }
            else if (currentlyRails)
            {
                double targetRailsWarp = curWarp > allowedMax + 0.01 ? allowedMax : curWarp;
                if (wantStepUp)
                {
                    double stepUpTarget;
                    if (timeToEventSec > 340.0) stepUpTarget = 200.0;
                    else if (timeToEventSec > 185.0) stepUpTarget = 100.0;
                    else if (timeToEventSec > 95.0) stepUpTarget = 50.0;
                    else if (timeToEventSec > 48.0) stepUpTarget = 25.0;
                    else if (timeToEventSec > 25.0) stepUpTarget = 10.0;
                    else if (timeToEventSec > stepUp5Threshold) stepUpTarget = 5.0;
                    else if (timeToEventSec > stepUp2Threshold) stepUpTarget = 2.0;
                    else stepUpTarget = 1.0;

                    double clampedStepUp = SnapSfsWarpTier(Math.Min(stepUpTarget, allowedMax));
                    if (clampedStepUp > curWarp + 0.01 && curWarp <= allowedMax + 0.01)
                        targetRailsWarp = clampedStepUp;
                }

                if (targetRailsWarp < 2.0)
                {
                    ForceStarshipRealtimeWarp(wt, 1.0);
                }
                else if (targetRailsWarp < 5.0)
                {
                    try
                    {
                        DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, targetRailsWarp);
                        wt.SetState(targetRailsWarp, true, false);
                        landAutoOrbitalWarpActive = false;
                    }
                    catch
                    {
                        ForceStarshipRealtimeWarp(wt, 3.0);
                    }
                }
                else if (Math.Abs(curWarp - targetRailsWarp) > 0.01)
                {
                    try
                    {
                        SyncRailsWarpIndex(wt, targetRailsWarp);
                        wt.SetState(targetRailsWarp, false, false);
                        landAutoOrbitalWarpActive = true;
                    }
                    catch
                    {
                        ForceStarshipRealtimeWarp(wt, 1.0);
                    }
                }
            }
            else if (wantStepUp)
            {
                double stepUpTarget;
                if (timeToEventSec > 340.0) stepUpTarget = 200.0;
                else if (timeToEventSec > 185.0) stepUpTarget = 100.0;
                else if (timeToEventSec > 95.0) stepUpTarget = 50.0;
                else if (timeToEventSec > 48.0) stepUpTarget = 25.0;
                else if (timeToEventSec > 25.0) stepUpTarget = 10.0;
                else if (timeToEventSec > stepUp5Threshold) stepUpTarget = 5.0;
                else if (timeToEventSec > stepUp2Threshold) stepUpTarget = 2.0;
                else stepUpTarget = 1.0;

                double clampedStepUp = SnapSfsWarpTier(Math.Min(stepUpTarget, allowedMax));
                if (clampedStepUp >= 5.0)
                {
                    try
                    {
                        SyncRailsWarpIndex(wt, clampedStepUp);
                        wt.SetState(clampedStepUp, false, false);
                        landAutoOrbitalWarpActive = true;
                        landAutoPhysWarpActive = false;
                    }
                    catch
                    {
                        ForceStarshipRealtimeWarp(wt, 3.0);
                    }
                }
                else if (clampedStepUp >= 2.0)
                {
                    if (curWarp < clampedStepUp - 0.01 || curWarp > allowedMax + 0.01)
                    {
                        try
                        {
                            DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, clampedStepUp);
                            wt.SetState(clampedStepUp, true, false);
                        }
                        catch { }
                    }
                    landAutoOrbitalWarpActive = false;
                }
                else
                {
                    ForceStarshipRealtimeWarp(wt, 3.0);
                }
            }
            else
            {
                ForceStarshipRealtimeWarp(wt, 3.0);
            }

            double dispWarp = wt.timewarpSpeed > 1.01 ? wt.timewarpSpeed : 1.0;
            if (CanUpdateDetailText())
            {
                if (isOrbitWaitMode)
                {
                    CurrentDetailText = $"Orbit [Warp {dispWarp:0}x] | T-Align:{timeToEventSec:0}s | AGL:{SfsReflectionHelper.FormatMeters(approxAGL)}";
                }
                else
                {
                    ComputeActiveEnginePhysics(
                        rocket, thrustAxis,
                        out double maxThrustC, out _, out double maxMdotC, out _,
                        out double liveMassCoast, out double availFuelCoast, out _, out _);
                    double minMassCoast = Math.Max(0.05, liveMassCoast - Math.Max(0.0, availFuelCoast));
                    double bellyKCoast = GetStarshipBellyDragFactor(true);
                    double tailKCoast = GetStarshipTailDragFactor(true);
                    bool hitsCoast = PredictBallisticImpactWithArc(
                        planet, pos, vel, planetRadius, landTargetTerrainHeight,
                        liveMassCoast, bellyKCoast, tailKCoast, hasAtmo, atmoHeight, 250.0,
                        landLastFlipTriggerAlt, vH >= 0.0 ? -1.0 : 1.0,
                        out double impAngC, out _, out _, out _, out _,
                        maxThrustC, maxMdotC, minMassCoast);
                    double errC = hitsCoast
                        ? SfsReflectionHelper.WrapAngleRadians(impAngC - landTargetAngleRad) * planetRadius
                        : (SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - landTargetAngleRad) * planetRadius);
                    int bSignC = ResolveBellySign(vH, retroDeg);
                    float tgtCoast = ComputeBellyflopGlidePitch(
                        velF, localUp, bSignC, altSeaLevel, approxAGL, landLastFlipTriggerAlt, atmoHeight, atmoHeight * 0.333,
                        vel.magnitude, 220.0, errC, landFilteredPredErrDot, vH,
                        0f, 0f, true, out _);
                    CurrentDetailText = $"BellyCoast [Warp {dispWarp:0}x] | T-Atmo:{timeToEventSec:0}s | AGL:{SfsReflectionHelper.FormatMeters(approxAGL)} | Err:{SfsReflectionHelper.FormatMeters(errC)} | P:{currentPitch:0.#}/{tgtCoast:0.#}°";
                }
            }
        }

        void ComputeBellyflopDynamicTransition(
            SFS.WorldBase.Planet planet,
            bool hasAtmo,
            double atmoHeight,
            double targetSurfHeight,
            double g,
            double liveMass,
            double minHeatVel,
            out double upperAtmoAlt,
            out double vTermBelly,
            out double vSubsonicRef)
        {
            double upperFrac = 0.333;
            try
            {
                if (planet != null && planet.data != null && planet.data.atmospherePhysics != null &&
                    planet.data.atmospherePhysics.upperAtmosphere > 0.05)
                {
                    upperFrac = Math.Max(0.15, Math.Min(0.60, planet.data.atmospherePhysics.upperAtmosphere));
                }
            }
            catch { }

            upperAtmoAlt = hasAtmo ? Math.Max(500.0, atmoHeight * upperFrac) : 0.0;
            double rhoSurf = (hasAtmo && planet != null) ? planet.GetAtmosphericDensity(Math.Max(0.0, targetSurfHeight)) : 0.0;
            double bellyK = GetStarshipBellyDragFactor(true);
            vTermBelly = (rhoSurf > 1e-6 && bellyK > 0.05)
                ? Math.Max(30.0, Math.Min(350.0, Math.Sqrt((g * Math.Max(0.05, liveMass)) / (bellyK * rhoSurf))))
                : 120.0;
            vSubsonicRef = Math.Max(vTermBelly * 2.2, Math.Min(Math.Max(180.0, minHeatVel * 0.72), 290.0));
        }

        float ComputeBellyflopGlidePitch(
            Vector2 velF,
            Vector2 localUp,
            int bellySign,
            double altSeaLevel,
            double trueAGL,
            double flipTriggerAlt,
            double atmoHeight,
            double upperAtmoAlt,
            double totalSpeed,
            double vSubsonicRef,
            double predictedError,
            double predErrDot,
            double vH,
            float liveAeroTemp,
            float maxPartHeatRatio,
            bool holdPureBroadside,
            out float progradeTrimDeg,
            float fdt = 0f,
            double liveAtmoDensity = -1.0)
        {
            progradeTrimDeg = 0f;
            if (velF.sqrMagnitude <= 4f)
                return bellySign * 90.0f;

            float retroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
            float broadsidePitch = Mathf.DeltaAngle(0f, retroPitch + bellySign * 90.0f);
            if (!holdPureBroadside && liveAeroTemp < 300f && maxPartHeatRatio < 0.35f && Math.Abs(vH) < 180.0)
            {
                float horizBiasT = 1.0f - SmoothStep01(35.0f, 180.0f, (float)Math.Abs(vH));
                broadsidePitch = Mathf.DeltaAngle(0f, Mathf.LerpAngle(broadsidePitch, bellySign * 90.0f, horizBiasT * 0.65f));
            }
            int glideSign = Math.Abs(vH) >= 8.0 ? Math.Sign(vH) : (bellySign != 0 ? bellySign : 1);

            if (holdPureBroadside)
            {
                if (fdt > 0f)
                {
                    double maxStepHold = 3.5 * fdt;
                    smoothedAutoLandBellyTrimDeg += Math.Max(-maxStepHold, Math.Min(maxStepHold, -smoothedAutoLandBellyTrimDeg));
                }
                else
                {
                    smoothedAutoLandBellyTrimDeg = 0.0;
                }
                smoothedAutoLandBellyTrimDeg = Math.Max(0.0, Math.Min(12.0, smoothedAutoLandBellyTrimDeg));
                progradeTrimDeg = Mathf.Clamp((float)smoothedAutoLandBellyTrimDeg, 0.0f, 12.0f);
                return Mathf.DeltaAngle(0f, broadsidePitch + glideSign * progradeTrimDeg);
            }

            double signedAlongError = -predictedError * glideSign;
            double alongErrDeriv = -predErrDot * glideSign;

            double dynQ = liveAtmoDensity >= 0.0 ? (0.5 * liveAtmoDensity * totalSpeed * totalSpeed) : 12.0;
            float qScale = SmoothStep01(1.5f, 12.0f, (float)dynQ);

            double heatPct = Math.Max(0.0, Math.Min(1.0, (double)maxPartHeatRatio));
            double maxTrim;
            if (qScale <= 0.02f || trueAGL <= flipTriggerAlt + 300.0 || heatPct >= 0.78 || liveAeroTemp >= 1100.0f)
            {
                maxTrim = 0.0;
            }
            else if (heatPct >= 0.70)
            {
                maxTrim = 12.0 * (1.0 - (heatPct - 0.70) / 0.08) * qScale;
            }
            else if (liveAeroTemp >= 950.0f)
            {
                maxTrim = 12.0 * (1.0 - (double)(liveAeroTemp - 950.0f) / 150.0) * qScale;
            }
            else
            {
                maxTrim = 12.0 * qScale;
            }

            double targetTrim = 0.0;
            if (maxTrim > 0.05 && signedAlongError < -40.0)
            {
                double rawTrim = ((-signedAlongError) - 40.0) * 0.010 - alongErrDeriv * 0.025;
                targetTrim = Math.Max(0.0, Math.Min(maxTrim, rawTrim));
            }

            if (fdt > 0f)
            {
                double maxStep = 3.5 * fdt;
                smoothedAutoLandBellyTrimDeg += Math.Max(-maxStep, Math.Min(maxStep, targetTrim - smoothedAutoLandBellyTrimDeg));
            }
            else
            {
                smoothedAutoLandBellyTrimDeg = targetTrim;
            }
            smoothedAutoLandBellyTrimDeg = Math.Max(0.0, Math.Min(maxTrim, smoothedAutoLandBellyTrimDeg));

            progradeTrimDeg = Mathf.Clamp((float)smoothedAutoLandBellyTrimDeg, 0.0f, 12.0f);
            return Mathf.DeltaAngle(0f, broadsidePitch + glideSign * progradeTrimDeg);
        }

        void ComputeDynamicFlipAndBurnAlt(
            double vX,
            double vY,
            double g,
            double effectiveMaxAccel,
            double effAngAccelDeg,
            double effMaxRateDeg,
            PlanetAeroProfile aeroProfile,
            out double hDownStop,
            out double hBurnPhysics,
            out double hFlipPhysics)
        {
            double vDown = Math.Max(0.0, -vY);
            double vTot = Math.Sqrt(vX * vX + vY * vY);
            double accelAvail = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double aNet = Math.Max(0.5, accelAvail - g);
            double rawTFlip = EstimateFlipTimeSeconds(90.0, Math.Max(effAngAccelDeg, 12.0), Math.Max(effMaxRateDeg, 20.0));
            double tFlip = Math.Max(3.5, Math.Min(5.0, rawTFlip * 0.85));
            double hFallDuringFlip = vDown * tFlip + 0.5 * g * tFlip * tFlip * (aeroProfile.IsThinAtmosphere ? 1.0 : 0.35);
            double aVertAvg = Math.Max(0.35 * aNet, accelAvail * 0.75 * Math.Max(0.35, vDown / Math.Max(1.0, vTot)) - g);
            double hBurnNeeded = vY < 0.0 ? ((vDown * vDown) / (2.0 * Math.Max(0.5, aVertAvg))) : 0.0;
            hDownStop = hBurnNeeded;
            hBurnPhysics = hBurnNeeded * 1.20 + 120.0;
            hFlipPhysics = Math.Max(800.0, hFallDuringFlip + hBurnNeeded * 1.35 + 250.0);
        }

        double ComputeBellyflopFlipTriggerAlt(
            SFS.WorldBase.Planet planet,
            bool hasAtmo,
            double atmoHeight,
            double altSeaLevel,
            double vTermBelly,
            double adaptiveTerminalAlt,
            double vDown,
            double vH,
            double g,
            double liveMass,
            double minFinalMass,
            double thrustForPlan,
            double mdotForPlan,
            double liveAtmoDensity,
            double bellyDragFactor,
            float currentPitch,
            double effAngAccelDeg,
            double effMaxRateDeg,
            double adaptiveIgnBufferAlt,
            double adaptiveFlareAlt)
        {
            double curve = 10.0;
            try
            {
                if (planet != null && planet.data != null && planet.data.atmospherePhysics != null &&
                    planet.data.atmospherePhysics.curve > 0.1)
                {
                    curve = planet.data.atmospherePhysics.curve;
                }
            }
            catch { }

            double scaleHeight = (hasAtmo && atmoHeight > 100.0) ? (atmoHeight / Math.Max(1.0, curve)) : 3000.0;
            double highAtmoStart = Math.Max(2200.0, scaleHeight * 0.85);
            double highAtmoT = hasAtmo
                ? Math.Max(0.0, Math.Min(1.0, (altSeaLevel - highAtmoStart) / Math.Max(2000.0, scaleHeight)))
                : 0.0;

            double twrLive = (thrustForPlan / Math.Max(0.05, liveMass)) / Math.Max(0.1, g);
            double vAeroCap = hasAtmo ? Math.Max(vTermBelly * 1.18, 95.0) : vDown;
            double vDownLow = hasAtmo ? Math.Max(65.0, vDown) : Math.Max(vDown, vTermBelly * 0.90);
            double vDownHigh = Math.Min(Math.Max(vDown, vTermBelly * 1.05), vAeroCap);
            double vPlanDown = vDownLow + (vDownHigh - vDownLow) * highAtmoT;

            double flipAngle = landPhase != LandingPhase.BellyflopFlip
                ? Math.Max(90.0, Math.Abs((double)currentPitch))
                : Math.Max(45.0, Math.Abs((double)currentPitch));
            double rawTFlip = EstimateFlipTimeSeconds(flipAngle, Math.Max(effAngAccelDeg, 14.0), Math.Max(effMaxRateDeg, 22.0));
            double tFlip = hasAtmo
                ? Math.Max(1.9, Math.Min(2.8, rawTFlip * 0.55))
                : Math.Max(2.2, Math.Min(4.8, rawTFlip * 0.58));

            double aFlipDown = hasAtmo ? (0.12 * g) : (0.55 * g);
            double vAfterFlip = vPlanDown + aFlipDown * tFlip;
            double dFlipFall = hasAtmo
                ? Math.Max(120.0, Math.Min(220.0, vPlanDown * tFlip * 0.60))
                : (vPlanDown * tFlip + 0.5 * aFlipDown * tFlip * tFlip);

            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);
            double flipThrottle = twrLive < 2.2 ? 0.92 : (twrLive < 3.5 ? 0.86 : 0.78);
            const double cosFlipEff = 0.92;

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vAfterFlip - landTouchdownSpeed), landTouchdownSpeed, g,
                liveMass, minFinalMass, thrustForPlan * flipThrottle * cosFlipEff,
                mdotForPlan * flipThrottle, maxCurveDecel,
                out double dBrakeVert, out _, out _);

            if (hasAtmo)
            {
                double aNetEff = Math.Max(3.2, (twrLive * 0.88 - 1.0) * g);
                double hBurnVert = (vPlanDown * vPlanDown) / (2.0 * aNetEff);
                double hBurnReq = Math.Max(hBurnVert, dBrakeVert);
                double vLatPlan = Math.Min(Math.Abs(vH), vTermBelly * 0.65);
                double hLatMargin = Math.Min(160.0, vLatPlan * 1.5);
                double rawFlipAlt = hBurnReq * 1.06 + dFlipFall + hLatMargin + adaptiveFlareAlt + 45.0;
                if (twrLive >= 1.8)
                    return Math.Max(900.0, Math.Min(1380.0, rawFlipAlt));
                if (twrLive >= 1.45)
                    return Math.Max(950.0, Math.Min(1680.0, rawFlipAlt));
                return Math.Max(1050.0, Math.Min(2100.0, rawFlipAlt));
            }

            double vPlanHoriz = Math.Min(Math.Abs(vH), vTermBelly * 0.50);
            double totalAfterFlip = Math.Sqrt(vAfterFlip * vAfterFlip + vPlanHoriz * vPlanHoriz);
            double gAlong = g * (totalAfterFlip > 1.0 ? vAfterFlip / totalAfterFlip : 1.0);
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, totalAfterFlip - landTouchdownSpeed), landTouchdownSpeed, gAlong,
                liveMass, minFinalMass, thrustForPlan * flipThrottle * cosFlipEff,
                mdotForPlan * flipThrottle, maxCurveDecel,
                out double dBrakeDiagAlong, out _, out _);
            double dBrakeDiagVert = totalAfterFlip > 1.0 ? dBrakeDiagAlong * (vAfterFlip / totalAfterFlip) : dBrakeDiagAlong;
            double dBrakeVac = Math.Max(dBrakeVert, dBrakeDiagVert);
            double rawVacFlipAlt = dFlipFall + dBrakeVac * 1.08 + adaptiveFlareAlt + 45.0;
            return Math.Max(adaptiveTerminalAlt + 90.0, Math.Min(8000.0, rawVacFlipAlt));
        }

        void StepBellyflopOrbitalDeorbit(
            Rocket rocket,
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            Vector2 velF,
            Vector2 localUp,
            double r,
            double planetRadius,
            double g,
            double altSeaLevel,
            double trueAGL,
            double reentryAlignAlt,
            double targetSurfHeight,
            double rocketAngleRad,
            double vV,
            double vH,
            double totalSpeed,
            double ap,
            double pe,
            bool hasAtmo,
            double atmoHeight,
            PlanetAeroProfile aeroProfile,
            double liveMass,
            double minHeatVel,
            float liveAeroTemp,
            float maxPartHeatRatio,
            double flipTriggerAlt,
            double effectiveMaxAccel,
            bool impactHitsSurface,
            double impactTravelArcRad,
            double predictedError,
            float currentPitch)
        {
            double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(landTargetAngleRad - rocketAngleRad) * travelAngleSign;
            if (targetAheadRad < 0.0)
                targetAheadRad += 2.0 * Math.PI;

            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
            float retroErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, retroDeg));

            double guardOvershootM = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRad) * planetRadius
                : double.PositiveInfinity;
            bool aeroNotCritical = liveAeroTemp < 25.0f && maxPartHeatRatio < 0.45f;
            double upperAtmoKeepMin = aeroProfile.IsThinAtmosphere ? (atmoHeight * 0.55) : (atmoHeight * 0.78);
            bool keepDeorbitInUpperAtmo = landDeorbitBurnActive &&
                                          altSeaLevel > upperAtmoKeepMin &&
                                          targetAheadRad < Math.PI * 1.65 &&
                                          guardOvershootM > 3000.0 &&
                                          aeroNotCritical;

            if (hasAtmo && altSeaLevel < atmoHeight * 0.92 && impactHitsSurface && vV < -5.0 && !keepDeorbitInUpperAtmo)
            {
                landStarshipDeorbitAlignLatched = false;
                ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipDeorbitCutoff", tiltDeg: currentPitch);
                if (rocket != null && rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null))
                    rocket.throttle.throttleOn.Value = false;
                if (landAutoOrbitalWarpActive)
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
                else
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                landDeorbitBurnActive = false;
                landDeorbitAlignActive = false;
                landBellyDeorbitDone = true;
                landPhase = LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                smoothedAutoLandBellyTrimDeg = 0.0;
                int bellySignImmediate = ResolveBellySign(vH, retroDeg);
                ComputeBellyflopDynamicTransition(
                    planet, hasAtmo, atmoHeight, targetSurfHeight, g, liveMass, minHeatVel,
                    out double immUpperAtmo, out _, out double immVSubsonic);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeBellyflopGlidePitch(
                    velF, localUp, bellySignImmediate, altSeaLevel, trueAGL, flipTriggerAlt, atmoHeight, immUpperAtmo,
                    totalSpeed, immVSubsonic, predictedError, landFilteredPredErrDot, vH,
                    liveAeroTemp, maxPartHeatRatio, false, out _);
                nextDetailTextTime = 0f;
                LogStarshipDeorbitExit("atmoCutoff", altSeaLevel, ap, pe, predictedError, guardOvershootM, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
                return;
            }

            if (!landDeorbitBurnActive)
            {
                EvaluateStarshipDeorbitWindow(
                    rocket, planet, pos, vel, r, planetRadius, g, vH,
                    hasAtmo, atmoHeight, minHeatVel, false,
                    out bool probeHits, out double probeTravelArcRad,
                    out double alignStartRad, out double igniteArcRad, out double minSafeDeorbitArc, out double omega);

                landStarshipDeorbitAlignLatched = false;
                ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipDeorbitWait", tiltDeg: currentPitch);

                bool stableAtmoOrbit = hasAtmo && pe > atmoHeight * 0.5;
                double minArcDeg = aeroProfile.IsThinAtmosphere ? 22.0 : 65.0;
                double minArcFrac = aeroProfile.IsThinAtmosphere ? 0.55 : 0.65;
                double shallowMinArc = stableAtmoOrbit
                    ? Math.Min(Math.Max(minArcDeg * (Math.PI / 180.0), igniteArcRad * minArcFrac), Math.Max(0.15, igniteArcRad * 0.85))
                    : Math.Max(0.22, minSafeDeorbitArc * 0.75);
                bool tooCloseForShallowEntry = stableAtmoOrbit && probeHits && targetAheadRad < shallowMinArc;
                double activeMinArc = stableAtmoOrbit ? shallowMinArc : minSafeDeorbitArc;

                bool inTargetSector = !tooCloseForShallowEntry && targetAheadRad >= activeMinArc && targetAheadRad < Math.PI * 1.65;
                bool inAlignWindow = probeHits
                    ? (inTargetSector && targetAheadRad <= alignStartRad)
                    : (!tooCloseForShallowEntry && targetAheadRad >= 0.35 && targetAheadRad <= 1.25);
                if (!tooCloseForShallowEntry && landDeorbitAlignActive && targetAheadRad >= activeMinArc * 0.6 && targetAheadRad <= alignStartRad + 0.08)
                    inAlignWindow = true;

                double minIgniteArc = stableAtmoOrbit ? shallowMinArc : Math.Max(0.22, minSafeDeorbitArc * 0.75);
                bool triggerIgnite = !tooCloseForShallowEntry && (probeHits
                    ? (targetAheadRad >= minIgniteArc && targetAheadRad <= igniteArcRad && targetAheadRad < Math.PI * 1.55)
                    : (targetAheadRad >= Math.Max(0.35, minIgniteArc) && targetAheadRad <= 1.05));

                double radToAlign = inAlignWindow
                    ? 0.0
                    : (targetAheadRad >= alignStartRad
                        ? (targetAheadRad - alignStartRad)
                        : ((targetAheadRad + 2.0 * Math.PI) - alignStartRad));
                double timeToAlignSec = Math.Max(0.0, radToAlign / omega);

                if (inAlignWindow)
                {
                    landDeorbitAlignActive = true;
                    if (landAutoOrbitalWarpActive)
                        ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
                    else
                        ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);

                    currentSteering = SteeringMode.Retrograde;
                    float alignAngVelAbs = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                    if (rocket.arrowkeys != null)
                    {
                        if (HasUsableRcs(rocket) && retroErr > 10.0f && alignAngVelAbs < 6.0f)
                        {
                            if (!rocket.arrowkeys.rcs.Value)
                                rocket.arrowkeys.rcs.Value = true;
                            landAutoEnabledRcs = true;
                        }
                        else if (retroErr <= 4.0f || alignAngVelAbs > 6.0f)
                        {
                            if (landAutoEnabledRcs && rocket.arrowkeys.rcs.Value)
                                rocket.arrowkeys.rcs.Value = false;
                            landAutoEnabledRcs = false;
                        }
                    }

                    bool alignedForDeorbit = retroErr <= 8.0f || targetAheadRad <= (igniteArcRad - 5.0 * (Math.PI / 180.0));
                    if (triggerIgnite && alignedForDeorbit)
                    {
                        landDeorbitBurnActive = true;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][Starship] DeorbitIgnite: Alt={altSeaLevel:0}m | Pe={pe:0}m | optPe={landStarshipOptDeorbitPe:0}m | targetAheadDeg={targetAheadRad * (180.0 / Math.PI):0.0}° | igniteArcDeg={igniteArcRad * (180.0 / Math.PI):0.0}° | probeArcDeg={probeTravelArcRad * (180.0 / Math.PI):0.0}° | retroErr={retroErr:0.0}°");
                        MsgDrawer.main.Log(Localization.T(
                            "Deorbit Burn dimulai (upstream Space Center)!",
                            "Deorbit Burn ignited (upstream of target)!"));
                    }
                    else if (CanUpdateDetailText())
                    {
                        double alignErrM = (probeTravelArcRad - targetAheadRad) * planetRadius;
                        CurrentDetailText = FormatBellyflopDebugText(
                            "DeorbitAlign", trueAGL, alignErrM, currentPitch, retroDeg, flipTriggerAlt, 0f);
                    }
                }
                else
                {
                    landDeorbitAlignActive = false;
                    // Keep RCS off before the alignment window so orbital Pe does not drift.
                    currentSteering = SteeringMode.Manual;
                    currentTurnOutput = 0f;
                    if (rocket.arrowkeys != null)
                    {
                        rocket.arrowkeys.turnAxis.Value = 0f;
                        rocket.arrowkeys.rcs.Value = false;
                    }
                    landAutoEnabledRcs = false;
                    StepStarshipTimewarpGuard(rocket, true);
                    if (CanUpdateDetailText())
                    {
                        double curW = SFS.World.WorldTime.main != null && !SFS.World.WorldTime.main.realtimePhysics.Value
                            ? SFS.World.WorldTime.main.timewarpSpeed
                            : 1.0;
                        CurrentDetailText = $"Orbit [Warp {curW:0}x] | T-Align:{timeToAlignSec:0}s | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)}";
                    }
                }
                return;
            }

            landDeorbitAlignActive = true;
            if (landAutoOrbitalWarpActive)
                ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
            else
                ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);

            currentSteering = SteeringMode.Retrograde;
            ManageAutoLandEntryRcs(rocket, retroErr, retroErr > 4.5f, retroErr > 10.0f);

            double targetOvershootMeters = hasAtmo ? -150.0 : 0.0;
            double trueOvershootMeters = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRad) * planetRadius
                : double.PositiveInfinity;
            double optPeTarget = landStarshipProbeValid
                ? landStarshipOptDeorbitPe
                : ComputePlanetDeorbitPeTarget(aeroProfile, planetRadius, atmoHeight);
            double hardMinDeorbitPe = hasAtmo
                ? Math.Max(-planetRadius * 0.18, Math.Min(optPeTarget - 12000.0, -atmoHeight * 0.60))
                : -planetRadius * 0.35;
            double vCirc = Math.Sqrt(Math.Max(1.0, g * r));
            double vTanAbs = Math.Abs(vH);

            bool capturedOnTarget = impactHitsSurface &&
                                    pe <= optPeTarget + 4000.0 &&
                                    targetAheadRad < Math.PI * 1.65 &&
                                    impactTravelArcRad < Math.PI * 1.65 &&
                                    trueOvershootMeters <= 250.0;
            bool optPeReached = (impactHitsSurface && pe <= optPeTarget) ||
                                (pe <= optPeTarget - 2000.0);
            bool undershootStop = impactHitsSurface &&
                                  pe <= Math.Max(optPeTarget + 2500.0, 0.0) &&
                                  targetAheadRad < Math.PI * 1.65 &&
                                  impactTravelArcRad < Math.PI * 1.65 &&
                                  trueOvershootMeters < -400.0;
            bool peFloorStop = pe <= hardMinDeorbitPe;
            bool speedFloorStop = vTanAbs <= vCirc * 0.55;
            bool retroFlipped = (vTanAbs < 100.0 || retroErr > 45.0f) && pe < atmoHeight * 0.5;
            if (capturedOnTarget || optPeReached || undershootStop || peFloorStop || speedFloorStop || retroFlipped)
            {
                landStarshipDeorbitAlignLatched = false;
                ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipDeorbitEnd", tiltDeg: currentPitch);
                if (rocket != null && rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null))
                    rocket.throttle.throttleOn.Value = false;
                if (rocket != null && rocket.arrowkeys != null && landAutoEnabledRcs)
                    rocket.arrowkeys.rcs.Value = false;
                landAutoEnabledRcs = false;
                landAutoOrbitalWarpActive = false;
                landAutoPhysWarpActive = false;
                landDeorbitBurnActive = false;
                landDeorbitAlignActive = false;
                landBellyDeorbitDone = true;
                landPhase = altSeaLevel > reentryAlignAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                landStarshipPitchSlewVel = 0f;
                smoothedAutoLandBellyTrimDeg = 0.0;
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = currentPitch;
                nextDetailTextTime = 0f;
                string deorbitExitReason = capturedOnTarget
                    ? "capturedOnTarget"
                    : (optPeReached ? "optPeReached"
                    : (undershootStop ? "undershootStop"
                    : (peFloorStop ? "peFloorStop"
                    : (speedFloorStop ? "speedFloorStop" : "retroFlipped"))));
                LogStarshipDeorbitExit(deorbitExitReason, altSeaLevel, ap, pe, predictedError, trueOvershootMeters, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
                MsgDrawer.main.Log(Localization.T(
                    $"Deorbit selesai! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}",
                    $"Deorbit complete! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}"));
                return;
            }

            if (effectiveMaxAccel <= 0.01 || retroErr >= 38.0f)
                landStarshipDeorbitAlignLatched = false;
            else if (retroErr <= 12.0f)
                landStarshipDeorbitAlignLatched = true;

            float deorbitThr = 0f;
            if (landStarshipDeorbitAlignLatched && effectiveMaxAccel > 0.01)
            {
                double remPe = Math.Max(0.0, pe - optPeTarget);
                double peSpan = Math.Max(6000.0, atmoHeight * 0.60);
                double remOvershoot = impactHitsSurface ? (trueOvershootMeters - targetOvershootMeters) : double.PositiveInfinity;
                double taperSpan = Math.Max(4000.0, planetRadius * 0.12);
                if (!impactHitsSurface || (remPe > peSpan && remOvershoot > taperSpan))
                {
                    deorbitThr = 1.0f;
                }
                else
                {
                    float peT = Mathf.Clamp01((float)(remPe / peSpan));
                    float ovT = double.IsInfinity(remOvershoot) ? 1.0f : Mathf.Clamp01((float)(remOvershoot / taperSpan));
                    deorbitThr = Mathf.Lerp(0.15f, 1.0f, Math.Min(peT, ovT));
                }

                if (hasAtmo && pe < hardMinDeorbitPe + 8000.0)
                {
                    float peFloorCap = Mathf.Clamp((float)((pe - hardMinDeorbitPe) / 8000.0), 0.15f, 0.45f);
                    deorbitThr = Mathf.Min(deorbitThr, peFloorCap);
                }

                if (retroErr > 12.0f)
                    deorbitThr *= Mathf.Lerp(1f, 0.35f, Mathf.Clamp01((retroErr - 12.0f) / 26.0f));

                deorbitThr = Mathf.Clamp(deorbitThr, 0.15f, 1.0f);
            }
            ApplyAutoLandThrottle(rocket, deorbitThr, bypassDwell: !landStarshipDeorbitAlignLatched, reason: "starshipDeorbitBurn", tiltDeg: currentPitch);

            if (CanUpdateDetailText())
            {
                double dispErr = impactHitsSurface ? (trueOvershootMeters - targetOvershootMeters) : predictedError;
                CurrentDetailText = FormatBellyflopDebugText(
                    "Deorbit", trueAGL, dispErr, currentPitch, retroDeg, flipTriggerAlt, deorbitThr);
            }
        }

        float ComputeStarshipHoverThrottle(
            double trueAGL,
            double vV,
            double vTargetVert,
            double aCurveFeedForward,
            double g,
            double effectiveMaxAccel,
            float currentPitch,
            float cmdPitch,
            float fdt,
            bool allowHoverHold = false,
            bool keepHorizontalBrakeLit = false,
            bool finalBurnCommitted = false,
            float minIdleThr = 0f)
        {
            if (effectiveMaxAccel <= 0.01)
            {
                landSmoothedThrottle = 0f;
                landVertDerivSeeded = false;
                return 0f;
            }

            float pitchAbs = Mathf.Abs(currentPitch);
            float attErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
            double hardAscentCut = allowHoverHold ? 0.6 : (keepHorizontalBrakeLit ? 4.0 : 0.25);
            if (!finalBurnCommitted && (pitchAbs > 60.0f || attErr > 60.0f || (vV > hardAscentCut && trueAGL > 1.5)))
            {
                landSmoothedThrottle = 0f;
                landVertDerivSeeded = false;
                return 0f;
            }

            double vErr = vTargetVert - vV;
            if (!landVertDerivSeeded)
            {
                landPrevVertVelErr = vErr;
                landFilteredVertErrDot = 0.0;
                landVertDerivSeeded = true;
            }
            else
            {
                double rawErrDot = (vErr - landPrevVertVelErr) / Math.Max(0.002, (double)fdt);
                rawErrDot = Math.Max(-40.0, Math.Min(40.0, rawErrDot));
                landFilteredVertErrDot = landFilteredVertErrDot * 0.72 + rawErrDot * 0.28;
                landPrevVertVelErr = vErr;
            }

            double aFf = Math.Max(0.0, g + Math.Max(0.0, aCurveFeedForward));
            double gGainScale = Math.Sqrt(Math.Max(0.45, Math.Min(1.25, g / 9.8)));
            double kP = (vErr > 1.5 ? 2.15 : 1.80) * gGainScale;
            double kD = (vErr > 1.5 ? 0.35 : 0.30) * gGainScale;
            double deltaAccel = kP * vErr + kD * landFilteredVertErrDot;
            double desiredVertAccel = aFf + deltaAccel;

            if (!allowHoverHold && vV > -0.6 && trueAGL > 2.5)
                desiredVertAccel = Math.Min(desiredVertAccel, g * (finalBurnCommitted ? 0.20 : 0.55));
            else if (allowHoverHold && vV > Math.Max(0.2, vTargetVert + 0.5) && trueAGL > 2.5)
                desiredVertAccel = Math.Min(desiredVertAccel, g * (finalBurnCommitted ? 0.25 : 0.70));

            double cosTilt = Math.Max(0.45, Math.Cos(pitchAbs * Math.PI / 180.0));
            float rawThr = desiredVertAccel <= 0.0
                ? 0f
                : Mathf.Clamp01((float)(desiredVertAccel / (cosTilt * effectiveMaxAccel)));

            if (trueAGL <= 1.2 && vV >= -0.35 && Math.Abs(vTargetVert) > 0.2)
                rawThr = Mathf.Min(rawThr, (float)(0.85 * g / (cosTilt * effectiveMaxAccel)));

            if (finalBurnCommitted && minIdleThr > 0f)
                rawThr = Mathf.Clamp(rawThr, minIdleThr, 1.0f);

            float throttleSlewMult = Math.Abs(vErr) < 4.0 ? 1.15f : 1.45f;
            landSmoothedThrottle = Mathf.MoveTowards(
                landSmoothedThrottle,
                rawThr,
                AutoLandTuning.ThrottleSlewPerSec * throttleSlewMult * fdt);
            if (finalBurnCommitted && minIdleThr > 0f)
                landSmoothedThrottle = Mathf.Clamp(landSmoothedThrottle, minIdleThr, 1.0f);
            return landSmoothedThrottle;
        }

        static void ComputeStarship2DLandingGuidance(
            double trueAGL,
            double vX,
            double vY,
            double xErrToPad,
            double g,
            double effectiveMaxAccel,
            double starshipTerminalAlt,
            double touchdownSpeed,
            bool guideToPad,
            bool forceDescend,
            out float cmdTiltDeg,
            out float thrCmd2D,
            out double vTargetVertOut,
            out double ffCurveOut)
        {
            double aMax = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double aNet = Math.Max(0.5, aMax - g);
            double aDecelTarget = Math.Max(0.5, Math.Min(aNet * 0.72, Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0)));
            double hRem = Math.Max(0.0, trueAGL - 15.0);
            double vTermEnd = Math.Max(1.0, Math.Min(6.5, touchdownSpeed * 2.0));
            double vDown = Math.Max(0.0, -vY);

            double vYDes = -Math.Sqrt(vTermEnd * vTermEnd + 2.0 * aDecelTarget * hRem);
            if (forceDescend || trueAGL > 10.0)
                vYDes = Math.Min(vYDes, -Math.Max(1.0, touchdownSpeed));
            vTargetVertOut = vYDes;

            double ffBlend = Mathf.Clamp01((float)((vDown - (Math.Abs(vYDes) - 4.0)) / 4.0));
            ffCurveOut = aDecelTarget * ffBlend;

            double tGoVert = Math.Max(1.5, Math.Sqrt(2.0 * Math.Max(10.0, trueAGL) / Math.Max(1.0, aDecelTarget)));
            double tauY = Math.Max(1.6, Math.Min(4.0, tGoVert * 0.45));
            double aYCmd = g + Math.Max(0.0, (vYDes - vY) / tauY);
            if (vY >= -1.0 && trueAGL > 2.5)
                aYCmd = Math.Min(aYCmd, g * 0.55);
            aYCmd = Math.Max(Math.Max(0.15 * g, 0.4), aYCmd);

            double tauTilt = Math.Max(1.5, Math.Min(3.5, Math.Max(120.0, trueAGL) / Math.Max(25.0, vDown + 15.0)));
            double aYTiltRef = Math.Max(aYCmd, g + vDown / tauTilt);

            double aXBrake = -vX / tauTilt;
            float baseRetroTilt = (float)(Math.Atan2(aXBrake, aYTiltRef) * (180.0 / Math.PI));

            double aXForThr = aXBrake;
            float rawTilt = baseRetroTilt;
            bool allowPadBias = guideToPad &&
                                Math.Abs(xErrToPad) <= 2500.0 &&
                                Math.Abs(vX) <= 120.0 &&
                                trueAGL >= 60.0;
            if (allowPadBias)
            {
                double vXPad = Math.Max(-25.0, Math.Min(25.0, xErrToPad * 0.08));
                double aXBiased = (vXPad - vX) / tauTilt;
                float biasedTilt = (float)(Math.Atan2(aXBiased, aYTiltRef) * (180.0 / Math.PI));
                rawTilt = baseRetroTilt + Mathf.Clamp(Mathf.DeltaAngle(baseRetroTilt, biasedTilt), -15.0f, 15.0f);
                aXForThr = aYTiltRef * Math.Tan(Math.Max(-70.0, Math.Min(70.0, (double)rawTilt)) * (Math.PI / 180.0));
            }

            float maxTiltDeg;
            if (Math.Abs(vX) > 40.0 && trueAGL > 250.0)
                maxTiltDeg = 65.0f;
            else if (Math.Abs(vX) > 15.0 && trueAGL > 120.0)
                maxTiltDeg = Mathf.Lerp(35.0f, 65.0f, SmoothStep01(15.0f, 40.0f, (float)Math.Abs(vX)));
            else if (trueAGL > starshipTerminalAlt)
                maxTiltDeg = Mathf.Lerp(15.0f, 35.0f, SmoothStep01((float)starshipTerminalAlt, 250.0f, (float)trueAGL));
            else
                maxTiltDeg = Mathf.Lerp(4.0f, 15.0f, SmoothStep01(6.0f, (float)starshipTerminalAlt, (float)trueAGL));

            cmdTiltDeg = Mathf.Clamp(rawTilt, -maxTiltDeg, maxTiltDeg);
            double aMag = Math.Sqrt(aXForThr * aXForThr + aYCmd * aYCmd);
            thrCmd2D = Mathf.Clamp01((float)(aMag / aMax));
        }

        void StepStarshipBellyflopPhysics(Rocket rocket)
        {
            if (rocket == null)
                return;

            if (!IsPlayerFocusedRocket(rocket) &&
                (rocket.rb2d == null || (rocket.physics != null && !rocket.physics.PhysicsMode)))
            {
                StepUnloadedBackgroundStarshipWatchdog(rocket);
                return;
            }
            if (wasUnloadedBackgroundRails)
                OnReloadedFromBackgroundRails(rocket);

            if (!landPhaseInitialized)
            {
                landAutoPhysWarpActive = false;
                if (landLastFlipTriggerAlt < 850.0 || landLastFlipTriggerAlt > 1500.0)
                    landLastFlipTriggerAlt = 1050.0;
            }

            if (landPhase != LandingPhase.BellyflopCoast && landPhase != LandingPhase.BellyflopGlide)
                landCoastWarpDropped = false;

            if (!TryGetLivePlanetaryKinematics(rocket, out SFS.WorldBase.Planet planet, out Double2 pos, out Double2 vel, out Double2 upD, out Double2 rightD))
            {
                ResetAutoLandState();
                return;
            }

            RefreshActiveWaypointTargetAndWatchdog(rocket);

            RefreshLandingComponentCache(rocket);

            double r = pos.magnitude;
            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - rocket.location.Value.Height);
            double g = planet != null
                ? planet.GetGravity(r)
                : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01)
                g = 9.8;

            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double surfaceHeight = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, rocketAngleRad) : 0.0;
            double targetSurfHeight = landTargetTerrainHeight;

            double altSeaLevel = r - planetRadius;
            double comAboveLocalTerrain = altSeaLevel - surfaceHeight;

            double deltaPhi = SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - landTargetAngleRad);
            double signedDistToTarget = deltaPhi * planetRadius;

            double padRadius = planetRadius + targetSurfHeight;
            Double2 padPos = new Double2(padRadius * Math.Cos(landTargetAngleRad), padRadius * Math.Sin(landTargetAngleRad));
            double xErrToPad = Math.Abs(deltaPhi) < 0.25
                ? Double2.Dot(new Double2(padPos.x - pos.x, padPos.y - pos.y), rightD)
                : signedDistToTarget;
            landLastPadErrMeters = xErrToPad;
            double vX = Double2.Dot(vel, rightD);
            double vY = Double2.Dot(vel, upD);
            bool isObjectPad = activeLandingWaypoint != null &&
                               activeLandingWaypoint.Kind == LandingWaypointKind.SurfaceObjectPad;
            double padVx = isObjectPad ? Double2.Dot(activeLandingWaypoint.PadGlobalVel, rightD) : 0.0;
            double padVy = isObjectPad ? Double2.Dot(activeLandingWaypoint.PadGlobalVel, upD) : 0.0;
            double vXRel = vX - padVx;
            double vYRel = vY - padVy;
            const double starshipTerminalAlt = 45.0;

            double deckRefDist = (activeLandingWaypoint != null &&
                                  activeLandingWaypoint.Kind == LandingWaypointKind.SurfaceObjectPad &&
                                  targetSurfHeight > surfaceHeight)
                ? 250.0
                : 20.0;
            double comAboveRef = Math.Abs(signedDistToTarget) < deckRefDist
                ? Math.Min(comAboveLocalTerrain, altSeaLevel - targetSurfHeight)
                : comAboveLocalTerrain;

            Vector2 localUp = upD.ToVector2;
            Vector2 velF = vel.ToVector2;
            double vV = vY;
            double vH = vX;
            double vDown = Math.Max(0.0, -vV);
            double totalSpeed = vel.magnitude;

            Vector2 thrustAxis = GetRocketThrustAxis(rocket);
            float currentPitch = Vector2.SignedAngle(thrustAxis, localUp);

            double lowestOffset = ComputeLowestPointOffset(rocket, localUp, comAboveRef);
            double trueAGL = Math.Max(0.0, comAboveRef - lowestOffset);

            float fdt = Mathf.Max(0.002f, Time.fixedDeltaTime);
            if (!landDerivInitialized)
            {
                landPrevVh = vH;
                landFilteredVhDot = 0.0;
                landPrevVertVelErr = 0.0;
                landFilteredVertErrDot = 0.0;
                landVertDerivSeeded = false;
                landDerivInitialized = true;
            }
            else
            {
                double rawVhDot = (vH - landPrevVh) / fdt;
                landFilteredVhDot = landFilteredVhDot * 0.75 + rawVhDot * 0.25;
                landPrevVh = vH;
            }

            if (!IsOnRailsTimewarp() && fdt <= 0.1f && rocket.rb2d != null)
            {
                float curAngVel = rocket.rb2d.angularVelocity;
                if (landAngVelSeeded && Mathf.Abs(currentTurnOutput) >= 0.45f)
                {
                    if (Mathf.Abs(curAngVel) > 1.5f)
                    {
                        float estRate = Mathf.Clamp(Mathf.Abs(curAngVel) / Mathf.Abs(currentTurnOutput), 3.0f, 35.0f);
                        landObservedTurnRateDeg = Mathf.Lerp(landObservedTurnRateDeg, estRate, 0.18f);
                    }

                    if (Mathf.Abs(curAngVel) > Mathf.Abs(landPrevAngVel) + 0.05f)
                    {
                        float rawAngAcc = Mathf.Abs(curAngVel - landPrevAngVel) / fdt;
                        float estAlpha = Mathf.Clamp(rawAngAcc / Mathf.Abs(currentTurnOutput), 1.5f, 80.0f);
                        landObservedAngAccelDeg = Mathf.Lerp(landObservedAngAccelDeg, estAlpha, 0.18f);
                    }
                }
                landPrevAngVel = curAngVel;
                landAngVelSeeded = true;
            }
            else
            {
                landAngVelSeeded = false;
            }

            MaintainLandingLegAnimation(rocket);

            ComputeActiveEnginePhysics(
                rocket, thrustAxis,
                out double activeMaxThrustForce, out double activeMaxAccel,
                out double activeMaxMassFlow, out _,
                out double liveMass, out double availableFuelMass,
                out int activeEngineCount, out bool hasDisabledEngines);

            if (landPrevActiveEngineCount >= 0 &&
                (activeEngineCount != landPrevActiveEngineCount ||
                 (landPrevActiveThrust > 1.0 && Math.Abs(activeMaxThrustForce - landPrevActiveThrust) / landPrevActiveThrust > 0.12)))
            {
                if (activeMaxThrustForce > 1e-4 && landPrevActiveThrust > 1e-4)
                    landSmoothedThrottle = Mathf.Clamp01((float)(landSmoothedThrottle * (landPrevActiveThrust / activeMaxThrustForce)));
                landVertDerivSeeded = false;
            }
            landPrevActiveEngineCount = activeEngineCount;
            landPrevActiveThrust = activeMaxThrustForce;

            double maxSuccessSpeed = Math.Max((double)landTouchdownSpeed * 2.5, 6.0);
            const float maxSuccessTiltDeg = 12.0f;
            const float failImpactTiltDeg = 20.0f;

            if (activeMaxAccel <= 0.01 && !hasDisabledEngines &&
                (activeEngineCount == 0 ? GetRocketFuelPercent(rocket, false) <= 0.05f : GetRocketFuelPercent(rocket, true) <= 0.05f))
            {
                landAbortedByFailure = !(IsRocketOnSurface(rocket) && Mathf.Abs(currentPitch) <= maxSuccessTiltDeg && totalSpeed <= maxSuccessSpeed);
                AbortAutoLandCutoff(
                    rocket,
                    "Fuel Empty Cutoff | Thr: 0%",
                    Localization.T("Auto-Land: Bahan bakar habis, mesin dimatikan.", "Auto-Land: Out of fuel, engines cut off."));
                return;
            }

            double effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
            double planMaxThrust = activeMaxThrustForce;
            double planMaxAccel = effectiveMaxAccel;
            double planMaxMdot = activeMaxMassFlow;
            if (activeEngineCount == 0 || planMaxAccel <= 0.01)
            {
                ComputePotentialEnginePhysics(
                    rocket, thrustAxis, liveMass,
                    out double potThrust, out double potAccel, out double potMdot, out int potCount);
                if (potCount > 0 && potAccel > planMaxAccel)
                {
                    planMaxThrust = potThrust;
                    planMaxAccel = potAccel;
                    planMaxMdot = potMdot;
                }
            }
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            double planTwr = planMaxAccel / Math.Max(0.1, g);
            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            ComputeAdaptivePhaseAltitudes(
                planTwr, g, vDown, effAngAccelDeg, effMaxRateDeg,
                out double adaptiveFlareAlt, out _, out double adaptiveTerminalAlt,
                out _, out _, out double adaptiveIgnBufferAlt,
                out _, out double adaptiveTipOverAlt, out _);

            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;

            bool extremeTiltNearSurface = (onSurface || (trueAGL <= Math.Max(4.0, adaptiveTipOverAlt) && Math.Abs(vV) < 2.5)) &&
                                          !(landPhase == LandingPhase.BellyflopFlip && !onSurface) &&
                                          Mathf.Abs(currentPitch) > failImpactTiltDeg;
            bool unrecoverableRollover = trueAGL < 1.5 && (onSurface || Math.Abs(vV) < 2.0) && Mathf.Abs(currentPitch) > 75f;
            if (extremeTiltNearSurface || unrecoverableRollover)
            {
                landAbortedByFailure = true;
                AbortAutoLandCutoff(
                    rocket,
                    $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                    Localization.T(
                        $"Auto-Land GAGAL: Starship menyentuh permukaan miring ({Mathf.Abs(currentPitch):0.#}°).",
                        $"Auto-Land FAILED: Starship impacted or tipped over near surface ({Mathf.Abs(currentPitch):0.#}°)."));
                return;
            }

            if ((landPhase == LandingPhase.LandingBurn ||
                 landPhase == LandingPhase.TerminalAlignment ||
                 landPhase == LandingPhase.TouchdownSettle) &&
                trueAGL <= Math.Max(0.80, AutoLandTuning.TouchdownAglThreshold + 0.15) &&
                vV <= 0.5 &&
                IsRemoteBeyondTerrainCollider(rocket, 1800.0))
            {
                bool remoteSafe = Mathf.Abs(currentPitch) <= 15f &&
                                  Math.Abs(vV) <= Math.Max((double)landTouchdownSpeed + 2.5, 5.5) &&
                                  Math.Abs(vH) <= 3.5;
                if (remoteSafe)
                {
                    double snapR = planetRadius + surfaceHeight + lowestOffset + 0.05;
                    Double2 snapPos = upD * snapR;
                    if (rocket.rb2d != null)
                    {
                        rocket.rb2d.position += (snapPos - pos).ToVector2;
                        rocket.rb2d.linearVelocity = Vector2.zero;
                        rocket.rb2d.angularVelocity = 0f;
                    }
                    if (rocket.location != null)
                    {
                        if (!object.ReferenceEquals(rocket.location.position, null))
                            rocket.location.position.Value = snapPos;
                        if (!object.ReferenceEquals(rocket.location.velocity, null))
                            rocket.location.velocity.Value = Double2.zero;
                    }
                    remoteTouchdownLocked = true;
                    if (rocket.physics != null && planet != null)
                    {
                        try { rocket.physics.SetLocationAndState(new Location(planet, snapPos, Double2.zero), false); } catch { }
                    }
                    CompleteTouchdown(rocket);
                    MultiRocketPhysicsPatch.RefreshLoaderVanillaState(rocket);
                }
                else
                {
                    landAbortedByFailure = true;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Remote Impact | Tilt:{Mathf.Abs(currentPitch):0.#}° V:{Math.Abs(vV):0.#} H:{Math.Abs(vH):0.#}",
                        Localization.T(
                            $"Auto-Land GAGAL: Pendaratan jarak jauh keras/miring ({Mathf.Abs(currentPitch):0.#}°, V:{Math.Abs(vV):0.#} m/s, H:{Math.Abs(vH):0.#} m/s)!",
                            $"Auto-Land FAILED: Hard or tilted remote landing ({Mathf.Abs(currentPitch):0.#}°, V:{Math.Abs(vV):0.#} m/s, H:{Math.Abs(vH):0.#} m/s)!"));
                }
                return;
            }

            if (landPhase == LandingPhase.OrbitalDeorbit)
            {
                landPhysicalRestTimer = 0f;
            }
            else if (landPhase != LandingPhase.TouchdownSettle)
            {
                double tdVertLimit = Math.Max(AutoLandTuning.TouchdownMaxVertSpeed, (double)landTouchdownSpeed + 1.2);
                bool physicalContact = HasPhysicalLandingContact(
                    rocket,
                    isObjectPad,
                    isObjectPad ? activeLandingWaypoint.TargetPadRocket : null,
                    trueAGL,
                    isObjectPad ? vYRel : vV,
                    fdt,
                    out bool touchedTargetPad);
                double vxCheck = isObjectPad ? vXRel : vH;
                double vyCheck = isObjectPad ? vYRel : vV;
                bool hardOrTiltedGroundImpact = physicalContact &&
                                                (Mathf.Abs(currentPitch) > failImpactTiltDeg ||
                                                 Math.Abs(vxCheck) > 6.5 ||
                                                 Math.Abs(vyCheck) > Math.Max(6.5, tdVertLimit * 2.2));
                bool waterSplashdown = onWater && trueAGL <= 12.0 && !touchedTargetPad;

                if (waterSplashdown)
                {
                    if (Mathf.Abs(currentPitch) > failImpactTiltDeg || totalSpeed > maxSuccessSpeed * 1.5)
                    {
                        landAbortedByFailure = true;
                        AbortAutoLandCutoff(
                            rocket,
                            $"Splashdown Fail | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                            Localization.T(
                                $"Auto-Land GAGAL: Starship menghantam air miring/cepat ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!",
                                $"Auto-Land FAILED: Hard or tilted splashdown ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!"));
                    }
                    else
                    {
                        CompleteTouchdown(rocket);
                    }
                    return;
                }

                if (hardOrTiltedGroundImpact)
                {
                    landAbortedByFailure = true;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"Auto-Land GAGAL: Starship menyentuh tanah dalam posisi miring/cepat ({Mathf.Abs(currentPitch):0.#}°, H:{vxCheck:0.#} m/s)!",
                            $"Auto-Land FAILED: Starship impacted sideways/hard ({Mathf.Abs(currentPitch):0.#}°, H:{vxCheck:0.#} m/s)!"));
                    return;
                }

                if (physicalContact)
                {
                    Debug.Log($"[SFSFlightProgram][Starship] PhysicalContact: Pad={xErrToPad:0.00}m | AGL={trueAGL:0.00}m | vRel=({vXRel:0.00},{vYRel:0.00}) | Tilt={currentPitch:0.#}° | TouchedPad={touchedTargetPad}");
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipPhysicalContact", tiltDeg: currentPitch);
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    starshipFinalBurnCommitted = false;
                    landFinalBurnCommitted = false;
                    landPhase = LandingPhase.TouchdownSettle;
                    landSettleTimer = 0f;
                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = 0f;
                    nextDetailTextTime = 0f;
                }
            }

            if (activeMaxAccel <= 0.01 && !landWarnedNoThrust && landPhase != LandingPhase.TouchdownSettle)
            {
                landWarnedNoThrust = true;
                MsgDrawer.main.Log(Localization.T(
                    hasDisabledEngines
                        ? "Auto-Land: Tidak ada mesin aktif (nyalakan/stage mesin)!"
                        : "Auto-Land: Tidak ada mesin aktif atau bahan bakar habis!",
                    hasDisabledEngines
                        ? "Auto-Land: No active engine enabled!"
                        : "Auto-Land: No active engine or out of fuel!"));
            }

            if (effectiveMaxAccel > 0.01 && twr < AutoLandTuning.LowTwrWarningThreshold && !landWarnedLowTwr && landPhase != LandingPhase.TouchdownSettle)
            {
                landWarnedLowTwr = true;
                MsgDrawer.main.Log(Localization.T(
                    $"Auto-Land: TWR rendah ({twr:0.00}), menyalakan mesin lebih awal.",
                    $"Auto-Land: Low TWR ({twr:0.00}), igniting early."));
            }

            float twrBlend = Mathf.Clamp01((float)((planTwr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;

            const double expectedHoverslamCos = 0.906;
            double curveCos = landPhase == LandingPhase.TerminalAlignment ? 1.0 : expectedHoverslamCos;
            double accelForPlan = planMaxAccel > 0.01 ? planMaxAccel : Math.Max(g * 1.35, 13.0);
            double thrustForPlan = planMaxThrust > 0.01 ? planMaxThrust : accelForPlan * liveMass;
            double mdotForPlan = planMaxThrust > 0.01 ? planMaxMdot : 0.0;
            double minFinalMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - landTouchdownSpeed), landTouchdownSpeed, g,
                liveMass, minFinalMass, thrustForPlan * nominalThrottle * curveCos,
                mdotForPlan * nominalThrottle, maxCurveDecel,
                out _, out _, out _);

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out double ap, out double pe);
            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out double reentryAlignAlt);

            double liveAtmoDensity = (hasAtmo && planet != null && altSeaLevel < atmoHeight)
                ? planet.GetAtmosphericDensity(Math.Max(0.0, altSeaLevel))
                : 0.0;
            double liveDynPressure = liveAtmoDensity * totalSpeed * totalSpeed;

            bool throttleOff = rocket.throttle == null || !rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value <= 0.005f;
            if (throttleOff && !onSurface && !onWater && !IsOnRailsTimewarp() && !wasInTimewarp && !rcsThrustActive && fdt <= 0.08f &&
                landPhase == LandingPhase.BellyflopGlide &&
                hasAtmo && IsAtmosphericDragEnabled() && liveAtmoDensity > 1e-5 &&
                liveDynPressure >= 8.0 && totalSpeed > 25.0)
            {
                landUnpoweredAtmoTimer += fdt;
                float aoaOffset = velF.sqrMagnitude > 1f
                    ? Mathf.Abs(Vector2.Angle(thrustAxis, -velF.normalized) - 90f)
                    : 90f;
                float angVelDeg = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 99f;
                if (landPrevVelSeeded && landUnpoweredAtmoTimer >= 0.60f &&
                    aoaOffset <= AutoLandTuning.BellyflopCalibMaxOffBroadsideDeg && angVelDeg <= 10.0f)
                {
                    Double2 aObs = new Double2((vel.x - landPrevVelD.x) / fdt, (vel.y - landPrevVelD.y) / fdt);
                    Double2 aNonGrav = new Double2(aObs.x + upD.x * g, aObs.y + upD.y * g);
                    double aDragMeasured = -(aNonGrav.x * vel.x + aNonGrav.y * vel.y) / totalSpeed;
                    double rawModelDragFactor = GetStarshipBellyDragFactor(false);
                    double aDragModel = (rawModelDragFactor / liveMass) * liveAtmoDensity * totalSpeed * totalSpeed;
                    if (aDragModel >= AutoLandTuning.DragCalibMinModelAccel &&
                        aDragMeasured > 0.20 &&
                        aDragMeasured < aDragModel * 2.5)
                    {
                        double rawRatio = Math.Max(AutoLandTuning.BellyflopDragScaleMin, Math.Min(AutoLandTuning.BellyflopDragScaleMax, aDragMeasured / aDragModel));
                        double alpha = Math.Max(0.005, Math.Min(0.12, fdt / AutoLandTuning.DragCalibFilterTauSec));
                        landDragScaleFactor = Math.Max(
                            AutoLandTuning.BellyflopDragScaleMin,
                            Math.Min(AutoLandTuning.BellyflopDragScaleMax, landDragScaleFactor + (rawRatio - landDragScaleFactor) * alpha));
                    }
                }
                landPrevVelD = vel;
                landPrevVelSeeded = true;
            }
            else
            {
                landPrevVelSeeded = false;
                landUnpoweredAtmoTimer = 0f;
            }

            double starshipBellyDrag = GetStarshipBellyDragFactor(true);
            double postFlipTailDrag = GetStarshipTailDragFactor(true);
            PlanetAeroProfile aeroProfile = ComputePlanetAeroProfile(planet, liveMass, starshipBellyDrag, planMaxAccel);
            landDiagTrueAgl = trueAGL;
            landDiagVy = vY;
            EvaluateReentryHeating(planet, pos, vel, out float liveAeroTemp, out float minHeatVel);
            ReadRocketThermalState(rocket, out _, out float maxPartHeatRatio);
            landDiagHeatPct = maxPartHeatRatio * 100f;

            if (aeroProfile.IsAirless)
            {
                landEffectiveMode = AutoLandMode.Normal;
                landPhaseInitialized = false;
                starshipFinalBurnCommitted = false;
                landFinalBurnCommitted = false;
                if (!landVacuumFallbackLogged)
                {
                    landVacuumFallbackLogged = true;
                    Debug.Log($"[SFSFlightProgram][Starship] Airless body detected ({aeroProfile.BodyName}, atmoH={aeroProfile.AtmoHeight:0}m, rho0={aeroProfile.RhoSurface:0.####}) -> routing to vacuum powered descent.");
                    SafeMsgLog(Localization.T(
                        "Bellyflop butuh atmosfer -> otomatis pakai Normal Landing.",
                        "Bellyflop needs atmosphere -> auto-switched to Normal Landing."));
                }
                StepBoosterAutoLandPhysics(rocket);
                return;
            }

            ComputeBellyflopDynamicTransition(
                planet, hasAtmo, atmoHeight, targetSurfHeight, g, liveMass, minHeatVel,
                out double bellyUpperAtmoAlt, out double vTermBelly, out double vSubsonicRef);
            if (aeroProfile.VTermBelly > 1.0 && aeroProfile.VTermBelly < 1000.0)
                vTermBelly = Math.Max(vTermBelly, aeroProfile.VTermBelly);
            double baseFlipAlt = ComputeBellyflopFlipTriggerAlt(
                planet, hasAtmo, atmoHeight, altSeaLevel, vTermBelly, adaptiveTerminalAlt,
                vDown, vH, g, liveMass, minFinalMass, thrustForPlan, mdotForPlan,
                liveAtmoDensity, starshipBellyDrag, currentPitch, effAngAccelDeg, effMaxRateDeg,
                adaptiveIgnBufferAlt, adaptiveFlareAlt);
            ComputeDynamicFlipAndBurnAlt(
                vX, vY, g, planMaxAccel, effAngAccelDeg, effMaxRateDeg, aeroProfile,
                out double hDownStop, out double hBurnPhysics, out double hFlipPhysics);
            double minVertFlipAlt = hDownStop + vDown * 4.5 + 140.0;
            double flipTriggerAlt = aeroProfile.IsThinAtmosphere
                ? Math.Max(baseFlipAlt, hFlipPhysics)
                : Math.Max(baseFlipAlt, Math.Max(hFlipPhysics, minVertFlipAlt));
            landLastFlipTriggerAlt = flipTriggerAlt;

            bool impactHitsSurface = true;
            double impactAngleRad = rocketAngleRad;
            double impactTravelArcRad = 0.0;
            double predictedError = signedDistToTarget;
            if (!landPhaseInitialized ||
                landPhase == LandingPhase.OrbitalDeorbit ||
                landPhase == LandingPhase.BellyflopCoast ||
                landPhase == LandingPhase.BellyflopGlide)
            {
                bool needBallisticRecompute = !landBallisticCacheValid ||
                                              !landPhaseInitialized ||
                                              landPhase != landLastBallisticPhase ||
                                              (landPhase == LandingPhase.OrbitalDeorbit && landDeorbitBurnActive) ||
                                              (Time.fixedTime - landLastPredGameTime >= 0.10f);
                if (needBallisticRecompute)
                {
                    double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
                    impactHitsSurface = PredictBallisticImpactWithArcAndFlipVel(
                        planet, pos, vel, planetRadius, targetSurfHeight,
                        liveMass, starshipBellyDrag, postFlipTailDrag, hasAtmo, atmoHeight, minHeatVel,
                        flipTriggerAlt, travelAngleSign,
                        out impactAngleRad, out impactTravelArcRad, out _, out _, out _,
                        out double predVxFlip, out double predVyFlip,
                        planMaxThrust, planMaxMdot, minFinalMass,
                        false, 0.0, false);
                    landLastPredVxAtFlip = predVxFlip;
                    landLastPredVyAtFlip = predVyFlip;

                    predictedError = impactHitsSurface
                        ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - landTargetAngleRad) * planetRadius
                        : signedDistToTarget;

                    if (!landPredErrDerivSeeded)
                    {
                        landPrevPredErr = predictedError;
                        landFilteredPredErrDot = 0.0;
                        landPredErrDerivSeeded = true;
                    }
                    else
                    {
                        double dtPred = Math.Max((double)fdt, (double)(Time.fixedTime - landLastPredGameTime));
                        double rawErrDot = (predictedError - landPrevPredErr) / dtPred;
                        landFilteredPredErrDot = landFilteredPredErrDot * 0.80 + rawErrDot * 0.20;
                        landPrevPredErr = predictedError;
                    }

                    landCachedImpactHits = impactHitsSurface;
                    landCachedImpactAngleRad = impactAngleRad;
                    landCachedImpactTravelArcRad = impactTravelArcRad;
                    landCachedPredErr = predictedError;
                    landLastBallisticTime = Time.unscaledTime;
                    landLastPredGameTime = Time.fixedTime;
                    landLastBallisticPhase = landPhase;
                    landBallisticCacheValid = true;
                }
                else
                {
                    impactHitsSurface = landCachedImpactHits;
                    impactAngleRad = landCachedImpactAngleRad;
                    impactTravelArcRad = landCachedImpactTravelArcRad;
                    predictedError = landCachedPredErr;
                }
            }
            else if (!landPredErrDerivSeeded)
            {
                landPrevPredErr = predictedError;
                landFilteredPredErrDot = 0.0;
                landPredErrDerivSeeded = true;
            }

            if (vV > 0.0)
                landHasPassedApoapsis = false;
            else if (vV <= -AutoLandTuning.EntryMinDescentSpeed)
                landHasPassedApoapsis = true;

            bool bellyReadyForFlip = !hasAtmo ||
                                     trueAGL <= flipTriggerAlt ||
                                     trueAGL <= 420.0 ||
                                     trueAGL <= starshipTerminalAlt + 25.0;

            double travelAngleSignMain = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRadMain = SfsReflectionHelper.WrapAngleRadians(landTargetAngleRad - rocketAngleRad) * travelAngleSignMain;
            if (targetAheadRadMain < 0.0)
                targetAheadRadMain += 2.0 * Math.PI;
            double initOvershootMeters = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRadMain) * planetRadius
                : double.PositiveInfinity;
            bool aboveAtmoLargeOvershoot = (!hasAtmo || altSeaLevel > atmoHeight * 1.05) &&
                                           impactHitsSurface &&
                                           targetAheadRadMain < Math.PI * 1.65 &&
                                           initOvershootMeters > 3000.0;

            if (!landPhaseInitialized)
            {
                landPhaseInitialized = true;
                ResetAutoLandAntiChatterState(rocket);
                landFlipElapsed = 0f;
                landStarshipPitchSlewVel = 0f;
                landLastBellyGlideLogTime = -999f;
                smoothedAutoLandBellyTrimDeg = 0.0;
                landFlipGimbalAssistLatched = false;
                starshipFinalBurnCommitted = false;
                landFinalBurnCommitted = false;
                landStarshipDeorbitPlanLogged = false;
                landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;

                if (trueAGL <= starshipTerminalAlt && vV < 1.0)
                {
                    landBellyDeorbitDone = true;
                    landPhase = LandingPhase.TerminalAlignment;
                }
                else if (!impactHitsSurface || pe > atmoHeight * 0.5 || aboveAtmoLargeOvershoot)
                {
                    landBellyDeorbitDone = false;
                    landPhase = LandingPhase.OrbitalDeorbit;
                }
                else if (bellyReadyForFlip && vV < -1.0 &&
                         Mathf.Abs(currentPitch) > 30.0f)
                {
                    landBellyDeorbitDone = true;
                    landPhase = LandingPhase.BellyflopFlip;
                }
                else if (altSeaLevel > coastStopAlt)
                {
                    landBellyDeorbitDone = true;
                    landPhase = LandingPhase.BellyflopCoast;
                }
                else
                {
                    landBellyDeorbitDone = true;
                    landPhase = LandingPhase.BellyflopGlide;
                }

                Debug.Log($"[SFSFlightProgram][Starship] PlanetProfile: body={aeroProfile.BodyName} | g={aeroProfile.SurfaceGravity:0.00} | R={aeroProfile.Radius:0}m | atmoH={aeroProfile.AtmoHeight:0}m | rho0={aeroProfile.RhoSurface:0.####} | aeroIdx={aeroProfile.AeroIndex:0.00} | vTermBelly={aeroProfile.VTermBelly:0}m/s | TWR={aeroProfile.LiveTwr:0.00} | thinAtmo={aeroProfile.IsThinAtmosphere}");
                Debug.Log($"[SFSFlightProgram][Starship] Init: phase={landPhase} | Alt={altSeaLevel:0}m | Pe={pe:0}m | Err={predictedError:0}m | impactHits={impactHitsSurface} | flipAlt={flipTriggerAlt:0}m | predFlipV=({landLastPredVxAtFlip:0},{landLastPredVyAtFlip:0})");
            }

            switch (landPhase)
            {
                case LandingPhase.OrbitalDeorbit:
                case LandingPhase.BoostbackBurn:
                {
                    landPhase = LandingPhase.OrbitalDeorbit;
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;

                    if (!landBellyDeorbitDone && (!impactHitsSurface || pe > atmoHeight * 0.5 || landDeorbitBurnActive || aboveAtmoLargeOvershoot))
                    {
                        StepBellyflopOrbitalDeorbit(
                            rocket, planet, pos, vel, velF, localUp,
                            r, planetRadius, g, altSeaLevel, trueAGL, coastStopAlt, targetSurfHeight, rocketAngleRad,
                            vV, vH, totalSpeed, ap, pe, hasAtmo, atmoHeight, aeroProfile,
                            liveMass, minHeatVel, liveAeroTemp, maxPartHeatRatio,
                            flipTriggerAlt, effectiveMaxAccel, impactHitsSurface,
                            impactTravelArcRad, predictedError, currentPitch);
                    }
                    else
                    {
                        landStarshipDeorbitAlignLatched = false;
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipDeorbitSkip", tiltDeg: currentPitch);
                        landDeorbitBurnActive = false;
                        landDeorbitAlignActive = false;
                        landBellyDeorbitDone = true;
                        landPhase = altSeaLevel > coastStopAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                        landBurnPitchInit = false;
                        smoothedAutoLandBellyTrimDeg = 0.0;
                        nextDetailTextTime = 0f;
                        LogStarshipDeorbitExit("skipped", altSeaLevel, ap, pe, predictedError, initOvershootMeters, targetAheadRadMain, impactTravelArcRad, landDragScaleFactor);
                    }
                    break;
                }

                case LandingPhase.BellyflopCoast:
                case LandingPhase.Coast:
                {
                    landPhase = LandingPhase.BellyflopCoast;
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipCoast", tiltDeg: currentPitch);

                    double timeToAtmoSec = ComputeBallisticTimeToAltitude(planet, pos, vel, planetRadius, coastStopAlt);
                    if (altSeaLevel <= coastStopAlt || (timeToAtmoSec <= 15.0 && vV < 0.0))
                    {
                        var wtCoast = SFS.World.WorldTime.main;
                        if (landAutoOrbitalWarpActive || (wtCoast != null && !wtCoast.realtimePhysics.Value))
                            ForceStarshipRealtimeWarp(wtCoast, 1.0);
                        else
                            ForceStarshipRealtimeWarp(wtCoast, 3.0);
                        landPhase = LandingPhase.BellyflopGlide;
                        landBurnPitchInit = false;
                        smoothedAutoLandBellyTrimDeg = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float retroDegCoast = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySignCoast = ResolveBellySign(vH, retroDegCoast);
                    currentSteering = SteeringMode.FixedPitch;
                    float rawCoastPitch = ComputeBellyflopGlidePitch(
                        velF, localUp, bellySignCoast, altSeaLevel, trueAGL, flipTriggerAlt, atmoHeight, bellyUpperAtmoAlt,
                        totalSpeed, vSubsonicRef, predictedError, landFilteredPredErrDot, vH,
                        liveAeroTemp, maxPartHeatRatio, true, out _, fdt, liveAtmoDensity);
                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }
                    targetFixedPitch = Mathf.DeltaAngle(0f, Mathf.MoveTowardsAngle(targetFixedPitch, rawCoastPitch, 22f * fdt));

                    float coastAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                    ManageAutoLandEntryRcs(rocket, coastAttErr, !IsOnRailsTimewarp(), coastAttErr > 4.0f && !IsOnRailsTimewarp());

                    StepStarshipTimewarpGuard(rocket, true);
                    break;
                }

                case LandingPhase.BellyflopGlide:
                case LandingPhase.EntryBurn:
                case LandingPhase.Glide:
                {
                    landPhase = LandingPhase.BellyflopGlide;
                    autoLandHighAuthSteering = true;

                    bool triggerFlip = (vV < -1.0 && (trueAGL <= flipTriggerAlt || (hasAtmo && trueAGL <= 420.0))) ||
                                       trueAGL <= starshipTerminalAlt + 25.0;
                    if (triggerFlip)
                    {
                        if (landAutoPhysWarpActive)
                        {
                            ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
                            landAutoPhysWarpActive = false;
                        }
                        else
                        {
                            ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                        }
                        landSmoothedThrottle = 0f;
                        landPhase = LandingPhase.BellyflopFlip;
                        landFlipElapsed = 0f;
                        landFlipGimbalAssistLatched = false;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][Starship] FlipStart: AGL={trueAGL:0}m | Err={predictedError:0}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | D={landDragScaleFactor:0.00} | FlipAlt={flipTriggerAlt:0}m");
                        break;
                    }

                    autoLandBurnActive = false;
                    landSmoothedThrottle = 0f;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipGlide", tiltDeg: currentPitch);

                    float retroDegBelly = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySign = ResolveBellySign(vH, retroDegBelly);
                    bool holdPureBroadside = hasAtmo && altSeaLevel > atmoHeight * 0.94;

                    currentSteering = SteeringMode.FixedPitch;
                    float rawBellyGlidePitch = ComputeBellyflopGlidePitch(
                        velF, localUp, bellySign, altSeaLevel, trueAGL, flipTriggerAlt, atmoHeight, bellyUpperAtmoAlt,
                        totalSpeed, vSubsonicRef, predictedError, landFilteredPredErrDot, vH,
                        liveAeroTemp, maxPartHeatRatio, holdPureBroadside, out float progradeTrimDeg, fdt, liveAtmoDensity);
                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }
                    float glideSlewRate = liveDynPressure < 8.0 ? 22f : 28f;
                    targetFixedPitch = Mathf.DeltaAngle(0f, Mathf.MoveTowardsAngle(targetFixedPitch, rawBellyGlidePitch, glideSlewRate * fdt));

                    float rawBellyPitchErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, rawBellyGlidePitch));
                    float bellyGlideErr = Mathf.Max(Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch)), rawBellyPitchErr);
                    float angVelAbsGlide = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                    if (hasAtmo && altSeaLevel >= atmoHeight)
                    {
                        ManageAutoLandEntryRcs(rocket, bellyGlideErr, false, false);
                    }
                    else if (hasAtmo && liveDynPressure > 10.0 && trueAGL > flipTriggerAlt)
                    {
                        if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                        {
                            if (Mathf.Abs(bellyGlideErr) > 3.0f)
                            {
                                if (!rocket.arrowkeys.rcs.Value)
                                    rocket.arrowkeys.rcs.Value = true;
                                landAutoEnabledRcs = true;
                            }
                            else if (Mathf.Abs(bellyGlideErr) < 1.2f && angVelAbsGlide < 1.2f && landAutoEnabledRcs)
                            {
                                if (rocket.arrowkeys.rcs.Value)
                                    rocket.arrowkeys.rcs.Value = false;
                                landAutoEnabledRcs = false;
                            }
                        }
                    }
                    else
                    {
                        ManageAutoLandEntryRcs(rocket, bellyGlideErr, bellyGlideErr > 4.0f, bellyGlideErr > 8.0f);
                    }
                    StepStarshipTimewarpGuard(rocket, true);

                    if (Time.fixedTime - landLastBellyGlideLogTime >= 4.0f)
                    {
                        landLastBellyGlideLogTime = Time.fixedTime;
                        int glideLogSign = Math.Abs(vH) >= 8.0 ? Math.Sign(vH) : (bellySign != 0 ? bellySign : 1);
                        double alongErrLog = -predictedError * glideLogSign;
                        Debug.Log($"[SFSFlightProgram][Starship] BellyGlide: AGL={trueAGL:0}m | Err={predictedError:0}m | AlongErr={alongErrLog:0}m | Trim={progradeTrimDeg:+0.0;-0.0;0.0}° | P={currentPitch:0.0}/{targetFixedPitch:0.0}° | vX={vX:0.0} | vY={vY:0.0} | Heat={liveAeroTemp:0}C({maxPartHeatRatio * 100f:0}%) | D={landDragScaleFactor:0.00}");
                    }

                    if (CanUpdateDetailText())
                    {
                        var wtGlide = SFS.World.WorldTime.main;
                        string warpTag = (wtGlide != null && wtGlide.realtimePhysics.Value && wtGlide.timewarpSpeed > 1.01)
                            ? $" [Phys {wtGlide.timewarpSpeed:0}x]"
                            : "";
                        float liveAoA = velF.sqrMagnitude > 4f ? Vector2.Angle(thrustAxis, -velF.normalized) : 90f;
                        CurrentDetailText = $"BellyGlide{warpTag} | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | AoA:{liveAoA:0}° | Trim:{progradeTrimDeg:+0.0;-0.0;0.0}° | D:{landDragScaleFactor:0.00} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0.#}/{targetFixedPitch:0.#}° | Flip:{SfsReflectionHelper.FormatMeters(flipTriggerAlt)} | Thr:0%";
                    }
                    break;
                }

                case LandingPhase.BellyflopFlip:
                {
                    landFlipElapsed += fdt;
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, flipTriggerAlt, starshipTerminalAlt, true);

                    float tiltFromUp = Mathf.Abs(currentPitch);
                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    bool hasGuideFuelFlip = GetRocketFuelPercent(rocket, true) > 4.0f;
                    try
                    {
                        if (SFS.World.SandboxSettings.main != null &&
                            SFS.World.SandboxSettings.main.settings != null &&
                            SFS.World.SandboxSettings.main.settings.infiniteFuel)
                            hasGuideFuelFlip = true;
                    }
                    catch { }
                    bool guideToPadFlip = hasGuideFuelFlip &&
                                          Math.Abs(xErrToPad) <= 2500.0 &&
                                          Math.Abs(vX) <= 120.0 &&
                                          trueAGL >= 60.0;
                    ComputeStarship2DLandingGuidance(
                        trueAGL, vX, vY, xErrToPad, g, planMaxAccel, starshipTerminalAlt, landTouchdownSpeed,
                        guideToPadFlip, false,
                        out float cmdPitch, out float thrCmd2DFlip, out _, out _);

                    double brakePlanThr = Math.Max(nominalThrottle, 0.88);
                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - landTouchdownSpeed), landTouchdownSpeed, g,
                        liveMass, minFinalMass, thrustForPlan * brakePlanThr * 0.92,
                        mdotForPlan * brakePlanThr, maxCurveDecel,
                        out double dBrakeReq, out _, out _);
                    bool urgentFlip = trueAGL <= dBrakeReq * 1.25 + 140.0 || trueAGL <= hBurnPhysics * 1.25;

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = cmdPitch;
                    landStarshipPitchSlewVel = 0f;

                    if (HasUsableRcs(rocket) && !rocket.arrowkeys.rcs.Value)
                    {
                        rocket.arrowkeys.rcs.Value = true;
                        landAutoEnabledRcs = true;
                    }
                    float flipAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    ManageAutoLandEntryRcs(rocket, flipAttErr, true, true);

                    float curAngVelAbs = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                    bool thrustPushesAlongVx = Math.Abs(vX) > 15.0 && (vX * Math.Sin(currentPitch * Math.PI / 180.0)) > 0.5;
                    bool emergencyLowFlip = (trueAGL <= hDownStop * 1.15 && Math.Abs(currentPitch) <= 85.0f) ||
                                            (trueAGL <= hBurnPhysics * 0.90 && uprightDot > 0.15f);
                    bool alignedForIgnition = (flipAttErr <= 40.0f && Math.Abs(currentPitch) <= 80.0f) || emergencyLowFlip;
                    bool inBurnAltitudeBand = trueAGL <= hBurnPhysics * 1.35 || Math.Abs(vX) > 90.0;
                    bool lowAltSafetyHandover = (uprightDot >= 0.80f && trueAGL <= dBrakeReq * 1.05 + 50.0) ||
                                                (trueAGL <= starshipTerminalAlt && tiltFromUp <= 35.0f);
                    if ((alignedForIgnition && inBurnAltitudeBand) || emergencyLowFlip || lowAltSafetyHandover)
                    {
                        LandingPhase nextPhase = trueAGL <= starshipTerminalAlt ? LandingPhase.TerminalAlignment : LandingPhase.LandingBurn;
                        if (effectiveMaxAccel > 0.01 && (vV < -1.0 || Math.Abs(vX) > 15.0 || trueAGL <= hBurnPhysics * 1.15))
                        {
                            starshipFinalBurnCommitted = true;
                            landFinalBurnCommitted = true;
                        }
                        Debug.Log($"[SFSFlightProgram][Starship] LandBurnStart: nextPhase={nextPhase} | AGL={trueAGL:0}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | Cmd={cmdPitch:0.0}° | Thr={Mathf.Clamp01(landSmoothedThrottle) * 100f:0}%");
                        landPhase = nextPhase;
                        landBurnAttCutoffLatched = false;
                        landBurnPitchInit = true;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    if (uprightDot <= -0.15f)
                        landStarshipFlipUprightCutLatched = true;
                    else if (uprightDot >= -0.02f)
                        landStarshipFlipUprightCutLatched = false;

                    if (tiltFromUp > 95.0f || flipAttErr < 7.0f || curAngVelAbs > 42.0f)
                        landStarshipTvcKickLatched = false;
                    else if (tiltFromUp <= 90.0f && flipAttErr > 16.0f && curAngVelAbs < 34.0f)
                        landStarshipTvcKickLatched = true;

                    float hoverThr = effectiveMaxAccel > 0.01 ? Mathf.Clamp((float)(g / effectiveMaxAccel), 0.03f, 0.95f) : 0.4f;
                    float minContFlip = Mathf.Max(0.015f, Math.Min(0.035f, hoverThr * 0.25f));
                    float flipThr = 0f;

                    if (vV > -1.0 || effectiveMaxAccel <= 0.01 || landStarshipFlipUprightCutLatched || !inBurnAltitudeBand)
                    {
                        flipThr = 0f;
                        landSmoothedThrottle = 0f;
                    }
                    else if (flipAttErr > 40.0f || thrustPushesAlongVx)
                    {
                        float tvcKickCap = Mathf.Min(0.18f, hoverThr * 0.55f);
                        float tvcKickThr = (!thrustPushesAlongVx && landStarshipTvcKickLatched && urgentFlip) ? tvcKickCap : 0f;
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, tvcKickThr, AutoLandTuning.ThrottleSlewPerSec * 3.0f * fdt);
                        flipThr = landSmoothedThrottle;
                    }
                    else
                    {
                        float alignScaleFlip = flipAttErr <= 20.0f
                            ? 1.0f
                            : Mathf.Lerp(1.0f, 0.30f, SmoothStep01(20.0f, 45.0f, flipAttErr));
                        float targetFlipThr = Mathf.Clamp(Mathf.Max(minContFlip, thrCmd2DFlip * alignScaleFlip), minContFlip, 1.0f);
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, targetFlipThr, AutoLandTuning.ThrottleSlewPerSec * 2.0f * fdt);
                        flipThr = landSmoothedThrottle;
                    }
                    ApplyAutoLandThrottle(rocket, flipThr, bypassDwell: flipThr <= 0.004f, reason: "bellyFlip", tiltDeg: currentPitch);

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "BellyFlip", trueAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, flipThr);
                    }
                    break;
                }

                case LandingPhase.LandingBurn:
                {
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, flipTriggerAlt, starshipTerminalAlt, true);

                    bool hasGuideFuel = GetRocketFuelPercent(rocket, true) > 4.0f;
                    try
                    {
                        if (SFS.World.SandboxSettings.main != null &&
                            SFS.World.SandboxSettings.main.settings != null &&
                            SFS.World.SandboxSettings.main.settings.infiniteFuel)
                            hasGuideFuel = true;
                    }
                    catch { }

                    bool guideToPad = hasGuideFuel &&
                                      Math.Abs(xErrToPad) <= 2500.0 &&
                                      Math.Abs(vX) <= 120.0 &&
                                      trueAGL >= 60.0;

                    const double vTermEntrySpeedNominal = 6.5;
                    double hToTerm = Math.Max(10.0, trueAGL - starshipTerminalAlt);
                    double aReqVertMargin = Math.Max(0.0, (vDown * vDown - vTermEntrySpeedNominal * vTermEntrySpeedNominal) / (2.0 * hToTerm));
                    double reqCosMargin = ((aReqVertMargin + g) * 1.08) / Math.Max(0.1, effectiveMaxAccel);
                    float maxTiltByVertMargin = reqCosMargin >= 0.990
                        ? 8.0f
                        : (float)(Math.Acos(Math.Max(0.70, Math.Min(1.0, reqCosMargin))) * (180.0 / Math.PI));

                    float phiMax;
                    if (trueAGL > 220.0)
                    {
                        phiMax = Math.Abs(vX) > 25.0 ? 34.0f : ((guideToPad && Math.Abs(xErrToPad) > 35.0) || Math.Abs(vX) > 14.0 ? 28.0f : 22.0f);
                    }
                    else if (trueAGL > 120.0)
                    {
                        float hiPhi = Math.Abs(vX) > 18.0 ? 30.0f : ((guideToPad && Math.Abs(xErrToPad) > 25.0) ? 24.0f : 18.0f);
                        phiMax = Mathf.Lerp(12.0f, hiPhi, Mathf.Clamp01((float)((trueAGL - 120.0) / 100.0)));
                    }
                    else
                    {
                        float lowEndPhi = Math.Abs(vX) > 3.5 ? 11.5f : 8.5f;
                        phiMax = Mathf.Lerp(lowEndPhi, 12.0f, SmoothStep01((float)starshipTerminalAlt, 120.0f, (float)trueAGL));
                        if (Math.Abs(xErrToPad) < 8.0 && Math.Abs(vX) < 2.0 && trueAGL < 75.0)
                            phiMax = Mathf.Min(phiMax, 8.5f);
                    }
                    float minLatFloor = (trueAGL > 120.0 && Math.Abs(vX) > 12.0 && reqCosMargin < 0.96) ? 18.0f : 8.5f;
                    phiMax = Mathf.Min(phiMax, Mathf.Max(minLatFloor, maxTiltByVertMargin));

                    double effAccelBurn = Math.Max(g * 0.90, effectiveMaxAccel * Math.Max(0.35, (double)landSmoothedThrottle));
                    double aLatCapMax = Math.Max(2.2, effAccelBurn * Math.Sin(phiMax * 0.85 * Math.PI / 180.0));
                    double vBrakePadCap = Math.Sqrt(2.0 * aLatCapMax * Math.Max(0.0, Math.Abs(xErrToPad) - 0.5));
                    double tRemToTerm = Math.Max(0.0, (2.0 * Math.Max(0.0, trueAGL - starshipTerminalAlt)) / Math.Max(vDown + vTermEntrySpeedNominal, 8.0));
                    double aAltBrake = Math.Max(2.0, effAccelBurn * Math.Sin(Math.Min((double)phiMax, trueAGL > 140.0 ? 20.0 : 13.0) * 0.80 * Math.PI / 180.0));
                    double vAltTermCap = 1.5 + aAltBrake * tRemToTerm * 0.85;
                    double vBrakeCap = Math.Min(vBrakePadCap, vAltTermCap);

                    bool needLatTime = Math.Abs(vX) > vAltTermCap + 3.0 && trueAGL < 320.0;
                    double vTermEntrySpeed = needLatTime ? 3.5 : vTermEntrySpeedNominal;
                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - vTermEntrySpeed), vTermEntrySpeed, g,
                        liveMass, minFinalMass, thrustForPlan * nominalThrottle * expectedHoverslamCos,
                        mdotForPlan * nominalThrottle, maxCurveDecel,
                        out _, out double aNomToTerm, out _);
                    double aKinToTerm = hToTerm > 1.0
                        ? Math.Max(0.0, vDown * vDown - vTermEntrySpeed * vTermEntrySpeed) / (2.0 * hToTerm)
                        : 0.0;
                    double safeNomDecel = Math.Max(1.8, Math.Min(aNomToTerm, Math.Max(1.8, effectiveMaxAccel * 0.80 - g)));
                    double burnCurveDecel = (guideToPad && Math.Abs(xErrToPad) > 15.0 && trueAGL <= 2000.0)
                        ? Math.Min(safeNomDecel, Math.Max(0.8, aKinToTerm * 0.90))
                        : safeNomDecel;
                    double vTargetZem = -Math.Sqrt(vTermEntrySpeed * vTermEntrySpeed + 2.0 * burnCurveDecel * Math.Max(0.0, trueAGL - starshipTerminalAlt));
                    if (needLatTime && trueAGL < 160.0)
                        vTargetZem = Math.Max(vTargetZem, -8.0);
                    double ffBlendZem = Mathf.Clamp01((float)((vDown - (Math.Abs(vTargetZem) - 4.0)) / 4.0));
                    double ffCurveZem = burnCurveDecel * ffBlendZem;

                    double tGoBurn = Math.Max(2.0, (2.0 * Math.Max(15.0, trueAGL - starshipTerminalAlt)) / Math.Max(vDown + vTermEntrySpeed, 12.0));
                    double aZemBurn = guideToPad
                        ? ((6.0 * xErrToPad) / (tGoBurn * tGoBurn) - (4.0 * vX) / tGoBurn)
                        : (-vX / 0.80);
                    double aComfortLat = Math.Max(1.8, Math.Min(4.2, effAccelBurn * Math.Sin(11.0 * Math.PI / 180.0)));
                    double dxStopComfort = (vX * Math.Abs(vX)) / (2.0 * aComfortLat);
                    double stopErrM = xErrToPad - dxStopComfort;
                    double errSign = Math.Abs(xErrToPad) > 0.5 ? Math.Sign(xErrToPad) : 0.0;
                    bool isUndershooting = guideToPad && trueAGL > 95.0 && Math.Abs(xErrToPad) > 10.0 && (stopErrM * errSign) > 15.0;

                    double vXDesSafe = guideToPad ? (errSign * Math.Min(vBrakeCap, 160.0)) : 0.0;
                    double aTrackSafe = (vXDesSafe - vX) / 0.78;
                    double aLatCmdBurn;
                    if (!guideToPad ||
                        Math.Abs(vX) > vAltTermCap ||
                        (Math.Abs(xErrToPad) > 0.5 && (vX * errSign) > Math.Abs(vXDesSafe)) ||
                        (Math.Abs(xErrToPad) > 0.5 && (vX * errSign) < -1.2))
                    {
                        aLatCmdBurn = aTrackSafe;
                    }
                    else
                    {
                        aLatCmdBurn = aZemBurn;
                        if (isUndershooting && Math.Abs(vX) < vAltTermCap * 0.85)
                        {
                            double maxBrakeDegDuringUndershoot = (trueAGL > 180.0 && Math.Abs(vX) < 65.0 && (stopErrM * errSign) > 40.0) ? -4.0 : 3.5;
                            double minAccelAlongErr = -effAccelBurn * Math.Sin(maxBrakeDegDuringUndershoot * Math.PI / 180.0);
                            if ((aLatCmdBurn * errSign) < minAccelAlongErr)
                                aLatCmdBurn = errSign * minAccelAlongErr;
                        }
                    }
                    double axCmd = aLatCmdBurn - 0.14 * landFilteredVhDot;

                    if (vDown > Math.Abs(vTargetZem) + 5.0)
                    {
                        float brakeUrgency = Mathf.Clamp01((float)((vDown - (Math.Abs(vTargetZem) + 5.0)) / 12.0));
                        float minUrgentPhi = Math.Abs(vX) > 15.0 ? 12.0f : 8.5f;
                        phiMax = Mathf.Lerp(phiMax, Mathf.Min(phiMax, minUrgentPhi), brakeUrgency);
                    }

                    double cosTiltNow = Math.Max(0.70, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                    double aThrustVert = Math.Max(
                        g,
                        Math.Max(effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosTiltNow, g + burnCurveDecel * 0.5));

                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    ComputeStarship2DLandingGuidance(
                        trueAGL, vX, vY, xErrToPad, g, effectiveMaxAccel, starshipTerminalAlt, landTouchdownSpeed,
                        guideToPad, starshipFinalBurnCommitted,
                        out float cmdPitch2D, out float thrCmd2D, out double vTarget2D, out double ffCurve2D);

                    float cmdPitchZem = (phiMax <= 0.1f || (Math.Abs(vX) < 0.15 && (!guideToPad || Math.Abs(xErrToPad) < 1.5)))
                        ? 0f
                        : Mathf.Clamp((float)(Math.Atan2(axCmd, aThrustVert) * (180.0 / Math.PI)), -phiMax, phiMax);

                    float guide2DBlend = Math.Max(
                        SmoothStep01(15.0f, 35.0f, (float)Math.Abs(vX)),
                        SmoothStep01(90.0f, 140.0f, (float)totalSpeed));
                    float cmdPitch = Mathf.DeltaAngle(0f, Mathf.LerpAngle(cmdPitchZem, cmdPitch2D, guide2DBlend));
                    double vTargetBurn = vTargetZem + (vTarget2D - vTargetZem) * guide2DBlend;
                    vTargetBurn = Math.Min(vTargetBurn, -Math.Max(2.0, (double)landTouchdownSpeed));
                    double ffCurve = ffCurveZem + (ffCurve2D - ffCurveZem) * guide2DBlend;

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float burnSmoothTime = guide2DBlend > 0.5f ? 0.16f : 0.20f;
                    float burnMaxRate = guide2DBlend > 0.5f ? 48.0f : 36.0f;
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, burnSmoothTime, burnMaxRate, fdt));

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float burnHoverThr = effectiveMaxAccel > 0.01 ? Mathf.Clamp((float)(g / effectiveMaxAccel), 0.03f, 0.95f) : 0.4f;
                    float minContinuousThr = Mathf.Max(0.015f, Math.Min(0.035f, burnHoverThr * 0.25f));
                    bool emergencyImpactOverride = trueAGL <= hDownStop * 1.15 && uprightDot > 0.15f;
                    if (effectiveMaxAccel <= 0.01)
                    {
                        landBurnAttCutoffLatched = true;
                    }
                    else if (starshipFinalBurnCommitted)
                    {
                        landBurnAttCutoffLatched = uprightDot < -0.35f;
                    }
                    else
                    {
                        if (!emergencyImpactOverride && (uprightDot < -0.10f || burnAttErr > 65.0f))
                            landBurnAttCutoffLatched = true;
                        else if (emergencyImpactOverride || (uprightDot >= 0.05f && burnAttErr <= 50.0f))
                            landBurnAttCutoffLatched = false;
                    }
                    bool burnAttitudeHardCutoff = landBurnAttCutoffLatched || effectiveMaxAccel <= 0.01;
                    bool needBurnGimbalFloor = !burnAttitudeHardCutoff && vV < -2.0 &&
                                               (burnAttErr >= 26.0f || (Mathf.Abs(currentPitch) > 20.0f && burnAttErr >= 16.0f));
                    bool forceLandingRcs = burnAttitudeHardCutoff || needBurnGimbalFloor || Mathf.Abs(currentPitch) > 6f || burnAttErr > 4f;
                    ManageAutoLandEntryRcs(rocket, burnAttErr, true, forceLandingRcs);

                    float appliedThrottle;
                    if (burnAttitudeHardCutoff)
                    {
                        appliedThrottle = 0f;
                        landSmoothedThrottle = 0f;
                        landVertDerivSeeded = false;
                    }
                    else
                    {
                        if (!starshipFinalBurnCommitted &&
                            (emergencyImpactOverride || vV < -1.0 || Math.Abs(vX) > 10.0 || trueAGL <= hBurnPhysics * 1.35))
                        {
                            starshipFinalBurnCommitted = true;
                            landFinalBurnCommitted = true;
                        }

                        float prevSmoothed = landSmoothedThrottle;
                        bool keepHorizontalBrakeLit = trueAGL > 25.0 && Math.Abs(vX) > 15.0;
                        float hoverThr = ComputeStarshipHoverThrottle(
                            trueAGL, vV, vTargetBurn, ffCurve, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt,
                            allowHoverHold: false,
                            keepHorizontalBrakeLit: keepHorizontalBrakeLit,
                            finalBurnCommitted: starshipFinalBurnCommitted,
                            minIdleThr: minContinuousThr);

                        float blendedThr = Mathf.Lerp(hoverThr, thrCmd2D, guide2DBlend);
                        if (burnAttErr > 20.0f)
                        {
                            float alignScale = Mathf.Lerp(1.0f, 0.25f, SmoothStep01(20.0f, 75.0f, burnAttErr));
                            if (emergencyImpactOverride)
                                alignScale = Mathf.Max(0.65f, alignScale);
                            blendedThr *= alignScale;
                        }
                        if (emergencyImpactOverride && vV < -8.0)
                            blendedThr = Mathf.Max(blendedThr, 0.65f);

                        if (guide2DBlend > 0.05f || burnAttErr > 20.0f || emergencyImpactOverride)
                        {
                            landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, blendedThr, AutoLandTuning.ThrottleSlewPerSec * 2.0f * fdt);
                            appliedThrottle = landSmoothedThrottle;
                        }
                        else
                        {
                            appliedThrottle = hoverThr;
                        }

                        if (needBurnGimbalFloor)
                        {
                            float maxGimbalCap = Mathf.Clamp(burnHoverThr * 0.65f, minContinuousThr, 0.28f);
                            float gimbalFloor = Mathf.Min(maxGimbalCap, Mathf.Lerp(0.16f, 0.28f, Mathf.Clamp01((burnAttErr - 16.0f) / 30.0f)));
                            if (appliedThrottle < gimbalFloor)
                            {
                                landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, gimbalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.5f * fdt);
                                landVertDerivSeeded = false;
                                appliedThrottle = landSmoothedThrottle;
                            }
                        }

                        if (vV > -0.5 && trueAGL > 2.5)
                        {
                            double cosNow = Math.Max(0.20, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                            float noClimbCap = Mathf.Max(minContinuousThr, (float)((g * 0.85) / (cosNow * Math.Max(0.1, effectiveMaxAccel))));
                            if (appliedThrottle > noClimbCap)
                            {
                                landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, noClimbCap, AutoLandTuning.ThrottleSlewPerSec * 2.5f * fdt);
                                appliedThrottle = landSmoothedThrottle;
                            }
                        }

                        if (starshipFinalBurnCommitted)
                            appliedThrottle = Mathf.Clamp(appliedThrottle, minContinuousThr, 1.0f);
                    }
                    ApplyAutoLandThrottle(rocket, appliedThrottle, bypassDwell: burnAttitudeHardCutoff, reason: "starshipLandBurn", tiltDeg: currentPitch);

                    if (trueAGL <= starshipTerminalAlt)
                    {
                        Debug.Log($"[SFSFlightProgram][Starship] TerminalStart: AGL={trueAGL:0}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | TWR={twr:0.00} | committed={starshipFinalBurnCommitted}");
                        landBurnAttCutoffLatched = false;
                        landPhase = LandingPhase.TerminalAlignment;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "LandBurn", trueAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, appliedThrottle);
                    }
                    break;
                }

                case LandingPhase.TerminalAlignment:
                {
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    if (!landLegsDeployed)
                        DeployLandingLegs(rocket);

                    double vxTerm = isObjectPad ? vXRel : vX;
                    double vvTerm = isObjectPad ? vYRel : vV;
                    bool padReachable = Math.Abs(xErrToPad) <= 45.0;
                    double cosHoverTilt = Math.Max(0.75, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                    double aThrustVert = Math.Max(g, effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosHoverTilt);

                    float latBrakeBlend = SmoothStep01(1.5f, 3.0f, (float)Math.Abs(vxTerm));
                    float termPhiMax;
                    if (isObjectPad)
                    {
                        if (trueAGL > 14.0)
                        {
                            float basePhiMax = Mathf.Lerp(5.5f, 9.0f, SmoothStep01(14.0f, 30.0f, (float)trueAGL));
                            float brakePhiMax = 14.0f;
                            termPhiMax = Mathf.Lerp(basePhiMax, brakePhiMax, latBrakeBlend);
                        }
                        else if (trueAGL > 6.0)
                        {
                            float lowT = SmoothStep01(6.0f, 14.0f, (float)trueAGL);
                            float baseLowPhi = Mathf.Lerp(2.5f, 5.5f, lowT);
                            float brakeLowPhi = Mathf.Lerp(5.0f, 10.0f, lowT);
                            termPhiMax = Mathf.Lerp(baseLowPhi, brakeLowPhi, SmoothStep01(0.8f, 2.5f, (float)Math.Abs(vxTerm)));
                        }
                        else if (trueAGL > 4.5)
                        {
                            termPhiMax = Mathf.Lerp(0.0f, 2.5f, SmoothStep01(4.5f, 6.0f, (float)trueAGL));
                        }
                        else
                        {
                            termPhiMax = 0.0f;
                        }
                    }
                    else if (trueAGL > 14.0)
                    {
                        float basePhiMax = Mathf.Lerp(4.5f, 7.0f, SmoothStep01(14.0f, 30.0f, (float)trueAGL));
                        float brakePhiMax = 14.0f;
                        termPhiMax = Mathf.Lerp(basePhiMax, brakePhiMax, latBrakeBlend);
                    }
                    else if (trueAGL >= 6.0)
                    {
                        float lowT = SmoothStep01(6.0f, 14.0f, (float)trueAGL);
                        float baseLowPhi = Mathf.Lerp(0.0f, 4.5f, lowT);
                        float brakeLowPhi = Mathf.Lerp(6.0f, 12.0f, lowT);
                        termPhiMax = Mathf.Lerp(baseLowPhi, brakeLowPhi, SmoothStep01(0.8f, 2.5f, (float)Math.Abs(vxTerm)));
                    }
                    else
                    {
                        termPhiMax = 3.0f * SmoothStep01(2.5f, 6.0f, (float)trueAGL) * SmoothStep01(0.6f, 2.0f, (float)Math.Abs(vxTerm));
                    }

                    if (vvTerm < -6.0 && trueAGL < 38.0 && Math.Abs(vxTerm) <= 3.0)
                    {
                        float fastDescBlend = SmoothStep01(6.0f, 9.0f, (float)(-vvTerm)) *
                                              (1.0f - SmoothStep01(26.0f, 38.0f, (float)trueAGL));
                        float nonBrakeWeight = 1.0f - SmoothStep01(0.25f, 0.75f, latBrakeBlend);
                        termPhiMax = Mathf.Lerp(termPhiMax, Mathf.Min(termPhiMax, 4.5f), fastDescBlend * nonBrakeWeight);
                    }

                    bool lowAltDriftBrake = trueAGL < 18.0 && Math.Abs(vxTerm) > 2.5;
                    float cmdPitch = 0f;
                    if (termPhiMax > 0.05f)
                    {
                        bool zeroTargetPad = isObjectPad
                            ? (!padReachable || trueAGL <= 4.5 || Math.Abs(xErrToPad) < 0.30 || lowAltDriftBrake)
                            : (!padReachable || trueAGL <= 14.0 || Math.Abs(xErrToPad) < 0.8 || lowAltDriftBrake);
                        double vxFineMax = isObjectPad
                            ? Math.Min(3.8, Math.Max(0.7, (trueAGL - 4.5) * 0.12))
                            : Math.Min(3.2, Math.Max(0.6, (trueAGL - 14.0) * 0.08));
                        double vxFineTgt = 0.0;
                        if (!zeroTargetPad)
                        {
                            double vxSqrt = Math.Sqrt(2.0 * 0.65 * Math.Abs(xErrToPad));
                            double vxLin = (isObjectPad ? 0.42 : 0.35) * Math.Abs(xErrToPad);
                            vxFineTgt = Math.Sign(xErrToPad) * Math.Min(vxFineMax, Math.Min(vxSqrt, vxLin));
                            vxFineTgt *= (1.0 - latBrakeBlend);
                        }

                        double clampedTiltRad = Math.Max(-30.0, Math.Min(30.0, (double)currentPitch)) * (Math.PI / 180.0);
                        double aLatNow = aThrustVert * Math.Sin(clampedTiltRad);
                        double vXPred = vxTerm + aLatNow * 0.28;
                        double kLatTerm = Math.Abs(vxTerm) > 2.5
                            ? 1.35
                            : (0.85 + 0.35 * SmoothStep01(0.8f, 2.5f, (float)Math.Abs(vxTerm)));
                        double axFineCmd = kLatTerm * (vxFineTgt - vXPred) - 0.18 * landFilteredVhDot;

                        if (Math.Abs(vxTerm) < 0.12 && Math.Abs(vXPred) < 0.22 && Math.Abs(vxFineTgt) < 0.05)
                            cmdPitch = 0f;
                        else
                            cmdPitch = Mathf.Clamp((float)(Math.Atan2(axFineCmd, aThrustVert) * (180.0 / Math.PI)), -termPhiMax, termPhiMax);
                    }

                    if (Mathf.Abs(currentPitch) > 24.0f && currentPitch * cmdPitch > 0f)
                    {
                        float guardScale = 1.0f - SmoothStep01(24.0f, 30.0f, Mathf.Abs(currentPitch));
                        cmdPitch *= guardScale;
                    }

                    double tdV = isObjectPad
                        ? Math.Max(0.95, Math.Min((double)landTouchdownSpeed, 1.15))
                        : Math.Max(0.65, Math.Min((double)landTouchdownSpeed, 1.8));
                    float tLow = SmoothStep01(6.0f, 24.0f, (float)trueAGL);
                    float tHigh = SmoothStep01(24.0f, (float)starshipTerminalAlt, (float)trueAGL);
                    double vLow = tdV + (3.8 - tdV) * tLow;
                    double vTargetVert = Math.Min(-tdV, -(vLow + (7.5 - vLow) * tHigh));
                    if (lowAltDriftBrake && trueAGL >= 3.0)
                        vTargetVert = Math.Max(vTargetVert, -1.5);

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float termUprightDot = Vector2.Dot(thrustAxis, localUp);
                    float termSmoothTime = 0.18f;
                    float termMaxRate = 26.0f;
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, termSmoothTime, termMaxRate, fdt));

                    float termAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float termHoverThr = effectiveMaxAccel > 0.01 ? Mathf.Clamp((float)(g / effectiveMaxAccel), 0.03f, 0.95f) : 0.4f;
                    float termMinContinuousThr = Mathf.Max(0.015f, Math.Min(0.035f, termHoverThr * 0.25f));
                    if (!starshipFinalBurnCommitted && (vvTerm < -1.0 || trueAGL <= starshipTerminalAlt))
                    {
                        starshipFinalBurnCommitted = true;
                        landFinalBurnCommitted = true;
                    }

                    if (effectiveMaxAccel <= 0.01 || termUprightDot < -0.15f || (!starshipFinalBurnCommitted && (termUprightDot < 0.30f || termAttErr > 60.0f)))
                        landBurnAttCutoffLatched = true;
                    else if (termUprightDot >= 0.45f && termAttErr <= 45.0f)
                        landBurnAttCutoffLatched = false;
                    bool termAttitudeHardCutoff = landBurnAttCutoffLatched || effectiveMaxAccel <= 0.01;
                    bool needTermGimbalFloor = !termAttitudeHardCutoff && trueAGL > 20.0 && vvTerm < -2.5 &&
                                               (termAttErr >= 20.0f || (Mathf.Abs(currentPitch) > 15.0f && termAttErr >= 12.0f));
                    ManageAutoLandEntryRcs(rocket, termAttErr, true, termAttitudeHardCutoff || needTermGimbalFloor || Mathf.Abs(currentPitch) > 3f);

                    float appliedThrottle;
                    if (termAttitudeHardCutoff)
                    {
                        appliedThrottle = 0f;
                        landSmoothedThrottle = 0f;
                        landVertDerivSeeded = false;
                    }
                    else
                    {
                        float prevSmoothed = landSmoothedThrottle;
                        float hoverThr = ComputeStarshipHoverThrottle(
                            trueAGL, vvTerm, vTargetVert, 0.0, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt,
                            allowHoverHold: lowAltDriftBrake && trueAGL >= 3.0,
                            keepHorizontalBrakeLit: false,
                            finalBurnCommitted: starshipFinalBurnCommitted,
                            minIdleThr: termMinContinuousThr);
                        if (needTermGimbalFloor)
                        {
                            float gimbalFloor = Mathf.Min(Mathf.Clamp(termHoverThr * 0.65f, termMinContinuousThr, 0.25f), Mathf.Lerp(0.14f, 0.25f, Mathf.Clamp01((termAttErr - 12.0f) / 28.0f)));
                            if (hoverThr < gimbalFloor)
                            {
                                landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, gimbalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.4f * fdt);
                                landVertDerivSeeded = false;
                                appliedThrottle = landSmoothedThrottle;
                            }
                            else
                            {
                                appliedThrottle = hoverThr;
                            }
                        }
                        else
                        {
                            appliedThrottle = hoverThr;
                        }
                        if (starshipFinalBurnCommitted)
                            appliedThrottle = Mathf.Clamp(appliedThrottle, termMinContinuousThr, 1.0f);
                    }
                    ApplyAutoLandThrottle(rocket, appliedThrottle, bypassDwell: termAttitudeHardCutoff, reason: "starshipTerminalAlign", tiltDeg: currentPitch);

                    if (CanUpdateDetailText())
                    {
                        var wtTerm = SFS.World.WorldTime.main;
                        string termWarpTag = (wtTerm != null && wtTerm.realtimePhysics.Value && wtTerm.timewarpSpeed > 1.01)
                            ? $" [Phys {wtTerm.timewarpSpeed:0}x]"
                            : "";
                        CurrentDetailText = $"Terminal{termWarpTag} | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Pad:{xErrToPad:0.#}m | H:{vxTerm:0.#} | V:{vvTerm:0.#} | P:{currentPitch:0.#}/{targetFixedPitch:0.#}° | Thr:{Mathf.Clamp01(appliedThrottle) * 100f:0}%";
                    }
                    break;
                }

                case LandingPhase.TouchdownSettle:
                default:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    starshipFinalBurnCommitted = false;
                    landFinalBurnCommitted = false;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "starshipTouchdownSettle", tiltDeg: currentPitch);
                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = 0f;
                    landSettleTimer += fdt;

                    if (isObjectPad)
                    {
                        ManageAutoLandEntryRcs(
                            rocket,
                            Mathf.Abs(currentPitch),
                            true,
                            Mathf.Abs(currentPitch) > 1.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 0.6f);

                        bool onPadNow = onSurface || trueAGL <= 1.5 ||
                                        HasPhysicalLandingContact(rocket, true, activeLandingWaypoint.TargetPadRocket, trueAGL, vYRel, fdt, out _);
                        bool validPadTd = onPadNow &&
                                          Mathf.Abs(currentPitch) <= maxSuccessTiltDeg &&
                                          Math.Abs(vXRel) <= maxSuccessSpeed &&
                                          Math.Abs(vYRel) <= maxSuccessSpeed;
                        bool padCalm = validPadTd &&
                                       landSettleTimer >= 3.0f &&
                                       Mathf.Abs(currentPitch) <= 2.5f &&
                                       Mathf.Abs(rocket.rb2d.angularVelocity) <= 1.0f &&
                                       Math.Abs(vXRel) <= 0.35 &&
                                       Math.Abs(vYRel) <= 0.35 &&
                                       activeLandingWaypoint.PadDeckTiltDeg <= 5.0;

                        if (Mathf.Abs(currentPitch) > failImpactTiltDeg)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Tip-Over | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                                Localization.T(
                                    $"Auto-Land GAGAL: Starship terguling di pad ({Mathf.Abs(currentPitch):0.#}°)!",
                                    $"Auto-Land FAILED: Starship tipped over on pad ({Mathf.Abs(currentPitch):0.#}°)!"));
                        }
                        else if (padCalm || (landSettleTimer >= 5.5f && validPadTd))
                        {
                            Debug.Log($"[SFSFlightProgram][Starship] Touchdown: Pad={xErrToPad:0.00}m | Tilt={currentPitch:0.#}° | vRel=({vXRel:0.00},{vYRel:0.00}) | setTime={landSettleTimer:0.0}s");
                            CompleteTouchdown(rocket);
                        }
                        else if (landSettleTimer >= 6.5f && !validPadTd)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Pad Settle Unstable | Tilt:{Mathf.Abs(currentPitch):0.#}° H:{vXRel:0.#}m/s",
                                Localization.T(
                                    $"Auto-Land GAGAL: Touchdown di pad tidak stabil ({Mathf.Abs(currentPitch):0.#}°)!",
                                    $"Auto-Land FAILED: Unstable pad touchdown ({Mathf.Abs(currentPitch):0.#}°)!"));
                        }
                        else if (CanUpdateDetailText())
                        {
                            CurrentDetailText = $"Pad Settle ({landSettleTimer:0.0}s) | Tilt:{Mathf.Abs(currentPitch):0.#}° | Deck:{activeLandingWaypoint.PadDeckTiltDeg:0.#}°";
                        }
                    }
                    else
                    {
                        bool onGroundNow = onSurface || trueAGL <= AutoLandTuning.TouchdownAglThreshold;
                        bool validTouchdown = onGroundNow &&
                                              Mathf.Abs(currentPitch) <= maxSuccessTiltDeg &&
                                              Math.Abs(vV) <= 1.0 &&
                                              Math.Abs(vH) <= 1.0;
                        bool uprightCalm = validTouchdown &&
                                           Mathf.Abs(currentPitch) <= 2.5f &&
                                           Mathf.Abs(rocket.rb2d.angularVelocity) <= 1.2f &&
                                           Math.Abs(vV) <= 0.25 &&
                                           Math.Abs(vH) <= 0.25;
                        if (Mathf.Abs(currentPitch) > failImpactTiltDeg)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Tip-Over | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                                Localization.T(
                                    $"Auto-Land GAGAL: Starship terguling saat mendarat ({Mathf.Abs(currentPitch):0.#}°)!",
                                    $"Auto-Land FAILED: Starship tipped over at touchdown ({Mathf.Abs(currentPitch):0.#}°)!"));
                        }
                        else if (uprightCalm || (landSettleTimer >= AutoLandTuning.TouchdownSettleMaxSeconds && validTouchdown))
                        {
                            Debug.Log($"[SFSFlightProgram][Starship] Touchdown: xErr={xErrToPad:0.00}m | Tilt={currentPitch:0.#}° | H={vH:0.00} | V={vV:0.00} | setTime={landSettleTimer:0.0}s");
                            CompleteTouchdown(rocket);
                        }
                        else if (landSettleTimer >= 4.0f && !validTouchdown)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Touchdown Unstable | Tilt:{Mathf.Abs(currentPitch):0.#}° H:{vH:0.#}m/s",
                                Localization.T(
                                    $"Auto-Land GAGAL: Touchdown tidak stabil ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!",
                                    $"Auto-Land FAILED: Unstable touchdown ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!"));
                        }
                        else if (CanUpdateDetailText())
                        {
                            CurrentDetailText = FormatBellyflopDebugText(
                                "Settle", trueAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, 0f);
                        }
                    }
                    break;
                }
            }

            bool passiveThrottleZero = rocket.throttle == null ||
                                       !rocket.throttle.throttleOn.Value ||
                                       rocket.throttle.throttlePercent.Value <= 0.001f;
            bool passiveRcsOff = !rcsThrustActive &&
                                 (rocket.arrowkeys == null || !rocket.arrowkeys.rcs.Value);
            bool canLockPassiveOrbit = landPhase == LandingPhase.OrbitalDeorbit &&
                                       !landDeorbitAlignActive &&
                                       !landDeorbitBurnActive &&
                                       altSeaLevel > orbitSafeWarpAlt + 500.0 &&
                                       passiveThrottleZero &&
                                       passiveRcsOff &&
                                       rocket.rb2d != null &&
                                       WorldView.main != null &&
                                       rocket.physics != null &&
                                       rocket.physics.PhysicsMode &&
                                       !IsOnRailsTimewarp() &&
                                       r > 1.0 &&
                                       g > 0.01;

            if (canLockPassiveOrbit)
            {
                double mu = g * r * r;
                if (!landPassiveOrbitLocked)
                {
                    landPassiveOrbitEnergy = 0.5 * vel.sqrMagnitude - mu / r;
                    landPassiveOrbitAngMom = pos.x * vel.y - pos.y * vel.x;
                    landPassiveOrbitLocked = true;
                }
                else
                {
                    double v2Exp = 2.0 * (landPassiveOrbitEnergy + mu / r);
                    if (v2Exp > 1.0)
                    {
                        double vExp = Math.Sqrt(v2Exp);
                        double vCcwExp = landPassiveOrbitAngMom / r;
                        double vCcwNow = (pos.x * vel.y - pos.y * vel.x) / r;
                        if (Math.Abs(totalSpeed - vExp) > 0.25 || Math.Abs(vCcwNow - vCcwExp) > 0.25)
                        {
                            double vCcwApplied = Math.Max(-vExp, Math.Min(vExp, vCcwExp));
                            double vRad2Exp = Math.Max(0.0, v2Exp - vCcwApplied * vCcwApplied);
                            double vRadExp = (vV >= 0.0 ? 1.0 : -1.0) * Math.Sqrt(vRad2Exp);
                            Double2 ccwD = new Double2(-upD.y, upD.x);
                            Double2 correctedGlobalVel = upD * vRadExp + ccwD * vCcwApplied;
                            rocket.rb2d.linearVelocity = WorldView.ToLocalVelocity(correctedGlobalVel);
                            vel = correctedGlobalVel;
                            totalSpeed = vel.magnitude;
                            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out ap, out pe);
                        }
                    }
                }
            }
            else
            {
                landPassiveOrbitLocked = false;
            }

            if (landPhase == LandingPhase.OrbitalDeorbit && !landDeorbitBurnActive)
            {
                bool shouldLogOrbitWatch = double.IsNaN(landLastWatchPe) ||
                                           Math.Abs(pe - landLastWatchPe) >= 500.0 ||
                                           (Time.fixedTime - landLastWatchLogTime) >= 30f;
                if (shouldLogOrbitWatch)
                {
                    landLastWatchPe = pe;
                    landLastWatchLogTime = Time.fixedTime;
                    var wtWatch = SFS.World.WorldTime.main;
                    double warpWatch = wtWatch != null ? wtWatch.timewarpSpeed : 1.0;
                    bool physWatch = rocket.physics != null && rocket.physics.PhysicsMode;
                    bool rcsWatch = rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value;
                    float thrWatch = (rocket.throttle != null && rocket.throttle.throttleOn.Value) ? rocket.throttle.throttlePercent.Value : 0f;
                    float turnWatch = rocket.arrowkeys != null ? rocket.arrowkeys.turnAxis.Value : 0f;
                    bool focusedWatch = IsPlayerFocusedRocket(rocket);
                    Debug.Log($"[SFSFlightProgram][Starship] OrbitWatch: Alt={altSeaLevel:0}m | Ap={ap:0}m | Pe={pe:0}m | Spd={totalSpeed:0.0}m/s | Warp={warpWatch:0.#}x | Phys={physWatch} | RCS={rcsWatch} | Thr={thrWatch:0.##} | Turn={turnWatch:0.##} | Focused={focusedWatch}");
                }
            }
        }
    }
}
