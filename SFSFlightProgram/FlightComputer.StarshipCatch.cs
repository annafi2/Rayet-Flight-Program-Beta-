using System;
using System.Collections.Generic;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
#pragma warning disable 0414
        double bellyTrimIntegralDeg = 0.0;
#pragma warning restore 0414
        double smoothedBellyTrimDeg = 0.0;
        float landCatchLastBellyGlideLogTime = -999f;
        float landCatchLastTerminalWatchTime = -999f;
        bool landStarshipLoggedMid350 = false;
        bool landStarshipLoggedMid180 = false;
        bool starshipCatchTowerGeomSynced = false;
        double starshipCatchSyncedArmOffsetM = 0.0;
        double starshipCatchSyncedHoverBotAGL = 0.0;
        double starshipCatchCachedMastMinX = -17.4;
        double starshipCatchCachedMastMaxX = 4.2;
        double starshipCatchCachedArmTipX = 35.0;
        bool starshipCatchHasExactMastBounds = false;
        double starshipCatchLastPoweredDriftM = 0.0;
        double starshipCatchFilteredPredErr = 0.0;
        bool starshipCatchFilteredPredErrSeeded = false;
        double starshipCatchResolvedFlipAltM = 1220.0;
        double starshipCatchTurnIntegral = 0.0;
        bool starshipCatchPhysWarpDropped = false;
        float starshipCatchFailsafeTimer = 0f;
        bool starshipCatchAtmoEntryLogged = false;
        float starshipCatchLastBurnMidLogTime = -999f;

        static double ComputeStarshipStandoffM(double catchAGL)
        {
            if (catchAGL >= 285.0)
                return 22.0;
            if (catchAGL > 100.0)
                return 22.0 * ((catchAGL - 100.0) / 185.0);
            return 0.0;
        }

        static double ComputeStarshipStandoffOffsetM(double catchAGL, double armSideSign)
        {
            return armSideSign * ComputeStarshipStandoffM(catchAGL);
        }

        static void ComputeStarshipDescentProfile(
            double catchAGL,
            double aNetCur,
            out double vDownDes,
            out double aFeed)
        {
            double aEnv = Math.Max(3.0, aNetCur * 0.50);
            const double hLow = 4.0;
            const double hRampTop = 40.0;
            const double v0 = 1.2;
            const double aLow = 0.65;

            double h = Math.Max(0.0, catchAGL);
            double integral = 0.0;

            double seg1 = Math.Min(h, hLow);
            double a1End = aLow * (seg1 / hLow);
            integral += 0.5 * seg1 * a1End;

            if (h <= hLow)
            {
                aFeed = a1End;
                vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
                return;
            }

            double seg2 = Math.Min(h, hRampTop) - hLow;
            double a2End = aLow + (aEnv - aLow) * (seg2 / (hRampTop - hLow));
            integral += seg2 * 0.5 * (aLow + a2End);

            if (h <= hRampTop)
            {
                aFeed = a2End;
                vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
                return;
            }

            double seg3 = h - hRampTop;
            integral += seg3 * aEnv;
            aFeed = aEnv;
            vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
        }

        static float ComputeStarshipLowAltSlidePitch(
            double catchAGL,
            double xErrToPad,
            double vX,
            float currentPitch,
            double g,
            double aThrustVertActual,
            double armSideSign)
        {
            double standoffM = ComputeStarshipStandoffM(catchAGL);
            double xErrToAim = xErrToPad + armSideSign * standoffM;
            double absPad = Math.Abs(xErrToPad);
            if (catchAGL <= 10.0 && absPad < 0.7 && Math.Abs(vX) < 0.35)
                return 0f;

            double aVert = Math.Max(g, aThrustVertActual);
            double aLatActual = aVert * Math.Tan(Math.Max(-0.45, Math.Min(0.45, currentPitch * Math.PI / 180.0)));
            double tLead = catchAGL > 45.0 ? 0.45 : 0.60;
            double vXPred = vX + aLatActual * tLead;
            double xErrPred = xErrToAim - vX * tLead - 0.5 * aLatActual * tLead * tLead;

            double aLatCurve = catchAGL > 95.0 ? 1.65 : 0.85;
            double absErrPred = Math.Abs(xErrPred);
            double vStop = Math.Sqrt(2.0 * aLatCurve * absErrPred);
            double vExpGain = catchAGL > 85.0
                ? 0.35
                : (catchAGL > 45.0 ? (0.22 + (0.35 - 0.22) * ((catchAGL - 45.0) / 40.0)) : 0.22);
            double vExp = vExpGain * absErrPred;
            double vMaxLat = catchAGL > 120.0 ? 17.5 : (catchAGL > 45.0 ? 10.5 : 4.5);
            double vXDes = (absErrPred > 1e-4 ? Math.Sign(xErrPred) : 0.0) * Math.Min(vMaxLat, Math.Min(vStop, vExp));
            double kV = catchAGL > 45.0 ? 0.90 : 0.65;
            double aXCmd = kV * (vXDes - vXPred);

            double distFromRight = -xErrToPad * armSideSign;
            double vTowardMast = -(vX * armSideSign);
            bool mastBrakeActive = false;
            if (vTowardMast > 0.4 && distFromRight > 0.0)
            {
                double dBrake = (vTowardMast * vTowardMast) / (2.0 * 1.75);
                if (dBrake >= Math.Max(0.5, distFromRight - 1.0))
                {
                    mastBrakeActive = true;
                    double aBrakeReq = (vTowardMast * vTowardMast) / (2.0 * Math.Max(0.5, distFromRight - 0.5));
                    if ((aXCmd * armSideSign) < aBrakeReq)
                        aXCmd = armSideSign * aBrakeReq;
                }
            }
            else if (vTowardMast > 0.4 && distFromRight <= 0.0)
            {
                mastBrakeActive = true;
                double aPushOut = 1.5 + vTowardMast * 1.1;
                if ((aXCmd * armSideSign) < aPushOut)
                    aXCmd = armSideSign * aPushOut;
            }

            float rawPitch = (float)(Math.Atan2(aXCmd, aVert) * (180.0 / Math.PI));

            float maxPitch;
            if (catchAGL > 100.0)
                maxPitch = 14.0f;
            else if (catchAGL > 35.0)
                maxPitch = 11.0f;
            else if (catchAGL > 10.0)
                maxPitch = (absPad > 6.0 || mastBrakeActive) ? 10.0f : 7.0f;
            else
                maxPitch = absPad <= 3.0 ? 4.5f : 7.5f;

            if ((rawPitch * armSideSign) > 0.0 && mastBrakeActive)
                maxPitch = Math.Max(maxPitch, 10.0f);

            return Mathf.Clamp(rawPitch, -maxPitch, maxPitch);
        }

        int ResolveStarshipCatchBellySign(double vH, float retroPitch, float currentPitch)
        {
            if (cachedHeatShieldSide != 0)
                return cachedHeatShieldSide;

            if (!landBellySignLocked)
            {
                float candPos = Mathf.DeltaAngle(0f, retroPitch + 90.0f);
                float candNeg = Mathf.DeltaAngle(0f, retroPitch - 90.0f);
                float distPos = Mathf.Abs(Mathf.DeltaAngle(currentPitch, candPos));
                float distNeg = Mathf.Abs(Mathf.DeltaAngle(currentPitch, candNeg));

                if (Mathf.Min(distPos, distNeg) <= 70.0f)
                {
                    landBellySign = distPos <= distNeg ? 1 : -1;
                    landBellySignLocked = true;
                }
                else if (Math.Abs(vH) > 12.0)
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

        float ComputeStarshipCatchTurnOutput(
            Rocket rocket,
            float currentPitch,
            float desiredPitch,
            float pitchRate,
            bool rcsAssistActive,
            bool terminalUpright)
        {
            if (rocket == null || rocket.rb2d == null)
                return 0f;

            double rbMass = Math.Max(0.05, (double)rocket.rb2d.mass);
            double inertia = Math.Max(0.5, (double)rocket.rb2d.inertia);
            double rawWheelTorque = cachedBaseTorque;
            double effWheelTorque = rbMass > 200.0
                ? rawWheelTorque / Math.Pow(rbMass / 200.0, 0.35)
                : rawWheelTorque;
            double trueWheelAlphaDeg = (effWheelTorque * 57.29578) / rbMass;
            double rcsAlphaDeg = rcsAssistActive ? ((cachedRcsTorquePotential / inertia) * (180.0 / Math.PI)) : 0.0;
            double truePhysAlphaDeg = Math.Max(0.25, Math.Min(55.0, trueWheelAlphaDeg + rcsAlphaDeg));
            double effectiveAlphaDeg = landAngVelSeeded
                ? Math.Min(truePhysAlphaDeg, Math.Max(0.25, (double)landObservedAngAccelDeg))
                : truePhysAlphaDeg;

            float eTheta = Mathf.DeltaAngle(currentPitch, desiredPitch);
            float omegaActual = pitchRate;
            float fdt = Mathf.Max(0.002f, Time.fixedDeltaTime);

            bool isFlip = landPhase == LandingPhase.BellyflopFlip;
            bool isBurn = landPhase == LandingPhase.LandingBurn;
            bool isGlide = landPhase == LandingPhase.BellyflopGlide;
            double altForTurn = rocket.location != null ? rocket.location.Value.Height : 25000.0;
            bool denseGlideAtmo = isGlide && altForTurn < 20000.0;

            float omegaMax;
            double alphaBrake;
            double tauRate;
            double linThreshDeg;
            double kpCap;

            if (isFlip)
            {
                omegaMax = 38.0f;
                alphaBrake = Math.Max(0.5, 0.55 * effectiveAlphaDeg);
                tauRate = 0.06;
                linThreshDeg = 7.0;
                kpCap = 2.00;
            }
            else if (terminalUpright)
            {
                omegaMax = 20.0f;
                alphaBrake = Math.Max(0.5, 0.55 * effectiveAlphaDeg);
                tauRate = 0.10;
                linThreshDeg = 5.0;
                kpCap = 1.50;
            }
            else if (isBurn)
            {
                omegaMax = 24.0f;
                alphaBrake = Math.Max(0.5, 0.52 * effectiveAlphaDeg);
                tauRate = 0.10;
                linThreshDeg = 5.5;
                kpCap = 1.40;
            }
            else if (isGlide)
            {
                omegaMax = 18.0f;
                alphaBrake = Math.Max(0.25, 0.40 * effectiveAlphaDeg);
                tauRate = 0.08;
                linThreshDeg = 6.0;
                kpCap = 1.20;
            }
            else
            {
                omegaMax = 14.0f;
                alphaBrake = Math.Max(0.25, 0.38 * effectiveAlphaDeg);
                tauRate = 0.12;
                linThreshDeg = 5.0;
                kpCap = 1.00;
            }

            if (!denseGlideAtmo || Mathf.Abs(omegaActual) > 8.0f || (eTheta * starshipCatchTurnIntegral) < 0.0)
            {
                starshipCatchTurnIntegral = 0.0;
            }
            else if (Mathf.Abs(eTheta) > 0.5f && Mathf.Abs(eTheta) < 20.0f && Mathf.Abs(omegaActual) < 8.0f)
            {
                const double maxInt = 0.85;
                const double intGain = 0.22;
                starshipCatchTurnIntegral = Math.Max(-maxInt, Math.Min(maxInt, starshipCatchTurnIntegral + eTheta * intGain * fdt));
            }

            double omegaAtLin = Math.Min((double)omegaMax, Math.Sqrt(2.0 * alphaBrake * linThreshDeg));
            double kpLin = Math.Min(kpCap, omegaAtLin / linThreshDeg);
            double absErr = Math.Abs((double)eTheta);
            double omegaTarget = absErr < linThreshDeg
                ? kpLin * eTheta
                : Math.Sign(eTheta) * Math.Min((double)omegaMax, Math.Sqrt(2.0 * alphaBrake * absErr));
            double omegaErr = omegaTarget - omegaActual;

            bool brakingOvershoot = (omegaActual * eTheta > 0f && Math.Abs(omegaActual) > Math.Abs(omegaTarget) + 0.5) ||
                                    Math.Abs(omegaActual) > omegaMax;
            double effTauRate = brakingOvershoot ? Math.Min(tauRate, 0.05) : tauRate;

            float deadAng = terminalUpright ? 0.15f : 0.25f;
            float deadRate = terminalUpright ? 0.15f : 0.25f;
            float rawOut;
            if (Mathf.Abs(eTheta) < deadAng && Mathf.Abs(omegaActual) < deadRate && Math.Abs(starshipCatchTurnIntegral) < 0.02)
            {
                rawOut = 0f;
            }
            else
            {
                double fullRateStep = Math.Max(0.8, effectiveAlphaDeg * effTauRate);
                rawOut = Mathf.Clamp((float)(omegaErr / fullRateStep + starshipCatchTurnIntegral), -1.0f, 1.0f);
            }

            if (brakingOvershoot)
                return rawOut;

            float slewRate = isFlip
                ? (rcsAssistActive ? 42.0f : 32.0f)
                : (rcsAssistActive ? 30.0f : (terminalUpright ? 24.0f : (denseGlideAtmo ? 22.0f : 14.0f)));
            return Mathf.MoveTowards(currentTurnOutput, rawOut, slewRate * fdt);
        }

        void ApplyStarshipAeroFlapAndFlipAuthority(
            Rocket rocket,
            float targetPitchDeg,
            float currentPitchDeg,
            double catchAGL,
            double airDensityRatio,
            bool isFlipOrBurn,
            float fdt)
        {
            if (rocket == null || rocket.rb2d == null || rocket.rb2d.bodyType == RigidbodyType2D.Kinematic || fdt <= 0f)
                return;
            if (IsOnRailsTimewarp() || (rocket.physics != null && !rocket.physics.PhysicsMode))
                return;
            if (!isFlipOrBurn && airDensityRatio <= 0.002)
                return;

            float maxRate;
            float kpRate;
            float authorityScale;
            if (!isFlipOrBurn)
            {
                maxRate = 18.0f;
                kpRate = 1.6f;
                authorityScale = Mathf.Clamp01((float)((airDensityRatio - 0.002) / 0.008));
            }
            else if (landPhase == LandingPhase.BellyflopFlip)
            {
                maxRate = 30.0f;
                kpRate = 2.6f;
                authorityScale = 1.0f;
            }
            else if (landPhase == LandingPhase.LandingBurn)
            {
                maxRate = 24.0f;
                kpRate = 2.4f;
                authorityScale = 1.0f;
            }
            else
            {
                maxRate = 24.0f;
                kpRate = 2.6f;
                authorityScale = 1.0f;
            }

            if (authorityScale <= 0.001f)
                return;

            float pitchErrDeg = Mathf.DeltaAngle(currentPitchDeg, targetPitchDeg);
            float pitchRateDegS = -rocket.rb2d.angularVelocity;
            if (Mathf.Abs(pitchErrDeg) < 0.12f && Mathf.Abs(pitchRateDegS) < 0.12f)
                return;

            float desRate = Mathf.Clamp(pitchErrDeg * kpRate, -maxRate, maxRate);
            float angAcc = Mathf.Clamp((desRate - pitchRateDegS) * 4.5f, -55.0f, 55.0f) * authorityScale;

            float rawInertia = rocket.rb2d.inertia;
            float safeInertia = (!float.IsNaN(rawInertia) && !float.IsInfinity(rawInertia) && rawInertia > 0.1f)
                ? Mathf.Clamp(rawInertia, 1.0f, 5000000.0f)
                : Mathf.Max(10.0f, rocket.rb2d.mass * 20.0f);

            float torqueUnity = -angAcc * Mathf.Deg2Rad * safeInertia;
            if (!float.IsNaN(torqueUnity) && !float.IsInfinity(torqueUnity))
                rocket.rb2d.AddTorque(torqueUnity, ForceMode2D.Force);
        }

        struct StarshipCatchOccupantPair
        {
            public Collider2D A;
            public Collider2D B;
        }

        readonly List<StarshipCatchOccupantPair> starshipCatchOccupantPairs = new List<StarshipCatchOccupantPair>();
        readonly HashSet<long> starshipCatchOccupantKeys = new HashSet<long>();

        static long MakeStarshipCatchColliderKey(Collider2D a, Collider2D b)
        {
            return (((long)(uint)a.GetInstanceID()) << 32) | (uint)b.GetInstanceID();
        }

        void RestoreStarshipCatchOccupantPassThrough()
        {
            for (int i = 0; i < starshipCatchOccupantPairs.Count; i++)
            {
                StarshipCatchOccupantPair pair = starshipCatchOccupantPairs[i];
                if (pair.A != null && pair.B != null)
                {
                    try { Physics2D.IgnoreCollision(pair.A, pair.B, false); } catch { }
                }
            }
            starshipCatchOccupantPairs.Clear();
            starshipCatchOccupantKeys.Clear();
        }

        void EnsurePassThroughWithTowerOccupants(Rocket starship, Rocket tower)
        {
            if (starship == null || tower == null || starship == tower)
                return;

            MechazillaCatchClamp.EnsurePassThrough(starship, tower);

            if (MechazillaCatchClamp.ActiveClamps.Count == 0)
                return;

            Collider2D[] shipCols = null;
            for (int i = MechazillaCatchClamp.ActiveClamps.Count - 1; i >= 0; i--)
            {
                MechazillaCatchClamp c = MechazillaCatchClamp.ActiveClamps[i];
                if (c == null || !c.IsClamped)
                    continue;
                if (c.ClampedTower != tower && c.PassThroughTower != tower)
                    continue;

                Rocket occupant = c.CatcherRocket;
                if (occupant == null || occupant == starship || occupant == tower)
                    continue;

                if (shipCols == null)
                    shipCols = starship.GetComponentsInChildren<Collider2D>(true);
                Collider2D[] occCols = occupant.GetComponentsInChildren<Collider2D>(true);
                if (shipCols == null || occCols == null || shipCols.Length == 0 || occCols.Length == 0)
                    continue;

                for (int s = 0; s < shipCols.Length; s++)
                {
                    Collider2D sc = shipCols[s];
                    if (sc == null || !sc.enabled || !sc.gameObject.activeInHierarchy) continue;
                    for (int o = 0; o < occCols.Length; o++)
                    {
                        Collider2D oc = occCols[o];
                        if (oc == null || !oc.enabled || !oc.gameObject.activeInHierarchy) continue;
                        long key = MakeStarshipCatchColliderKey(sc, oc);
                        if (starshipCatchOccupantKeys.Add(key))
                        {
                            try
                            {
                                Physics2D.IgnoreCollision(sc, oc, true);
                                starshipCatchOccupantPairs.Add(new StarshipCatchOccupantPair { A = sc, B = oc });
                            }
                            catch { }
                        }
                    }
                }
            }
        }

        static double GetStarshipCatchLiveMass(Rocket rocket, double fallbackMass)
        {
            double rawMass = 0.0;
            if (rocket != null)
            {
                try
                {
                    if (rocket.mass != null)
                        rawMass = rocket.mass.GetMass();
                }
                catch { rawMass = 0.0; }

                if ((!IsFinite(rawMass) || rawMass <= 0.05) && rocket.rb2d != null)
                    rawMass = rocket.rb2d.mass;
            }
            if (!IsFinite(rawMass) || rawMass <= 0.05)
                rawMass = IsFinite(fallbackMass) && fallbackMass > 0.05 ? fallbackMass : 10.0;
            return Math.Max(0.05, rawMass);
        }

        void GetStarshipCatchRealtimeEngineState(
            Rocket rocket,
            Vector2 thrustAxis,
            out double maxThrust,
            out double maxAccel,
            out double maxMassFlow,
            out double liveMass,
            out double availFuelMass,
            out double minSimMass,
            out int activeEngineCount,
            out bool hasDisabledEngines)
        {
            ComputeActiveEnginePhysics(
                rocket, thrustAxis,
                out maxThrust, out maxAccel, out maxMassFlow, out _,
                out liveMass, out availFuelMass, out activeEngineCount, out hasDisabledEngines);

            liveMass = GetStarshipCatchLiveMass(rocket, liveMass);

            bool infiniteFuel = false;
            double ispMult = 1.0;
            try
            {
                if (SFS.World.SandboxSettings.main != null && SFS.World.SandboxSettings.main.settings != null)
                    infiniteFuel = SFS.World.SandboxSettings.main.settings.infiniteFuel;
                if (SFS.Base.worldBase != null && SFS.Base.worldBase.settings != null && SFS.Base.worldBase.settings.difficulty != null)
                {
                    double rawIsp = SFS.Base.worldBase.settings.difficulty.IspMultiplier;
                    if (IsFinite(rawIsp) && rawIsp > 0.05)
                        ispMult = rawIsp;
                }
            }
            catch { }

            if (maxThrust <= 0.01 && rocket != null && rocket.partHolder != null)
            {
                SFS.Parts.Modules.EngineModule[] engines = cachedEngines;
                if (engines == null)
                {
                    try { engines = rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>(); }
                    catch { engines = null; }
                }

                if (engines != null)
                {
                    double totalForce = 0.0;
                    double totalFlow = 0.0;
                    int count = 0;
                    bool disabled = false;
                    tempSeenResourceModules.Clear();

                    for (int i = 0; i < engines.Length; i++)
                    {
                        try
                        {
                            SFS.Parts.Modules.EngineModule m = engines[i];
                            if (m == null || m.gameObject == null || m.transform == null || !m.gameObject.activeInHierarchy)
                                continue;
                            if (m.engineOn == null || !m.engineOn.Value)
                            {
                                disabled = true;
                                continue;
                            }
                            bool canFlow = true;
                            try
                            {
                                if (m.source != null)
                                    canFlow = m.source.CanFlow(silentRcsLogger);
                            }
                            catch { canFlow = false; }
                            if (!canFlow) continue;

                            Vector2 worldForce = ComputeEngineWorldForce(m, 1f);
                            if (!IsFinite(worldForce)) continue;
                            double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                            if (!IsFinite(alignedForce) || alignedForce <= 0.0) continue;

                            totalForce += alignedForce;
                            count++;

                            if (!infiniteFuel)
                            {
                                float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
                                Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
                                float scaleMag = (IsFinite(localDir) && localDir.sqrMagnitude > 1e-6f)
                                    ? m.transform.TransformVector(localDir).magnitude
                                    : 1f;
                                float ispVal = m.ISP != null ? m.ISP.Value : 0f;
                                if (IsFinite(thrustVal) && thrustVal > 0f && IsFinite(scaleMag) && scaleMag > 0f && IsFinite(ispVal) && ispVal > 0f)
                                {
                                    double rawFlow = (thrustVal * scaleMag) / Math.Max(1.0, ispVal * ispMult);
                                    if (IsFinite(rawFlow) && rawFlow > 0.0)
                                        totalFlow += rawFlow;
                                }

                                if (m.source != null && m.source.sources != null)
                                {
                                    for (int f = 0; f < m.source.sources.Length; f++)
                                    {
                                        var flow = m.source.sources[f];
                                        if (flow == null || flow.flowType != SFS.Parts.Modules.FlowModule.FlowType.Negative || flow.sources == null)
                                            continue;
                                        for (int s = 0; s < flow.sources.Length; s++)
                                        {
                                            var rm = flow.sources[s];
                                            if (rm == null) continue;
                                            var targetRm = rm.parent != null ? rm.parent : rm;
                                            if (targetRm != null && tempSeenResourceModules.Add(targetRm))
                                            {
                                                double resMassPerUnit = 1.0;
                                                if (targetRm.resourceType != null && IsFinite(targetRm.resourceType.resourceMass) && targetRm.resourceType.resourceMass > 0.0)
                                                    resMassPerUnit = targetRm.resourceType.resourceMass;
                                                double resAmt = targetRm.ResourceAmount;
                                                if (IsFinite(resAmt) && resAmt > 0.0)
                                                    availFuelMass += resAmt * resMassPerUnit;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { continue; }
                    }

                    if (IsFinite(totalForce) && totalForce > 0.0)
                    {
                        maxThrust = totalForce;
                        maxMassFlow = IsFinite(totalFlow) && totalFlow > 0.0 ? totalFlow : 0.0;
                        activeEngineCount = count;
                        hasDisabledEngines = disabled;
                    }
                }
            }

            if (infiniteFuel)
                availFuelMass = Math.Max(availFuelMass, liveMass * 0.5);
            else if (!IsFinite(availFuelMass) || availFuelMass < 0.0)
                availFuelMass = 0.0;

            maxAccel = (IsFinite(maxThrust) && maxThrust > 0.01)
                ? Math.Min(250.0, maxThrust / liveMass)
                : 0.0;
            minSimMass = Math.Max(0.05, liveMass - Math.Max(0.0, availFuelMass));
        }

        void ManageStarshipCatchVacuumRcs(Rocket rocket, float attitudeErrDeg, bool postDeorbitVacuum)
        {
            if (rocket == null || rocket.arrowkeys == null)
                return;

            if (postDeorbitVacuum)
            {
                if (rocket.arrowkeys.rcs.Value)
                    rocket.arrowkeys.rcs.Value = false;
                landAutoEnabledRcs = false;
                return;
            }

            float absErr = Mathf.Abs(attitudeErrDeg);
            float angVelAbs = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
            if (absErr < 4.0f && angVelAbs < 1.5f)
            {
                if (landAutoEnabledRcs && rocket.arrowkeys.rcs.Value)
                    rocket.arrowkeys.rcs.Value = false;
                landAutoEnabledRcs = false;
                return;
            }

            if ((absErr > 10.0f || angVelAbs > 6.0f) &&
                HasUsableRcs(rocket) &&
                rocket.rb2d != null &&
                (angVelAbs < 3.5f || angVelAbs > 6.0f) &&
                Mathf.Abs(currentTurnOutput) > 0.35f)
            {
                if (!rocket.arrowkeys.rcs.Value)
                {
                    rocket.arrowkeys.rcs.Value = true;
                    landAutoEnabledRcs = true;
                }
            }
            else if (landAutoEnabledRcs && rocket.arrowkeys.rcs.Value && absErr <= 5.0f && angVelAbs < 2.0f)
            {
                rocket.arrowkeys.rcs.Value = false;
                landAutoEnabledRcs = false;
            }
        }

        const double StarshipCatchNominalBellyTrimDeg = 8.5;
        const double StarshipCatchMaxBellyTrimDeg = 22.0;

        double GetStarshipCatchClampedDragScale()
        {
            return Math.Max(0.92, Math.Min(1.08, landDragScaleFactor));
        }

        double GetStarshipCatchBellyDragFactor()
        {
            return GetStarshipBellyDragFactor(false) * GetStarshipCatchClampedDragScale();
        }

        double GetStarshipCatchTailDragFactor()
        {
            return GetStarshipTailDragFactor(false) * GetStarshipCatchClampedDragScale();
        }

        static double ComputeStarshipCatchTrimDragScale(double trimAbsDeg, double bellyDragFactor, double tailDragFactor)
        {
            double clampedDeg = Math.Max(0.0, Math.Min(65.0, Math.Abs(trimAbsDeg)));
            double rad = clampedDeg * (Math.PI / 180.0);
            double c = Math.Cos(rad);
            double s = Math.Sin(rad);
            double tailRatio = bellyDragFactor > 1e-4
                ? Math.Max(0.20, Math.Min(0.55, tailDragFactor / bellyDragFactor))
                : 0.30;
            return Math.Max(0.40, Math.Min(1.0, c * c + tailRatio * s * s));
        }

        float ComputeStarshipCatchBellyGlidePitch(
            Vector2 velF,
            Vector2 localUp,
            int bellySign,
            double effCatchAGL,
            double filteredPredictedError,
            double predErrDot,
            double vH,
            float maxPartHeatRatio,
            bool holdPureBroadside,
            float fdt,
            out float progradeTrimDeg)
        {
            progradeTrimDeg = 0f;
            if (velF.sqrMagnitude <= 4f)
                return bellySign * 90.0f;

            float retroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
            float broadsidePitch = Mathf.DeltaAngle(0f, retroPitch + bellySign * 90.0f);
            int glideSign = Math.Abs(vH) >= 8.0 ? Math.Sign(vH) : (bellySign != 0 ? bellySign : 1);
            double heatPct = Math.Max(0.0, Math.Min(1.0, (double)maxPartHeatRatio));

            if (holdPureBroadside)
            {
                bellyTrimIntegralDeg = 0.0;
                double holdTargetTrim = heatPct < 0.72 ? StarshipCatchNominalBellyTrimDeg : 0.0;
                if (fdt > 0f)
                {
                    double maxStepHold = 6.0 * fdt;
                    smoothedBellyTrimDeg += Math.Max(-maxStepHold, Math.Min(maxStepHold, holdTargetTrim - smoothedBellyTrimDeg));
                }
                else
                {
                    smoothedBellyTrimDeg = holdTargetTrim;
                }
                smoothedBellyTrimDeg = Math.Max(0.0, Math.Min(StarshipCatchMaxBellyTrimDeg, smoothedBellyTrimDeg));
                progradeTrimDeg = (float)smoothedBellyTrimDeg;
                return Mathf.DeltaAngle(0f, broadsidePitch + glideSign * progradeTrimDeg);
            }

            double signedAlongError = -filteredPredictedError * glideSign;
            double alongErrDeriv = -predErrDot * glideSign;

            double maxTrim;
            if (heatPct >= 0.84)
            {
                maxTrim = 0.0;
            }
            else if (heatPct >= 0.74)
            {
                maxTrim = StarshipCatchMaxBellyTrimDeg * (1.0 - (heatPct - 0.74) / 0.10);
            }
            else
            {
                maxTrim = StarshipCatchMaxBellyTrimDeg;
            }

            double targetTrim = 0.0;
            if (effCatchAGL <= 2200.0)
            {
                bellyTrimIntegralDeg = 0.0;
                targetTrim = 0.0;
            }
            else if (effCatchAGL >= 26500.0)
            {
                bellyTrimIntegralDeg = 0.0;
                targetTrim = heatPct < 0.72 ? Math.Min(maxTrim, StarshipCatchNominalBellyTrimDeg) : 0.0;
            }
            else if (maxTrim > 0.05)
            {
                if (effCatchAGL >= 17500.0 || effCatchAGL <= 6500.0)
                    bellyTrimIntegralDeg = 0.0;

                double maxQPreBias = (effCatchAGL > 6500.0) ? Math.Min(120.0, ((effCatchAGL - 6500.0) / 11500.0) * 120.0) : 0.0;
                double effAlongErr = signedAlongError + maxQPreBias;

                double nomTrim = Math.Min(maxTrim, StarshipCatchNominalBellyTrimDeg);
                double pTerm = effAlongErr > 0.0 ? (-effAlongErr * 0.038) : (-effAlongErr * 0.016);
                double dTerm = -alongErrDeriv * 0.075;
                double rawPreInt = nomTrim + pTerm + bellyTrimIntegralDeg + dTerm;

                if (effCatchAGL < 17500.0 && effCatchAGL > 6500.0 && Math.Abs(effAlongErr) < 450.0 && Math.Abs(alongErrDeriv) < 40.0 && fdt > 0f)
                {
                    bool satLow = rawPreInt <= 0.0 && effAlongErr > 0.0;
                    bool satHigh = rawPreInt >= maxTrim && effAlongErr < 0.0;
                    if (!satLow && !satHigh)
                    {
                        bellyTrimIntegralDeg = Math.Max(-6.0, Math.Min(6.0, bellyTrimIntegralDeg + (-effAlongErr * 0.0018) * fdt));
                    }
                }

                double rawTrim = nomTrim + pTerm + bellyTrimIntegralDeg + dTerm;
                targetTrim = Math.Max(0.0, Math.Min(maxTrim, rawTrim));
            }
            else
            {
                bellyTrimIntegralDeg = 0.0;
            }

            if (fdt > 0f)
            {
                double maxStep = 7.5 * fdt;
                smoothedBellyTrimDeg += Math.Max(-maxStep, Math.Min(maxStep, targetTrim - smoothedBellyTrimDeg));
            }
            else
            {
                smoothedBellyTrimDeg = targetTrim;
            }
            double clampMax = effCatchAGL <= 2200.0 ? StarshipCatchMaxBellyTrimDeg : maxTrim;
            smoothedBellyTrimDeg = Math.Max(0.0, Math.Min(clampMax, smoothedBellyTrimDeg));

            progradeTrimDeg = (float)smoothedBellyTrimDeg;
            float reentryPitch = Mathf.DeltaAngle(0f, broadsidePitch + glideSign * progradeTrimDeg);
            if (effCatchAGL < 6500.0)
            {
                float subBlend = SmoothStep01(6500.0f, 2200.0f, (float)effCatchAGL);
                int flatSign = bellySign != 0 ? bellySign : glideSign;
                double subTrim = Math.Max(-14.0, Math.Min(8.0, -signedAlongError * 0.020 - alongErrDeriv * 0.035));
                double subMagDeg = Math.Max(62.0, Math.Min(84.0, 76.0 + subTrim));
                float subTargetPitch = (float)(flatSign * subMagDeg);
                return Mathf.DeltaAngle(0f, Mathf.LerpAngle(reentryPitch, subTargetPitch, subBlend));
            }
            return reentryPitch;
        }

        static void LogStarshipCatchDeorbitExit(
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
            Debug.Log($"[SFSFlightProgram][StarshipCatch] DeorbitExit: reason={reason} | Alt={altSeaLevel:0}m | Ap={apStr} | Pe={pe:0}m | Err={predictedError:0}m | trueOvershootM={ovStr} | targetAheadDeg={targetAheadRad * (180.0 / Math.PI):0.0}° | impactArcDeg={impactTravelArcRad * (180.0 / Math.PI):0.0}° | D={dragScale:0.00}");
        }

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

            double armSideSign = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0
                ? Math.Sign(landCatchLastAutoArmOffsetM)
                : 1.0;
            double deorbitCorridorAngleRad = liveTargetAngleRad - ((armSideSign * 45.0) / Math.Max(1.0, planetRadius));
            Double2 upD = new Double2(pos.x / r, pos.y / r);
            Double2 rightD = new Double2(upD.y, -upD.x);
            double vH = Double2.Dot(vel, rightD);
            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(deorbitCorridorAngleRad - rocketAngleRad) * travelAngleSign;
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

        static bool PredictStarshipCatchImpactWithArc(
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
            double flipDurationEstSec,
            double travelAngleSign,
            out double impactAngleRad,
            out double impactTravelArcRad,
            out double timeToImpact,
            out double estPoweredDriftM,
            out double resolvedFlipAltM,
            double activeMaxThrustForce = 0.0,
            double activeMaxMassFlow = 0.0,
            double minSimMass = 0.05)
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
            double nominalTrimDragScale = ComputeStarshipCatchTrimDragScale(StarshipCatchNominalBellyTrimDeg, bellyCoeff, tailCoeff);
            double flipDur = Math.Max(3.2, Math.Min(5.0, flipDurationEstSec));
            double t = 0.0;
            double accumulatedAngleRad = 0.0;
            double prevAng = Math.Atan2(py, px);
            bool simFlipStarted = false;
            double simFlipElapsed = 0.0;
            double simFlipStartAngle = prevAng;
            bool simInLandingBurn = false;
            estPoweredDriftM = 0.0;
            resolvedFlipAltM = 1220.0;

            for (int step = 0; step < 3600 && t < 6000.0; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                if (r < 1.0) break;
                double alt = r - planetRadius;
                double spd1 = Math.Sqrt(vx * vx + vy * vy);
                Double2 up1 = new Double2(px / r, py / r);
                Double2 right1 = new Double2(up1.y, -up1.x);
                double radialVel1 = vx * up1.x + vy * up1.y;
                double horizVel1 = vx * right1.x + vy * right1.y;

                double curSurfaceR = surfaceR;
                if (planet != null && alt <= terrainCheckAlt)
                {
                    double hCur = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(py, px));
                    curSurfaceR = planetRadius + hCur;
                }

                double curGroundH = curSurfaceR - planetRadius;
                double simAGL = alt - curGroundH;

                if (r <= curSurfaceR || (simInLandingBurn && simAGL <= 40.0))
                {
                    double resDriftM = simInLandingBurn ? Math.Max(-45.0, Math.Min(45.0, horizVel1 * 1.2)) : 0.0;
                    double finalAng = Math.Atan2(py, px) - (resDriftM / Math.Max(1.0, planetRadius));
                    accumulatedAngleRad += SfsReflectionHelper.WrapAngleRadians(finalAng - prevAng);
                    impactAngleRad = finalAng;
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t;
                    estPoweredDriftM = simFlipStarted
                        ? Math.Max(0.0, SfsReflectionHelper.WrapAngleRadians(finalAng - simFlipStartAngle) * travelAngleSign * planetRadius)
                        : 0.0;
                    return true;
                }

                double invR3 = 1.0 / (r2 * r);
                double localG1 = Math.Max(0.05, mu * invR3 * r);

                if (!simFlipStarted && radialVel1 < -1.0 && simAGL <= 1760.0)
                {
                    double vDownSimFlip = Math.Max(45.0, -radialVel1);
                    double maxAccFlipSim = activeMaxThrustForce > 0.01 ? (activeMaxThrustForce / Math.Max(0.1, simMass)) : (localG1 * 2.0);
                    double liveTwrSimFlip = localG1 > 0.01 ? (maxAccFlipSim / localG1) : 2.0;
                    double effNetAccFlipSim = Math.Max(4.2, (liveTwrSimFlip * 0.90 - 1.0) * localG1);
                    double hBurnReqSim = (vDownSimFlip * vDownSimFlip) / (2.0 * effNetAccFlipSim);
                    double hFlipDropSim = Math.Max(180.0, Math.Min(360.0, vDownSimFlip * 3.4 * 0.65));
                    double dynSimFlipAlt = Math.Max(850.0, Math.Min(1720.0, hBurnReqSim + hFlipDropSim + 280.0));
                    if (simAGL <= dynSimFlipAlt)
                    {
                        simFlipStarted = true;
                        simFlipElapsed = 0.0;
                        simFlipStartAngle = Math.Atan2(py, px);
                        resolvedFlipAltM = simAGL;
                    }
                }

                if (simFlipStarted && !simInLandingBurn && (simFlipElapsed >= 2.4 || simAGL <= 140.0))
                    simInLandingBurn = true;

                double dt = simFlipStarted
                    ? 0.15
                    : ((hasAtmo && alt <= atmoHeight)
                        ? 0.25
                        : ((hasAtmo && (alt - atmoHeight) <= 3000.0) ? 0.40 : 2.0));

                double ax1 = -mu * px * invR3;
                double ay1 = -mu * py * invR3;

                if (hasAtmo && alt < atmoHeight && planet != null)
                {
                    double density1 = planet.GetAtmosphericDensity(Math.Max(0.0, alt));
                    double stepDrag1;
                    if (simFlipStarted)
                    {
                        stepDrag1 = tailCoeff;
                    }
                    else if (alt < 6500.0)
                    {
                        double flightAngleDeg1 = Math.Atan2(Math.Abs(horizVel1), Math.Max(1.0, -radialVel1)) * (180.0 / Math.PI);
                        double aoaOffsetSub1 = Math.Abs(flightAngleDeg1 - 14.0);
                        float subBlendSim1 = SmoothStep01(6500.0f, 2200.0f, (float)simAGL);
                        double effTrim1 = StarshipCatchNominalBellyTrimDeg + (aoaOffsetSub1 - StarshipCatchNominalBellyTrimDeg) * subBlendSim1;
                        stepDrag1 = bellyCoeff * ComputeStarshipCatchTrimDragScale(effTrim1, bellyCoeff, tailCoeff);
                    }
                    else if (alt < 26500.0)
                    {
                        stepDrag1 = bellyCoeff * nominalTrimDragScale;
                    }
                    else
                    {
                        stepDrag1 = bellyCoeff;
                    }
                    if (density1 > 1e-9 && stepDrag1 > 0.0)
                    {
                        double dragDecel1 = (stepDrag1 / simMass) * density1 * spd1;
                        ax1 -= dragDecel1 * vx;
                        ay1 -= dragDecel1 * vy;
                    }
                }

                double simBurnThr = 0.0;
                double aVertThrust1 = 0.0;
                double aLatThrust1 = 0.0;
                if (simFlipStarted && activeMaxThrustForce > 0.01 && simMass > minMassBound + 0.005)
                {
                    double simAEng = activeMaxThrustForce / Math.Max(0.1, simMass);
                    double velHorizSign = Math.Abs(horizVel1) > 0.5 ? Math.Sign(horizVel1) : -travelAngleSign;
                    if (simFlipElapsed < 1.5)
                    {
                        aVertThrust1 = 0.25 * simAEng;
                        aLatThrust1 = 0.10 * simAEng * velHorizSign;
                        simBurnThr = 0.25;
                    }
                    else if (simFlipElapsed < 2.4)
                    {
                        aVertThrust1 = 0.78 * simAEng;
                        aLatThrust1 = -0.18 * simAEng * velHorizSign;
                        simBurnThr = 0.80;
                    }
                    else
                    {
                        double aRetro = 0.85 * simAEng;
                        double vDownSim = Math.Max(0.0, -radialVel1);
                        double hToTermSim = Math.Max(15.0, simAGL - 40.0);
                        double aYReqSim = Math.Max(localG1 * 0.30, (vDownSim * vDownSim - 8.0 * 8.0) / (2.0 * hToTermSim) + localG1);
                        double aVertRetro = spd1 > 1.0 ? ((-radialVel1 / spd1) * aRetro) : aYReqSim;
                        double aLatRetro = spd1 > 1.0 ? ((-horizVel1 / spd1) * aRetro) : 0.0;
                        aVertThrust1 = radialVel1 < -10.0
                            ? Math.Max(localG1 * 0.30, Math.Min(aRetro, aVertRetro))
                            : Math.Max(0.0, Math.Min(localG1 * 0.92, aYReqSim));
                        double maxLatRetro = aRetro * 0.62;
                        aLatThrust1 = Math.Abs(horizVel1) > 1.0
                            ? Math.Max(-maxLatRetro, Math.Min(maxLatRetro, aLatRetro))
                            : 0.0;
                        double totalBurnAcc = Math.Sqrt(aVertThrust1 * aVertThrust1 + aLatThrust1 * aLatThrust1);
                        simBurnThr = Math.Max(0.20, Math.Min(0.96, totalBurnAcc / Math.Max(1.0, simAEng)));
                    }

                    ax1 += aVertThrust1 * up1.x + aLatThrust1 * right1.x;
                    ay1 += aVertThrust1 * up1.y + aLatThrust1 * right1.y;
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
                        double stepDrag2;
                        if (simFlipStarted)
                        {
                            stepDrag2 = tailCoeff;
                        }
                        else if (malt < 6500.0)
                        {
                            Double2 up2Drag = new Double2(mpx / mr, mpy / mr);
                            Double2 right2Drag = new Double2(up2Drag.y, -up2Drag.x);
                            double mRadialVel = mvx * up2Drag.x + mvy * up2Drag.y;
                            double mHorizVel = mvx * right2Drag.x + mvy * right2Drag.y;
                            double flightAngleDeg2 = Math.Atan2(Math.Abs(mHorizVel), Math.Max(1.0, -mRadialVel)) * (180.0 / Math.PI);
                            double aoaOffsetSub2 = Math.Abs(flightAngleDeg2 - 14.0);
                            double mSimAGL = malt - curGroundH;
                            float subBlendSim2 = SmoothStep01(6500.0f, 2200.0f, (float)mSimAGL);
                            double effTrim2 = StarshipCatchNominalBellyTrimDeg + (aoaOffsetSub2 - StarshipCatchNominalBellyTrimDeg) * subBlendSim2;
                            stepDrag2 = bellyCoeff * ComputeStarshipCatchTrimDragScale(effTrim2, bellyCoeff, tailCoeff);
                        }
                        else if (malt < 26500.0)
                        {
                            stepDrag2 = bellyCoeff * nominalTrimDragScale;
                        }
                        else
                        {
                            stepDrag2 = bellyCoeff;
                        }
                        if (density2 > 1e-9 && stepDrag2 > 0.0)
                        {
                            double dragDecel2 = (stepDrag2 / simMassMid) * density2 * spd2;
                            ax2 -= dragDecel2 * mvx;
                            ay2 -= dragDecel2 * mvy;
                        }
                    }
                }

                if (simFlipStarted && mr > 1.0 && simMassMid > minMassBound + 0.005)
                {
                    Double2 up2 = new Double2(mpx / mr, mpy / mr);
                    Double2 right2 = new Double2(up2.y, -up2.x);
                    ax2 += aVertThrust1 * up2.x + aLatThrust1 * right2.x;
                    ay2 += aVertThrust1 * up2.y + aLatThrust1 * right2.y;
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
                    double iAng = Math.Atan2(iy, ix);
                    accumulatedAngleRad += SfsReflectionHelper.WrapAngleRadians(iAng - prevAng);
                    impactAngleRad = iAng;
                    impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
                    timeToImpact = t + dt * frac;
                    estPoweredDriftM = simFlipStarted
                        ? Math.Max(0.0, SfsReflectionHelper.WrapAngleRadians(iAng - simFlipStartAngle) * travelAngleSign * planetRadius)
                        : 0.0;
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
                if (simFlipStarted)
                    simFlipElapsed += dt;
                t += dt;
            }

            impactAngleRad = Math.Atan2(py, px);
            impactTravelArcRad = Math.Max(0.0, accumulatedAngleRad * travelAngleSign);
            timeToImpact = t;
            estPoweredDriftM = 0.0;
            return false;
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
                GetStarshipCatchRealtimeEngineState(
                    rocket, thrustAxis,
                    out double activeMaxThrustForce, out double activeMaxAccel,
                    out double activeMaxMassFlow, out double liveMass,
                    out _, out double minSimMass, out _, out _);
                ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);

                double bellyK = GetStarshipCatchBellyDragFactor();
                double tailK = GetStarshipCatchTailDragFactor();
                double flipDurProbeSec = Math.Max(3.2, Math.Min(5.0, EstimateFlipTimeSeconds(90.0, effAngAccelDeg, 35.0)));

                double mu = g * r * r;
                double vNow = Math.Max(0.1, vel.magnitude);
                double rPeProbe = planetRadius - atmoHeight * 0.25;
                double aProbe = 0.5 * (r + rPeProbe);
                double vTarget = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / Math.Max(1.0, aProbe))));
                double dvProbe = Math.Max(15.0, Math.Min(vNow * 0.45, vNow - vTarget));
                Double2 trialVel = vNow > 1.0
                    ? new Double2(vel.x * ((vNow - dvProbe) / vNow), vel.y * ((vNow - dvProbe) / vNow))
                    : vel;

                bool hits = PredictStarshipCatchImpactWithArc(
                    planet, pos, trialVel, planetRadius, simTargetHeight,
                    liveMass, bellyK, tailK, hasAtmo, atmoHeight,
                    flipDurProbeSec, travelAngleSign,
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

                    hits = PredictStarshipCatchImpactWithArc(
                        planet, pos, fallbackVel, planetRadius, simTargetHeight,
                        liveMass, bellyK, tailK, hasAtmo, atmoHeight,
                        flipDurProbeSec, travelAngleSign,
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
                    double overshootMetersProbe = hasAtmo ? -900.0 : 0.0;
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
                if (landLastFlipTriggerAlt > 1760.0)
                    landLastFlipTriggerAlt = 1580.0;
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

            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out double reentryAlignAlt);

            bool ultraSensitivePhase = landPhase == LandingPhase.BellyflopFlip ||
                                       landPhase == LandingPhase.LandingBurn ||
                                       landPhase == LandingPhase.TerminalAlignment ||
                                       landPhase == LandingPhase.TouchdownSettle;
            if (ultraSensitivePhase)
            {
                if (starshipCatchPhysWarpDropped && IsPlayerFocusedRocket(rocket))
                {
                    ForceStarshipRealtimeWarp(wt, 1.0);
                    landAutoPhysWarpActive = false;
                }
                else if (landAutoOrbitalWarpActive || landAutoPhysWarpActive)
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
                else if (!landDeorbitBurnActive)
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
                double armSideSignW = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0 ? Math.Sign(landCatchLastAutoArmOffsetM) : 1.0;
                double deorbitCorridorAngleRadW = liveTargetAngleRad - ((armSideSignW * 45.0) / Math.Max(1.0, planetRadius));
                double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
                double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(deorbitCorridorAngleRadW - rocketAngleRad) * travelAngleSign;
                if (targetAheadRad < 0.0)
                    targetAheadRad += 2.0 * Math.PI;

                double approxOmega = Math.Max(1e-5, Math.Abs(vH) / r);
                double approxRadToAlign = targetAheadRad >= landStarshipAlignStartRad
                    ? (targetAheadRad - landStarshipAlignStartRad)
                    : ((targetAheadRad + 2.0 * Math.PI) - landStarshipAlignStartRad);
                bool closeWindow = !landStarshipProbeValid || (approxRadToAlign / approxOmega) <= 45.0;

                EvaluateStarshipCatchDeorbitWindow(
                    rocket, planet, pos, vel, r, planetRadius, g, vH,
                    hasAtmo, atmoHeight, 250.0, simTargetHeight, closeWindow,
                    out _, out _, out double alignStart, out _, out double minSafe, out double omega);

                bool inAlignNow = targetAheadRad >= minSafe && targetAheadRad <= alignStart && targetAheadRad < Math.PI * 1.65;
                double radToAlign = targetAheadRad >= alignStart
                    ? (targetAheadRad - alignStart)
                    : ((targetAheadRad + 2.0 * Math.PI) - alignStart);
                timeToEventSec = inAlignNow ? 0.0 : Math.Max(0.0, radToAlign / omega);

                if (inAlignNow || timeToEventSec <= 10.0)
                {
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
                float tgtCoastPre = ComputeStarshipCatchBellyGlidePitch(
                    velF, localUp, ResolveStarshipCatchBellySign(vH, retroDeg, currentPitch),
                    approxCatchAGL, 0.0, 0.0, vH, 0f, true, 0f, out _);
                float coastAlignErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, tgtCoastPre));
                float coastAngVel = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                if (coastAlignErr > 5.0f || coastAngVel > 1.5f)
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
                    GetStarshipCatchRealtimeEngineState(
                        rocket, thrustAxis,
                        out double maxThrustC, out _, out double maxMdotC, out double liveMassCoast,
                        out _, out double minMassCoast, out _, out _);
                    ComputeEffectiveRotationalAgility(rocket, out double effAngCoast, out double effRateCoast);
                    double flipDurCoast = Math.Max(3.2, Math.Min(5.0, EstimateFlipTimeSeconds(90.0, effAngCoast, 35.0)));
                    double bellyKCoast = GetStarshipCatchBellyDragFactor();
                    double tailKCoast = GetStarshipCatchTailDragFactor();
                    bool hitsCoast = PredictStarshipCatchImpactWithArc(
                        planet, pos, vel, planetRadius, simTargetHeight,
                        liveMassCoast, bellyKCoast, tailKCoast, hasAtmo, atmoHeight,
                        flipDurCoast, vH >= 0.0 ? -1.0 : 1.0,
                        out double impAngC, out _, out _, out _, out _,
                        maxThrustC, maxMdotC, minMassCoast);
                    double errC = hitsCoast
                        ? SfsReflectionHelper.WrapAngleRadians(impAngC - liveTargetAngleRad) * planetRadius
                        : (SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - liveTargetAngleRad) * planetRadius);
                    int bSignC = ResolveStarshipCatchBellySign(vH, retroDeg, currentPitch);
                    float tgtCoast = ComputeStarshipCatchBellyGlidePitch(
                        velF, localUp, bSignC, approxCatchAGL, errC, landFilteredPredErrDot, vH,
                        0f, true, 0f, out _);
                    CurrentDetailText = $"CatchCoast [Warp {dispWarp:0}x] | T-Atmo:{timeToEventSec:0}s | cAGL:{SfsReflectionHelper.FormatMeters(approxCatchAGL)} | Err:{SfsReflectionHelper.FormatMeters(errC)} | P:{currentPitch:0.#}/{tgtCoast:0.#}°";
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
            double effCatchAGL,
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
            double activeMaxThrustForce,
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
            double armSideSignD = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0 ? Math.Sign(landCatchLastAutoArmOffsetM) : 1.0;
            double deorbitCorridorAngleRad = liveTargetAngleRad - ((armSideSignD * 45.0) / Math.Max(1.0, planetRadius));
            double travelAngleSign = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRad = SfsReflectionHelper.WrapAngleRadians(deorbitCorridorAngleRad - rocketAngleRad) * travelAngleSign;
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

            if (hasAtmo && pe <= atmoHeight + 2000.0 && altSeaLevel < atmoHeight * 0.92 && impactHitsSurface && vV < -5.0 && !keepDeorbitInUpperAtmo)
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
                landBallisticCacheValid = false;
                landPhase = LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                smoothedBellyTrimDeg = StarshipCatchNominalBellyTrimDeg;
                bellyTrimIntegralDeg = 0.0;
                starshipCatchAtmoEntryLogged = false;
                landCatchLastBellyGlideLogTime = -999f;
                int bellySignImmediate = ResolveStarshipCatchBellySign(vH, retroDeg, currentPitch);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeStarshipCatchBellyGlidePitch(
                    velF, localUp, bellySignImmediate, effCatchAGL, predictedError, landFilteredPredErrDot, vH,
                    maxPartHeatRatio, altSeaLevel >= atmoHeight, 0f, out _);
                ManageStarshipCatchVacuumRcs(rocket, 0f, true);
                nextDetailTextTime = 0f;
                LogStarshipCatchDeorbitExit("catchAtmoCutoff", altSeaLevel, ap, pe, predictedError, guardOvershootM, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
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
                    ManageStarshipCatchVacuumRcs(rocket, retroErr, false);

                    if (triggerIgnite)
                    {
                        landDeorbitBurnActive = true;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] DeorbitIgnite: Alt={altSeaLevel:0}m | Pe={pe:0}m | Mass={liveMass:0.0}t | targetAheadDeg={targetAheadRad * (180.0 / Math.PI):0.0}° | igniteArcDeg={igniteArcRad * (180.0 / Math.PI):0.0}° | probeArcDeg={probeTravelArcRad * (180.0 / Math.PI):0.0}° | retroErr={retroErr:0.0}°");
                        MsgDrawer.main.Log(Localization.T(
                            "Starship Catch: Deorbit Burn dimulai!",
                            "Starship Catch: Deorbit Burn ignited!"));
                    }
                    else if (CanUpdateDetailText())
                    {
                        double alignErrM = (probeTravelArcRad - targetAheadRad) * planetRadius;
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchAlign", effCatchAGL, alignErrM, currentPitch, retroDeg, flipTriggerAlt, 0f);
                    }
                }
                else
                {
                    landDeorbitAlignActive = false;
                    if (timeToAlignSec <= 25.0)
                    {
                        currentSteering = SteeringMode.Retrograde;
                        ManageStarshipCatchVacuumRcs(rocket, retroErr, false);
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
                        CurrentDetailText = $"Catch Orbit [Warp {curW:0}x] | T-Align:{timeToAlignSec:0}s | cAGL:{SfsReflectionHelper.FormatMeters(effCatchAGL)}";
                    }
                }
                return;
            }

            landDeorbitAlignActive = true;
            double targetOvershootMeters = hasAtmo ? -900.0 : 0.0;
            double targetOvershootRad = targetOvershootMeters / Math.Max(1000.0, planetRadius);
            double trueOvershootMeters = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRad) * planetRadius
                : double.PositiveInfinity;
            double remArcDeg = impactHitsSurface
                ? (((impactTravelArcRad - targetAheadRad) - targetOvershootRad) * (180.0 / Math.PI))
                : 999.0;

            if (landAutoOrbitalWarpActive || (impactHitsSurface && remArcDeg <= 5.0))
                ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 1.0);
            else
                ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, 3.0);

            currentSteering = SteeringMode.Retrograde;
            ManageStarshipCatchVacuumRcs(rocket, retroErr, retroErr < 10.0f);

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
                ManageStarshipCatchVacuumRcs(rocket, retroErr, true);
                landAutoOrbitalWarpActive = false;
                landAutoPhysWarpActive = false;
                landDeorbitBurnActive = false;
                landDeorbitAlignActive = false;
                landBellyDeorbitDone = true;
                landBallisticCacheValid = false;
                landPhase = altSeaLevel > reentryAlignAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                landBurnPitchInit = false;
                smoothedBellyTrimDeg = StarshipCatchNominalBellyTrimDeg;
                bellyTrimIntegralDeg = 0.0;
                starshipCatchAtmoEntryLogged = false;
                landCatchLastBellyGlideLogTime = -999f;
                int bellySignDone = ResolveStarshipCatchBellySign(vH, retroDeg, currentPitch);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeStarshipCatchBellyGlidePitch(
                    velF, localUp, bellySignDone, effCatchAGL, predictedError, landFilteredPredErrDot, vH,
                    maxPartHeatRatio, altSeaLevel > reentryAlignAlt || altSeaLevel >= atmoHeight, 0f, out _);
                ManageStarshipCatchVacuumRcs(rocket, 0f, true);
                nextDetailTextTime = 0f;
                LogStarshipCatchDeorbitExit(capturedOnTarget ? "catchCapturedOnTarget" : "catchExtremeVertical", altSeaLevel, ap, pe, predictedError, trueOvershootMeters, targetAheadRad, impactTravelArcRad, landDragScaleFactor);
                MsgDrawer.main.Log(Localization.T(
                    $"Deorbit Catch selesai! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}",
                    $"Catch Deorbit complete! Pe:{SfsReflectionHelper.FormatMeters(pe)} | Err:{SfsReflectionHelper.FormatMeters(predictedError)}"));
                return;
            }

            double maxAccel = activeMaxThrustForce > 0.01
                ? (activeMaxThrustForce / Math.Max(0.05, liveMass))
                : effectiveMaxAccel;
            float deorbitThr = 0f;
            if (retroErr <= 12.0f && maxAccel > 0.01)
            {
                double remOvershoot = trueOvershootMeters - targetOvershootMeters;
                double taperSpan = Math.Max(4000.0, planetRadius * 0.12);
                double invAccelScale = Math.Max(0.22, Math.Min(1.25, 18.0 / Math.Max(6.0, maxAccel)));
                double minFinalThr = Math.Max(0.05, Math.Min(0.12, 0.12 * invAccelScale));

                if (!impactHitsSurface || pe > atmoHeight * 0.70 || remOvershoot > taperSpan)
                {
                    deorbitThr = 1.0f;
                }
                else if (remArcDeg >= 4.0)
                {
                    float taperT = Mathf.Clamp01((float)(remOvershoot / taperSpan));
                    float floorHigh = (float)Math.Max(0.25, Math.Min(0.65, 0.55 * invAccelScale));
                    deorbitThr = Mathf.Lerp(floorHigh, 1.0f, taperT);
                }
                else if (remArcDeg > 0.5)
                {
                    float tArc = Mathf.Clamp01((float)((remArcDeg - 0.5) / 3.5));
                    double topArcThr = Math.Max(minFinalThr + 0.15, Math.Min(1.0, 0.85 * invAccelScale));
                    deorbitThr = Mathf.Lerp((float)minFinalThr, (float)topArcThr, tArc);
                }
                else
                {
                    float tFine = Mathf.Clamp01((float)(Math.Max(0.0, remArcDeg) / 0.5));
                    deorbitThr = Mathf.Lerp((float)(0.5 * minFinalThr), (float)minFinalThr, tFine);
                }

                if (impactHitsSurface && !double.IsInfinity(remOvershoot) && remOvershoot > 0.0)
                {
                    float fdtDeorbit = Mathf.Max(0.002f, Time.fixedDeltaTime);
                    double arcMetersPerDv = Math.Max(800.0, (planetRadius / Math.Max(50.0, totalSpeed)) * 24.0);
                    double singleTickThrCap = ((remOvershoot / arcMetersPerDv) * 0.65) / Math.Max(0.05, maxAccel * fdtDeorbit);
                    deorbitThr = Mathf.Min(deorbitThr, Mathf.Clamp((float)singleTickThrCap, 0.004f, 1.0f));
                }
            }
            SetRocketThrottle(rocket, deorbitThr);

            if (CanUpdateDetailText())
            {
                double dispErr = impactHitsSurface ? (trueOvershootMeters - targetOvershootMeters) : predictedError;
                CurrentDetailText = FormatBellyflopDebugText(
                    "CatchDeorbit", effCatchAGL, dispErr, currentPitch, retroDeg, flipTriggerAlt, deorbitThr);
            }
        }

        void StepStarshipCatchTerminal(
            Rocket rocket,
            double trueAGL,
            double catchAGL,
            double targetHoverBottomAGL,
            double catchTerminalAlt,
            double xErrToPad,
            double vX,
            double vY,
            double vV,
            double vDown,
            double g,
            double effectiveMaxAccel,
            float currentPitch,
            Vector2 thrustAxis,
            Vector2 localUp,
            float fdt,
            bool towerFound,
            bool linkedToTower,
            double resolvedArmAlt,
            float towerCatchBoxRadius)
        {
            ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, starshipCatchPhysWarpDropped ? 1.0 : 3.0);
            autoLandBurnActive = true;
            autoLandHighAuthSteering = true;

            bool hasHoverFuel = GetRocketFuelPercent(rocket, true) > 2.5f;
            try
            {
                if (SFS.World.SandboxSettings.main != null &&
                    SFS.World.SandboxSettings.main.settings != null &&
                    SFS.World.SandboxSettings.main.settings.infiniteFuel)
                    hasHoverFuel = true;
            }
            catch { }

            bool inCatchCorridor = towerFound && Math.Abs(xErrToPad) <= (hasHoverFuel ? 500.0 : 180.0);
            bool inTowerRange = towerFound && Math.Abs(xErrToPad) <= 35.0;
            double armZoneMinTerm = starshipCatchCachedArmTipX > starshipCatchCachedMastMaxX + 2.0 ? starshipCatchCachedMastMaxX : starshipCatchCachedArmTipX;
            double armZoneMaxTerm = starshipCatchCachedArmTipX > starshipCatchCachedMastMaxX + 2.0 ? starshipCatchCachedArmTipX : starshipCatchCachedMastMinX;
            double shipRelXTerm = landCatchLastAutoArmOffsetM - xErrToPad;
            bool inArmZoneNow = towerFound && shipRelXTerm >= armZoneMinTerm - 0.5 && shipRelXTerm <= armZoneMaxTerm + 0.5;

            double boxR = Math.Max(2.2, (double)towerCatchBoxRadius);
            bool insideSignalZone = inTowerRange &&
                                    inArmZoneNow &&
                                    landCatchLinkedTowerRocket != null &&
                                    catchAGL <= 3.5 &&
                                    catchAGL >= -2.5 &&
                                    Math.Abs(xErrToPad) <= Math.Max(boxR, 2.2) &&
                                    Math.Abs(vX) <= 1.4 &&
                                    vY >= -3.5 &&
                                    vY <= 1.0 &&
                                    Mathf.Abs(currentPitch) <= 4.5f;
            if (insideSignalZone && !landCatchSignalSent)
            {
                MechazillaCatchCoordinator.RequestCatchClose(landCatchLinkedTowerRocket);
                landCatchSignalSent = true;
            }

            bool inPrimaryCatchWindow = inTowerRange &&
                                        inArmZoneNow &&
                                        catchAGL <= 2.3 &&
                                        catchAGL >= -1.2 &&
                                        Math.Abs(xErrToPad) <= 1.8 &&
                                        Math.Abs(vX) <= 1.2 &&
                                        vY >= -3.0 &&
                                        vY <= 0.8 &&
                                        Mathf.Abs(currentPitch) <= 2.2f;

            bool inFailsafeCatchZone = inTowerRange &&
                                       inArmZoneNow &&
                                       catchAGL <= 2.8 &&
                                       catchAGL >= -2.5 &&
                                       Math.Abs(xErrToPad) <= 2.2 &&
                                       Mathf.Abs(currentPitch) <= 3.5f &&
                                       Math.Abs(vX) <= 1.5 &&
                                       Math.Abs(vY) <= 3.5;
            if (inFailsafeCatchZone)
                starshipCatchFailsafeTimer += fdt;
            else
                starshipCatchFailsafeTimer = Math.Max(0f, starshipCatchFailsafeTimer - 2.0f * fdt);

            if (inPrimaryCatchWindow || starshipCatchFailsafeTimer >= 0.60f)
            {
                SetRocketThrottle(rocket, 0f);
                if (rocket.throttle != null)
                {
                    rocket.throttle.throttlePercent.Value = 0f;
                    rocket.throttle.throttleOn.Value = false;
                }
                if (landCatchLinkedTowerRocket != null && !landCatchSignalSent)
                {
                    MechazillaCatchCoordinator.RequestCatchClose(landCatchLinkedTowerRocket);
                    landCatchSignalSent = true;
                }
                double armZoneMinLog = starshipCatchCachedArmTipX > starshipCatchCachedMastMaxX + 2.0 ? starshipCatchCachedMastMaxX : starshipCatchCachedArmTipX;
                double armZoneMaxLog = starshipCatchCachedArmTipX > starshipCatchCachedMastMaxX + 2.0 ? starshipCatchCachedArmTipX : starshipCatchCachedMastMinX;
                double shipRelXLog = landCatchLastAutoArmOffsetM - xErrToPad;
                Debug.Log($"[SFSFlightProgram][StarshipCatch] CatchPoseVerify: ArmX={landCatchLastAutoArmOffsetM:F1}m | TargetRelMastX={landCatchLastAutoArmOffsetM:+0.0;-0.0;0.0}m | ShipRelX={shipRelXLog:+0.0;-0.0;0.0}m | ArmZone=[{armZoneMinLog:F1}..{armZoneMaxLog:F1}]m | cAGL={catchAGL:F1}m | vX={vX:F2} | vY={vY:F2}");
                CompleteMechazillaCatch(rocket, true, trueAGL, catchAGL, xErrToPad, currentPitch, linkedToTower);
                return;
            }

            if (!inCatchCorridor)
            {
                bool onSurfaceTerm = IsRocketOnSurface(rocket);
                bool onWaterTerm = rocket.floating;
                if (onWaterTerm)
                {
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }
                    double maxSuccessSpeedTerm = Math.Max((double)landCatchDescentSpeed * 2.5, 6.0);
                    const float failImpactTiltTermDeg = 20.0f;
                    double totalSpeedTerm = Math.Sqrt(vX * vX + vY * vY);
                    landAbortedByFailure = Mathf.Abs(currentPitch) > failImpactTiltTermDeg || totalSpeedTerm > maxSuccessSpeedTerm * 1.5;
                    AbortAutoLandCutoff(
                        rocket,
                        $"Splashdown | AGL:{trueAGL:F1}m Tilt:{Mathf.Abs(currentPitch):0.#}°",
                        Localization.T(
                            $"Starship Catch: Splashdown darurat di luar jangkauan menara (Err:{xErrToPad:0}m).",
                            $"Starship Catch: Emergency splashdown outside tower range (Err:{xErrToPad:0}m)."));
                    return;
                }
                if (onSurfaceTerm || (trueAGL <= 1.5 && Math.Abs(vY) <= 2.0))
                {
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }
                    if (Mathf.Abs(currentPitch) <= 20.0f)
                    {
                        CompleteTouchdown(rocket);
                    }
                    else
                    {
                        landAbortedByFailure = true;
                        AbortAutoLandCutoff(
                            rocket,
                            $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                            Localization.T(
                                $"Starship Catch GAGAL: Menyentuh permukaan miring ({Mathf.Abs(currentPitch):0.#}°)!",
                                $"Starship Catch FAILED: Tilted ground contact ({Mathf.Abs(currentPitch):0.#}°)!"));
                    }
                    return;
                }
            }

            double armSideSign = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0
                ? Math.Sign(landCatchLastAutoArmOffsetM)
                : 1.0;
            double standoffM = inCatchCorridor ? ComputeStarshipStandoffM(catchAGL) : 0.0;
            double absPadErr = Math.Abs(xErrToPad);
            double aMaxTerm = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.5, 14.7);
            double aNetTerm = Math.Max(1.5, aMaxTerm - g);
            double cosHoverTilt = Math.Max(0.75, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double aThrustVertTerm = Math.Max(g, aMaxTerm * Math.Max(0.25, (double)landSmoothedThrottle) * cosHoverTilt);

            double altForVertEmerg = inCatchCorridor ? Math.Max(1.0, catchAGL) : Math.Max(1.0, trueAGL);
            double reqVertAccelTerm = Math.Max(0.0, (vDown * vDown - 1.5 * 1.5) / (2.0 * altForVertEmerg) + g);
            bool vertEmergencyTerm = effectiveMaxAccel > 0.01 &&
                                     altForVertEmerg > 1.0 &&
                                     vDown > 4.5 &&
                                     reqVertAccelTerm >= 0.78 * effectiveMaxAccel;

            float cmdPitch = 0f;
            float starshipTermThr = 0.30f;
            string subStageTag;

            if (!inCatchCorridor)
            {
                double posTrueAgl = Math.Max(0.0, trueAGL);
                double vYTargetEmerg = -Math.Max(1.5, Math.Min(12.0, posTrueAgl * 0.25 + 1.5));
                double ffEmerg = (vV < vYTargetEmerg - 0.5 && trueAGL > 4.0) ? (0.30 * Math.Abs(vV)) : 0.0;
                subStageTag = "EmergLand";
                float maxTiltEmerg = trueAGL > 15.0 ? 14.0f : (trueAGL > 5.0 && Math.Abs(vX) >= 0.15 ? (float)(((trueAGL - 5.0) / 10.0) * 10.0) : 0f);
                if (vertEmergencyTerm)
                {
                    double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccelTerm / Math.Max(0.1, effectiveMaxAccel) - 0.72) / 0.28));
                    maxTiltEmerg = Math.Min(maxTiltEmerg, Mathf.Lerp(maxTiltEmerg, 0f, (float)urgFrac));
                }
                if (maxTiltEmerg > 0.05f && Math.Abs(vX) >= 0.12)
                {
                    double effAccelEmerg = Math.Max(g * 0.8, effectiveMaxAccel * Math.Max(0.25, (double)landSmoothedThrottle));
                    double aLatEmerg = (-vX) / 0.90;
                    cmdPitch = Mathf.Clamp((float)(Math.Atan2(aLatEmerg, effAccelEmerg) * (180.0 / Math.PI)), -maxTiltEmerg, maxTiltEmerg);
                }
                starshipTermThr = ComputeCatchHoverGateThrottle(
                    vV, vYTargetEmerg, ffEmerg, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt, false);
            }
            else
            {
                ComputeStarshipDescentProfile(catchAGL, aNetTerm, out double vDownDesTerm, out double aFeedTerm);

                if (catchAGL <= 3.5 && absPadErr > 2.2)
                {
                    vDownDesTerm = Math.Max(-1.5, Math.Min(1.5, (catchAGL - 2.5) * 0.75));
                    aFeedTerm = 0.0;
                    subStageTag = catchAGL < 1.5 ? "ClimbBack" : "AlignHold";
                }
                else if (catchAGL < -1.2)
                {
                    vDownDesTerm = -Math.Min(1.5, Math.Max(0.4, (-catchAGL - 1.2) * 0.9 + 0.4));
                    aFeedTerm = 0.0;
                    subStageTag = "ClimbBack";
                }
                else
                {
                    vDownDesTerm = Math.Max(1.2, vDownDesTerm);
                    subStageTag = catchAGL <= 3.0 ? "Straighten" : (catchAGL > 15.0 ? "CatchAlign" : "FinalCatch");
                }

                double aVertCmdTerm = g + aFeedTerm + ((-vY) - vDownDesTerm) * 1.55;
                double cosTermThr = Math.Max(0.82, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                double hoverThrTerm = g / Math.Max(1.0, aMaxTerm * cosTermThr);
                float minTermThr = Mathf.Clamp((float)(hoverThrTerm * 0.48), 0.22f, 0.34f);
                starshipTermThr = Mathf.Clamp((float)(aVertCmdTerm / Math.Max(1.0, aMaxTerm * cosTermThr)), minTermThr, 1.00f);

                cmdPitch = ComputeStarshipLowAltSlidePitch(
                    catchAGL, xErrToPad, vX, currentPitch, g, aThrustVertTerm, armSideSign);
                if (vertEmergencyTerm)
                {
                    double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccelTerm / Math.Max(0.1, effectiveMaxAccel) - 0.72) / 0.28));
                    cmdPitch = Mathf.Lerp(cmdPitch, 0f, (float)urgFrac);
                }
            }

            if (!landBurnPitchInit)
            {
                targetFixedPitch = currentPitch;
                landStarshipPitchSlewVel = 0f;
                landBurnPitchInit = true;
            }

            currentSteering = SteeringMode.FixedPitch;
            float termUprightDot = Vector2.Dot(thrustAxis, localUp);
            if (termUprightDot < 0.25f)
            {
                targetFixedPitch = cmdPitch;
                landStarshipPitchSlewVel = 0f;
            }
            else
            {
                targetFixedPitch = Mathf.DeltaAngle(
                    0f,
                    Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, 0.13f, 24.0f, fdt));
            }
            ApplyStarshipAeroFlapAndFlipAuthority(rocket, targetFixedPitch, currentPitch, catchAGL, 1.0, true, fdt);

            float termAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
            bool termAttitudeHardCutoff = termUprightDot < 0.30f || (!vertEmergencyTerm && termAttErr > 50.0f) || effectiveMaxAccel <= 0.01;
            double altForGimbalFloor = inCatchCorridor ? catchAGL : trueAGL;
            bool needTermGimbalFloor = !termAttitudeHardCutoff && altForGimbalFloor > 12.0 && vV < -2.5 &&
                                       (termAttErr >= 20.0f || (Mathf.Abs(currentPitch) > 15.0f && termAttErr >= 12.0f));
            ManageAutoLandEntryRcs(rocket, termAttErr, true, termAttitudeHardCutoff || needTermGimbalFloor || vertEmergencyTerm || Mathf.Abs(currentPitch) > 3f || (inCatchCorridor && absPadErr > 0.5));

            float appliedThrottle;
            if (termAttitudeHardCutoff)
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
                if (!inCatchCorridor)
                {
                    appliedThrottle = starshipTermThr;
                }
                else
                {
                    float termThrSlew = vertEmergencyTerm ? 4.5f : 2.0f;
                    landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, starshipTermThr, termThrSlew * fdt);
                    appliedThrottle = landSmoothedThrottle;
                }

                if (needTermGimbalFloor)
                {
                    float termHoverThr = effectiveMaxAccel > 0.01 ? (float)(g / effectiveMaxAccel) : 0.4f;
                    float gimbalFloor = Mathf.Lerp(0.20f, 0.32f, Mathf.Clamp01((termAttErr - 12.0f) / 28.0f));
                    if (vV > -6.0)
                        gimbalFloor = Mathf.Min(gimbalFloor, Mathf.Clamp(termHoverThr * 0.65f, 0.12f, 0.25f));
                    if (appliedThrottle < gimbalFloor)
                    {
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, gimbalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.4f * fdt);
                        appliedThrottle = landSmoothedThrottle;
                    }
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
            }
            SetRocketThrottle(rocket, appliedThrottle);

            if ((catchAGL < 155.0 || (!inCatchCorridor && trueAGL < 155.0)) && (Time.fixedTime - landCatchLastTerminalWatchTime) >= 1.5f)
            {
                landCatchLastTerminalWatchTime = Time.fixedTime;
                Debug.Log($"[SFSFlightProgram][StarshipCatch] TerminalWatch: cAGL={catchAGL:F1}m | AGL={trueAGL:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Pad={xErrToPad:F2}m | Standoff={standoffM:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | vX={vX:F2} | vY={vY:F2} | Tilt={currentPitch:F1}° | Thr={appliedThrottle:F2} | TowerFound={towerFound} | InRange={inTowerRange}");
            }

            if (CanUpdateDetailText())
            {
                string tgtTag = !inCatchCorridor ? "Emerg" : (!inTowerRange ? "Approach" : (linkedToTower ? "Tower" : (towerFound ? "StaticTower" : "Pad")));
                CurrentDetailText = $"{subStageTag} [{tgtTag}] | cAGL:{catchAGL:F1}m | Err:{xErrToPad:F1}m | V:{vY:F1} H:{vX:F1} | P:{currentPitch:F1}° | Thr:{Mathf.Clamp01(appliedThrottle) * 100f:0}%";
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
                if (landLastFlipTriggerAlt < 850.0 || landLastFlipTriggerAlt > 1680.0)
                    landLastFlipTriggerAlt = 1480.0;
                starshipCatchTowerGeomSynced = false;
                starshipCatchSyncedArmOffsetM = 0.0;
                starshipCatchSyncedHoverBotAGL = 0.0;
                starshipCatchCachedMastMinX = -17.4;
                starshipCatchCachedMastMaxX = 4.2;
                starshipCatchCachedArmTipX = 35.0;
                starshipCatchHasExactMastBounds = false;
                starshipCatchLastPoweredDriftM = 0.0;
                starshipCatchFilteredPredErr = 0.0;
                starshipCatchFilteredPredErrSeeded = false;
                starshipCatchResolvedFlipAltM = 1220.0;
                starshipCatchTurnIntegral = 0.0;
                starshipCatchPhysWarpDropped = false;
                starshipCatchFailsafeTimer = 0f;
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

            if (!towerFound && landCatchLinkedTowerRocket == null && planet != null && comAboveLocalTerrain <= 450.0 &&
                MechazillaCatchCoordinator.TryFindNearbyStaticTower(
                    rocket, planet, landCatchBaseAngleRad, planetRadius,
                    out Rocket fallbackTower, out double fbTopAGL, out bool fbHasArmAngle, out double fbArmAngleRad,
                    out bool fbHasArmTop, out double fbArmTopAGL))
            {
                landCatchLinkedTowerRocket = fallbackTower;
                towerFound = true;
                landCatchLastTowerTopAGL = fbTopAGL;
                if (fbHasArmAngle)
                {
                    liveTargetAngleRad = fbArmAngleRad - (landCatchOffsetX / Math.Max(1.0, planetRadius));
                    landTargetAngleRad = liveTargetAngleRad;
                    landCatchLastAutoArmOffsetM = -SfsReflectionHelper.WrapAngleRadians(fbArmAngleRad - landCatchBaseAngleRad) * Math.Max(1.0, planetRadius);
                }
                if (fbHasArmTop)
                    landCatchLastResolvedArmTopAGL = fbArmTopAGL;
            }

            double padRadius = planetRadius + targetSurfHeight;
            Double2 baseUp = new Double2(Math.Cos(landCatchBaseAngleRad), Math.Sin(landCatchBaseAngleRad));
            Double2 baseRight = new Double2(baseUp.y, -baseUp.x);
            Double2 baseRefPos = new Double2(padRadius * baseUp.x, padRadius * baseUp.y);
            Double2 padPos = new Double2(padRadius * Math.Cos(liveTargetAngleRad), padRadius * Math.Sin(liveTargetAngleRad));
            double targetRelBaseX = Double2.Dot(new Double2(padPos.x - baseRefPos.x, padPos.y - baseRefPos.y), baseRight);
            double shipRelBaseX = Double2.Dot(new Double2(pos.x - baseRefPos.x, pos.y - baseRefPos.y), baseRight);

            double armZoneMin = starshipCatchCachedMastMaxX;
            double armZoneMax = starshipCatchCachedArmTipX;
            if (landCatchLinkedTowerRocket != null &&
                MechazillaCatchCoordinator.TryGetCachedStaticTowerGeometry(
                    landCatchLinkedTowerRocket, landCatchBaseAngleRad, planetRadius,
                    out double cTopAGL, out double cArmTopAGL, out double cArmOffX,
                    out double cMastMinX, out double cMastMaxX, out double cArmTipX, out bool cHasAutoArm))
            {
                starshipCatchCachedMastMinX = cMastMinX;
                starshipCatchCachedMastMaxX = cMastMaxX;
                starshipCatchCachedArmTipX = cArmTipX;
                starshipCatchHasExactMastBounds = cMastMaxX > cMastMinX + 1.0;

                bool armPointsRight = cArmTipX > cMastMaxX + 2.0;
                bool armPointsLeft = cArmTipX < cMastMinX - 2.0;
                armZoneMin = armPointsRight ? cMastMaxX : (armPointsLeft ? cArmTipX : cMastMinX);
                armZoneMax = armPointsRight ? cArmTipX : (armPointsLeft ? cMastMinX : cMastMaxX);

                if (cHasAutoArm && starshipCatchHasExactMastBounds &&
                    ((armPointsRight && targetRelBaseX < cMastMaxX) ||
                     (armPointsLeft && targetRelBaseX > cMastMinX)))
                {
                    double expectedArmX = armPointsRight
                        ? (cMastMaxX + Math.Max(4.0, (cArmTipX - cMastMaxX) * 0.48))
                        : (cMastMinX - Math.Max(4.0, (cMastMinX - cArmTipX) * 0.48));
                    liveTargetAngleRad = landCatchBaseAngleRad - ((expectedArmX + landCatchOffsetX) / Math.Max(1.0, planetRadius));
                    landTargetAngleRad = liveTargetAngleRad;
                    landCatchLastAutoArmOffsetM = expectedArmX;
                    padPos = new Double2(padRadius * Math.Cos(liveTargetAngleRad), padRadius * Math.Sin(liveTargetAngleRad));
                    targetRelBaseX = Double2.Dot(new Double2(padPos.x - baseRefPos.x, padPos.y - baseRefPos.y), baseRight);
                    Debug.LogWarning($"[SFSFlightProgram][StarshipCatch] ArmXSignGuard corrected target angle -> TargetRelMastX={targetRelBaseX:+0.0;-0.0;0.0}m (expected={expectedArmX:+0.0;-0.0;0.0}m, ArmZone=[{armZoneMin:F1}..{armZoneMax:F1}]m)");
                }

                bool inArmZone = targetRelBaseX >= armZoneMin - 0.5 && targetRelBaseX <= armZoneMax + 0.5;
                if (!starshipCatchTowerGeomSynced ||
                    Math.Abs(landCatchLastAutoArmOffsetM - starshipCatchSyncedArmOffsetM) > 1.0 ||
                    Math.Abs(targetHoverBottomAGL - starshipCatchSyncedHoverBotAGL) > 1.0)
                {
                    starshipCatchTowerGeomSynced = true;
                    starshipCatchSyncedArmOffsetM = landCatchLastAutoArmOffsetM;
                    starshipCatchSyncedHoverBotAGL = targetHoverBottomAGL;
                    landBallisticCacheValid = false;
                    landPredErrDerivSeeded = false;
                    starshipCatchFilteredPredErrSeeded = false;
                    Debug.Log($"[SFSFlightProgram][StarshipCatch] TowerGeomSynced: ArmX={landCatchLastAutoArmOffsetM:F1}m (CacheArmX={cArmOffX:F1}m) | TargetRelMastX={targetRelBaseX:+0.0;-0.0;0.0}m | ArmZone=[{armZoneMin:F1}..{armZoneMax:F1}]m | InArmZone={inArmZone} | ArmTop={resolvedArmAlt:F1}m (Cache={cArmTopAGL:F1}m) | TowerTop={cTopAGL:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Mast=[{cMastMinX:F1},{cMastMaxX:F1}] | ArmTip={cArmTipX:F1}m");
                }
            }

            double deltaPhi = SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - liveTargetAngleRad);
            double signedDistToTarget = deltaPhi * planetRadius;
            double xErrToPad = Math.Abs(deltaPhi) < 0.25
                ? Double2.Dot(new Double2(padPos.x - pos.x, padPos.y - pos.y), rightD)
                : signedDistToTarget;
            landLastPadErrMeters = xErrToPad;
            double vX = Double2.Dot(vel, rightD);
            double vY = Double2.Dot(vel, upD);
            const double starshipCatchTerminalAlt = 75.0;

            double comAbovePad = altSeaLevel - targetSurfHeight;
            double comAboveSafeGround = Math.Min(comAboveLocalTerrain, comAbovePad);
            double comAboveRef = (towerFound || Math.Abs(signedDistToTarget) < 500.0)
                ? comAbovePad
                : comAboveLocalTerrain;

            Vector2 localUp = upD.ToVector2;
            Vector2 velF = vel.ToVector2;
            double vV = vY;
            double vH = vX;
            double vDown = Math.Max(0.0, -vV);
            double totalSpeed = vel.magnitude;

            Vector2 thrustAxis = GetRocketThrustAxis(rocket);
            float currentPitch = Vector2.SignedAngle(thrustAxis, localUp);

            double lowestOffset = ComputeLowestPointOffset(rocket, localUp, Math.Min(comAboveRef, comAboveSafeGround));
            double trueAGL = Math.Max(0.0, comAboveSafeGround - lowestOffset);
            double catchAGL = (comAboveRef - lowestOffset) - targetHoverBottomAGL;
            double effCatchAGL = Math.Max(0.0, catchAGL);
            double simTargetHeight = targetSurfHeight + targetHoverBottomAGL;

            bool inTowerRangeNow = towerFound && Math.Abs(xErrToPad) <= 160.0;

            if (landCatchLinkedTowerRocket != null &&
                (trueAGL <= 300.0 || landPhase == LandingPhase.TerminalAlignment || landPhase == LandingPhase.TouchdownSettle) &&
                (landCatchLinkedTowerRocket.physics == null || landCatchLinkedTowerRocket.physics.PhysicsMode))
            {
                EnsurePassThroughWithTowerOccupants(rocket, landCatchLinkedTowerRocket);
            }

            if (!starshipCatchPhysWarpDropped &&
                catchAGL <= 160.0 &&
                (landPhase == LandingPhase.BellyflopFlip || landPhase == LandingPhase.LandingBurn || landPhase == LandingPhase.TerminalAlignment) &&
                IsPlayerFocusedRocket(rocket))
            {
                SFS.World.WorldTime wtDrop = SFS.World.WorldTime.main;
                if ((wtDrop != null && wtDrop.timewarpIndex > 0) || Time.timeScale > 1.2f)
                {
                    try { wtDrop?.StopTimewarp(false); } catch { }
                }
                starshipCatchPhysWarpDropped = true;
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
                if (landAngVelSeeded && Mathf.Abs(currentTurnOutput) >= 0.50f)
                {
                    if (Mathf.Abs(curAngVel) > 1.5f)
                    {
                        float estRate = Mathf.Clamp(Mathf.Abs(curAngVel) / Mathf.Abs(currentTurnOutput), 2.5f, 35.0f);
                        landObservedTurnRateDeg = Mathf.Lerp(landObservedTurnRateDeg, estRate, 0.18f);
                    }

                    float deltaPitchRate = (-curAngVel) - (-landPrevAngVel);
                    if (deltaPitchRate * currentTurnOutput > 0.02f)
                    {
                        float rawAngAcc = Mathf.Abs(deltaPitchRate) / fdt;
                        float estAlpha = Mathf.Clamp(rawAngAcc / Mathf.Abs(currentTurnOutput), 0.20f, 60.0f);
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

            GetStarshipCatchRealtimeEngineState(
                rocket, thrustAxis,
                out double activeMaxThrustForce, out double activeMaxAccel,
                out double activeMaxMassFlow, out double liveMass,
                out double availableFuelMass, out double minFinalMass,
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
            const float maxSuccessTiltDeg = 12.0f;
            const float failImpactTiltDeg = 20.0f;

            if (activeMaxAccel <= 0.01 && !hasDisabledEngines &&
                (activeEngineCount == 0 ? GetRocketFuelPercent(rocket, false) <= 0.05f : GetRocketFuelPercent(rocket, true) <= 0.05f))
            {
                landAbortedByFailure = !(IsRocketOnSurface(rocket) && Mathf.Abs(currentPitch) <= maxSuccessTiltDeg && totalSpeed <= maxSuccessSpeed);
                AbortAutoLandCutoff(
                    rocket,
                    "Fuel Empty Cutoff | Thr: 0%",
                    Localization.T("Starship Catch: Bahan bakar habis, mesin dimatikan.", "Starship Catch: Out of fuel, engines cut off."));
                return;
            }

            double effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            ComputeEffectiveRotationalAgility(rocket, out double effAngAccelDeg, out double effMaxRateDeg);
            ComputeAdaptivePhaseAltitudes(
                twr, g, vDown, effAngAccelDeg, effMaxRateDeg,
                out _, out _, out _,
                out _, out _, out _,
                out _, out double adaptiveTipOverAlt, out _);

            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;

            if (landPhase != LandingPhase.OrbitalDeorbit)
            {
                bool extremeTiltNearSurface = (onSurface || (trueAGL <= Math.Max(4.0, adaptiveTipOverAlt) && Math.Abs(vV) < 2.5)) &&
                                              !(landPhase == LandingPhase.BellyflopFlip && !onSurface) &&
                                              Mathf.Abs(currentPitch) > failImpactTiltDeg;
                bool unrecoverableRollover = trueAGL < 1.5 && (onSurface || Math.Abs(vV) < 2.0) && Mathf.Abs(currentPitch) > 75f;
                if (extremeTiltNearSurface || unrecoverableRollover)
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

                if (!inTowerRangeNow && landPhase != LandingPhase.TouchdownSettle)
                {
                    double tdVertLimit = Math.Max(AutoLandTuning.TouchdownMaxVertSpeed, (double)landCatchDescentSpeed + 1.2);
                    bool onPadOrGroundContact = onSurface && trueAGL <= 15.0 && vV <= 2.0;
                    bool cleanTouchdown = trueAGL <= AutoLandTuning.TouchdownAglThreshold &&
                                          Math.Abs(vV) <= (double)landCatchDescentSpeed + 1.2 &&
                                          Math.Abs(vH) <= 2.2 &&
                                          Mathf.Abs(currentPitch) <= 15.0f;
                    bool hardOrTiltedGroundImpact = onPadOrGroundContact &&
                                                    (Mathf.Abs(currentPitch) > failImpactTiltDeg ||
                                                     Math.Abs(vH) > 6.5 ||
                                                     Math.Abs(vV) > Math.Max(6.5, tdVertLimit * 2.2));
                    bool groundContact = onPadOrGroundContact && !hardOrTiltedGroundImpact;

                    if (hardOrTiltedGroundImpact)
                    {
                        landAbortedByFailure = true;
                        AbortAutoLandCutoff(
                            rocket,
                            $"Impact | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                            Localization.T(
                                $"Starship Catch GAGAL: Menyentuh permukaan keras/miring ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!",
                                $"Starship Catch FAILED: Hard/tilted ground impact ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!"));
                        return;
                    }

                    if (cleanTouchdown || groundContact)
                    {
                        SetRocketThrottle(rocket, 0f);
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                        autoLandBurnActive = false;
                        autoLandHighAuthSteering = true;
                        landPhase = LandingPhase.TouchdownSettle;
                        landSettleTimer = 0f;
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = 0f;
                        nextDetailTextTime = 0f;
                    }
                }
            }

            if (activeMaxAccel <= 0.01 && !landWarnedNoThrust && landPhase != LandingPhase.TouchdownSettle)
            {
                landWarnedNoThrust = true;
                MsgDrawer.main.Log(Localization.T(
                    hasDisabledEngines
                        ? "Starship Catch: Tidak ada mesin aktif (nyalakan/stage mesin)!"
                        : "Starship Catch: Tidak ada mesin aktif atau bahan bakar habis!",
                    hasDisabledEngines
                        ? "Starship Catch: No active engine enabled!"
                        : "Starship Catch: No active engine or out of fuel!"));
            }

            if (effectiveMaxAccel > 0.01 && twr < AutoLandTuning.LowTwrWarningThreshold && !landWarnedLowTwr && landPhase != LandingPhase.TouchdownSettle)
            {
                landWarnedLowTwr = true;
                MsgDrawer.main.Log(Localization.T(
                    $"Starship Catch: TWR rendah ({twr:0.00}), menyalakan mesin lebih awal.",
                    $"Starship Catch: Low TWR ({twr:0.00}), igniting early."));
            }

            float twrBlend = Mathf.Clamp01((float)((twr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;

            const double expectedHoverslamCos = 0.906;
            double curveCos = landPhase == LandingPhase.TerminalAlignment ? 1.0 : expectedHoverslamCos;
            double accelForPlan = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double thrustForPlan = activeMaxThrustForce > 0.01 ? activeMaxThrustForce : accelForPlan * liveMass;
            double mdotForPlan = activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0;
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - landCatchDescentSpeed), landCatchDescentSpeed, g,
                liveMass, minFinalMass, thrustForPlan * nominalThrottle * curveCos,
                mdotForPlan * nominalThrottle, maxCurveDecel,
                out _, out _, out _);

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out double ap, out double pe);
            GetStarshipOrbitAndCoastWarpAlts(planet, hasAtmo, atmoHeight, out double orbitSafeWarpAlt, out double coastStopAlt, out _);

            double liveAtmoDensity = (hasAtmo && planet != null && altSeaLevel < atmoHeight)
                ? planet.GetAtmosphericDensity(Math.Max(0.0, altSeaLevel))
                : 0.0;
            double surfAtmoDensity = (hasAtmo && planet != null) ? planet.GetAtmosphericDensity(0.0) : 0.0;
            double airDensityRatio = (hasAtmo && surfAtmoDensity > 1e-9)
                ? Math.Max(0.0, liveAtmoDensity / surfAtmoDensity)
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
                float pitchErrDeg = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                if (landPrevVelSeeded && landUnpoweredAtmoTimer >= 0.80f &&
                    aoaOffset <= 13.0f && angVelDeg <= 5.0f && pitchErrDeg <= 8.0f)
                {
                    Double2 aObs = new Double2((vel.x - landPrevVelD.x) / fdt, (vel.y - landPrevVelD.y) / fdt);
                    Double2 aNonGrav = new Double2(aObs.x + upD.x * g, aObs.y + upD.y * g);
                    double aDragMeasured = -(aNonGrav.x * vel.x + aNonGrav.y * vel.y) / totalSpeed;
                    double rawModelDragFactor = GetStarshipBellyDragFactor(false);
                    double rawTailModelFactor = GetStarshipTailDragFactor(false);
                    double liveTrimDragScale = ComputeStarshipCatchTrimDragScale(aoaOffset, rawModelDragFactor, rawTailModelFactor);
                    double aDragModel = ((rawModelDragFactor * liveTrimDragScale) / liveMass) * liveAtmoDensity * totalSpeed * totalSpeed;
                    if (aDragModel >= AutoLandTuning.DragCalibMinModelAccel &&
                        aDragMeasured > 0.20 &&
                        aDragMeasured < aDragModel * 2.5)
                    {
                        double rawRatio = Math.Max(0.92, Math.Min(1.08, aDragMeasured / aDragModel));
                        double alpha = Math.Max(0.004, Math.Min(0.025, fdt / 6.0));
                        double deltaScale = Math.Max(-0.005 * fdt, Math.Min(0.005 * fdt, (rawRatio - landDragScaleFactor) * alpha));
                        landDragScaleFactor = Math.Max(0.92, Math.Min(1.08, landDragScaleFactor + deltaScale));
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

            landDragScaleFactor = GetStarshipCatchClampedDragScale();
            double starshipBellyDrag = GetStarshipCatchBellyDragFactor();
            double postFlipTailDrag = GetStarshipCatchTailDragFactor();
            EvaluateReentryHeating(planet, pos, vel, out float liveAeroTemp, out float minHeatVel);
            ReadRocketThermalState(rocket, out _, out float maxPartHeatRatio);

            double tFlipEst = Math.Max(3.2, Math.Min(5.0, EstimateFlipTimeSeconds(90.0, effAngAccelDeg, 35.0)));
            double vDownNow = Math.Max(45.0, -vY);
            double twrForFlip = g > 0.01 ? ((effectiveMaxAccel > 0.01 ? effectiveMaxAccel : accelForPlan) / g) : 2.0;
            double aNetEff = Math.Max(4.2, (twrForFlip * 0.90 - 1.0) * g);
            double hBurnReq = (vDownNow * vDownNow) / (2.0 * aNetEff);
            double hFlipDrop = Math.Max(180.0, Math.Min(360.0, vDownNow * 3.4 * 0.65));
            double liveFlipAlt = Math.Max(850.0, Math.Min(1720.0, hBurnReq + hFlipDrop + 280.0));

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
                    impactHitsSurface = PredictStarshipCatchImpactWithArc(
                        planet, pos, vel, planetRadius, simTargetHeight,
                        liveMass, starshipBellyDrag, postFlipTailDrag, hasAtmo, atmoHeight,
                        tFlipEst, travelAngleSign,
                        out impactAngleRad, out impactTravelArcRad, out _, out double estDriftM, out double resolvedFlipAltSim,
                        activeMaxThrustForce, activeMaxMassFlow, minFinalMass);
                    starshipCatchResolvedFlipAltM = resolvedFlipAltSim;
                    starshipCatchLastPoweredDriftM = estDriftM;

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

            if (!starshipCatchFilteredPredErrSeeded)
            {
                starshipCatchFilteredPredErr = predictedError;
                starshipCatchFilteredPredErrSeeded = true;
            }
            else if (fdt > 0f)
            {
                double errFilterAlpha = Math.Max(0.01, Math.Min(0.25, fdt / 1.5));
                starshipCatchFilteredPredErr += (predictedError - starshipCatchFilteredPredErr) * errFilterAlpha;
            }

            double resolvedOrCachedFlipAlt = Math.Max(850.0, Math.Min(1720.0, starshipCatchResolvedFlipAltM));
            double flipBlendLow = Math.Max(0.0, Math.Min(1.0, (1760.0 - effCatchAGL) / 500.0));
            double flipTriggerAlt = effCatchAGL > 1760.0
                ? resolvedOrCachedFlipAlt
                : (resolvedOrCachedFlipAlt + (liveFlipAlt - resolvedOrCachedFlipAlt) * flipBlendLow);
            flipTriggerAlt = Math.Max(850.0, Math.Min(1720.0, flipTriggerAlt));
            landLastFlipTriggerAlt = flipTriggerAlt;

            if (vV > 0.0)
                landHasPassedApoapsis = false;
            else if (vV <= -AutoLandTuning.EntryMinDescentSpeed)
                landHasPassedApoapsis = true;

            bool bellyReadyForFlip = !hasAtmo ||
                                     effCatchAGL <= flipTriggerAlt ||
                                     effCatchAGL <= 420.0 ||
                                     catchAGL <= starshipCatchTerminalAlt + 25.0;

            double armSideSignMain = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0 ? Math.Sign(landCatchLastAutoArmOffsetM) : 1.0;
            double deorbitCorridorAngleRadMain = liveTargetAngleRad - ((armSideSignMain * 45.0) / Math.Max(1.0, planetRadius));
            double glideCorridorOffsetM = -armSideSignMain * 45.0;
            double glideCorridorAngleRadMain = liveTargetAngleRad - (glideCorridorOffsetM / Math.Max(1.0, planetRadius));
            double glidePredictedError = impactHitsSurface
                ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - glideCorridorAngleRadMain) * planetRadius
                : SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - glideCorridorAngleRadMain) * planetRadius;

            double travelAngleSignMain = vH >= 0.0 ? -1.0 : 1.0;
            double targetAheadRadMain = SfsReflectionHelper.WrapAngleRadians(deorbitCorridorAngleRadMain - rocketAngleRad) * travelAngleSignMain;
            if (targetAheadRadMain < 0.0)
                targetAheadRadMain += 2.0 * Math.PI;
            double initOvershootMeters = impactHitsSurface
                ? (impactTravelArcRad - targetAheadRadMain) * planetRadius
                : double.PositiveInfinity;
            bool aboveAtmoLargeOvershoot = (!hasAtmo || altSeaLevel > atmoHeight * 1.05) &&
                                           impactHitsSurface &&
                                           targetAheadRadMain < Math.PI * 1.65 &&
                                           initOvershootMeters > 3000.0;
            bool inHealthyOrbit = hasAtmo && pe > atmoHeight + 2000.0;

            if (!landPhaseInitialized)
            {
                RestoreStarshipCatchOccupantPassThrough();
                landPhaseInitialized = true;
                landFlipElapsed = 0f;
                landStarshipPitchSlewVel = 0f;
                smoothedBellyTrimDeg = 0.0;
                bellyTrimIntegralDeg = 0.0;
                starshipCatchAtmoEntryLogged = false;
                landCatchLastBellyGlideLogTime = -999f;
                landCatchLastTerminalWatchTime = -999f;
                starshipCatchLastBurnMidLogTime = -999f;
                landStarshipLoggedMid350 = false;
                landStarshipLoggedMid180 = false;
                landFlipGimbalAssistLatched = false;
                landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;

                if (inHealthyOrbit)
                {
                    landBellyDeorbitDone = false;
                    landPhase = LandingPhase.OrbitalDeorbit;
                }
                else if (catchAGL <= starshipCatchTerminalAlt && vV < 1.0)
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

                Debug.Log($"[SFSFlightProgram][StarshipCatch] Init: phase={landPhase} | Alt={altSeaLevel:0}m | cAGL={catchAGL:0}m | Mass={liveMass:0.0}t | TWR={twr:0.00} | Tower={towerFound}(linked={linkedToTower}) | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmTop={landCatchLastResolvedArmTopAGL:F1}m | ArmEst={resolvedArmAlt:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Pe={pe:0}m | Err={predictedError:0}m | flipAlt={flipTriggerAlt:0}m");
            }

            switch (landPhase)
            {
                case LandingPhase.OrbitalDeorbit:
                case LandingPhase.BoostbackBurn:
                {
                    landPhase = LandingPhase.OrbitalDeorbit;
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;

                    if (!landBellyDeorbitDone && (inHealthyOrbit || !impactHitsSurface || pe > atmoHeight * 0.5 || landDeorbitBurnActive || aboveAtmoLargeOvershoot))
                    {
                        StepStarshipCatchOrbitalDeorbit(
                            rocket, planet, pos, vel, velF, localUp,
                            r, planetRadius, g, altSeaLevel, effCatchAGL, coastStopAlt,
                            liveTargetAngleRad, simTargetHeight, rocketAngleRad,
                            vV, vH, totalSpeed, ap, pe, hasAtmo, atmoHeight,
                            liveMass, activeMaxThrustForce, minHeatVel, liveAeroTemp, maxPartHeatRatio,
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
                        ManageStarshipCatchVacuumRcs(rocket, 0f, true);
                        landDeorbitBurnActive = false;
                        landDeorbitAlignActive = false;
                        landBellyDeorbitDone = true;
                        landBallisticCacheValid = false;
                        landPhase = altSeaLevel > coastStopAlt ? LandingPhase.BellyflopCoast : LandingPhase.BellyflopGlide;
                        landBurnPitchInit = false;
                        smoothedBellyTrimDeg = 0.0;
                        bellyTrimIntegralDeg = 0.0;
                        nextDetailTextTime = 0f;
                        LogStarshipCatchDeorbitExit("catchSkipped", altSeaLevel, ap, pe, predictedError, initOvershootMeters, targetAheadRadMain, impactTravelArcRad, landDragScaleFactor);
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
                        ManageStarshipCatchVacuumRcs(rocket, 0f, true);
                        landPhase = LandingPhase.BellyflopGlide;
                        landBurnPitchInit = false;
                        if (!starshipCatchAtmoEntryLogged)
                        {
                            starshipCatchAtmoEntryLogged = true;
                            bool rcsEntry = rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value;
                            Debug.Log($"[SFSFlightProgram][StarshipCatch] AtmoEntry: Alt={altSeaLevel:0}m | Ap={ap:0}m | Pe={pe:0}m | Err={glidePredictedError:0}m | P={currentPitch:0.0}° | RCS={rcsEntry}");
                        }
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float retroDegCoast = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySignCoast = ResolveStarshipCatchBellySign(vH, retroDegCoast, currentPitch);
                    currentSteering = SteeringMode.FixedPitch;
                    float rawCoastPitch = ComputeStarshipCatchBellyGlidePitch(
                        velF, localUp, bellySignCoast, effCatchAGL, glidePredictedError, landFilteredPredErrDot, vH,
                        maxPartHeatRatio, true, fdt, out _);
                    targetFixedPitch = rawCoastPitch;
                    landBurnPitchInit = true;

                    float coastAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                    ManageStarshipCatchVacuumRcs(rocket, coastAttErr, true);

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
                        if (landAutoPhysWarpActive || starshipCatchPhysWarpDropped)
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
                        starshipCatchLastBurnMidLogTime = -999f;
                        nextDetailTextTime = 0f;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] FlipStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | Err={predictedError:0}m | Drift={starshipCatchLastPoweredDriftM:0}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | D={landDragScaleFactor:0.00} | FlipAlt={flipTriggerAlt:0}m");
                        break;
                    }

                    bool aboveDenseAtmoRcsGate = !hasAtmo || altSeaLevel > atmoHeight * 0.85;
                    if (aboveDenseAtmoRcsGate)
                    {
                        if (rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value)
                            rocket.arrowkeys.rcs.Value = false;
                        landAutoEnabledRcs = false;
                    }

                    if (!starshipCatchAtmoEntryLogged)
                    {
                        starshipCatchAtmoEntryLogged = true;
                        bool rcsEntry = rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] AtmoEntry: Alt={altSeaLevel:0}m | Ap={ap:0}m | Pe={pe:0}m | Err={glidePredictedError:0}m | P={currentPitch:0.0}° | RCS={rcsEntry}");
                    }

                    float retroDegBelly = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    int bellySign = ResolveStarshipCatchBellySign(vH, retroDegBelly, currentPitch);
                    bool holdPureBroadside = hasAtmo && effCatchAGL >= 26500.0;

                    currentSteering = SteeringMode.FixedPitch;
                    double glideCorridorFilteredErr = glidePredictedError;
                    if (starshipCatchFilteredPredErrSeeded)
                        glideCorridorFilteredErr = starshipCatchFilteredPredErr + glideCorridorOffsetM;
                    float rawBellyGlidePitch = ComputeStarshipCatchBellyGlidePitch(
                        velF, localUp, bellySign, effCatchAGL, glideCorridorFilteredErr, landFilteredPredErrDot, vH,
                        maxPartHeatRatio, holdPureBroadside, fdt, out float progradeTrimDeg);
                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, rawBellyGlidePitch, ref landStarshipPitchSlewVel, 0.15f, 12.0f, fdt));

                    if (hasAtmo && altSeaLevel <= 25000.0 && airDensityRatio > 0.002)
                    {
                        ApplyStarshipAeroFlapAndFlipAuthority(rocket, targetFixedPitch, currentPitch, catchAGL, airDensityRatio, false, fdt);
                    }

                    float rawBellyPitchErr = Mathf.DeltaAngle(currentPitch, rawBellyGlidePitch);
                    float bellyGlideErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, targetFixedPitch));
                    float angVelAbsGlide = rocket.rb2d != null ? Mathf.Abs(rocket.rb2d.angularVelocity) : 0f;
                    if (!aboveDenseAtmoRcsGate && rocket.arrowkeys != null && HasUsableRcs(rocket))
                    {
                        bool inMaxQBand = altSeaLevel <= 20000.0;
                        float rcsOnPitchErr = inMaxQBand ? 2.5f : 8.0f;
                        float rcsOnAngVel = inMaxQBand ? 6.0f : 12.0f;
                        float rcsOffPitchErr = inMaxQBand ? 1.0f : 2.5f;
                        float rcsOffAngVel = inMaxQBand ? 1.5f : 2.5f;
                        if (Mathf.Abs(rawBellyPitchErr) > rcsOnPitchErr || angVelAbsGlide > rcsOnAngVel)
                        {
                            if (!rocket.arrowkeys.rcs.Value)
                                rocket.arrowkeys.rcs.Value = true;
                            landAutoEnabledRcs = true;
                        }
                        else if (Mathf.Abs(rawBellyPitchErr) < rcsOffPitchErr && angVelAbsGlide < rcsOffAngVel && landAutoEnabledRcs)
                        {
                            if (rocket.arrowkeys.rcs.Value)
                                rocket.arrowkeys.rcs.Value = false;
                            landAutoEnabledRcs = false;
                        }
                    }
                    StepStarshipCatchTimewarpGuard(rocket, true);

                    if (Time.fixedTime - landCatchLastBellyGlideLogTime >= 4.0f)
                    {
                        landCatchLastBellyGlideLogTime = Time.fixedTime;
                        int glideLogSign = Math.Abs(vH) >= 8.0 ? Math.Sign(vH) : (bellySign != 0 ? bellySign : 1);
                        double alongErrLog = -glidePredictedError * glideLogSign;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BellyGlide: cAGL={catchAGL:0}m | Err={glidePredictedError:0}m | Drift={starshipCatchLastPoweredDriftM:0}m | AlongErr={alongErrLog:0}m | Trim={progradeTrimDeg:+0.0;-0.0;0.0}° | P={currentPitch:0.0}/{rawBellyGlidePitch:0.0}° | vX={vX:0.0} | vY={vY:0.0} | Heat={liveAeroTemp:0}C({maxPartHeatRatio * 100f:0}%) | D={landDragScaleFactor:0.00}");
                    }

                    if (CanUpdateDetailText())
                    {
                        var wtGlide = SFS.World.WorldTime.main;
                        string warpTag = (wtGlide != null && wtGlide.realtimePhysics.Value && wtGlide.timewarpSpeed > 1.01)
                            ? $" [Phys {wtGlide.timewarpSpeed:0}x]"
                            : "";
                        float liveAoA = velF.sqrMagnitude > 4f ? Vector2.Angle(thrustAxis, -velF.normalized) : 90f;
                        CurrentDetailText = $"CatchGlide{warpTag} | cAGL:{SfsReflectionHelper.FormatMeters(effCatchAGL)} | AoA:{liveAoA:0}° | Trim:{progradeTrimDeg:+0.0;-0.0;0.0}° | D:{landDragScaleFactor:0.00} | Err:{SfsReflectionHelper.FormatMeters(glidePredictedError)} | P:{currentPitch:0.#}/{targetFixedPitch:0.#}° | Flip:{SfsReflectionHelper.FormatMeters(flipTriggerAlt)} | Thr:0%";
                    }
                    break;
                }

                case LandingPhase.BellyflopFlip:
                {
                    landFlipElapsed += fdt;
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, starshipCatchPhysWarpDropped ? 1.0 : 3.0);
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;

                    float tiltFromUp = Mathf.Abs(currentPitch);
                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    int vxSignFlip = Math.Abs(vX) > 2.0 ? Math.Sign(vX) : (int)Math.Sign(armSideSignMain);
                    double progradePitchSigned = currentPitch * vxSignFlip;
                    double signedAheadToPad = xErrToPad * vxSignFlip;

                    float cmdPitch = 0f;
                    if (totalSpeed >= 15.0 && vV < -1.0 && Math.Abs(vX) > 15.0 && signedAheadToPad <= 950.0)
                    {
                        cmdPitch = -vxSignFlip * 24.0f;
                    }
                    else if (totalSpeed >= 15.0 && vV < -1.0 && Math.Abs(vX) > 8.0 && signedAheadToPad <= 600.0)
                    {
                        float brakeLead = (float)Math.Max(10.0, Math.Min(24.0, Math.Abs(vX) * 0.22));
                        cmdPitch = -vxSignFlip * brakeLead;
                    }

                    double brakePlanThr = Math.Max(nominalThrottle, 0.88);
                    ComputeVariableMassStoppingDistance(
                        Math.Max(0.0, vDown - landCatchDescentSpeed), landCatchDescentSpeed, g,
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
                    targetFixedPitch = cmdPitch;
                    landStarshipPitchSlewVel = 0f;
                    ApplyStarshipAeroFlapAndFlipAuthority(rocket, targetFixedPitch, currentPitch, catchAGL, airDensityRatio, true, fdt);

                    if (HasUsableRcs(rocket) && !rocket.arrowkeys.rcs.Value)
                    {
                        rocket.arrowkeys.rcs.Value = true;
                        landAutoEnabledRcs = true;
                    }
                    float flipAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    ManageAutoLandEntryRcs(rocket, flipAttErr, true, true);

                    bool calibratedForBurn = (Math.Abs(vX) > 8.0 ? (progradePitchSigned <= 12.0) : (tiltFromUp <= 15.0f)) && uprightDot >= 0.78f;
                    bool lowAltSafetyHandover = landFlipElapsed > 4.2f ||
                                                catchAGL < 650.0 ||
                                                (catchAGL <= starshipCatchTerminalAlt && tiltFromUp <= 30.0f);
                    if (calibratedForBurn || lowAltSafetyHandover)
                    {
                        LandingPhase nextPhase = catchAGL <= starshipCatchTerminalAlt ? LandingPhase.TerminalAlignment : LandingPhase.LandingBurn;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] LandBurnStart: nextPhase={nextPhase} | cAGL={catchAGL:0}m | AGL={trueAGL:0}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | Thr={Mathf.Clamp01(landSmoothedThrottle) * 100f:0}%");
                        landPhase = nextPhase;
                        landBurnPitchInit = true;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        landStarshipLoggedMid350 = false;
                        landStarshipLoggedMid180 = false;
                        starshipCatchLastBurnMidLogTime = -999f;
                        starshipCatchFailsafeTimer = 0f;
                        landCatchLastTerminalWatchTime = -999f;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    float hoverThr = effectiveMaxAccel > 0.01 ? (float)(g / effectiveMaxAccel) : 0.4f;
                    float flipThr = 0f;

                    if (vV > -2.0 || effectiveMaxAccel <= 0.01 || uprightDot <= -0.10f)
                    {
                        flipThr = 0f;
                        landSmoothedThrottle = 0f;
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttlePercent.Value = 0f;
                            rocket.throttle.throttleOn.Value = false;
                        }
                    }
                    else
                    {
                        float baseFlipThr;
                        if (progradePitchSigned > 22.0 && !urgentFlip)
                            baseFlipThr = 0.25f;
                        else
                            baseFlipThr = Mathf.Clamp(Math.Max(0.85f, hoverThr * 1.50f), 0.85f, 0.96f);
                        if (vV > -14.0)
                            baseFlipThr = Mathf.Min(baseFlipThr, Mathf.Clamp(Math.Max(0.22f, hoverThr * 0.72f), 0.16f, 0.38f));

                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, baseFlipThr, AutoLandTuning.ThrottleSlewPerSec * 2.5f * fdt);
                        flipThr = landSmoothedThrottle;
                    }
                    SetRocketThrottle(rocket, flipThr);

                    if (Time.fixedTime - starshipCatchLastBurnMidLogTime >= 1.5f)
                    {
                        starshipCatchLastBurnMidLogTime = Time.fixedTime;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BurnMid: cAGL={catchAGL:F0}m | xErr={xErrToPad:F0}m | vX={vX:F1} | vY={vY:F1} | Tilt={currentPitch:F1}° | CmdP={targetFixedPitch:F1}° | Thr={flipThr:F2}");
                    }

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchFlip", effCatchAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, flipThr);
                    }
                    break;
                }

                case LandingPhase.LandingBurn:
                {
                    ForceStarshipRealtimeWarp(SFS.World.WorldTime.main, starshipCatchPhysWarpDropped ? 1.0 : 3.0);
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

                    double shipArmSideSign = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0
                        ? Math.Sign(landCatchLastAutoArmOffsetM)
                        : 1.0;
                    double shipStandoffM = towerFound ? ComputeStarshipStandoffOffsetM(effCatchAGL, shipArmSideSign) : 0.0;
                    double xErrBurnGuide = xErrToPad + shipStandoffM;

                    double maxGuideRange = Math.Max(1800.0, Math.Min(2400.0, effCatchAGL * 1.80 + 400.0));
                    bool guideToPad = hasGuideFuel && Math.Abs(xErrBurnGuide) <= maxGuideRange;

                    double aMaxBurn = activeMaxThrustForce > 0.01
                        ? (activeMaxThrustForce / Math.Max(1.0, liveMass))
                        : Math.Max(g * 1.5, effectiveMaxAccel);
                    double aNetBurn = Math.Max(1.5, aMaxBurn - g);
                    double cosBurnTilt = Math.Max(0.70, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                    double aThrustVertBurn = Math.Max(g, aMaxBurn * Math.Max(0.25, (double)landSmoothedThrottle) * cosBurnTilt);

                    double effAccelBurn = Math.Max(g * 0.8, effectiveMaxAccel * Math.Max(0.30, (double)landSmoothedThrottle));
                    double pocketM = (effCatchAGL >= 250.0) ? 10.0 : (effCatchAGL <= 160.0 ? 0.0 : 10.0 * ((effCatchAGL - 160.0) / 90.0));
                    double xErrGate = towerFound ? (xErrToPad + shipArmSideSign * pocketM) : xErrToPad;

                    double vXDesBurn;
                    if (!guideToPad)
                    {
                        vXDesBurn = 0.0;
                    }
                    else if ((xErrGate * shipArmSideSign) > 0.0)
                    {
                        const double aPlanStop = 4.6;
                        vXDesBurn = shipArmSideSign * Math.Min(46.0, Math.Sqrt(2.0 * aPlanStop * Math.Abs(xErrGate)));
                        double distLeftOfPad = xErrToPad * shipArmSideSign;
                        if (distLeftOfPad < 160.0 && (vX * shipArmSideSign) > 6.0)
                        {
                            vXDesBurn *= Math.Max(0.0, Math.Min(1.0, distLeftOfPad / 160.0));
                        }
                    }
                    else
                    {
                        const double aPlanSlide = 0.70;
                        double vCapSlide = 11.5;
                        vXDesBurn = -shipArmSideSign * Math.Min(vCapSlide, Math.Sqrt(2.0 * aPlanSlide * Math.Abs(xErrGate)));
                    }

                    if (towerFound)
                    {
                        double openSideDistM = -xErrToPad * shipArmSideSign;
                        double vTowardMast = -vX * shipArmSideSign;
                        if (openSideDistM <= 0.0 && (vTowardMast > 0.0 || effCatchAGL < 300.0))
                        {
                            vXDesBurn = shipArmSideSign * Math.Min(8.0, Math.Sqrt(2.0 * 1.5 * Math.Abs(openSideDistM)) + 1.5);
                        }
                        else if (openSideDistM > 0.0)
                        {
                            double vInwardSafe = Math.Sqrt(2.0 * 0.70 * Math.Max(0.0, openSideDistM));
                            if ((-vXDesBurn * shipArmSideSign) > vInwardSafe)
                                vXDesBurn = -shipArmSideSign * vInwardSafe;
                        }
                    }

                    double aLatHigh = (vXDesBurn - vX) / 0.50 - 0.16 * landFilteredVhDot;

                    if (towerFound)
                    {
                        double distFromRightBurn = -xErrToPad * shipArmSideSign;
                        double vTowardMastBurn = -(vX * shipArmSideSign);
                        if (distFromRightBurn <= 0.0 && (vTowardMastBurn > 0.0 || effCatchAGL < 300.0))
                        {
                            double aPushOut = Math.Max(2.5, 2.0 + Math.Max(0.0, vTowardMastBurn) * 1.2 + Math.Abs(distFromRightBurn) * 0.25);
                            if ((aLatHigh * shipArmSideSign) < aPushOut)
                                aLatHigh = shipArmSideSign * aPushOut;
                        }
                        else if (distFromRightBurn > 0.0 && vTowardMastBurn > 1.0)
                        {
                            double dBrakeMast = (vTowardMastBurn * vTowardMastBurn) / (2.0 * 1.85);
                            if (dBrakeMast >= Math.Max(1.0, distFromRightBurn - 2.0))
                            {
                                double aBrakeReq = (vTowardMastBurn * vTowardMastBurn) / (2.0 * Math.Max(1.0, distFromRightBurn - 1.0));
                                if ((aLatHigh * shipArmSideSign) < aBrakeReq)
                                    aLatHigh = shipArmSideSign * aBrakeReq;
                            }
                        }
                    }

                    bool emergOceanBrake = (xErrToPad * shipArmSideSign) < 150.0 && (vX * shipArmSideSign) > 15.0;
                    double maxHighTilt;
                    if (effCatchAGL > 260.0)
                    {
                        maxHighTilt = emergOceanBrake ? 42.0 : 38.0;
                    }
                    else if (effCatchAGL > 130.0)
                    {
                        maxHighTilt = 18.0 + (38.0 - 18.0) * ((effCatchAGL - 130.0) / 130.0);
                        if (emergOceanBrake && effCatchAGL > 180.0)
                            maxHighTilt = Math.Max(maxHighTilt, 34.0);
                    }
                    else
                    {
                        maxHighTilt = 18.0;
                    }
                    float highAltPitch = Mathf.Clamp((float)(Math.Atan2(aLatHigh, effAccelBurn) * (180.0 / Math.PI)), -(float)maxHighTilt, (float)maxHighTilt);
                    if (towerFound && (xErrToPad * shipArmSideSign) <= 0.0 && (vX * shipArmSideSign) <= 2.0)
                    {
                        double maxInwardBurn = (effCatchAGL <= 300.0) ? 11.0 : 13.0;
                        double maxBrakeBurn = (effCatchAGL <= 300.0) ? 13.0 : 20.0;
                        if ((highAltPitch * shipArmSideSign) < 0.0)
                            highAltPitch = (float)(-shipArmSideSign * Math.Min(maxInwardBurn, Math.Abs((double)highAltPitch)));
                        else
                            highAltPitch = (float)(shipArmSideSign * Math.Min(maxBrakeBurn, Math.Abs((double)highAltPitch)));
                    }

                    bool inBoosterCloneApproach = towerFound &&
                                                  (xErrToPad * shipArmSideSign) <= 0.0 &&
                                                  (vX * shipArmSideSign) <= 0.0 &&
                                                  effCatchAGL <= 430.0;

                    ComputeStarshipDescentProfile(catchAGL, aNetBurn, out double vDownDesBurn, out double aFeedBurn);
                    double aVertCmdBurn = inBoosterCloneApproach
                        ? (g + aFeedBurn + (Math.Max(0.0, -vY) - vDownDesBurn) * 1.45)
                        : (g + aFeedBurn + ((-vY) - vDownDesBurn) * 1.15);
                    double rawThrCmd = aVertCmdBurn / Math.Max(1.0, aMaxBurn * cosBurnTilt);

                    double vTotBurn = Math.Sqrt(vX * vX + vY * vY);
                    double hStopCurrent = (vTotBurn * vTotBurn) / (2.0 * aNetBurn * 0.85) + 45.0;
                    bool forceFullThrottle = hStopCurrent > Math.Max(1.0, catchAGL) * 0.88;
                    if (forceFullThrottle)
                        rawThrCmd = 1.0;

                    float thrCmdBurn = Mathf.Clamp((float)rawThrCmd, inBoosterCloneApproach ? 0.28f : 0.22f, 1.00f);
                    double hoverThrBurn = g / Math.Max(1.0, aMaxBurn * cosBurnTilt);
                    if (guideToPad && effCatchAGL > 140.0 && !forceFullThrottle && !inBoosterCloneApproach)
                    {
                        double vXErr = vXDesBurn - vX;
                        double vXErrMag = Math.Abs(vXErr);
                        bool tiltHelpsLat = (currentPitch * vXErr) > 0.0 && Mathf.Abs(currentPitch) > 10.0f;
                        if (tiltHelpsLat && vXErrMag > 6.0 && vY < -8.0)
                        {
                            double sinTilt = Math.Max(0.22, Math.Abs(Math.Sin(currentPitch * Math.PI / 180.0)));
                            double thrForLat = Math.Min(1.00, Math.Abs(aLatHigh) / Math.Max(1.0, aMaxBurn * sinTilt));
                            float latThrCmd = Mathf.Clamp((float)thrForLat, 0.58f, 1.00f);
                            float boostWeight = Mathf.Clamp01((float)((-vY - 8.0) / 10.0));
                            float boostedThr = Mathf.Lerp(thrCmdBurn, Mathf.Max(thrCmdBurn, latThrCmd), boostWeight);
                            thrCmdBurn = Math.Max(thrCmdBurn, boostedThr);
                        }
                        if (vY > -6.0)
                        {
                            thrCmdBurn = Mathf.Min(thrCmdBurn, (float)(hoverThrBurn * 0.90));
                        }
                    }

                    float lowAltPitch = ComputeStarshipLowAltSlidePitch(
                        catchAGL, xErrToPad, vX, currentPitch, g, aThrustVertBurn, shipArmSideSign);
                    float altLowBlend = 1.0f - SmoothStep01(145.0f, 185.0f, (float)effCatchAGL);

                    float uprightDot = Vector2.Dot(thrustAxis, localUp);
                    bool recoverFlip = uprightDot < 0.35f || Mathf.Abs(currentPitch) > 52.0f;
                    float cmdPitch;
                    if (recoverFlip)
                        cmdPitch = 0f;
                    else if (inBoosterCloneApproach)
                        cmdPitch = lowAltPitch;
                    else if (!guideToPad && Math.Abs(vX) < 0.15)
                        cmdPitch = 0f;
                    else
                        cmdPitch = Mathf.LerpAngle(highAltPitch, lowAltPitch, altLowBlend);

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landStarshipPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    float burnSmoothTime = inBoosterCloneApproach ? 0.13f : 0.12f;
                    float burnMaxRate = inBoosterCloneApproach && !recoverFlip ? 24.0f : (recoverFlip ? 45.0f : 30.0f);
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref landStarshipPitchSlewVel, burnSmoothTime, burnMaxRate, fdt));
                    ApplyStarshipAeroFlapAndFlipAuthority(rocket, targetFixedPitch, currentPitch, catchAGL, airDensityRatio, true, fdt);

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float burnHoverThr = effectiveMaxAccel > 0.01 ? (float)(g / effectiveMaxAccel) : 0.4f;
                    bool burnAttitudeHardCutoff = uprightDot < 0.35f || burnAttErr > 65.0f || effectiveMaxAccel <= 0.01;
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
                        if (!inBoosterCloneApproach && vV < -10.0 && thrCmdBurn < 0.35f)
                            thrCmdBurn = 0.35f;
                        float prevSmoothed = landSmoothedThrottle;
                        float burnSlew = forceFullThrottle ? 4.5f : 2.2f;
                        landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, thrCmdBurn, burnSlew * fdt);
                        float hoverThr = landSmoothedThrottle;
                        if (needBurnGimbalFloor)
                        {
                            float gimbalFloor = Mathf.Lerp(0.24f, 0.42f, Mathf.Clamp01((burnAttErr - 16.0f) / 30.0f));
                            if (vV > -10.0)
                                gimbalFloor = Mathf.Min(gimbalFloor, Mathf.Clamp(burnHoverThr * 0.72f, 0.14f, 0.32f));
                            if (hoverThr < gimbalFloor)
                            {
                                landSmoothedThrottle = Mathf.MoveTowards(prevSmoothed, gimbalFloor, AutoLandTuning.ThrottleSlewPerSec * 1.5f * fdt);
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

                    if (Time.fixedTime - starshipCatchLastBurnMidLogTime >= 1.5f)
                    {
                        starshipCatchLastBurnMidLogTime = Time.fixedTime;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BurnMid: cAGL={catchAGL:F0}m | xErr={xErrToPad:F0}m | vX={vX:F1} | vY={vY:F1} | Tilt={currentPitch:F1}° | CmdP={targetFixedPitch:F1}° | Thr={appliedThrottle:F2}");
                    }
                    if (!landStarshipLoggedMid350 && effCatchAGL <= 350.0)
                    {
                        landStarshipLoggedMid350 = true;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BurnMid: cAGL={catchAGL:F0}m | xErr={xErrToPad:F0}m | vX={vX:F1} | vY={vY:F1} | Tilt={currentPitch:F1}° | CmdP={targetFixedPitch:F1}° | Thr={appliedThrottle:F2}");
                    }
                    if (!landStarshipLoggedMid180 && effCatchAGL <= 180.0)
                    {
                        landStarshipLoggedMid180 = true;
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] BurnMid: cAGL={catchAGL:F0}m | xErr={xErrToPad:F0}m | vX={vX:F1} | vY={vY:F1} | Tilt={currentPitch:F1}° | CmdP={targetFixedPitch:F1}° | Thr={appliedThrottle:F2}");
                    }

                    if ((catchAGL <= 140.0 && Math.Abs(vY) <= 50.0) || catchAGL <= 80.0)
                    {
                        Debug.Log($"[SFSFlightProgram][StarshipCatch] TerminalStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmTop={landCatchLastResolvedArmTopAGL:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | TargetRelMastX={targetRelBaseX:+0.0;-0.0;0.0}m | ShipRelX={shipRelBaseX:+0.0;-0.0;0.0}m | ArmZone=[{armZoneMin:F1}..{armZoneMax:F1}]m | HoverBot={targetHoverBottomAGL:F1}m | xErr={xErrToPad:0}m | vX={vX:0.0}m/s | vY={vY:0.0}m/s | Tilt={currentPitch:0.0}° | TWR={twr:0.00}");
                        landPhase = LandingPhase.TerminalAlignment;
                        starshipCatchFailsafeTimer = 0f;
                        landCatchLastTerminalWatchTime = -999f;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchBurn", effCatchAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, appliedThrottle);
                    }
                    break;
                }

                case LandingPhase.TerminalAlignment:
                {
                    StepStarshipCatchTerminal(
                        rocket,
                        trueAGL,
                        catchAGL,
                        targetHoverBottomAGL,
                        starshipCatchTerminalAlt,
                        xErrToPad,
                        vX,
                        vY,
                        vV,
                        vDown,
                        g,
                        effectiveMaxAccel,
                        currentPitch,
                        thrustAxis,
                        localUp,
                        fdt,
                        towerFound,
                        linkedToTower,
                        resolvedArmAlt,
                        towerCatchBoxRadius);
                    break;
                }

                case LandingPhase.TouchdownSettle:
                default:
                {
                    bool inTowerRangeSettle = towerFound && Math.Abs(xErrToPad) <= 280.0;
                    if (inTowerRangeSettle)
                    {
                        landPhase = LandingPhase.TerminalAlignment;
                        StepStarshipCatchTerminal(
                            rocket,
                            trueAGL,
                            catchAGL,
                            targetHoverBottomAGL,
                            starshipCatchTerminalAlt,
                            xErrToPad,
                            vX,
                            vY,
                            vV,
                            vDown,
                            g,
                            effectiveMaxAccel,
                            currentPitch,
                            thrustAxis,
                            localUp,
                            fdt,
                            towerFound,
                            linkedToTower,
                            resolvedArmAlt,
                            towerCatchBoxRadius);
                        break;
                    }

                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    SetRocketThrottle(rocket, 0f);
                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = 0f;
                        rocket.throttle.throttleOn.Value = false;
                    }
                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = 0f;
                    landSettleTimer += fdt;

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
                                $"Starship Catch GAGAL: Starship terguling saat mendarat ({Mathf.Abs(currentPitch):0.#}°)!",
                                $"Starship Catch FAILED: Starship tipped over at touchdown ({Mathf.Abs(currentPitch):0.#}°)!"));
                    }
                    else if (uprightCalm || (landSettleTimer >= AutoLandTuning.TouchdownSettleMaxSeconds && validTouchdown))
                    {
                        CompleteTouchdown(rocket);
                    }
                    else if (landSettleTimer >= 4.0f && !validTouchdown)
                    {
                        landAbortedByFailure = true;
                        AbortAutoLandCutoff(
                            rocket,
                            $"Touchdown Unstable | Tilt:{Mathf.Abs(currentPitch):0.#}° H:{vH:0.#}m/s",
                            Localization.T(
                                $"Starship Catch GAGAL: Touchdown tidak stabil ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!",
                                $"Starship Catch FAILED: Unstable touchdown ({Mathf.Abs(currentPitch):0.#}°, H:{vH:0.#} m/s)!"));
                    }
                    else if (CanUpdateDetailText())
                    {
                        CurrentDetailText = FormatBellyflopDebugText(
                            "CatchSettle", trueAGL, xErrToPad, currentPitch, targetFixedPitch, flipTriggerAlt, 0f);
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
                    Debug.Log($"[SFSFlightProgram][StarshipCatch] OrbitWatch: Alt={altSeaLevel:0}m | Ap={ap:0}m | Pe={pe:0}m | Spd={totalSpeed:0.0}m/s | Warp={warpWatch:0.#}x | Phys={physWatch} | RCS={rcsWatch} | Thr={thrWatch:0.##} | Turn={turnWatch:0.##} | Focused={focusedWatch}");
                }
            }
        }
    }
}
