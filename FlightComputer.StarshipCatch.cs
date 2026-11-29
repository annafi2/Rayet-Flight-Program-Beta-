using System;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        float landCatchLastBellyGlideLogTime = -999f;

        void StepUnloadedBackgroundStarshipCatchWatchdog(Rocket rocket)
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
            ResolveCatchTargetFrame(
                rocket, planet, pos, planetRadius,
                out double liveTargetAngleRad, out _, out _, out _, out _, out _, out _);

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
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(liveTargetAngleRad - rocketAngleRad) * travelAngleSign;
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
                    CurrentDetailText = $"Catch Orbit [Rails] | T-Align:{timeToAlignSec:0}s | Alt:{SfsReflectionHelper.FormatMeters(altSeaLevel)}";
                }
            }
            else if (landPhase == LandingPhase.BellyflopCoast)
            {
                if (altSeaLevel <= GetStarshipReentryAlignAlt(hasAtmo, atmoHeight) + 2500.0)
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(rocket);
            }
        }

        void EvaluateStarshipCatchDeorbitWindow(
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
            double simTargetHeight,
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
                    out _, out _);
                ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);

                double minSimMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
                double bellyK = GetStarshipBellyDragFactor(true);
                double tailK = GetStarshipTailDragFactor(true);
                double flipAltForProbe = Math.Max(420.0, landLastFlipTriggerAlt);

                double mu = g * r * r;
                double vNow = Math.Max(0.1, vel.magnitude);
                double rPeProbe = planetRadius - atmoHeight * 0.25;
                double aProbe = 0.5 * (r + rPeProbe);
                double vTarget = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aProbe))));
                double dvProbe = Math.Max(15.0, Math.Min(vNow * 0.45, vNow - vTarget));
                Double2 trialVel = vNow > 1.0
                    ? new Double2(vel.x * ((vNow - dvProbe) / vNow), vel.y * ((vNow - dvProbe) / vNow))
                    : vel;

                bool hits = PredictBallisticImpactWithArc(
                    planet, pos, trialVel, planetRadius, simTargetHeight,
                    liveMass, bellyK, tailK, hasAtmo, atmoHeight, minHeatVel,
                    flipAltForProbe, travelAngleSign,
                    out _, out double pArcRad, out _, out _, out _,
                    activeMaxThrustForce, activeMaxMassFlow, minSimMass);

                if (!hits || pArcRad > Math.PI * 1.15)
                {
                    double rPeFallback = planetRadius - planetRadius * 0.08;
                    double aFallback = 0.5 * (r + rPeFallback);
                    double vTargetFallback = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aFallback))));
                    double dvFallback = Math.Max(dvProbe, Math.Min(vNow * 0.55, vNow - vTargetFallback));
                    Double2 fallbackVel = vNow > 1.0
                        ? new Double2(vel.x * ((vNow - dvFallback) / vNow), vel.y * ((vNow - dvFallback) / vNow))
                        : vel;

                    hits = PredictBallisticImpactWithArc(
                        planet, pos, fallbackVel, planetRadius, simTargetHeight,
                        liveMass, bellyK, tailK, hasAtmo, atmoHeight, minHeatVel,
                        flipAltForProbe, travelAngleSign,
                        out _, out pArcRad, out _, out _, out _,
                        activeMaxThrustForce, activeMaxMassFlow, minSimMass);
                    dvProbe = dvFallback;
                }

                if (hits && pArcRad <= Math.PI * 1.35)
                {
                    double planAccel = activeMaxAccel > 0.1 ? activeMaxAccel : 12.0;
                    double tBurnEst = dvProbe / planAccel;
                    double halfBurnArc = 0.5 * tBurnEst * omega;
                    double flipToRetroSec = Math.Max(6.0, Math.Min(50.0,
                        EstimateFlipTimeSeconds(150.0, effAngAccelDeg, effMaxRateDeg)));
                    double overshootMetersProbe = hasAtmo ? 500.0 : 0.0;
                    double overshootArc = overshootMetersProbe / Math.Max(1.0, planetRadius);
                    double minSafe = Math.Max(0.15, Math.Min(0.45, pArcRad * 0.45));

                    landStarshipProbeTravelArcRad = pArcRad;
                    landStarshipMinSafeArc = minSafe;
                    landStarshipIgniteArcRad = Math.Max(minSafe + 0.02, pArcRad - overshootArc + halfBurnArc + 0.015);
                    landStarshipAlignStartRad = Math.Max(landStarshipIgniteArcRad + 0.03, pArcRad - overshootArc + halfBurnArc + flipToRetroSec * omega + 0.04);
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

        void StepStarshipCatchTimewarpGuard(Rocket rocket, bool allowAutoStepUp)
        {
            if (!autoLandActive || landCompleted || rocket == null || SFS.World.WorldTime.main == null)
                return;

            if (allowAutoStepUp && (!IsPlayerFocusedRocket(rocket) || FlightComputerManager.AnyOtherComputerNeedsRealtime(this)))
                allowAutoStepUp = false;

            RefreshLandingComponentCache(rocket);

            if (!landPhaseInitialized)
            {
                landAutoPhysWarpActive = false;
                if (landLastFlipTriggerAlt > 1200.0)
                    landLastFlipTriggerAlt = 750.0;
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
            ResolveCatchTargetFrame(
                rocket, planet, pos, planetRadius,
                out double liveTargetAngleRad, out double groundSurfH, out double targetHoverBottomAGL, out _, out _, out _, out _);

            double simTargetHeight = groundSurfH + targetHoverBottomAGL;
            double altSeaLevel = r - planetRadius;
            double surfH = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(pos.y, pos.x)) : groundSurfH;
            double approxAGL = Math.Max(0.0, altSeaLevel - surfH - 4.0);
            double approxCatchAGL = Math.Max(0.0, approxAGL - targetHoverBottomAGL);
            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            double g = planet != null ? planet.GetGravity(r) : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01)
                g = 9.8;

            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out _);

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

                if (approxCatchAGL <= landLastFlipTriggerAlt + 450.0)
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

                if (altSeaLevel > atmoHeight * 0.85 || !allowAutoStepUp || !wt.realtimePhysics.Value)
                {
                    if (landAutoPhysWarpActive)
                    {
                        ForceStarshipRealtimeWarp(wt, 1.0);
                        landAutoPhysWarpActive = false;
                    }
                    return;
                }

                double vRadGlide = (pos.x * vel.x + pos.y * vel.y) / r;
                if (vRadGlide > -5.0)
                    return;

                Vector2 glideLocalUp = new Vector2((float)(pos.x / r), (float)(pos.y / r));
                Vector2 glideThrustAxis = GetRocketThrustAxis(rocket);
                float glideLiveAoA = vel.ToVector2.sqrMagnitude > 4f ? Vector2.Angle(glideThrustAxis, -vel.ToVector2.normalized) : 90f;
                float glideAngVel = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                if (Mathf.Abs(glideLiveAoA - 90f) > 35f || glideAngVel > 12f)
                {
                    if (landAutoPhysWarpActive)
                    {
                        ForceStarshipRealtimeWarp(wt, 1.0);
                        landAutoPhysWarpActive = false;
                    }
                    return;
                }

                double estFlipInSec = (approxCatchAGL - landLastFlipTriggerAlt) / Math.Max(1.0, -vRadGlide);
                double allowedPhysWarp = estFlipInSec > 18.0 ? 2.0 : 1.0;
                double curPhysWarp = wt.timewarpSpeed;
                if (allowedPhysWarp >= 2.0)
                {
                    if (curPhysWarp < 1.99)
                    {
                        try
                        {
                            DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, 2.0);
                            wt.SetState(2.0, true, false);
                            landAutoPhysWarpActive = true;
                        }
                        catch { }
                    }
                }
                else if (landAutoPhysWarpActive)
                {
                    ForceStarshipRealtimeWarp(wt, 1.0);
                    landAutoPhysWarpActive = false;
                }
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

            if (landPhase != LandingPhase.OrbitalDeorbit && landPhase != LandingPhase.BellyflopCoast)
                return;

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

            bool isOrbitWaitMode = landPhase == LandingPhase.OrbitalDeorbit;
            double activeSafeWarpAlt = isOrbitWaitMode ? orbitSafeWarpAlt : coastStopAlt;
            double timeToEventSec = double.PositiveInfinity;

            if (isOrbitWaitMode)
            {
                EvaluateStarshipCatchDeorbitWindow(
                    rocket, planet, pos, vel, r, planetRadius, g, vH,
                    hasAtmo, atmoHeight, 250.0, simTargetHeight, false,
                    out _, out _, out double alignStartRad, out _, out double minSafeDeorbitArc, out double omega);

                double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
                double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(liveTargetAngleRad - rocketAngleRad) * travelAngleSign;
                if (targetAheadRad < 0.0)
                    targetAheadRad += 2.0 * Math.PI;

                bool inAlignSector = targetAheadRad >= minSafeDeorbitArc &&
                                     targetAheadRad <= alignStartRad &&
                                     targetAheadRad < Math.PI * 1.65;
                if (inAlignSector)
                {
                    timeToEventSec = 0.0;
                }
                else
                {
                    double radToAlign = targetAheadRad >= alignStartRad
                        ? (targetAheadRad - alignStartRad)
                        : ((targetAheadRad + 2.0 * Math.PI) - alignStartRad);
                    timeToEventSec = Math.Max(0.0, radToAlign / omega);
                }

                if (vV < -1.0 && altSeaLevel > activeSafeWarpAlt)
                    timeToEventSec = Math.Min(timeToEventSec, (altSeaLevel - activeSafeWarpAlt) / (-vV));
            }
            else
            {
                timeToEventSec = ComputeBallisticTimeToAltitude(planet, pos, vel, planetRadius, activeSafeWarpAlt);
            }

            if (double.IsInfinity(timeToEventSec) || double.IsNaN(timeToEventSec))
                timeToEventSec = 9999.0;

            double maxWarpCap = 200.0;
            try
            {
                if (SFS.Base.planetLoader != null && SFS.Base.planetLoader.spaceCenter != null &&
                    SFS.Base.planetLoader.spaceCenter.address != null)
                {
                    maxWarpCap = SFS.World.WorldTime.MaxTimewarpSpeed;
                }
            }
            catch { maxWarpCap = 200.0; }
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
                    altSeaLevel, approxCatchAGL, landLastFlipTriggerAlt,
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
                    CurrentDetailText = $"Catch Orbit [Warp {dispWarp:0}x] | T-Align:{timeToEventSec:0}s | cAGL:{SfsReflectionHelper.FormatMeters(approxCatchAGL)}";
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
                        planet, pos, vel, planetRadius, simTargetHeight,
                        liveMassCoast, bellyKCoast, tailKCoast, hasAtmo, atmoHeight, 250.0,
                        landLastFlipTriggerAlt, vH >= 0.0 ? -1.0 : 1.0,
                        out double impAngC, out _, out _, out _, out _,
                        maxThrustC, maxMdotC, minMassCoast);
                    double errC = hitsCoast
                        ? SfsReflectionHelper.WrapAngleRadians(impAngC - liveTargetAngleRad) * planetRadius
                        : (SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - liveTargetAngleRad) * planetRadius);
                    int bSignC = ResolveBellySign(vH, retroDeg);
                    float tgtCoast = ComputeBellyflopGlidePitch(
                        velF, localUp, bSignC, altSeaLevel, approxCatchAGL, landLastFlipTriggerAlt, atmoHeight, atmoHeight * 0.333,
                        vel.magnitude, 220.0, errC, landFilteredPredErrDot, vH,
                        0f, 0f, true, out _);
                    CurrentDetailText = $"Catch Coast [Warp {dispWarp:0}x] | T-Atmo:{timeToEventSec:0}s | cAGL:{SfsReflectionHelper.FormatMeters(approxCatchAGL)} | Err:{SfsReflectionHelper.FormatMeters(errC)} | P:{currentPitch:0.#}/{tgtCoast:0.#}°";
                }
            }
        }

        void StepStarshipCatchOrbitalDeorbit(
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
            double catchAGL,
            double reentryAlignAlt,
            double liveTargetAngleRad,
            double simTargetHeight,
            double rocketAngleRad,
            double vV,
            double vH,
            double totalSpeed,
            double ap,
            double pe,
            bool hasAtmo,
            double atmoHeight,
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
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(liveTargetAngleRad - rocketAngleRad) * travelAngleSign;
            if (targetAheadRad < 0.0)
                targetAheadRad += 2.0 * Math.PI;

            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
            float retroErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, retroDeg));

            double guardOvershootM = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRad) * planetRadius
                : double.PositiveInfinity;
            bool aeroNotCritical = liveAeroTemp < 25.0f && maxPartHeatRatio < 0.45f;
            bool keepDeorbitInUpperAtmo = landDeorbitBurnActive &&
                                          altSeaLevel > atmoHeight * 0.78 &&
                                          targetAheadRad < Math.PI * 1.65 &&
                                          guardOvershootM > 3000.0 &&
                                          aeroNotCritical;

            if (hasAtmo && altSeaLevel < atmoHeight * 0.92 && impactHitsSurface && vV < -5.0 && !keepDeorbitInUpperAtmo)
            {
                SetRocketThrottle(rocket, 0f);
                if (rocket.throttle != null)
                {
                    rocket.throttle.throttlePercent.Value = 0f;
                    rocket.throttle.throttleOn.Value = false;
                }
                if (landAutoOrbitalWarpActive)
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
                else
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                landDeorbitBurnActive = false;
                landDeorbitAlignActive = false;
                landBellyDeorbitDone = true;
                landPhase = LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                landCatchLastBellyGlideLogTime = -999f;
                int bellySignImmediate = ResolveBellySign(vH, retroDeg);
                ComputeBellyflopDynamicTransition(
                    planet, hasAtmo, atmoHeight, simTargetHeight, g, liveMass, minHeatVel,
                    out double immUpperAtmo, out _, out double immVSubsonic);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeBellyflopGlidePitch(
                    velF, localUp, bellySignImmediate, altSeaLevel, catchAGL, flipTriggerAlt, atmoHeight, immUpperAtmo,
                    totalSpeed, immVSubsonic, predictedError, landFilteredPredErrDot, vH,
                    liveAeroTemp, maxPartHeatRatio, false, out _);
                nextDetailTextTime = 0f;
                LogStarshipDeorbitExit("catchAtmoCutoff", altSeaLevel, ap, pe, predictedError, guardOvershootM, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
                return;
            }

            if (!landDeorbitBurnActive)
            {
                EvaluateStarshipCatchDeorbitWindow(
                    rocket, planet, pos, vel, r, planetRadius, g, vH,
                    hasAtmo, atmoHeight, minHeatVel, simTargetHeight, false,
                    out bool probeHits, out double probeTravelArcRad,
                    out double alignStartRad, out double igniteArcRad, out double minSafeDeorbitArc, out double omega);

                SetRocketThrottle(rocket, 0f);
                if (rocket.throttle != null)
                {
                    rocket.throttle.throttlePercent.Value = 0f;
                    rocket.throttle.throttleOn.Value = false;
                }

                bool inTargetSector = targetAheadRad >= minSafeDeorbitArc && targetAheadRad < Math.PI * 1.65;
                bool inAlignWindow = probeHits
                    ? (inTargetSector && targetAheadRad <= alignStartRad)
                    : (targetAheadRad >= 0.35 && targetAheadRad <= 1.55);
                if (landDeorbitAlignActive && targetAheadRad >= minSafeDeorbitArc * 0.6 && targetAheadRad <= alignStartRad + 0.15)
                    inAlignWindow = true;

                double minIgniteArc = Math.Max(0.22, minSafeDeorbitArc * 0.75);
                bool triggerIgnite = probeHits
                    ? (targetAheadRad >= minIgniteArc && targetAheadRad <= igniteArcRad && targetAheadRad < Math.PI * 1.55)
                    : (targetAheadRad >= Math.Max(0.35, minIgniteArc) && targetAheadRad <= 1.15);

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
                    ManageAutoLandEntryRcs(rocket, retroErr, true, retroErr > 8.0f);

                    if (triggerIgnite)
                    {
                        landDeorbitBurnActive = true;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] DeorbitIgnite: Alt={altSeaLevel:0}m | Pe={pe:0}m | targetAheadDeg={targetAheadRad * (180.0 / Math.PI):0.0}° | igniteArcDeg={igniteArcRad * (180.0 / Math.PI):0.0}° | retroErr={retroErr:0.0}°");
                        MsgDrawer.main.Log(Localization.T(
                            "Starship Catch: Deorbit Burn dimulai!",
                            "Starship Catch: Deorbit Burn ignited!"));
                    }
                    else if (CanUpdateDetailText())
                    {
                        double alignErrM = (probeTravelArcRad - targetAheadRad) * planetRadius;
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchAlign", catchAGL, alignErrM, currentPitch, retroDeg, flipTriggerAlt, 0f);
                    }
                }
                else
                {
                    landDeorbitAlignActive = false;
                    if (timeToAlignSec <= 25.0)
                    {
                        currentSteering = SteeringMode.Retrograde;
                        ManageAutoLandEntryRcs(rocket, retroErr, true, retroErr > 8.0f);
                    }
                    else
                    {
                        currentSteering = SteeringMode.Manual;
                        currentTurnOutput = 0f;
                        if (rocket.arrowkeys != null)
                        {
                            rocket.arrowkeys.turnAxis.Value = 0f;
                            rocket.arrowkeys.rcs.Value = false;
                        }
                        landAutoEnabledRcs = false;
                    }
                    StepStarshipCatchTimewarpGuard(rocket, true);
                    if (CanUpdateDetailText())
                    {
                        double curW = SFS.World.WorldTime.main != null && !SFS.World.WorldTime.main.realtimePhysics.Value
                            ? SFS.World.WorldTime.main.timewarpSpeed
                            : 1.0;
                        CurrentDetailText = $"Catch Orbit [Warp {curW:0}x] | T-Align:{timeToAlignSec:0}s | cAGL:{SfsReflectionHelper.FormatMeters(catchAGL)}";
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
            ManageAutoLandEntryRcs(rocket, retroErr, true, retroErr > 8.0f);

            double targetOvershootMeters = hasAtmo ? 500.0 : 0.0;
            double trueOvershootMeters = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRad) * planetRadius
                : double.PositiveInfinity;
            bool capturedOnTarget = impactHitsSurface &&
                                    pe <= atmoHeight * 0.70 &&
                                    targetAheadRad < Math.PI * 1.65 &&
                                    impactTravelArcRad < Math.PI * 1.65 &&
                                    trueOvershootMeters <= targetOvershootMeters;
            bool extremeVerticalCutoff = impactHitsSurface && pe < -planetRadius * 0.85 && Math.Abs(vH) < 80.0;
            if (capturedOnTarget || extremeVerticalCutoff)
            {
                SetRocketThrottle(rocket, 0f);
                if (rocket.throttle != null)
                {
                    rocket.throttle.throttlePercent.Value = 0f;
                    rocket.throttle.throttleOn.Value = false;
                }
                landAutoOrbitalWarpActive = false;
                landAutoPhysWarpActive = false;
                landDeorbitBurnActive = false;
                landDeorbitAlignActive = false;
                landBellyDeorbitDone = true;
                landPhase = altSeaLevel > reentryAlignAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                landCatchLastBellyGlideLogTime = -999f;
                int bellySignDone = ResolveBellySign(vH, retroDeg);
                ComputeBellyflopDynamicTransition(
                    planet, hasAtmo, atmoHeight, simTargetHeight, g, liveMass, minHeatVel,
                    out double doneUpperAtmo, out _, out double doneVSubsonic);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeBellyflopGlidePitch(
                    velF, localUp, bellySignDone, altSeaLevel, catchAGL, flipTriggerAlt, atmoHeight, doneUpperAtmo,
                    totalSpeed, doneVSubsonic, predictedError, landFilteredPredErrDot, vH,
                    liveAeroTemp, maxPartHeatRatio, altSeaLevel > reentryAlignAlt, out _);
                nextDetailTextTime = 0f;
                LogStarshipDeorbitExit(capturedOnTarget ? "catchCapturedOnTarget" : "catchExtremeVertical", altSeaLevel, ap, pe, predictedError, trueOvershootMeters, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
                MsgDrawer.main.Log(Localization.T(
                    $"Deorbit Catch selesai! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}",
                    $"Catch Deorbit complete! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}"));
                return;
            }

            float deorbitThr = 0f;
            if (retroErr <= 12.0f && effectiveMaxAccel > 0.01)
            {
                double remOvershoot = trueOvershootMeters - targetOvershootMeters;
                double taperSpan = Math.Max(4000.0, planetRadius * 0.12);
                if (!impactHitsSurface || pe > atmoHeight * 0.70 || remOvershoot > taperSpan)
                {
                    deorbitThr = 1.0f;
                }
                else
                {
                    float taperT = Mathf.Clamp01((float)(remOvershoot / taperSpan));
                    deorbitThr = Mathf.Lerp(0.01f, 1.0f, taperT);
                }

                if (impactHitsSurface && !double.IsInfinity(remOvershoot) && remOvershoot > 0.0)
                {
                    float fdtDeorbit = Mathf.Max(0.002f, Time.fixedDeltaTime);
                    double arcPerDv = Math.Max(400.0, (planetRadius / Math.Max(50.0, totalSpeed)) * 12.0);
                    double singleTickThrCap = (remOvershoot / arcPerDv) / Math.Max(0.1, effectiveMaxAccel * fdtDeorbit * 3.5);
                    deorbitThr = Mathf.Min(deorbitThr, Mathf.Clamp((float)singleTickThrCap, 0.004f, 1.0f));
                }
            }
            SetRocketThrottle(rocket, deorbitThr);

            if (CanUpdateDetailText())
            {
                double dispErr = impactHitsSurface ? (trueOvershootMeters - targetOvershootMeters) : predictedError;
                CurrentDetailText = FormatBellyflopDebugText(
                    "CatchDeorbit", catchAGL, dispErr, currentPitch, retroDeg, flipTriggerAlt, deorbitThr);
            }
        }

        void StepStarshipCatchPhysics(Rocket rocket)
        {
            if (rocket == null)
                return;

            if (!IsPlayerFocusedRocket(rocket) &&
                (rocket.rb2d == null || (rocket.physics != null && !rocket.physics.PhysicsMode)))
            {
                StepUnloadedBackgroundStarshipCatchWatchdog(rocket);
                return;
            }
            if (wasUnloadedBackgroundRails)
                OnReloadedFromBackgroundRails(rocket);

            if (!landPhaseInitialized)
            {
                landAutoPhysWarpActive = false;
                if (landLastFlipTriggerAlt > 1200.0)
                    landLastFlipTriggerAlt = 750.0;
            }

            if (landPhase != LandingPhase.BellyflopCoast && landPhase != LandingPhase.BellyflopGlide)
                landCoastWarpDropped = false;

            if (!TryGetLivePlanetaryKinematics(rocket, out SFS.WorldBase.Planet planet, out Double2 pos, out Double2 vel, out Double2 upD, out Double2 rightD))
            {
                ResetAutoLandState();
                return;
            }

            RefreshLandingComponentCache(rocket);

            double r = pos.magnitude;
            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - rocket.location.Value.Height);
            double g = planet != null
                ? planet.GetGravity(r)
                : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01)
                g = 9.8;

            ResolveCatchTargetFrame(
                rocket, planet, pos, planetRadius,
                out double liveTargetAngleRad, out double targetSurfHeight, out double targetHoverBottomAGL,
                out double resolvedArmAlt, out bool towerFound, out bool linkedToTower, out float towerCatchBoxRadius);

            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double surfaceHeight = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, rocketAngleRad) : targetSurfHeight;

            double altSeaLevel = r - planetRadius;
            double comAboveLocalTerrain = altSeaLevel - surfaceHeight;

            double deltaPhi = SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - liveTargetAngleRad);
            double signedDistToTarget = deltaPhi * planetRadius;

            double padRadius = planetRadius + targetSurfHeight;
            Double2 padPos = new Double2(padRadius * Math.Cos(liveTargetAngleRad), padRadius * Math.Sin(liveTargetAngleRad));
            double xErrToPad = Math.Abs(deltaPhi) < 0.25
                ? Double2.Dot(new Double2(padPos.x - pos.x, padPos.y - pos.y), rightD)
                : signedDistToTarget;
            landLastPadErrMeters = xErrToPad;
            double vX = Double2.Dot(vel, rightD);
            double vY = Double2.Dot(vel, upD);
            const double starshipCatchTerminalAlt = 65.0;

            double comAboveRef = Math.Abs(signedDistToTarget) < 20.0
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
            double catchAGL = trueAGL - targetHoverBottomAGL;
            double effCatchAGL = Math.Max(0.0, catchAGL);
            double simTargetHeight = targetSurfHeight + targetHoverBottomAGL;

            if (landCatchLinkedTowerRocket != null && trueAGL <= 450.0 &&
                (landCatchLinkedTowerRocket.physics == null || landCatchLinkedTowerRocket.physics.PhysicsMode || landCatchLinkedTowerRocket.rb2d != null))
            {
                MechazillaCatchClamp.EnsurePassThrough(rocket, landCatchLinkedTowerRocket);
            }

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

            double maxSuccessSpeed = Math.Max((double)landCatchDescentSpeed * 2.5, 6.0);
            const float failImpactTiltDeg = 20.0f;

            if (activeMaxAccel <= 0.01 && !hasDisabledEngines &&
                (activeEngineCount == 0 ? GetRocketFuelPercent(rocket, false) <= 0.05f : GetRocketFuelPercent(rocket, true) <= 0.05f))
            {
                landAbortedByFailure = !(IsRocketOnSurface(rocket) && Mathf.Abs(currentPitch) <= failImpactTiltDeg && totalSpeed <= maxSuccessSpeed);
                AbortAutoLandCutoff(
                    rocket,
                    "Fuel Empty Cutoff | Thr: 0%",
                    Localization.T("Starship Catch: Bahan bakar habis.", "Starship Catch: Out of fuel."));
                return;
            }

            double effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            ComputeAdaptivePhaseAltitudes(
                twr, g, vDown, effAngAccelDeg, effMaxRateDeg,
                out double adaptiveFlareAlt, out _, out double adaptiveTerminalAlt,
                out _, out _, out double adaptiveIgnBufferAlt,
                out _, out _, out _);

            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;

            if (landPhase != LandingPhase.OrbitalDeorbit)
            {
                bool nearGroundAgl = trueAGL <= 3.0;
                bool groundFail = nearGroundAgl &&
                                  ((onSurface || trueAGL <= 0.6) &&
                                   !(landPhase == LandingPhase.BellyflopFlip && !onSurface) &&
                                   Mathf.Abs(currentPitch) > failImpactTiltDeg);
                bool rollover = nearGroundAgl && trueAGL < 1.2 && (onSurface || Math.Abs(vV) < 2.0) && Mathf.Abs(currentPitch) > 65f;
                if (groundFail || rollover)
                {
                    landAbortedByFailure = true;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Catch Abort | AGL:{trueAGL:F1}m Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"Starship Catch GAGAL: Menyentuh permukaan miring ({Mathf.Abs(currentPitch):0.#}°)!",
                            $"Starship Catch FAILED: Ground impact ({Mathf.Abs(currentPitch):0.#}°)!"));
                    return;
                }

                if (onWater && trueAGL <= 12.0)
                {
                    landAbortedByFailure = Mathf.Abs(currentPitch) > failImpactTiltDeg || totalSpeed > maxSuccessSpeed * 1.5;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Splashdown | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"Starship Catch GAGAL: Terjatuh ke air ({totalSpeed:0.#} m/s)!",
                            $"Starship Catch FAILED: Water splashdown ({totalSpeed:0.#} m/s)!"));
                    return;
                }
            }

            if (activeMaxAccel <= 0.01 && !landWarnedNoThrust)
            {
                landWarnedNoThrust = true;
                MsgDrawer.main.Log(Localization.T(
                    hasDisabledEngines ? "Starship Catch: Tidak ada mesin aktif!" : "Starship Catch: Mesin/BB habis!",
                    hasDisabledEngines ? "Starship Catch: No active engine enabled!" : "Starship Catch: No active engine or fuel!"));
            }

            float twrBlend = Mathf.Clamp01((float)((twr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;

            const double expectedHoverslamCos = 0.906;
            double curveCos = landPhase == LandingPhase.TerminalAlignment ? 1.0 : expectedHoverslamCos;
            double accelForPlan = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double thrustForPlan = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : accelForPlan * liveMass;
            double mdotForPlan = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
            double minFinalMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - 3.0), 3.0, g,
                liveMass, minFinalMass, thrustForPlan * nominalThrottle * curveCos,
                mdotForPlan * nominalThrottle, maxCurveDecel,
                out _, out _, out _);

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out double ap, out double pe);
            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out _);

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
            EvaluateReentryHeating(planet, pos, vel, out float liveAeroTemp, out float minHeatVel);
            ReadRocketThermalState(rocket, out _, out float maxPartHeatRatio);

            ComputeBellyflopDynamicTransition(
                planet, hasAtmo, atmoHeight, simTargetHeight, g, liveMass, minHeatVel,
                out double bellyUpperAtmoAlt, out double vTermBelly, out double vSubsonicRef);
            double flipTriggerAlt = ComputeBellyflopFlipTriggerAlt(
                planet, hasAtmo, atmoHeight, Math.Max(0.0, altSeaLevel - targetHoverBottomAGL), vTermBelly, adaptiveTerminalAlt,
                vDown, vH, g, liveMass, minFinalMass, thrustForPlan, mdotForPlan,
                liveAtmoDensity, starshipBellyDrag, currentPitch, effAngAccelDeg, effMaxRateDeg,
                adaptiveIgnBufferAlt, adaptiveFlareAlt);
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
                    impactHitsSurface = PredictBallisticImpactWithArc(
                        planet, pos, vel, planetRadius, simTargetHeight,
                        liveMass, starshipBellyDrag, postFlipTailDrag, hasAtmo, atmoHeight, minHeatVel,
                        flipTriggerAlt, travelAngleSign,
                        out impactAngleRad, out impactTravelArcRad, out _, out _, out _,
                        activeMaxThrustForce, activeMaxMassFlow, minFinalMass);

                    predictedError = impactHitsSurface
                        ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - liveTargetAngleRad) * planetRadius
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
                                     effCatchAGL <= flipTriggerAlt ||
                                     effCatchAGL <= 420.0 ||
                                     catchAGL <= starshipCatchTerminalAlt + 25.0;

            double travelAngleSignMain = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRadMain = SfsReflectionHelper.WrapAngleRadians(liveTargetAngleRad - rocketAngleRad) * travelAngleSignMain;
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
                landFlipElapsed = 0f;
                landStarshipPitchSlewVel = 0f;
                landCatchLastBellyGlideLogTime = -999f;
                landFlipGimbalAssistLatched = false;
                landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;

                if (catchAGL <= starshipCatchTerminalAlt && vV < 2.0)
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

                Debug.Log($"[SFSFlightProgram][StarshipCatch] Init: phase={landPhase} | Alt={altSeaLevel:0}m | cAGL={catchAGL:0}m | Tower={towerFound}(linked={linkedToTower}) | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmEst={resolvedArmAlt:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Pe={pe:0}m | Err={predictedError:0}m | flipAlt={flipTriggerAlt:0}m");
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
                        StepStarshipCatchOrbitalDeorbit(
                            rocket, planet, pos, vel, velF, localUp,
                            r, planetRadius, g, altSeaLevel, effCatchAGL, coastStopAlt,
                            liveTargetAngleRad, simTargetHeight, rocketAngleRad,
                            vV, vH, totalSpeed, ap, pe, hasAtmo, atmoHeight,
                            liveMass, minHeatVel, liveAeroTemp, maxPartHeatRatio,
                            flipTriggerAlt, effectiveMaxAccel, impactHitsSurface,
                            impactTravelArcRad, predictedError, currentPitch);
                    }
                    else
                    {
                        SetRocketThrottle(rocket, 0f);
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                        landDeorbitBurnActive = false;
                        landDeorbitAlignActive = false;
                        landBellyDeorbitDone = true;
                        landPhase = altSeaLevel > coastStopAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                        landBurnPitchInit = false;
                        nextDetailTextTime = 0f;
                        LogStarshipDeorbitExit("catchSkipped", altSeaLevel, ap, pe, predictedError, initOvershootMeters, targetAheadRadMain, impactTravelArcRad, landDragScaleFactor);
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
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }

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
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float retroDegCoast = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySignCoast = ResolveBellySign(vH, retroDegCoast);
                    currentSteering = SteeringMode.FixedPitch;
                    float rawCoastPitch = ComputeBellyflopGlidePitch(
                        velF, localUp, bellySignCoast, altSeaLevel, effCatchAGL, flipTriggerAlt, atmoHeight, bellyUpperAtmoAlt,
                        totalSpeed, vSubsonicRef, predictedError, landFilteredPredErrDot, vH,
                        liveAeroTemp, maxPartHeatRatio, true, out _);
                    targetFixedPitch = rawCoastPitch;
                    landBurnPitchInit = true;

                    float coastAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                    ManageAutoLandEntryRcs(rocket, coastAttErr, !IsOnRailsTimewarp(), coastAttErr > 4.0f && !IsOnRailsTimewarp());

                    StepStarshipCatchTimewarpGuard(rocket, true);
                    break;
                }

                case LandingPhase.BellyflopGlide:
                case LandingPhase.EntryBurn:
                case LandingPhase.Glide:
                {
                    landPhase = LandingPhase.BellyflopGlide;
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }

                    bool triggerFlip = (vV < -1.0 && (effCatchAGL <= flipTriggerAlt || (hasAtmo && effCatchAGL <= 420.0))) ||
                                       catchAGL <= starshipCatchTerminalAlt + 25.0;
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
                        landPhase = LandingPhase.BellyflopFlip;
                        landFlipElapsed = 0f;
                        landFlipGimbalAssistLatched = false;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        landSmoothedThrottle = 0f;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] FlipStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | Err={predictedError:0}m | xErr={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.0}° | FlipAlt={flipTriggerAlt:0}m");
                        break;
                    }

                    float retroDegBelly = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySign = ResolveBellySign(vH, retroDegBelly);
                    bool holdPureBroadside = hasAtmo && altSeaLevel > atmoHeight * 0.94;
                    bool heatShieldLockGlide = holdPureBroadside ||
                                               maxPartHeatRatio >= AutoLandTuning.BellyflopEmergencyHeatRatio * 0.85f ||
                                               liveAeroTemp >= 1100.0f;

                    currentSteering = SteeringMode.FixedPitch;
                    float rawBellyGlidePitch = ComputeBellyflopGlidePitch(
                        velF, localUp, bellySign, altSeaLevel, effCatchAGL, flipTriggerAlt, atmoHeight, bellyUpperAtmoAlt,
                        totalSpeed, vSubsonicRef, predictedError, landFilteredPredErrDot, vH,
                        liveAeroTemp, maxPartHeatRatio, holdPureBroadside, out float progradeTrimDeg);
                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }
                    if (heatShieldLockGlide)
                    {
                        targetFixedPitch = Mathf.DeltaAngle(
                            0f,
                            Mathf.SmoothDampAngle(targetFixedPitch, rawBellyGlidePitch, ref landStarshipPitchSlewVel, 0.30f, 28f, fdt));
                    }
                    else
                    {
                        targetFixedPitch = Mathf.DeltaAngle(
                            0f,
                            Mathf.SmoothDampAngle(targetFixedPitch, rawBellyGlidePitch, ref landStarshipPitchSlewVel, 0.42f, 20f, fdt));
                    }

                    float bellyGlideErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                    ManageAutoLandEntryRcs(rocket, bellyGlideErr, true, bellyGlideErr > 6.0f);
                    StepStarshipCatchTimewarpGuard(rocket, true);

                    if (Time.fixedTime - landCatchLastBellyGlideLogTime >= 4.0f)
                    {
                        landCatchLastBellyGlideLogTime = Time.fixedTime;
                        int glideLogSign = Math.Abs(vH) >= 8.0 ? Math.Sign(vH) : (bellySign != 0 ? bellySign : 1);
                        double alongErrLog = -predictedError * glideLogSign;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BellyGlide: cAGL={catchAGL:0}m | Err={predictedError:0}m | AlongErr={alongErrLog:0}m | Trim={progradeTrimDeg:+0.0;-0.0;0.0}° | P={currentPitch:0.0}/{targetFixedPitch:0.0}° | vX={vX:0.0} | vY={vY:0.0} | Heat={liveAeroTemp:0}C({maxPartHeatRatio * 100f:0}%) | D={landDragScaleFactor:0.00}");
                    }

                    if (CanUpdateDetailText())
                    {
                        var wtGlide = SFS.World.WorldTime.main;
                        string warpTag = (wtGlide != null && wtGlide.realtimePhysics.Value && wtGlide.timewarpSpeed > 1.01)
                            ? $" [Phys {wtGlide.timewarpSpeed:0}x]"
                            : "";
                        float liveAoA = velF.sqrMagnitude > 4f ? Vector2.Angle(thrustAxis, -velF.normalized) : 90f;
                        CurrentDetailText = $"CatchGlide{warpTag} | cAGL:{SfsReflectionHelper.FormatMeters(effCatchAGL)} | AoA:{liveAoA:0}° | Trim:{progradeTrimDeg:+0.0;-0.0;0.0}° | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0.#}/{targetFixedPitch:0.#}°";
                    }
                    break;
                }

                case LandingPhase.BellyflopFlip:
                {
                    landFlipElapsed += fdt;
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    float tiltFromUp = Mathf.Abs(currentPitch);
                    float uprightDot = Vector2.Dot(thrustAxis, localUp);

                    float flipLeadPitch = 0f;
                    if (tiltFromUp <= 45.0f && Math.Abs(xErrToPad) <= 2200.0)
                    {
                        double hEst = Math.Max(50.0, effCatchAGL - 10.0);
                        double tGoFlip = Math.Max(3.0, (2.0 * hEst) / Math.Max(vDown + 9.0, 15.0));
                        double axFlipEst = (6.0 * xErrToPad) / (tGoFlip * tGoFlip) - (4.0 * vX) / tGoFlip;
                        float rawLead = Mathf.Clamp(
                            (float)(Math.Atan2(axFlipEst, Math.Max(g, effectiveMaxAccel * 0.5)) * (180.0 / Math.PI)),
                            -14.0f, 14.0f);
                        float leadBlend = 1f - SmoothStep01(20.0f, 45.0f, tiltFromUp);
                        flipLeadPitch = rawLead * leadBlend;
                    }

                    float cmdPitch = (totalSpeed < 25.0 || vV >= -1.0) ? 0f : flipLeadPitch;

                    double brakePlanThr = Math.Max(nominalThrottle, 0.88);
                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - 3.0), 3.0, g,
                        liveMass, minFinalMass, thrustForPlan * brakePlanThr * 0.92,
                        mdotForPlan * brakePlanThr, maxCurveDecel,
                        out double dBrakeReq, out _, out _);
                    bool urgentFlip = effCatchAGL <= dBrakeReq * 1.25 + 140.0;

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float flipSmoothTime = urgentFlip ? 0.24f : 0.36f;
                    float flipMaxDegPerSec = urgentFlip ? 54.0f : 42.0f;
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, flipSmoothTime, flipMaxDegPerSec, fdt));

                    if (HasUsableRcs(rocket) && !rocket.arrowkeys.rcs.Value)
                    {
                        rocket.arrowkeys.rcs.Value = true;
                        landAutoEnabledRcs = true;
                    }
                    float flipAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    ManageAutoLandEntryRcs(rocket, flipAttErr, true, true);

                    float curAngVelAbs = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                    bool calibratedForBurn = tiltFromUp <= 24.0f && uprightDot >= 0.91f && curAngVelAbs <= 24.0f;
                    bool lowAltSafetyHandover = (uprightDot >= 0.80f && effCatchAGL <= dBrakeReq * 1.10 + 75.0) ||
                                                (catchAGL <= starshipCatchTerminalAlt && tiltFromUp <= 35.0f);
                    if (calibratedForBurn || lowAltSafetyHandover)
                    {
                        LandingPhase nextPhase = catchAGL <= starshipCatchTerminalAlt ? LandingPhase.TerminalAlignment : LandingPhase.LandingBurn;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] LandBurnStart: nextPhase={nextPhase} | cAGL={catchAGL:0}m | AGL={trueAGL:0}m | xErr={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.0}°");
                        landPhase = nextPhase;
                        landBurnPitchInit = true;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float hoverThr = effectiveMaxAccel > 0.01 ? (float)(g / effectiveMaxAccel) : 0.4f;
                    float flipThr = 0f;

                    if (vV > -2.0 || effectiveMaxAccel <= 0.01)
                    {
                        flipThr = 0f;
                        landSmoothedThrottle = 0f;
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                    }
                    else if (uprightDot > -0.15f)
                    {
                        float baseFlipThr = Mathf.Clamp(hoverThr * (urgentFlip ? 1.30f : 1.05f), 0.14f, 0.55f);
                        if (tiltFromUp > 45.0f && curAngVelAbs < 10.0f)
                            baseFlipThr = Mathf.Clamp(Mathf.Max(baseFlipThr, hoverThr * 1.35f), 0.18f, 0.62f);

                        if (tiltFromUp <= 35.0f)
                        {
                            float uprightT = Mathf.Clamp01((35.0f - tiltFromUp) / 15.0f);
                            float exitThr = urgentFlip
                                ? Mathf.Clamp(hoverThr * 1.60f, 0.25f, 0.85f)
                                : Mathf.Clamp(hoverThr * 0.95f, 0.12f, 0.48f);
                            baseFlipThr = Mathf.Lerp(baseFlipThr, exitThr, uprightT);
                        }

                        if (vV > -14.0)
                            baseFlipThr = Mathf.Min(baseFlipThr, Mathf.Clamp(hoverThr * 0.72f, 0.12f, 0.35f));

                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, baseFlipThr, AutoLandTuning.ThrottleSlewPerSec * 1.25f * fdt);
                        flipThr = landSmoothedThrottle;
                    }
                    else
                    {
                        flipThr = 0f;
                        landSmoothedThrottle = 0f;
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                    }
                    SetRocketThrottle(rocket, flipThr);

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchFlip", catchAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, flipThr);
                    }
                    break;
                }

                case LandingPhase.LandingBurn:
                {
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    bool hasGuideFuel = GetRocketFuelPercent(rocket, true) > 4.0f;
                    try
                    {
                        if (SFS.World.SandboxSettings.main != null &&
                            SFS.World.SandboxSettings.main.settings != null &&
                            SFS.World.SandboxSettings.main.settings.infiniteFuel)
                            hasGuideFuel = true;
                    }
                    catch { }

                    double maxGuideRange = Math.Max(500.0, Math.Min(2200.0, effCatchAGL * 1.80 + 250.0));
                    bool guideToPad = hasGuideFuel && Math.Abs(xErrToPad) <= maxGuideRange;
                    float lowAltTiltT = SmoothStep01((float)starshipCatchTerminalAlt, 250.0f, (float)effCatchAGL);
                    float phiMax = Mathf.Lerp(5.0f, 14.0f, lowAltTiltT);
                    if (guideToPad && effCatchAGL > 250.0 && Math.Abs(xErrToPad) > 30.0)
                    {
                        float highAltT = SmoothStep01(250.0f, 350.0f, (float)effCatchAGL);
                        float errAuthT = SmoothStep01(30.0f, 60.0f, (float)Math.Abs(xErrToPad));
                        float highPhi = Mathf.Lerp(14.0f, 34.0f, highAltT * errAuthT);
                        phiMax = Mathf.Max(phiMax, highPhi);
                    }
                    else if (effCatchAGL > 250.0)
                    {
                        float midPhi = Mathf.Lerp(14.0f, 24.0f, SmoothStep01(250.0f, 450.0f, (float)effCatchAGL));
                        phiMax = Mathf.Max(phiMax, midPhi);
                    }
                    if (effCatchAGL > 140.0 && Math.Abs(vX) > 18.0)
                    {
                        float highVxBoost = 10.0f *
                                            SmoothStep01(18.0f, 53.0f, (float)Math.Abs(vX)) *
                                            SmoothStep01(140.0f, 280.0f, (float)effCatchAGL);
                        phiMax = Mathf.Min(35.0f, phiMax + highVxBoost);
                    }

                    const double vTermEntrySpeed = 9.0;
                    double hToTerm = Math.Max(0.0, effCatchAGL - starshipCatchTerminalAlt);
                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - vTermEntrySpeed), vTermEntrySpeed, g,
                        liveMass, minFinalMass, thrustForPlan * nominalThrottle * expectedHoverslamCos,
                        mdotForPlan * nominalThrottle, maxCurveDecel,
                        out _, out double aNomToTerm, out _);
                    double aKinToTerm = hToTerm > 1.0
                        ? Math.Max(0.0, vDown * vDown - vTermEntrySpeed * vTermEntrySpeed) / (2.0 * hToTerm)
                        : 0.0;
                    double safeNomDecel = Math.Max(1.8, Math.Min(aNomToTerm, Math.Max(1.8, effectiveMaxAccel * 0.80 - g)));
                    double burnCurveDecel = (guideToPad && Math.Abs(xErrToPad) > 15.0 && effCatchAGL <= 2000.0)
                        ? Math.Min(safeNomDecel, Math.Max(0.8, aKinToTerm * 0.90))
                        : safeNomDecel;
                    double vTargetBurn = -Math.Sqrt(vTermEntrySpeed * vTermEntrySpeed + 2.0 * burnCurveDecel * hToTerm);
                    double ffBlend = Mathf.Clamp01((float)((vDown - (Math.Abs(vTargetBurn) - 4.0)) / 4.0));
                    double ffCurve = burnCurveDecel * ffBlend;

                    double hToZemAim = Math.Max(10.0, effCatchAGL - 14.0);
                    double tGo = Math.Max(2.8, (2.0 * hToZemAim) / Math.Max(vDown + 6.0, 12.0));
                    double brakeTriggerVx = Math.Max(8.0, tGo * 3.0);
                    float lateAltBlend = 1.0f - SmoothStep01(75.0f, 155.0f, (float)effCatchAGL);
                    float lateVxBlend = SmoothStep01((float)(brakeTriggerVx * 0.80), (float)(brakeTriggerVx * 1.25), (float)Math.Abs(vX));
                    float lateBrakeBlend = lateAltBlend * lateVxBlend;
                    double axZemBurn = (6.0 * xErrToPad) / (tGo * tGo) - (4.0 * vX) / tGo;
                    double kBrake = Math.Abs(vX) > 12.0 ? 1.65 : 1.25;
                    double axBrakeBurn = -kBrake * vX;
                    double axHoriz = guideToPad
                        ? (axZemBurn + (axBrakeBurn - axZemBurn) * lateBrakeBlend)
                        : axBrakeBurn;
                    double axCmd = axHoriz - 0.14 * landFilteredVhDot;

                    if (vDown > Math.Abs(vTargetBurn) + 5.0)
                    {
                        float brakeUrgency = Mathf.Clamp01((float)((vDown - (Math.Abs(vTargetBurn) + 5.0)) / 12.0));
                        float minUrgentPhi = Math.Abs(vX) > 15.0 ? 14.0f : 10.0f;
                        phiMax = Mathf.Lerp(phiMax, Mathf.Min(phiMax, minUrgentPhi), brakeUrgency);
                    }

                    double cosTiltNow = Math.Max(0.70, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                    double aThrustVert = Math.Max(
                        g,
                        Math.Max(effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosTiltNow, g + burnCurveDecel * 0.5));

                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    bool recoverFlip = uprightDot < 0.35f || Mathf.Abs(currentPitch) > 45.0f;
                    float effectivePhiMax = phiMax;
                    float taperStartDeg = Mathf.Max(35.0f, phiMax + 1.0f);
                    if (!recoverFlip && Mathf.Abs(currentPitch) > taperStartDeg)
                    {
                        float tiltTaper = 1.0f - Mathf.Clamp01((Mathf.Abs(currentPitch) - taperStartDeg) / 10.0f);
                        effectivePhiMax = phiMax * tiltTaper;
                    }
                    float cmdPitch;
                    if (recoverFlip)
                    {
                        cmdPitch = 0f;
                    }
                    else if (effectivePhiMax <= 0.1f || (Math.Abs(vX) < 0.15 && (!guideToPad || Math.Abs(xErrToPad) < 1.5)))
                    {
                        cmdPitch = 0f;
                    }
                    else
                    {
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(axCmd, aThrustVert) * (180.0 / Math.PI)), -effectivePhiMax, effectivePhiMax);
                    }

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float burnSmoothTime = recoverFlip ? 0.18f : 0.28f;
                    float burnMaxRate = recoverFlip ? 48.0f : 28.0f;
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, burnSmoothTime, burnMaxRate, fdt));

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float burnHoverThr = effectiveMaxAccel > 0.01 ? (float)(g / effectiveMaxAccel) : 0.4f;
                    bool burnAttitudeHardCutoff = uprightDot < 0.35f || burnAttErr > 60.0f || effectiveMaxAccel <= 0.01;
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
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                    }
                    else
                    {
                        float prevSmoothed = landSmoothedThrottle;
                        float hoverThr = ComputeStarshipHoverThrottle(
                            effCatchAGL, vV, vTargetBurn, ffCurve, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt);
                        if (needBurnGimbalFloor)
                        {
                            float gimbalFloor = Mathf.Lerp(0.24f, 0.42f, Mathf.Clamp01((burnAttErr - 16.0f) / 30.0f));
                            if (vV > -10.0)
                                gimbalFloor = Mathf.Min(gimbalFloor, Mathf.Clamp(burnHoverThr * 0.72f, 0.14f, 0.32f));
                            if (hoverThr < gimbalFloor)
                            {
                                landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, gimbalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.5f * fdt);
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
                    }
                    SetRocketThrottle(rocket, appliedThrottle);

                    if (catchAGL <= starshipCatchTerminalAlt)
                    {
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] TerminalStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | TowerTop={landCatchLastTowerTopAGL:F1}m | HoverBot={targetHoverBottomAGL:F1}m | xErr={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.0}° | TWR={twr:0.00}");
                        landPhase = LandingPhase.TerminalAlignment;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchBurn", catchAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, appliedThrottle);
                    }
                    break;
                }

                case LandingPhase.TerminalAlignment:
                case LandingPhase.TouchdownSettle:
                default:
                {
                    StepMechazillaCatchTerminal(
                        rocket,
                        isStarship: true,
                        trueAGL: trueAGL,
                        catchAGL: catchAGL,
                        catchTerminalAlt: starshipCatchTerminalAlt,
                        xErrToPad: xErrToPad,
                        vX: vX,
                        vY: vY,
                        vV: vV,
                        vDown: vDown,
                        g: g,
                        effectiveMaxAccel: effectiveMaxAccel,
                        totalSpeed: totalSpeed,
                        aDragVertTerm: 0.0,
                        currentPitch: currentPitch,
                        thrustAxis: thrustAxis,
                        localUp: localUp,
                        fdt: fdt,
                        linkedToTower: linkedToTower,
                        towerCatchBoxRadius: towerCatchBoxRadius);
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
        }
    }
}

