using System;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        double landCatchLastTowerTopAGL = 0.0;

        void ResolveCatchTargetFrame(
            Rocket rocket,
            SFS.WorldBase.Planet planet,
            Double2 rocketPos,
            double planetRadius,
            out double liveTargetAngleRad,
            out double groundTerrainHeight,
            out double targetHoverBottomAGL,
            out double resolvedArmAlt,
            out bool towerFound,
            out bool isLinked,
            out float towerCatchBoxRadius)
        {
            Rocket previousTower = landCatchLinkedTowerRocket;
            liveTargetAngleRad = landCatchBaseAngleRad - (landCatchOffsetX / Math.Max(1.0, planetRadius));
            groundTerrainHeight = landCatchBaseTerrainHeight;
            targetHoverBottomAGL = Math.Max(1.5, landCatchHeightParam);
            resolvedArmAlt = targetHoverBottomAGL;
            towerFound = false;
            isLinked = false;
            towerCatchBoxRadius = 2.5f;
            landCatchLinkedTowerRocket = null;

            double rocketPinHeight = Math.Max(4.0, cachedRocketHeight * 0.89);

            if (landCatchUseTowerLink &&
                MechazillaCatchCoordinator.TryGetCatchAnchor(planet, rocketPos, out MechazillaCatchCoordinator.TowerAnchorState anchor))
            {
                liveTargetAngleRad = anchor.TargetAngleRad - (landCatchOffsetX / Math.Max(1.0, planetRadius));
                groundTerrainHeight = anchor.TerrainHeight;
                resolvedArmAlt = anchor.ArmAltAboveTerrain;
                double rawHoverBottom = (resolvedArmAlt - rocketPinHeight) + landCatchHeightParam;
                targetHoverBottomAGL = Math.Max(1.0, rawHoverBottom);
                towerFound = true;
                isLinked = true;
                towerCatchBoxRadius = anchor.CatchBoxRadius > 0.2f ? anchor.CatchBoxRadius : 2.5f;
                landCatchLinkedTowerRocket = anchor.TowerRocket;
                landCatchLastTowerTopAGL = resolvedArmAlt;
            }
            else if (landCatchUseTowerLink &&
                     MechazillaCatchCoordinator.TryFindNearbyStaticTower(rocket, planet, landCatchBaseAngleRad, planetRadius, out Rocket staticTower, out double towerTopAGL))
            {
                // Keep horizontal target centered on Launchpad (+ Calib X) so static tower body is not struck.
                liveTargetAngleRad = landCatchBaseAngleRad - (landCatchOffsetX / Math.Max(1.0, planetRadius));
                groundTerrainHeight = landCatchBaseTerrainHeight;
                double estArmAGL = towerTopAGL * 0.90;
                resolvedArmAlt = estArmAGL;
                double rawHoverBottom = (estArmAGL - rocketPinHeight) + landCatchHeightParam;
                targetHoverBottomAGL = Math.Max(1.5, rawHoverBottom);
                towerFound = true;
                isLinked = false;
                towerCatchBoxRadius = 2.5f;
                landCatchLinkedTowerRocket = staticTower;
                landCatchLastTowerTopAGL = towerTopAGL;
            }
            else if (landCatchUseTowerLink &&
                     previousTower != null &&
                     previousTower != rocket &&
                     previousTower.location != null &&
                     planet != null &&
                     previousTower.location.Value.planet == planet)
            {
                Double2 prevPos = (previousTower.physics != null && previousTower.physics.PhysicsMode && WorldView.main != null && previousTower.rb2d != null)
                    ? WorldView.ToGlobalPosition(previousTower.rb2d.worldCenterOfMass)
                    : previousTower.location.Value.position;
                double safeRadius = Math.Max(1.0, planetRadius);
                double prevDistToRocket = (prevPos - rocketPos).magnitude;
                double prevHorizToPad = Math.Abs(SfsReflectionHelper.WrapAngleRadians(Math.Atan2(prevPos.y, prevPos.x) - landCatchBaseAngleRad)) * safeRadius;
                if (prevPos.magnitude > 1.0 && (prevDistToRocket <= 500.0 || prevHorizToPad <= 500.0))
                {
                    double preservedTopAGL = MechazillaCatchCoordinator.ComputeStaticTowerTopAGL(previousTower, planet, safeRadius);
                    liveTargetAngleRad = landCatchBaseAngleRad - (landCatchOffsetX / safeRadius);
                    groundTerrainHeight = landCatchBaseTerrainHeight;
                    double estArmAGL = preservedTopAGL * 0.90;
                    resolvedArmAlt = estArmAGL;
                    double rawHoverBottom = (estArmAGL - rocketPinHeight) + landCatchHeightParam;
                    targetHoverBottomAGL = Math.Max(1.5, rawHoverBottom);
                    towerFound = true;
                    isLinked = false;
                    towerCatchBoxRadius = 2.5f;
                    landCatchLinkedTowerRocket = previousTower;
                    landCatchLastTowerTopAGL = preservedTopAGL;
                }
            }

            if (!towerFound)
                landCatchLastTowerTopAGL = 0.0;

            landTargetAngleRad = liveTargetAngleRad;
            landTargetTerrainHeight = groundTerrainHeight;
        }

        float ComputeCatchHoverGateThrottle(
            double vV,
            double vTargetVert,
            double aCurveFeedForward,
            double g,
            double effectiveMaxAccel,
            float currentPitch,
            float cmdPitch,
            float fdt,
            bool allowHoverHold)
        {
            if (effectiveMaxAccel <= 0.01)
            {
                landSmoothedThrottle = 0f;
                landVertDerivSeeded = false;
                return 0f;
            }

            float pitchAbs = Mathf.Abs(currentPitch);
            float attErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
            double hardAscentCut = allowHoverHold ? Math.Max(2.5, vTargetVert + 1.2) : 0.35;
            if (pitchAbs > 60.0f || attErr > 60.0f || vV > hardAscentCut)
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
            double kP = vErr > 1.5 ? 2.15 : 1.85;
            double kD = vErr > 1.5 ? 0.35 : 0.32;
            double desiredVertAccel = aFf + kP * vErr + kD * landFilteredVertErrDot;

            if (!allowHoverHold && vV > -0.6)
                desiredVertAccel = Math.Min(desiredVertAccel, g * 0.55);
            else if (allowHoverHold && vV > Math.Max(0.3, vTargetVert + 0.5))
                desiredVertAccel = Math.Min(desiredVertAccel, g * 0.65);

            double cosTilt = Math.Max(0.45, Math.Cos(pitchAbs * Math.PI / 180.0));
            float rawThr = desiredVertAccel <= 0.0
                ? 0f
                : Mathf.Clamp01((float)(desiredVertAccel / (cosTilt * effectiveMaxAccel)));

            float throttleSlewMult = Math.Abs(vErr) < 4.0 ? 1.20f : 1.50f;
            landSmoothedThrottle = Mathf.MoveTowards(
                landSmoothedThrottle,
                rawThr,
                AutoLandTuning.ThrottleSlewPerSec * throttleSlewMult * fdt);
            return landSmoothedThrottle;
        }

        void CompleteMechazillaCatch(
            Rocket rocket,
            bool isStarship,
            double trueAGL,
            double catchAGL,
            double xErrToPad,
            float currentPitch,
            bool linkedToTower)
        {
            double endedPadErr = xErrToPad;
            string tag = isStarship ? "StarshipCatch" : "SuperHeavyCatch";
            Rocket towerToClamp = landCatchLinkedTowerRocket;
            string towerName = towerToClamp != null
                ? (!string.IsNullOrEmpty(towerToClamp.rocketName) ? towerToClamp.rocketName : towerToClamp.name)
                : "Pad";

            SetRocketThrottle(rocket, 0f);
            if (rocket != null && rocket.throttle != null)
            {
                rocket.throttle.throttlePercent.Value = 0f;
                rocket.throttle.throttleOn.Value = false;
            }

            if (towerToClamp != null && rocket != null)
            {
                MechazillaCatchClamp.EngageClamp(rocket, towerToClamp);
                MechazillaCatchCoordinator.RequestCatchClose(towerToClamp);
            }

            ResetAutoLandState();
            landCompleted = true;
            currentSteering = SteeringMode.Manual;
            currentTurnOutput = 0f;
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            bool clampedNow = towerToClamp != null && MechazillaCatchClamp.TryGetActiveClamp(rocket, out _);
            CurrentDetailText = clampedNow
                ? "CAUGHT & CLAMPED!"
                : $"CAUGHT | AGL:{trueAGL:F1}m | Pad:{endedPadErr:F2}m";
            Debug.Log($"[SFSFlightProgram][{tag}] CAUGHT & CLAMPED! | AGL={trueAGL:F1}m | CatchAGL={catchAGL:F1}m | Pad={endedPadErr:F2}m | Tilt={currentPitch:F1}° | Tower={towerName} (clamped={clampedNow}, linked={linkedToTower})");
            FlightMonitorUI.RefreshDisplay();
            string nameLabel = isStarship ? "Starship" : "Super Heavy";
            MsgDrawer.main?.Log(Localization.T(
                $"{nameLabel} tertangkap & terjepit Mechazilla! (Pad:{endedPadErr:F1}m)",
                $"{nameLabel} caught & clamped by Mechazilla! (Pad:{endedPadErr:F1}m)"));
        }

        void StepMechazillaCatchTerminal(
            Rocket rocket,
            bool isStarship,
            double trueAGL,
            double catchAGL,
            double catchTerminalAlt,
            double xErrToPad,
            double vX,
            double vY,
            double vV,
            double vDown,
            double g,
            double effectiveMaxAccel,
            double totalSpeed,
            double aDragVertTerm,
            float currentPitch,
            Vector2 thrustAxis,
            Vector2 localUp,
            float fdt,
            bool linkedToTower,
            float towerCatchBoxRadius)
        {
            autoLandBurnActive = true;
            autoLandHighAuthSteering = true;

            double boxR = Math.Max(2.2, (double)towerCatchBoxRadius);
            bool insideSignalZone = catchAGL <= 2.5 &&
                                    catchAGL >= -3.0 &&
                                    Math.Abs(xErrToPad) <= boxR &&
                                    Math.Abs(vX) <= 1.2 &&
                                    Math.Abs(vV) <= 2.5 &&
                                    Mathf.Abs(currentPitch) <= 6.0f;
            if (insideSignalZone && !landCatchSignalSent && landCatchLinkedTowerRocket != null)
            {
                MechazillaCatchCoordinator.RequestCatchClose(landCatchLinkedTowerRocket);
                landCatchSignalSent = true;
            }

            bool inCaptureBox = catchAGL <= 1.2 &&
                                catchAGL >= -2.5 &&
                                Math.Abs(xErrToPad) <= 2.5 &&
                                Math.Abs(vV) <= 1.25 &&
                                Math.Abs(vX) <= 1.0 &&
                                Mathf.Abs(currentPitch) <= 6.0f;
            if (inCaptureBox)
                landCatchCaptureStableTimer += fdt;
            else
                landCatchCaptureStableTimer = Math.Max(0f, landCatchCaptureStableTimer - fdt * 2f);

            bool fastLowCapture = catchAGL <= 0.20 &&
                                  catchAGL >= -2.5 &&
                                  Math.Abs(xErrToPad) <= 2.5 &&
                                  Math.Abs(vV) <= Math.Max(1.4, (double)landCatchDescentSpeed + 0.5) &&
                                  Math.Abs(vX) <= 1.2 &&
                                  Mathf.Abs(currentPitch) <= 6.0f;

            if (landCatchCaptureStableTimer >= 0.35f || fastLowCapture)
            {
                if (!landCatchSignalSent && landCatchLinkedTowerRocket != null)
                {
                    MechazillaCatchCoordinator.RequestCatchClose(landCatchLinkedTowerRocket);
                    landCatchSignalSent = true;
                }
                CompleteMechazillaCatch(rocket, isStarship, trueAGL, catchAGL, xErrToPad, currentPitch, linkedToTower);
                return;
            }

            bool inHoverGateBand = catchAGL <= 16.0 && catchAGL > 4.0;
            if (inHoverGateBand &&
                !landCatchHoverGateActive &&
                landCatchHoverGateTimer < 6.0f &&
                (Math.Abs(xErrToPad) > 1.2 || Math.Abs(vX) > 0.6 || Mathf.Abs(currentPitch) > 3.0f))
            {
                landCatchHoverGateActive = true;
            }

            if (landCatchHoverGateActive)
            {
                bool alignedNow = Math.Abs(xErrToPad) <= 0.7 &&
                                  Math.Abs(vX) <= 0.35 &&
                                  Mathf.Abs(currentPitch) <= 2.0f;
                if (alignedNow || landCatchHoverGateTimer >= 6.0f || catchAGL <= 4.0)
                {
                    landCatchHoverGateActive = false;
                }
                else
                {
                    landCatchHoverGateTimer += fdt;
                }
            }

            double cosHoverTilt = Math.Max(0.75, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double aThrustVert = Math.Max(g, effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosHoverTilt);
            double effCatchAgl = Math.Max(1.0, catchAGL);
            double descentSpd = Math.Max(0.5, Math.Min((double)landCatchDescentSpeed, 1.8));
            double reqVertAccelTerm = Math.Max(0.0, (vDown * vDown - descentSpd * descentSpd) / (2.0 * effCatchAgl) + g - 0.25 * aDragVertTerm);
            bool vertEmergencyTerm = effectiveMaxAccel > 0.01 &&
                                     catchAGL > 1.0 &&
                                     vDown > descentSpd + 2.5 &&
                                     reqVertAccelTerm >= 0.72 * effectiveMaxAccel;

            float termPhiMax;
            double axTermCmd;
            double vTargetVert;
            bool allowHoverHold;
            double ffCurve = 0.0;
            string subStageTag;

            if (landCatchHoverGateActive)
            {
                subStageTag = "HoverGate";
                allowHoverHold = true;
                termPhiMax = 4.5f;
                vTargetVert = Math.Max(-2.0, Math.Min(1.5, (12.0 - catchAGL) * 0.65));
                double vxTargetGate = Math.Max(-2.5, Math.Min(2.5, xErrToPad * 0.55));
                axTermCmd = 1.05 * (vxTargetGate - vX) - 0.16 * landFilteredVhDot;
            }
            else if (catchAGL > 14.0)
            {
                subStageTag = "CatchAlign";
                allowHoverHold = false;
                float tAlign = SmoothStep01(14.0f, (float)Math.Max(20.0, catchTerminalAlt), (float)catchAGL);
                termPhiMax = Mathf.Lerp(4.0f, 12.0f, tAlign);
                if (Math.Abs(vX) > 8.0)
                    termPhiMax = Mathf.Max(termPhiMax, Mathf.Lerp(4.0f, 16.0f, tAlign));

                vTargetVert = -Mathf.Lerp(3.0f, 14.0f, tAlign);
                ffCurve = Math.Max(0.0, (14.0 * 14.0 - 3.0 * 3.0) / (2.0 * Math.Max(8.0, catchTerminalAlt - 14.0)));

                double tGoTerm = Math.Max(1.6, (2.0 * (catchAGL - 12.0)) / Math.Max(Math.Abs(vY), 3.0));
                if (Math.Abs(vX) > 7.5)
                {
                    axTermCmd = -1.25 * vX - 0.16 * landFilteredVhDot;
                }
                else
                {
                    double vxMax = Math.Min(6.5, Math.Max(1.2, (catchAGL - 12.0) * 0.16));
                    double vxTgt = Math.Max(-vxMax, Math.Min(vxMax, xErrToPad / Math.Max(0.6 * tGoTerm, 2.2)));
                    axTermCmd = 0.90 * (vxTgt - vX) - 0.14 * landFilteredVhDot;
                }
            }
            else
            {
                subStageTag = "FinalCatch";
                allowHoverHold = true;
                termPhiMax = 2.8f;
                vTargetVert = catchAGL < 2.5 ? -0.55 : -descentSpd;
                double vxTargetFinal = Math.Max(-1.4, Math.Min(1.4, xErrToPad * 0.45));
                axTermCmd = 1.10 * (vxTargetFinal - vX) - 0.18 * landFilteredVhDot;
            }

            if (vertEmergencyTerm)
            {
                double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccelTerm / Math.Max(0.1, effectiveMaxAccel) - 0.72) / 0.28));
                termPhiMax = Math.Min(termPhiMax, Mathf.Lerp(termPhiMax, 0f, (float)urgFrac));
            }

            float cmdPitch = 0f;
            if (termPhiMax > 0.1f && !(Math.Abs(vX) < 0.08 && Math.Abs(xErrToPad) < 0.25))
            {
                cmdPitch = Mathf.Clamp((float)(Math.Atan2(axTermCmd, aThrustVert) * (180.0 / Math.PI)), -termPhiMax, termPhiMax);
            }

            if (!landBurnPitchInit)
            {
                targetFixedPitch = currentPitch;
                landStarshipPitchSlewVel = 0f;
                landBurnPitchInit = true;
            }

            currentSteering = SteeringMode.FixedPitch;
            float termUprightDot = Vector2.Dot(thrustAxis, localUp);
            if (isStarship)
            {
                float smoothT = catchAGL < 16.0 ? 0.24f : 0.30f;
                targetFixedPitch = Mathf.DeltaAngle(
                    0f,
                    Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, smoothT, 20f, fdt));
            }
            else
            {
                targetFixedPitch = termUprightDot < 0.25f
                    ? cmdPitch
                    : Mathf.MoveTowardsAngle(targetFixedPitch, cmdPitch, AutoLandTuning.PitchSlewDegPerSec * 1.5f * fdt);
            }

            float termAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
            bool termAttitudeUnsafe = termUprightDot < 0.30f || (!vertEmergencyTerm && termAttErr > 45.0f) || effectiveMaxAccel <= 0.01;
            ManageAutoLandEntryRcs(rocket, termAttErr, true, termAttitudeUnsafe || vertEmergencyTerm || Mathf.Abs(currentPitch) > 3f || Math.Abs(xErrToPad) > 0.5);

            float appliedThrottle;
            if (termAttitudeUnsafe)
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
                appliedThrottle = ComputeCatchHoverGateThrottle(
                    vV, vTargetVert, ffCurve, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt, allowHoverHold);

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
            }
            SetRocketThrottle(rocket, appliedThrottle);

            if (CanUpdateDetailText())
            {
                string tgtTag = linkedToTower ? "Tower" : "Pad";
                CurrentDetailText = $"{subStageTag} [{tgtTag}] | cAGL:{catchAGL:F1}m | Err:{xErrToPad:F1}m | V:{vY:F1} H:{vX:F1} | P:{currentPitch:F1}°";
            }
        }

        void StepSuperHeavyCatchUpdate(Rocket rocket)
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
            ResolveCatchTargetFrame(
                rocket, planet, pos, planetRadius,
                out _, out double groundSurfH, out double targetHoverBottomAGL, out _, out _, out _, out _);

            double altSeaLevel = r - planetRadius;
            double angleRad = Math.Atan2(pos.y, pos.x);
            double surfH = planet != null ? SfsReflectionHelper.GetTerrainHeightAtAngle(planet, angleRad) : groundSurfH;
            double approxAGL = Math.Max(0.0, altSeaLevel - surfH - 4.0);
            double approxCatchAGL = Math.Max(0.0, approxAGL - targetHoverBottomAGL);
            double simTargetHeight = groundSurfH + targetHoverBottomAGL;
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
            double simIgnitionTime = vDown > 1.0 ? Math.Max(0.0, (approxCatchAGL - vacEstBurnAlt) / vDown) : double.PositiveInfinity;
            if (hasAtmo && planet != null)
            {
                double warpNominalThr = AutoLandTuning.NominalBurnThrottle;
                double warpThrust = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : estDecel * liveMass;
                double warpMdot = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
                double maxWarpDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);
                double spoolSec = 0.5 / AutoLandTuning.ThrottleSlewPerSec;
                ComputeAtmosphericHoverslamTriggerAlt(
                    planet, pos, vel, planetRadius, simTargetHeight, 4.0,
                    liveMass, minSimMass, dragFactor,
                    hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                    warpThrust, warpMdot, warpNominalThr, maxWarpDecel,
                    Math.Max(2.0, (double)landCatchDescentSpeed + 1.0), spoolSec + 1.5,
                    AutoLandTuning.IgnitionAltitudeBufferMeters, AutoLandTuning.FlareAltitudeMeters,
                    vacEstBurnAlt,
                    out estBurnAlt, out simIgnitionTime, out _);
            }

            EvaluateReentryLookahead(planet, pos, vel, g, out float liveTemp, out float lookaheadAeroTemp, out float minHeatVel, dragFactor, liveMass);
            ReadRocketThermalState(rocket, out float maxPartTemp, out float maxPartHeatRatio);

            PredictBallisticImpact(
                planet, pos, vel, planetRadius, simTargetHeight,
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
                double tBurn = hasAtmo ? Math.Max(0.0, simIgnitionTime) : (approxCatchAGL - estBurnAlt) / (-vV);
                timeToNextBurn = Math.Min(timeToNextBurn, tBurn);
            }

            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            double warpDropLead = Math.Max(5.0, Math.Min(24.0, EstimateFlipTimeSeconds(90.0, effAngAccelDeg, effMaxRateDeg) + 2.0));
            bool enteringAtmoSoon = hasAtmo && vV < -1.0 &&
                                    altSeaLevel <= atmoHeight + Math.Max(2000.0, Math.Min(12000.0, (-vV) * warpDropLead));
            bool approachingBurn = thermalUrgent ||
                                   enteringAtmoSoon ||
                                   timeToNextBurn <= warpDropLead ||
                                   approxCatchAGL <= estBurnAlt + 50.0;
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

        void StepSuperHeavyCatchPhysics(Rocket rocket)
        {
            if (landPhase != LandingPhase.Coast && landPhase != LandingPhase.Glide)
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

            double comAboveRef = Math.Abs(signedDistToTarget) < 60.0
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

            double maxSuccessSpeed = Math.Max((double)landCatchDescentSpeed * 2.5, 6.0);
            const float failImpactTiltDeg = 20.0f;

            if (activeMaxAccel <= 0.01 && !hasDisabledEngines &&
                (activeEngineCount == 0 ? GetRocketFuelPercent(rocket, false) <= 0.05f : GetRocketFuelPercent(rocket, true) <= 0.05f))
            {
                landAbortedByFailure = !(IsRocketOnSurface(rocket) && Mathf.Abs(currentPitch) <= failImpactTiltDeg && totalSpeed <= maxSuccessSpeed);
                AbortAutoLandCutoff(
                    rocket,
                    "Fuel Empty Cutoff | Thr: 0%",
                    Localization.T("SuperHeavy Catch: Bahan bakar habis.", "SuperHeavy Catch: Out of fuel."));
                return;
            }

            double effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            ComputeAdaptivePhaseAltitudes(
                twr, g, vDown, effAngAccelDeg, effMaxRateDeg,
                out double adaptiveFlareAlt, out double adaptiveStrictVertAlt, out double adaptiveTerminalAlt,
                out _, out _, out double adaptiveIgnBufferAlt,
                out _, out _, out _);

            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;

            if (landPhase != LandingPhase.BoostbackBurn)
            {
                bool nearGroundAgl = trueAGL <= 3.0;
                bool groundFail = nearGroundAgl && ((onSurface || trueAGL <= 0.6) && Mathf.Abs(currentPitch) > failImpactTiltDeg);
                bool rollover = nearGroundAgl && trueAGL < 1.2 && (onSurface || Math.Abs(vV) < 2.0) && Mathf.Abs(currentPitch) > 65f;
                if (groundFail || rollover)
                {
                    landAbortedByFailure = true;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Catch Abort | AGL:{trueAGL:F1}m Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"SuperHeavy Catch GAGAL: Menyentuh permukaan miring ({Mathf.Abs(currentPitch):0.#}°)!",
                            $"SuperHeavy Catch FAILED: Ground impact ({Mathf.Abs(currentPitch):0.#}°)!"));
                    return;
                }

                if (onWater && trueAGL <= 12.0)
                {
                    landAbortedByFailure = Mathf.Abs(currentPitch) > failImpactTiltDeg || totalSpeed > maxSuccessSpeed * 1.5;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Splashdown | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"SuperHeavy Catch GAGAL: Terjatuh ke air ({totalSpeed:0.#} m/s)!",
                            $"SuperHeavy Catch FAILED: Water splashdown ({totalSpeed:0.#} m/s)!"));
                    return;
                }
            }

            if (activeMaxAccel <= 0.01 && !landWarnedNoThrust)
            {
                landWarnedNoThrust = true;
                MsgDrawer.main.Log(Localization.T(
                    hasDisabledEngines ? "SuperHeavy Catch: Tidak ada mesin aktif!" : "SuperHeavy Catch: Mesin/BB habis!",
                    hasDisabledEngines ? "SuperHeavy Catch: No active engine enabled!" : "SuperHeavy Catch: No active engine or fuel!"));
            }

            float twrBlend = Mathf.Clamp01((float)((twr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;
            double triggerNominalThrottle = twr < 2.2 ? Math.Max(nominalThrottle, 0.85) : nominalThrottle;

            const double expectedHoverslamCos = 0.906;
            double liveCosTilt = Math.Max(0.65, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double planCos = Math.Min(expectedHoverslamCos, liveCosTilt);
            double accelForPlan = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double thrustForPlan = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : accelForPlan * liveMass;
            double mdotForPlan = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
            double minFinalMass = Math.Max(0.05, liveMass - Math.Max(0.0, availableFuelMass));
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);
            double curveTargetEntryVert = 3.0;

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - curveTargetEntryVert), curveTargetEntryVert, g,
                liveMass, minFinalMass, thrustForPlan * triggerNominalThrottle * planCos,
                mdotForPlan * triggerNominalThrottle, maxCurveDecel,
                out double dVert, out _, out _);

            double gAlongRetro = g * (totalSpeed > 1.0 ? vDown / totalSpeed : 1.0);
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, totalSpeed - curveTargetEntryVert), curveTargetEntryVert, gAlongRetro,
                liveMass, minFinalMass, thrustForPlan * triggerNominalThrottle,
                mdotForPlan * triggerNominalThrottle, maxCurveDecel,
                out double dDiagAlongPath, out _, out _);
            double dDiagVert = totalSpeed > 1.0 ? dDiagAlongPath * (vDown / totalSpeed) : dDiagAlongPath;

            double curvePlanThrottle = twr < 2.2 ? Math.Max(nominalThrottle, 0.85) : nominalThrottle;
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - curveTargetEntryVert), curveTargetEntryVert, g,
                liveMass, minFinalMass, thrustForPlan * curvePlanThrottle * expectedHoverslamCos,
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
                float burnTriggerInterval = (landLastBurnTriggerTime > -900f && effCatchAGL < landCachedBurnTriggerAlt * 1.6)
                    ? 0.08f
                    : 0.25f;
                bool needBurnTriggerRecompute = !landPhaseInitialized ||
                                                landLastBurnTriggerTime < -900f ||
                                                (Time.unscaledTime - landLastBurnTriggerTime) >= burnTriggerInterval;
                if (needBurnTriggerRecompute)
                {
                    double simGroundSurf = Math.Abs(signedDistToTarget) < 60.0
                        ? Math.Min(surfaceHeight, targetSurfHeight) + targetHoverBottomAGL
                        : simTargetHeight;
                    ComputeAtmosphericHoverslamTriggerAlt(
                        planet, pos, vel, planetRadius, simGroundSurf, lowestOffset,
                        liveMass, minFinalMass, effectiveDragFactor,
                        hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                        thrustForPlan, mdotForPlan, triggerNominalThrottle, maxCurveDecel,
                        curveTargetEntryVert, spoolSeconds + straightenReserveSec, adaptiveIgnBufferAlt, adaptiveFlareAlt,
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
                planet, hasAtmo, atmoHeight, simTargetHeight, effCatchAGL, totalSpeed, g, minHeatVel,
                effectiveDragFactor, liveMass, availableFuelMass, thrustForPlan, mdotForPlan,
                effectiveExhaustVel, nominalThrottle, currentFuelPct,
                out double requiredLandingFuelMass, out float reserveFuelPct, out bool hasValidMassIsp, out bool isInfiniteFuel);
            bool hasFuelForBoostback = isInfiniteFuel || (hasValidMassIsp
                ? (availableFuelMass > requiredLandingFuelMass * 1.05)
                : (currentFuelPct > reserveFuelPct + 1.0f));

            bool impactHitsSurface = true;
            double impactAngleRad = rocketAngleRad;
            double predictedError = signedDistToTarget;
            double predictedTimeToImpact = vDown > 1.0 ? effCatchAGL / vDown : 30.0;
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
                    impactHitsSurface = PredictBallisticImpact(
                        planet, pos, vel, planetRadius, simTargetHeight,
                        liveMass, minFinalMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                        false, activeMaxThrustForce, activeMaxMassFlow, burnTriggerAlt, -1.0,
                        out impactAngleRad, out predictedTimeToImpact, out _, out _,
                        evaluateHeat: false);

                    if (!impactHitsSurface && pe <= 2000.0)
                    {
                        impactHitsSurface = PredictBallisticImpact(
                            planet, pos, vel, planetRadius, simTargetHeight,
                            liveMass, minFinalMass, effectiveDragFactor, hasAtmo, atmoHeight, minHeatVel,
                            false, 0.0, 0.0, burnTriggerAlt, -1.0,
                            out impactAngleRad, out predictedTimeToImpact, out _, out _,
                            evaluateHeat: false);
                    }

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
            double boostbackTargetAngleRad = liveTargetAngleRad;
            double boostbackError = impactHitsSurface
                ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - boostbackTargetAngleRad) * planetRadius
                : signedDistToTarget;
            double catchTerminalAlt = Math.Max(75.0, adaptiveTerminalAlt);

            if (vV > 0.0)
                landHasPassedApoapsis = false;
            else if (vV <= -AutoLandTuning.EntryMinDescentSpeed)
                landHasPassedApoapsis = true;

            if (landPhaseInitialized && landPhase == LandingPhase.EntryBurn)
                landEntryBurnElapsed += fdt;
            else if (landEntryBurnCooldownTimer > 0f)
                landEntryBurnCooldownTimer = Mathf.Max(0f, landEntryBurnCooldownTimer - fdt);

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
                                      effCatchAGL > burnTriggerAlt * 1.05 &&
                                      (altSeaLevel <= atmoHeight * 0.85 ||
                                       (liveAtmoDensity > AutoLandTuning.EntryMinAtmoDensity &&
                                        (liveTemp >= AutoLandTuning.EntryAeroTempStartC || maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC)));

            bool guidedOvershootTrigger = hasAtmo &&
                                          effectiveMaxAccel > 0.01 &&
                                          landHasPassedApoapsis &&
                                          vV < -15.0 &&
                                          altSeaLevel <= atmoHeight * 0.72 &&
                                          effCatchAGL > burnTriggerAlt * 1.15 &&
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
                landBoostbackInitialSign = boostbackError >= 0.0 ? 1.0 : -1.0;

                if (catchAGL <= catchTerminalAlt && vV < 2.0)
                {
                    landPhase = LandingPhase.TerminalAlignment;
                }
                else if (needsEntryBurnNow)
                {
                    EnterEntryBurnPhase(false, "Entry Burn dimulai (proteksi panas atmosfer)!", "Entry Burn ignited (thermal protection)!");
                }
                else if (!blockedByHighAtmo && effCatchAGL <= burnTriggerAlt + 20.0 && vV < -1.0)
                {
                    landPhase = LandingPhase.LandingBurn;
                }
                else if ((!impactHitsSurface && pe > 2000.0) ||
                         (effCatchAGL > boostbackMinAlt &&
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
                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] Init: phase={landPhase} | AGL={trueAGL:0}m | cAGL={catchAGL:0}m | Tower={towerFound}(linked={linkedToTower}) | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmEst={resolvedArmAlt:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
            }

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
                                            effCatchAGL > burnTriggerAlt * 1.05 &&
                                            (maxPartHeatRatio >= AutoLandTuning.EntryPartHeatRatioTrigger ||
                                             maxPartTemp >= AutoLandTuning.EntryPartTempTriggerC);
                    if (emergencyReentry)
                    {
                        SetRocketThrottle(rocket, 0f);
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BoostbackEnd: reason=emergencyEntry | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        EnterEntryBurnPhase(
                            landEntryBurnCount > 0,
                            landEntryBurnCount > 0 ? "Entry Burn aktif kembali (proteksi panas)!" : "Reentry cepat -> Entry Burn darurat!",
                            landEntryBurnCount > 0 ? "Entry Burn re-ignited (thermal protection)!" : "Fast reentry -> Emergency Entry Burn!");
                        break;
                    }

                    bool nearHoverslam = (vV < -15.0 && effCatchAGL <= Math.Max(burnTriggerAlt * 1.15, 380.0)) ||
                                         (vV < -1.0 && effCatchAGL <= Math.Max(burnTriggerAlt * 1.08, 300.0));
                    if (nearHoverslam)
                    {
                        SetRocketThrottle(rocket, 0f);
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BoostbackEnd: reason=nearHoverslam | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        bool allowGlideNear = !hasAtmo ||
                                              (landHasPassedApoapsis &&
                                               vV <= -AutoLandTuning.EntryMinDescentSpeed &&
                                               altSeaLevel <= atmoHeight * 0.45);
                        landPhase = !blockedByHighAtmo && effCatchAGL <= burnTriggerAlt * 1.05
                            ? LandingPhase.LandingBurn
                            : (allowGlideNear ? LandingPhase.Glide : LandingPhase.Coast);
                        if (landPhase == LandingPhase.LandingBurn)
                            Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] LandBurnStart: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00}");
                        nextDetailTextTime = 0f;
                        break;
                    }

                    if (!impactHitsSurface && pe > 2000.0)
                    {
                        currentSteering = SteeringMode.Retrograde;
                        if (Math.Abs(signedDistToTarget) > planetRadius * 0.25)
                        {
                            SetRocketThrottle(rocket, 0f);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Catch Boostback [Orbit] | {SfsReflectionHelper.FormatMeters(Math.Abs(signedDistToTarget))}";
                        }
                        else
                        {
                            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                            float retroErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, retroDeg));
                            SetRocketThrottle(rocket, (retroErr <= AutoLandTuning.BoostbackAlignToleranceDeg && effectiveMaxAccel > 0.01) ? 0.65f : 0f);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Catch Deorbit | Pe:{SfsReflectionHelper.FormatMeters(pe)} | P:{currentPitch:0.#}°";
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
                                planetRadius, simTargetHeight, boostbackTargetAngleRad, signedDistToTarget,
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
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BoostbackEnd: reason={bbReason} | Alt={altSeaLevel:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        SetRocketThrottle(rocket, 0f);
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
                        if (CanUpdateDetailText(true))
                            CurrentDetailText = $"Catch Coast | cAGL:{SfsReflectionHelper.FormatMeters(catchAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}";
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
                    bool alignedForBurn = pitchErr <= AutoLandTuning.BoostbackAlignToleranceDeg && effectiveMaxAccel > 0.01;
                    if (alignedForBurn)
                    {
                        landBoostbackStarted = true;
                        float corrThrottle = Mathf.Clamp((float)(dvMag / AutoLandTuning.BoostbackDvRampSpeed), 0.04f, 1.0f);
                        double singleTickCap = dvMag / Math.Max(0.1, effectiveMaxAccel * fdt * 4.0);
                        corrThrottle = Mathf.Min(corrThrottle, Mathf.Clamp((float)singleTickCap, 0.02f, 1.0f));
                        if (pitchErr > 9f)
                            corrThrottle *= Mathf.Lerp(1f, 0.40f, (pitchErr - 9f) / 6f);
                        SetRocketThrottle(rocket, corrThrottle);
                    }
                    else
                    {
                        SetRocketThrottle(rocket, 0f);
                    }

                    if (CanUpdateDetailText())
                    {
                        string modeTag = alignedForBurn ? "Burn" : "Flip";
                        CurrentDetailText = $"Catch Boostback [{modeTag}] | dV:{dvMag:0.#}m/s | Err:{SfsReflectionHelper.FormatMeters(predictedError)}";
                    }
                    break;
                }

                case LandingPhase.Coast:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }
                    landPostBoostbackTimer += fdt;

                    if (needsEntryBurnNow)
                    {
                        bool isReignition = landEntryBurnCount > 0;
                        bool isGuidedTrigger = !thermalTriggerActive && guidedOvershootTrigger;
                        EnterEntryBurnPhase(
                            isReignition,
                            isReignition
                                ? "Entry Burn aktif kembali (proteksi/koreksi)!"
                                : (isGuidedTrigger
                                    ? "Entry Burn dimulai (koreksi target Mechazilla)!"
                                    : "Entry Burn dimulai (proteksi panas atmosfer)!"),
                            isReignition
                                ? "Entry Burn re-ignited (thermal/guidance)!"
                                : (isGuidedTrigger
                                    ? "Entry Burn ignited (Mechazilla target pull-back)!"
                                    : "Entry Burn ignited (thermal protection)!"));
                        break;
                    }

                    bool enteringBurn = !blockedByHighAtmo &&
                                        ((vV < -1.0 && effCatchAGL <= burnTriggerAlt) || effCatchAGL <= catchTerminalAlt + 10.0);
                    if (enteringBurn)
                    {
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] LandBurnStart: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00}");
                        landPhase = LandingPhase.LandingBurn;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    int maxMcc = Math.Max(AutoLandTuning.MaxMidCourseCorrections, 2);
                    bool coastInMccBand = effCatchAGL > Math.Max(burnTriggerAlt * 1.40, 1800.0) &&
                                          (!hasAtmo || !landHasPassedApoapsis || altSeaLevel <= 35000.0 || altSeaLevel > atmoHeight * 0.90);
                    double coastMccThresh = (hasAtmo && altSeaLevel > atmoHeight * 0.90) ? 450.0 : 250.0;
                    bool allowCoastMcc = landMccCount < maxMcc &&
                                         landPostBoostbackTimer >= AutoLandTuning.PostBoostbackSettleSec &&
                                         effectiveMaxAccel > 0.01 &&
                                         hasFuelForBoostback &&
                                         coastInMccBand &&
                                         Math.Abs(boostbackError) >= coastMccThresh;
                    if (allowCoastMcc)
                    {
                        landMccCount++;
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] MCC #{landMccCount}: cAGL={catchAGL:0}m | Err={boostbackError:0}m | Fuel={currentFuelPct:0.#}%");
                        landPostBoostbackTimer = 0f;
                        landBoostbackInitialSign = boostbackError >= 0.0 ? 1.0 : -1.0;
                        landBoostbackHasSolvedVh = false;
                        landBbSolveCacheValid = false;
                        landBoostbackStarted = false;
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
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] Coast->Glide: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | burnTrigAlt={burnTriggerAlt:0}m");
                        landPhase = LandingPhase.Glide;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    if (CanUpdateDetailText())
                    {
                        float coastTgtPitch = usePureRetro
                            ? (velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f)
                            : preEntryPitch;
                        CurrentDetailText = $"Catch Coast | cAGL:{SfsReflectionHelper.FormatMeters(catchAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0}/{coastTgtPitch:0}°";
                    }
                    break;
                }

                case LandingPhase.EntryBurn:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    if (!blockedByHighAtmo && (effCatchAGL <= burnTriggerAlt * 1.05 || effCatchAGL <= catchTerminalAlt + 10.0))
                    {
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] LandBurnStart: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | burnTrigAlt={burnTriggerAlt:0}m | TWR={twr:0.00}");
                        landEntryBurnCooldownTimer = AutoLandTuning.EntryBurnCooldownSec;
                        landPhase = LandingPhase.LandingBurn;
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
                        SetRocketThrottle(rocket, 0f);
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
                    bool entryAttitudeUnsafe = attErr > 35.0f ||
                                               attErr > AutoLandTuning.EntryBurnAlignToleranceDeg ||
                                               retroDot < 0.5f ||
                                               (vV < -10.0 && uprightDot < 0.0f);
                    ManageAutoLandEntryRcs(rocket, attErr, true, entryAttitudeUnsafe || attErr > 8.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    float thr = (!entryAttitudeUnsafe && effectiveMaxAccel > 0.01)
                        ? ComputeEntryBurnGuidedThrottle(
                            overshootAlongVel, totalSpeed, entryExitSpeed,
                            liveTemp, lookaheadAeroTemp, maxPartTemp, maxPartHeatRatio,
                            landFilteredPartTempRate, thermalSafe, attErr)
                        : 0f;
                    if (entryAttitudeUnsafe)
                    {
                        landSmoothedThrottle = 0f;
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                    }
                    SetRocketThrottle(rocket, thr);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Catch Entry | Spd:{totalSpeed:0}m/s | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0}/{cmdPitch:0}° | Thr:{thr * 100f:0}%";
                    break;
                }

                case LandingPhase.Glide:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    SetRocketThrottle(rocket, 0f);
                    landPostBoostbackTimer += fdt;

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
                                        ((vV < -1.0 && effCatchAGL <= burnTriggerAlt) || effCatchAGL <= catchTerminalAlt + 10.0);
                    if (enteringBurn)
                    {
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] LandBurnStart: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m");
                        landPhase = LandingPhase.LandingBurn;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    int maxMcc = Math.Max(AutoLandTuning.MaxMidCourseCorrections, 2);
                    bool allowGlideMcc = landMccCount < maxMcc &&
                                         landPostBoostbackTimer >= AutoLandTuning.PostBoostbackSettleSec &&
                                         effectiveMaxAccel > 0.01 &&
                                         hasFuelForBoostback &&
                                         maxPartHeatRatio < 0.55f &&
                                         effCatchAGL > Math.Max(burnTriggerAlt * 1.25, 2200.0) &&
                                         (!hasAtmo || altSeaLevel <= atmoHeight * 0.82) &&
                                         Math.Abs(predictedError) >= 350.0;
                    if (allowGlideMcc)
                    {
                        landMccCount++;
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] MCC #{landMccCount}: cAGL={catchAGL:0}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
                        landPostBoostbackTimer = 0f;
                        landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;
                        landBoostbackHasSolvedVh = false;
                        landBbSolveCacheValid = false;
                        landBoostbackStarted = false;
                        landPhase = LandingPhase.BoostbackBurn;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float glideTargetDiagPitch = 0f;
                    if (velF.sqrMagnitude > 9f && vV < -2.0)
                    {
                        float pureRetroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
                        float glideAttPreErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, pureRetroPitch));

                        if (effCatchAGL <= preBurnAlignAlt)
                        {
                            landGlideAoARecovery = false;
                            float glideMaxTilt = 22.0f;
                            if (effCatchAGL <= adaptiveStrictVertAlt)
                            {
                                glideMaxTilt = 0f;
                            }
                            else if (effCatchAGL <= catchTerminalAlt)
                            {
                                float tBand = Mathf.Clamp01((float)((effCatchAGL - adaptiveStrictVertAlt) /
                                                                    Math.Max(1.0, catchTerminalAlt - adaptiveStrictVertAlt)));
                                glideMaxTilt = Mathf.Lerp(0f, 4.0f, tBand);
                            }
                            else if (effCatchAGL <= 400.0)
                            {
                                float zBand = Mathf.Clamp01((float)((effCatchAGL - catchTerminalAlt) / Math.Max(1.0, 400.0 - catchTerminalAlt)));
                                glideMaxTilt = Mathf.Lerp(4.0f, 16.0f, zBand);
                            }
                            currentSteering = SteeringMode.FixedPitch;
                            glideTargetDiagPitch = Mathf.Clamp(pureRetroPitch, -glideMaxTilt, glideMaxTilt);
                            targetFixedPitch = glideTargetDiagPitch;
                        }
                        else if (hasAtmo && IsAtmosphericDragEnabled())
                        {
                            currentSteering = SteeringMode.FixedPitch;
                            glideTargetDiagPitch = ComputeAntiTumbleAeroGlidePitch(
                                velF, localUp, thrustAxis, rocket.rb2d.angularVelocity,
                                predictedError, landFilteredPredErrDot, vH,
                                liveAtmoDensity, totalSpeed, altSeaLevel, atmoHeight, hasAtmo,
                                glideAttPreErr);
                            targetFixedPitch = glideTargetDiagPitch;
                        }
                        else
                        {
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
                        CurrentDetailText = $"Catch Glide | cAGL:{SfsReflectionHelper.FormatMeters(catchAGL)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)} | D:{landDragScaleFactor:0.00} | P:{currentPitch:0}/{glideTargetDiagPitch:0}°";
                    break;
                }

                case LandingPhase.LandingBurn:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    float phiMax;
                    if (effCatchAGL > 600.0)
                    {
                        phiMax = (Math.Abs(vX) > 30.0 || Math.Abs(xErrToPad) > 300.0) ? 38.0f : 30.0f;
                    }
                    else if (effCatchAGL > 200.0)
                    {
                        float hiTilt = Math.Abs(vX) > 25.0 ? 34.0f : 30.0f;
                        phiMax = Mathf.Lerp(16.0f, hiTilt, Mathf.Clamp01((float)((effCatchAGL - 200.0) / 400.0)));
                    }
                    else if (effCatchAGL > catchTerminalAlt)
                    {
                        phiMax = Mathf.Lerp(8.0f, 16.0f, Mathf.Clamp01((float)((effCatchAGL - catchTerminalAlt) / Math.Max(1.0, 200.0 - catchTerminalAlt))));
                    }
                    else
                    {
                        phiMax = 8.0f;
                    }

                    if (twr > 3.0 && effCatchAGL > catchTerminalAlt && effCatchAGL < 2500.0)
                    {
                        double twrTiltScale = Math.Max(0.55, Math.Min(1.0, Math.Sqrt(3.0 / twr)));
                        phiMax = Math.Min(phiMax, (float)Math.Max(14.0, phiMax * twrTiltScale));
                    }

                    double hToPad = Math.Max(5.0, effCatchAGL - adaptiveFlareAlt);
                    double tGo = Math.Max(2.0, (2.0 * hToPad) / Math.Max(vDown + curveTargetEntryVert, 6.0));
                    double axZem = (6.0 * xErrToPad) / (tGo * tGo) - (4.0 * vX) / tGo;
                    double absPadRange = Math.Abs(xErrToPad);
                    double vxPull = effCatchAGL > 400.0
                        ? Math.Sign(xErrToPad) * Math.Min(120.0, absPadRange / Math.Max(tGo, 6.0))
                        : 0.0;
                    double axDampFallback = 0.45 * (vxPull - vX);
                    double zemMaxRange = effCatchAGL > 3000.0
                        ? Math.Max(3500.0, effCatchAGL * 1.15)
                        : Math.Min(3500.0, effCatchAGL * 0.85 + 250.0);
                    double zemBlendEnd = zemMaxRange + (effCatchAGL > 3000.0 ? 1200.0 : 600.0);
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
                    if (xErrToPad * vX < 0.0 && Math.Abs(vX) > 15.0)
                        axHoriz += -0.65 * vX;

                    double safeLatDecel = Math.Max(3.5, Math.Min(10.0, effectiveMaxAccel * 0.20));
                    double maxSafeVx = Math.Sqrt(2.0 * safeLatDecel * Math.Max(0.0, effCatchAGL - catchTerminalAlt * 0.65)) + 7.0;
                    if (effCatchAGL < 1500.0)
                    {
                        if (Math.Abs(vX) > maxSafeVx)
                            axHoriz = -1.35 * vX;
                        else if (Math.Abs(vX) > maxSafeVx * 0.82 && axHoriz * vX > 0.0)
                            axHoriz = 0.0;
                    }
                    double axCmd = axHoriz - 0.10 * landFilteredVhDot;
                    double maxLatAccel = Math.Max(6.0, Math.Min(18.0, effectiveMaxAccel * 0.35));
                    axCmd = Math.Max(-maxLatAccel, Math.Min(maxLatAccel, axCmd));

                    double aDragVertNow = (hasAtmo && liveAtmoDensity > 1e-6 && totalSpeed > 1.0)
                        ? ((effectiveDragFactor / Math.Max(0.1, liveMass)) * liveAtmoDensity * totalSpeed * vDown)
                        : 0.0;
                    double safeAgl = Math.Max(effCatchAGL - 12.0, 1.0);
                    double reqVertAccel = Math.Max(0.0, (vDown * vDown - curveTargetEntryVert * curveTargetEntryVert) / (2.0 * safeAgl) + g - 0.25 * aDragVertNow);
                    double emergTrigFrac = effCatchAGL < 500.0 ? 0.72 : 0.80;
                    bool vertEmergency = effectiveMaxAccel > 0.01 && vDown > curveTargetEntryVert + 2.0 && reqVertAccel >= emergTrigFrac * effectiveMaxAccel;
                    if (vertEmergency)
                    {
                        double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccel / Math.Max(0.1, effectiveMaxAccel) - emergTrigFrac) / Math.Max(0.05, 1.0 - emergTrigFrac)));
                        float emergTiltFloor;
                        if (effCatchAGL > 1500.0)
                            emergTiltFloor = (Math.Abs(vX) > 15.0 || Math.Abs(xErrToPad) > 80.0) ? 20.0f : 12.0f;
                        else if (effCatchAGL > 150.0)
                            emergTiltFloor = reqVertAccel > 1.02 * effectiveMaxAccel ? 8.0f : 16.0f;
                        else
                            emergTiltFloor = Mathf.Lerp(0f, 12.0f, Mathf.Clamp01((float)((effCatchAGL - 40.0) / 110.0)));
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
                    bool realAeroHeatNow = hasAtmo && liveTemp >= 200.0f;
                    bool activelyHeating = realAeroHeatNow && (liveTemp > maxPartTemp + 15.0f || landFilteredPartTempRate > 2.5f);
                    bool extremeHeatEmergency = realAeroHeatNow && maxPartHeatRatio >= 0.62f && totalSpeed >= 270.0;
                    if (!landThermalGuardLatched)
                    {
                        bool canStartGuard = realAeroHeatNow &&
                                             vDown > 60.0 &&
                                             uprightDot > 0.35f &&
                                             effectiveMaxAccel > 0.01 &&
                                             (extremeHeatEmergency ||
                                              (landThermalGuardCooldownTimer <= 0f &&
                                               totalSpeed >= 320.0 &&
                                               ((maxPartHeatRatio >= 0.42f && activelyHeating) ||
                                                (maxPartHeatRatio >= 0.28f && landFilteredPartTempRate >= 12.0f) ||
                                                maxPartHeatRatio >= 0.54f)));
                        if (canStartGuard)
                            landThermalGuardLatched = true;
                    }
                    else
                    {
                        bool shouldStopGuard = !realAeroHeatNow ||
                                               vDown <= 50.0 ||
                                               uprightDot <= 0.25f ||
                                               (!extremeHeatEmergency &&
                                                (totalSpeed <= 245.0 ||
                                                 (!activelyHeating && maxPartHeatRatio <= 0.32f && totalSpeed <= 285.0)));
                        if (shouldStopGuard)
                        {
                            landThermalGuardLatched = false;
                            landThermalGuardCooldownTimer = 5.0f;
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
                    else if (phiMax <= 0.1f || (effCatchAGL <= 12.0 && Math.Abs(vX) < 0.15 && Math.Abs(xErrToPad) < 1.5))
                    {
                        cmdPitch = 0f;
                    }
                    else
                    {
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(axCmd, aThrustVert) * (180.0 / Math.PI)), -phiMax, phiMax);
                    }

                    float retroPitch = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    if (!recoverFlip && thermalGuardActive && maxPartHeatRatio >= 0.50f && effCatchAGL > 1500.0 && velF.sqrMagnitude > 4f)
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
                    float burnPitchSlew = effCatchAGL > 1500.0 ? 22.0f : (vertEmergency ? 36.0f : 28.0f);
                    targetFixedPitch = uprightDot < 0.35f
                        ? cmdPitch
                        : Mathf.DeltaAngle(0f, Mathf.MoveTowardsAngle(targetFixedPitch, cmdPitch, burnPitchSlew * fdt));

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    bool burnAttitudeHardCutoff = uprightDot < 0.35f || burnAttErr > 60.0f || effectiveMaxAccel <= 0.01;
                    bool burnGimbalAssist = !burnAttitudeHardCutoff && !vertEmergency && burnAttErr >= 30.0f;
                    ManageAutoLandEntryRcs(rocket, burnAttErr, true, burnAttitudeHardCutoff || burnGimbalAssist || vertEmergency || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    float appliedThrottle;
                    if (burnAttitudeHardCutoff && !(vertEmergency && uprightDot > 0.35f && effectiveMaxAccel > 0.01))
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
                    else if (burnGimbalAssist)
                    {
                        float gimbalTargetThr = Mathf.Lerp(0.25f, 0.18f, Mathf.Clamp01((burnAttErr - 30.0f) / 30.0f));
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, gimbalTargetThr, AutoLandTuning.ThrottleSlewPerSec * fdt);
                        landVertDerivSeeded = false;
                        appliedThrottle = landSmoothedThrottle;
                    }
                    else
                    {
                        appliedThrottle = ComputeClosedLoopBurnThrottle(
                            effCatchAGL, vV, vDown, currentPitch, cmdPitch,
                            g, effectiveMaxAccel, burnCurveDecel, adaptiveFlareAlt,
                            0.01f, fdt);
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
                        float speedTaper = SmoothStep01(225.0f, 315.0f, (float)totalSpeed);
                        float ratioUrgency = Mathf.Clamp01((maxPartHeatRatio - 0.30f) / 0.28f);
                        float rateUrgency = Mathf.Clamp01((landFilteredPartTempRate - 4.0f) / 14.0f);
                        float targetThermalFloor = Mathf.Lerp(0.35f, 1.0f, Math.Max(ratioUrgency, rateUrgency)) * Math.Max(0.45f, speedTaper);
                        if (extremeHeatEmergency)
                        {
                            appliedThrottle = 1.0f;
                            landSmoothedThrottle = 1.0f;
                        }
                        else if (appliedThrottle < targetThermalFloor)
                        {
                            float smoothFloor = Mathf.MoveTowards(landSmoothedThrottle, targetThermalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.4f * fdt);
                            appliedThrottle = Math.Max(appliedThrottle, smoothFloor);
                            landSmoothedThrottle = Math.Max(landSmoothedThrottle, appliedThrottle);
                        }
                    }

                    if (effCatchAGL > 1800.0 && !vertEmergency && !thermalGuardActive)
                    {
                        if (landBurnEngineLatched)
                        {
                            if (appliedThrottle <= 0.04f)
                            {
                                landBurnEngineLatched = false;
                                appliedThrottle = 0.0f;
                                landSmoothedThrottle = 0.0f;
                            }
                        }
                        else
                        {
                            if (appliedThrottle >= 0.28f)
                            {
                                landBurnEngineLatched = true;
                            }
                            else
                            {
                                appliedThrottle = 0.0f;
                                landSmoothedThrottle = 0.0f;
                            }
                        }
                    }
                    else
                    {
                        landBurnEngineLatched = true;
                    }
                    SetRocketThrottle(rocket, appliedThrottle);

                    if (!landLoggedMid5km && effCatchAGL <= 5000.0)
                    {
                        landLoggedMid5km = true;
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BurnMid: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | Thr={appliedThrottle:0.00}");
                    }
                    if (!landLoggedMid1km && effCatchAGL <= 1000.0)
                    {
                        landLoggedMid1km = true;
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BurnMid: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | Thr={appliedThrottle:0.00}");
                    }

                    if (catchAGL <= catchTerminalAlt)
                    {
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] TerminalStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | TowerTop={landCatchLastTowerTopAGL:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | TWR={twr:0.00}");
                        landPhase = LandingPhase.TerminalAlignment;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Catch Burn | cAGL:{SfsReflectionHelper.FormatMeters(effCatchAGL)} | Pad:{xErrToPad:0}m | H:{vX:0.#} | P:{currentPitch:0}/{cmdPitch:0}°";
                    break;
                }

                case LandingPhase.TerminalAlignment:
                case LandingPhase.TouchdownSettle:
                default:
                {
                    double aDragVertTerm = (hasAtmo && liveAtmoDensity > 1e-6 && totalSpeed > 1.0)
                        ? ((effectiveDragFactor / Math.Max(0.1, liveMass)) * liveAtmoDensity * totalSpeed * vDown)
                        : 0.0;
                    StepMechazillaCatchTerminal(
                        rocket,
                        isStarship: false,
                        trueAGL: trueAGL,
                        catchAGL: catchAGL,
                        catchTerminalAlt: catchTerminalAlt,
                        xErrToPad: xErrToPad,
                        vX: vX,
                        vY: vY,
                        vV: vV,
                        vDown: vDown,
                        g: g,
                        effectiveMaxAccel: effectiveMaxAccel,
                        totalSpeed: totalSpeed,
                        aDragVertTerm: aDragVertTerm,
                        currentPitch: currentPitch,
                        thrustAxis: thrustAxis,
                        localUp: localUp,
                        fdt: fdt,
                        linkedToTower: linkedToTower,
                        towerCatchBoxRadius: towerCatchBoxRadius);
                    break;
                }
            }
        }
    }
}

