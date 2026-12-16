using System;
using System.Globalization;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        const float AutoLandMinThrottleDwellSec = 0.60f;
        const float AutoLandBurnIdleFloor = 0.04f;
        const float AutoLandDwellHoldFloor = 0.03f;

        bool landThrottleGuardInitialized = false;
        bool landThrottleLastOn = false;
        float landThrottleLastFlipTime = -999f;
        bool landBoostbackAlignLatched = false;
        bool landEntryAlignLatched = false;
        bool landBurnAttCutoffLatched = false;
        bool landStarshipDeorbitAlignLatched = false;
        bool landStarshipTvcKickLatched = false;
        bool landStarshipFlipUprightCutLatched = false;
        float landBurnOnDwellTimer = 0f;
        float landBurnOffDwellTimer = 0f;
        float landMccCooldownTimer = 0f;
        bool landBurnCoastPaused = false;
        bool landFinalBurnCommitted = false;
        float landThermalGuardActiveTimer = 0f;
        double landDiagTrueAgl = 0.0;
        double landDiagVy = 0.0;
        float landDiagHeatPct = 0f;
        readonly float[] landChatterFlipTimes = new float[8];
        int landChatterFlipWriteIdx = 0;
        int landChatterFlipCount = 0;
        float landChatterLastLogTime = -999f;
        int landChatterPrevTrackedEngines = -1;

        void ResetAutoLandAntiChatterState(Rocket rocket)
        {
            landThrottleGuardInitialized = true;
            landThrottleLastOn = rocket != null && rocket.throttle != null && rocket.throttle.throttleOn.Value;
            landThrottleLastFlipTime = Time.fixedTime - AutoLandMinThrottleDwellSec;
            landBoostbackAlignLatched = false;
            landEntryAlignLatched = false;
            landBurnAttCutoffLatched = false;
            landStarshipDeorbitAlignLatched = false;
            landStarshipTvcKickLatched = false;
            landStarshipFlipUprightCutLatched = false;
            landBurnOnDwellTimer = 0f;
            landBurnOffDwellTimer = 0f;
            landMccCooldownTimer = 0f;
            landBurnCoastPaused = false;
            landFinalBurnCommitted = false;
            landThermalGuardActiveTimer = 0f;
            landDiagTrueAgl = 0.0;
            landDiagVy = 0.0;
            landDiagHeatPct = 0f;
            landChatterFlipWriteIdx = 0;
            landChatterFlipCount = 0;
            landChatterLastLogTime = -999f;
            landChatterPrevTrackedEngines = -1;
            Array.Clear(landChatterFlipTimes, 0, landChatterFlipTimes.Length);
        }

        void RecordAutoLandChatterEvent(string reason, float thr, float tiltDeg, int activeEngines)
        {
            float now = Time.unscaledTime;
            landChatterFlipTimes[landChatterFlipWriteIdx] = now;
            landChatterFlipWriteIdx = (landChatterFlipWriteIdx + 1) % landChatterFlipTimes.Length;
            if (landChatterFlipCount < landChatterFlipTimes.Length)
                landChatterFlipCount++;

            int recentFlips = 0;
            for (int i = 0; i < landChatterFlipCount; i++)
            {
                if (now - landChatterFlipTimes[i] <= 2.0f)
                    recentFlips++;
            }

            if (recentFlips > 3 && now - landChatterLastLogTime >= 2.0f)
            {
                landChatterLastLogTime = now;
                Debug.Log(string.Format(
                    CultureInfo.InvariantCulture,
                    "[SFSFlightProgram][AutoLand][AntiChatter] phase={0} reason={1} thr={2:0.00} tilt={3:0.#}° AGL={4:0}m vY={5:0.0} heatPct={6:0}% coastPaused={7} finalCommitted={8} err={9:0}m activeEngines={10}",
                    landPhase,
                    string.IsNullOrEmpty(reason) ? "throttle" : reason,
                    thr,
                    tiltDeg,
                    landDiagTrueAgl,
                    landDiagVy,
                    landDiagHeatPct,
                    landBurnCoastPaused,
                    landFinalBurnCommitted,
                    landLastPadErrMeters,
                    activeEngines));
            }
        }

        void ApplyAutoLandThrottle(Rocket rocket, float requestedThrottle, bool bypassDwell = false, string reason = null, float tiltDeg = 0f)
        {
            if (rocket == null || rocket.throttle == null || !HasControlAuthorityForSelf(rocket))
                return;

            float clamped = Mathf.Clamp01(requestedThrottle);
            if (!landThrottleGuardInitialized)
                ResetAutoLandAntiChatterState(rocket);

            bool wantOn = clamped > 0.004f;
            float finalThr = clamped;
            if (!bypassDwell)
            {
                float sinceFlip = Time.fixedTime - landThrottleLastFlipTime;
                if (landThrottleLastOn && !wantOn && sinceFlip < AutoLandMinThrottleDwellSec)
                {
                    finalThr = Mathf.Max(clamped, AutoLandDwellHoldFloor);
                    wantOn = true;
                }
                else if (!landThrottleLastOn && wantOn && sinceFlip < AutoLandMinThrottleDwellSec)
                {
                    finalThr = 0f;
                    wantOn = false;
                }
            }

            bool prevOn = rocket.throttle.throttleOn.Value;
            SetRocketThrottle(rocket, finalThr);
            bool newOn = finalThr > 0.004f;
            if (newOn != landThrottleLastOn)
            {
                landThrottleLastOn = newOn;
                landThrottleLastFlipTime = Time.fixedTime;
            }

            bool engineCountFlipped = landChatterPrevTrackedEngines >= 0 &&
                                      landPrevActiveEngineCount >= 0 &&
                                      landPrevActiveEngineCount != landChatterPrevTrackedEngines;
            if (newOn != prevOn || engineCountFlipped)
            {
                string logReason = engineCountFlipped && newOn == prevOn ? "engineCount" : reason;
                RecordAutoLandChatterEvent(logReason, finalThr, tiltDeg, landPrevActiveEngineCount);
            }
            landChatterPrevTrackedEngines = landPrevActiveEngineCount;
        }

        void EnterEntryBurnPhase(bool isReignition, string idLog, string enLog)
        {
            landPhase = LandingPhase.EntryBurn;
            landBurnPitchInit = false;
            landEntryAlignLatched = false;
            landEntryBurnElapsed = 0f;
            landEntryBurnCount++;
            nextDetailTextTime = 0f;

            if (!string.IsNullOrEmpty(enLog) &&
                Time.unscaledTime - landLastEntryLogTime >= AutoLandTuning.EntryBurnLogDebounceSec)
            {
                landLastEntryLogTime = Time.unscaledTime;
                MsgDrawer.main.Log(Localization.T(idLog, enLog));
            }
        }

        float ComputeCoastPreEntryPitch(
            Vector2 velF,
            Vector2 localUp,
            Double2 upD,
            Double2 rightD,
            double vV,
            double vH,
            double altSeaLevel,
            double atmoHeight,
            bool hasAtmo,
            double adaptivePreAlignBuffer,
            out bool usePureRetrograde)
        {
            if (vV <= -2.0 && velF.sqrMagnitude > 4f)
            {
                usePureRetrograde = true;
                return Vector2.SignedAngle(-velF.normalized, localUp);
            }

            usePureRetrograde = false;
            double upComp = Math.Max(35.0, Math.Abs(vH) * 0.65 - Math.Min(0.0, vV));
            Vector2 entryRetroWorld = rightD.ToVector2 * (float)(-vH) + upD.ToVector2 * (float)upComp;
            if (entryRetroWorld.sqrMagnitude < 1e-4f)
                return 0f;

            Vector2 dir = entryRetroWorld.normalized;
            if (vV <= 12.0 && velF.sqrMagnitude > 4f)
            {
                float blend = Mathf.Clamp01((float)((vV + 2.0) / 14.0));
                Vector2 retroDir = (-velF).normalized;
                Vector2 blended = Vector2.Lerp(retroDir, dir, blend);
                if (blended.sqrMagnitude > 1e-4f)
                    dir = blended.normalized;
            }
            return Mathf.Clamp(Vector2.SignedAngle(dir, localUp), -75f, 75f);
        }

        float ComputeAntiTumbleAeroGlidePitch(
            Vector2 velF,
            Vector2 localUp,
            Vector2 thrustAxis,
            float angVelDegSec,
            double predictedError,
            double predErrDot,
            double vH,
            double liveAtmoDensity,
            double totalSpeed,
            double altSeaLevel,
            double atmoHeight,
            bool hasAtmo,
            float currentAttErrDeg)
        {
            float retroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
            float liveAoA = Vector2.Angle(thrustAxis, -velF.normalized);

            if (liveAoA > 12.0f || Mathf.Abs(angVelDegSec) > 8.0f)
                landGlideAoARecovery = true;
            else if (landGlideAoARecovery && liveAoA < 4.0f && Mathf.Abs(angVelDegSec) < 4.0f)
                landGlideAoARecovery = false;

            bool lockPureRetro = landGlideAoARecovery ||
                                 totalSpeed > 450.0 ||
                                 (hasAtmo && altSeaLevel > atmoHeight * 0.40) ||
                                 liveAoA >= 4.0f ||
                                 Mathf.Abs(angVelDegSec) >= 4.0f ||
                                 currentAttErrDeg >= 4.0f;
            if (lockPureRetro)
                return Mathf.Clamp(retroPitch, -82f, 82f);

            double rawTrim = -AutoLandTuning.GlideErrKp * predictedError - AutoLandTuning.GlideErrKd * predErrDot;
            if (predictedError * vH > 0.0 && Math.Abs(vH) > 10.0)
            {
                double undershootScale = Math.Max(0.0, Math.Min(1.0, (25.0 - Math.Abs(vH)) / 15.0));
                rawTrim *= undershootScale;
            }

            float clampedTrim = Mathf.Clamp((float)rawTrim, -6.0f, 6.0f);
            return Mathf.Clamp(retroPitch + clampedTrim, -82f, 82f);
        }

        static double ComputeBoostbackEntryLeadMeters(
            double altSeaLevel,
            double ap,
            double vV,
            double vH,
            double g,
            double signedDistToTarget,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVel,
            bool allowLead)
        {
            if (!hasAtmo || !allowLead || atmoHeight <= 100.0)
                return 0.0;

            double apEst = double.IsInfinity(ap) ? Math.Max(altSeaLevel, atmoHeight * 2.5) : Math.Max(altSeaLevel, ap);
            if (apEst <= atmoHeight * 0.80)
                return 0.0;

            double dropToEntry = Math.Max(0.0, apEst - atmoHeight * 0.72);
            double estHoriz = Math.Max(
                Math.Abs(vH),
                Math.Abs(signedDistToTarget) / Math.Max(25.0, Math.Sqrt(2.0 * Math.Max(1000.0, apEst) / Math.Max(0.5, g)) * 2.0));
            double vEntryEst = Math.Sqrt(estHoriz * estHoriz + 2.0 * g * dropToEntry);

            if (vEntryEst <= 320.0)
                return 0.0;

            double speedBlend = Math.Max(0.0, Math.Min(1.0, (vEntryEst - 320.0) / 360.0));
            double rangeBlend = Math.Max(0.15, Math.Min(1.0, Math.Abs(signedDistToTarget) / Math.Max(2500.0, atmoHeight * 0.45)));
            double maxCorridor = Math.Max(1500.0, Math.Min(4500.0, atmoHeight * 0.14));
            return maxCorridor * speedBlend * rangeBlend;
        }

        static float ComputeEntryBurnGuidedThrottle(
            double overshootAlongVel,
            double totalSpeed,
            double entryExitSpeed,
            float liveTemp,
            float lookaheadAeroTemp,
            float maxPartTemp,
            float maxPartHeatRatio,
            float partTempRate,
            bool thermalSafe,
            float attErr,
            bool allowAligned = false)
        {
            if (allowAligned ? (attErr >= 25.0f) : (attErr > AutoLandTuning.EntryBurnAlignToleranceDeg))
                return 0f;

            float thermalThr = 0f;
            if (!thermalSafe)
            {
                float heatFrac = Mathf.Clamp01((maxPartHeatRatio - AutoLandTuning.EntryPartHeatRatioStop) / 0.35f);
                float tempFrac = Mathf.Clamp01((maxPartTemp - AutoLandTuning.EntryPartTempStopC) / 300.0f);
                float rateBoost = partTempRate > 10f ? 0.15f : 0f;
                thermalThr = Mathf.Clamp(0.35f + Math.Max(heatFrac, tempFrac) * 0.50f + rateBoost, 0.35f, 0.85f);
                if (maxPartHeatRatio >= 0.90f)
                    thermalThr = 1.0f;
            }

            float guidedThr = overshootAlongVel > 100.0
                ? Mathf.Lerp(0.35f, 0.85f, Mathf.Clamp01((float)((overshootAlongVel - 100.0) / 500.0)))
                : 0f;

            float thr = Mathf.Max(thermalThr, guidedThr);
            if (attErr > 8f && thr > 0f)
            {
                float spanDeg = allowAligned ? 17.0f : Math.Max(1f, AutoLandTuning.EntryBurnAlignToleranceDeg - 8f);
                float minScale = allowAligned ? 0.55f : 0.65f;
                thr *= Mathf.Lerp(1f, minScale, Mathf.Clamp01((attErr - 8f) / spanDeg));
            }

            return Mathf.Clamp01(thr);
        }

        void SolveBoostbackRequiredVelocity(
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 upD,
            Double2 rightD,
            double vH,
            double vV,
            double g,
            double planetRadius,
            double targetSurfHeight,
            double targetAngleRad,
            double signedDistToTarget,
            double currentPredErr,
            double currentPredTime,
            double liveMass,
            double minSimMass,
            double effectiveDragFactor,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVel,
            bool simEntryBraking,
            double activeMaxThrustForce,
            double activeMaxMassFlow,
            double estHoverslamAlt,
            out double dvH,
            out double dvV)
        {
            double r = Math.Max(1.0, pos.magnitude);
            double altAboveTarget = Math.Max(1.0, (r - planetRadius) - Math.Max(0.0, targetSurfHeight));
            double tNat = (vV + Math.Sqrt(Math.Max(0.0, vV * vV + 2.0 * g * altAboveTarget))) / Math.Max(0.1, g);
            double tEst = Math.Max(5.0, currentPredTime > 1.0 ? currentPredTime : tNat);

            double absRange = Math.Abs(signedDistToTarget);
            double tanLoft = (Math.Sqrt(altAboveTarget * altAboveTarget + absRange * absRange) - altAboveTarget) / Math.Max(1.0, absRange);
            double vHNeeded = absRange / Math.Max(5.0, tNat);
            double loftStart = hasAtmo ? 140.0 : 280.0;
            double loftBlend = Math.Max(0.0, Math.Min(1.0, (vHNeeded - loftStart) / 140.0));

            double vSuborbitalMax = 0.85 * Math.Sqrt(Math.Max(0.1, g) * r);
            double vLo = -vSuborbitalMax;
            double vHi = vSuborbitalMax;
            bool hasLo = false;
            bool hasHi = false;

            double vTrial = (landBoostbackHasSolvedVh && Math.Abs(currentPredErr) <= 50.0)
                ? landBoostbackSolvedVh
                : (vH + (currentPredErr / tEst) * (hasAtmo ? 1.25 : 1.0));
            vTrial = Math.Max(vLo * 0.92, Math.Min(vHi * 0.92, vTrial));

            double vBestH = vTrial;
            double vBestV = vV;
            double bestAbsErr = double.MaxValue;
            bool hasPrev = false;
            double vPrev = 0.0;
            double errPrev = 0.0;

            for (int iter = 0; iter < 6; iter++)
            {
                double vVLoft = Math.Min(Math.Abs(vTrial) * tanLoft, 260.0);
                double vVTrial = vV + Math.Max(0.0, vVLoft - vV) * loftBlend;
                Double2 trialVel = new Double2(
                    rightD.x * vTrial + upD.x * vVTrial,
                    rightD.y * vTrial + upD.y * vVTrial);

                bool hits = PredictBallisticImpact(
                    planet, pos, trialVel, planetRadius, targetSurfHeight,
                    liveMass, minSimMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                    simEntryBraking, activeMaxThrustForce, activeMaxMassFlow, estHoverslamAlt, -1.0,
                    out double impAng, out double impT, out _, out _,
                    evaluateHeat: false);

                if (hits)
                {
                    double err = SfsReflectionHelper.WrapAngleRadians(impAng - targetAngleRad) * planetRadius;
                    double absErr = Math.Abs(err);
                    if (absErr < bestAbsErr)
                    {
                        bestAbsErr = absErr;
                        vBestH = vTrial;
                        vBestV = vVTrial;
                    }

                    if (err > 0.0)
                    {
                        if (!hasLo || vTrial > vLo) vLo = vTrial;
                        hasLo = true;
                    }
                    else
                    {
                        if (!hasHi || vTrial < vHi) vHi = vTrial;
                        hasHi = true;
                    }

                    if (absErr < 5.0)
                        break;

                    double nextTrial;
                    if (hasPrev && Math.Abs(vTrial - vPrev) > 1e-3)
                    {
                        double slope = (err - errPrev) / (vTrial - vPrev);
                        if (slope < -0.05)
                        {
                            double vSec = vTrial - err / slope;
                            if (vSec > vLo && vSec < vHi)
                                nextTrial = vSec;
                            else if (hasLo && hasHi)
                                nextTrial = 0.5 * (vLo + vHi);
                            else
                                nextTrial = vTrial + (err / Math.Max(4.0, impT)) * 1.45;
                        }
                        else if (hasLo && hasHi)
                        {
                            nextTrial = 0.5 * (vLo + vHi);
                        }
                        else
                        {
                            nextTrial = vTrial + (err / Math.Max(4.0, impT)) * 1.45;
                        }
                    }
                    else
                    {
                        nextTrial = vTrial + (err / Math.Max(4.0, impT)) * (hasAtmo ? 1.45 : 1.0);
                    }

                    vPrev = vTrial;
                    errPrev = err;
                    hasPrev = true;

                    if (hasLo && hasHi && (nextTrial <= vLo || nextTrial >= vHi))
                        nextTrial = 0.5 * (vLo + vHi);
                    vTrial = Math.Max(vLo, Math.Min(vHi, nextTrial));
                }
                else
                {
                    if (vTrial >= 0.0)
                    {
                        if (!hasHi || vTrial < vHi) vHi = vTrial;
                        hasHi = true;
                    }
                    else
                    {
                        if (!hasLo || vTrial > vLo) vLo = vTrial;
                        hasLo = true;
                    }

                    vTrial = (hasLo && hasHi) ? 0.5 * (vLo + vHi) : vTrial * 0.65;
                }
            }

            if (bestAbsErr < double.MaxValue)
            {
                landBoostbackSolvedVh = vBestH;
                landBoostbackHasSolvedVh = true;
            }
            else
            {
                vBestH = vH + currentPredErr / tEst;
                double vVLoft = Math.Min(Math.Abs(vBestH) * tanLoft, 260.0);
                vBestV = vV + Math.Max(0.0, vVLoft - vV) * loftBlend;
            }

            dvH = vBestH - vH;
            dvV = vBestV - vV;
        }

        void StepBoosterAutoLandUpdate(Rocket rocket)
        {
            if (!IsOnRailsTimewarp())
            {
                landCoastWarpDropped = false;
                return;
            }
            if (landCoastWarpDropped)
                return;
            if (landPhase != LandingPhase.Coast && landPhase != LandingPhase.Glide)
                return;

            Location loc = rocket.location.Value;
            SFS.WorldBase.Planet planet = loc.planet;
            Double2 pos = loc.position;
            Double2 vel = loc.velocity;
            double r = pos.magnitude;
            if (r < 1.0) return;

            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - loc.Height);
            double altSeaLevel = r - planetRadius;
            double angleRad = Math.Atan2(pos.y, pos.x);
            double surfH = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, angleRad) : 0.0;
            double approxAGL = Math.Max(0.0, altSeaLevel - surfH - 4.0);
            double vV = (pos.x * vel.x + pos.y * vel.y) / r;
            double vDown = Math.Max(0.0, -vV);
            double totalSpeed = vel.magnitude;

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);

            double g = planet != null ? planet.GetGravity(r) : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01) g = 9.8;

            ComputeActiveEnginePhysics(
                rocket, GetRocketThrustAxis(rocket),
                out double activeMaxThrustForce, out double activeMaxAccel,
                out double activeMaxMassFlow, out _, out double liveMass, out double availFuelMass,
                out _, out _);

            double estDecel = Math.Max(g * 1.4, activeMaxAccel > 0.01 ? activeMaxAccel * 0.8 - g : 14.0);
            double vacEstBurnAlt = (vDown * totalSpeed) / (2.0 * estDecel) + 120.0;
            double dragFactor = ComputeEffectiveSfsDragFactor(rocket);
            double minSimMass = Math.Max(0.05, liveMass - Math.Max(0.0, availFuelMass));
            double estBurnAlt = vacEstBurnAlt;
            double simIgnitionTime = vDown > 1.0 ? Math.Max(0.0, (approxAGL - vacEstBurnAlt) / vDown) : double.PositiveInfinity;
            if (hasAtmo && planet != null)
            {
                double warpNominalThr = AutoLandTuning.NominalBurnThrottle;
                double warpThrust = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : estDecel * liveMass;
                double warpMdot = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
                double maxWarpDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                double spoolSec = 0.5 / AutoLandTuning.ThrottleSlewPerSec;
                ComputeAtmosphericHoverslamTriggerAlt(
                    planet, pos, vel, planetRadius, surfH, 4.0,
                    liveMass, minSimMass, dragFactor,
                    hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                    warpThrust, warpMdot, warpNominalThr, maxWarpDecel,
                    landTouchdownSpeed, spoolSec + 1.5, AutoLandTuning.IgnitionAltitudeBufferMeters, AutoLandTuning.FlareAltitudeMeters,
                    vacEstBurnAlt,
                    out estBurnAlt, out simIgnitionTime, out _);
            }

            EvaluateReentryLookahead(planet, pos, vel, g, out float liveTemp, out float lookaheadAeroTemp, out float minHeatVel, dragFactor, liveMass);
            ReadRocketThermalState(rocket, out float maxPartTemp, out float maxPartHeatRatio);

            PredictBallisticImpact(
                planet, pos, vel, planetRadius, landTargetTerrainHeight,
                liveMass, minSimMass, dragFactor, hasAtmo, atmoHeight, minHeatVel,
                true, activeMaxThrustForce, activeMaxMassFlow, estBurnAlt, -1.0,
                out _, out double timeToImpact, out float peakTemp, out double timeToHeating);

            double liveAtmoDensity = (hasAtmo && planet != null && altSeaLevel < atmoHeight)
                ? planet.GetAtmosphericDensity(Math.Max(0.0, altSeaLevel))
                : 0.0;
            double liveDynPressure = liveAtmoDensity * totalSpeed * totalSpeed;
            double safeSpeedCap = hasAtmo ? ComputeDensitySafeSpeedCap(altSeaLevel, atmoHeight, minHeatVel) : double.PositiveInfinity;
            double entryStartSpeed = hasAtmo
                ? Math.Max(safeSpeedCap, Math.Max(AutoLandTuning.EntryMinStartSpeed, minHeatVel * 1.24))
                : double.PositiveInfinity;
            double timeToNextBurn = timeToImpact;
            bool thermalUrgent = false;

            if (hasAtmo && vV <= -AutoLandTuning.EntryMinDescentSpeed)
            {
                bool densityPresent = liveAtmoDensity > AutoLandTuning.EntryMinAtmoDensity;
                bool partHeatUrgent = (maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC ||
                                       maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioTrigger) &&
                                      (liveTemp >= AutoLandTuning.EntryAeroTempStopC ||
                                       lookaheadAeroTemp >= AutoLandTuning.EntryLookaheadTempStopC ||
                                       totalSpeed >= entryStartSpeed);
                bool speedCapUrgent = altSeaLevel <= atmoHeight * 0.85 &&
                                      totalSpeed >= entryStartSpeed &&
                                      liveDynPressure >= AutoLandTuning.EntryMinDynPressureStart;

                if (densityPresent &&
                    (liveTemp >= AutoLandTuning.EntryAeroTempStartC ||
                     lookaheadAeroTemp >= AutoLandTuning.EntryLookaheadTempStartC ||
                     partHeatUrgent ||
                     speedCapUrgent))
                {
                    thermalUrgent = true;
                    timeToNextBurn = 0.0;
                }
                else if (peakTemp >= AutoLandTuning.EntryAeroTempStartC && !double.IsInfinity(timeToHeating))
                {
                    timeToNextBurn = Math.Min(timeToNextBurn, timeToHeating);
                }
                else if (altSeaLevel > atmoHeight * 0.85 && totalSpeed > Math.Max(AutoLandTuning.EntryMinStartSpeed, minHeatVel * 1.15))
                {
                    timeToNextBurn = Math.Min(timeToNextBurn, (altSeaLevel - atmoHeight * 0.85) / (-vV));
                }
            }

            if (vV < -1.0)
            {
                double burnThreshold = Math.Max(estBurnAlt, AutoLandTuning.LegDeployMaxAlt);
                double tBurn = hasAtmo ? Math.Max(0.0, simIgnitionTime) : (approxAGL - burnThreshold) / (-vV);
                timeToNextBurn = Math.Min(timeToNextBurn, tBurn);
            }

            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            double warpDropLead = Math.Max(5.0, Math.Min(24.0, EstimateFlipTimeSeconds(90.0, effAngAccelDeg, effMaxRateDeg) + 2.0));
            bool enteringAtmoSoon = hasAtmo && vV < -1.0 &&
                                    altSeaLevel <= atmoHeight + Math.Max(2000.0, Math.Min(12000.0, (-vV) * warpDropLead));
            bool approachingBurn = thermalUrgent ||
                                   enteringAtmoSoon ||
                                   timeToNextBurn <= warpDropLead ||
                                   approxAGL <= Math.Max(estBurnAlt, AutoLandTuning.LegDeployMaxAlt) + 50.0;
            if (approachingBurn && SFS.World.WorldTime.main != null)
            {
                var wt = SFS.World.WorldTime.main;
                if (FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                {
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, 3.0);
                    wt.SetState(3.0, true, false);
                }
                else
                {
                    wt.StopTimewarp(false);
                }
                landCoastWarpDropped = true;
            }
        }

        void StepBoosterAutoLandPhysics(Rocket rocket)
        {
            if (landPhase != LandingPhase.Coast && landPhase != LandingPhase.Glide)
                landCoastWarpDropped = false;

            if (!TryGetLivePlanetaryKinematics(rocket, out SFS.WorldBase.Planet planet, out Double2 pos, out Double2 vel, out Double2 upD, out Double2 rightD))
            {
                ResetAutoLandState();
                return;
            }

            RefreshActiveWaypointTargetAndWatchdog(rocket);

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
            double vDownRel = Math.Max(0.0, -vYRel);

            double deckRefDist = (activeLandingWaypoint != null &&
                                  activeLandingWaypoint.Kind == LandingWaypointKind.SurfaceObjectPad &&
                                  targetSurfHeight > surfaceHeight)
                ? 250.0
                : 60.0;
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

            if (!IsTimewarpActive() && fdt <= 0.1f && rocket.rb2d != null)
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
                out double activeMaxMassFlow, out double effectiveExhaustVel,
                out double liveMass, out double availableFuelMass,
                out int activeEngineCount, out bool hasDisabledEngines);

            if (landPrevActiveEngineCount >= 0 &&
                (activeEngineCount != landPrevActiveEngineCount ||
                 (landPrevActiveThrust > 1.0 && Math.Abs(activeMaxThrustForce - landPrevActiveThrust) / landPrevActiveThrust > 0.12)))
            {
                if (activeMaxThrustForce > 1e-4 && landPrevActiveThrust > 1e-4)
                    landSmoothedThrottle = Mathf.Clamp01((float)(landSmoothedThrottle * (landPrevActiveThrust / activeMaxThrustForce)));
                landVertDerivSeeded = false;
                landBoostbackHasSolvedVh = false;
            }
            landPrevActiveEngineCount = activeEngineCount;
            landPrevActiveThrust = activeMaxThrustForce;

            double maxSuccessSpeed = Math.Max((double)landTouchdownSpeed * 2.5, 6.0);
            const float maxSuccessTiltDeg = 20.0f;
            const float failImpactTiltDeg = 25.0f;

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
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            ComputeAdaptivePhaseAltitudes(
                twr, g, vDown, effAngAccelDeg, effMaxRateDeg,
                out double adaptiveFlareAlt, out double adaptiveStrictVertAlt, out double adaptiveTerminalAlt,
                out double adaptiveZemMinAlt, out double adaptiveZemHighAlt, out double adaptiveIgnBufferAlt,
                out float adaptiveTipOverTiltDeg, out double adaptiveTipOverAlt, out float adaptiveTouchdownTiltMax);

            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;

            if (trueAGL < adaptiveTipOverAlt + 4.0 || onSurface)
            {
                double slopeDeg = SfsReflectionHelper.GetTerrainSlopeDegrees(planet, pos, upD);
                if (slopeDeg > 0.5)
                {
                    adaptiveTipOverTiltDeg = Mathf.Min(75f, adaptiveTipOverTiltDeg + (float)slopeDeg);
                    adaptiveTouchdownTiltMax = Mathf.Min(50f, adaptiveTouchdownTiltMax + (float)(slopeDeg * 0.6));
                }
            }

            bool extremeTiltNearSurface = (onSurface || (trueAGL <= Math.Max(4.0, adaptiveTipOverAlt) && Math.Abs(vV) < 2.5)) &&
                                          Mathf.Abs(currentPitch) > failImpactTiltDeg;
            bool unrecoverableRollover = trueAGL < 1.5 && (onSurface || Math.Abs(vV) < 2.0) && Mathf.Abs(currentPitch) > 75f;
            if (extremeTiltNearSurface || unrecoverableRollover)
            {
                landAbortedByFailure = true;
                AbortAutoLandCutoff(
                    rocket,
                    $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                    Localization.T(
                        $"Auto-Land GAGAL: Booster menyentuh permukaan/terguling miring ({Mathf.Abs(currentPitch):0.#}°).",
                        $"Auto-Land FAILED: Booster impacted or tipped over near surface ({Mathf.Abs(currentPitch):0.#}°)."));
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

            if (landPhase == LandingPhase.BoostbackBurn)
            {
                landPhysicalRestTimer = 0f;
            }
            else if (landPhase != LandingPhase.TouchdownSettle)
            {
                bool physicalContact = HasPhysicalLandingContact(
                    rocket,
                    isObjectPad,
                    isObjectPad ? activeLandingWaypoint.TargetPadRocket : null,
                    trueAGL,
                    isObjectPad ? vYRel : vV,
                    fdt,
                    out bool touchedTargetPad);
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
                                $"Auto-Land GAGAL: Booster menghantam air miring/cepat ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!",
                                $"Auto-Land FAILED: Hard or tilted splashdown ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!"));
                    }
                    else
                    {
                        CompleteTouchdown(rocket);
                    }
                    return;
                }

                if (physicalContact && Mathf.Abs(currentPitch) > failImpactTiltDeg)
                {
                    landAbortedByFailure = true;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"Auto-Land GAGAL: Booster menyentuh tanah miring ({Mathf.Abs(currentPitch):0.#}°)!",
                            $"Auto-Land FAILED: Booster impacted sideways ({Mathf.Abs(currentPitch):0.#}°)!"));
                    return;
                }

                if (physicalContact)
                {
                    Debug.Log($"[SFSFlightProgram][Booster] PhysicalContact: Pad={xErrToPad:0.00}m | AGL={trueAGL:0.00}m | vRel=({vXRel:0.00},{vYRel:0.00}) | Tilt={currentPitch:0.#}° | TouchedPad={touchedTargetPad}");
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "physicalContact", tiltDeg: currentPitch);
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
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

            float twrBlend = Mathf.Clamp01((float)((twr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;
            double triggerNominalThrottle = twr < 2.2 ? Math.Max(nominalThrottle, 0.85) : nominalThrottle;

            const double expectedHoverslamCos = 0.906;
            double liveCosTilt = Math.Max(0.65, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double planCos = Math.Min(expectedHoverslamCos, liveCosTilt);
            double curveCos = landPhase == LandingPhase.TerminalAlignment ? 1.0 : expectedHoverslamCos;
            double accelForPlan = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double thrustForPlan = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : accelForPlan * liveMass;
            double mdotForPlan = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
            double minFinalMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - landTouchdownSpeed), landTouchdownSpeed, g,
                liveMass, minFinalMass, thrustForPlan * triggerNominalThrottle * planCos,
                mdotForPlan * triggerNominalThrottle, maxCurveDecel,
                out double dVert, out _, out _);

            double gAlongRetro = g * (totalSpeed > 1.0 ? vDown / totalSpeed : 1.0);
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, totalSpeed - landTouchdownSpeed), landTouchdownSpeed, gAlongRetro,
                liveMass, minFinalMass, thrustForPlan * triggerNominalThrottle,
                mdotForPlan * triggerNominalThrottle, maxCurveDecel,
                out double dDiagAlongPath, out _, out _);
            double dDiagVert = totalSpeed > 1.0 ? dDiagAlongPath * (vDown / totalSpeed) : dDiagAlongPath;

            double curvePlanThrottle = twr < 2.2 ? Math.Max(nominalThrottle, 0.85) : nominalThrottle;
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - landTouchdownSpeed), landTouchdownSpeed, g,
                liveMass, minFinalMass, thrustForPlan * curvePlanThrottle * curveCos,
                mdotForPlan * curvePlanThrottle, maxCurveDecel,
                out _, out double aDesiredCurve, out _);

            double spoolSeconds = 0.5 / AutoLandTuning.ThrottleSlewPerSec;
            double vacuumBurnTriggerAlt = Math.Max(dVert, dDiagVert) * AutoLandTuning.BurnIgnitionSafetyMargin +
                                          vDown * (AutoLandTuning.IgnitionResponseSeconds + spoolSeconds) +
                                          adaptiveIgnBufferAlt +
                                          adaptiveFlareAlt;

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out double ap, out double pe);

            double liveAtmoDensity = (hasAtmo && planet != null && altSeaLevel < atmoHeight)
                ? planet.GetAtmosphericDensity(Math.Max(0.0, altSeaLevel))
                : 0.0;
            double liveDynPressure = liveAtmoDensity * totalSpeed * totalSpeed;

            bool throttleOff = rocket.throttle == null || !rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value <= 0.005f;
            bool inCalibPhase = landPhase == LandingPhase.Coast || landPhase == LandingPhase.Glide;
            bool canCalibDrag = throttleOff && !onSurface && !onWater && !IsOnRailsTimewarp() && !wasInTimewarp && !rcsThrustActive && fdt <= 0.08f &&
                                inCalibPhase &&
                                hasAtmo && IsAtmosphericDragEnabled() && altSeaLevel < atmoHeight && liveAtmoDensity > 1e-5 &&
                                liveDynPressure >= 4.0 && totalSpeed > 30.0;
            if (canCalibDrag)
            {
                landUnpoweredAtmoTimer += fdt;
                float aoaDeg = velF.sqrMagnitude > 1f ? Vector2.Angle(thrustAxis, -velF.normalized) : 90f;
                float angVelDeg = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 99f;
                if (landPrevVelSeeded && landUnpoweredAtmoTimer >= 0.35f &&
                    aoaDeg < 12.0f && angVelDeg < 10.0f)
                {
                    Double2 aObs = new Double2((vel.x - landPrevVelD.x) / fdt, (vel.y - landPrevVelD.y) / fdt);
                    Double2 gVec = new Double2(-upD.x * g, -upD.y * g);
                    Double2 aNonGrav = new Double2(aObs.x - gVec.x, aObs.y - gVec.y);
                    double aDragMeasured = Math.Max(0.0, -(aNonGrav.x * vel.x + aNonGrav.y * vel.y) / totalSpeed);
                    const double boosterDragMin = 0.20;
                    const double boosterDragMax = 8.0;
                    double rawModelDragFactor = ComputeEffectiveSfsDragFactor(rocket, false);
                    double aDragModel = (rawModelDragFactor / liveMass) * liveAtmoDensity * totalSpeed * totalSpeed;
                    if (aDragModel >= 0.20 &&
                        aDragMeasured > 0.05 &&
                        aDragMeasured < aDragModel * 9.5)
                    {
                        double tauDrag = liveDynPressure >= 12.0 ? 0.85 : 1.50;
                        double alpha = Math.Max(0.012, Math.Min(0.25, fdt / tauDrag));
                        double rawRatio = Math.Max(boosterDragMin, Math.Min(boosterDragMax, aDragMeasured / aDragModel));
                        landDragScaleFactor = Math.Max(
                            boosterDragMin,
                            Math.Min(boosterDragMax, landDragScaleFactor + (rawRatio - landDragScaleFactor) * alpha));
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

            double effectiveDragFactor = ComputeEffectiveSfsDragFactor(rocket, true);
            double curRetroErrDeg = velF.sqrMagnitude > 4f
                ? Mathf.Abs(Mathf.DeltaAngle(currentPitch, Vector2.SignedAngle(-velF.normalized, localUp)))
                : 0.0;
            double straightenReserveSec = Math.Max(0.6, Math.Min(3.0, EstimateFlipTimeSeconds(Math.Max(curRetroErrDeg, 15.0), effAngAccelDeg, effMaxRateDeg)));
            double burnTriggerAlt = vacuumBurnTriggerAlt;
            bool inPreLandingPhase = !landPhaseInitialized ||
                                     landPhase == LandingPhase.BoostbackBurn ||
                                     landPhase == LandingPhase.Coast ||
                                     landPhase == LandingPhase.EntryBurn ||
                                     landPhase == LandingPhase.Glide;
            if (hasAtmo && inPreLandingPhase)
            {
                float burnTriggerInterval = (landLastBurnTriggerTime > -900f && trueAGL < landCachedBurnTriggerAlt * 1.6)
                    ? 0.08f
                    : 0.25f;
                bool needBurnTriggerRecompute = !landPhaseInitialized ||
                                                landLastBurnTriggerTime < -900f ||
                                                (Time.unscaledTime - landLastBurnTriggerTime) >= burnTriggerInterval;
                if (needBurnTriggerRecompute)
                {
                    double simGroundSurf = Math.Abs(signedDistToTarget) < 60.0
                        ? Math.Min(surfaceHeight, targetSurfHeight)
                        : surfaceHeight;
                    ComputeAtmosphericHoverslamTriggerAlt(
                        planet, pos, vel, planetRadius, simGroundSurf, lowestOffset,
                        liveMass, minFinalMass, effectiveDragFactor,
                        hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                        thrustForPlan, mdotForPlan, triggerNominalThrottle, maxCurveDecel,
                        landTouchdownSpeed, spoolSeconds + straightenReserveSec, adaptiveIgnBufferAlt, adaptiveFlareAlt,
                        vacuumBurnTriggerAlt,
                        out burnTriggerAlt, out _, out _);
                    landCachedBurnTriggerAlt = burnTriggerAlt;
                    landLastBurnTriggerTime = Time.unscaledTime;
                }
                else
                {
                    burnTriggerAlt = landCachedBurnTriggerAlt;
                }
            }
            bool blockedByHighAtmo = hasAtmo && atmoHeight > 100.0 && trueAGL > atmoHeight * 0.88;
            EvaluateReentryLookahead(planet, pos, vel, g, out float liveTemp, out float lookaheadAeroTemp, out float minHeatVel, effectiveDragFactor, liveMass);
            ReadRocketThermalState(rocket, out float maxPartTemp, out float maxPartHeatRatio);

            if (!landPartTempSeeded)
            {
                landPrevMaxPartTemp = maxPartTemp;
                landFilteredPartTempRate = 0f;
                landPartTempSeeded = true;
            }
            else
            {
                float rawTempRate = (maxPartTemp - landPrevMaxPartTemp) / fdt;
                landFilteredPartTempRate = landFilteredPartTempRate * 0.70f + rawTempRate * 0.30f;
                landPrevMaxPartTemp = maxPartTemp;
            }

            float currentFuelPct = activeEngineCount > 0
                ? GetRocketFuelPercent(rocket, true)
                : GetRocketFuelPercent(rocket, false);
            ComputePhysicsLandingFuelReserve(
                planet, hasAtmo, atmoHeight, targetSurfHeight, trueAGL, totalSpeed, g, minHeatVel,
                effectiveDragFactor, liveMass, availableFuelMass, thrustForPlan, mdotForPlan,
                effectiveExhaustVel, nominalThrottle, currentFuelPct,
                out double requiredLandingFuelMass, out float reserveFuelPct, out bool hasValidMassIsp, out bool isInfiniteFuel);
            bool hasFuelForBoostback = isInfiniteFuel || (hasValidMassIsp
                ? (availableFuelMass > requiredLandingFuelMass * 1.05)
                : (currentFuelPct > reserveFuelPct + 1.0f));

            bool impactHitsSurface = true;
            double impactAngleRad = rocketAngleRad;
            double predictedError = signedDistToTarget;
            double predictedTimeToImpact = vDown > 1.0 ? trueAGL / vDown : 30.0;
            if (!landPhaseInitialized ||
                landPhase == LandingPhase.BoostbackBurn ||
                landPhase == LandingPhase.Coast ||
                landPhase == LandingPhase.EntryBurn ||
                landPhase == LandingPhase.Glide)
            {
                bool needBallisticRecompute;
                if (!landPhaseInitialized || !landBallisticCacheValid || landPhase != landLastBallisticPhase)
                {
                    needBallisticRecompute = true;
                }
                else if (landPhase == LandingPhase.BoostbackBurn)
                {
                    float bbPredInterval = Math.Abs(landCachedPredErr) < 800.0 ? 0.025f : 0.04f;
                    needBallisticRecompute = (Time.unscaledTime - landLastBallisticTime) >= bbPredInterval;
                }
                else if (landPhase == LandingPhase.EntryBurn)
                {
                    needBallisticRecompute = (Time.unscaledTime - landLastBallisticTime) >= 0.06f;
                }
                else
                {
                    needBallisticRecompute = (Time.unscaledTime - landLastBallisticTime) >= 0.12f;
                }

                if (needBallisticRecompute)
                {
                    bool simEntryInPred = false;
                    impactHitsSurface = PredictBallisticImpact(
                        planet, pos, vel, planetRadius, targetSurfHeight,
                        liveMass, minFinalMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                        simEntryInPred, activeMaxThrustForce, activeMaxMassFlow, burnTriggerAlt, -1.0,
                        out impactAngleRad, out predictedTimeToImpact, out _, out _,
                        evaluateHeat: false);

                    if (!impactHitsSurface && pe <= 2000.0)
                    {
                        impactHitsSurface = PredictBallisticImpact(
                            planet, pos, vel, planetRadius, targetSurfHeight,
                            liveMass, minFinalMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                            false, 0.0, 0.0, burnTriggerAlt, -1.0,
                            out impactAngleRad, out predictedTimeToImpact, out _, out _,
                            evaluateHeat: false);
                    }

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
                    landCachedTimeToImpact = predictedTimeToImpact;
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
                    predictedTimeToImpact = landCachedTimeToImpact;
                    predictedError = landCachedPredErr;
                }
            }
            else if (!landPredErrDerivSeeded)
            {
                landPrevPredErr = predictedError;
                landFilteredPredErrDot = 0.0;
                landPredErrDerivSeeded = true;
            }

            double overshootAlongVel = Math.Abs(vH) > 5.0 ? (-predictedError * Math.Sign(vH)) : 0.0;
            double boostbackTargetAngleRad = landTargetAngleRad;
            double boostbackError = impactHitsSurface
                ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - boostbackTargetAngleRad) * planetRadius
                : signedDistToTarget;
            double boosterTerminalAlt = Math.Max(80.0, adaptiveTerminalAlt);

            if (vV > 0.0)
                landHasPassedApoapsis = false;
            else if (vV <= -AutoLandTuning.EntryMinDescentSpeed)
                landHasPassedApoapsis = true;

            if (landPhaseInitialized && landPhase == LandingPhase.EntryBurn)
                landEntryBurnElapsed += fdt;
            else if (landEntryBurnCooldownTimer > 0f)
                landEntryBurnCooldownTimer = Mathf.Max(0f, landEntryBurnCooldownTimer - fdt);

            if (landMccCooldownTimer > 0f)
                landMccCooldownTimer = Mathf.Max(0f, landMccCooldownTimer - fdt);

            double angleToRetro = velF.sqrMagnitude > 4f
                ? Mathf.Abs(Mathf.DeltaAngle(currentPitch, Vector2.SignedAngle(-velF.normalized, localUp)))
                : 0.0;
            double entryFlipTime = Math.Max(4.0, Math.Min(28.0, EstimateFlipTimeSeconds(Math.Max(angleToRetro, 60.0), effAngAccelDeg, effMaxRateDeg)));
            double adaptiveEntryPreAlignBuffer = Math.Max(AutoLandTuning.EntryPreAlignAtmoBufferMeters, Math.Min(25000.0, vDown * entryFlipTime));
            float landRetroDeg = velF.sqrMagnitude > 9f
                ? Mathf.Clamp(Vector2.SignedAngle(-velF.normalized, localUp), -AutoLandTuning.HoverslamMaxTiltDeg, AutoLandTuning.HoverslamMaxTiltDeg)
                : 0f;
            double burnFlipTime = Math.Max(1.5, Math.Min(14.0, EstimateFlipTimeSeconds(Math.Max(Mathf.Abs(Mathf.DeltaAngle(currentPitch, landRetroDeg)), 25.0), effAngAccelDeg, effMaxRateDeg)));
            double preBurnAlignAlt = Math.Max(burnTriggerAlt * 1.15, burnTriggerAlt + vDown * burnFlipTime);

            double safeSpeedCap = hasAtmo ? ComputeDensitySafeSpeedCap(altSeaLevel, atmoHeight, minHeatVel) : double.PositiveInfinity;
            double entryStartSpeed = hasAtmo
                ? Math.Max(safeSpeedCap, Math.Max(AutoLandTuning.EntryMinStartSpeed, minHeatVel * 1.24))
                : double.PositiveInfinity;
            double entryExitSpeed = Math.Min(255.0, Math.Max(195.0, Math.Min(safeSpeedCap, entryStartSpeed) - AutoLandTuning.EntryExitSpeedHysteresis));

            bool isDescendingInAtmo = hasAtmo && effectiveMaxAccel > 0.01 &&
                                      landHasPassedApoapsis &&
                                      vV < -15.0 &&
                                      trueAGL > burnTriggerAlt * 1.05 &&
                                      (altSeaLevel <= atmoHeight * 0.85 ||
                                       (liveAtmoDensity > AutoLandTuning.EntryMinAtmoDensity &&
                                        (liveTemp >= AutoLandTuning.EntryAeroTempStartC || maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC)));

            bool guidedOvershootTrigger = hasAtmo &&
                                          effectiveMaxAccel > 0.01 &&
                                          landHasPassedApoapsis &&
                                          vV < -15.0 &&
                                          altSeaLevel <= atmoHeight * 0.72 &&
                                          trueAGL > burnTriggerAlt * 1.15 &&
                                          totalSpeed >= 220.0 &&
                                          Math.Abs(vH) >= 15.0 &&
                                          overshootAlongVel > 250.0 &&
                                          (isInfiniteFuel || !hasValidMassIsp || availableFuelMass > requiredLandingFuelMass * 1.05);

            bool realAtmoHeating = hasAtmo && (liveTemp >= 200.0f || lookaheadAeroTemp >= 280.0f);
            bool thermalTriggerActive = isDescendingInAtmo &&
                                        realAtmoHeating &&
                                        totalSpeed >= AutoLandTuning.EntryMinStartSpeed &&
                                        vDown >= 200.0 &&
                                        (maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioTrigger ||
                                         (maxPartHeatRatio >= 0.20f && landFilteredPartTempRate >= 10.0f) ||
                                         (maxPartHeatRatio >= 0.58f && landFilteredPartTempRate > 12.0f) ||
                                         maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC);
            bool thermalReigniteTrigger = isDescendingInAtmo &&
                                          realAtmoHeating &&
                                          totalSpeed >= 360.0 &&
                                          vDown >= 200.0 &&
                                          ((maxPartHeatRatio >= 0.48f && landFilteredPartTempRate > 3.5f) ||
                                           maxPartHeatRatio >= 0.56f);
            bool canStartInitialEntry = landEntryBurnCount == 0;
            bool canReigniteEntry = landEntryBurnCount > 0 &&
                                    landEntryBurnCount <= AutoLandTuning.MaxEntryBurnReignitions &&
                                    landEntryBurnCooldownTimer <= 0f;
            bool needsEntryBurnNow = realAtmoHeating &&
                                     totalSpeed >= AutoLandTuning.EntryMinStartSpeed &&
                                     vDown >= 200.0 &&
                                     ((canStartInitialEntry && (thermalTriggerActive || guidedOvershootTrigger)) ||
                                      (canReigniteEntry && thermalReigniteTrigger));
            double boostbackMinAlt = vV > -5.0 ? 450.0 : Math.Max(burnTriggerAlt * 1.15, 450.0);

            if (!landPhaseInitialized)
            {
                landPhaseInitialized = true;
                ResetAutoLandAntiChatterState(rocket);
                landBurnEngineLatched = true;
                landBoostbackInitialSign = boostbackError >= 0.0 ? 1.0 : -1.0;

                if (trueAGL <= adaptiveTerminalAlt && vV < 1.0)
                {
                    landFinalBurnCommitted = true;
                    landBurnCoastPaused = false;
                    landPhase = LandingPhase.TerminalAlignment;
                }
                else if (needsEntryBurnNow)
                {
                    EnterEntryBurnPhase(false, "Entry Burn dimulai (proteksi panas atmosfer)!", "Entry Burn ignited (thermal protection)!");
                }
                else if (!blockedByHighAtmo && trueAGL <= burnTriggerAlt + 20.0 && vV < -1.0)
                {
                    landBurnCoastPaused = false;
                    landFinalBurnCommitted = false;
                    landThermalGuardActiveTimer = 0f;
                    landPhase = LandingPhase.LandingBurn;
                }
                else if ((!impactHitsSurface && pe > 2000.0) ||
                         (trueAGL > boostbackMinAlt &&
                          Math.Abs(boostbackError) > 60.0 &&
                          hasFuelForBoostback))
                {
                    landPhase = LandingPhase.BoostbackBurn;
                }
                else if (hasAtmo && (!landHasPassedApoapsis || vV > -AutoLandTuning.EntryMinDescentSpeed || altSeaLevel > atmoHeight * 0.40))
                {
                    landPhase = LandingPhase.Coast;
                }
                else
                {
                    landPhase = LandingPhase.Glide;
                }
                Debug.Log($"[SFSFlightProgram][Booster] Init: phase={landPhase} | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}% | Res={reserveFuelPct:0.#}%");
            }

            landDiagTrueAgl = trueAGL;
            landDiagVy = vV;
            landDiagHeatPct = maxPartHeatRatio * 100f;

            switch (landPhase)
            {
                case LandingPhase.BoostbackBurn:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landPostBoostbackTimer = 0f;

                    bool emergencyReentry = hasAtmo && effectiveMaxAccel > 0.01 &&
                                            (canStartInitialEntry || canReigniteEntry) &&
                                            landHasPassedApoapsis &&
                                            liveAtmoDensity > AutoLandTuning.EntryMinAtmoDensity &&
                                            vV < AutoLandTuning.BoostbackEmergencyEntryVv &&
                                            altSeaLevel <= atmoHeight * 0.95 &&
                                            trueAGL > burnTriggerAlt * 1.05 &&
                                            (maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioTrigger ||
                                             maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC);
                    if (emergencyReentry)
                    {
                        landBoostbackAlignLatched = false;
                        landMccCooldownTimer = 5.0f;
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "boostbackEnd", tiltDeg: currentPitch);
                        Debug.Log($"[SFSFlightProgram][Booster] BoostbackEnd: reason=emergencyEntry | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        EnterEntryBurnPhase(
                            landEntryBurnCount > 0,
                            landEntryBurnCount > 0 ? "Entry Burn aktif kembali (proteksi panas)!" : "Reentry cepat -> Entry Burn darurat!",
                            landEntryBurnCount > 0 ? "Entry Burn re-ignited (thermal protection)!" : "Fast reentry -> Emergency Entry Burn!");
                        break;
                    }

                    bool nearHoverslam = (vV < -15.0 && trueAGL <= Math.Max(burnTriggerAlt * 1.15, 380.0)) ||
                                         (vV < -1.0 && trueAGL <= Math.Max(burnTriggerAlt * 1.08, 300.0));
                    if (nearHoverslam)
                    {
                        landBoostbackAlignLatched = false;
                        landMccCooldownTimer = 5.0f;
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "boostbackEnd", tiltDeg: currentPitch);
                        Debug.Log($"[SFSFlightProgram][Booster] BoostbackEnd: reason=nearHoverslam | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        bool allowGlideNear = !hasAtmo ||
                                              (landHasPassedApoapsis &&
                                               vV <= -AutoLandTuning.EntryMinDescentSpeed &&
                                               altSeaLevel <= atmoHeight * 0.45);
                        landPhase = !blockedByHighAtmo && trueAGL <= burnTriggerAlt * 1.05
                            ? LandingPhase.LandingBurn
                            : (allowGlideNear ? LandingPhase.Glide : LandingPhase.Coast);
                        if (landPhase == LandingPhase.LandingBurn)
                        {
                            landBurnEngineLatched = true;
                            landBurnCoastPaused = false;
                            landFinalBurnCommitted = false;
                            landThermalGuardActiveTimer = 0f;
                            landBurnOnDwellTimer = 0f;
                            landBurnOffDwellTimer = 0f;
                            landBurnAttCutoffLatched = false;
                            Debug.Log($"[SFSFlightProgram][Booster] LandBurnStart: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00} | Thr={triggerNominalThrottle:0.00}");
                        }
                        nextDetailTextTime = 0f;
                        break;
                    }

                    if (!impactHitsSurface && pe > 2000.0)
                    {
                        currentSteering = SteeringMode.Retrograde;
                        if (Math.Abs(signedDistToTarget) > planetRadius * 0.25)
                        {
                            landBoostbackAlignLatched = false;
                            ApplyAutoLandThrottle(rocket, 0f, bypassDwell: false, reason: "boostbackOrbitWait", tiltDeg: currentPitch);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Boostback [Orbit] | {landResolvedName}: {SfsReflectionHelper.FormatMeters(Math.Abs(signedDistToTarget))}";
                        }
                        else
                        {
                            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                            float retroErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, retroDeg));
                            if (effectiveMaxAccel <= 0.01 || retroErr >= 24.0f)
                                landBoostbackAlignLatched = false;
                            else if (retroErr <= 12.0f)
                                landBoostbackAlignLatched = true;
                            ApplyAutoLandThrottle(rocket, landBoostbackAlignLatched ? 0.65f : 0f, bypassDwell: false, reason: "boostbackDeorbit", tiltDeg: currentPitch);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Deorbit Burn | Pe:{SfsReflectionHelper.FormatMeters(pe)} | P:{currentPitch:0.#}°";
                        }
                        break;
                    }

                    bool hitFuelReserve = !isInfiniteFuel &&
                                          (hasValidMassIsp
                                              ? (availableFuelMass <= requiredLandingFuelMass || currentFuelPct <= 0.5f)
                                              : (currentFuelPct <= reserveFuelPct));
                    bool withinTarget = Math.Abs(boostbackError) < AutoLandTuning.BoostbackStopErrorMeters;

                    double dvH = 0.0;
                    double dvV = 0.0;
                    if (!hitFuelReserve && !withinTarget)
                    {
                        double prevDvMag = Math.Sqrt(landCachedBbDvH * landCachedBbDvH + landCachedBbDvV * landCachedBbDvV);
                        float bbSolveInterval = (prevDvMag < 35.0 || Math.Abs(boostbackError) < 1200.0) ? 0.05f : 0.12f;
                        if (landBbSolveCacheValid &&
                            (Time.unscaledTime - landLastBbSolveTime) < bbSolveInterval)
                        {
                            dvH = landCachedBbDvH;
                            dvV = landCachedBbDvV;
                        }
                        else
                        {
                            SolveBoostbackRequiredVelocity(
                                planet, pos, upD, rightD, vH, vV, g,
                                planetRadius, targetSurfHeight, boostbackTargetAngleRad, signedDistToTarget,
                                boostbackError, predictedTimeToImpact,
                                liveMass, minFinalMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                                false, activeMaxThrustForce, activeMaxMassFlow, burnTriggerAlt,
                                out dvH, out dvV);
                            landCachedBbDvH = dvH;
                            landCachedBbDvV = dvV;
                            landLastBbSolveTime = Time.unscaledTime;
                            landBbSolveCacheValid = true;
                        }
                    }

                    double dvMag = Math.Sqrt(dvH * dvH + dvV * dvV);
                    bool dvDone = dvMag < AutoLandTuning.BoostbackStopDv && Math.Abs(boostbackError) < 35.0;
                    bool crossedTarget = landBoostbackStarted &&
                                         (boostbackError * landBoostbackInitialSign <= 0.0) &&
                                         Math.Abs(boostbackError) < 25.0;

                    if (hitFuelReserve || withinTarget || dvDone || crossedTarget)
                    {
                        string bbReason = hitFuelReserve ? "fuelReserve"
                            : (withinTarget ? "withinTarget"
                            : (dvDone ? "dvDone" : "crossedTarget"));
                        Debug.Log($"[SFSFlightProgram][Booster] BoostbackEnd: reason={bbReason} | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        landBoostbackAlignLatched = false;
                        landMccCooldownTimer = 5.0f;
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "boostbackEnd", tiltDeg: currentPitch);
                        bool canExitToGlide = !hasAtmo ||
                                              (landHasPassedApoapsis &&
                                               vV <= -AutoLandTuning.EntryMinDescentSpeed &&
                                               altSeaLevel <= atmoHeight * 0.40);
                        landPhase = canExitToGlide ? LandingPhase.Glide : LandingPhase.Coast;
                        float prePitch = ComputeCoastPreEntryPitch(
                            velF, localUp, upD, rightD, vV, vH, altSeaLevel, atmoHeight, hasAtmo, adaptiveEntryPreAlignBuffer, out bool usePureRetro);
                        if (usePureRetro)
                        {
                            currentSteering = SteeringMode.Retrograde;
                        }
                        else
                        {
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = prePitch;
                        }
                        if (hitFuelReserve)
                        {
                            MsgDrawer.main.Log(Localization.T(
                                $"Boostback berhenti (cadangan fuel landing {reserveFuelPct:0.#}%).",
                                $"Boostback ended (reserved {reserveFuelPct:0.#}% landing fuel)."));
                        }
                        if (CanUpdateDetailText(true))
                            CurrentDetailText = $"Coast | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | D:{landDragScaleFactor:0.00}";
                        break;
                    }

                    Vector2 dvWorld = new Vector2(
                        (float)(rightD.x * dvH + upD.x * dvV),
                        (float)(rightD.y * dvH + upD.y * dvV));
                    float corrPitch = dvWorld.sqrMagnitude > 1e-4f
                        ? Vector2.SignedAngle(dvWorld.normalized, localUp)
                        : 0f;

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = corrPitch;

                    float pitchErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, corrPitch));
                    ManageAutoLandEntryRcs(rocket, pitchErr, true, pitchErr > 8.0f);
                    if (effectiveMaxAccel <= 0.01 || pitchErr >= 24.0f)
                        landBoostbackAlignLatched = false;
                    else if (pitchErr <= 12.0f)
                        landBoostbackAlignLatched = true;

                    bool alignedForBurn = landBoostbackAlignLatched && effectiveMaxAccel > 0.01;
                    if (alignedForBurn)
                    {
                        landBoostbackStarted = true;
                        float corrThrottle = Mathf.Clamp((float)(dvMag / AutoLandTuning.BoostbackDvRampSpeed), 0.04f, 1.0f);
                        double singleTickCap = dvMag / Math.Max(0.1, effectiveMaxAccel * fdt * 4.0);
                        corrThrottle = Mathf.Min(corrThrottle, Mathf.Clamp((float)singleTickCap, 0.04f, 1.0f));
                        if (pitchErr > 12f)
                            corrThrottle *= Mathf.Lerp(1f, 0.35f, Mathf.Clamp01((pitchErr - 12f) / 12f));
                        ApplyAutoLandThrottle(rocket, corrThrottle, bypassDwell: false, reason: "boostbackBurn", tiltDeg: currentPitch);
                    }
                    else
                    {
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: false, reason: "boostbackAlignCut", tiltDeg: currentPitch);
                    }

                    if (CanUpdateDetailText())
                    {
                        string modeTag = alignedForBurn ? "Burn" : "Flip";
                        CurrentDetailText = $"Boostback [{modeTag}] | dV:{dvMag:0.#}m/s | Err:{SfsReflectionHelper.FormatMeters(predictedError)}";
                    }
                    break;
                }

                case LandingPhase.Coast:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "coast", tiltDeg: currentPitch);
                    landPostBoostbackTimer += fdt;

                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, burnTriggerAlt, adaptiveTerminalAlt, false);

                    if (needsEntryBurnNow)
                    {
                        bool isReignition = landEntryBurnCount > 0;
                        bool isGuidedTrigger = !thermalTriggerActive && guidedOvershootTrigger;
                        EnterEntryBurnPhase(
                            isReignition,
                            isReignition
                                ? "Entry Burn aktif kembali (proteksi/koreksi)!"
                                : (isGuidedTrigger
                                    ? "Entry Burn dimulai (koreksi target Launchpad)!"
                                    : "Entry Burn dimulai (proteksi panas atmosfer)!"),
                            isReignition
                                ? "Entry Burn re-ignited (thermal/guidance)!"
                                : (isGuidedTrigger
                                    ? "Entry Burn ignited (Launchpad target pull-back)!"
                                    : "Entry Burn ignited (thermal protection)!"));
                        break;
                    }

                    bool enteringBurn = !blockedByHighAtmo &&
                                        ((vV < -1.0 && trueAGL <= burnTriggerAlt) || trueAGL <= adaptiveTerminalAlt + 10.0);
                    if (enteringBurn)
                    {
                        Debug.Log($"[SFSFlightProgram][Booster] LandBurnStart: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00} | Thr={triggerNominalThrottle:0.00}");
                        landPhase = LandingPhase.LandingBurn;
                        landBurnEngineLatched = true;
                        landBurnCoastPaused = false;
                        landFinalBurnCommitted = false;
                        landThermalGuardActiveTimer = 0f;
                        landBurnOnDwellTimer = 0f;
                        landBurnOffDwellTimer = 0f;
                        landBurnAttCutoffLatched = false;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    int maxMcc = Math.Max(AutoLandTuning.MaxMidCourseCorrections, 2);
                    bool coastInMccBand = trueAGL > Math.Max(burnTriggerAlt * 1.40, 1800.0) &&
                                          (!hasAtmo || !landHasPassedApoapsis || altSeaLevel <= 35000.0 || altSeaLevel > atmoHeight * 0.90);
                    double coastMccThresh = (hasAtmo && altSeaLevel > atmoHeight * 0.90) ? 450.0 : 350.0;
                    bool allowCoastMcc = landMccCount < maxMcc &&
                                         landMccCooldownTimer <= 0f &&
                                         landPostBoostbackTimer >= AutoLandTuning.PostBoostbackSettleSec &&
                                         effectiveMaxAccel > 0.01 &&
                                         hasFuelForBoostback &&
                                         coastInMccBand &&
                                         Math.Abs(boostbackError) >= coastMccThresh;
                    if (allowCoastMcc)
                    {
                        landMccCount++;
                        Debug.Log($"[SFSFlightProgram][Booster] MCC #{landMccCount}: AGL={trueAGL:0}m | Err={boostbackError:0}m | Fuel={currentFuelPct:0.#}%");
                        landPostBoostbackTimer = 0f;
                        landBoostbackInitialSign = boostbackError >= 0.0 ? 1.0 : -1.0;
                        landBoostbackHasSolvedVh = false;
                        landBbSolveCacheValid = false;
                        landBoostbackStarted = false;
                        landBoostbackAlignLatched = false;
                        landPhase = LandingPhase.BoostbackBurn;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float preEntryPitch = ComputeCoastPreEntryPitch(
                        velF, localUp, upD, rightD, vV, vH, altSeaLevel, atmoHeight, hasAtmo, adaptiveEntryPreAlignBuffer, out bool usePureRetro);
                    if (usePureRetro)
                    {
                        currentSteering = SteeringMode.Retrograde;
                    }
                    else
                    {
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = preEntryPitch;
                    }

                    float coastAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, preEntryPitch));
                    bool forceCoastRcs = coastAttErr > 12.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f;
                    bool allowCoastRcs = coastAttErr > 6.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 4.0f ||
                                         !hasAtmo || vV <= 0.0 ||
                                         altSeaLevel <= atmoHeight + Math.Max(8000.0, atmoHeight * 0.25);
                    ManageAutoLandEntryRcs(rocket, coastAttErr, allowCoastRcs, forceCoastRcs);

                    bool waitingGuidedEntry = hasAtmo &&
                                              altSeaLevel <= atmoHeight * 0.72 &&
                                              totalSpeed >= 220.0 &&
                                              overshootAlongVel > 250.0;
                    bool enterGlidePhase = !needsEntryBurnNow &&
                                           !waitingGuidedEntry &&
                                           (!hasAtmo ||
                                            (landHasPassedApoapsis &&
                                             vV <= -AutoLandTuning.EntryMinDescentSpeed &&
                                             altSeaLevel < atmoHeight * 0.85 &&
                                             maxPartHeatRatio < AutoLandTuning.EntryPartHeatRatioStop));
                    if (enterGlidePhase)
                    {
                        Debug.Log($"[SFSFlightProgram][Booster] Coast->Glide: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00}");
                        landPhase = LandingPhase.Glide;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    if (CanUpdateDetailText())
                    {
                        float coastTgtPitch = usePureRetro
                            ? (velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f)
                            : preEntryPitch;
                        CurrentDetailText = $"Coast | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | D:{landDragScaleFactor:0.00} | P:{currentPitch:0}/{coastTgtPitch:0}°";
                    }
                    break;
                }

                case LandingPhase.EntryBurn:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, burnTriggerAlt, adaptiveTerminalAlt, true);

                    if (!blockedByHighAtmo && (trueAGL <= burnTriggerAlt * 1.05 || trueAGL <= adaptiveTerminalAlt + 10.0))
                    {
                        Debug.Log($"[SFSFlightProgram][Booster] LandBurnStart: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00} | Thr={triggerNominalThrottle:0.00}");
                        landEntryBurnCooldownTimer = AutoLandTuning.EntryBurnCooldownSec;
                        landEntryAlignLatched = false;
                        landPhase = LandingPhase.LandingBurn;
                        landBurnEngineLatched = true;
                        landBurnCoastPaused = false;
                        landFinalBurnCommitted = false;
                        landThermalGuardActiveTimer = 0f;
                        landBurnOnDwellTimer = 0f;
                        landBurnOffDwellTimer = 0f;
                        landBurnAttCutoffLatched = false;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    bool forcedExit = !hasAtmo ||
                                      vV >= AutoLandTuning.EntryExitAscentVv ||
                                      effectiveMaxAccel <= 0.01 ||
                                      liveAtmoDensity <= AutoLandTuning.EntryMinAtmoDensity * 0.5;

                    bool realisticEntryDone = !hasAtmo ||
                                              totalSpeed <= Math.Max(220.0, entryExitSpeed) ||
                                              vDown <= 180.0 ||
                                              (liveTemp < 140.0f && landEntryBurnElapsed >= 1.5f) ||
                                              landEntryBurnElapsed >= 9.0f;

                    bool activelyHeatingEntry = maxPartHeatRatio >= 0.34f &&
                                                (liveTemp > maxPartTemp + 10.0f || landFilteredPartTempRate > 1.5f);
                    bool speedStillHighForExit = totalSpeed > entryExitSpeed && maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioStop * 0.75f;
                    bool thermalSafe = !activelyHeatingEntry &&
                                       !speedStillHighForExit &&
                                       ((maxPartHeatRatio < AutoLandTuning.EntryPartHeatRatioStop &&
                                         maxPartTemp <= AutoLandTuning.EntryPartTempStopC &&
                                         landFilteredPartTempRate <= 0.0f) ||
                                        maxPartHeatRatio < AutoLandTuning.EntryPartHeatRatioStop * 0.85f);
                    bool extremeThermalEmergency = maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioTrigger ||
                                                   maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC ||
                                                   activelyHeatingEntry;

                    bool guidedOnTargetExit = thermalSafe && overshootAlongVel <= 100.0;
                    bool undershotExit = overshootAlongVel < -150.0 && !extremeThermalEmergency;
                    bool preserveLandingFuelExit = !isInfiniteFuel && hasValidMassIsp &&
                                                   availableFuelMass <= requiredLandingFuelMass;
                    bool latchElapsed = landEntryBurnElapsed >= AutoLandTuning.EntryBurnMinDurationSec;

                    if (forcedExit || realisticEntryDone || (latchElapsed && (guidedOnTargetExit || undershotExit || preserveLandingFuelExit)))
                    {
                        landEntryAlignLatched = false;
                        ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "entryEnd", tiltDeg: currentPitch);
                        landEntryBurnCooldownTimer = AutoLandTuning.EntryBurnCooldownSec;
                        landPhase = (!landHasPassedApoapsis || altSeaLevel > atmoHeight * 0.85) ? LandingPhase.Coast : LandingPhase.Glide;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    bool hotParts = maxPartHeatRatio >= 0.55f || maxPartTemp > AutoLandTuning.EntryPureRetroTempC;
                    float entryTrim = (!hotParts && Math.Abs(predictedError) > 10.0)
                        ? Mathf.Clamp((float)(predictedError * AutoLandTuning.EntryBurnTrimGainDegPerMeter), -AutoLandTuning.EntryBurnMaxPitchTrimDeg, AutoLandTuning.EntryBurnMaxPitchTrimDeg)
                        : 0f;
                    float cmdPitch = Mathf.Clamp(retroDeg + entryTrim, -82f, 82f);

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = cmdPitch;

                    float attErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    float retroDot = velF.sqrMagnitude > 4f ? Vector2.Dot(thrustAxis, -velF.normalized) : uprightDot;
                    if (effectiveMaxAccel <= 0.01 ||
                        attErr >= 25.0f ||
                        retroDot < 0.45f ||
                        (vV < -10.0 && uprightDot < 0.0f))
                    {
                        landEntryAlignLatched = false;
                    }
                    else if (attErr <= 12.0f &&
                             retroDot >= 0.65f &&
                             !(vV < -10.0 && uprightDot < 0.15f))
                    {
                        landEntryAlignLatched = true;
                    }
                    bool entryAttitudeUnsafe = !landEntryAlignLatched;
                    ManageAutoLandEntryRcs(rocket, attErr, true, entryAttitudeUnsafe || attErr > 8.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    float thr = landEntryAlignLatched
                        ? ComputeEntryBurnGuidedThrottle(
                            overshootAlongVel, totalSpeed, entryExitSpeed,
                            liveTemp, lookaheadAeroTemp, maxPartTemp, maxPartHeatRatio,
                            landFilteredPartTempRate, thermalSafe, attErr, allowAligned: true)
                        : 0f;
                    if (entryAttitudeUnsafe)
                        landSmoothedThrottle = 0f;
                    ApplyAutoLandThrottle(rocket, thr, bypassDwell: extremeThermalEmergency, reason: "entryBurn", tiltDeg: currentPitch);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Entry Burn | Spd:{totalSpeed:0}m/s | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0}/{cmdPitch:0}° | Thr:{thr * 100f:0}%";
                    break;
                }

                case LandingPhase.Glide:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "glide", tiltDeg: currentPitch);
                    landPostBoostbackTimer += fdt;

                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, burnTriggerAlt, adaptiveTerminalAlt, false);

                    if (needsEntryBurnNow)
                    {
                        bool isGuidedTrigger = !thermalTriggerActive && guidedOvershootTrigger;
                        EnterEntryBurnPhase(
                            true,
                            isGuidedTrigger ? "Entry Burn aktif kembali (koreksi target)!" : "Entry Burn aktif kembali (proteksi panas)!",
                            isGuidedTrigger ? "Entry Burn re-ignited (target pull-back)!" : "Entry Burn re-ignited (thermal protection)!");
                        break;
                    }

                    bool enteringBurn = !blockedByHighAtmo &&
                                        ((vV < -1.0 && trueAGL <= burnTriggerAlt) || trueAGL <= boosterTerminalAlt + 10.0);
                    if (enteringBurn)
                    {
                        Debug.Log($"[SFSFlightProgram][Booster] LandBurnStart: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00} | Thr={triggerNominalThrottle:0.00}");
                        landPhase = LandingPhase.LandingBurn;
                        landBurnEngineLatched = true;
                        landBurnCoastPaused = false;
                        landFinalBurnCommitted = false;
                        landThermalGuardActiveTimer = 0f;
                        landBurnOnDwellTimer = 0f;
                        landBurnOffDwellTimer = 0f;
                        landBurnAttCutoffLatched = false;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    int maxMcc = Math.Max(AutoLandTuning.MaxMidCourseCorrections, 2);
                    bool allowGlideMcc = landMccCount < maxMcc &&
                                         landMccCooldownTimer <= 0f &&
                                         landPostBoostbackTimer >= AutoLandTuning.PostBoostbackSettleSec &&
                                         effectiveMaxAccel > 0.01 &&
                                         hasFuelForBoostback &&
                                         maxPartHeatRatio < 0.55f &&
                                         trueAGL > Math.Max(burnTriggerAlt * 1.25, 2200.0) &&
                                         (!hasAtmo || altSeaLevel <= atmoHeight * 0.82) &&
                                         Math.Abs(predictedError) >= 400.0;
                    if (allowGlideMcc)
                    {
                        landMccCount++;
                        Debug.Log($"[SFSFlightProgram][Booster] MCC #{landMccCount}: AGL={trueAGL:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        landPostBoostbackTimer = 0f;
                        landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;
                        landBoostbackHasSolvedVh = false;
                        landBbSolveCacheValid = false;
                        landBoostbackStarted = false;
                        landBoostbackAlignLatched = false;
                        landPhase = LandingPhase.BoostbackBurn;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float glideTargetDiagPitch = 0f;
                    if (velF.sqrMagnitude > 9f && vV < -2.0)
                    {
                        float pureRetroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
                        float glideAttPreErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, pureRetroPitch));

                        if (trueAGL <= preBurnAlignAlt)
                        {
                            landGlideAoARecovery = false;
                            float glideMaxTilt = 22.0f;
                            if (trueAGL <= adaptiveStrictVertAlt)
                            {
                                glideMaxTilt = 0f;
                            }
                            else if (trueAGL <= boosterTerminalAlt)
                            {
                                float tBand = Mathf.Clamp01((float)((trueAGL - adaptiveStrictVertAlt) /
                                                                    Math.Max(1.0, boosterTerminalAlt - adaptiveStrictVertAlt)));
                                glideMaxTilt = Mathf.Lerp(0f, 4.0f, tBand);
                            }
                            else if (trueAGL <= 400.0)
                            {
                                float zBand = Mathf.Clamp01((float)((trueAGL - boosterTerminalAlt) /
                                                                    Math.Max(1.0, 400.0 - boosterTerminalAlt)));
                                glideMaxTilt = Mathf.Lerp(4.0f, 22.0f, zBand);
                            }
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = Mathf.Clamp(pureRetroPitch, -glideMaxTilt, glideMaxTilt);
                            glideTargetDiagPitch = targetFixedPitch;
                        }
                        else if (hasAtmo && altSeaLevel < atmoHeight * 0.85 && totalSpeed <= 450.0 &&
                                 (!hasAtmo || altSeaLevel <= atmoHeight * 0.40) &&
                                 maxPartHeatRatio < 0.55f)
                        {
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = ComputeAntiTumbleAeroGlidePitch(
                                velF, localUp, thrustAxis, rocket.rb2d.angularVelocity,
                                predictedError, landFilteredPredErrDot, vH, liveAtmoDensity, totalSpeed,
                                altSeaLevel, atmoHeight, hasAtmo, glideAttPreErr);
                            glideTargetDiagPitch = targetFixedPitch;
                        }
                        else
                        {
                            landGlideAoARecovery = false;
                            currentSteering = SteeringMode.Retrograde;
                            glideTargetDiagPitch = pureRetroPitch;
                        }
                    }
                    else if (velF.sqrMagnitude > 4f && !(Math.Abs(vH) < 2.0 && vV > -3.0))
                    {
                        currentSteering = SteeringMode.Retrograde;
                        glideTargetDiagPitch = Vector2.SignedAngle(-velF.normalized, localUp);
                    }
                    else
                    {
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = 0f;
                        glideTargetDiagPitch = 0f;
                    }

                    float glideAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, glideTargetDiagPitch));
                    ManageAutoLandEntryRcs(rocket, glideAttErr, true, landGlideAoARecovery || glideAttErr > 12.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Glide | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | D:{landDragScaleFactor:0.00} | P:{currentPitch:0}/{glideTargetDiagPitch:0}°";
                    break;
                }

                case LandingPhase.LandingBurn:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, totalSpeed, g, hasAtmo, burnTriggerAlt, boosterTerminalAlt, true);

                    float phiMax;
                    if (trueAGL > 600.0)
                    {
                        phiMax = (Math.Abs(vX) > 30.0 || Math.Abs(xErrToPad) > 300.0) ? 38.0f : 30.0f;
                    }
                    else if (trueAGL > 200.0)
                    {
                        float hiTilt = Math.Abs(vX) > 25.0 ? 34.0f : 30.0f;
                        phiMax = Mathf.Lerp(16.0f, hiTilt, Mathf.Clamp01((float)((trueAGL - 200.0) / 400.0)));
                    }
                    else if (trueAGL > boosterTerminalAlt)
                    {
                        phiMax = Mathf.Lerp(8.0f, 16.0f, Mathf.Clamp01((float)((trueAGL - boosterTerminalAlt) / Math.Max(1.0, 200.0 - boosterTerminalAlt))));
                    }
                    else if (trueAGL > 25.0)
                    {
                        phiMax = Mathf.Lerp(1.5f, 4.0f, Mathf.Clamp01((float)((trueAGL - 25.0) / Math.Max(1.0, boosterTerminalAlt - 25.0))));
                    }
                    else if (trueAGL > 10.0)
                    {
                        phiMax = Mathf.Lerp(0.0f, 1.5f, Mathf.Clamp01((float)((trueAGL - 10.0) / 15.0)));
                    }
                    else
                    {
                        phiMax = 0.0f;
                    }

                    if (twr > 3.0 && trueAGL > boosterTerminalAlt && trueAGL < 2500.0)
                    {
                        double twrTiltScale = Math.Max(0.55, Math.Min(1.0, Math.Sqrt(3.0 / twr)));
                        phiMax = Math.Min(phiMax, (float)Math.Max(14.0, phiMax * twrTiltScale));
                    }

                    double hToPad = Math.Max(5.0, trueAGL - adaptiveFlareAlt);
                    double vxGuide = (isObjectPad && trueAGL <= 800.0) ? vXRel : vX;
                    double vDownGuide = (isObjectPad && trueAGL <= 250.0) ? vDownRel : vDown;
                    double tdSpdBurn = (isObjectPad && trueAGL <= 250.0)
                        ? Math.Max(0.95, Math.Min((double)landTouchdownSpeed, 1.25))
                        : (double)landTouchdownSpeed;
                    double tGo = Math.Max(2.0, (2.0 * hToPad) / Math.Max(vDownGuide + tdSpdBurn, 6.0));
                    double axZem = (6.0 * xErrToPad) / (tGo * tGo) - (4.0 * vxGuide) / tGo;
                    double absPadRange = Math.Abs(xErrToPad);
                    double vxPull = trueAGL > 400.0
                        ? Math.Sign(xErrToPad) * Math.Min(120.0, absPadRange / Math.Max(tGo, 6.0))
                        : 0.0;
                    double axDampFallback = 0.45 * (vxPull - vxGuide);
                    double zemMaxRange = trueAGL > 3000.0
                        ? Math.Max(3500.0, trueAGL * 1.15)
                        : Math.Min(3500.0, trueAGL * 0.85 + 250.0);
                    double zemBlendEnd = zemMaxRange + (trueAGL > 3000.0 ? 1200.0 : 600.0);
                    double axHoriz;
                    if (absPadRange <= zemMaxRange)
                    {
                        axHoriz = axZem;
                    }
                    else if (absPadRange >= zemBlendEnd)
                    {
                        axHoriz = axDampFallback;
                    }
                    else
                    {
                        double zBlend = (zemBlendEnd - absPadRange) / Math.Max(1.0, zemBlendEnd - zemMaxRange);
                        axHoriz = axDampFallback + (axZem - axDampFallback) * zBlend;
                    }
                    if (xErrToPad * vxGuide < 0.0 && Math.Abs(vxGuide) > 15.0)
                    {
                        axHoriz += -0.65 * vxGuide;
                    }
                    double safeLatDecel = Math.Max(3.5, Math.Min(10.0, effectiveMaxAccel * 0.20));
                    double maxSafeVx = Math.Sqrt(2.0 * safeLatDecel * Math.Max(0.0, trueAGL - boosterTerminalAlt * 0.65)) + 7.0;
                    if (trueAGL < 1500.0)
                    {
                        if (Math.Abs(vxGuide) > maxSafeVx)
                            axHoriz = -1.35 * vxGuide;
                        else if (Math.Abs(vxGuide) > maxSafeVx * 0.82 && axHoriz * vxGuide > 0.0)
                            axHoriz = 0.0;
                    }
                    if (isObjectPad && trueAGL <= 800.0)
                    {
                        double vPadMax = Math.Sqrt(2.0 * 1.4 * Math.Abs(xErrToPad));
                        if (xErrToPad * vXRel > 0.0 && Math.Abs(vXRel) > vPadMax + 0.5)
                        {
                            double axBrakeCap = 1.25 * (Math.Sign(xErrToPad) * vPadMax - vXRel);
                            axHoriz = xErrToPad > 0.0 ? Math.Min(axHoriz, axBrakeCap) : Math.Max(axHoriz, axBrakeCap);
                        }
                        else if (Math.Abs(xErrToPad) < 1.0 && Math.Abs(vXRel) > 1.5)
                        {
                            axHoriz = -1.25 * vXRel;
                        }
                    }
                    double axCmd = axHoriz - 0.10 * landFilteredVhDot;
                    double maxLatAccel = Math.Max(6.0, Math.Min(18.0, effectiveMaxAccel * 0.35));
                    axCmd = Math.Max(-maxLatAccel, Math.Min(maxLatAccel, axCmd));

                    double aDragVertNow = (hasAtmo && liveAtmoDensity > 1e-6 && totalSpeed > 1.0)
                        ? ((effectiveDragFactor / Math.Max(0.1, liveMass)) * liveAtmoDensity * totalSpeed * vDown)
                        : 0.0;
                    double safeAgl = Math.Max(trueAGL - 12.0, 1.0);
                    double reqVertAccel = Math.Max(0.0, (vDown * vDown - landTouchdownSpeed * landTouchdownSpeed) / (2.0 * safeAgl) + g - 0.25 * aDragVertNow);
                    double emergTrigFrac = trueAGL < 500.0 ? 0.72 : 0.80;
                    bool vertEmergency = effectiveMaxAccel > 0.01 && vDown > landTouchdownSpeed + 2.0 && reqVertAccel >= emergTrigFrac * effectiveMaxAccel;
                    if (vertEmergency)
                    {
                        double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccel / Math.Max(0.1, effectiveMaxAccel) - emergTrigFrac) / Math.Max(0.05, 1.0 - emergTrigFrac)));
                        float emergTiltFloor;
                        if (trueAGL > 1500.0)
                        {
                            emergTiltFloor = (Math.Abs(vX) > 15.0 || Math.Abs(xErrToPad) > 80.0) ? 20.0f : 12.0f;
                        }
                        else if (trueAGL > 150.0)
                        {
                            emergTiltFloor = reqVertAccel > 1.02 * effectiveMaxAccel ? 8.0f : 16.0f;
                        }
                        else
                        {
                            emergTiltFloor = Mathf.Lerp(0f, 12.0f, Mathf.Clamp01((float)((trueAGL - 40.0) / 110.0)));
                        }
                        float emergMaxTilt = Mathf.Lerp(phiMax, Math.Min(phiMax, emergTiltFloor), (float)urgFrac);
                        phiMax = Math.Min(phiMax, emergMaxTilt);
                    }

                    double safeMaxCurve = Math.Max(2.0, effectiveMaxAccel * 0.78 - g);
                    double burnCurveDecel = Math.Min(aDesiredCurve, safeMaxCurve);

                    double cosTiltNow = Math.Max(0.70, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                    double aThrustVert = Math.Max(
                        g,
                        Math.Max(effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosTiltNow, g + burnCurveDecel * 0.5));

                    if (landThermalGuardCooldownTimer > 0f)
                        landThermalGuardCooldownTimer = Math.Max(0f, landThermalGuardCooldownTimer - fdt);

                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    bool aeroHeatStart = hasAtmo && liveTemp >= 220.0f;
                    bool aeroHeatPersist = hasAtmo && liveTemp >= 145.0f;
                    bool activelyHeating = aeroHeatPersist && (liveTemp > maxPartTemp + 15.0f || landFilteredPartTempRate > 2.5f);
                    bool criticalHeatStart = aeroHeatPersist && maxPartHeatRatio >= 0.80f && totalSpeed >= 260.0;
                    bool criticalHeatPersist = aeroHeatPersist && maxPartHeatRatio >= 0.65f && totalSpeed >= 240.0;
                    if (!landThermalGuardLatched)
                    {
                        landThermalGuardActiveTimer = 0f;
                        bool canStartGuard = vDown > 60.0 &&
                                             uprightDot > 0.35f &&
                                             effectiveMaxAccel > 0.01 &&
                                             (criticalHeatStart ||
                                              (landThermalGuardCooldownTimer <= 0f &&
                                               aeroHeatStart &&
                                               totalSpeed >= 330.0 &&
                                               ((maxPartHeatRatio >= 0.56f && activelyHeating) ||
                                                (maxPartHeatRatio >= 0.42f && landFilteredPartTempRate >= 12.0f) ||
                                                maxPartHeatRatio >= 0.66f)));
                        if (canStartGuard)
                        {
                            landThermalGuardLatched = true;
                            landThermalGuardActiveTimer = 0f;
                        }
                    }
                    else
                    {
                        landThermalGuardActiveTimer += fdt;
                        bool hardStopGuard = !hasAtmo || vDown <= 50.0 || uprightDot <= 0.25f;
                        bool cleanStopGuard = landThermalGuardActiveTimer >= 2.2f &&
                                              !criticalHeatPersist &&
                                              (liveTemp < 145.0f ||
                                               totalSpeed <= 250.0 ||
                                               (!activelyHeating && maxPartHeatRatio < 0.48f && totalSpeed <= 285.0));
                        if (hardStopGuard || cleanStopGuard)
                        {
                            landThermalGuardLatched = false;
                            landThermalGuardActiveTimer = 0f;
                            landThermalGuardCooldownTimer = 6.0f;
                        }
                    }
                    bool thermalGuardActive = landThermalGuardLatched;

                    bool recoverFlip = uprightDot < 0.35f || Mathf.Abs(currentPitch) > 50f;
                    float cmdPitch;
                    if (recoverFlip)
                    {
                        cmdPitch = (hasAtmo && liveAtmoDensity > 1e-4 && velF.sqrMagnitude > 400f)
                            ? Mathf.Clamp(Vector2.SignedAngle(-velF.normalized, localUp), -28.0f, 28.0f)
                            : 0f;
                    }
                    else if (phiMax <= 0.1f || (trueAGL <= 12.0 && Math.Abs(vX) < 0.15 && Math.Abs(xErrToPad) < 1.5))
                    {
                        cmdPitch = 0f;
                    }
                    else
                    {
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(axCmd, aThrustVert) * (180.0 / Math.PI)), -phiMax, phiMax);
                    }

                    float retroPitch = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    if (!recoverFlip && thermalGuardActive && maxPartHeatRatio >= 0.50f && trueAGL > 1500.0 && velF.sqrMagnitude > 4f)
                    {
                        float deltaFromRetro = Mathf.DeltaAngle(retroPitch, cmdPitch);
                        cmdPitch = Mathf.DeltaAngle(0f, retroPitch + Mathf.Clamp(deltaFromRetro, -15.0f, 15.0f));
                    }

                    if (!recoverFlip)
                    {
                        float thrustSteerBlend = SmoothStep01(0.06f, 0.26f, landSmoothedThrottle);
                        float coastAlignPitch = (vDown > 35.0 && velF.magnitude > 35.0f)
                            ? Mathf.Clamp(retroPitch, -18.0f, 18.0f)
                            : 0.0f;
                        cmdPitch = Mathf.LerpAngle(coastAlignPitch, cmdPitch, thrustSteerBlend);
                    }

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float burnPitchSlew = trueAGL > 1500.0 ? 22.0f : (vertEmergency ? 36.0f : 28.0f);
                    targetFixedPitch = uprightDot < 0.35f
                        ? cmdPitch
                        : Mathf.DeltaAngle(0f, Mathf.MoveTowardsAngle(targetFixedPitch, cmdPitch, burnPitchSlew * fdt));

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    if (effectiveMaxAccel <= 0.01 || uprightDot < 0.30f || burnAttErr > 60.0f)
                        landBurnAttCutoffLatched = true;
                    else if (uprightDot >= 0.45f && burnAttErr <= 45.0f)
                        landBurnAttCutoffLatched = false;

                    bool burnAttitudeHardCutoff = (landBurnAttCutoffLatched || effectiveMaxAccel <= 0.01) &&
                                                  !(vertEmergency && uprightDot > 0.35f && effectiveMaxAccel > 0.01);
                    bool burnGimbalAssist = !burnAttitudeHardCutoff && !vertEmergency && burnAttErr >= 30.0f;
                    ManageAutoLandEntryRcs(rocket, burnAttErr, true, burnAttitudeHardCutoff || burnGimbalAssist || vertEmergency || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    float appliedThrottle;
                    if (burnAttitudeHardCutoff)
                    {
                        appliedThrottle = 0f;
                        landSmoothedThrottle = 0f;
                        landVertDerivSeeded = false;
                    }
                    else if (burnGimbalAssist)
                    {
                        float gimbalTargetThr = Mathf.Lerp(0.25f, 0.18f, Mathf.Clamp01((burnAttErr - 30.0f) / 30.0f));
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, gimbalTargetThr, AutoLandTuning.ThrottleSlewPerSec * fdt);
                        landVertDerivSeeded = false;
                        appliedThrottle = landSmoothedThrottle;
                    }
                    else
                    {
                        bool useRelBurn = isObjectPad && trueAGL <= 250.0;
                        appliedThrottle = ComputeClosedLoopBurnThrottle(
                            trueAGL,
                            useRelBurn ? vYRel : vV,
                            useRelBurn ? vDownRel : vDown,
                            currentPitch, cmdPitch,
                            g, effectiveMaxAccel, burnCurveDecel, adaptiveFlareAlt,
                            0.01f, fdt,
                            useRelBurn ? Math.Max(0.95, Math.Min((double)landTouchdownSpeed, 1.25)) : -1.0);
                    }

                    if (vertEmergency && uprightDot > 0.35f && effectiveMaxAccel > 0.01)
                    {
                        if (reqVertAccel >= 0.94 * effectiveMaxAccel)
                        {
                            appliedThrottle = 1.0f;
                            landSmoothedThrottle = 1.0f;
                        }
                        else
                        {
                            double cosTiltActual = Math.Max(0.35, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                            float emergMinThr = Mathf.Clamp01((float)(reqVertAccel / Math.Max(effectiveMaxAccel * cosTiltActual, 0.1)));
                            if (appliedThrottle < emergMinThr)
                            {
                                appliedThrottle = emergMinThr;
                                landSmoothedThrottle = emergMinThr;
                            }
                        }
                    }

                    if (thermalGuardActive)
                    {
                        float speedTaper = SmoothStep01(230.0f, 340.0f, (float)totalSpeed);
                        float ratioUrgency = Mathf.InverseLerp(0.45f, 0.82f, maxPartHeatRatio);
                        float rateUrgency = Mathf.InverseLerp(4.0f, 18.0f, landFilteredPartTempRate);
                        float targetThermalFloor = Mathf.Lerp(0.32f, 1.0f, Math.Max(ratioUrgency, rateUrgency)) * Math.Max(0.45f, speedTaper);
                        if (criticalHeatPersist)
                        {
                            float critFloor = Mathf.Lerp(0.75f, 1.0f, Mathf.InverseLerp(0.65f, 0.88f, maxPartHeatRatio));
                            targetThermalFloor = Math.Max(targetThermalFloor, critFloor);
                        }
                        if (appliedThrottle < targetThermalFloor)
                        {
                            float smoothFloor = Mathf.MoveTowards(landSmoothedThrottle, targetThermalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.15f * fdt);
                            appliedThrottle = Math.Max(appliedThrottle, smoothFloor);
                            landSmoothedThrottle = Math.Max(landSmoothedThrottle, appliedThrottle);
                        }
                    }

                    double liveTwrDemand = effectiveMaxAccel / Math.Max(0.1, g);
                    double twrScaleDemand = Math.Max(0.45, Math.Min(1.50, Math.Sqrt(AutoLandTuning.ReferenceTwr / Math.Max(0.5, liveTwrDemand))));
                    double hEffDemand = Math.Max(0.0, trueAGL - adaptiveFlareAlt);
                    double vTdDemand = (double)landTouchdownSpeed;
                    double vTargetDemand = -Math.Sqrt(vTdDemand * vTdDemand + 2.0 * burnCurveDecel * hEffDemand);
                    double reqAccelDemand = g + burnCurveDecel + AutoLandTuning.ThrottleKp * twrScaleDemand * (vTargetDemand - vV);
                    float rawDemand = effectiveMaxAccel > 0.01
                        ? Mathf.Clamp01((float)(reqAccelDemand / Math.Max(0.1, cosTiltNow * effectiveMaxAccel)))
                        : 0f;

                    double stopDistNow = Math.Max(dVert, dDiagVert) * 1.10 + vDown * 1.2 + adaptiveIgnBufferAlt + adaptiveFlareAlt;
                    double burnRatio = stopDistNow / Math.Max(1.0, trueAGL);
                    double finalBurnLockAlt = Math.Max(5000.0, stopDistNow * 1.18);

                    if (!landFinalBurnCommitted &&
                        (trueAGL <= 5000.0 ||
                         burnRatio >= 0.85 ||
                         vertEmergency ||
                         !hasAtmo ||
                         trueAGL <= boosterTerminalAlt + 200.0))
                    {
                        landFinalBurnCommitted = true;
                        landBurnCoastPaused = false;
                        landBurnEngineLatched = true;
                        landBurnOnDwellTimer = 0f;
                        landBurnOffDwellTimer = 0f;
                    }

                    if (burnAttitudeHardCutoff)
                    {
                        appliedThrottle = 0f;
                        landSmoothedThrottle = 0f;
                        landBurnOnDwellTimer = 0f;
                    }
                    else if (landFinalBurnCommitted)
                    {
                        landBurnCoastPaused = false;
                        landBurnEngineLatched = true;
                        landBurnOnDwellTimer += fdt;
                        landBurnOffDwellTimer = 0f;
                        if (appliedThrottle < AutoLandBurnIdleFloor)
                        {
                            appliedThrottle = AutoLandBurnIdleFloor;
                            landSmoothedThrottle = Mathf.Max(landSmoothedThrottle, AutoLandBurnIdleFloor);
                        }
                    }
                    else
                    {
                        if (!landBurnCoastPaused && landBurnEngineLatched)
                        {
                            landBurnOnDwellTimer += fdt;
                            landBurnOffDwellTimer = 0f;
                            bool speedSafeToCoast = totalSpeed < 270.0 || (!aeroHeatStart && vDown < 340.0);
                            bool canEnterCoastPause = trueAGL > finalBurnLockAlt &&
                                                      burnRatio < 0.55 &&
                                                      !thermalGuardActive &&
                                                      maxPartHeatRatio < 0.50f &&
                                                      speedSafeToCoast &&
                                                      rawDemand <= 0.04f &&
                                                      landBurnOnDwellTimer >= 2.2f;
                            if (canEnterCoastPause)
                            {
                                landBurnCoastPaused = true;
                                landBurnEngineLatched = false;
                                landBurnOffDwellTimer = 0f;
                                landBurnOnDwellTimer = 0f;
                                appliedThrottle = 0f;
                                landSmoothedThrottle = 0f;
                            }
                            else if (vV < -1.5 && appliedThrottle < AutoLandBurnIdleFloor)
                            {
                                appliedThrottle = AutoLandBurnIdleFloor;
                                landSmoothedThrottle = Mathf.Max(landSmoothedThrottle, AutoLandBurnIdleFloor);
                            }
                        }
                        else
                        {
                            landBurnOffDwellTimer += fdt;
                            landBurnOnDwellTimer = 0f;
                            bool exitCoastPause = criticalHeatStart ||
                                                  (landBurnOffDwellTimer >= 4.0f && (thermalGuardActive || rawDemand >= 0.45f));
                            if (exitCoastPause)
                            {
                                landBurnCoastPaused = false;
                                landBurnEngineLatched = true;
                                landBurnOnDwellTimer = 0f;
                                landBurnOffDwellTimer = 0f;
                                landSmoothedThrottle = Mathf.Max(landSmoothedThrottle, AutoLandBurnIdleFloor);
                                appliedThrottle = Mathf.Max(appliedThrottle, AutoLandBurnIdleFloor);
                            }
                            else
                            {
                                appliedThrottle = 0f;
                                landSmoothedThrottle = 0f;
                            }
                        }
                    }

                    ApplyAutoLandThrottle(
                        rocket,
                        appliedThrottle,
                        bypassDwell: vertEmergency || burnAttitudeHardCutoff,
                        reason: "landingBurn",
                        tiltDeg: currentPitch);

                    if (!landLoggedMid5km && trueAGL <= 5000.0)
                    {
                        landLoggedMid5km = true;
                        Debug.Log($"[SFSFlightProgram][Booster] BurnMid: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | Thr={appliedThrottle:0.00} | Emerg={vertEmergency} | Heat={maxPartTemp:0}C({maxPartHeatRatio * 100f:0}%)");
                    }
                    if (!landLoggedMid1km && trueAGL <= 1000.0)
                    {
                        landLoggedMid1km = true;
                        Debug.Log($"[SFSFlightProgram][Booster] BurnMid: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | Thr={appliedThrottle:0.00} | Emerg={vertEmergency} | Heat={maxPartTemp:0}C({maxPartHeatRatio * 100f:0}%)");
                    }

                    bool enteringTerminal = trueAGL <= boosterTerminalAlt;
                    if (enteringTerminal)
                    {
                        Debug.Log($"[SFSFlightProgram][Booster] TerminalStart: AGL={trueAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | TWR={twr:0.00}");
                        landBurnAttCutoffLatched = false;
                        landFinalBurnCommitted = true;
                        landBurnCoastPaused = false;
                        landPhase = LandingPhase.TerminalAlignment;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Landing Burn | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Pad:{xErrToPad:0}m | H:{vX:0.#} | P:{currentPitch:0}/{cmdPitch:0}°";
                    break;
                }

                case LandingPhase.TerminalAlignment:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    landFinalBurnCommitted = true;
                    landBurnCoastPaused = false;
                    landBurnEngineLatched = true;
                    if (!landLegsDeployed)
                        DeployLandingLegs(rocket);

                    double effTdSpeed = isObjectPad
                        ? Math.Max(0.95, Math.Min((double)landTouchdownSpeed, 1.25))
                        : (double)landTouchdownSpeed;
                    double vxTermNow = isObjectPad ? vXRel : vX;
                    double vyTermNow = isObjectPad ? vYRel : vV;
                    double vDownTermNow = isObjectPad ? vDownRel : vDown;

                    bool extremeLatRescueTerm = trueAGL > 16.0 && Math.Abs(vxTermNow) > 10.0 && !(trueAGL < 25.0 && vDownTermNow > 15.0);
                    bool highLatBrakeTerm = !extremeLatRescueTerm && trueAGL > 22.0 && Math.Abs(vxTermNow) > 5.0;
                    bool closePadPullTerm = !extremeLatRescueTerm && !highLatBrakeTerm && trueAGL > 20.0 && Math.Abs(vxTermNow) <= 5.0 && Math.Abs(xErrToPad) <= 80.0;

                    float termPhiMax;
                    if (isObjectPad)
                    {
                        if (trueAGL > 35.0)
                            termPhiMax = Mathf.Lerp(6.5f, 11.0f, Mathf.Clamp01((float)((trueAGL - 35.0) / Math.Max(1.0, boosterTerminalAlt - 35.0))));
                        else if (trueAGL > 12.0)
                            termPhiMax = Mathf.Lerp(2.8f, 6.5f, Mathf.Clamp01((float)((trueAGL - 12.0) / 23.0)));
                        else if (trueAGL > 4.5)
                            termPhiMax = Mathf.Lerp(0.0f, 2.8f, Mathf.Clamp01((float)((trueAGL - 4.5) / 7.5)));
                        else
                            termPhiMax = 0.0f;

                        if (extremeLatRescueTerm && trueAGL > 20.0)
                            termPhiMax = Math.Max(termPhiMax, Mathf.Lerp(4.0f, 18.0f, Mathf.Clamp01((float)((trueAGL - 20.0) / Math.Max(1.0, boosterTerminalAlt - 20.0)))));
                    }
                    else if (extremeLatRescueTerm)
                    {
                        termPhiMax = Mathf.Lerp(0.0f, 20.0f, Mathf.Clamp01((float)((trueAGL - 10.0) / Math.Max(1.0, boosterTerminalAlt - 10.0))));
                    }
                    else if (highLatBrakeTerm)
                    {
                        termPhiMax = Mathf.Lerp(0.0f, 14.0f, Mathf.Clamp01((float)((trueAGL - 12.0) / Math.Max(1.0, boosterTerminalAlt - 12.0))));
                    }
                    else if (closePadPullTerm)
                    {
                        termPhiMax = Mathf.Lerp(0.0f, 8.0f, Mathf.Clamp01((float)((trueAGL - 12.0) / Math.Max(1.0, boosterTerminalAlt - 12.0))));
                    }
                    else
                    {
                        termPhiMax = trueAGL > 25.0
                            ? Mathf.Lerp(1.5f, 4.0f, Mathf.Clamp01((float)((trueAGL - 25.0) / Math.Max(1.0, boosterTerminalAlt - 25.0))))
                            : (trueAGL > 10.0
                                ? Mathf.Lerp(0.0f, 1.5f, Mathf.Clamp01((float)((trueAGL - 10.0) / 15.0)))
                                : 0f);
                    }

                    double aDragVertTerm = (hasAtmo && liveAtmoDensity > 1e-6 && totalSpeed > 1.0)
                        ? ((effectiveDragFactor / Math.Max(0.1, liveMass)) * liveAtmoDensity * totalSpeed * vDownTermNow)
                        : 0.0;
                    double safeAglTerm = Math.Max(trueAGL - 12.0, 1.0);
                    double reqVertAccelTerm = Math.Max(0.0, (vDownTermNow * vDownTermNow - effTdSpeed * effTdSpeed) / (2.0 * safeAglTerm) + g - 0.25 * aDragVertTerm);
                    bool vertEmergencyTerm = effectiveMaxAccel > 0.01 && vDownTermNow > effTdSpeed + 2.0 && reqVertAccelTerm >= 0.72 * effectiveMaxAccel;
                    if (vertEmergencyTerm)
                    {
                        double urgFracTerm = Math.Max(0.0, Math.Min(1.0, (reqVertAccelTerm / Math.Max(0.1, effectiveMaxAccel) - 0.72) / 0.28));
                        termPhiMax = Math.Min(termPhiMax, Mathf.Lerp(termPhiMax, 0f, (float)urgFracTerm));
                    }
                    if (trueAGL < 25.0 && vDownTermNow > 15.0)
                        termPhiMax = 0f;

                    double tGoTerm = Math.Max(1.5, (2.0 * trueAGL) / Math.Max(Math.Abs(vyTermNow), 3.0));
                    double axTermCmd;
                    if (isObjectPad)
                    {
                        double absErr = Math.Abs(xErrToPad);
                        double vCapTerm = Math.Min(8.0, Math.Max(0.8, (trueAGL - 4.5) * 0.14));
                        double vSqrt = Math.Sqrt(2.0 * 0.95 * absErr);
                        double vLin = 0.42 * absErr;
                        double vXRelTarget = absErr < 0.25
                            ? 0.0
                            : Math.Sign(xErrToPad) * Math.Min(vCapTerm, Math.Min(vSqrt, vLin));
                        axTermCmd = 1.15 * (vXRelTarget - vXRel) - 0.18 * landFilteredVhDot;
                    }
                    else if (extremeLatRescueTerm)
                    {
                        axTermCmd = -1.35 * vX - 0.16 * landFilteredVhDot;
                    }
                    else if (highLatBrakeTerm)
                    {
                        axTermCmd = -1.05 * vX - 0.16 * landFilteredVhDot;
                    }
                    else
                    {
                        double vxMaxTerm = closePadPullTerm
                            ? Math.Min(6.5, Math.Max(0.0, trueAGL - 12.0) * 0.12)
                            : Math.Min(4.0, trueAGL * 0.06);
                        double vxTargetTerm = Math.Max(-vxMaxTerm, Math.Min(vxMaxTerm, xErrToPad / Math.Max(0.55 * tGoTerm, 3.0)));
                        const double KvTerm = 0.72;
                        axTermCmd = KvTerm * (vxTargetTerm - vX) - 0.12 * landFilteredVhDot;
                    }

                    double safeMaxTermCurve = Math.Max(2.0, effectiveMaxAccel * 0.76 - g);
                    double termCurveDecel = Math.Min(aDesiredCurve, safeMaxTermCurve);

                    float cmdPitch = 0f;
                    bool inDeadband = isObjectPad
                        ? (Math.Abs(vXRel) < 0.10 && Math.Abs(xErrToPad) < 0.25)
                        : (Math.Abs(vX) < 0.15 && Math.Abs(xErrToPad) < 1.0);
                    if (termPhiMax > 0.15f && !inDeadband)
                    {
                        double aThrustVert = Math.Max(
                            g,
                            Math.Max(effectiveMaxAccel * Math.Max(0.20f, landSmoothedThrottle), g + termCurveDecel * 0.5));
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(axTermCmd, aThrustVert) * (180.0 / Math.PI)), -termPhiMax, termPhiMax);
                    }

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float termUprightDot = Vector2.Dot(thrustAxis, localUp);
                    targetFixedPitch = termUprightDot < 0.25f
                        ? cmdPitch
                        : Mathf.MoveTowardsAngle(targetFixedPitch, cmdPitch, AutoLandTuning.PitchSlewDegPerSec * 1.5f * fdt);
                    float termAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    if (effectiveMaxAccel <= 0.01 || termUprightDot < 0.25f || (!vertEmergencyTerm && termAttErr > 38.0f))
                        landBurnAttCutoffLatched = true;
                    else if (termUprightDot >= 0.40f && (vertEmergencyTerm || termAttErr <= 22.0f))
                        landBurnAttCutoffLatched = false;

                    bool termAttitudeUnsafe = landBurnAttCutoffLatched || effectiveMaxAccel <= 0.01;
                    ManageAutoLandEntryRcs(rocket, termAttErr, true, termAttitudeUnsafe || vertEmergencyTerm || Mathf.Abs(currentPitch) > 15f);

                    float appliedThrottle;
                    if (termAttitudeUnsafe)
                    {
                        appliedThrottle = 0f;
                        landSmoothedThrottle = 0f;
                    }
                    else
                    {
                        appliedThrottle = ComputeClosedLoopBurnThrottle(
                            trueAGL,
                            vyTermNow,
                            vDownTermNow,
                            currentPitch, cmdPitch,
                            g, effectiveMaxAccel, termCurveDecel, adaptiveFlareAlt,
                            0.005f, fdt,
                            isObjectPad ? effTdSpeed : -1.0);
                    }

                    if (vertEmergencyTerm && termUprightDot > 0.35f && effectiveMaxAccel > 0.01)
                    {
                        if (reqVertAccelTerm >= 0.94 * effectiveMaxAccel)
                        {
                            appliedThrottle = 1.0f;
                            landSmoothedThrottle = 1.0f;
                        }
                        else
                        {
                            double cosTiltTerm = Math.Max(0.35, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                            float emergTermMinThr = Mathf.Clamp01((float)(reqVertAccelTerm / Math.Max(effectiveMaxAccel * cosTiltTerm, 0.1)));
                            if (appliedThrottle < emergTermMinThr)
                            {
                                appliedThrottle = emergTermMinThr;
                                landSmoothedThrottle = emergTermMinThr;
                            }
                        }
                    }

                    if (!termAttitudeUnsafe && trueAGL > 1.0 && vyTermNow < -0.5 && appliedThrottle < AutoLandBurnIdleFloor)
                    {
                        appliedThrottle = AutoLandBurnIdleFloor;
                        landSmoothedThrottle = Mathf.Max(landSmoothedThrottle, AutoLandBurnIdleFloor);
                    }

                    ApplyAutoLandThrottle(
                        rocket,
                        appliedThrottle,
                        bypassDwell: vertEmergencyTerm || termAttitudeUnsafe,
                        reason: "terminalAlign",
                        tiltDeg: currentPitch);

                    if (CanUpdateDetailText())
                    {
                        string legTxt = landHasLegs ? "ON" : "N/A";
                        CurrentDetailText = $"Terminal Align | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Pad:{xErrToPad:0.#}m | V:{vyTermNow:0.#} H:{vxTermNow:0.#} | P:{currentPitch:0}/{cmdPitch:0}° | Legs:{legTxt}";
                    }
                    break;
                }

                case LandingPhase.TouchdownSettle:
                default:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    ApplyAutoLandThrottle(rocket, 0f, bypassDwell: true, reason: "touchdownSettle", tiltDeg: currentPitch);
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
                                    $"Auto-Land GAGAL: Booster terguling di pad ({Mathf.Abs(currentPitch):0.#}°)!",
                                    $"Auto-Land FAILED: Booster tipped over on pad ({Mathf.Abs(currentPitch):0.#}°)!"));
                        }
                        else if (padCalm || (landSettleTimer >= 5.5f && validPadTd))
                        {
                            CompleteTouchdown(rocket);
                        }
                        else if (landSettleTimer >= 6.5f && !validPadTd)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Pad Settle Unstable | Tilt:{Mathf.Abs(currentPitch):0.#}° Spd:{Math.Sqrt(vXRel * vXRel + vYRel * vYRel):0.#}m/s",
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
                                              totalSpeed <= maxSuccessSpeed;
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
                                    $"Auto-Land GAGAL: Booster terguling saat mendarat ({Mathf.Abs(currentPitch):0.#}°)!",
                                    $"Auto-Land FAILED: Booster tipped over at touchdown ({Mathf.Abs(currentPitch):0.#}°)!"));
                        }
                        else if (uprightCalm || (landSettleTimer >= AutoLandTuning.TouchdownSettleMaxSeconds && validTouchdown))
                        {
                            CompleteTouchdown(rocket);
                        }
                        else if (landSettleTimer >= 3.5f && !validTouchdown)
                        {
                            landAbortedByFailure = true;
                            AbortAutoLandCutoff(
                                rocket,
                                $"Touchdown Unstable | Tilt:{Mathf.Abs(currentPitch):0.#}° Spd:{totalSpeed:0.#}m/s",
                                Localization.T(
                                    $"Auto-Land GAGAL: Touchdown tidak stabil ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!",
                                    $"Auto-Land FAILED: Unstable touchdown ({Mathf.Abs(currentPitch):0.#}°, {totalSpeed:0.#} m/s)!"));
                        }
                        else if (CanUpdateDetailText())
                        {
                            CurrentDetailText = $"Touchdown Settle | Tilt:{Mathf.Abs(currentPitch):0.#}°";
                        }
                    }
                    break;
                }
            }
        }
    }
}
