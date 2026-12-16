using System;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        static bool IsOnRailsTimewarp()
        {
            var wt = SFS.World.WorldTime.main;
            return wt != null && !wt.realtimePhysics.Value;
        }

        static double GetSafeOrbitalTimewarpAlt(SFS.WorldBase.Planet planet, bool hasAtmo, double atmoHeight)
        {
            double twHeight = 0.0;
            try
            {
                if (planet != null && planet.data != null && planet.data.basics != null)
                {
                    double rawTw = planet.data.basics.timewarpHeight;
                    if (IsFinite(rawTw) && rawTw > 0.0)
                        twHeight = rawTw;
                }
            }
            catch { }
            double safeAtmo = (hasAtmo && IsFinite(atmoHeight) && atmoHeight > 0.0) ? atmoHeight : 0.0;
            double baseLimit = Math.Max(twHeight, safeAtmo);
            return baseLimit + Math.Max(1500.0, baseLimit * 0.08);
        }

        static double ComputeBallisticTimeToAltitude(
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            double planetRadius,
            double targetAlt)
        {
            double px = pos.x;
            double py = pos.y;
            double vx = vel.x;
            double vy = vel.y;
            double startR = Math.Sqrt(px * px + py * py);
            if (startR < 1.0)
                return 0.0;

            double startAlt = startR - planetRadius;
            double startRv = (px * vx + py * vy) / startR;
            if (startAlt <= targetAlt && startRv <= 0.0)
                return 0.0;

            double mu = 9.8 * planetRadius * planetRadius;
            if (planet != null)
            {
                double gStart = planet.GetGravity(startR);
                if (!double.IsNaN(gStart) && !double.IsInfinity(gStart) && gStart > 0.001)
                    mu = gStart * startR * startR;
                else if (planet.mass > 1.0)
                    mu = planet.mass;
            }

            bool seenAboveTarget = startAlt > targetAlt;
            double t = 0.0;

            for (int step = 0; step < 1600 && t < 6000.0; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                double alt = r - planetRadius;
                if (alt <= 0.0)
                    return t;
                if (alt > targetAlt)
                    seenAboveTarget = true;

                double rv = r > 1.0 ? (px * vx + py * vy) / r : 0.0;
                if (seenAboveTarget && alt <= targetAlt && rv <= 0.0)
                    return t;

                double distToTarget = Math.Abs(alt - targetAlt);
                double dt = distToTarget <= 3000.0 ? 0.5 : (distToTarget <= 15000.0 ? 1.5 : 3.0);

                double invR3 = 1.0 / (r2 * r);
                double ax1 = -mu * px * invR3;
                double ay1 = -mu * py * invR3;

                double mpx = px + 0.5 * dt * vx;
                double mpy = py + 0.5 * dt * vy;
                double mvx = vx + 0.5 * dt * ax1;
                double mvy = vy + 0.5 * dt * ay1;
                double mr2 = mpx * mpx + mpy * mpy;
                double mr = Math.Sqrt(mr2);
                double invMr3 = mr > 1.0 ? (1.0 / (mr2 * mr)) : invR3;
                double ax2 = -mu * mpx * invMr3;
                double ay2 = -mu * mpy * invMr3;

                double npx = px + mvx * dt;
                double npy = py + mvy * dt;
                double nvx = vx + ax2 * dt;
                double nvy = vy + ay2 * dt;
                double nr = Math.Sqrt(npx * npx + npy * npy);
                double nextAlt = nr - planetRadius;
                double nextRv = nr > 1.0 ? (npx * nvx + npy * nvy) / nr : 0.0;

                if (nextAlt > targetAlt)
                    seenAboveTarget = true;

                if (seenAboveTarget && nextAlt <= targetAlt && nextRv <= 0.0 && alt > targetAlt)
                {
                    double frac = Math.Max(0.0, Math.Min(1.0, (alt - targetAlt) / Math.Max(1e-6, alt - nextAlt)));
                    return t + dt * frac;
                }

                if (nextAlt <= 0.0)
                {
                    double frac = Math.Max(0.0, Math.Min(1.0, alt / Math.Max(1e-6, alt - nextAlt)));
                    return t + dt * frac;
                }

                px = npx;
                py = npy;
                vx = nvx;
                vy = nvy;
                t += dt;
            }

            return t;
        }

        void ManageAutoLandEntryRcs(Rocket rocket, float attitudeErrDeg, bool inPreEntryOrEntryPhase, bool forceStabilize)
        {
            if (rocket == null || rocket.arrowkeys == null || rocket.rb2d == null)
                return;

            bool usable = HasUsableRcs(rocket);
            if ((inPreEntryOrEntryPhase || forceStabilize) && usable)
            {
                if (!rocket.arrowkeys.rcs.Value && (forceStabilize || Mathf.Abs(attitudeErrDeg) > 8.0f))
                {
                    rocket.arrowkeys.rcs.Value = true;
                    landAutoEnabledRcs = true;
                }
            }
            else if (landAutoEnabledRcs &&
                     rocket.arrowkeys.rcs.Value &&
                     !inPreEntryOrEntryPhase &&
                     !forceStabilize &&
                     Mathf.Abs(attitudeErrDeg) < 3.0f &&
                     Mathf.Abs(rocket.rb2d.angularVelocity) < 1.5f)
            {
                rocket.arrowkeys.rcs.Value = false;
                landAutoEnabledRcs = false;
            }
        }

        float ComputeClosedLoopBurnThrottle(
            double trueAGL,
            double vV,
            double vDown,
            float currentPitch,
            float cmdPitch,
            double g,
            double effectiveMaxAccel,
            double aDesiredCurve,
            double adaptiveFlareAlt,
            float minActiveThrottle,
            float fdt,
            double touchdownSpeedOverride = -1.0)
        {
            if (effectiveMaxAccel <= 0.01)
            {
                landSmoothedThrottle = 0f;
                return 0f;
            }

            double vTd = touchdownSpeedOverride > 0.05 ? touchdownSpeedOverride : (double)landTouchdownSpeed;
            double hEff = Math.Max(0.0, trueAGL - adaptiveFlareAlt);
            double vTarget = -Math.Sqrt(vTd * vTd + 2.0 * aDesiredCurve * hEff);
            double vErr = vTarget - vV;

            if (!landVertDerivSeeded)
            {
                landPrevVertVelErr = vErr;
                landFilteredVertErrDot = 0.0;
                landVertDerivSeeded = true;
            }
            else
            {
                double rawDot = (vErr - landPrevVertVelErr) / fdt;
                landFilteredVertErrDot = landFilteredVertErrDot * 0.80 + rawDot * 0.20;
                landPrevVertVelErr = vErr;
            }

            float rawThrottle;
            double liveTwr = effectiveMaxAccel / Math.Max(0.1, g);
            double hoverCutoffVv = landPhase == LandingPhase.TerminalAlignment ? 0.55 : 0.35;
            if (vV > hoverCutoffVv && trueAGL > 0.8)
            {
                rawThrottle = 0f;
            }
            else
            {
                double altBlend = Math.Max(0.0, Math.Min(1.0, hEff / 2.5));
                double spdBlend = Math.Max(0.0, Math.Min(1.0, (vDown - vTd) / 2.5));
                double aFf = g + aDesiredCurve * altBlend * spdBlend;
                double twrGainScale = Math.Max(0.45, Math.Min(1.50, Math.Sqrt(AutoLandTuning.ReferenceTwr / Math.Max(0.5, liveTwr))));
                double cosTilt = Math.Max(0.35, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                double ffThrottle = (aFf / cosTilt) / effectiveMaxAccel;
                double deltaAccel = (AutoLandTuning.ThrottleKp * twrGainScale) * vErr +
                                    (AutoLandTuning.ThrottleKd * twrGainScale) * landFilteredVertErrDot;
                double deltaThrottle = (deltaAccel / cosTilt) / effectiveMaxAccel;
                rawThrottle = Mathf.Clamp01((float)(ffThrottle + deltaThrottle));

                if (Mathf.Abs(currentPitch) > 65f)
                {
                    rawThrottle = 0f;
                }
                else
                {
                    float attErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float scaledMinThrottle = Mathf.Clamp(
                        (float)(minActiveThrottle * Math.Min(1.2, AutoLandTuning.ReferenceTwr / Math.Max(1.0, liveTwr))),
                        0.002f, 0.04f);
                    if (attErr > 65f)
                    {
                        rawThrottle = 0f;
                    }
                    else if (attErr > 35f)
                    {
                        rawThrottle *= Mathf.Lerp(1f, 0.15f, (attErr - 35f) / 30f);
                    }
                    else if (landPhase == LandingPhase.TerminalAlignment &&
                             (aFf + deltaAccel) > 0.05 && rawThrottle < scaledMinThrottle &&
                             !(trueAGL <= 1.0 && Math.Abs(vV) < 0.8 && vErr <= 0.0))
                    {
                        rawThrottle = scaledMinThrottle;
                    }
                }
            }

            double slewScale = vErr > 4.0 ? 1.25 : Math.Max(0.35, Math.Min(1.35, 2.5 / Math.Max(1.0, liveTwr)));
            float adaptiveSlew = (float)(AutoLandTuning.ThrottleSlewPerSec * slewScale);
            landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, rawThrottle, adaptiveSlew * fdt);
            return landSmoothedThrottle;
        }

        static double EstimateFlipTimeSeconds(double angleDeg, double angAccelDegPerSec2, double maxRateDegPerSec)
        {
            double absAng = Math.Max(0.0, Math.Abs(angleDeg));
            double alpha = Math.Max(1.5, angAccelDegPerSec2);
            double wMax = Math.Max(3.0, maxRateDegPerSec);
            double critAngle = (wMax * wMax) / alpha;
            double minTime = absAng <= critAngle
                ? 2.0 * Math.Sqrt(absAng / alpha)
                : (absAng / wMax + wMax / alpha);
            return minTime * 1.35 + 1.0;
        }

        void ComputeLiveRotationalCapabilities(
            Rocket rocket,
            bool rcsAssistActive,
            out double wheelAngAccelDeg,
            out double effectiveMaxAngAccelDeg)
        {
            double rbMass = (rocket != null && rocket.rb2d != null) ? Math.Max(0.05, rocket.rb2d.mass) : 20.0;
            double inertia = (rocket != null && rocket.rb2d != null) ? Math.Max(0.5, rocket.rb2d.inertia) : 50.0;

            double effWheelTorque = rbMass > 200.0
                ? cachedBaseTorque / Math.Pow(rbMass / 200.0, 0.35)
                : cachedBaseTorque;
            double equivWheelNm = effWheelTorque * (inertia / rbMass);
            double totalTorqueNm = equivWheelNm + (rcsAssistActive ? cachedRcsTorquePotential : 0.0);

            wheelAngAccelDeg = Math.Max(0.0, Math.Min(65.0, (equivWheelNm / inertia) * (180.0 / Math.PI)));
            double physAlphaDeg = Math.Max(1.2, Math.Min(65.0, (totalTorqueNm / inertia) * (180.0 / Math.PI)));
            double rawAlpha = landAngVelSeeded
                ? Math.Min(physAlphaDeg, Math.Max(physAlphaDeg * 0.55, (double)landObservedAngAccelDeg))
                : physAlphaDeg;
            effectiveMaxAngAccelDeg = Math.Max(1.2, Math.Min(55.0, rawAlpha * 0.65 + physAlphaDeg * 0.35 * 0.65));
        }

        void ComputeEffectiveRotationalAgility(Rocket rocket, out double effAngAccelDeg, out double effMaxRateDeg)
        {
            bool rcsUsable = rocket != null && rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value && HasUsableRcs(rocket);
            ComputeLiveRotationalCapabilities(rocket, rcsUsable, out _, out effAngAccelDeg);
            effMaxRateDeg = Math.Max(3.5, Math.Min(22.0, (double)landObservedTurnRateDeg));
        }

        void ComputeAdaptivePhaseAltitudes(
            double twr,
            double g,
            double vDown,
            double effAngAccelDeg,
            double effMaxRateDeg,
            out double flareAlt,
            out double strictVertAlt,
            out double terminalAlt,
            out double zemMinAlt,
            out double zemHighAlt,
            out double ignBufferAlt,
            out float tipOverTiltDeg,
            out double tipOverAlt,
            out float touchdownTiltMax)
        {
            double heightScale = Math.Max(0.75, Math.Min(2.40, cachedRocketHeight / AutoLandTuning.ReferenceRocketHeight));
            double lowTwrFactor = Math.Max(1.0, Math.Min(2.20, AutoLandTuning.ReferenceTwr / Math.Max(1.05, twr)));
            double gravScale = Math.Max(0.70, Math.Min(1.50, Math.Sqrt(9.8 / Math.Max(0.5, g))));
            double aspectScale = Math.Max(0.75, Math.Min(1.75, cachedAspectRatio / AutoLandTuning.ReferenceAspectRatio));

            flareAlt = Math.Max(2.5, Math.Min(14.0,
                AutoLandTuning.FlareAltitudeMeters * Math.Max(heightScale * 0.6 + 0.4, lowTwrFactor * 0.5 + 0.5)));

            double geoStrictAlt = AutoLandTuning.StrictVerticalAltitude *
                                  (0.55 + 0.45 * heightScale) *
                                  (0.65 + 0.35 * aspectScale) *
                                  (0.75 + 0.25 * lowTwrFactor);
            double straightenSec = Math.Min(5.0, EstimateFlipTimeSeconds(12.0, effAngAccelDeg, effMaxRateDeg));
            double agilityStrictAlt = straightenSec * Math.Max(5.0, Math.Min(22.0, vDown * 0.40 + landTouchdownSpeed));
            double strictVertFloor = Math.Max(22.0, cachedRocketHeight * 1.1);
            strictVertAlt = Math.Max(strictVertFloor, Math.Min(75.0, Math.Max(geoStrictAlt, agilityStrictAlt)));

            double rawTerminalAlt = AutoLandTuning.TerminalPhaseAltitude *
                                    (0.60 + 0.40 * heightScale) *
                                    (0.70 + 0.30 * lowTwrFactor) *
                                    (0.85 + 0.15 * gravScale);
            double terminalFloor = Math.Max(65.0, strictVertAlt + 40.0);
            terminalAlt = Math.Max(terminalFloor, Math.Min(130.0, rawTerminalAlt));

            zemMinAlt = terminalAlt;
            double zemHighFloor = Math.Max(140.0, terminalAlt + 60.0);
            zemHighAlt = Math.Max(zemHighFloor, Math.Max(AutoLandTuning.ZemHighAltThreshold, terminalAlt + 80.0));
            ignBufferAlt = Math.Max(12.0, Math.Min(65.0,
                AutoLandTuning.IgnitionAltitudeBufferMeters *
                (0.60 + 0.40 * heightScale) *
                (0.65 + 0.35 * lowTwrFactor) *
                (0.85 + 0.15 * gravScale)));

            tipOverTiltDeg = Mathf.Clamp(
                (float)(AutoLandTuning.TipOverCutoffTiltDeg - (cachedAspectRatio - 3.0) * 3.5),
                AutoLandTuning.MinTipOverCutoffTiltDeg,
                AutoLandTuning.MaxTipOverCutoffTiltDeg);
            tipOverAlt = Math.Min(4.0, Math.Max(AutoLandTuning.TipOverCutoffAltitude, 3.5));
            touchdownTiltMax = Mathf.Clamp((float)(42.0 - cachedAspectRatio * 2.5), 20.0f, 45.0f);
        }

        void ComputePhysicsLandingFuelReserve(
            SFS.WorldBase.Planet planet,
            bool hasAtmo,
            double atmoHeight,
            double targetSurfHeight,
            double trueAGL,
            double totalSpeed,
            double g,
            double minHeatVel,
            double effectiveDragFactor,
            double liveMass,
            double availableFuelMass,
            double thrustForPlan,
            double mdotForPlan,
            double effectiveExhaustVel,
            double nominalThrottle,
            float currentFuelPct,
            out double requiredLandingFuelMass,
            out float reserveFuelPct,
            out bool hasValidMassIsp,
            out bool isInfiniteFuel)
        {
            isInfiniteFuel = false;
            try
            {
                if (SFS.World.SandboxSettings.main != null &&
                    SFS.World.SandboxSettings.main.settings != null &&
                    SFS.World.SandboxSettings.main.settings.infiniteFuel)
                {
                    isInfiniteFuel = true;
                }
            }
            catch { }

            if (isInfiniteFuel)
            {
                requiredLandingFuelMass = 0.0;
                reserveFuelPct = 0f;
                hasValidMassIsp = true;
                return;
            }

            double dryMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
            double ve = effectiveExhaustVel > 10.0
                ? effectiveExhaustVel
                : (mdotForPlan > 1e-6 && thrustForPlan > 1e-4 ? thrustForPlan / mdotForPlan : 0.0);
            hasValidMassIsp = ve > 50.0 && availableFuelMass > 0.005 && currentFuelPct > 0.1f;

            if (!hasValidMassIsp)
            {
                requiredLandingFuelMass = 0.0;
                reserveFuelPct = AutoLandTuning.BoostbackMinFuelReservePct;
                return;
            }

            double vFreefall = Math.Sqrt(Math.Max(0.0, totalSpeed * totalSpeed + 2.0 * g * Math.Max(0.0, trueAGL)));
            double rhoSurf = (hasAtmo && planet != null) ? planet.GetAtmosphericDensity(Math.Max(0.0, targetSurfHeight)) : 0.0;
            double dvBase;
            if (hasAtmo && rhoSurf > 1e-6 && effectiveDragFactor > 0.05)
            {
                double rawVTerm = Math.Sqrt((g * dryMass) / Math.Max(1e-6, effectiveDragFactor * rhoSurf));
                double atmoThickBlend = Math.Max(0.0, Math.Min(1.0, (rhoSurf - 0.0005) / 0.0035));
                double vTermMax = 440.0 - 200.0 * atmoThickBlend;
                double vTerm = Math.Max(85.0, Math.Min(vTermMax, rawVTerm * 1.08));
                double vLandingPreBurn = Math.Min(vFreefall, vTerm);
                double heatStartSpd = Math.Max(420.0, minHeatVel * 1.35);
                double dvEntryBudget = Math.Min(85.0, Math.Max(0.0, (vFreefall - heatStartSpd) * 0.12));
                dvBase = vLandingPreBurn + dvEntryBudget;
            }
            else
            {
                dvBase = Math.Max(80.0, vFreefall);
            }

            double twrDry = Math.Max(1.30, (thrustForPlan / dryMass) / Math.Max(0.1, g));
            double gravLossFactor = Math.Max(1.08, Math.Min(1.45, 1.0 + 0.45 / Math.Max(0.55, twrDry * nominalThrottle - 1.0)));
            double safetyFactor = hasAtmo ? 1.12 : 1.18;
            double dvRequired = Math.Max(50.0, Math.Min(1800.0, dvBase * gravLossFactor * safetyFactor));
            requiredLandingFuelMass = dryMass * (Math.Exp(dvRequired / ve) - 1.0);

            double totalFuelCapacity = availableFuelMass / (currentFuelPct * 0.01);
            float maxCapPct = hasAtmo ? 45.0f : 75.0f;
            reserveFuelPct = totalFuelCapacity > 0.01
                ? Mathf.Clamp((float)((requiredLandingFuelMass / totalFuelCapacity) * 100.0), 0.8f, maxCapPct)
                : AutoLandTuning.BoostbackMinFuelReservePct;
        }

        void CompleteTouchdown(Rocket rocket)
        {
            AutoLandMode endedMode = landEffectiveMode;
            double endedPadErr = landLastPadErrMeters;
            bool isRemote = IsRemoteBeyondTerrainCollider(rocket, 1800.0);
            SetRocketThrottle(rocket, 0f);
            if (rocket != null && rocket.throttle != null)
            {
                rocket.throttle.throttlePercent.Value = 0f;
                rocket.throttle.throttleOn.Value = false;
            }
            ResetAutoLandState();
            landCompleted = true;
            currentSteering = SteeringMode.Manual;
            currentTurnOutput = 0f;
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            CurrentDetailText = "Touchdown Cutoff | AGL: 0 m";
            Debug.Log($"[SFSFlightProgram][AutoLand] End ({endedMode}): result=SUCCESS | detail={CurrentDetailText} | Pad={endedPadErr:0.#}m | Remote={isRemote}");
            MsgDrawer.main.Log(Localization.T(
                $"Mendarat mulus di {landResolvedName}!",
                $"Smooth touchdown at {landResolvedName}!"));
        }

        void AbortAutoLandCutoff(Rocket rocket, string detailText, string logMsg)
        {
            bool failedAbort = landAbortedByFailure;
            AutoLandMode endedMode = landEffectiveMode;
            double endedPadErr = landLastPadErrMeters;
            bool isRemote = IsRemoteBeyondTerrainCollider(rocket, 1800.0);
            SetRocketThrottle(rocket, 0f);
            if (rocket != null && rocket.throttle != null)
            {
                rocket.throttle.throttlePercent.Value = 0f;
                rocket.throttle.throttleOn.Value = false;
            }
            ResetAutoLandState();
            landAbortedByFailure = failedAbort;
            landCompleted = true;
            currentSteering = SteeringMode.Manual;
            currentTurnOutput = 0f;
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            CurrentDetailText = detailText;
            Debug.Log($"[SFSFlightProgram][AutoLand] End ({endedMode}): result={(failedAbort ? "FAIL" : "CUTOFF")} | detail={CurrentDetailText} | Pad={endedPadErr:0.#}m | Remote={isRemote}");
            if (!string.IsNullOrEmpty(logMsg))
                MsgDrawer.main.Log(logMsg);
        }

        static void EvaluateReentryHeating(
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            out float temperature,
            out float minHeatVelocity)
        {
            temperature = 0f;
            float planetHeatMult = 1.0f;
            float diffMinHeatMult = 1.0f;

            try
            {
                if (planet != null && planet.data != null && planet.data.atmospherePhysics != null)
                    planetHeatMult = Math.Max(0.05f, planet.data.atmospherePhysics.minHeatingVelocityMultiplier);
                if (SFS.Base.worldBase != null && SFS.Base.worldBase.settings != null && SFS.Base.worldBase.settings.difficulty != null)
                    diffMinHeatMult = Math.Max(0.05f, SFS.Base.worldBase.settings.difficulty.MinHeatVelocityMultiplier);
            }
            catch { }

            minHeatVelocity = planetHeatMult * diffMinHeatMult * 250f;

            if (planet == null || !planet.HasAtmospherePhysics)
                return;

            try
            {
                if (SFS.World.GameManager.main != null && SFS.World.GameManager.main.aeroData != null)
                {
                    Location probeLoc = new Location(planet, pos, vel);
                    SFS.World.Drag.AeroModule.GetTemperatureAndShockwave(probeLoc, out _, out _, out temperature);
                }
            }
            catch { }
        }

        static double ComputeDensitySafeSpeedCap(double altSeaLevel, double atmoHeight, float minHeatVel)
        {
            double altFrac = Math.Max(0.0, Math.Min(1.0, altSeaLevel / Math.Max(1.0, atmoHeight)));
            double lowCap = Math.Min(250.0, minHeatVel);
            double highCap = Math.Max(320.0, minHeatVel * 1.28);
            double band = Math.Max(0.0, Math.Min(1.0, (altFrac - 0.30) / 0.60));
            return lowCap + (highCap - lowCap) * band;
        }

        static void EvaluateReentryLookahead(
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            double g,
            out float liveAeroTemp,
            out float lookaheadAeroTemp,
            out float minHeatVel,
            double effectiveDragFactor = 0.0,
            double liveMass = 10.0)
        {
            EvaluateReentryHeating(planet, pos, vel, out liveAeroTemp, out minHeatVel);
            lookaheadAeroTemp = liveAeroTemp;

            if (planet == null || !planet.HasAtmospherePhysics)
                return;

            double r = pos.magnitude;
            if (r <= 1.0)
                return;

            Double2 upD = new Double2(pos.x / r, pos.y / r);
            double vV = upD.x * vel.x + upD.y * vel.y;
            if (vV > -AutoLandTuning.EntryMinDescentSpeed)
                return;

            double invMass = liveMass > 0.05 ? 1.0 / liveMass : 0.1;
            double dragCoeff = Math.Max(0.0, effectiveDragFactor);
            Double2 fPos = pos;
            Double2 fVel = vel;
            const double subDt = 1.5;

            for (int i = 0; i < 2; i++)
            {
                double fR = fPos.magnitude;
                if (fR <= 1.0) break;
                Double2 fUp = new Double2(fPos.x / fR, fPos.y / fR);
                double fAlt = Math.Max(0.0, fR - planet.Radius);
                double fSpd = fVel.magnitude;
                double fDens = planet.GetAtmosphericDensity(fAlt);
                double dragScale = (fDens > 1e-9 && dragCoeff > 0.0)
                    ? dragCoeff * invMass * fDens * fSpd
                    : 0.0;
                double damp = dragScale > 0.0 ? Math.Exp(-dragScale * subDt) : 1.0;

                Double2 nextVel = new Double2(
                    fVel.x * damp - fUp.x * (g * subDt),
                    fVel.y * damp - fUp.y * (g * subDt));
                fPos = new Double2(
                    fPos.x + 0.5 * (fVel.x + nextVel.x) * subDt,
                    fPos.y + 0.5 * (fVel.y + nextVel.y) * subDt);
                fVel = nextVel;

                EvaluateReentryHeating(planet, fPos, fVel, out float fTemp, out _);
                if (fTemp > lookaheadAeroTemp)
                    lookaheadAeroTemp = fTemp;
            }
        }

        void ReadRocketThermalState(Rocket rocket, out float maxPartTemp, out float maxPartHeatRatio)
        {
            maxPartTemp = 0f;
            maxPartHeatRatio = 0f;
            if (rocket == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);

            if (cachedHeatModules != null)
            {
                for (int i = 0; i < cachedHeatModules.Length; i++)
                {
                    try
                    {
                        var hm = cachedHeatModules[i];
                        if (hm == null) continue;
                        float t = hm.Temperature;
                        if (float.IsNaN(t) || float.IsInfinity(t) || t <= 0.0f) continue;
                        float rawTol = hm.HeatTolerance;
                        float tol = IsFinite(rawTol) ? Math.Max(100.0f, rawTol) : 800.0f;
                        if (t > tol * 1.15f) continue;
                        if (t > maxPartTemp) maxPartTemp = t;
                        float ratio = Math.Min(1.05f, t / tol);
                        if (IsFinite(ratio) && ratio > maxPartHeatRatio) maxPartHeatRatio = ratio;
                    }
                    catch { continue; }
                }
            }

            try
            {
                var parts = rocket.partHolder.parts;
                if (parts != null)
                {
                    for (int i = 0; i < parts.Count; i++)
                    {
                        try
                        {
                            var p = parts[i];
                            if (p == null) continue;
                            float t = p.Temperature;
                            if (float.IsNaN(t) || float.IsInfinity(t) || t <= 0.0f) continue;
                            float rawTol = p.HeatTolerance;
                            float tol = IsFinite(rawTol) ? Math.Max(100.0f, rawTol) : 800.0f;
                            if (t > tol * 1.15f) continue;
                            if (t > maxPartTemp) maxPartTemp = t;
                            float ratio = Math.Min(1.05f, t / tol);
                            if (IsFinite(ratio) && ratio > maxPartHeatRatio) maxPartHeatRatio = ratio;
                        }
                        catch { continue; }
                    }
                }

                if (rocket.aero != null && rocket.aero.heatManager != null)
                {
                    var hot = rocket.aero.heatManager.GetMostHeatedModules(4);
                    if (hot != null)
                    {
                        for (int i = 0; i < hot.Count; i++)
                        {
                            try
                            {
                                var hm = hot[i];
                                if (hm == null) continue;
                                float t = hm.Temperature;
                                if (float.IsNaN(t) || float.IsInfinity(t) || t <= 0.0f) continue;
                                float rawTol = hm.HeatTolerance;
                                float tol = IsFinite(rawTol) ? Math.Max(100.0f, rawTol) : 800.0f;
                                if (t > tol * 1.15f) continue;
                                if (t > maxPartTemp) maxPartTemp = t;
                                float ratio = Math.Min(1.05f, t / tol);
                                if (IsFinite(ratio) && ratio > maxPartHeatRatio) maxPartHeatRatio = ratio;
                            }
                            catch { continue; }
                        }
                    }
                }
            }
            catch { }
        }

        static bool PredictBallisticImpact(
            SFS.WorldBase.Planet planet,
            Double2 startPos,
            Double2 startVel,
            double planetRadius,
            double targetSurfaceHeight,
            double liveMass,
            double minSimMass,
            double effectiveDragFactor,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVelocity,
            bool includeEntryBraking,
            double activeMaxThrustForce,
            double activeMaxMassFlow,
            double estHoverslamAlt,
            double postFlipDragFactor,
            out double impactAngleRad,
            out double timeToImpact,
            out float peakReentryTemp,
            out double timeToHeating,
            bool evaluateHeat = true)
        {
            double px = startPos.x;
            double py = startPos.y;
            double vx = startVel.x;
            double vy = startVel.y;
            double surfaceR = planetRadius + targetSurfaceHeight;
            double terrainCheckAlt = (planet != null && !double.IsNaN(planet.maxTerrainHeight) && planet.maxTerrainHeight > 0.0)
                ? Math.Max(Math.Max(0.0, targetSurfaceHeight), planet.maxTerrainHeight) + 500.0
                : Math.Max(0.0, targetSurfaceHeight) + 500.0;
            double startR = Math.Sqrt(px * px + py * py);
            double mu = 9.8 * planetRadius * planetRadius;
            if (planet != null)
            {
                double gStart = startR > 1.0 ? planet.GetGravity(startR) : 0.0;
                if (!double.IsNaN(gStart) && !double.IsInfinity(gStart) && gStart > 0.001)
                    mu = gStart * startR * startR;
                else if (planet.mass > 1.0)
                    mu = planet.mass;
            }

            double simMass = Math.Max(0.05, liveMass);
            double minMassBound = Math.Max(0.05, Math.Min(simMass, minSimMass));
            double dragCoeff = Math.Max(0.0, effectiveDragFactor);
            double t = 0.0;
            peakReentryTemp = 0f;
            timeToHeating = double.PositiveInfinity;
            bool canCheckHeat = (includeEntryBraking || evaluateHeat) &&
                                hasAtmo && planet != null &&
                                SFS.World.GameManager.main != null && SFS.World.GameManager.main.aeroData != null;
            bool simInEntryBurn = false;
            bool simInLandingBurn = false;

            for (int step = 0; step < 1500 && t < 3000.0; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                double alt = r - planetRadius;
                double spd1 = Math.Sqrt(vx * vx + vy * vy);
                double radialVel1 = r > 1.0 ? (px * vx + py * vy) / r : 0.0;

                double curSurfaceR = surfaceR;
                if (planet != null && alt <= terrainCheckAlt)
                {
                    double hCur = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(py, px));
                    curSurfaceR = planetRadius + hCur;
                }

                if (r <= curSurfaceR)
                {
                    impactAngleRad = Math.Atan2(py, px);
                    timeToImpact = t;
                    return true;
                }

                double curGroundH = curSurfaceR - planetRadius;
                double simAGL = alt - curGroundH;
                double invR3 = 1.0 / (r2 * r);
                double localG1 = Math.Max(0.05, mu * invR3 * r);

                if (!simInLandingBurn && radialVel1 < -5.0 && activeMaxThrustForce > 0.01 && simAGL > 2.0)
                {
                    double aNetSim = Math.Max(2.5, (activeMaxThrustForce * AutoLandTuning.NominalBurnThrottle * 0.90) / Math.Max(0.1, simMass) - localG1);
                    double maxDec = Math.Max(localG1 * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                    double realBurnAlt = (spd1 * spd1) / (2.0 * Math.Min(aNetSim, maxDec)) * 1.12 + (-radialVel1) * 0.6 + 25.0;
                    if (simAGL <= realBurnAlt && (!hasAtmo || alt <= atmoHeight * 0.45))
                    {
                        simInLandingBurn = true;
                        simInEntryBurn = false;
                    }
                }

                if (simInLandingBurn && (simAGL <= 1.5 || (simAGL <= 8.0 && (spd1 <= 2.5 || radialVel1 >= -1.5))))
                {
                    impactAngleRad = Math.Atan2(py, px);
                    timeToImpact = t + Math.Max(0.0, simAGL / 2.0);
                    return true;
                }

                double dt = simInLandingBurn
                    ? (simAGL > 200.0 ? 0.35 : 0.20)
                    : ((hasAtmo && alt <= atmoHeight)
                        ? (alt <= 3000.0 ? 0.25 : (alt <= 12000.0 ? 0.5 : 1.0))
                        : (alt <= 5000.0 ? 0.35 : (alt <= 50000.0 ? 2.0 : 3.5)));

                double ax1 = -mu * px * invR3;
                double ay1 = -mu * py * invR3;

                double simEntryThr = 0.0;
                double simLandThr = 0.0;
                if (hasAtmo && alt < atmoHeight && planet != null)
                {
                    double density1 = planet.GetAtmosphericDensity(Math.Max(0.0, alt));
                    double stepDrag1 = (postFlipDragFactor >= 0.0 && alt <= estHoverslamAlt) ? postFlipDragFactor : dragCoeff;
                    if (density1 > 1e-9 && stepDrag1 > 0.0)
                    {
                        double dragDecel1 = (stepDrag1 / simMass) * density1 * spd1;
                        ax1 -= dragDecel1 * vx;
                        ay1 -= dragDecel1 * vy;
                    }

                    float stepTemp = 0f;
                    if (canCheckHeat && density1 > 1e-9 && radialVel1 < -1.0 && spd1 > minHeatVelocity * 0.85)
                    {
                        try
                        {
                            SFS.World.Drag.AeroModule.GetTemperatureAndShockwave(
                                new Location(planet, new Double2(px, py), new Double2(vx, vy)),
                                out _, out _, out stepTemp);
                            if (stepTemp > peakReentryTemp) peakReentryTemp = stepTemp;
                            if (stepTemp > 5f && double.IsInfinity(timeToHeating))
                                timeToHeating = t;
                        }
                        catch { }
                    }

                    if (includeEntryBraking && !simInLandingBurn && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.01)
                    {
                        double stepSafeCap = ComputeDensitySafeSpeedCap(alt, atmoHeight, (float)minHeatVelocity);
                        double stepStartCap = Math.Max(stepSafeCap, Math.Max(AutoLandTuning.EntryMinStartSpeed, minHeatVelocity * 1.24));
                        double stepExitCap = Math.Max(195.0, Math.Min(stepSafeCap, stepStartCap) - AutoLandTuning.EntryExitSpeedHysteresis);
                        double stepQ = density1 * spd1 * spd1;

                        bool simNeedEntry = density1 > AutoLandTuning.EntryMinAtmoDensity &&
                                            radialVel1 <= -AutoLandTuning.EntryMinDescentSpeed &&
                                            simAGL > 1500.0 &&
                                            (stepTemp >= AutoLandTuning.EntryAeroTempStartC ||
                                             (alt <= atmoHeight * 0.85 &&
                                              spd1 >= stepStartCap &&
                                              stepQ >= AutoLandTuning.EntryMinDynPressureStart));
                        bool simSafeExit = radialVel1 >= AutoLandTuning.EntryExitAscentVv ||
                                           simAGL <= 1500.0 ||
                                           density1 <= AutoLandTuning.EntryMinAtmoDensity * 0.5 ||
                                           (stepTemp <= AutoLandTuning.EntryAeroTempStopC && spd1 <= stepExitCap);

                        if (!simInEntryBurn && simNeedEntry)
                            simInEntryBurn = true;
                        else if (simInEntryBurn && simSafeExit)
                            simInEntryBurn = false;

                        if (simInEntryBurn && spd1 > 1.0)
                        {
                            double spdDemand = Math.Max(0.35, Math.Min(1.0, (spd1 - stepExitCap) / 90.0));
                            double aeroDemand = Math.Max(0.0, Math.Min(1.0, stepTemp / 80.0));
                            simEntryThr = stepTemp > 10f
                                ? 1.0
                                : Math.Max(0.40, Math.Min(1.0, Math.Max(spdDemand, aeroDemand)));
                            double aEntry1 = (activeMaxThrustForce * simEntryThr) / (simMass * spd1);
                            ax1 -= aEntry1 * vx;
                            ay1 -= aEntry1 * vy;
                        }
                    }
                    else
                    {
                        simInEntryBurn = false;
                    }
                }
                else
                {
                    simInEntryBurn = false;
                }

                if (simInLandingBurn && radialVel1 < -1.0 && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.005 && spd1 > 0.5)
                {
                    double maxDec1 = Math.Max(localG1 * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                    double speedSqToKill1 = Math.Max(0.0, spd1 * spd1 - 4.0);
                    double reqDecel1 = Math.Min(maxDec1, Math.Max(0.0, speedSqToKill1 / Math.Max(4.0, 2.0 * simAGL)));
                    simLandThr = Math.Max(0.1, Math.Min(1.0, (reqDecel1 + localG1) * simMass / Math.Max(1e-3, activeMaxThrustForce)));
                    double aLand1 = (activeMaxThrustForce * simLandThr) / (simMass * spd1);
                    ax1 -= aLand1 * vx;
                    ay1 -= aLand1 * vy;
                }

                double totalSimThr = simInLandingBurn ? simLandThr : simEntryThr;

                double mpx = px + 0.5 * dt * vx;
                double mpy = py + 0.5 * dt * vy;
                double mvx = vx + 0.5 * dt * ax1;
                double mvy = vy + 0.5 * dt * ay1;
                double mr2 = mpx * mpx + mpy * mpy;
                double mr = Math.Sqrt(mr2);
                double invMr3 = mr > 1.0 ? (1.0 / (mr2 * mr)) : invR3;
                double ax2 = -mu * mpx * invMr3;
                double ay2 = -mu * mpy * invMr3;
                double simMassMid = totalSimThr > 0.0
                    ? Math.Max(minMassBound, simMass - activeMaxMassFlow * totalSimThr * 0.5 * dt)
                    : simMass;
                double spd2 = Math.Sqrt(mvx * mvx + mvy * mvy);

                if (hasAtmo && mr > 1.0 && planet != null)
                {
                    double malt = mr - planetRadius;
                    if (malt < atmoHeight)
                    {
                        double density2 = planet.GetAtmosphericDensity(Math.Max(0.0, malt));
                        double stepDrag2 = (postFlipDragFactor >= 0.0 && malt <= estHoverslamAlt) ? postFlipDragFactor : dragCoeff;
                        if (density2 > 1e-9 && stepDrag2 > 0.0)
                        {
                            double dragDecel2 = (stepDrag2 / simMassMid) * density2 * spd2;
                            ax2 -= dragDecel2 * mvx;
                            ay2 -= dragDecel2 * mvy;
                        }
                    }
                }

                if (totalSimThr > 0.0 && spd2 > 0.5 && (!simInLandingBurn || simMassMid > minMassBound + 0.005))
                {
                    double aThrust2 = (activeMaxThrustForce * totalSimThr) / (simMassMid * spd2);
                    ax2 -= aThrust2 * mvx;
                    ay2 -= aThrust2 * mvy;
                }

                double npx = px + mvx * dt;
                double npy = py + mvy * dt;
                double nvx = vx + ax2 * dt;
                double nvy = vy + ay2 * dt;
                double nr = Math.Sqrt(npx * npx + npy * npy);

                double nextSurfaceR = surfaceR;
                if (planet != null && (nr - planetRadius) <= terrainCheckAlt)
                {
                    double hNext = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(npy, npx));
                    nextSurfaceR = planetRadius + hNext;
                }

                if (nr <= nextSurfaceR)
                {
                    double gapStart = r - curSurfaceR;
                    double gapEnd = nr - nextSurfaceR;
                    double denom = gapStart - gapEnd;
                    double frac = denom > 1e-6 ? Math.Max(0.0, Math.Min(1.0, gapStart / denom)) : 0.5;
                    double ix = px + (npx - px) * frac;
                    double iy = py + (npy - py) * frac;
                    impactAngleRad = Math.Atan2(iy, ix);
                    timeToImpact = t + dt * frac;
                    return true;
                }

                px = npx;
                py = npy;
                vx = nvx;
                vy = nvy;
                if (totalSimThr > 0.0)
                    simMass = Math.Max(minMassBound, simMass - activeMaxMassFlow * totalSimThr * dt);
                t += dt;
            }

            impactAngleRad = Math.Atan2(py, px);
            timeToImpact = t;
            return false;
        }

        void ComputePotentialEnginePhysics(
            Rocket rocket,
            Vector2 thrustAxis,
            double liveMass,
            out double potentialMaxThrustForce,
            out double potentialMaxAccel,
            out double potentialMaxMassFlow,
            out int potentialEngineCount)
        {
            potentialMaxThrustForce = 0.0;
            potentialMaxAccel = 0.0;
            potentialMaxMassFlow = 0.0;
            potentialEngineCount = 0;

            if (rocket == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);
            if (cachedEngines == null || cachedEngines.Length == 0)
                return;

            double safeMass = Math.Max(0.05, liveMass);
            bool infiniteFuel = false;
            double ispMult = 1.0;
            try
            {
                if (SFS.World.SandboxSettings.main != null && SFS.World.SandboxSettings.main.settings != null)
                    infiniteFuel = SFS.World.SandboxSettings.main.settings.infiniteFuel;
                if (SFS.Base.worldBase != null && SFS.Base.worldBase.settings != null && SFS.Base.worldBase.settings.difficulty != null)
                {
                    double rawIspMult = SFS.Base.worldBase.settings.difficulty.IspMultiplier;
                    if (IsFinite(rawIspMult) && rawIspMult > 0.05)
                        ispMult = rawIspMult;
                }
            }
            catch { }

            for (int pass = 0; pass < 2; pass++)
            {
                bool requireFlow = pass == 0;
                double sumForce = 0.0;
                double sumFlow = 0.0;
                int count = 0;

                for (int i = 0; i < cachedEngines.Length; i++)
                {
                    try
                    {
                        SFS.Parts.Modules.EngineModule m = cachedEngines[i];
                        if (m == null || m.gameObject == null || m.transform == null || !m.gameObject.activeInHierarchy)
                            continue;

                        if (requireFlow)
                        {
                            bool canFlow = true;
                            try
                            {
                                if (m.source != null)
                                    canFlow = m.source.CanFlow(silentRcsLogger);
                            }
                            catch
                            {
                                canFlow = false;
                            }
                            if (!canFlow) continue;
                        }

                        Vector2 worldForce = ComputeEngineWorldForce(m, 1f);
                        if (!IsFinite(worldForce)) continue;
                        double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                        if (!IsFinite(alignedForce) || alignedForce <= 0.0) continue;

                        sumForce += alignedForce;
                        count++;

                        if (!infiniteFuel)
                        {
                            float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
                            Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
                            float scaleMag = (IsFinite(localDir) && localDir.sqrMagnitude > 1e-6f)
                                ? m.transform.TransformVector(localDir).magnitude
                                : 1f;
                            float ispVal = m.ISP != null ? m.ISP.Value : 0f;
                            if (IsFinite(thrustVal) && thrustVal > 0f &&
                                IsFinite(scaleMag) && scaleMag > 0f &&
                                IsFinite(ispVal) && ispVal > 0f)
                            {
                                double rawFlow = (thrustVal * scaleMag) / Math.Max(1.0, ispVal * ispMult);
                                if (IsFinite(rawFlow) && rawFlow > 0.0)
                                    sumFlow += rawFlow;
                            }
                        }
                    }
                    catch { }
                }

                if (count > 0)
                {
                    potentialMaxThrustForce = sumForce;
                    potentialMaxAccel = sumForce / safeMass;
                    potentialMaxMassFlow = sumFlow;
                    potentialEngineCount = count;
                    return;
                }

                if (!infiniteFuel && GetRocketFuelPercent(rocket, false) <= 0.5f)
                    break;
            }
        }

        struct PlanetAeroProfile
        {
            public string BodyName;
            public double Radius;
            public double SurfaceGravity;
            public double AtmoHeight;
            public bool HasAtmosphere;
            public double RhoSurface;
            public double RhoLow;
            public double ColumnMass;
            public double AeroIndex;
            public double VTermBelly;
            public double LiveTwr;
            public bool IsThinAtmosphere;
            public bool IsAirless;
        }

        static PlanetAeroProfile ComputePlanetAeroProfile(
            SFS.WorldBase.Planet planet,
            double liveMass,
            double bellyDragFactor,
            double activeMaxAccel)
        {
            PlanetAeroProfile profile = new PlanetAeroProfile();
            profile.BodyName = planet != null && !string.IsNullOrEmpty(planet.codeName)
                ? planet.codeName
                : (planet != null ? planet.name : "Unknown");

            double r = planet != null ? Math.Max(1.0, planet.Radius) : 314970.0;
            profile.Radius = r;

            double g0 = planet != null ? planet.GetGravity(r) : 9.8;
            if (!IsFinite(g0) || g0 <= 0.01)
            {
                if (planet != null && IsFinite(planet.mass) && planet.mass > 1.0)
                    g0 = planet.mass / (r * r);
                else
                    g0 = 9.8;
            }
            profile.SurfaceGravity = Math.Max(0.05, g0);

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoH);
            atmoH = (hasAtmo && IsFinite(atmoH) && atmoH > 0.0) ? atmoH : 0.0;
            profile.HasAtmosphere = hasAtmo && atmoH > 0.0;
            profile.AtmoHeight = atmoH;

            double rhoSurf = (profile.HasAtmosphere && planet != null && atmoH > 1.0)
                ? Math.Max(0.0, planet.GetAtmosphericDensity(0.0))
                : 0.0;
            if (!IsFinite(rhoSurf)) rhoSurf = 0.0;
            profile.RhoSurface = rhoSurf;

            bool isAirless = !profile.HasAtmosphere || atmoH < 500.0 || rhoSurf <= 1e-9;
            profile.IsAirless = isAirless;

            double columnMass = 0.0;
            if (!isAirless && planet != null)
            {
                const int steps = 20;
                double dh = atmoH / steps;
                for (int i = 0; i <= steps; i++)
                {
                    double weight = (i == 0 || i == steps) ? 1.0 : ((i % 2 == 1) ? 4.0 : 2.0);
                    double rho = Math.Max(0.0, planet.GetAtmosphericDensity(i * dh));
                    if (IsFinite(rho))
                        columnMass += weight * rho;
                }
                columnMass *= (dh / 3.0);
            }
            profile.ColumnMass = columnMass;

            // Earth reference column mass (~15.0 for rho0=0.005, height=30 km, curve=10).
            const double earthRefColumnMass = 15.0;
            double aeroIndex = isAirless ? 0.0 : Math.Max(0.0, Math.Min(1.0, columnMass / earthRefColumnMass));
            profile.AeroIndex = aeroIndex;

            double lowSampleAlt = Math.Max(1000.0, 0.08 * atmoH);
            double rhoLow = (!isAirless && planet != null)
                ? Math.Max(0.0, planet.GetAtmosphericDensity(lowSampleAlt))
                : 0.0;
            if (!IsFinite(rhoLow)) rhoLow = 0.0;
            profile.RhoLow = rhoLow;

            double safeMass = Math.Max(0.05, liveMass);
            double safeBellyK = Math.Max(0.1, bellyDragFactor);
            double vTermBelly = (!isAirless && rhoLow > 1e-9)
                ? Math.Max(25.0, Math.Min(1200.0, Math.Sqrt((safeMass * profile.SurfaceGravity) / Math.Max(1e-6, safeBellyK * rhoLow))))
                : 1200.0;
            profile.VTermBelly = vTermBelly;

            profile.LiveTwr = activeMaxAccel > 0.01 ? (activeMaxAccel / profile.SurfaceGravity) : 0.0;
            profile.IsThinAtmosphere = !isAirless && (aeroIndex < 0.35 || (aeroIndex < 0.65 && vTermBelly > 140.0));
            return profile;
        }

        static bool SolveShallowBellyflopDeorbitPe(
            SFS.WorldBase.Planet planet,
            Double2 pos,
            Double2 vel,
            double planetRadius,
            double targetSurfaceHeight,
            double liveMass,
            double bellyDragFactor,
            double postFlipTailDragFactor,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVelocity,
            double flipTriggerAlt,
            double travelAngleSign,
            double planMaxThrust,
            double planMaxMdot,
            double minSimMass,
            out double optimalPeAlt,
            out double optimalProbeArcRad,
            out double optimalDvProbe,
            out double predFlipSpeed)
        {
            double r = pos.magnitude;
            double vNow = Math.Max(0.1, vel.magnitude);
            double mu = 9.8 * planetRadius * planetRadius;
            if (planet != null)
            {
                double gStart = r > 1.0 ? planet.GetGravity(r) : 0.0;
                if (!double.IsNaN(gStart) && !double.IsInfinity(gStart) && gStart > 0.001)
                    mu = gStart * r * r;
                else if (planet.mass > 1.0)
                    mu = planet.mass;
            }

            if (!hasAtmo || atmoHeight <= 100.0)
            {
                optimalPeAlt = -planetRadius * 0.08;
                double rPeVac = Math.Max(planetRadius * 0.65, planetRadius + optimalPeAlt);
                double aVac = 0.5 * (r + rPeVac);
                double vTgtVac = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aVac))));
                optimalDvProbe = Math.Max(10.0, Math.Min(vNow * 0.45, vNow - vTgtVac));
                Double2 trialVacVel = vNow > 1.0
                    ? new Double2(vel.x * ((vNow - optimalDvProbe) / vNow), vel.y * ((vNow - optimalDvProbe) / vNow))
                    : vel;
                bool vacHits = PredictBallisticImpactWithArcAndFlipVel(
                    planet, pos, trialVacVel, planetRadius, targetSurfaceHeight,
                    liveMass, bellyDragFactor, postFlipTailDragFactor, false, 0.0, minHeatVelocity,
                    flipTriggerAlt, travelAngleSign,
                    out _, out optimalProbeArcRad, out _, out _, out _,
                    out double vxFlipVac, out double vyFlipVac,
                    planMaxThrust, planMaxMdot, minSimMass, false, 0.0, false);
                predFlipSpeed = Math.Sqrt(vxFlipVac * vxFlipVac + vyFlipVac * vyFlipVac);
                return vacHits;
            }

            double minAllowedPe = -planetRadius * 0.12;
            double[] candPes = new double[]
            {
                0.35 * atmoHeight,
                0.25 * atmoHeight,
                0.18 * atmoHeight,
                0.12 * atmoHeight,
                0.06 * atmoHeight,
                0.0,
                -0.05 * atmoHeight,
                -0.12 * atmoHeight,
                -0.25 * atmoHeight,
                -Math.Min(planetRadius * 0.12, Math.Max(atmoHeight * 0.50, planetRadius * 0.06))
            };

            bool found = false;
            double winPe = 0.0;
            double winArc = 0.85;
            double winDv = 20.0;
            double winFlipSpd = 0.0;

            for (int i = 0; i < candPes.Length; i++)
            {
                double candPe = Math.Max(minAllowedPe, candPes[i]);
                double rPeCand = Math.Max(planetRadius * 0.72, planetRadius + candPe);
                if (rPeCand >= r - 200.0)
                    continue;

                double aCand = 0.5 * (r + rPeCand);
                double vTgtCand = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aCand))));
                double dvCand = Math.Max(5.0, Math.Min(vNow * 0.45, vNow - vTgtCand));
                Double2 trialVel = vNow > 1.0
                    ? new Double2(vel.x * ((vNow - dvCand) / vNow), vel.y * ((vNow - dvCand) / vNow))
                    : vel;

                bool hits = PredictBallisticImpactWithArcAndFlipVel(
                    planet, pos, trialVel, planetRadius, targetSurfaceHeight,
                    liveMass, bellyDragFactor, postFlipTailDragFactor, hasAtmo, atmoHeight, minHeatVelocity,
                    flipTriggerAlt, travelAngleSign,
                    out _, out double pArc, out _, out _, out _,
                    out double vxFlip, out double vyFlip,
                    planMaxThrust, planMaxMdot, minSimMass,
                    false, 0.0, true);

                if (hits && pArc <= Math.PI * 1.35)
                {
                    found = true;
                    winPe = candPe;
                    winArc = pArc;
                    winDv = dvCand;
                    winFlipSpd = Math.Sqrt(vxFlip * vxFlip + vyFlip * vyFlip);
                    break;
                }
            }

            if (!found)
            {
                optimalPeAlt = Math.Max(minAllowedPe, -atmoHeight * 0.25);
                optimalProbeArcRad = 0.85;
                optimalDvProbe = Math.Min(vNow * 0.35, 60.0);
                predFlipSpeed = 0.0;
                return false;
            }

            double safetyMargin = Math.Max(1000.0, 0.03 * atmoHeight);
            double safeOptPe = Math.Max(minAllowedPe, winPe - safetyMargin);
            double rPeSafe = Math.Max(planetRadius * 0.72, planetRadius + safeOptPe);
            if (rPeSafe < r - 200.0)
            {
                double aSafe = 0.5 * (r + rPeSafe);
                double vTgtSafe = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aSafe))));
                double dvSafe = Math.Max(5.0, Math.Min(vNow * 0.45, vNow - vTgtSafe));
                Double2 safeVel = vNow > 1.0
                    ? new Double2(vel.x * ((vNow - dvSafe) / vNow), vel.y * ((vNow - dvSafe) / vNow))
                    : vel;

                bool safeHits = PredictBallisticImpactWithArcAndFlipVel(
                    planet, pos, safeVel, planetRadius, targetSurfaceHeight,
                    liveMass, bellyDragFactor, postFlipTailDragFactor, hasAtmo, atmoHeight, minHeatVelocity,
                    flipTriggerAlt, travelAngleSign,
                    out _, out double safeArc, out _, out _, out _,
                    out double safeVxFlip, out double safeVyFlip,
                    planMaxThrust, planMaxMdot, minSimMass,
                    false, 0.0, true);
                if (safeHits && safeArc <= Math.PI * 1.35)
                {
                    optimalPeAlt = safeOptPe;
                    optimalProbeArcRad = safeArc;
                    optimalDvProbe = dvSafe;
                    predFlipSpeed = Math.Sqrt(safeVxFlip * safeVxFlip + safeVyFlip * safeVyFlip);
                    return true;
                }
            }

            optimalPeAlt = winPe;
            optimalProbeArcRad = winArc;
            optimalDvProbe = winDv;
            predFlipSpeed = winFlipSpd;
            return true;
        }

        static bool PredictBallisticImpactWithArc(
            SFS.WorldBase.Planet planet,
            Double2 startPos,
            Double2 startVel,
            double planetRadius,
            double targetSurfaceHeight,
            double liveMass,
            double bellyDragFactor,
            double postFlipTailDragFactor,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVelocity,
            double flipTriggerAlt,
            double travelAngleSign,
            out double impactAngleRad,
            out double impactTravelArcRad,
            out double timeToImpact,
            out float peakReentryTemp,
            out double timeToHeating,
            double activeMaxThrustForce = 0.0,
            double activeMaxMassFlow = 0.0,
            double minSimMass = 0.05)
        {
            return PredictBallisticImpactWithArcAndFlipVel(
                planet, startPos, startVel, planetRadius, targetSurfaceHeight,
                liveMass, bellyDragFactor, postFlipTailDragFactor, hasAtmo, atmoHeight, minHeatVelocity,
                flipTriggerAlt, travelAngleSign,
                out impactAngleRad, out impactTravelArcRad, out timeToImpact, out peakReentryTemp, out timeToHeating,
                out _, out _,
                activeMaxThrustForce, activeMaxMassFlow, minSimMass,
                false, 0.0);
        }

        static bool PredictBallisticImpactWithArcAndFlipVel(
            SFS.WorldBase.Planet planet,
            Double2 startPos,
            Double2 startVel,
            double planetRadius,
            double targetSurfaceHeight,
            double liveMass,
            double bellyDragFactor,
            double postFlipTailDragFactor,
            bool hasAtmo,
            double atmoHeight,
            double minHeatVelocity,
            double flipTriggerAlt,
            double travelAngleSign,
            out double impactAngleRad,
            out double impactTravelArcRad,
            out double timeToImpact,
            out float peakReentryTemp,
            out double timeToHeating,
            out double predVxAtFlip,
            out double predVyAtFlip,
            double activeMaxThrustForce = 0.0,
            double activeMaxMassFlow = 0.0,
            double minSimMass = 0.05,
            bool enableThinAtmoSrp = false,
            double srpCorridorAlt = 0.0,
            bool requireSinglePass = false)
        {
            double px = startPos.x;
            double py = startPos.y;
            double vx = startVel.x;
            double vy = startVel.y;
            double surfaceR = planetRadius + targetSurfaceHeight;
            double terrainCheckAlt = (planet != null && !double.IsNaN(planet.maxTerrainHeight) && planet.maxTerrainHeight > 0.0)
                ? Math.Max(Math.Max(0.0, targetSurfaceHeight), planet.maxTerrainHeight) + 500.0
                : Math.Max(0.0, targetSurfaceHeight) + 500.0;
            double startR = Math.Sqrt(px * px + py * py);
            double mu = 9.8 * planetRadius * planetRadius;
            if (planet != null)
            {
                double gStart = startR > 1.0 ? planet.GetGravity(startR) : 0.0;
                if (!double.IsNaN(gStart) && !double.IsInfinity(gStart) && gStart > 0.001)
                    mu = gStart * startR * startR;
                else if (planet.mass > 1.0)
                    mu = planet.mass;
            }

            double simMass = Math.Max(0.05, liveMass);
            double minMassBound = Math.Max(0.05, Math.Min(simMass, minSimMass));
            double bellyCoeff = Math.Max(0.0, bellyDragFactor);
            double tailCoeff = Math.Max(0.0, postFlipTailDragFactor >= 0.0 ? postFlipTailDragFactor : bellyDragFactor);
            double t = 0.0;
            double accumulatedAngleRad = 0.0;
            double prevAng = Math.Atan2(py, px);
            peakReentryTemp = 0f;
            timeToHeating = double.PositiveInfinity;
            predVxAtFlip = 0.0;
            predVyAtFlip = 0.0;
            bool capturedFlipVel = false;
            bool canCheckHeat = hasAtmo && planet != null &&
                                SFS.World.GameManager.main != null && SFS.World.GameManager.main.aeroData != null;
            bool simInLandingBurn = false;
            bool simInSrpBurn = false;
            double simSrpElapsed = 0.0;
            bool enteredAtmo = false;

            for (int step = 0; step < 3000 && t < 8000.0; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                double alt = r - planetRadius;
                double spd1 = Math.Sqrt(vx * vx + vy * vy);
                double upX = r > 1.0 ? px / r : 0.0;
                double upY = r > 1.0 ? py / r : 1.0;
                double radialVel1 = vx * upX + vy * upY;
                double simVx1 = vx * upY - vy * upX;

                if (hasAtmo && alt < atmoHeight * 0.90)
                    enteredAtmo = true;
                else if (requireSinglePass && hasAtmo && enteredAtmo && alt > atmoHeight * 1.02 && radialVel1 > 5.0)
                {
                    impactAngleRad = Math.Atan2(py, px);
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t;
                    return false;
                }

                double curSurfaceR = surfaceR;
                if (planet != null && alt <= terrainCheckAlt)
                {
                    double hCur = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(py, px));
                    curSurfaceR = planetRadius + hCur;
                }

                if (r <= curSurfaceR)
                {
                    if (!capturedFlipVel)
                    {
                        predVxAtFlip = simVx1;
                        predVyAtFlip = radialVel1;
                    }
                    impactAngleRad = Math.Atan2(py, px);
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t;
                    return true;
                }

                double curGroundH = curSurfaceR - planetRadius;
                double simAGL = alt - curGroundH;
                if (!capturedFlipVel && simAGL <= flipTriggerAlt)
                {
                    predVxAtFlip = simVx1;
                    predVyAtFlip = radialVel1;
                    capturedFlipVel = true;
                }

                double invR3 = 1.0 / (r2 * r);
                double localG1 = Math.Max(0.05, mu * invR3 * r);

                double aNetSim = Math.Max(2.5, (activeMaxThrustForce * AutoLandTuning.NominalBurnThrottle * 0.90) / Math.Max(0.1, simMass) - localG1);
                double maxDec = Math.Max(localG1 * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                double realBurnAlt = (spd1 * spd1) / (2.0 * Math.Min(aNetSim, maxDec)) * 1.12 + Math.Max(0.0, -radialVel1) * 0.6 + 25.0;

                if (!simInLandingBurn && radialVel1 < -3.0 && activeMaxThrustForce > 0.01 && simAGL > 2.0)
                {
                    bool atmoGateOk = !hasAtmo || alt <= atmoHeight * (enableThinAtmoSrp ? 0.60 : 0.45);
                    if (simAGL <= flipTriggerAlt && simAGL <= realBurnAlt && atmoGateOk)
                    {
                        if (!capturedFlipVel)
                        {
                            predVxAtFlip = simVx1;
                            predVyAtFlip = radialVel1;
                            capturedFlipVel = true;
                        }
                        simInLandingBurn = true;
                        simInSrpBurn = false;
                    }
                }

                if (enableThinAtmoSrp && !simInLandingBurn && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.01 && radialVel1 < -3.0 && simSrpElapsed < 45.0)
                {
                    if (!simInSrpBurn && simAGL <= srpCorridorAlt && Math.Abs(simVx1) > 110.0)
                        simInSrpBurn = true;
                    else if (simInSrpBurn && Math.Abs(simVx1) <= 75.0)
                        simInSrpBurn = false;
                }
                else
                {
                    simInSrpBurn = false;
                }

                if (simInLandingBurn && (simAGL <= 1.5 || (simAGL <= 8.0 && (spd1 <= 2.5 || radialVel1 >= -1.5))))
                {
                    if (!capturedFlipVel)
                    {
                        predVxAtFlip = simVx1;
                        predVyAtFlip = radialVel1;
                    }
                    impactAngleRad = Math.Atan2(py, px);
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t + Math.Max(0.0, simAGL / 2.0);
                    return true;
                }

                double dt = (simInLandingBurn || simInSrpBurn)
                    ? 0.20
                    : ((hasAtmo && alt <= atmoHeight)
                        ? (alt <= 3000.0 ? 0.25 : (alt <= 12000.0 ? 0.5 : 1.0))
                        : (alt <= 5000.0 ? 0.40 : (alt <= 50000.0 ? 2.5 : 4.0)));

                double ax1 = -mu * px * invR3;
                double ay1 = -mu * py * invR3;

                if (hasAtmo && alt < atmoHeight && planet != null)
                {
                    double density1 = planet.GetAtmosphericDensity(Math.Max(0.0, alt));
                    double stepDrag1 = simAGL <= flipTriggerAlt ? tailCoeff : bellyCoeff;
                    if (density1 > 1e-9 && stepDrag1 > 0.0)
                    {
                        double dragDecel1 = (stepDrag1 / simMass) * density1 * spd1;
                        ax1 -= dragDecel1 * vx;
                        ay1 -= dragDecel1 * vy;
                    }

                    if (canCheckHeat && density1 > 1e-9 && radialVel1 < -1.0 && spd1 > minHeatVelocity * 0.85)
                    {
                        try
                        {
                            SFS.World.Drag.AeroModule.GetTemperatureAndShockwave(
                                new Location(planet, new Double2(px, py), new Double2(vx, vy)),
                                out _, out _, out float stepTemp);
                            if (stepTemp > peakReentryTemp) peakReentryTemp = stepTemp;
                            if (stepTemp > 5f && double.IsInfinity(timeToHeating))
                                timeToHeating = t;
                        }
                        catch { }
                    }
                }

                double simBurnThr = 0.0;
                if (simInLandingBurn && radialVel1 < -1.0 && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.005 && spd1 > 2.0)
                {
                    double maxDec1 = Math.Max(localG1 * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                    double speedSqToKill1 = Math.Max(0.0, spd1 * spd1 - 4.0);
                    double reqDecel1 = Math.Min(maxDec1, Math.Max(0.0, speedSqToKill1 / Math.Max(4.0, 2.0 * simAGL)));
                    simBurnThr = Math.Max(0.1, Math.Min(1.0, (reqDecel1 + localG1) * simMass / Math.Max(1e-3, activeMaxThrustForce)));
                    double aLand1 = (activeMaxThrustForce * simBurnThr) / (simMass * spd1);
                    ax1 -= aLand1 * vx;
                    ay1 -= aLand1 * vy;
                }
                else if (simInSrpBurn && radialVel1 < -3.0 && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.01 && spd1 > 10.0)
                {
                    simBurnThr = 0.85;
                    simSrpElapsed += dt;
                    double aSrp1 = (activeMaxThrustForce * simBurnThr) / (simMass * spd1);
                    ax1 -= aSrp1 * vx;
                    ay1 -= aSrp1 * vy;
                }

                double mpx = px + 0.5 * dt * vx;
                double mpy = py + 0.5 * dt * vy;
                double mvx = vx + 0.5 * dt * ax1;
                double mvy = vy + 0.5 * dt * ay1;
                double mr2 = mpx * mpx + mpy * mpy;
                double mr = Math.Sqrt(mr2);
                double invMr3 = mr > 1.0 ? (1.0 / (mr2 * mr)) : invR3;
                double ax2 = -mu * mpx * invMr3;
                double ay2 = -mu * mpy * invMr3;
                double simMassMid = simBurnThr > 0.0
                    ? Math.Max(minMassBound, simMass - activeMaxMassFlow * simBurnThr * 0.5 * dt)
                    : simMass;
                double spd2 = Math.Sqrt(mvx * mvx + mvy * mvy);

                if (hasAtmo && mr > 1.0 && planet != null)
                {
                    double malt = mr - planetRadius;
                    if (malt < atmoHeight)
                    {
                        double density2 = planet.GetAtmosphericDensity(Math.Max(0.0, malt));
                        double stepDrag2 = (malt - curGroundH) <= flipTriggerAlt ? tailCoeff : bellyCoeff;
                        if (density2 > 1e-9 && stepDrag2 > 0.0)
                        {
                            double dragDecel2 = (stepDrag2 / simMassMid) * density2 * spd2;
                            ax2 -= dragDecel2 * mvx;
                            ay2 -= dragDecel2 * mvy;
                        }
                    }
                }

                if (simBurnThr > 0.0 && spd2 > 0.5 && (!simInLandingBurn || simMassMid > minMassBound + 0.005))
                {
                    double aLand2 = (activeMaxThrustForce * simBurnThr) / (simMassMid * spd2);
                    ax2 -= aLand2 * mvx;
                    ay2 -= aLand2 * mvy;
                }

                double npx = px + mvx * dt;
                double npy = py + mvy * dt;
                double nvx = vx + ax2 * dt;
                double nvy = vy + ay2 * dt;
                double nr = Math.Sqrt(npx * npx + npy * npy);

                double nextSurfaceR = surfaceR;
                if (planet != null && (nr - planetRadius) <= terrainCheckAlt)
                {
                    double hNext = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(npy, npx));
                    nextSurfaceR = planetRadius + hNext;
                }

                if (nr <= nextSurfaceR)
                {
                    if (!capturedFlipVel)
                    {
                        predVxAtFlip = simVx1;
                        predVyAtFlip = radialVel1;
                    }
                    double gapStart = r - curSurfaceR;
                    double gapEnd = nr - nextSurfaceR;
                    double denom = gapStart - gapEnd;
                    double frac = denom > 1e-6 ? Math.Max(0.0, Math.Min(1.0, gapStart / denom)) : 0.5;
                    double ix = px + (npx - px) * frac;
                    double iy = py + (npy - py) * frac;
                    double iAng = Math.Atan2(iy, ix);
                    accumulatedAngleRad += SfsReflectionHelper.WrapAngleRadians(iAng - prevAng);
                    impactAngleRad = iAng;
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t + dt * frac;
                    return true;
                }

                double nextAng = Math.Atan2(npy, npx);
                accumulatedAngleRad += SfsReflectionHelper.WrapAngleRadians(nextAng - prevAng);
                prevAng = nextAng;
                px = npx;
                py = npy;
                vx = nvx;
                vy = nvy;
                if (simBurnThr > 0.0)
                    simMass = Math.Max(minMassBound, simMass - activeMaxMassFlow * simBurnThr * dt);
                t += dt;
            }

            impactAngleRad = Math.Atan2(py, px);
            impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
            timeToImpact = t;
            return false;
        }

        static void ComputeVariableMassStoppingDistance(
            double speedToKill,
            double vEnd,
            double gAlongAxis,
            double m0,
            double minFinalMass,
            double thrustForceAlongAxis,
            double mdotNominal,
            double maxDecelCap,
            out double stopDistance,
            out double effectiveAvgDecel,
            out double burnTime)
        {
            double safeM0 = Math.Max(0.05, m0);
            double aNet0 = Math.Max(0.5, thrustForceAlongAxis / safeM0 - gAlongAxis);
            if (speedToKill <= 0.01)
            {
                effectiveAvgDecel = Math.Min(aNet0, maxDecelCap);
                stopDistance = 0.0;
                burnTime = 0.0;
                return;
            }

            double v0 = vEnd + speedToKill;
            double vSqDiff = Math.Max(0.0, v0 * v0 - vEnd * vEnd);
            double safeMinMf = Math.Max(0.05, Math.Min(safeM0, minFinalMass));

            if (mdotNominal <= 1e-6 || thrustForceAlongAxis / safeM0 - gAlongAxis <= 0.25 || safeM0 <= safeMinMf + 0.005)
            {
                effectiveAvgDecel = Math.Min(aNet0, maxDecelCap);
                stopDistance = vSqDiff / (2.0 * effectiveAvgDecel);
                burnTime = speedToKill / effectiveAvgDecel;
                return;
            }

            double vEff = thrustForceAlongAxis / mdotNominal;
            double tMaxFuel = Math.Max(0.0, (safeM0 - safeMinMf) / mdotNominal);
            double t = Math.Min(tMaxFuel, speedToKill / aNet0);

            for (int i = 0; i < 4; i++)
            {
                double mT = Math.Max(safeMinMf, safeM0 - mdotNominal * t);
                double f = vEff * Math.Log(safeM0 / mT) - gAlongAxis * t - speedToKill;
                double fp = thrustForceAlongAxis / mT - gAlongAxis;
                if (fp <= 0.05) break;
                t = Math.Max(0.0, Math.Min(tMaxFuel, t - f / fp));
            }

            double mf = Math.Max(safeMinMf, safeM0 - mdotNominal * t);
            double dExact = v0 * t + 0.5 * gAlongAxis * t * t - vEff * (t + (mf / mdotNominal) * Math.Log(mf / safeM0));
            if (double.IsNaN(dExact) || double.IsInfinity(dExact) || dExact <= 0.05)
                dExact = vSqDiff / (2.0 * aNet0);

            double aVarMass = Math.Max(0.5, vSqDiff / (2.0 * dExact));
            effectiveAvgDecel = Math.Min(aVarMass, maxDecelCap);
            stopDistance = vSqDiff / (2.0 * effectiveAvgDecel);
            burnTime = speedToKill / effectiveAvgDecel;
        }

        static void ComputeAtmosphericHoverslamTriggerAlt(
            SFS.WorldBase.Planet planet,
            Double2 startPos,
            Double2 startVel,
            double planetRadius,
            double groundSurfHeight,
            double lowestPointOffset,
            double liveMass,
            double minFinalMass,
            double tailDragFactor,
            bool hasAtmo,
            bool dragEnabled,
            double atmoHeight,
            double thrustForPlan,
            double mdotForPlan,
            double nominalThrottle,
            double maxCurveDecel,
            double touchdownSpeed,
            double spoolSeconds,
            double adaptiveIgnBufferAlt,
            double adaptiveFlareAlt,
            double vacuumBurnTriggerAlt,
            out double simIgnitionAlt,
            out double simTimeToIgnition,
            out double simSpeedAtIgnition)
        {
            double r0 = Math.Max(1.0, startPos.magnitude);
            double vV0 = (startPos.x * startVel.x + startPos.y * startVel.y) / r0;
            double vDown0 = Math.Max(0.0, -vV0);
            double agl0 = Math.Max(0.0, (r0 - planetRadius) - groundSurfHeight - lowestPointOffset);

            if (!hasAtmo || !dragEnabled || planet == null || atmoHeight <= 100.0)
            {
                simIgnitionAlt = vacuumBurnTriggerAlt;
                simTimeToIgnition = vDown0 > 0.5 ? Math.Max(0.0, (agl0 - vacuumBurnTriggerAlt) / vDown0) : double.PositiveInfinity;
                simSpeedAtIgnition = startVel.magnitude;
                return;
            }

            double maxAtmoIgnitionAgl = atmoHeight * 0.88;
            const double expectedHoverslamCos = 0.906;

            double mu = 9.8 * planetRadius * planetRadius;
            double gStart = planet.GetGravity(r0);
            if (!double.IsNaN(gStart) && !double.IsInfinity(gStart) && gStart > 0.001)
                mu = gStart * r0 * r0;
            else if (planet.mass > 1.0)
                mu = planet.mass;

            double px = startPos.x;
            double py = startPos.y;
            double vx = startVel.x;
            double vy = startVel.y;
            double simMass = Math.Max(0.05, liveMass);
            double dragCoeff = Math.Max(0.0, tailDragFactor * 0.75);
            double startG = Math.Max(0.1, mu / (r0 * r0));
            double startTwr = (thrustForPlan > 0.01 && simMass > 0.05) ? (thrustForPlan / (simMass * startG)) : 2.5;
            double planThrottle = startTwr < 2.2
                ? Math.Max(nominalThrottle, 0.88)
                : Math.Max(nominalThrottle * 0.88, Math.Min(0.92, 1.45 / Math.Max(0.1, startTwr)));
            double t = 0.0;

            bool hasPrev = false;
            double prevAGL = agl0;
            double prevReqAlt = vacuumBurnTriggerAlt;
            double prevT = 0.0;
            double prevSpd = startVel.magnitude;

            for (int step = 0; step < 550 && t < 900.0; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                if (r < 1.0) break;

                double alt = r - planetRadius;
                double simAGL = Math.Max(0.0, alt - groundSurfHeight - lowestPointOffset);
                double vV = (px * vx + py * vy) / r;
                double spd = Math.Sqrt(vx * vx + vy * vy);

                if (alt <= maxAtmoIgnitionAgl && vV < -0.5)
                {
                    double vDown = -vV;
                    double simG = Math.Max(0.05, mu / r2);
                    double midAlt = Math.Max(0.0, alt * 0.45);
                    double midSpd = spd * 0.55;
                    double midRho = planet.GetAtmosphericDensity(midAlt);
                    double aDragMid = (midRho > 1e-9 && dragCoeff > 0.0)
                        ? Math.Min(simG * 1.0, 0.30 * (dragCoeff / simMass) * midRho * midSpd * midSpd)
                        : 0.0;
                    double aDragVert = spd > 1.0 ? aDragMid * (vDown / spd) : aDragMid;
                    double effGVert = Math.Max(0.25, simG - aDragVert);
                    double gAlongRetro = simG * (spd > 1.0 ? vDown / spd : 1.0);
                    double effGRetro = Math.Max(0.25, gAlongRetro - aDragMid);

                    double stepTwr = (thrustForPlan > 0.01 && simMass > 0.05) ? (thrustForPlan / (simMass * simG)) : 2.5;
                    double stepPlanThr = stepTwr < 2.2 ? Math.Max(nominalThrottle, 0.88) : planThrottle;
                    double thrustNom = thrustForPlan * stepPlanThr;
                    double mdotNom = mdotForPlan * stepPlanThr;

                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - touchdownSpeed), touchdownSpeed, effGVert,
                        simMass, minFinalMass, thrustNom * expectedHoverslamCos,
                        mdotNom, maxCurveDecel,
                        out double dVertSim, out _, out _);

                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, spd - touchdownSpeed), touchdownSpeed, effGRetro,
                        simMass, minFinalMass, thrustNom,
                        mdotNom, maxCurveDecel,
                        out double dDiagAlongSim, out _, out _);
                    double dDiagVertSim = spd > 1.0 ? dDiagAlongSim * (vDown / spd) : dDiagAlongSim;

                    double reqAlt = Math.Max(dVertSim, dDiagVertSim) * AutoLandTuning.BurnIgnitionSafetyMargin +
                                    vDown * (AutoLandTuning.IgnitionResponseSeconds + spoolSeconds) +
                                    adaptiveIgnBufferAlt +
                                    adaptiveFlareAlt;

                    if (simAGL <= reqAlt)
                    {
                        if (hasPrev && prevAGL > prevReqAlt)
                        {
                            double gapPrev = prevAGL - prevReqAlt;
                            double gapCur = simAGL - reqAlt;
                            double denom = gapPrev - gapCur;
                            double frac = denom > 1e-6 ? Math.Max(0.0, Math.Min(1.0, gapPrev / denom)) : 0.5;
                            simIgnitionAlt = prevAGL + (simAGL - prevAGL) * frac;
                            simTimeToIgnition = prevT + (t - prevT) * frac;
                            simSpeedAtIgnition = prevSpd + (spd - prevSpd) * frac;
                        }
                        else
                        {
                            simIgnitionAlt = reqAlt;
                            simTimeToIgnition = t;
                            simSpeedAtIgnition = spd;
                        }

                        simIgnitionAlt = Math.Min(simIgnitionAlt, maxAtmoIgnitionAgl);
                        return;
                    }

                    prevAGL = simAGL;
                    prevReqAlt = reqAlt;
                    prevT = t;
                    prevSpd = spd;
                    hasPrev = true;
                }
                else
                {
                    hasPrev = false;
                }

                if (simAGL <= 0.1 && vV < 0.0)
                    break;

                double dt;
                if (vV > 0.0)
                    dt = alt > atmoHeight ? 1.5 : 0.75;
                else if (alt > atmoHeight)
                    dt = 1.0;
                else if (alt > atmoHeight * 0.45)
                    dt = 0.5;
                else if (simAGL > 4000.0)
                    dt = 0.25;
                else
                    dt = 0.12;

                double invR3 = 1.0 / (r2 * r);
                double ax1 = -mu * px * invR3;
                double ay1 = -mu * py * invR3;
                if (alt < atmoHeight && dragCoeff > 0.0)
                {
                    double density1 = planet.GetAtmosphericDensity(Math.Max(0.0, alt));
                    if (density1 > 1e-9)
                    {
                        double drag1 = (dragCoeff / simMass) * density1 * spd;
                        ax1 -= drag1 * vx;
                        ay1 -= drag1 * vy;
                    }
                }

                double mpx = px + 0.5 * dt * vx;
                double mpy = py + 0.5 * dt * vy;
                double mvx = vx + 0.5 * dt * ax1;
                double mvy = vy + 0.5 * dt * ay1;
                double mr2 = mpx * mpx + mpy * mpy;
                double mr = Math.Sqrt(mr2);
                double malt = mr - planetRadius;
                double mspd = Math.Sqrt(mvx * mvx + mvy * mvy);
                double invMr3 = mr > 1.0 ? (1.0 / (mr2 * mr)) : invR3;
                double ax2 = -mu * mpx * invMr3;
                double ay2 = -mu * mpy * invMr3;
                if (malt < atmoHeight && dragCoeff > 0.0)
                {
                    double density2 = planet.GetAtmosphericDensity(Math.Max(0.0, malt));
                    if (density2 > 1e-9)
                    {
                        double drag2 = (dragCoeff / simMass) * density2 * mspd;
                        ax2 -= drag2 * mvx;
                        ay2 -= drag2 * mvy;
                    }
                }

                px += mvx * dt;
                py += mvy * dt;
                vx += ax2 * dt;
                vy += ay2 * dt;
                t += dt;
            }

            simIgnitionAlt = Math.Min(vacuumBurnTriggerAlt, maxAtmoIgnitionAgl);
            simTimeToIgnition = t;
            simSpeedAtIgnition = Math.Sqrt(vx * vx + vy * vy);
        }
    }
}
