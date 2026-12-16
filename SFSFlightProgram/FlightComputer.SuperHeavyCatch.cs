using System;
using System.Collections.Generic;
using System.Text;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        double landCatchLastTowerTopAGL = 0.0;
        double landCatchLastAutoArmOffsetM = 0.0;
        double landCatchLastResolvedArmTopAGL = 0.0;
        double landCatchLastPocketOffsetM = 0.0;
        float superHeavyCatchLastTerminalWatchTime = -999f;
        float superHeavyCatchLastBurnMidLogTime = -999f;
        float superHeavyCatchAntiHoverTimer = 0f;
        float superHeavyCatchHardFailsafeTimer = 0f;
        Rocket boosterEngineCacheRocket = null;
        int boosterEngineCachePartCount = -1;
        readonly List<SFS.Parts.Modules.EngineModule> boosterAllMainEngines = new List<SFS.Parts.Modules.EngineModule>();
        readonly List<SFS.Parts.Modules.EngineModule> boosterCenterEngines = new List<SFS.Parts.Modules.EngineModule>();
        readonly List<SFS.Parts.Modules.EngineModule> boosterOuterEngines = new List<SFS.Parts.Modules.EngineModule>();
        readonly List<SFS.Parts.Modules.EngineModule> boosterUnpairedOuterEngines = new List<SFS.Parts.Modules.EngineModule>();
        readonly List<List<SFS.Parts.Modules.EngineModule>> boosterOuterEnginePairs = new List<List<SFS.Parts.Modules.EngineModule>>();
        readonly List<BoosterEngineEntry> boosterDiscoveredEntries = new List<BoosterEngineEntry>();
        readonly Queue<List<SFS.Parts.Modules.EngineModule>> activeOuterEnginePairsQueue = new Queue<List<SFS.Parts.Modules.EngineModule>>();
        double boosterAllEnginesMaxThrust = 0.0;
        double boosterCenter3MaxThrust = 0.0;
        double boosterAllEnginesMaxMassFlow = 0.0;
        double boosterCenter3MaxMassFlow = 0.0;
        bool boosterSequentialBurnInitialized = false;
        float nextOuterEngineCutTime = 0f;
        float boosterSpinWatchdogTimer = 0f;
        bool boosterGimbalRecoveryCutLogged = false;
        float boosterPitchSlewVel = 0f;
        bool boosterCatchPhysWarpDropped = false;

        struct BoosterEngineEntry
        {
            public SFS.Parts.Modules.EngineModule Module;
            public double LocalX;
            public double MaxForce;
            public double MaxMassFlow;
            public double Torque;
            public bool HasGimbal;
            public string GroupTag;
        }

        static double ComputeBoosterStandoffM(double catchAGL)
        {
            if (catchAGL >= 285.0)
                return 22.0;
            if (catchAGL > 100.0)
                return 22.0 * ((catchAGL - 100.0) / 185.0);
            return 0.0;
        }

        static double ComputeBoosterStandoffOffsetM(double catchAGL, double armSideSign)
        {
            return armSideSign * ComputeBoosterStandoffM(catchAGL);
        }

        static void ComputeBoosterDescentProfile(
            double catchAGL,
            double aNetCur,
            double aNetCenter3,
            out double vDownDes,
            out double aFeed)
        {
            double aEnv3 = Math.Max(3.0, aNetCenter3 * 0.50);
            double aEnvCur = Math.Max(aEnv3, aNetCur * 0.92);
            const double hLow = 4.0;
            const double hRampTop = 40.0;
            const double hHandoffLow = 400.0;
            const double hHandoffHigh = 480.0;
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
            double a2End = aLow + (aEnv3 - aLow) * (seg2 / (hRampTop - hLow));
            integral += seg2 * 0.5 * (aLow + a2End);

            if (h <= hRampTop)
            {
                aFeed = a2End;
                vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
                return;
            }

            double seg3 = Math.Min(h, hHandoffLow) - hRampTop;
            integral += seg3 * aEnv3;

            if (h <= hHandoffLow)
            {
                aFeed = aEnv3;
                vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
                return;
            }

            double seg4 = Math.Min(h, hHandoffHigh) - hHandoffLow;
            double a4End = aEnv3 + (aEnvCur - aEnv3) * (seg4 / (hHandoffHigh - hHandoffLow));
            integral += seg4 * 0.5 * (aEnv3 + a4End);

            if (h <= hHandoffHigh)
            {
                aFeed = a4End;
                vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
                return;
            }

            double seg5 = h - hHandoffHigh;
            integral += seg5 * aEnvCur;
            aFeed = aEnvCur;
            vDownDes = Math.Sqrt(v0 * v0 + 2.0 * integral);
        }

        static double ComputeBoosterTGoToAlign(double catchAGL, double vDown, double aNetCur, double aNetCenter3)
        {
            const double hAlign = 10.0;
            const double hHandoff = 420.0;
            ComputeBoosterDescentProfile(hHandoff, aNetCur, aNetCenter3, out double vHandoff, out _);
            ComputeBoosterDescentProfile(hAlign, aNetCur, aNetCenter3, out double vAlign, out _);
            if (catchAGL <= hAlign)
                return 2.6;
            if (catchAGL <= hHandoff)
                return Math.Max(2.0, 2.0 * (catchAGL - hAlign) / Math.Max(4.0, vDown + vAlign));
            double d1 = catchAGL - hHandoff;
            double t1Dist = 2.0 * d1 / Math.Max(12.0, vDown + vHandoff);
            double t1MinByCurDecel = Math.Max(0.0, vDown - vHandoff) / Math.Max(3.5, aNetCur * 0.95);
            double t1 = Math.Max(t1Dist, t1MinByCurDecel);
            double t2 = 2.0 * (hHandoff - hAlign) / Math.Max(8.0, vHandoff + vAlign);
            return t1 + t2;
        }

        static float ComputeBoosterHighAltRetroPitch(
            float retroPitch,
            double catchAGL,
            double xErrToPad,
            double vX,
            double vDown,
            double aNetCur,
            double armSideSign)
        {
            const double hHandoff = 420.0;
            double xHandoffTarget = -armSideSign * 42.0;
            double xErrToHandoff = xErrToPad - xHandoffTarget;
            double dyH = Math.Max(120.0, catchAGL - hHandoff);
            double vXSlope = (xErrToHandoff / dyH) * vDown;
            double aLatCap = 3.8 + (Math.Max(3.8, aNetCur * 0.30) - 3.8) * SmoothStep01(600.0f, 2000.0f, (float)catchAGL);
            double vXSafeCap = Math.Sqrt(16.0 * 16.0 + 2.0 * aLatCap * Math.Abs(xErrToHandoff));
            if (Math.Abs(vXSlope) > vXSafeCap)
                vXSlope = Math.Sign(vXSlope) * vXSafeCap;
            double vXErr = vXSlope - vX;
            bool mastOvershootGuard = (vX * armSideSign) < -14.0 && (-xErrToPad * armSideSign) < 70.0;
            float maxTrimPos = mastOvershootGuard ? 15.0f : 11.0f;
            float minTrimNeg = mastOvershootGuard ? -15.0f : -8.0f;
            float trimDeg = armSideSign >= 0.0
                ? Mathf.Clamp((float)(vXErr * 0.28), -8.0f, maxTrimPos)
                : Mathf.Clamp((float)(vXErr * 0.28), minTrimNeg, 8.0f);
            float minOverall = armSideSign >= 0.0 ? -14.0f : (mastOvershootGuard ? -25.0f : -24.0f);
            float maxOverall = armSideSign >= 0.0 ? (mastOvershootGuard ? 25.0f : 24.0f) : 14.0f;
            return Mathf.Clamp(retroPitch + trimDeg, minOverall, maxOverall);
        }

        static float ComputeBoosterLowAltSlidePitch(
            double catchAGL,
            double xErrToPad,
            double vX,
            float currentPitch,
            double g,
            double aThrustVertActual,
            double armSideSign)
        {
            double standoffM = ComputeBoosterStandoffM(catchAGL);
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

        void ResetBoosterSequentialEngineState()
        {
            boosterSequentialBurnInitialized = false;
            nextOuterEngineCutTime = 0f;
            boosterSpinWatchdogTimer = 0f;
            boosterGimbalRecoveryCutLogged = false;
            boosterPitchSlewVel = 0f;
            boosterCatchPhysWarpDropped = false;
            superHeavyCatchLastBurnMidLogTime = -999f;
            activeOuterEnginePairsQueue.Clear();
            superHeavyCatchAntiHoverTimer = 0f;
            superHeavyCatchHardFailsafeTimer = 0f;
        }

        int CountQueuedOuterEngines()
        {
            int count = 0;
            foreach (List<SFS.Parts.Modules.EngineModule> pair in activeOuterEnginePairsQueue)
            {
                if (pair != null)
                    count += pair.Count;
            }
            return count;
        }

        bool HasAnyActiveOuterEngine()
        {
            for (int i = 0; i < boosterOuterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterOuterEngines[i];
                if (eng != null && eng.engineOn != null && eng.engineOn.Value)
                    return true;
            }
            return false;
        }

        int CutAllOuterEnginesToCenter3()
        {
            for (int i = 0; i < boosterCenterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterCenterEngines[i];
                if (eng != null && eng.engineOn != null && !eng.engineOn.Value)
                    eng.engineOn.Value = true;
            }
            int cutCount = 0;
            for (int i = 0; i < boosterOuterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterOuterEngines[i];
                if (eng != null && eng.engineOn != null && eng.engineOn.Value)
                {
                    eng.engineOn.Value = false;
                    cutCount++;
                }
            }
            activeOuterEnginePairsQueue.Clear();
            return cutCount;
        }

        void EnqueueOuterEnginePairsAndIgnite()
        {
            for (int i = 0; i < boosterCenterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterCenterEngines[i];
                if (eng != null && eng.engineOn != null)
                    eng.engineOn.Value = true;
            }
            for (int i = 0; i < boosterOuterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterOuterEngines[i];
                if (eng != null && eng.engineOn != null)
                    eng.engineOn.Value = true;
            }
            activeOuterEnginePairsQueue.Clear();
            for (int i = 0; i < boosterOuterEnginePairs.Count; i++)
            {
                List<SFS.Parts.Modules.EngineModule> srcPair = boosterOuterEnginePairs[i];
                if (srcPair == null || srcPair.Count == 0)
                    continue;
                List<SFS.Parts.Modules.EngineModule> activePair = new List<SFS.Parts.Modules.EngineModule>();
                for (int j = 0; j < srcPair.Count; j++)
                {
                    SFS.Parts.Modules.EngineModule eng = srcPair[j];
                    if (eng != null && eng.engineOn != null)
                        activePair.Add(eng);
                }
                if (activePair.Count > 0)
                    activeOuterEnginePairsQueue.Enqueue(activePair);
            }
        }

        void DiscoverBoosterEngines(Rocket rocket, Vector2 thrustAxis, bool forceRefresh = false)
        {
            if (rocket == null || rocket.partHolder == null)
                return;

            int partCount = rocket.partHolder.parts != null ? rocket.partHolder.parts.Count : 0;
            if (!forceRefresh &&
                boosterEngineCacheRocket == rocket &&
                boosterEngineCachePartCount == partCount &&
                boosterAllMainEngines.Count > 0)
            {
                bool cacheIntact = true;
                for (int i = 0; i < boosterAllMainEngines.Count; i++)
                {
                    if (boosterAllMainEngines[i] == null)
                    {
                        cacheIntact = false;
                        break;
                    }
                }
                if (cacheIntact)
                    return;
            }

            boosterAllMainEngines.Clear();
            boosterCenterEngines.Clear();
            boosterOuterEngines.Clear();
            boosterUnpairedOuterEngines.Clear();
            boosterOuterEnginePairs.Clear();
            boosterDiscoveredEntries.Clear();
            boosterAllEnginesMaxThrust = 0.0;
            boosterCenter3MaxThrust = 0.0;
            boosterAllEnginesMaxMassFlow = 0.0;
            boosterCenter3MaxMassFlow = 0.0;
            boosterEngineCacheRocket = rocket;
            boosterEngineCachePartCount = partCount;

            RefreshLandingComponentCache(rocket);
            SFS.Parts.Modules.EngineModule[] rawEngines = cachedEngines != null
                ? cachedEngines
                : rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>();
            if (rawEngines == null || rawEngines.Length == 0)
                return;

            Vector2 com = rocket.rb2d != null
                ? rocket.rb2d.worldCenterOfMass
                : (rocket.transform != null ? (Vector2)rocket.transform.position : Vector2.zero);
            Vector2 thrustRight = new Vector2(thrustAxis.y, -thrustAxis.x);
            if (thrustRight.sqrMagnitude < 1e-6f)
                thrustRight = Vector2.right;
            else
                thrustRight.Normalize();

            double ispMult = 1.0;
            try
            {
                if (SFS.Base.worldBase != null && SFS.Base.worldBase.settings != null && SFS.Base.worldBase.settings.difficulty != null)
                {
                    double rawIspMult = SFS.Base.worldBase.settings.difficulty.IspMultiplier;
                    if (IsFinite(rawIspMult) && rawIspMult > 0.05)
                        ispMult = rawIspMult;
                }
            }
            catch { }

            List<BoosterEngineEntry> entries = new List<BoosterEngineEntry>();
            for (int i = 0; i < rawEngines.Length; i++)
            {
                SFS.Parts.Modules.EngineModule eng = rawEngines[i];
                if (eng == null || eng.gameObject == null || eng.transform == null || !eng.gameObject.activeInHierarchy || eng.engineOn == null)
                    continue;

                bool canFlow = true;
                try
                {
                    if (eng.source != null)
                        canFlow = eng.source.CanFlow(silentRcsLogger);
                }
                catch
                {
                    canFlow = false;
                }
                if (!canFlow)
                    continue;

                Vector2 worldForce = ComputeEngineWorldForce(eng, 1f);
                if (!IsFinite(worldForce) || worldForce.sqrMagnitude <= 1e-4f)
                    continue;

                double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                float alignCos = Vector2.Dot(worldForce.normalized, thrustAxis);
                if (!IsFinite(alignedForce) || alignedForce <= 0.01 || alignCos < 0.70f)
                    continue;

                Vector2 localThrustPos = eng.thrustPosition != null ? eng.thrustPosition.Value : Vector2.zero;
                if (!IsFinite(localThrustPos))
                    localThrustPos = Vector2.zero;
                Vector2 worldThrustPos = rocket.rb2d != null
                    ? rocket.rb2d.GetRelativePoint(Transform_Utility.LocalToLocalPoint(eng.transform, rocket.rb2d, localThrustPos))
                    : (Vector2)eng.transform.TransformPoint((Vector3)localThrustPos);
                if (!IsFinite(worldThrustPos))
                    worldThrustPos = (Vector2)eng.transform.position;

                Vector2 r = worldThrustPos - com;
                double tau = (double)r.x * (double)worldForce.y - (double)r.y * (double)worldForce.x;
                double localX = Vector2.Dot(r, thrustRight);
                bool hasGimbal = eng.hasGimbal && (eng.gimbalOn == null || eng.gimbalOn.Value);
                float ispVal = eng.ISP != null ? eng.ISP.Value : 0f;
                double engMdot = (IsFinite(ispVal) && ispVal > 1.0f)
                    ? ((double)worldForce.magnitude / (9.8 * Math.Max(1.0, (double)ispVal * ispMult)))
                    : 0.0;

                entries.Add(new BoosterEngineEntry
                {
                    Module = eng,
                    LocalX = localX,
                    MaxForce = alignedForce,
                    MaxMassFlow = engMdot,
                    Torque = tau,
                    HasGimbal = hasGimbal,
                    GroupTag = "Unassigned"
                });
                boosterAllMainEngines.Add(eng);
                boosterAllEnginesMaxThrust += alignedForce;
                boosterAllEnginesMaxMassFlow += engMdot;
            }

            if (entries.Count == 0)
                return;

            int centerCount = Math.Min(3, entries.Count);
            List<int> byAbsX = new List<int>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                byAbsX.Add(i);
            byAbsX.Sort((a, b) => Math.Abs(entries[a].LocalX).CompareTo(Math.Abs(entries[b].LocalX)));

            List<int> candIndices = new List<int>();
            int initialLimit = Math.Min(12, byAbsX.Count);
            for (int i = 0; i < initialLimit; i++)
                candIndices.Add(byAbsX[i]);
            for (int i = 0; i < byAbsX.Count && candIndices.Count < 15; i++)
            {
                int idx = byAbsX[i];
                if (entries[idx].HasGimbal && !candIndices.Contains(idx))
                    candIndices.Add(idx);
            }

            int[] chosenCenter = new int[centerCount];
            for (int k = 0; k < centerCount; k++)
                chosenCenter[k] = candIndices[k];

            bool hasBest = false;
            bool bestWellBal = false;
            int bestGim = -1;
            double bestOffsetM = double.MaxValue;
            double bestAbsX = double.MaxValue;

            if (centerCount == 1)
            {
                for (int i0 = 0; i0 < candIndices.Count; i0++)
                {
                    BoosterEngineEntry e0 = entries[candIndices[i0]];
                    double offsetM = Math.Abs(e0.Torque) / Math.Max(0.01, e0.MaxForce);
                    bool wellBal = offsetM <= 0.08;
                    int gim = e0.HasGimbal ? 1 : 0;
                    double sumAbsX = Math.Abs(e0.LocalX);
                    if (!hasBest ||
                        (wellBal != bestWellBal ? wellBal :
                        (wellBal
                            ? (gim != bestGim ? gim > bestGim : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : sumAbsX < bestAbsX))
                            : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : (gim != bestGim ? gim > bestGim : sumAbsX < bestAbsX)))))
                    {
                        hasBest = true;
                        bestWellBal = wellBal;
                        bestGim = gim;
                        bestOffsetM = offsetM;
                        bestAbsX = sumAbsX;
                        chosenCenter[0] = candIndices[i0];
                    }
                }
            }
            else if (centerCount == 2)
            {
                for (int i0 = 0; i0 < candIndices.Count; i0++)
                {
                    for (int i1 = i0 + 1; i1 < candIndices.Count; i1++)
                    {
                        BoosterEngineEntry e0 = entries[candIndices[i0]];
                        BoosterEngineEntry e1 = entries[candIndices[i1]];
                        double offsetM = Math.Abs(e0.Torque + e1.Torque) / Math.Max(0.01, e0.MaxForce + e1.MaxForce);
                        bool wellBal = offsetM <= 0.08;
                        int gim = (e0.HasGimbal ? 1 : 0) + (e1.HasGimbal ? 1 : 0);
                        double sumAbsX = Math.Abs(e0.LocalX) + Math.Abs(e1.LocalX);
                        if (!hasBest ||
                            (wellBal != bestWellBal ? wellBal :
                            (wellBal
                                ? (gim != bestGim ? gim > bestGim : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : sumAbsX < bestAbsX))
                                : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : (gim != bestGim ? gim > bestGim : sumAbsX < bestAbsX)))))
                        {
                            hasBest = true;
                            bestWellBal = wellBal;
                            bestGim = gim;
                            bestOffsetM = offsetM;
                            bestAbsX = sumAbsX;
                            chosenCenter[0] = candIndices[i0];
                            chosenCenter[1] = candIndices[i1];
                        }
                    }
                }
            }
            else
            {
                for (int i0 = 0; i0 < candIndices.Count; i0++)
                {
                    for (int i1 = i0 + 1; i1 < candIndices.Count; i1++)
                    {
                        for (int i2 = i1 + 1; i2 < candIndices.Count; i2++)
                        {
                            BoosterEngineEntry e0 = entries[candIndices[i0]];
                            BoosterEngineEntry e1 = entries[candIndices[i1]];
                            BoosterEngineEntry e2 = entries[candIndices[i2]];
                            double sumTau = e0.Torque + e1.Torque + e2.Torque;
                            double sumForce = Math.Max(0.01, e0.MaxForce + e1.MaxForce + e2.MaxForce);
                            double offsetM = Math.Abs(sumTau) / sumForce;
                            bool wellBal = offsetM <= 0.08;
                            int gim = (e0.HasGimbal ? 1 : 0) + (e1.HasGimbal ? 1 : 0) + (e2.HasGimbal ? 1 : 0);
                            double sumAbsX = Math.Abs(e0.LocalX) + Math.Abs(e1.LocalX) + Math.Abs(e2.LocalX);
                            if (!hasBest ||
                                (wellBal != bestWellBal ? wellBal :
                                (wellBal
                                    ? (gim != bestGim ? gim > bestGim : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : sumAbsX < bestAbsX))
                                    : (Math.Abs(offsetM - bestOffsetM) > 0.005 ? offsetM < bestOffsetM : (gim != bestGim ? gim > bestGim : sumAbsX < bestAbsX)))))
                            {
                                hasBest = true;
                                bestWellBal = wellBal;
                                bestGim = gim;
                                bestOffsetM = offsetM;
                                bestAbsX = sumAbsX;
                                chosenCenter[0] = candIndices[i0];
                                chosenCenter[1] = candIndices[i1];
                                chosenCenter[2] = candIndices[i2];
                            }
                        }
                    }
                }
            }

            bool[] isCenter = new bool[entries.Count];
            for (int k = 0; k < centerCount; k++)
            {
                int idx = chosenCenter[k];
                isCenter[idx] = true;
                BoosterEngineEntry entry = entries[idx];
                entry.GroupTag = "Center";
                entries[idx] = entry;
                boosterCenterEngines.Add(entry.Module);
                boosterCenter3MaxThrust += entry.MaxForce;
                boosterCenter3MaxMassFlow += entry.MaxMassFlow;
            }

            List<int> negOuter = new List<int>();
            List<int> posOuter = new List<int>();
            for (int i = 0; i < entries.Count; i++)
            {
                if (isCenter[i])
                    continue;
                if (entries[i].Torque < 0.0)
                    negOuter.Add(i);
                else
                    posOuter.Add(i);
            }

            negOuter.Sort((a, b) => Math.Abs(entries[b].Torque).CompareTo(Math.Abs(entries[a].Torque)));
            bool[] posUsed = new bool[posOuter.Count];

            for (int i = 0; i < negOuter.Count; i++)
            {
                int leftIdx = negOuter[i];
                BoosterEngineEntry leftEntry = entries[leftIdx];
                int bestPosListIdx = -1;
                double bestPairResid = double.MaxValue;

                for (int j = 0; j < posOuter.Count; j++)
                {
                    if (posUsed[j])
                        continue;
                    BoosterEngineEntry rightEntry = entries[posOuter[j]];
                    double maxAbsTau = Math.Max(Math.Abs(leftEntry.Torque), Math.Abs(rightEntry.Torque));
                    double tauTol = Math.Max(0.03 * maxAbsTau, 0.03 * Math.Max(leftEntry.MaxForce, rightEntry.MaxForce) * 0.5);
                    double forceTol = 0.05 * Math.Max(leftEntry.MaxForce, rightEntry.MaxForce);
                    double resid = Math.Abs(leftEntry.Torque + rightEntry.Torque);
                    if (resid <= tauTol && Math.Abs(leftEntry.MaxForce - rightEntry.MaxForce) <= forceTol && resid < bestPairResid)
                    {
                        bestPairResid = resid;
                        bestPosListIdx = j;
                    }
                }

                if (bestPosListIdx >= 0)
                {
                    posUsed[bestPosListIdx] = true;
                    int rightIdx = posOuter[bestPosListIdx];
                    BoosterEngineEntry rightEntry = entries[rightIdx];
                    int pairNum = boosterOuterEnginePairs.Count + 1;
                    string tag = $"OuterPair#{pairNum}";
                    leftEntry.GroupTag = tag;
                    rightEntry.GroupTag = tag;
                    entries[leftIdx] = leftEntry;
                    entries[rightIdx] = rightEntry;

                    List<SFS.Parts.Modules.EngineModule> pair = new List<SFS.Parts.Modules.EngineModule>
                    {
                        leftEntry.Module,
                        rightEntry.Module
                    };
                    boosterOuterEnginePairs.Add(pair);
                    boosterOuterEngines.Add(leftEntry.Module);
                    boosterOuterEngines.Add(rightEntry.Module);
                }
                else
                {
                    leftEntry.GroupTag = "OuterGroup";
                    entries[leftIdx] = leftEntry;
                    boosterUnpairedOuterEngines.Add(leftEntry.Module);
                    boosterOuterEngines.Add(leftEntry.Module);
                }
            }

            for (int j = 0; j < posOuter.Count; j++)
            {
                if (posUsed[j])
                    continue;
                int rightIdx = posOuter[j];
                BoosterEngineEntry rightEntry = entries[rightIdx];
                rightEntry.GroupTag = "OuterGroup";
                entries[rightIdx] = rightEntry;
                boosterUnpairedOuterEngines.Add(rightEntry.Module);
                boosterOuterEngines.Add(rightEntry.Module);
            }

            for (int i = 0; i < entries.Count; i++)
                boosterDiscoveredEntries.Add(entries[i]);
            boosterDiscoveredEntries.Sort((a, b) => a.LocalX.CompareTo(b.LocalX));
        }

        void LogBoosterEngineSymmetryDiagnostic()
        {
            if (boosterDiscoveredEntries.Count == 0)
                return;

            double allTau = 0.0;
            double c3Tau = 0.0;
            StringBuilder mapSb = new StringBuilder();
            for (int i = 0; i < boosterDiscoveredEntries.Count; i++)
            {
                BoosterEngineEntry e = boosterDiscoveredEntries[i];
                allTau += e.Torque;
                if (e.GroupTag == "Center")
                    c3Tau += e.Torque;
                if (i > 0)
                    mapSb.Append("; ");
                mapSb.Append($"[{i}] x={e.LocalX:+0.00;-0.00;0.00}m F={e.MaxForce:0.0} tau={e.Torque:+0.0;-0.0;0.0} gim={(e.HasGimbal ? 1 : 0)} grp={e.GroupTag}");
            }

            double remTau = allTau;
            StringBuilder stepsSb = new StringBuilder();
            stepsSb.Append($"All={remTau:+0.0;-0.0;0.0}");
            for (int p = 0; p < boosterOuterEnginePairs.Count; p++)
            {
                List<SFS.Parts.Modules.EngineModule> pair = boosterOuterEnginePairs[p];
                double pairTau = 0.0;
                for (int k = 0; k < pair.Count; k++)
                {
                    for (int eIdx = 0; eIdx < boosterDiscoveredEntries.Count; eIdx++)
                    {
                        if (boosterDiscoveredEntries[eIdx].Module == pair[k])
                        {
                            pairTau += boosterDiscoveredEntries[eIdx].Torque;
                            break;
                        }
                    }
                }
                remTau -= pairTau;
                stepsSb.Append($" -> CutP{p + 1}={remTau:+0.0;-0.0;0.0}");
            }
            stepsSb.Append($" -> Center3={c3Tau:+0.0;-0.0;0.0}");

            Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] EngineMap: {mapSb}");
            Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] TorqueCheck: AllTau={allTau:+0.0;-0.0;0.0} | Center3Tau={c3Tau:+0.0;-0.0;0.0} | Pairs={boosterOuterEnginePairs.Count} | Unpaired={boosterUnpairedOuterEngines.Count} | StepStates=[{stepsSb}]");
        }

        void StartBoosterLandingBurn(
            Rocket rocket,
            Vector2 thrustAxis,
            double liveMass,
            double g,
            double catchAGL,
            double xErrToPad,
            double predictedError,
            double vX,
            double vY,
            double burnTriggerAlt)
        {
            DiscoverBoosterEngines(rocket, thrustAxis, true);
            EnqueueOuterEnginePairsAndIgnite();
            LogBoosterEngineSymmetryDiagnostic();

            boosterSequentialBurnInitialized = true;
            nextOuterEngineCutTime = Time.time + 0.60f;
            boosterSpinWatchdogTimer = 0f;
            boosterGimbalRecoveryCutLogged = false;
            superHeavyCatchLastBurnMidLogTime = -999f;
            landPhase = LandingPhase.LandingBurn;
            landBurnPitchInit = false;
            landVertDerivSeeded = false;
            landPrevVertVelErr = 0.0;
            landFilteredVertErrDot = 0.0;
            landSmoothedThrottle = 1.0f;
            landBurnEngineLatched = true;
            if (boosterAllMainEngines.Count > 0 && boosterAllEnginesMaxThrust > 0.01)
            {
                landPrevActiveEngineCount = boosterAllMainEngines.Count;
                landPrevActiveThrust = boosterAllEnginesMaxThrust;
            }
            SetRocketThrottle(rocket, 1.0f);
            nextDetailTextTime = 0f;

            double allTwr = (boosterAllEnginesMaxThrust > 0.01 && liveMass > 0.05 && g > 0.01)
                ? (boosterAllEnginesMaxThrust / (liveMass * g))
                : 0.0;
            Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] LandBurnStart: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | Err={predictedError:0}m | vX={vX:0.0} | vY={vY:0.0} | burnTrigAlt={burnTriggerAlt:0}m | Engines={boosterAllMainEngines.Count}(center={boosterCenterEngines.Count},outer={boosterOuterEngines.Count},pairs={boosterOuterEnginePairs.Count},unpaired={boosterUnpairedOuterEngines.Count}) | AllTWR={allTwr:0.00}");
        }

        bool TryStepBoosterOuterEngineShutdown(
            Rocket rocket,
            Vector2 thrustAxis,
            double catchAGL,
            double vX,
            double vY,
            double liveMass,
            double g,
            double activeMaxThrustForce,
            float currentPitch,
            bool initializeIfNeeded)
        {
            if (!boosterSequentialBurnInitialized)
            {
                if (!initializeIfNeeded)
                    return false;

                DiscoverBoosterEngines(rocket, thrustAxis, true);
                EnqueueOuterEnginePairsAndIgnite();
                LogBoosterEngineSymmetryDiagnostic();
                boosterSequentialBurnInitialized = true;
                nextOuterEngineCutTime = Time.time + 0.60f;
                boosterSpinWatchdogTimer = 0f;
                boosterGimbalRecoveryCutLogged = false;
                landSmoothedThrottle = 1.0f;
                SetRocketThrottle(rocket, 1.0f);
                return true;
            }

            bool anyChanged = false;
            for (int i = 0; i < boosterCenterEngines.Count; i++)
            {
                SFS.Parts.Modules.EngineModule eng = boosterCenterEngines[i];
                if (eng != null && eng.engineOn != null && !eng.engineOn.Value)
                {
                    eng.engineOn.Value = true;
                    anyChanged = true;
                }
            }

            if (!HasAnyActiveOuterEngine())
            {
                activeOuterEnginePairsQueue.Clear();
                return anyChanged;
            }

            if (Time.time < nextOuterEngineCutTime)
                return anyChanged;

            double pitchCos = Math.Cos(Math.Min(0.35, Math.Abs(currentPitch) * Math.PI / 180.0));
            double aMaxCenter3 = boosterCenter3MaxThrust > 0.01
                ? (boosterCenter3MaxThrust / Math.Max(1.0, liveMass))
                : (activeMaxThrustForce / Math.Max(1.0, liveMass));
            double twrCenter3 = aMaxCenter3 / Math.Max(0.1, g);
            double aNetCenter3 = aMaxCenter3 * pitchCos - g;
            double vDown = Math.Max(0.0, -vY);
            double hMargin3 = Math.Min(16.0, Math.Max(6.0, catchAGL * 0.05));
            double hStopCenter3 = aNetCenter3 > 1.8
                ? ((vDown * vDown) / (2.0 * (aNetCenter3 * 0.82)) + hMargin3)
                : 1e9;

            bool center3NormalHandoff = aNetCenter3 >= 2.2 && twrCenter3 >= 1.30 && catchAGL <= 750.0 && hStopCenter3 <= catchAGL * 0.84;
            bool center3ForceHandoff = aNetCenter3 >= 2.0 && twrCenter3 >= 1.25 && catchAGL <= 280.0 && hStopCenter3 <= catchAGL * 0.94;
            if (center3NormalHandoff || center3ForceHandoff)
            {
                int cutCount = CutAllOuterEnginesToCenter3();
                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] EngineHandoffCenter3: cutCount={cutCount} | activeTotal={boosterCenterEngines.Count} | cAGL={catchAGL:0.0}m | vY={vY:0.0} | vX={vX:0.0} | Tilt={currentPitch:0.0}° | C3TWR={twrCenter3:0.00} | hStopC3={hStopCenter3:0}m");
                return cutCount > 0 || anyChanged;
            }

            if (twrCenter3 >= 1.30 || activeOuterEnginePairsQueue.Count == 0)
                return anyChanged;

            while (activeOuterEnginePairsQueue.Count > 0)
            {
                List<SFS.Parts.Modules.EngineModule> peekPair = activeOuterEnginePairsQueue.Peek();
                bool hasLive = false;
                if (peekPair != null)
                {
                    for (int i = 0; i < peekPair.Count; i++)
                    {
                        SFS.Parts.Modules.EngineModule e = peekPair[i];
                        if (e != null && e.engineOn != null && e.engineOn.Value)
                        {
                            hasLive = true;
                            break;
                        }
                    }
                }
                if (!hasLive)
                    activeOuterEnginePairsQueue.Dequeue();
                else
                    break;
            }

            if (activeOuterEnginePairsQueue.Count == 0)
                return anyChanged;

            List<SFS.Parts.Modules.EngineModule> nextPair = activeOuterEnginePairsQueue.Peek();
            double pairThrust = 0.0;
            for (int i = 0; i < nextPair.Count; i++)
            {
                SFS.Parts.Modules.EngineModule e = nextPair[i];
                if (e == null || e.engineOn == null || !e.engineOn.Value)
                    continue;
                Vector2 wf = ComputeEngineWorldForce(e, 1f);
                if (IsFinite(wf))
                    pairThrust += Math.Max(0.0, (double)Vector2.Dot(wf, thrustAxis));
            }

            double thrustAfterCut = Math.Max(boosterCenter3MaxThrust, activeMaxThrustForce - pairThrust);
            double aMaxAfterCut = thrustAfterCut / Math.Max(1.0, liveMass);
            double aNetAfterCut = aMaxAfterCut * pitchCos - g;
            double hMarginPair = Math.Min(16.0, Math.Max(6.0, catchAGL * 0.05));
            double hStopAfterCut = aNetAfterCut > 2.0
                ? ((vDown * vDown) / (2.0 * (aNetAfterCut * 0.85)) + hMarginPair)
                : 1e9;
            if (aNetAfterCut >= 2.2 && hStopAfterCut <= catchAGL * 0.86 && landSmoothedThrottle < 0.82f)
            {
                activeOuterEnginePairsQueue.Dequeue();
                int cutCount = 0;
                for (int i = 0; i < nextPair.Count; i++)
                {
                    SFS.Parts.Modules.EngineModule e = nextPair[i];
                    if (e != null && e.engineOn != null && e.engineOn.Value)
                    {
                        e.engineOn.Value = false;
                        cutCount++;
                    }
                }
                nextOuterEngineCutTime = Time.time + 0.35f;
                double estTwrAfter = aMaxAfterCut / Math.Max(0.1, g);
                int outerLeftCount = CountQueuedOuterEngines() + boosterUnpairedOuterEngines.Count;
                int activeTotalEst = boosterCenterEngines.Count + outerLeftCount;
                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] EnginePairCutFallback: cutCount={cutCount} | outerLeft={outerLeftCount} | activeTotal={activeTotalEst} | cAGL={catchAGL:0.0}m | vY={vY:0.0} | vX={vX:0.0} | Tilt={currentPitch:0.0}° | TWR={estTwrAfter:0.00} | hStopNext={hStopAfterCut:0}m");
                return true;
            }

            return anyChanged;
        }

        void TryApplyBoosterPocketCenter(
            Rocket tower,
            double safeRadius,
            bool hasAutoArmAngle,
            ref double liveTargetAngleRad)
        {
            if (landCatchIsStarship || !hasAutoArmAngle || tower == null)
                return;

            MechazillaCatchCoordinator.TryGetCachedStaticTowerGeometry(
                tower, landCatchBaseAngleRad, safeRadius,
                out _, out _, out double cachedArmX, out double mastMinX, out double mastMaxX, out double armTipX, out bool cachedHasAutoArm);
            if (!cachedHasAutoArm)
                return;

            double armSide = armTipX >= mastMaxX ? 1.0 : (armTipX <= mastMinX ? -1.0 : (cachedArmX >= 0.0 ? 1.0 : -1.0));
            double mastEdge = armSide > 0.0 ? mastMaxX : mastMinX;
            double armSpan = Math.Abs(armTipX - mastEdge);
            if (armSpan < 18.0)
                return;

            double pocketRelMast = Math.Max(8.0, Math.Min(armSpan - 7.0, armSpan * 0.56));
            double pocketCenterFromMast = mastEdge + armSide * pocketRelMast;
            double pocketCenterOffset = pocketCenterFromMast - cachedArmX;

            liveTargetAngleRad -= (pocketCenterOffset / safeRadius);
            landCatchLastAutoArmOffsetM = cachedArmX + pocketCenterOffset;
            landCatchLastPocketOffsetM = pocketCenterOffset;
        }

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
            double safeRadius = Math.Max(1.0, planetRadius);
            liveTargetAngleRad = landCatchBaseAngleRad - (landCatchOffsetX / safeRadius);
            groundTerrainHeight = landCatchBaseTerrainHeight;
            targetHoverBottomAGL = Math.Max(1.5, landCatchHeightParam);
            resolvedArmAlt = targetHoverBottomAGL;
            towerFound = false;
            isLinked = false;
            towerCatchBoxRadius = 2.5f;
            landCatchLinkedTowerRocket = null;
            landCatchLastAutoArmOffsetM = 0.0;
            landCatchLastResolvedArmTopAGL = 0.0;
            landCatchLastPocketOffsetM = 0.0;

            double pinRatio = landCatchIsStarship ? 0.76 : 0.955;
            double rocketPinHeight = Math.Max(4.0, cachedRocketHeight * pinRatio);

            if (landCatchUseTowerLink &&
                MechazillaCatchCoordinator.TryGetCatchAnchor(planet, rocketPos, out MechazillaCatchCoordinator.TowerAnchorState anchor))
            {
                liveTargetAngleRad = anchor.TargetAngleRad - (landCatchOffsetX / safeRadius);
                groundTerrainHeight = anchor.TerrainHeight;
                resolvedArmAlt = anchor.ArmAltAboveTerrain;
                double rawHoverBottom = (resolvedArmAlt - rocketPinHeight) + landCatchHeightParam;
                targetHoverBottomAGL = Math.Max(1.0, rawHoverBottom);
                towerFound = true;
                isLinked = true;
                towerCatchBoxRadius = anchor.CatchBoxRadius > 0.2f ? anchor.CatchBoxRadius : 2.5f;
                landCatchLinkedTowerRocket = anchor.TowerRocket;
                landCatchLastTowerTopAGL = resolvedArmAlt;
                landCatchLastResolvedArmTopAGL = resolvedArmAlt;
            }
            else if (landCatchUseTowerLink &&
                     MechazillaCatchCoordinator.TryFindNearbyStaticTower(
                         rocket, planet, landCatchBaseAngleRad, safeRadius,
                         out Rocket staticTower, out double towerTopAGL, out bool hasAutoArmAngle, out double autoArmAngleRad,
                         out bool hasAutoArmTop, out double autoArmTopAGL))
            {
                double baseHorizAngle = hasAutoArmAngle ? autoArmAngleRad : landCatchBaseAngleRad;
                liveTargetAngleRad = baseHorizAngle - (landCatchOffsetX / safeRadius);
                groundTerrainHeight = landCatchBaseTerrainHeight;
                double estArmAGL = hasAutoArmTop ? autoArmTopAGL : (towerTopAGL * 0.935);
                resolvedArmAlt = estArmAGL;
                double rawHoverBottom = (estArmAGL - 0.5 - rocketPinHeight) + landCatchHeightParam;
                targetHoverBottomAGL = Math.Max(1.5, rawHoverBottom);
                towerFound = true;
                isLinked = false;
                towerCatchBoxRadius = 2.5f;
                landCatchLinkedTowerRocket = staticTower;
                landCatchLastTowerTopAGL = towerTopAGL;
                landCatchLastResolvedArmTopAGL = estArmAGL;
                landCatchLastAutoArmOffsetM = hasAutoArmAngle
                    ? -SfsReflectionHelper.WrapAngleRadians(autoArmAngleRad - landCatchBaseAngleRad) * safeRadius
                    : 0.0;
                TryApplyBoosterPocketCenter(staticTower, safeRadius, hasAutoArmAngle, ref liveTargetAngleRad);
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
                double prevDistToRocket = (prevPos - rocketPos).magnitude;
                double prevHorizToPad = Math.Abs(SfsReflectionHelper.WrapAngleRadians(Math.Atan2(prevPos.y, prevPos.x) - landCatchBaseAngleRad)) * safeRadius;
                if (prevPos.magnitude > 1.0 && (prevDistToRocket <= 500.0 || prevHorizToPad <= 500.0))
                {
                    MechazillaCatchCoordinator.ComputeStaticTowerGeometry(
                        previousTower, planet, landCatchBaseAngleRad, safeRadius,
                        out double preservedTopAGL, out bool prevHasAutoArm, out double prevAutoArmAngleRad,
                        out bool prevHasAutoArmTop, out double prevAutoArmTopAGL);
                    double baseHorizAngle = prevHasAutoArm ? prevAutoArmAngleRad : landCatchBaseAngleRad;
                    liveTargetAngleRad = baseHorizAngle - (landCatchOffsetX / safeRadius);
                    groundTerrainHeight = landCatchBaseTerrainHeight;
                    double estArmAGL = prevHasAutoArmTop ? prevAutoArmTopAGL : (preservedTopAGL * 0.935);
                    resolvedArmAlt = estArmAGL;
                    double rawHoverBottom = (estArmAGL - 0.5 - rocketPinHeight) + landCatchHeightParam;
                    targetHoverBottomAGL = Math.Max(1.5, rawHoverBottom);
                    towerFound = true;
                    isLinked = false;
                    towerCatchBoxRadius = 2.5f;
                    landCatchLinkedTowerRocket = previousTower;
                    landCatchLastTowerTopAGL = preservedTopAGL;
                    landCatchLastResolvedArmTopAGL = estArmAGL;
                    landCatchLastAutoArmOffsetM = prevHasAutoArm
                        ? -SfsReflectionHelper.WrapAngleRadians(prevAutoArmAngleRad - landCatchBaseAngleRad) * safeRadius
                        : 0.0;
                    TryApplyBoosterPocketCenter(previousTower, safeRadius, prevHasAutoArm, ref liveTargetAngleRad);
                }
            }

            if (!towerFound)
            {
                landCatchLastTowerTopAGL = 0.0;
                landCatchLastAutoArmOffsetM = 0.0;
                landCatchLastResolvedArmTopAGL = 0.0;
                landCatchLastPocketOffsetM = 0.0;
            }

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
            ResetBoosterSequentialEngineState();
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

            if (!isStarship && activeOuterEnginePairsQueue.Count > 0)
            {
                ComputeActiveEnginePhysics(
                    rocket, thrustAxis,
                    out double termActiveThrust, out _, out _, out _,
                    out double termLiveMass, out _, out _, out _);
                if (TryStepBoosterOuterEngineShutdown(rocket, thrustAxis, catchAGL, vX, vY, termLiveMass, g, termActiveThrust, currentPitch, false))
                {
                    ComputeActiveEnginePhysics(
                        rocket, thrustAxis,
                        out double newTermThrust, out double newTermMaxAccel,
                        out _, out _, out _, out _, out int newTermEngCount, out _);
                    if (newTermThrust > 1e-4 && landPrevActiveThrust > 1e-4)
                        landSmoothedThrottle = Mathf.Clamp01((float)(landSmoothedThrottle * (landPrevActiveThrust / newTermThrust)));
                    landPrevActiveEngineCount = newTermEngCount;
                    landPrevActiveThrust = newTermThrust;
                    effectiveMaxAccel = newTermMaxAccel > 0.01 ? newTermMaxAccel : 0.0;
                }
            }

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

            bool inCaptureBox;
            if (!isStarship)
            {
                inCaptureBox = catchAGL <= 2.2 &&
                               catchAGL >= -3.0 &&
                               Math.Abs(xErrToPad) <= 2.0 &&
                               Mathf.Abs(currentPitch) <= 5.0f &&
                               Math.Abs(vY) <= 4.0 &&
                               Math.Abs(vX) <= 2.0;
            }
            else
            {
                inCaptureBox = catchAGL >= -1.2 &&
                               catchAGL <= 1.0 &&
                               Math.Abs(xErrToPad) <= 1.6 &&
                               Math.Abs(vY) <= 3.0 &&
                               Math.Abs(vX) <= 1.0 &&
                               Mathf.Abs(currentPitch) <= 1.5f;
            }
            if (inCaptureBox)
                landCatchCaptureStableTimer += fdt;
            else
                landCatchCaptureStableTimer = Math.Max(0f, landCatchCaptureStableTimer - fdt * 2f);

            bool inAntiHoverZone = !isStarship &&
                                   catchAGL <= 1.0 &&
                                   catchAGL >= -2.2 &&
                                   Math.Abs(xErrToPad) <= 1.15 &&
                                   Math.Abs(vX) <= 0.6 &&
                                   Math.Abs(vY) <= 2.2 &&
                                   Mathf.Abs(currentPitch) <= 3.0f;
            if (inAntiHoverZone)
                superHeavyCatchAntiHoverTimer += fdt;
            else
                superHeavyCatchAntiHoverTimer = Math.Max(0f, superHeavyCatchAntiHoverTimer - fdt * 2f);

            bool inHardFailsafeZone = !isStarship &&
                                      catchAGL <= 2.5 &&
                                      catchAGL >= -3.5 &&
                                      Math.Abs(xErrToPad) <= 2.5 &&
                                      Math.Abs(vX) <= 2.8 &&
                                      Math.Abs(vY) <= 4.5 &&
                                      Mathf.Abs(currentPitch) <= 7.0f;
            if (inHardFailsafeZone)
                superHeavyCatchHardFailsafeTimer += fdt;
            else
                superHeavyCatchHardFailsafeTimer = Math.Max(0f, superHeavyCatchHardFailsafeTimer - fdt * 2f);

            float captureStableReq = isStarship ? 0.06f : 0.05f;
            if ((!isStarship && inCaptureBox) ||
                landCatchCaptureStableTimer >= captureStableReq ||
                superHeavyCatchAntiHoverTimer >= 0.50f ||
                superHeavyCatchHardFailsafeTimer >= 0.60f)
            {
                if (!landCatchSignalSent && landCatchLinkedTowerRocket != null)
                {
                    MechazillaCatchCoordinator.RequestCatchClose(landCatchLinkedTowerRocket);
                    landCatchSignalSent = true;
                }
                CompleteMechazillaCatch(rocket, isStarship, trueAGL, catchAGL, xErrToPad, currentPitch, linkedToTower);
                return;
            }

            double cosHoverTilt = Math.Max(0.75, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double aThrustVert = Math.Max(g, effectiveMaxAccel * Math.Max(0.25f, landSmoothedThrottle) * cosHoverTilt);
            double effCatchAgl = Math.Max(1.0, catchAGL);
            double descentSpd = 1.5;
            double reqVertAccelTerm = Math.Max(0.0, (vDown * vDown - descentSpd * descentSpd) / (2.0 * effCatchAgl) + g - 0.25 * aDragVertTerm);
            bool vertEmergencyTerm = effectiveMaxAccel > 0.01 &&
                                     catchAGL > 1.0 &&
                                     vDown > descentSpd + 3.0 &&
                                     reqVertAccelTerm >= 0.78 * effectiveMaxAccel;

            double armSideSign = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0
                ? Math.Sign(landCatchLastAutoArmOffsetM)
                : 1.0;
            double standoffM = !isStarship ? ComputeBoosterStandoffOffsetM(catchAGL, armSideSign) : 0.0;
            double xErrTermGuide = !isStarship ? (xErrToPad + standoffM) : xErrToPad;
            double absGuideErr = Math.Abs(xErrTermGuide);

            double currentTWR = g > 0.01 ? (effectiveMaxAccel / g) : 2.0;
            double availBrakeA = Math.Max(4.5, Math.Min(14.0, (currentTWR - 1.0) * g * 0.65));
            double absPadErr = Math.Abs(xErrToPad);
            bool laterallySettled = !isStarship
                ? (absPadErr <= 0.25 && Math.Abs(vX) <= 0.12)
                : (absPadErr <= 1.2 && Math.Abs(vX) <= 0.8);
            double vTargetVert = 0.0;
            double ffCurve = 0.0;
            bool allowHoverHold = false;
            string subStageTag;
            double aMaxTermCur = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.5, 14.7);
            double aNetTermCur = Math.Max(1.5, aMaxTermCur - g);
            double aNetTermCenter3 = Math.Max(2.0, aNetTermCur);
            double boosterTGo = 0.0;
            float boosterTermThr = 0.30f;

            if (!isStarship)
            {
                double termMass = 10.0;
                if (rocket != null)
                {
                    double rawM = 0.0;
                    try
                    {
                        if (rocket.mass != null)
                            rawM = rocket.mass.GetMass();
                    }
                    catch { rawM = 0.0; }
                    if ((!IsFinite(rawM) || rawM <= 0.05) && rocket.rb2d != null && IsFinite(rocket.rb2d.mass))
                        rawM = rocket.rb2d.mass;
                    if (IsFinite(rawM) && rawM > 0.05)
                        termMass = rawM;
                }
                double aMaxTermCenter3 = boosterCenter3MaxThrust > 0.01
                    ? (boosterCenter3MaxThrust / Math.Max(1.0, termMass))
                    : aMaxTermCur;
                aNetTermCenter3 = Math.Max(2.0, aMaxTermCenter3 - g);
                ComputeBoosterDescentProfile(catchAGL, aNetTermCur, aNetTermCenter3, out double vDownDesTerm, out double aFeedTerm);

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
                double hoverThrTerm = g / Math.Max(1.0, aMaxTermCur * cosTermThr);
                float minTermThr = Mathf.Clamp((float)(hoverThrTerm * 0.48), 0.22f, 0.34f);
                boosterTermThr = Mathf.Clamp((float)(aVertCmdTerm / Math.Max(1.0, aMaxTermCur * cosTermThr)), minTermThr, 1.00f);
                boosterTGo = ComputeBoosterTGoToAlign(catchAGL, vDown, aNetTermCur, aNetTermCenter3);
                vTargetVert = -vDownDesTerm;
            }
            else if (absPadErr > 10.0 && catchAGL < 14.0)
            {
                vTargetVert = Math.Max(-2.0, Math.Min(5.0, (14.0 - catchAGL) * 0.65));
                allowHoverHold = true;
                subStageTag = "SafeHold";
            }
            else if ((absPadErr > 2.0 || Math.Abs(vX) > 2.0) && catchAGL < 6.0)
            {
                vTargetVert = Math.Max(-1.5, Math.Min(4.5, (5.5 - catchAGL) * 0.85));
                allowHoverHold = true;
                subStageTag = "AlignHold";
            }
            else if (catchAGL < -0.5)
            {
                vTargetVert = Math.Max(0.4, Math.Min(4.5, -catchAGL * 0.85 + 0.4));
                allowHoverHold = true;
                subStageTag = "ClimbBack";
            }
            else
            {
                double distToCatch = Math.Max(0.0, catchAGL - 0.15);
                double aCurveTerm = availBrakeA;
                double vDesc = Math.Sqrt(2.0 * aCurveTerm * distToCatch);
                if (catchAGL > 30.0)
                    vDesc = Math.Max(12.0, Math.Min(28.0, vDesc));
                else if (catchAGL > 8.0)
                    vDesc = Math.Max(5.0, Math.Min(20.0, vDesc));
                else if (catchAGL > 2.5)
                    vDesc = Math.Max(2.0, Math.Min(8.5, vDesc));
                else
                    vDesc = Math.Max(0.45, Math.Min(2.5, catchAGL * 0.90 + 0.45));

                float pitchSlowThresh = 2.5f;
                if (catchAGL <= 4.0 && Mathf.Abs(currentPitch) > pitchSlowThresh)
                    vDesc = Math.Min(vDesc, 1.2);

                vTargetVert = -vDesc;
                ffCurve = catchAGL > 3.0 ? availBrakeA * 0.65 : 0.0;
                allowHoverHold = catchAGL <= 14.0;
                subStageTag = catchAGL <= 3.0 ? "Straighten" : (catchAGL > 8.0 ? "CatchAlign" : "FinalCatch");
            }

            double maxTiltDeg = 0.0;
            if (isStarship)
            {
                if (catchAGL > 20.0)
                    maxTiltDeg = 10.0;
                else if (catchAGL > 8.0)
                    maxTiltDeg = 5.0 + ((catchAGL - 8.0) / 12.0) * 5.0;
                else if (catchAGL > 3.0)
                    maxTiltDeg = laterallySettled ? (0.8 + ((catchAGL - 3.0) / 5.0) * 2.2) : 6.5;
                else
                    maxTiltDeg = laterallySettled ? 0.0 : ((Math.Abs(vX) > 2.5 || absPadErr > 3.0) ? 8.0 : 4.5);
            }

            double mastSideSign = (landCatchLastAutoArmOffsetM < -2.0) ? 1.0 : -1.0;
            double posTowardMast = -xErrToPad * mastSideSign;
            double velTowardMast = vX * mastSideSign;
            bool headingTowardMast = posTowardMast > -2.0 && velTowardMast > 1.0;
            if (headingTowardMast && isStarship)
                maxTiltDeg = Math.Max(maxTiltDeg, 9.5);

            double desiredVx;
            if (!isStarship)
            {
                desiredVx = 0.0;
            }
            else
            {
                double maxLatSpd = (catchAGL > 20.0) ? 11.0 : ((catchAGL > 8.0) ? 6.0 : 3.2);
                double vLatMag = Math.Min(maxLatSpd, Math.Min(absPadErr * 0.55, Math.Sqrt(2.0 * 2.2 * absPadErr)));
                desiredVx = (xErrToPad >= 0.0 ? 1.0 : -1.0) * vLatMag;
            }
            double aYNetTerm = Math.Max(0.0, aThrustVert - g);
            double axFFTerm = 0.0;
            double vxGain = headingTowardMast ? 1.75 : 1.50;
            double vhDotGain = 0.18;
            double axTermCmd = axFFTerm + vxGain * (desiredVx - vX) - vhDotGain * landFilteredVhDot;
            float termPhiMax = (float)maxTiltDeg;

            if (vertEmergencyTerm && isStarship)
            {
                double urgFrac = Math.Max(0.0, Math.Min(1.0, (reqVertAccelTerm / Math.Max(0.1, effectiveMaxAccel) - 0.72) / 0.28));
                termPhiMax = Math.Min(termPhiMax, Mathf.Lerp(termPhiMax, 0f, (float)urgFrac));
            }

            float cmdPitch = 0f;
            bool zeroPitchDeadband = isStarship && (Math.Abs(vX) < 0.08 && absGuideErr < 0.25);
            if (!isStarship)
            {
                double aThrustVertTermActual = Math.Max(g, effectiveMaxAccel * Math.Max(0.25, (double)landSmoothedThrottle) * cosHoverTilt);
                cmdPitch = ComputeBoosterLowAltSlidePitch(
                    catchAGL, xErrToPad, vX, currentPitch, g, aThrustVertTermActual, armSideSign);
            }
            else if (termPhiMax > 0.1f && !zeroPitchDeadband)
            {
                cmdPitch = Mathf.Clamp((float)(Math.Atan2(axTermCmd, aThrustVert) * (180.0 / Math.PI)), -termPhiMax, termPhiMax);
            }

            if (!landBurnPitchInit)
            {
                targetFixedPitch = currentPitch;
                landStarshipPitchSlewVel = 0f;
                boosterPitchSlewVel = 0f;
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
                if (termUprightDot < 0.25f)
                {
                    targetFixedPitch = cmdPitch;
                    boosterPitchSlewVel = 0f;
                }
                else
                {
                    targetFixedPitch = Mathf.DeltaAngle(
                        0f,
                        Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref boosterPitchSlewVel, 0.13f, 24.0f, fdt));
                }
            }

            float termAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
            bool termHardCutoff = isStarship
                ? (termUprightDot < 0.30f || (!vertEmergencyTerm && termAttErr > 45.0f) || effectiveMaxAccel <= 0.01)
                : (termUprightDot <= 0.05f || effectiveMaxAccel <= 0.01 || (trueAGL <= 10.0 && termUprightDot < 0.35f));
            bool termGimbalRecovery = !isStarship && !termHardCutoff && !vertEmergencyTerm && (termAttErr > 45.0f || termUprightDot < 0.30f);
            ManageAutoLandEntryRcs(rocket, termAttErr, true, termHardCutoff || termGimbalRecovery || vertEmergencyTerm || Mathf.Abs(currentPitch) > 3f || Math.Abs(xErrToPad) > 0.5);

            float appliedThrottle;
            if (termHardCutoff)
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
            else if (termGimbalRecovery)
            {
                if (HasAnyActiveOuterEngine())
                {
                    CutAllOuterEnginesToCenter3();
                    ComputeActiveEnginePhysics(
                        rocket, thrustAxis,
                        out _, out double recMaxAccel,
                        out _, out _,
                        out _, out _,
                        out int recEngCount, out _);
                    landPrevActiveEngineCount = recEngCount;
                    effectiveMaxAccel = recMaxAccel > 0.01 ? recMaxAccel : 0.0;
                }
                appliedThrottle = 0.16f;
                landSmoothedThrottle = 0.16f;
            }
            else
            {
                if (!isStarship)
                {
                    float termThrSlew = vertEmergencyTerm ? 4.5f : 2.0f;
                    landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, boosterTermThr, termThrSlew * fdt);
                    appliedThrottle = landSmoothedThrottle;
                }
                else
                {
                    appliedThrottle = ComputeCatchHoverGateThrottle(
                        vV, vTargetVert, ffCurve, g, effectiveMaxAccel, currentPitch, cmdPitch, fdt, allowHoverHold);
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

            if (!isStarship && catchAGL < 120.0 && (Time.fixedTime - superHeavyCatchLastTerminalWatchTime) >= 1.5f)
            {
                superHeavyCatchLastTerminalWatchTime = Time.fixedTime;
                int watchActiveEng = landPrevActiveEngineCount >= 0 ? landPrevActiveEngineCount : boosterCenterEngines.Count;
                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] TerminalWatch: cAGL={catchAGL:F1}m | AGL={trueAGL:F1}m | Pad={xErrToPad:F2}m | Standoff={standoffM:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | vX={vX:F2} | vY={vY:F2} | Tilt={currentPitch:F1}° | Thr={appliedThrottle:F2} | ActiveEng={watchActiveEng} | tGo={boosterTGo:F1}s");
            }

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

            Vector2 warpThrustAxis = GetRocketThrustAxis(rocket);
            ComputeActiveEnginePhysics(
                rocket, warpThrustAxis,
                out double activeMaxThrustForce, out double activeMaxAccel,
                out double activeMaxMassFlow, out _, out double liveMass, out double availFuelMass,
                out _, out _);
            DiscoverBoosterEngines(rocket, warpThrustAxis);

            double estDecel = Math.Max(g * 1.4, activeMaxAccel > 0.01 ? activeMaxAccel * 0.8 - g : 14.0);
            double dragFactor = ComputeEffectiveSfsDragFactor(rocket);
            double minSimMass = Math.Max(0.05, liveMass - Math.Max(0.0, availFuelMass));
            double warpAllThrust = boosterAllEnginesMaxThrust > activeMaxThrustForce
                ? boosterAllEnginesMaxThrust
                : (activeMaxThrustForce > 0.01 ? activeMaxThrustForce : estDecel * liveMass);
            double warpAllMdot = boosterAllEnginesMaxThrust > activeMaxThrustForce && boosterAllEnginesMaxMassFlow > 1e-6
                ? boosterAllEnginesMaxMassFlow
                : (activeMaxThrustForce > 0.01 ? activeMaxMassFlow : 0.0);
            bool warpTwoStage = boosterOuterEngines.Count > 0 && boosterCenter3MaxThrust > 0.01;
            double warpHandoffAlt = warpTwoStage ? 420.0 : 0.0;
            double warpAmaxAll = warpAllThrust > 0.01 ? (warpAllThrust / Math.Max(1.0, liveMass)) : estDecel;
            double warpAmaxC3 = warpTwoStage ? (boosterCenter3MaxThrust / Math.Max(1.0, liveMass)) : warpAmaxAll;
            double warpAnetAll = Math.Max(4.0, (warpAmaxAll * 0.90 - g) * 0.96);
            double warpAnetC3 = Math.Max(2.2, warpAmaxC3 - g);
            double warpVEnd = Math.Max(2.0, (double)landCatchDescentSpeed + 1.0);
            if (warpTwoStage)
            {
                ComputeBoosterDescentProfile(warpHandoffAlt, warpAnetAll, warpAnetC3, out warpVEnd, out _);
            }
            double vSqAboveHandoff = Math.Max(0.0, vDown * totalSpeed - warpVEnd * warpVEnd);
            double vacEstBurnAlt = vSqAboveHandoff / (2.0 * warpAnetAll) + warpHandoffAlt + 60.0;
            double estBurnAlt = vacEstBurnAlt;
            double simIgnitionTime = vDown > 1.0 ? Math.Max(0.0, (approxCatchAGL - vacEstBurnAlt) / vDown) : double.PositiveInfinity;
            if (hasAtmo && planet != null)
            {
                double warpClusterScale = warpTwoStage ? 1.54 : 1.0;
                double warpTrigThrust = warpAllThrust * warpClusterScale;
                double warpTrigMdot = warpAllMdot * warpClusterScale;
                double warpNominalThr = warpTwoStage ? 1.00 : AutoLandTuning.NominalBurnThrottle;
                double maxWarpDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, Math.Max(24.0, (warpTrigThrust / Math.Max(1.0, liveMass)) * 1.15));
                double warpSpoolSec = warpTwoStage ? 0.0 : (0.5 / AutoLandTuning.ThrottleSlewPerSec + 0.8);
                ComputeAtmosphericHoverslamTriggerAlt(
                    planet, pos, vel, planetRadius, simTargetHeight + warpHandoffAlt, 4.0,
                    liveMass, minSimMass, dragFactor,
                    hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                    warpTrigThrust, warpTrigMdot, warpNominalThr, maxWarpDecel,
                    warpVEnd, warpSpoolSec,
                    warpTwoStage ? 10.0 : 35.0, warpTwoStage ? 0.0 : AutoLandTuning.FlareAltitudeMeters,
                    Math.Max(0.0, vacEstBurnAlt - warpHandoffAlt),
                    out double simIgnAboveHandoffWarp, out simIgnitionTime, out _);
                estBurnAlt = simIgnAboveHandoffWarp + warpHandoffAlt;
            }

            double maxWarpBurnTrigAlt = hasAtmo ? 12000.0 : 60000.0;
            if (!hasAtmo && vV < -20.0)
            {
                double curTwrWarp = activeMaxAccel > 0.01 ? (activeMaxAccel / g) : 2.0;
                double netBrakeAccWarp = Math.Max(2.4, (curTwrWarp - 1.0) * g * 0.89);
                double dynStopDistWarp = (totalSpeed * totalSpeed) / (2.0 * netBrakeAccWarp);
                double dynTrigWarp = dynStopDistWarp * 1.08 + 950.0;
                if (dynTrigWarp > estBurnAlt)
                {
                    estBurnAlt = dynTrigWarp;
                    if (vDown > 1.0)
                        simIgnitionTime = Math.Max(0.0, (approxCatchAGL - estBurnAlt) / vDown);
                }
            }
            if (estBurnAlt > maxWarpBurnTrigAlt)
            {
                estBurnAlt = maxWarpBurnTrigAlt;
                if (vDown > 1.0)
                    simIgnitionTime = Math.Max(0.0, (approxCatchAGL - estBurnAlt) / vDown);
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
            double armSideSign = Math.Abs(landCatchLastAutoArmOffsetM) >= 2.0
                ? Math.Sign(landCatchLastAutoArmOffsetM)
                : 1.0;
            double standoffM = ComputeBoosterStandoffOffsetM(catchAGL, armSideSign);

            if (landCatchLinkedTowerRocket != null &&
                (trueAGL <= 250.0 || landPhase == LandingPhase.TerminalAlignment || landPhase == LandingPhase.TouchdownSettle) &&
                (landCatchLinkedTowerRocket.physics == null || landCatchLinkedTowerRocket.physics.PhysicsMode))
            {
                MechazillaCatchClamp.EnsurePassThrough(rocket, landCatchLinkedTowerRocket);
            }

            if (!boosterCatchPhysWarpDropped &&
                catchAGL <= 160.0 &&
                (landPhase == LandingPhase.LandingBurn || landPhase == LandingPhase.TerminalAlignment) &&
                IsPlayerFocusedRocket(rocket))
            {
                SFS.World.WorldTime wt = SFS.World.WorldTime.main;
                if ((wt != null && wt.timewarpIndex > 0) || Time.timeScale > 1.2f)
                {
                    try
                    {
                        if (wt != null)
                            wt.StopTimewarp(false);
                    }
                    catch { }
                }
                boosterCatchPhysWarpDropped = true;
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

            DiscoverBoosterEngines(rocket, thrustAxis);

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
            double allMaxThrustForTrig = boosterAllEnginesMaxThrust > activeMaxThrustForce
                ? boosterAllEnginesMaxThrust
                : thrustForPlan;
            double allMaxMdotForTrig = boosterAllEnginesMaxThrust > activeMaxThrustForce && boosterAllEnginesMaxMassFlow > 1e-6
                ? boosterAllEnginesMaxMassFlow
                : mdotForPlan;
            double aMaxAll = allMaxThrustForTrig > 0.01
                ? (allMaxThrustForTrig / Math.Max(1.0, liveMass))
                : Math.Max(g * 1.5, 14.7);
            bool hasTwoStageCluster = boosterOuterEngines.Count > 0 && boosterCenter3MaxThrust > 0.01;
            double hHandoffTrig = hasTwoStageCluster ? 420.0 : 0.0;
            double aMaxCenter3Trig = hasTwoStageCluster
                ? (boosterCenter3MaxThrust / Math.Max(1.0, liveMass))
                : aMaxAll;
            double aNetCenter3Trig = Math.Max(2.2, aMaxCenter3Trig - g);
            double vHandoffTrig = curveTargetEntryVert;
            if (hasTwoStageCluster)
            {
                ComputeBoosterDescentProfile(hHandoffTrig, Math.Max(2.2, aMaxAll - g), aNetCenter3Trig, out vHandoffTrig, out _);
            }
            double vacNominalThr = hasTwoStageCluster ? 0.94 : triggerNominalThrottle;
            double vacMaxCurveDecel = Math.Max(maxCurveDecel, aMaxAll * 1.15);

            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, vDown - vHandoffTrig), vHandoffTrig, g,
                liveMass, minFinalMass, allMaxThrustForTrig * vacNominalThr * planCos,
                allMaxMdotForTrig * vacNominalThr, vacMaxCurveDecel,
                out double dVertTwoStage, out _, out _);
            ComputeVariableMassStoppingDistance(
                Math.Max(0.0, totalSpeed - vHandoffTrig), vHandoffTrig, gAlongRetro,
                liveMass, minFinalMass, allMaxThrustForTrig * vacNominalThr,
                allMaxMdotForTrig * vacNominalThr, vacMaxCurveDecel,
                out double dDiagAlongTwoStage, out _, out _);
            double dDiagVertTwoStage = totalSpeed > 1.0 ? dDiagAlongTwoStage * (vDown / totalSpeed) : dDiagAlongTwoStage;
            double boosterSpoolReserve = hasTwoStageCluster
                ? 0.0
                : (spoolSeconds + Math.Min(0.9, straightenReserveSec * 0.35));
            double boosterIgnBuf = hasTwoStageCluster ? 10.0 : 35.0;
            double boosterVacBurnTrigAlt = Math.Max(dVertTwoStage, dDiagVertTwoStage) * AutoLandTuning.BurnIgnitionSafetyMargin +
                                           vDown * (AutoLandTuning.IgnitionResponseSeconds + boosterSpoolReserve) +
                                           boosterIgnBuf +
                                           (hasTwoStageCluster ? hHandoffTrig : adaptiveFlareAlt);

            double burnTriggerAlt = boosterVacBurnTrigAlt;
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
                    double clusterTrigScale = hasTwoStageCluster ? 1.54 : 1.0;
                    double atmoTrigThrust = allMaxThrustForTrig * clusterTrigScale;
                    double atmoTrigMdot = allMaxMdotForTrig * clusterTrigScale;
                    double boosterTrigNominalThr = hasTwoStageCluster ? 1.00 : triggerNominalThrottle;
                    double boosterMaxCurveDecel = Math.Max(maxCurveDecel, (atmoTrigThrust / Math.Max(1.0, liveMass)) * 1.15);
                    ComputeAtmosphericHoverslamTriggerAlt(
                        planet, pos, vel, planetRadius, simGroundSurf + hHandoffTrig, lowestOffset,
                        liveMass, minFinalMass, effectiveDragFactor,
                        hasAtmo, IsAtmosphericDragEnabled(), atmoHeight,
                        atmoTrigThrust, atmoTrigMdot, boosterTrigNominalThr, boosterMaxCurveDecel,
                        vHandoffTrig, boosterSpoolReserve, boosterIgnBuf, hasTwoStageCluster ? 0.0 : adaptiveFlareAlt,
                        Math.Max(0.0, boosterVacBurnTrigAlt - hHandoffTrig),
                        out double simIgnAboveHandoff, out _, out _);
                    burnTriggerAlt = simIgnAboveHandoff + hHandoffTrig;
                    landCachedBurnTriggerAlt = burnTriggerAlt;
                    landLastBurnTriggerTime = Time.unscaledTime;
                }
                else
                {
                    burnTriggerAlt = landCachedBurnTriggerAlt;
                }
            }

            bool blockedByHighAtmo = false;
            double minTrigFloor = hasTwoStageCluster ? (hHandoffTrig + 150.0) : 250.0;
            if (hasAtmo)
                burnTriggerAlt = Math.Max(minTrigFloor, burnTriggerAlt);
            else
                burnTriggerAlt = Math.Min(60000.0, Math.Max(minTrigFloor, boosterVacBurnTrigAlt));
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
            double boostbackTargetAngleRad = liveTargetAngleRad - (armSideSign * 110.0 / Math.Max(1.0, planetRadius));
            double signedDistToBoostback = SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - boostbackTargetAngleRad) * planetRadius;
            double boostbackError = impactHitsSurface
                ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - boostbackTargetAngleRad) * planetRadius
                : signedDistToBoostback;
            double corridorPredError = impactHitsSurface ? (predictedError + standoffM) : (signedDistToTarget + standoffM);
            double catchTerminalAlt = 135.0;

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
                superHeavyCatchLastTerminalWatchTime = -999f;
                ResetBoosterSequentialEngineState();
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
                    StartBoosterLandingBurn(rocket, thrustAxis, liveMass, g, catchAGL, xErrToPad, predictedError, vX, vY, burnTriggerAlt);
                    ComputeActiveEnginePhysics(
                        rocket, thrustAxis,
                        out activeMaxThrustForce, out activeMaxAccel,
                        out activeMaxMassFlow, out effectiveExhaustVel,
                        out liveMass, out availableFuelMass,
                        out activeEngineCount, out hasDisabledEngines);
                    landPrevActiveEngineCount = activeEngineCount;
                    landPrevActiveThrust = activeMaxThrustForce;
                    effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
                    twr = effectiveMaxAccel / Math.Max(0.1, g);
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
                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] Init: phase={landPhase} | AGL={trueAGL:0}m | cAGL={catchAGL:0}m | Tower={towerFound}(linked={linkedToTower}) | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmTop={landCatchLastResolvedArmTopAGL:F1}m | ArmEst={resolvedArmAlt:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | HoverBot={targetHoverBottomAGL:F1}m | Err={predictedError:0}m | Fuel={currentFuelPct:0.#}%");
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
                        if (!blockedByHighAtmo && effCatchAGL <= burnTriggerAlt * 1.05)
                        {
                            StartBoosterLandingBurn(rocket, thrustAxis, liveMass, g, catchAGL, xErrToPad, predictedError, vX, vY, burnTriggerAlt);
                        }
                        else
                        {
                            landPhase = allowGlideNear ? LandingPhase.Glide : LandingPhase.Coast;
                            nextDetailTextTime = 0f;
                        }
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
                                planetRadius, simTargetHeight, boostbackTargetAngleRad, signedDistToBoostback,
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
                        StartBoosterLandingBurn(rocket, thrustAxis, liveMass, g, catchAGL, xErrToPad, predictedError, vX, vY, burnTriggerAlt);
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
                        landEntryBurnCooldownTimer = AutoLandTuning.EntryBurnCooldownSec;
                        StartBoosterLandingBurn(rocket, thrustAxis, liveMass, g, catchAGL, xErrToPad, predictedError, vX, vY, burnTriggerAlt);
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
                    float entryTrim = (!hotParts && Math.Abs(corridorPredError) > 10.0)
                        ? Mathf.Clamp((float)(corridorPredError * AutoLandTuning.EntryBurnTrimGainDegPerMeter), -AutoLandTuning.EntryBurnMaxPitchTrimDeg, AutoLandTuning.EntryBurnMaxPitchTrimDeg)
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
                        StartBoosterLandingBurn(rocket, thrustAxis, liveMass, g, catchAGL, xErrToPad, predictedError, vX, vY, burnTriggerAlt);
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
                                         Math.Abs(boostbackError) >= 350.0;
                    if (allowGlideMcc)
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
                                corridorPredError, landFilteredPredErrDot, vH,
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

                    if (TryStepBoosterOuterEngineShutdown(rocket, thrustAxis, catchAGL, vX, vY, liveMass, g, activeMaxThrustForce, currentPitch, true))
                    {
                        ComputeActiveEnginePhysics(
                            rocket, thrustAxis,
                            out activeMaxThrustForce, out activeMaxAccel,
                            out activeMaxMassFlow, out effectiveExhaustVel,
                            out liveMass, out availableFuelMass,
                            out activeEngineCount, out hasDisabledEngines);
                        if (activeMaxThrustForce > 1e-4 && landPrevActiveThrust > 1e-4)
                            landSmoothedThrottle = Mathf.Clamp01((float)(landSmoothedThrottle * (landPrevActiveThrust / activeMaxThrustForce)));
                        landPrevActiveEngineCount = activeEngineCount;
                        landPrevActiveThrust = activeMaxThrustForce;
                        effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
                        twr = effectiveMaxAccel / Math.Max(0.1, g);
                    }

                    double aMaxCur = activeMaxThrustForce > 0.01
                        ? (activeMaxThrustForce / Math.Max(1.0, liveMass))
                        : Math.Max(0.5, effectiveMaxAccel);
                    double aNetCur = Math.Max(1.5, aMaxCur - g);
                    double aMaxCenter3 = (boosterCenter3MaxThrust > 0.01 && liveMass > 0.05)
                        ? (boosterCenter3MaxThrust / Math.Max(1.0, liveMass))
                        : aMaxCur;
                    double aNetCenter3 = Math.Max(2.0, aMaxCenter3 - g);
                    double burnTGo = ComputeBoosterTGoToAlign(catchAGL, vDown, aNetCur, aNetCenter3);
                    double aThrustVertBurn = Math.Max(g, aMaxCur * Math.Max(0.25, (double)landSmoothedThrottle) * Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));

                    double aDragVertNow = (hasAtmo && liveAtmoDensity > 1e-6 && totalSpeed > 1.0)
                        ? ((effectiveDragFactor / Math.Max(0.1, liveMass)) * liveAtmoDensity * totalSpeed * vDown)
                        : 0.0;
                    double safeAgl = Math.Max(effCatchAGL - 12.0, 1.0);
                    double reqVertAccel = Math.Max(0.0, (vDown * vDown - curveTargetEntryVert * curveTargetEntryVert) / (2.0 * safeAgl) + g - 0.25 * aDragVertNow);
                    double emergTrigFrac = effCatchAGL < 500.0 ? 0.72 : 0.80;
                    bool vertEmergency = effectiveMaxAccel > 0.01 && vDown > curveTargetEntryVert + 2.0 && reqVertAccel >= emergTrigFrac * effectiveMaxAccel;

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

                    float retroPitch = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                    bool recoverFlip = uprightDot < 0.35f || Mathf.Abs(currentPitch) > 50f;
                    float cmdPitch;
                    if (recoverFlip)
                    {
                        cmdPitch = (hasAtmo && liveAtmoDensity > 1e-4 && velF.sqrMagnitude > 400f)
                            ? Mathf.Clamp(retroPitch, -28.0f, 28.0f)
                            : 0f;
                    }
                    else
                    {
                        float highAltPitch = ComputeBoosterHighAltRetroPitch(
                            retroPitch, catchAGL, xErrToPad, vX, vDown, aNetCur, armSideSign);
                        float lowAltPitch = ComputeBoosterLowAltSlidePitch(
                            catchAGL, xErrToPad, vX, currentPitch, g, aThrustVertBurn, armSideSign);
                        float highBlend = SmoothStep01(390.0f, 460.0f, (float)catchAGL);
                        cmdPitch = Mathf.LerpAngle(lowAltPitch, highAltPitch, highBlend);
                    }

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
                        boosterPitchSlewVel = 0f;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    if (uprightDot < 0.35f)
                    {
                        targetFixedPitch = cmdPitch;
                        boosterPitchSlewVel = 0f;
                    }
                    else
                    {
                        float smoothT = catchAGL <= 600.0 ? 0.13f : 0.16f;
                        float maxPitchRate = 24.0f;
                        targetFixedPitch = Mathf.DeltaAngle(
                            0f,
                            Mathf.SmoothDampAngle(targetFixedPitch, cmdPitch, ref boosterPitchSlewVel, smoothT, maxPitchRate, fdt));
                    }

                    float burnAttErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    float pitchErr = Mathf.DeltaAngle(currentPitch, cmdPitch);
                    float pitchRate = rocket.rb2d != null ? -rocket.rb2d.angularVelocity : 0f;
                    bool spinOpposingSteer = HasAnyActiveOuterEngine() &&
                                             Mathf.Abs(pitchRate) > 30.0f &&
                                             (pitchRate * pitchErr) < 0f &&
                                             burnAttErr > 20.0f;
                    if (spinOpposingSteer)
                        boosterSpinWatchdogTimer += fdt;
                    else
                        boosterSpinWatchdogTimer = Math.Max(0f, boosterSpinWatchdogTimer - fdt * 2f);

                    if (boosterSpinWatchdogTimer >= 0.15f)
                    {
                        int watchCut = CutAllOuterEnginesToCenter3();
                        boosterSpinWatchdogTimer = 0f;
                        ComputeActiveEnginePhysics(
                            rocket, thrustAxis,
                            out activeMaxThrustForce, out activeMaxAccel,
                            out activeMaxMassFlow, out effectiveExhaustVel,
                            out liveMass, out availableFuelMass,
                            out activeEngineCount, out hasDisabledEngines);
                        if (activeMaxThrustForce > 1e-4 && landPrevActiveThrust > 1e-4)
                            landSmoothedThrottle = Mathf.Clamp01((float)(landSmoothedThrottle * (landPrevActiveThrust / activeMaxThrustForce)));
                        landPrevActiveEngineCount = activeEngineCount;
                        landPrevActiveThrust = activeMaxThrustForce;
                        effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
                        twr = effectiveMaxAccel / Math.Max(0.1, g);
                        aMaxCur = activeMaxThrustForce > 0.01 ? (activeMaxThrustForce / Math.Max(1.0, liveMass)) : Math.Max(0.5, effectiveMaxAccel);
                        aNetCur = Math.Max(1.5, aMaxCur - g);
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] SpinWatchdogCut: cutCount={watchCut} | cAGL={catchAGL:0.0}m | Tilt={currentPitch:0.0}° | CmdP={cmdPitch:0.0}° | PitchRate={pitchRate:0.0}deg/s | ActiveEng={activeEngineCount}");
                    }

                    bool burnHardCutoff = uprightDot <= 0.05f || effectiveMaxAccel <= 0.01 || (trueAGL <= 10.0 && uprightDot < 0.35f);
                    bool burnGimbalRecovery = !burnHardCutoff && (burnAttErr > 45.0f || uprightDot < 0.30f);
                    ManageAutoLandEntryRcs(rocket, burnAttErr, true, burnHardCutoff || burnGimbalRecovery || burnAttErr >= 25.0f || vertEmergency || Mathf.Abs(rocket.rb2d.angularVelocity) > 8.0f);

                    float appliedThrottle;
                    if (burnHardCutoff)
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
                    else if (burnGimbalRecovery)
                    {
                        if (HasAnyActiveOuterEngine())
                        {
                            int gimCut = CutAllOuterEnginesToCenter3();
                            ComputeActiveEnginePhysics(
                                rocket, thrustAxis,
                                out activeMaxThrustForce, out activeMaxAccel,
                                out activeMaxMassFlow, out effectiveExhaustVel,
                                out liveMass, out availableFuelMass,
                                out activeEngineCount, out hasDisabledEngines);
                            landPrevActiveEngineCount = activeEngineCount;
                            landPrevActiveThrust = activeMaxThrustForce;
                            effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
                            twr = effectiveMaxAccel / Math.Max(0.1, g);
                            if (!boosterGimbalRecoveryCutLogged)
                            {
                                boosterGimbalRecoveryCutLogged = true;
                                Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] GimbalRecoveryCut: cutCount={gimCut} | cAGL={catchAGL:0.0}m | Tilt={currentPitch:0.0}° | CmdP={cmdPitch:0.0}° | ActiveEng={activeEngineCount}");
                            }
                        }
                        appliedThrottle = 0.16f;
                        landSmoothedThrottle = 0.16f;
                    }
                    else
                    {
                        double vDownCur = Math.Max(0.0, -vY);
                        ComputeBoosterDescentProfile(catchAGL, aNetCur, aNetCenter3, out double vDownDes, out double aFeed);
                        double aVertCmd = g + aFeed + (vDownCur - vDownDes) * 1.45;
                        double cosT = Math.Max(0.70, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                        double rawThr = aVertCmd / Math.Max(1.0, aMaxCur * cosT);

                        double vTotBurn = Math.Sqrt(vX * vX + vY * vY);
                        double hStopCurrent = (vTotBurn * vTotBurn) / (2.0 * aNetCur * 0.85) + 45.0;
                        bool forceFullThrottle = hStopCurrent > catchAGL * 0.88;
                        if (forceFullThrottle)
                            rawThr = 1.0;

                        if (thermalGuardActive)
                        {
                            float speedTaper = SmoothStep01(225.0f, 315.0f, (float)totalSpeed);
                            float ratioUrgency = Mathf.Clamp01((maxPartHeatRatio - 0.30f) / 0.28f);
                            float rateUrgency = Mathf.Clamp01((landFilteredPartTempRate - 4.0f) / 14.0f);
                            double targetThermalFloor = extremeHeatEmergency
                                ? 1.0
                                : (double)(Mathf.Lerp(0.35f, 1.0f, Math.Max(ratioUrgency, rateUrgency)) * Math.Max(0.45f, speedTaper));
                            if (rawThr < targetThermalFloor)
                                rawThr = targetThermalFloor;
                        }

                        if (burnAttErr > 35.0f && !vertEmergency && !forceFullThrottle)
                        {
                            double attScale = 1.0 - Math.Max(0.0, Math.Min(1.0, (burnAttErr - 35.0) / 10.0)) * 0.40;
                            rawThr *= attScale;
                        }

                        float targetBurnThr = Mathf.Clamp((float)rawThr, 0.28f, 1.00f);
                        float burnThrSlew = (forceFullThrottle || vertEmergency) ? 4.5f : 2.2f;
                        landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, targetBurnThr, burnThrSlew * fdt);
                        appliedThrottle = landSmoothedThrottle;
                    }
                    landBurnEngineLatched = true;
                    SetRocketThrottle(rocket, appliedThrottle);

                    if ((Time.fixedTime - superHeavyCatchLastBurnMidLogTime) >= 1.0f)
                    {
                        superHeavyCatchLastBurnMidLogTime = Time.fixedTime;
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] BurnMid: cAGL={catchAGL:0}m | Pad={xErrToPad:0}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | CmdP={cmdPitch:0.#}° | Thr={appliedThrottle:0.00} | ActiveEng={activeEngineCount} | tGo={burnTGo:F1}s");
                    }

                    if ((catchAGL <= 140.0 && Math.Abs(vY) <= 50.0) || catchAGL <= 80.0)
                    {
                        Debug.Log($"[SFSFlightProgram][SuperHeavyCatch] TerminalStart: cAGL={catchAGL:0}m | AGL={trueAGL:0}m | TowerTop={landCatchLastTowerTopAGL:F1}m | ArmTop={landCatchLastResolvedArmTopAGL:F1}m | ArmX={landCatchLastAutoArmOffsetM:F1}m | PocketAdj={landCatchLastPocketOffsetM:+0.00;-0.00;0.00}m | HoverBot={targetHoverBottomAGL:F1}m | Pad={xErrToPad:0}m | Standoff={standoffM:F1}m | vX={vX:0.0} | vY={vY:0.0} | Tilt={currentPitch:0.#}° | TWR={twr:0.00} | ActiveEng={activeEngineCount}");
                        landPhase = LandingPhase.TerminalAlignment;
                        superHeavyCatchLastTerminalWatchTime = -999f;
                        superHeavyCatchAntiHoverTimer = 0f;
                        superHeavyCatchHardFailsafeTimer = 0f;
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

