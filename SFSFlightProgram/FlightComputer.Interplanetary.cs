using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer
    {
        bool transferAutoPhysWarpActive = false;

        static readonly double[] InterplanetaryWarpTiers =
        {
            25000000.0, 10000000.0, 5000000.0, 2500000.0, 1000000.0, 500000.0, 250000.0, 100000.0,
            50000.0, 25000.0, 10000.0, 5000.0, 2500.0, 1000.0, 500.0, 250.0, 100.0, 50.0, 25.0,
            10.0, 5.0, 3.0, 2.0, 1.0
        };

        Double2 GetRocketLiveNoseWorldDir(Rocket rocket)
        {
            Vector2 liveNoseW = Vector2.zero;
            if (rocket != null)
            {
                liveNoseW = GetRocketThrustAxis(rocket);
                if (!IsFinite(liveNoseW) || liveNoseW.sqrMagnitude < 1e-6f)
                {
                    try
                    {
                        if (rocket.partHolder != null && rocket.partHolder.transform != null)
                            liveNoseW = (Vector2)rocket.partHolder.transform.up;
                    }
                    catch { }
                }
            }
            if (!IsFinite(liveNoseW) || liveNoseW.sqrMagnitude < 1e-6f)
                return Double2.up;
            Double2 res = new Double2(liveNoseW.x, liveNoseW.y);
            double m = res.magnitude;
            return m > 1e-9 ? (res / m) : Double2.up;
        }

        float ComputeFixedPitchForWorldDir(Rocket rocket, Double2 pos, Double2 worldDirUnit, out double actualNoseErrDeg)
        {
            actualNoseErrDeg = 180.0;
            if (rocket == null)
                return targetFixedPitch;

            double dirMag = worldDirUnit.magnitude;
            if (!IsFinite(dirMag) || dirMag < 1e-9)
                return targetFixedPitch;
            Double2 dirUnitD = worldDirUnit / dirMag;
            Vector2 dirW = new Vector2((float)dirUnitD.x, (float)dirUnitD.y).normalized;

            Vector2 localUp = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
            Double2 liveNoseD = GetRocketLiveNoseWorldDir(rocket);

            double dot = Math.Max(-1.0, Math.Min(1.0, Double2.Dot(liveNoseD, dirUnitD)));
            actualNoseErrDeg = Math.Acos(dot) * (180.0 / Math.PI);

            return Vector2.SignedAngle(dirW, localUp);
        }

        static Double2 RotateUnitVectorTowards(Double2 curDir, Double2 targetDir, double maxAngleRad)
        {
            double m1 = curDir.magnitude;
            double m2 = targetDir.magnitude;
            if (!IsFinite(m1) || m1 < 1e-9) return m2 > 1e-9 ? (targetDir / m2) : Double2.up;
            if (!IsFinite(m2) || m2 < 1e-9) return curDir / m1;
            Double2 u1 = curDir / m1;
            Double2 u2 = targetDir / m2;
            double dot = Math.Max(-1.0, Math.Min(1.0, Double2.Dot(u1, u2)));
            double ang = Math.Acos(dot);
            if (!IsFinite(ang) || ang <= maxAngleRad || ang < 1e-9)
                return u2;
            double cross = u1.x * u2.y - u1.y * u2.x;
            double signedStep = cross >= 0.0 ? maxAngleRad : -maxAngleRad;
            double ca = Math.Cos(signedStep);
            double sa = Math.Sin(signedStep);
            return new Double2(u1.x * ca - u1.y * sa, u1.x * sa + u1.y * ca);
        }

        void DropRailsWarpOnly(WorldTime wt)
        {
            if (wt == null) return;
            if (!wt.realtimePhysics.Value || wt.timewarpSpeed >= 4.5)
            {
                SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                transferAutoPhysWarpActive = false;
            }
        }

        void ResetTransferTimewarpTo1x()
        {
            WorldTime wt = WorldTime.main;
            if (wt != null)
            {
                if (!wt.realtimePhysics.Value || wt.timewarpSpeed >= 4.5)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                else if (transferAutoPhysWarpActive && wt.timewarpSpeed > 1.01)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
            }
            transferAutoPhysWarpActive = false;
        }

        void ApplyTransferPhysicsWarp(Rocket rocket, bool allow3x, bool needPrecision1x)
        {
            WorldTime wt = WorldTime.main;
            if (wt == null || rocket == null || !IsPlayerFocusedRocket(rocket))
                return;

            if (!wt.realtimePhysics.Value || wt.timewarpSpeed >= 4.5)
            {
                double targetPhys = (!needPrecision1x && allow3x) ? 3.0 : 1.0;
                SetInterplanetaryWarpState(wt, targetPhys, realtime: true);
                transferAutoPhysWarpActive = targetPhys > 1.01;
                return;
            }

            if (needPrecision1x)
            {
                if (transferAutoPhysWarpActive && wt.timewarpSpeed > 1.01)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                transferAutoPhysWarpActive = false;
                return;
            }

            if (allow3x)
            {
                if (!transferAutoPhysWarpActive && wt.timewarpSpeed < 1.1)
                {
                    SetInterplanetaryWarpState(wt, 3.0, realtime: true);
                    transferAutoPhysWarpActive = true;
                }
            }
        }

        static readonly MethodInfo worldTimeGetRailsSpeedMethod =
            AccessTools.Method(typeof(WorldTime), "GetTimewarpSpeed_Rails", new[] { typeof(int) });

        static void SyncInterplanetaryRailsIndex(WorldTime wt, double speed, out double resolvedSpeed)
        {
            resolvedSpeed = speed;
            if (wt == null) return;
            try
            {
                if (speed < 5.0)
                {
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, speed);
                    return;
                }

                int maxPhys = Math.Max(2, DualFlightTimewarpPatch.GetMaxPhysicsIndex());
                int maxIdx = Math.Max(maxPhys + 1, DualFlightTimewarpPatch.GetMaxIndex());
                int railsCount = Math.Max(1, maxIdx - maxPhys);

                if (worldTimeGetRailsSpeedMethod != null)
                {
                    int bestRailsIdx = 1;
                    double bestVal = 5.0;
                    bool foundLeq = false;
                    for (int rIdx = 1; rIdx <= railsCount; rIdx++)
                    {
                        try
                        {
                            double spdAtIdx = (double)worldTimeGetRailsSpeedMethod.Invoke(null, new object[] { rIdx });
                            if (IsFinite(spdAtIdx) && spdAtIdx >= 5.0)
                            {
                                if (rIdx == 1 && !foundLeq)
                                {
                                    bestVal = spdAtIdx;
                                    bestRailsIdx = rIdx;
                                }
                                if (spdAtIdx <= speed + 1e-6 && (!foundLeq || spdAtIdx > bestVal))
                                {
                                    foundLeq = true;
                                    bestRailsIdx = rIdx;
                                    bestVal = spdAtIdx;
                                }
                            }
                        }
                        catch { }
                    }
                    wt.timewarpIndex = maxPhys + bestRailsIdx;
                    resolvedSpeed = bestVal;
                    return;
                }

                resolvedSpeed = Math.Max(5.0, SnapInterplanetaryWarpTier(speed));
                DualFlightTimewarpPatch.SyncRailsWarpIndex(wt, resolvedSpeed);
            }
            catch { }
        }

        bool GetInterplanetaryState(
            Rocket rocket,
            out Planet planet,
            out Double2 pos,
            out Double2 vel,
            out double r,
            out double planetRadius,
            out double alt,
            out double vr,
            out double vt,
            out double mu,
            out double ap,
            out double pe,
            out bool hasAtmo,
            out double atmoHeight)
        {
            planet = null;
            pos = Double2.zero;
            vel = Double2.zero;
            r = 0.0;
            planetRadius = 1.0;
            alt = 0.0;
            vr = 0.0;
            vt = 0.0;
            mu = 1e10;
            ap = 0.0;
            pe = 0.0;
            hasAtmo = false;
            atmoHeight = 0.0;

            if (rocket == null || rocket.location == null)
                return false;

            Double2 upD;
            Double2 rightD;
            if (!TryGetLivePlanetaryKinematics(rocket, out planet, out pos, out vel, out upD, out rightD))
            {
                try
                {
                    Location loc = rocket.location.Value;
                    planet = loc.planet;
                    pos = loc.position;
                    vel = loc.velocity;
                    double rL = pos.magnitude;
                    if (planet == null || !IsFinite(rL) || rL <= 1.0)
                        return false;
                    upD = pos / rL;
                    rightD = new Double2(upD.y, -upD.x);
                }
                catch
                {
                    return false;
                }
            }

            r = pos.magnitude;
            if (planet == null || !IsFinite(r) || r <= 1.0)
                return false;

            planetRadius = Math.Max(1.0, planet.Radius);
            alt = r - planetRadius;
            vr = Double2.Dot(vel, upD);
            vt = Double2.Dot(vel, rightD);
            mu = InterplanetaryMath.GetPlanetMu(planet);
            atmoHeight = InterplanetaryMath.GetPlanetAtmosphereHeight(planet, out hasAtmo);
            double gAtR = SfsReflectionHelper.GetPlanetGravityAtRadius(planet, r, planetRadius);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, gAtR, out ap, out pe);
            return true;
        }

        bool TryRecoverPrematureTargetSoi(Rocket rocket, Planet commonParent, Planet targetPlanet, string contextTag)
        {
            if (rocket == null || commonParent == null || rocket.physics == null)
                return false;

            if (!GetInterplanetaryState(rocket, out Planet curP, out Double2 pos, out Double2 vel,
                out double rNow, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                return false;
            }

            if (curP == null || curP == commonParent || curP.parentBody != commonParent)
                return false;

            double soiR = (IsFinite(curP.SOI) && curP.SOI > curP.Radius) ? curP.SOI : curP.Radius * 12.0;
            if (rNow <= soiR * 1.08)
                return false;

            string pathDiag = "none";
            try
            {
                var traj = rocket.physics.trajectory;
                if (traj != null && traj.paths != null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append(traj.paths.Count).Append(":[");
                    for (int i = 0; i < traj.paths.Count; i++)
                    {
                        var p = traj.paths[i];
                        if (i > 0) sb.Append(",");
                        if (p == null) { sb.Append("null"); continue; }
                        sb.Append(p.Planet != null ? p.Planet.codeName : "?")
                          .Append("(").Append(p.PathType).Append(",end=").Append(p.PathEndTime.ToString("0.#")).Append(")");
                    }
                    sb.Append("]");
                    pathDiag = sb.ToString();
                }
            }
            catch { }

            double nowWt = GetCurrentWorldTime();
            bool physModeNow = false;
            try { physModeNow = rocket.physics.PhysicsMode; } catch { }
            double warpNow = WorldTime.main != null ? WorldTime.main.timewarpSpeed : 1.0;
            bool rtNow = WorldTime.main == null || WorldTime.main.realtimePhysics.Value;
            Debug.LogWarning($"[SFSFlightProgram][Interplanetary][PrematureSoiDiag] ctx={contextTag} | body={InterplanetaryMath.GetBodyDisplayName(curP)} | r={rNow:0}m | SOI={soiR:0}m | v={vel.magnitude:0.#}m/s | physMode={physModeNow} | wt={nowWt:0.#} | warp={warpNow:0.#} | realtime={rtNow} | paths={pathDiag}");

            DropRailsWarpOnly(WorldTime.main);

            if (!InterplanetaryMath.TryGetBodyStateAtTime(curP, nowWt, out Double2 tPos, out Double2 tVel))
                return false;

            Double2 sunPos = tPos + pos;
            Double2 sunVel = tVel + vel;
            if (!IsFinite(sunPos.x) || !IsFinite(sunPos.y) || !IsFinite(sunVel.x) || !IsFinite(sunVel.y) ||
                sunPos.magnitude <= commonParent.Radius * 2.0)
            {
                return false;
            }

            try
            {
                Location sunLoc = new Location(nowWt, commonParent, sunPos, sunVel);
                if (WorldView.main != null && IsPlayerFocusedRocket(rocket))
                    WorldView.main.SetViewLocation(sunLoc);
                rocket.physics.SetLocationAndState(sunLoc, true);
                if (rocket.rb2d != null && WorldView.main != null)
                {
                    Vector2 localVel = WorldView.ToLocalVelocity(sunVel);
                    if (IsFinite(localVel))
                        rocket.rb2d.linearVelocity = localVel;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] TryRecoverPrematureTargetSoi exception: {ex.Message}");
                return false;
            }

            Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Recovered premature SOI jump ({contextTag}): {InterplanetaryMath.GetBodyDisplayName(curP)} (r={rNow:0}m) -> {InterplanetaryMath.GetBodyDisplayName(commonParent)} (r={sunPos.magnitude:0}m, v={sunVel.magnitude:0.#}m/s)");
            return true;
        }

        void EstimateBurnDurationForDv(
            Rocket rocket,
            double dvReq,
            out double tBurn,
            out double availDvMs,
            out int activeEngines)
        {
            tBurn = 0.0;
            availDvMs = 0.0;
            activeEngines = 0;
            if (rocket == null)
                return;

            ComputeActiveEnginePhysics(
                rocket,
                GetRocketThrustAxis(rocket),
                out double maxThrust,
                out double maxAccel,
                out double maxMdot,
                out double ve,
                out double liveMass,
                out double availFuelMass,
                out activeEngines,
                out _);

            bool infFuel = false;
            try
            {
                if (SandboxSettings.main != null && SandboxSettings.main.settings != null)
                    infFuel = SandboxSettings.main.settings.infiniteFuel;
            }
            catch { }

            if (infFuel)
            {
                availDvMs = double.PositiveInfinity;
            }
            else if (ve > 10.0 && liveMass > 0.05)
            {
                double dryMass = Math.Max(0.05, liveMass - Math.Max(0.0, availFuelMass));
                if (liveMass > dryMass)
                    availDvMs = ve * Math.Log(liveMass / dryMass);
            }

            if (dvReq <= 0.1)
            {
                tBurn = 0.0;
                return;
            }

            if (maxThrust > 1e-4 && liveMass > 0.05)
            {
                if (ve > 10.0 && maxMdot > 1e-6)
                {
                    double mFinal = liveMass * Math.Exp(-dvReq / ve);
                    tBurn = Math.Max(0.0, (liveMass - mFinal) / maxMdot);
                }
                else if (maxAccel > 1e-5)
                {
                    tBurn = dvReq / maxAccel;
                }
                else
                {
                    tBurn = (liveMass * dvReq) / maxThrust;
                }
            }
            else
            {
                tBurn = dvReq / 15.0;
            }
        }

        static double SnapInterplanetaryWarpTier(double maxDesired)
        {
            for (int i = 0; i < InterplanetaryWarpTiers.Length; i++)
            {
                if (InterplanetaryWarpTiers[i] <= maxDesired + 1e-6)
                    return InterplanetaryWarpTiers[i];
            }
            return 1.0;
        }

        void SetInterplanetaryWarpState(WorldTime wt, double speed, bool realtime)
        {
            if (wt == null) return;
            try
            {
                if (realtime || speed < 5.0)
                {
                    double physSpd = speed >= 2.5 ? 3.0 : (speed >= 1.5 ? 2.0 : 1.0);
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, physSpd);
                    wt.SetState(physSpd, true, false);
                }
                else
                {
                    double maxGameWarp = WorldTime.MaxTimewarpSpeed;
                    double clampedSpeed = (IsFinite(maxGameWarp) && maxGameWarp >= 5.0)
                        ? Math.Min(speed, maxGameWarp)
                        : speed;
                    SyncInterplanetaryRailsIndex(wt, clampedSpeed, out double resolvedSpeed);
                    if (IsFinite(maxGameWarp) && maxGameWarp >= 5.0 && resolvedSpeed > maxGameWarp)
                        SyncInterplanetaryRailsIndex(wt, maxGameWarp, out resolvedSpeed);
                    wt.SetState(resolvedSpeed, false, false);
                }
            }
            catch { }
        }

        void StepInterplanetaryAutoWarp(
            Rocket rocket,
            Planet planet,
            double altSeaLevel,
            double timeToEventSec,
            bool allowSurfaceWarp,
            double dropToRealtimeSec = 6.0,
            bool approachingSoiBoundary = false)
        {
            WorldTime wt = WorldTime.main;
            if (wt == null || rocket == null || !IsPlayerFocusedRocket(rocket))
                return;

            bool throttleOff = rocket.throttle == null || !rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value <= 0.005f;
            if (!throttleOff || timeToEventSec <= dropToRealtimeSec)
            {
                ResetTransferTimewarpTo1x();
                return;
            }

            bool clamp3x = FlightComputerManager.ShouldClampTimewarpToPhysics3x() ||
                           FlightComputerManager.AnyOtherComputerNeedsRealtime(this);
            bool onSurfaceNow = IsRocketOnSurface(rocket);
            double safeOrbAlt = InterplanetaryMath.GetSafeOrbitalTimewarpAlt(planet);
            bool safeForRails = (allowSurfaceWarp && onSurfaceNow) || altSeaLevel > safeOrbAlt;

            if (!safeForRails)
            {
                ResetTransferTimewarpTo1x();
                return;
            }

            if (clamp3x)
            {
                if (!wt.realtimePhysics.Value || wt.timewarpSpeed > 3.05 || (!transferAutoPhysWarpActive && wt.timewarpSpeed < 1.1))
                {
                    SetInterplanetaryWarpState(wt, 3.0, realtime: true);
                    transferAutoPhysWarpActive = true;
                }
                return;
            }

            double maxGameWarp = WorldTime.MaxTimewarpSpeed;
            double maxRailsCap = Math.Min(25000000.0, (IsFinite(maxGameWarp) && maxGameWarp > 5.0) ? maxGameWarp : 1000000.0);
            double dtFrame = Math.Max(0.016, Math.Min(0.06, (double)Time.unscaledDeltaTime));

            if (!approachingSoiBoundary)
            {
                if (timeToEventSec > 35.0)
                {
                    double desiredWarp = timeToEventSec / 2.2;
                    double safeMax = Math.Max(1.0, (timeToEventSec - 30.0) / (dtFrame * 3.0));
                    double targetRails = Math.Min(maxRailsCap, Math.Min(desiredWarp, safeMax));
                    if (targetRails >= 5.0 && (!wt.realtimePhysics.Value || WorldTime.CanTimewarp(false, false, out _) || onSurfaceNow))
                    {
                        transferAutoPhysWarpActive = false;
                        if (wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - targetRails) > Math.Max(1.0, targetRails * 0.08))
                            SetInterplanetaryWarpState(wt, targetRails, realtime: false);
                        return;
                    }
                }
            }
            else
            {
                bool insideChildSoi = planet != null && planet.parentBody != null;
                double soiRailsCap = insideChildSoi ? Math.Min(maxRailsCap, 100000.0) : maxRailsCap;
                if (timeToEventSec > 30.0)
                {
                    double desiredWarp = timeToEventSec > 60000.0 ? (timeToEventSec / 2.2) : (timeToEventSec / 2.5);
                    double safeMax = Math.Max(1.0, (timeToEventSec - 30.0) / (dtFrame * 8.0));
                    double targetRails = Math.Min(soiRailsCap, Math.Min(desiredWarp, safeMax));
                    if (targetRails >= 5.0 && (!wt.realtimePhysics.Value || WorldTime.CanTimewarp(false, false, out _) || onSurfaceNow))
                    {
                        transferAutoPhysWarpActive = false;
                        if (wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - targetRails) > Math.Max(1.0, targetRails * 0.08))
                            SetInterplanetaryWarpState(wt, targetRails, realtime: false);
                        return;
                    }
                }
            }

            ApplyTransferPhysicsWarp(rocket, allow3x: true, needPrecision1x: false);
        }

        IEnumerator ExecuteWaitLaunchWindow(string targetPlanetName, float leadSeconds)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            if (string.IsNullOrWhiteSpace(targetPlanetName))
            {
                string emptyMsg = Localization.T(
                    "Wait Launch Window gagal: nama planet tujuan kosong!",
                    "Wait Launch Window failed: target body name is empty!");
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] WaitWindow Error: {emptyMsg}");
                SafeMsgLog(emptyMsg);
                yield break;
            }

            Planet targetBody = InterplanetaryMath.ResolvePlanetByName(targetPlanetName);
            if (targetBody == null)
            {
                string notFoundMsg = Localization.T(
                    $"Target planet '{targetPlanetName}' tidak ditemukan!",
                    $"Target body '{targetPlanetName}' not found!");
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] WaitWindow Error: {notFoundMsg}");
                SafeMsgLog(notFoundMsg);
                yield break;
            }

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            string targetLabel = InterplanetaryMath.GetBodyDisplayName(targetBody);
            isExecutingInterplanetary = true;
            isPassiveOrbitWaiting = true;
            bool loggedEntry = false;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                    isPassiveOrbitWaiting = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curPlanet, out Double2 pos, out Double2 vel,
                    out _, out _, out double alt, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curPlanet == targetBody)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] WaitWindow Done: rocket already at {targetLabel}.");
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                bool onSurfaceNow = IsRocketOnSurface(rocket);
                double effLead = leadSeconds > 0.1f ? (double)leadSeconds : (onSurfaceNow ? 180.0 : 25.0);
                double worldTime = GetCurrentWorldTime();
                BodyTransferRoute route = InterplanetaryMath.ClassifyRoute(curPlanet, targetBody);
                TransferWindowInfo win = InterplanetaryMath.ComputeTransferWindow(curPlanet, targetBody, pos, vel, onSurfaceNow, worldTime);

                double curDeg = win.CurrentPhaseRad * (180.0 / Math.PI);
                double idealDeg = win.IdealPhaseRad * (180.0 / Math.PI);
                double errDeg = win.PhaseErrorRad * (180.0 / Math.PI);

                if (!loggedEntry)
                {
                    loggedEntry = true;
                    string originName = InterplanetaryMath.GetBodyDisplayName(curPlanet);
                    Debug.Log($"[SFSFlightProgram][Interplanetary] WaitWindow Start: origin={originName} -> target={targetLabel} | route={route.Kind} | onSurface={onSurfaceNow} | lead={effLead:0.#}s | curPhase={curDeg:0.#}° | ideal={idealDeg:0.#}° | err={errDeg:0.#}° | tWin={win.TimeToWindowSec:0.#}s | tof={win.TransferTimeSec:0.#}s | estEjDv={win.EstEjectionDvMs:0.#}m/s | estCapDv={win.EstCaptureDvMs:0.#}m/s | valid={win.Valid}");
                }

                if (!win.Valid)
                {
                    string errMsg = Localization.T(
                        $"Rute Launch Window ke {targetLabel} tidak valid / belum siap!",
                        $"Launch Window route to {targetLabel} invalid / unavailable!");
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] WaitWindow Invalid: {curPlanet?.codeName} -> {targetLabel} (route={route.Kind})");
                    SafeMsgLog(errMsg);
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                bool windowOpen = route.Kind == TransferRouteKind.SiblingBodies
                    ? (win.TimeToWindowSec <= effLead)
                    : (win.TimeToWindowSec <= effLead || Math.Abs(win.PhaseErrorRad) <= 0.045);

                if (windowOpen)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] WaitWindow Open: target={targetLabel} | curPhase={curDeg:0.#}° | ideal={idealDeg:0.#}° | err={errDeg:0.#}° | tWin={win.TimeToWindowSec:0.#}s");
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    ResetTransferTimewarpTo1x();
                    if (IsOnRailsTimewarp())
                        yield return StartCoroutine(DropTimewarpOnceAndYield());

                    SafeMsgLog(Localization.T(
                        $"Launch Window terbuka! -> {targetLabel} (dV ~{win.EstEjectionDvMs:0} m/s)",
                        $"Launch Window OPEN! -> {targetLabel} (dV ~{win.EstEjectionDvMs:0} m/s)"));
                    yield break;
                }

                double waitRem = Math.Max(0.0, win.TimeToWindowSec - effLead);
                StepInterplanetaryAutoWarp(rocket, curPlanet, alt, waitRem, allowSurfaceWarp: onSurfaceNow, dropToRealtimeSec: 1.5, approachingSoiBoundary: false);

                if (CanUpdateDetailText())
                {
                    string clampTag = FlightComputerManager.ShouldClampTimewarpToPhysics3x() ? " [Wait3x]" : "";
                    CurrentDetailText = $"Wait Window [{targetLabel}]{clampTag} | Phase:{curDeg:0.#}°/{idealDeg:0.#}° | T-{InterplanetaryMath.FormatDuration(waitRem)}";
                }

                yield return null;
            }
        }

        IEnumerator ExecuteCaptureOrbit(float targetOrbitAltMeters, Planet expectedBody = null)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            isExecutingInterplanetary = true;
            SetRocketThrottle(rocket, 0f);

            Planet captureBody = expectedBody;
            double captureTargetAlt = 0.0;
            string bodyName = captureBody != null ? InterplanetaryMath.GetBodyDisplayName(captureBody) : "Body";
            bool loggedStart = false;
            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet planet, out Double2 pos, out Double2 vel,
                    out double rCoast, out double pRad, out double alt, out double vr, out _, out double mu, out double ap, out double pe, out bool hasAtmo, out double atmoH))
                {
                    yield return null;
                    continue;
                }

                if (captureBody == null)
                    captureBody = planet;

                if (planet != captureBody)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    DropRailsWarpOnly(WorldTime.main);
                    string expName = InterplanetaryMath.GetBodyDisplayName(captureBody);
                    string curName = InterplanetaryMath.GetBodyDisplayName(planet);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CaptureAborted: left {expName} SOI (now in {curName})");
                    SafeMsgLog(Localization.T(
                        $"Capture dibatalkan: keluar SOI {expName} (sekarang di {curName})!",
                        $"Capture aborted: left {expName} SOI (now in {curName})!"));
                    AbortProgram();
                    yield break;
                }

                if (captureBody.parentBody != null && IsFinite(captureBody.SOI) && captureBody.SOI > captureBody.Radius && rCoast > captureBody.SOI * 1.10)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    DropRailsWarpOnly(WorldTime.main);
                    string guardBodyName = InterplanetaryMath.GetBodyDisplayName(captureBody);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] OutOfSoiGuard: body={guardBodyName} alt={alt:0}m > SOI={captureBody.SOI:0}m");
                    bool recoveredToParent = TryRecoverPrematureTargetSoi(rocket, captureBody.parentBody, captureBody, "CaptureOrbitCoast");
                    if (!recoveredToParent)
                    {
                        float guardStart = Time.unscaledTime;
                        while (Time.unscaledTime - guardStart < 3.0f)
                        {
                            if (HasRunBeenInvalidated(runGen, ref lastWt))
                            {
                                isPassiveOrbitWaiting = false;
                                isExecutingInterplanetary = false;
                                yield break;
                            }
                            DropRailsWarpOnly(WorldTime.main);
                            yield return null;
                            rocket = GetControlledRocket();
                            if (rocket != null && GetInterplanetaryState(rocket, out Planet gPlanet, out _, out _,
                                out double gR, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                            {
                                if (gPlanet != captureBody || gR <= captureBody.SOI * 1.10)
                                    break;
                            }
                        }
                    }
                    rocket = GetControlledRocket();
                    if (rocket != null && GetInterplanetaryState(rocket, out Planet chkCapP, out _, out _,
                        out double chkCapR, out _, out _, out _, out _, out _, out _, out _, out _, out _) &&
                        chkCapP == captureBody && chkCapR <= captureBody.SOI * 1.10)
                    {
                        continue;
                    }

                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(GetControlledRocket(), 0f, false, false);
                    DropRailsWarpOnly(WorldTime.main);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CaptureAborted: OutOfSoiGuard at {guardBodyName} (recoveredToParent={recoveredToParent})");
                    SafeMsgLog(Localization.T(
                        $"Capture dibatalkan: di luar SOI {guardBodyName}!",
                        $"Capture aborted: outside {guardBodyName} SOI!"));
                    AbortProgram();
                    yield break;
                }

                bodyName = InterplanetaryMath.GetBodyDisplayName(planet);
                double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(planet);
                double peSafetyFloor = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(planet);
                bool isAutoSafe = targetOrbitAltMeters <= 100f;
                captureTargetAlt = targetOrbitAltMeters > 100f
                    ? Math.Max((double)targetOrbitAltMeters, peSafetyFloor + 1000.0)
                    : idealLowAlt;
                double baseGoalAp = Math.Max(captureTargetAlt, Math.Max(pe, peSafetyFloor) * 1.12 + 4000.0);
                double maxCapturedSoiAp = IsFinite(planet.SOI) && planet.SOI > pRad
                    ? (planet.SOI - pRad) * 0.75
                    : double.MaxValue;

                InterplanetaryMath.ComputeTimeToPeriapsis(pos, vel, mu, out double timeToPe, out double peRadius, out double vAtPe, out double energy);
                if (!loggedStart)
                {
                    loggedStart = true;
                    Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureStart: body={bodyName} | atmo={atmoH:0}m | alt={alt:0}m | Pe={pe:0}m | targetAlt={captureTargetAlt:0}m | peFloor={peSafetyFloor:0}m | tToPe={timeToPe:0.#}s | energy={energy:0.#}");
                }

                bool alreadyCapturedSafe = false;
                if (energy < 0.0 && !double.IsInfinity(ap) && ap < maxCapturedSoiAp && pe >= peSafetyFloor)
                {
                    alreadyCapturedSafe = isAutoSafe
                        ? (ap <= Math.Max(captureTargetAlt * 2.2, pe * 1.8 + 20000.0))
                        : (ap <= Math.Max(baseGoalAp * 1.15, baseGoalAp + 4000.0));
                }
                if (alreadyCapturedSafe)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureSkipped: already in safe low orbit at {bodyName} (Ap={ap:0}m, Pe={pe:0}m, autoSafe={isAutoSafe})");
                    SafeMsgLog(Localization.T(
                        $"Orbit {bodyName} sudah tercapai (Ap:{SfsReflectionHelper.FormatMeters(ap)} Pe:{SfsReflectionHelper.FormatMeters(pe)})!",
                        $"Orbit around {bodyName} already stable (Ap:{SfsReflectionHelper.FormatMeters(ap)} Pe:{SfsReflectionHelper.FormatMeters(pe)})!"));
                    yield break;
                }

                if (energy >= 0.0 && vr > 10.0)
                {
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CaptureAborted: outbound hyperbolic escape past Pe at {bodyName} (alt={alt:0}m, vr=+{vr:0.#}m/s, energy=+{energy:0.#}).");
                    SafeMsgLog(Localization.T(
                        $"Capture Orbit dibatalkan: roket sedang keluar menjauhi {bodyName} (lewat Pe)!",
                        $"Capture Orbit aborted: rocket is escaping outbound past periapsis at {bodyName}!"));
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    yield break;
                }

                double effCoastAp = Math.Max(captureTargetAlt, (peRadius - pRad) * 1.05 + 1500.0);
                double rTargetAp = pRad + Math.Max(effCoastAp, peRadius - pRad);
                double aCap = 0.5 * (peRadius + rTargetAp);
                double vDesiredPe = Math.Sqrt(Math.Max(0.0, mu * (2.0 / peRadius - 1.0 / aCap)));
                double dvReq = Math.Max(0.0, vAtPe - vDesiredPe);
                EstimateBurnDurationForDv(rocket, dvReq, out double tBurn, out _, out _);

                double halfBurn = tBurn * 0.5;
                double igniteLead = halfBurn + 1.5;
                double alignLead = halfBurn + 12.0;

                bool nearPeForBurn = (energy >= 0.0 && vr >= 0.0) ||
                    (energy < 0.0 && vr >= 0.0 && !double.IsInfinity(ap) && alt <= pe + Math.Max(4000.0, (ap - pe) * 0.15));
                if (nearPeForBurn || timeToPe <= igniteLead)
                {
                    isPassiveOrbitWaiting = false;
                    break;
                }

                if (timeToPe <= alignLead)
                {
                    isPassiveOrbitWaiting = false;
                    currentSteering = SteeringMode.Retrograde;
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    float retroErr = vel.sqrMagnitude > 1.0 ? Vector2.Angle(axis, (-vel).ToVector2.normalized) : 0f;
                    ManageAutoLandEntryRcs(rocket, retroErr, true, retroErr > 6f);
                    ApplyTransferPhysicsWarp(rocket, allow3x: retroErr > 12f && timeToPe > igniteLead + 4.0, needPrecision1x: retroErr <= 12f || timeToPe <= igniteLead + 4.0);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Capture Align [{bodyName}] | T-Pe:{timeToPe:0.#}s | dV:{dvReq:0}m/s";
                }
                else
                {
                    isPassiveOrbitWaiting = true;
                    currentSteering = SteeringMode.Manual;
                    StepInterplanetaryAutoWarp(rocket, planet, alt, Math.Max(0.0, timeToPe - alignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5, approachingSoiBoundary: false);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Capture Coast [{bodyName}] | Pe:{SfsReflectionHelper.FormatMeters(pe)} | T-Pe:{InterplanetaryMath.FormatDuration(timeToPe)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureBurnStart: body={bodyName} | targetAlt={captureTargetAlt:0}m");
            SafeMsgLog(Localization.T(
                $"Memulai Capture Burn di {bodyName} (Target: {SfsReflectionHelper.FormatMeters(captureTargetAlt)})",
                $"Starting Capture Burn at {bodyName} (Target: {SfsReflectionHelper.FormatMeters(captureTargetAlt)})"));

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet planet, out Double2 pos, out Double2 vel,
                    out double r, out double pRad, out double alt, out _, out _, out double mu, out double ap, out double pe, out bool _, out double _))
                {
                    yield return null;
                    continue;
                }

                if (planet != captureBody)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    isExecutingInterplanetary = false;
                    isPassiveOrbitWaiting = false;
                    DropRailsWarpOnly(WorldTime.main);
                    string expName = InterplanetaryMath.GetBodyDisplayName(captureBody);
                    string curName = InterplanetaryMath.GetBodyDisplayName(planet);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CaptureAborted: left {expName} SOI (now in {curName})");
                    SafeMsgLog(Localization.T(
                        $"Capture dibatalkan: keluar SOI {expName} (sekarang di {curName})!",
                        $"Capture aborted: left {expName} SOI (now in {curName})!"));
                    AbortProgram();
                    yield break;
                }

                if (captureBody.parentBody != null && IsFinite(captureBody.SOI) && captureBody.SOI > captureBody.Radius && r > captureBody.SOI * 1.10)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    DropRailsWarpOnly(WorldTime.main);
                    string guardBodyName = InterplanetaryMath.GetBodyDisplayName(captureBody);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] OutOfSoiGuard: body={guardBodyName} alt={alt:0}m > SOI={captureBody.SOI:0}m");
                    bool recoveredToParent = TryRecoverPrematureTargetSoi(rocket, captureBody.parentBody, captureBody, "CaptureOrbitBurn");
                    if (!recoveredToParent)
                    {
                        float guardStart = Time.unscaledTime;
                        while (Time.unscaledTime - guardStart < 3.0f)
                        {
                            if (HasRunBeenInvalidated(runGen, ref lastWt))
                            {
                                isExecutingInterplanetary = false;
                                isPassiveOrbitWaiting = false;
                                yield break;
                            }
                            DropRailsWarpOnly(WorldTime.main);
                            yield return null;
                            rocket = GetControlledRocket();
                            if (rocket != null && GetInterplanetaryState(rocket, out Planet gPlanet, out _, out _,
                                out double gR, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                            {
                                if (gPlanet != captureBody || gR <= captureBody.SOI * 1.10)
                                    break;
                            }
                        }
                    }
                    rocket = GetControlledRocket();
                    if (rocket != null && GetInterplanetaryState(rocket, out Planet chkCapP, out _, out _,
                        out double chkCapR, out _, out _, out _, out _, out _, out _, out _, out _, out _) &&
                        chkCapP == captureBody && chkCapR <= captureBody.SOI * 1.10)
                    {
                        continue;
                    }

                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(GetControlledRocket(), 0f, false, false);
                    isExecutingInterplanetary = false;
                    isPassiveOrbitWaiting = false;
                    DropRailsWarpOnly(WorldTime.main);
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CaptureAborted: OutOfSoiGuard at {guardBodyName} (recoveredToParent={recoveredToParent})");
                    SafeMsgLog(Localization.T(
                        $"Capture dibatalkan: di luar SOI {guardBodyName}!",
                        $"Capture aborted: outside {guardBodyName} SOI!"));
                    AbortProgram();
                    yield break;
                }

                double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(planet);
                double peSafetyFloor = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(planet);
                captureTargetAlt = targetOrbitAltMeters > 100f
                    ? Math.Max((double)targetOrbitAltMeters, peSafetyFloor + 1000.0)
                    : idealLowAlt;
                double baseGoalAp = Math.Max(captureTargetAlt, Math.Max(pe, peSafetyFloor) * 1.12 + 4000.0);
                double maxCapturedSoiAp = IsFinite(planet.SOI) && planet.SOI > pRad
                    ? (planet.SOI - pRad) * 0.75
                    : double.MaxValue;

                InterplanetaryMath.ComputeTimeToPeriapsis(pos, vel, mu, out _, out double peR, out _, out double energy);
                double rGoalPe = Math.Max(pRad + peSafetyFloor, Math.Min(r, peR));
                double rGoalAp = pRad + Math.Max(baseGoalAp, Math.Max(pe, alt));
                double aCap = 0.5 * (rGoalPe + rGoalAp);
                double vNowGoal = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / aCap)));
                double dvRem = Math.Max(0.0, vel.magnitude - vNowGoal);

                bool capturedDone = energy < 0.0 && !double.IsInfinity(ap) && ap < maxCapturedSoiAp &&
                                    ap <= baseGoalAp;
                bool peFloorHit = energy < 0.0 && pe <= peSafetyFloor;

                EstimateBurnDurationForDv(rocket, dvRem, out _, out _, out int activeEng);
                float totalFuel = GetRocketFuelPercent(rocket, false);

                if (capturedDone || peFloorHit || activeEng == 0 || totalFuel <= 0.05f || dvRem <= 0.4)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    isExecutingInterplanetary = false;
                    isPassiveOrbitWaiting = false;
                    ResetTransferTimewarpTo1x();

                    string reason = peFloorHit
                        ? $"Pe safety floor ({SfsReflectionHelper.FormatMeters(pe)})"
                        : (activeEng == 0 || totalFuel <= 0.05f ? "Fuel/Engines out" : $"Ap:{SfsReflectionHelper.FormatMeters(ap)} Pe:{SfsReflectionHelper.FormatMeters(pe)}");
                    Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureBurnEnd: body={bodyName} | reason={reason} | fuel={totalFuel:0.#}%");
                    SafeMsgLog(Localization.T(
                        $"Capture Orbit selesai di {bodyName}! ({reason})",
                        $"Capture Orbit complete at {bodyName}! ({reason})"));
                    yield break;
                }

                ApplyTransferPhysicsWarp(rocket, allow3x: dvRem > 25.0, needPrecision1x: dvRem <= 25.0);
                currentSteering = SteeringMode.Retrograde;
                Vector2 thrustAxis = GetRocketThrustAxis(rocket);
                Vector2 retroDir = vel.sqrMagnitude > 1.0 ? (-vel).ToVector2.normalized : -thrustAxis;
                float retroErr = Vector2.Angle(thrustAxis, retroDir);
                ManageAutoLandEntryRcs(rocket, retroErr, true, retroErr > 5f);

                float thr = 0f;
                if (retroErr <= 25f)
                {
                    thr = dvRem < 35.0 ? Mathf.Clamp((float)(dvRem / 35.0), 0.04f, 1.0f) : 1.0f;
                    if (energy < 0.0 && pe < peSafetyFloor + 12000.0)
                    {
                        float floorCap = Mathf.Clamp((float)((pe - peSafetyFloor) / 12000.0), 0.04f, 0.35f);
                        thr = Math.Min(thr, floorCap);
                    }
                }
                SetRocketThrottle(rocket, thr);

                if (CanUpdateDetailText())
                {
                    string apTxt = double.IsInfinity(ap) ? "ESC" : SfsReflectionHelper.FormatMeters(ap);
                    CurrentDetailText = $"Capture Burn [{bodyName}] | dV:{dvRem:0}m/s | Ap:{apTxt} | Pe:{SfsReflectionHelper.FormatMeters(pe)}";
                }

                yield return null;
            }
        }

        IEnumerator ExecuteTransferToOrbit(string targetPlanetName, float targetOrbitAltMeters)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            if (string.IsNullOrWhiteSpace(targetPlanetName))
            {
                Debug.LogWarning("[SFSFlightProgram][Interplanetary] Transfer Error: target body name is empty!");
                SafeMsgLog(Localization.T("Nama planet tujuan Transfer kosong!", "Transfer target body name is empty!"));
                yield break;
            }

            Planet targetBody = InterplanetaryMath.ResolvePlanetByName(targetPlanetName);
            if (targetBody == null)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Transfer Error: target '{targetPlanetName}' not found.");
                SafeMsgLog(Localization.T(
                    $"Target planet '{targetPlanetName}' tidak ditemukan!",
                    $"Target body '{targetPlanetName}' not found!"));
                yield break;
            }

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            if (!GetInterplanetaryState(rocket, out Planet originBody, out Double2 pos, out Double2 vel,
                out _, out _, out double alt, out _, out _, out _, out _, out double pe, out bool hasAtmo, out double atmoH))
            {
                yield break;
            }

            BodyTransferRoute route = InterplanetaryMath.ClassifyRoute(originBody, targetBody);
            string originName = InterplanetaryMath.GetBodyDisplayName(originBody);
            string targetLabel = InterplanetaryMath.GetBodyDisplayName(targetBody);
            Debug.Log($"[SFSFlightProgram][Interplanetary] TransferStart: {originName} -> {targetLabel} | route={route.Kind} | targetAlt={targetOrbitAltMeters:0}m | pe={pe:0}m");

            if (route.Kind == TransferRouteKind.SameBody)
            {
                if (pe > (hasAtmo ? atmoH : 500.0))
                    yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters, targetBody));
                else
                    yield return StartCoroutine(ExecuteMakeOrbit(0f, 0f));
                yield break;
            }

            if (route.Kind == TransferRouteKind.SiblingBodies)
            {
                yield return StartCoroutine(ExecuteSiblingInterplanetaryTransfer(route, targetOrbitAltMeters));
                yield break;
            }

            if (route.Kind != TransferRouteKind.ParentToMoon && route.Kind != TransferRouteKind.MoonToParent)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Transfer Unsupported: {originName} -> {targetLabel}");
                SafeMsgLog(Localization.T(
                    $"Rute transfer {originName} -> {targetLabel} tidak didukung!",
                    $"Transfer route {originName} -> {targetLabel} unsupported!"));
                yield break;
            }

            if (pe < (hasAtmo ? atmoH + 500.0 : 500.0) || IsRocketOnSurface(rocket))
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Transfer Aborted (suborbital at {originName}, Pe={pe:0}m)");
                SafeMsgLog(Localization.T(
                    $"Transfer dibatalkan: roket belum berada di orbit stabil {originName}!",
                    $"Transfer aborted: rocket is not yet in a stable orbit around {originName}!"));
                yield break;
            }

            isExecutingInterplanetary = true;
            SetRocketThrottle(rocket, 0f);

            double idealTargetAlt = InterplanetaryMath.GetIdealLowCaptureAlt(targetBody);
            double peFloorAlt = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(targetBody);
            double desiredTargetAlt = targetOrbitAltMeters > 100f
                ? Math.Max((double)targetOrbitAltMeters, peFloorAlt + 1000.0)
                : idealTargetAlt;

            TransferWindowInfo initWin = InterplanetaryMath.ComputeTransferWindow(
                originBody, targetBody, pos, vel, onSurface: false, GetCurrentWorldTime(), desiredTargetAlt);
            EstimateBurnDurationForDv(rocket, initWin.EstEjectionDvMs + initWin.EstCaptureDvMs, out _, out double initAvailDv, out _);
            if (!double.IsInfinity(initAvailDv) && initAvailDv < initWin.EstEjectionDvMs + initWin.EstCaptureDvMs)
            {
                SafeMsgLog(Localization.T(
                    $"[WARN] dV tersedia ~{initAvailDv:0} m/s < estimasi transfer+capture ~{initWin.EstEjectionDvMs + initWin.EstCaptureDvMs:0} m/s!",
                    $"[WARN] Available dV ~{initAvailDv:0} m/s < est transfer+capture ~{initWin.EstEjectionDvMs + initWin.EstCaptureDvMs:0} m/s!"));
            }

            float nextSolveTime = -999f;
            double plannedBurnDv = initWin.EstEjectionDvMs;
            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                    out _, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP == targetBody)
                {
                    isPassiveOrbitWaiting = false;
                    yield return StartCoroutine(ExecuteSoiEdgePeTrim(targetBody, desiredTargetAlt));
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isExecutingInterplanetary = false;
                        yield break;
                    }
                    yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters, targetBody));
                    isExecutingInterplanetary = false;
                    yield break;
                }

                double nowWt = GetCurrentWorldTime();
                TransferWindowInfo win = InterplanetaryMath.ComputeTransferWindow(curP, targetBody, pos, vel, false, nowWt, desiredTargetAlt);
                if (Time.unscaledTime >= nextSolveTime)
                {
                    nextSolveTime = Time.unscaledTime + 1.0f;
                    if (route.Kind == TransferRouteKind.ParentToMoon && win.TimeToWindowSec <= 90.0)
                    {
                        EncounterSolution sol = InterplanetaryMath.SolveParentToMoonBurnDv(
                            curP, targetBody, pos, vel, nowWt, win.EstEjectionDvMs, desiredTargetAlt);
                        plannedBurnDv = sol.EntersTargetSoi ? sol.BestBurnDvMs : win.EstEjectionDvMs;
                    }
                    else
                    {
                        plannedBurnDv = win.EstEjectionDvMs;
                    }
                }

                EstimateBurnDurationForDv(rocket, plannedBurnDv, out double tBurn, out _, out _);
                double halfBurn = tBurn * 0.5;
                double igniteLead = halfBurn + 1.5;
                double alignLead = halfBurn + 14.0;

                if (win.TimeToWindowSec <= igniteLead)
                {
                    isPassiveOrbitWaiting = false;
                    break;
                }

                if (win.TimeToWindowSec <= alignLead)
                {
                    isPassiveOrbitWaiting = false;
                    currentSteering = SteeringMode.Prograde;
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    float proErr = vel.sqrMagnitude > 1.0 ? Vector2.Angle(axis, vel.ToVector2.normalized) : 0f;
                    ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 6f);
                    ApplyTransferPhysicsWarp(rocket, allow3x: proErr > 12f && win.TimeToWindowSec > igniteLead + 4.0, needPrecision1x: proErr <= 12f || win.TimeToWindowSec <= igniteLead + 4.0);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Transfer Align [{targetLabel}] | T-{win.TimeToWindowSec:0.#}s | dV:{plannedBurnDv:0}m/s";
                }
                else
                {
                    isPassiveOrbitWaiting = true;
                    currentSteering = SteeringMode.Manual;
                    StepInterplanetaryAutoWarp(rocket, curP, alt, Math.Max(0.0, win.TimeToWindowSec - alignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5, approachingSoiBoundary: false);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Transfer Window [{targetLabel}] | dV:{plannedBurnDv:0}m/s | T-{InterplanetaryMath.FormatDuration(win.TimeToWindowSec)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            rocket = GetControlledRocket();
            if (rocket == null) { isExecutingInterplanetary = false; yield break; }

            double startSpeed = vel.magnitude;
            double goalSpeedEst = startSpeed + plannedBurnDv;
            double prevDistToSoi = double.MaxValue;
            bool hadSafeEncounter = false;
            double lastValidTimeToSoi = initWin.TransferTimeSec;
            float nextSimCheckTime = -999f;
            EncounterSolution liveEnc = default(EncounterSolution);
            bool hasLiveSim = false;
            bool simParentExit = false;
            double simParentPe = double.MaxValue;
            double simParentExitTime = 1200.0;

            Debug.Log($"[SFSFlightProgram][Interplanetary] {route.Kind} BurnStart -> {targetLabel} | plannedDv={plannedBurnDv:0.#}m/s");
            SafeMsgLog(Localization.T(
                $"Memulai Transfer Burn -> {targetLabel} (Est dV: {plannedBurnDv:0} m/s)",
                $"Starting Transfer Burn -> {targetLabel} (Est dV: {plannedBurnDv:0} m/s)"));

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out _, out double ap, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP == targetBody)
                    break;

                double nowWt = GetCurrentWorldTime();
                double dvRemEst = Math.Max(0.0, goalSpeedEst - vel.magnitude);
                if (Time.unscaledTime >= nextSimCheckTime)
                {
                    bool fineMoonSim = dvRemEst <= 30.0 || (hasLiveSim && liveEnc.EntersTargetSoi);
                    nextSimCheckTime = Time.unscaledTime + (fineMoonSim ? 0.05f : 0.12f);
                    if (route.Kind == TransferRouteKind.ParentToMoon)
                    {
                        hasLiveSim = InterplanetaryMath.SimulateParentToMoonEncounter(
                            curP, targetBody, pos, vel, nowWt, 0.0, out liveEnc);
                        if (hasLiveSim)
                            lastValidTimeToSoi = liveEnc.TimeToSoiOrClosestSec;
                    }
                    else
                    {
                        InterplanetaryMath.SimulateMoonToParentEscape(
                            curP, targetBody, pos, vel, nowWt, 0.0,
                            out simParentExit, out simParentPe, out simParentExitTime);
                        if (simParentExit)
                            lastValidTimeToSoi = simParentExitTime;
                    }
                }

                bool stopBurn = false;

                if (route.Kind == TransferRouteKind.ParentToMoon && hasLiveSim)
                {
                    double moonBurnMaxPe = Math.Max(desiredTargetAlt * 1.25, desiredTargetAlt + 3000.0);
                    if (liveEnc.EntersTargetSoi && liveEnc.PredictedTargetPeAlt >= peFloorAlt)
                    {
                        hadSafeEncounter = true;
                        if (liveEnc.PredictedTargetPeAlt <= moonBurnMaxPe)
                        {
                            stopBurn = true;
                        }
                    }
                    else if (hadSafeEncounter && (!liveEnc.EntersTargetSoi || liveEnc.PredictedTargetPeAlt < peFloorAlt))
                    {
                        stopBurn = true;
                    }
                    else if (InterplanetaryMath.TryGetBodyStateAtTime(targetBody, nowWt, out Double2 mP, out _))
                    {
                        double rMoon = mP.magnitude;
                        if (!double.IsInfinity(ap) && ap > rMoon * 1.15 && liveEnc.ClosestApproachDist > prevDistToSoi + 25000.0)
                            stopBurn = true;
                        if (liveEnc.ClosestApproachDist < prevDistToSoi)
                            prevDistToSoi = liveEnc.ClosestApproachDist;
                    }
                }
                else if (route.Kind == TransferRouteKind.MoonToParent)
                {
                    if (simParentExit && simParentPe <= desiredTargetAlt + 2000.0)
                        stopBurn = true;
                }

                EstimateBurnDurationForDv(rocket, 10.0, out _, out _, out int activeEng);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                if (stopBurn || activeEng == 0 || totalFuel <= 0.05f)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {route.Kind} BurnEnd -> {targetLabel} | entersSoi={liveEnc.EntersTargetSoi} | predPe={InterplanetaryMath.FormatDistanceMeters(liveEnc.PredictedTargetPeAlt)} | fuel={totalFuel:0.#}%");
                    break;
                }

                bool needMoonPrecision = dvRemEst <= 30.0 || (route.Kind == TransferRouteKind.ParentToMoon && hasLiveSim && liveEnc.EntersTargetSoi);
                ApplyTransferPhysicsWarp(rocket, allow3x: !needMoonPrecision, needPrecision1x: needMoonPrecision);
                currentSteering = SteeringMode.Prograde;
                Vector2 axis = GetRocketThrustAxis(rocket);
                Vector2 proDir = vel.sqrMagnitude > 1.0 ? vel.ToVector2.normalized : axis;
                float proErr = Vector2.Angle(axis, proDir);
                ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 5f);

                float thr = 0f;
                if (proErr <= 22f)
                {
                    if (route.Kind == TransferRouteKind.ParentToMoon && hasLiveSim && liveEnc.EntersTargetSoi)
                        thr = 0.20f;
                    else if (route.Kind == TransferRouteKind.MoonToParent && simParentExit && simParentPe < desiredTargetAlt + 50000.0)
                        thr = Mathf.Clamp((float)(Math.Max(1.0, simParentPe - desiredTargetAlt) / 50000.0), 0.12f, 0.85f);
                    else if (dvRemEst < 30.0)
                        thr = Mathf.Clamp((float)(dvRemEst / 30.0), 0.12f, 1.0f);
                    else
                        thr = 1.0f;
                }
                SetRocketThrottle(rocket, thr);

                if (CanUpdateDetailText())
                {
                    if (route.Kind == TransferRouteKind.ParentToMoon)
                    {
                        string simTxt = (hasLiveSim && liveEnc.EntersTargetSoi)
                            ? $"SOI Pe:{SfsReflectionHelper.FormatMeters(liveEnc.PredictedTargetPeAlt)}"
                            : $"dV:{dvRemEst:0}m/s";
                        CurrentDetailText = $"TLI Burn -> {targetLabel} | {simTxt} | Thr:{thr * 100f:0}%";
                    }
                    else
                    {
                        string retTxt = simParentExit
                            ? $"{targetLabel} Pe:{SfsReflectionHelper.FormatMeters(simParentPe)}"
                            : $"dV:{dvRemEst:0}m/s";
                        CurrentDetailText = $"Escape Burn [{originName}] | {retTxt} | Thr:{thr * 100f:0}%";
                    }
                }

                yield return null;
            }

            SetRocketThrottle(rocket, 0f);
            currentSteering = SteeringMode.Manual;
            isPassiveOrbitWaiting = true;
            double coastStartWt = GetCurrentWorldTime();
            double initTransferDur = Math.Max(600.0, lastValidTimeToSoi);
            bool lunarMccExecuted = false;
            double lunarMinSafePe = Math.Max(peFloorAlt, desiredTargetAlt * 0.80);
            double lunarMaxOkPe = InterplanetaryMath.GetMaxAcceptableTargetPeAlt(targetBody, desiredTargetAlt);
            double maxCoastWt = coastStartWt + Math.Max(3600.0, initWin.TransferTimeSec * 2.2);
            float nextCoastCheck = -999f;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                    isPassiveOrbitWaiting = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                    out _, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP == targetBody)
                    break;

                double nowWt = GetCurrentWorldTime();
                if (nowWt > maxCoastWt)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    if (IsOnRailsTimewarp())
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] CoastTimeout: -> {targetLabel}");
                    SafeMsgLog(Localization.T(
                        $"Coast menuju {targetLabel} melewati batas waktu tanpa SOI!",
                        $"Coast to {targetLabel} timed out before SOI transition!"));
                    yield break;
                }

                if (Time.unscaledTime >= nextCoastCheck)
                {
                    nextCoastCheck = Time.unscaledTime + 0.5f;
                    if (route.Kind == TransferRouteKind.ParentToMoon &&
                        InterplanetaryMath.SimulateParentToMoonEncounter(curP, targetBody, pos, vel, nowWt, 0.0, out EncounterSolution coastEnc))
                    {
                        lastValidTimeToSoi = coastEnc.TimeToSoiOrClosestSec;
                        if (!lunarMccExecuted &&
                            (nowWt - coastStartWt) >= initTransferDur * 0.20 &&
                            coastEnc.TimeToSoiOrClosestSec > 180.0 &&
                            (!coastEnc.EntersTargetSoi || coastEnc.PredictedTargetPeAlt < lunarMinSafePe || coastEnc.PredictedTargetPeAlt > lunarMaxOkPe))
                        {
                            lunarMccExecuted = true;
                            isPassiveOrbitWaiting = false;
                            yield return StartCoroutine(ExecuteMidCourseCorrectionBurn(
                                curP, targetBody, desiredTargetAlt,
                                Math.Max(3600.0, coastEnc.TimeToSoiOrClosestSec * 2.0 + 1800.0), "LunarMCC"));
                            if (HasRunBeenInvalidated(runGen, ref lastWt))
                            {
                                isExecutingInterplanetary = false;
                                ResetTransferTimewarpTo1x();
                                yield break;
                            }
                            isPassiveOrbitWaiting = true;
                            nextCoastCheck = -999f;
                            continue;
                        }
                    }
                    else if (route.Kind == TransferRouteKind.MoonToParent &&
                             InterplanetaryMath.SimulateMoonToParentEscape(curP, targetBody, pos, vel, nowWt, 0.0, out bool ex, out _, out double tEx) && ex)
                    {
                        lastValidTimeToSoi = tEx;
                    }
                }

                StepInterplanetaryAutoWarp(rocket, curP, alt, lastValidTimeToSoi, allowSurfaceWarp: false, dropToRealtimeSec: 20.0, approachingSoiBoundary: true);

                if (CanUpdateDetailText())
                    CurrentDetailText = $"Coast -> {targetLabel} SOI | ETA:{InterplanetaryMath.FormatDuration(lastValidTimeToSoi)}";

                yield return null;
            }

            isPassiveOrbitWaiting = false;
            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] EnteredSOI: body={targetLabel} -> SOI-Edge Pe Trim & CaptureOrbit");
            SafeMsgLog(Localization.T(
                $"Memasuki SOI {targetLabel}! Trim Pe & Orbit Capture...",
                $"Entered {targetLabel} SOI! Starting Pe Trim & Capture..."));
            yield return StartCoroutine(ExecuteSoiEdgePeTrim(targetBody, desiredTargetAlt));
            if (HasRunBeenInvalidated(runGen, ref lastWt))
            {
                isExecutingInterplanetary = false;
                yield break;
            }
            yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters, targetBody));
            isExecutingInterplanetary = false;
            isPassiveOrbitWaiting = false;
        }

        IEnumerator ExecuteSiblingInterplanetaryTransfer(BodyTransferRoute route, float targetOrbitAltMeters)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            Planet originBody = route.OriginBody;
            Planet finalTargetBody = route.TargetBody;
            Planet commonParent = route.CommonParent;
            Planet targetPlanet = route.TargetAncestor;

            if (originBody == null || finalTargetBody == null || commonParent == null || targetPlanet == null)
                yield break;

            if (originBody != route.OriginAncestor && route.OriginAncestor != null)
            {
                string ancName = InterplanetaryMath.GetBodyDisplayName(route.OriginAncestor);
                Debug.Log($"[SFSFlightProgram][Interplanetary] Departing moon {InterplanetaryMath.GetBodyDisplayName(originBody)} -> parent {ancName} before interplanetary transfer.");
                yield return StartCoroutine(ExecuteTransferToOrbit(ancName, 0f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                Rocket postMoonRocket = GetControlledRocket();
                if (postMoonRocket == null ||
                    !GetInterplanetaryState(postMoonRocket, out originBody, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield break;
                }
                route = InterplanetaryMath.ClassifyRoute(originBody, finalTargetBody);
                if (route.Kind != TransferRouteKind.SiblingBodies)
                {
                    yield return StartCoroutine(ExecuteTransferToOrbit(InterplanetaryMath.GetBodyDisplayName(finalTargetBody), targetOrbitAltMeters));
                    yield break;
                }
                commonParent = route.CommonParent;
                targetPlanet = route.TargetAncestor;
            }

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            if (!GetInterplanetaryState(rocket, out Planet startP, out Double2 pos, out Double2 vel,
                out double rStart, out _, out double alt, out _, out _, out double muStart, out _, out double pe, out bool hasAtmo, out double atmoH))
            {
                yield break;
            }

            string originName = InterplanetaryMath.GetBodyDisplayName(startP);
            string planetTargetName = InterplanetaryMath.GetBodyDisplayName(targetPlanet);
            string finalTargetName = InterplanetaryMath.GetBodyDisplayName(finalTargetBody);

            if (IsRocketOnSurface(rocket) || pe <= (hasAtmo ? atmoH + 500.0 : 500.0))
            {
                string subMsg = Localization.T(
                    $"Harus di orbit parkir dulu sebelum Transfer ke {finalTargetName}!",
                    $"Must be in parking orbit before Transfer to {finalTargetName}!");
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] SiblingAbort: {subMsg} (Pe={pe:0}m)");
                SafeMsgLog(subMsg);
                yield break;
            }

            double idealTargetAlt = InterplanetaryMath.GetIdealLowCaptureAlt(targetPlanet);
            double floorTargetAlt = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(targetPlanet);
            double desiredTargetAlt = (finalTargetBody == targetPlanet && targetOrbitAltMeters > 100f)
                ? Math.Max((double)targetOrbitAltMeters, floorTargetAlt + 1000.0)
                : (finalTargetBody == targetPlanet ? idealTargetAlt : Math.Max(idealTargetAlt, InterplanetaryMath.GetSafeParkingOrbitAlt(targetPlanet)));
            double maxAcceptablePe = InterplanetaryMath.GetMaxAcceptableTargetPeAlt(targetPlanet, desiredTargetAlt);
            double minBurnPeBand = Math.Max(floorTargetAlt, idealTargetAlt * 0.85);
            double rCapTarg = targetPlanet.Radius + desiredTargetAlt;

            InterplanetaryMath.InvalidatePorkchopCache();
            isExecutingInterplanetary = true;
            SetRocketThrottle(rocket, 0f);

            double initWt = GetCurrentWorldTime();
            PorkchopWindowSolution porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                startP, targetPlanet, commonParent, rStart, rCapTarg, initWt);
            TransferWindowInfo phaseWin = InterplanetaryMath.ComputeTransferWindow(
                startP, targetPlanet, pos, vel, false, initWt, desiredTargetAlt);

            double estTotalDv = porkchopSol.Valid ? porkchopSol.TotalDvMs : (phaseWin.EstEjectionDvMs + phaseWin.EstCaptureDvMs);
            EstimateBurnDurationForDv(rocket, estTotalDv, out _, out double initAvailDv, out _);
            if (!double.IsInfinity(initAvailDv) && initAvailDv < estTotalDv)
            {
                SafeMsgLog(Localization.T(
                    $"[WARN] dV tersedia ~{initAvailDv:0} m/s < estimasi transfer+capture ~{estTotalDv:0} m/s!",
                    $"[WARN] Available dV ~{initAvailDv:0} m/s < est transfer+capture ~{estTotalDv:0} m/s!"));
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] SiblingStart (Porkchop): {originName} -> {planetTargetName} (final={finalTargetName}) | valid={porkchopSol.Valid} | tWin={porkchopSol.TimeToWindowSec:0.#}s | tof={porkchopSol.OptimalTimeOfFlightSec:0.#}s | estEjDv={porkchopSol.EstEjectionDvMs:0.#}m/s | estCapDv={porkchopSol.EstCaptureDvMs:0.#}m/s | totalDv={porkchopSol.TotalDvMs:0.#}m/s | synodic={porkchopSol.SynodicPeriodSec:0.#}s");

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                    out double rCur, out _, out alt, out _, out _, out double curMu, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP == targetPlanet || curP == commonParent || curP == finalTargetBody)
                    break;

                double nowWt = GetCurrentWorldTime();
                double originParkPeriodSec = 2.0 * Math.PI * Math.Sqrt((rCur * rCur * rCur) / Math.Max(1.0, curMu));
                double stage1Lead = Math.Max(300.0, 1.5 * originParkPeriodSec);

                porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                    curP, targetPlanet, commonParent, rCur, rCapTarg, nowWt);
                if (!porkchopSol.Valid)
                {
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Porkchop window invalid for {originName} -> {planetTargetName}");
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                if (porkchopSol.TimeToWindowSec <= stage1Lead)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] PorkchopWindowReached: tWin={porkchopSol.TimeToWindowSec:0.#}s <= lead={stage1Lead:0.#}s | tof={porkchopSol.OptimalTimeOfFlightSec:0.#}s");
                    break;
                }

                isPassiveOrbitWaiting = true;
                currentSteering = SteeringMode.Manual;
                double waitRem = Math.Max(0.0, porkchopSol.TimeToWindowSec - stage1Lead);
                StepInterplanetaryAutoWarp(rocket, curP, alt, waitRem, allowSurfaceWarp: false, dropToRealtimeSec: 1.5, approachingSoiBoundary: false);

                if (CanUpdateDetailText())
                {
                    CurrentDetailText = $"Porkchop Wait [{planetTargetName}] | dV:{porkchopSol.EstEjectionDvMs:0}m/s | T-{InterplanetaryMath.FormatDuration(waitRem)}";
                }

                yield return null;
            }

            InterplanetaryMath.InvalidatePorkchopCache();
            DirectToSoiPlan ejPlan = default(DirectToSoiPlan);
            bool hasEjPlan = false;
            bool refreshedNearEj = false;
            float nextFallbackRefresh = -999f;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                    isExecutingInterplanetary = true;
                }

                if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                    out double rCur, out _, out alt, out _, out _, out double curMu, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP == targetPlanet || curP == commonParent || curP == finalTargetBody)
                    break;

                double nowWt = GetCurrentWorldTime();

                if (!hasEjPlan)
                {
                    ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double ejAccel0, out _, out double ejVe0, out _, out _, out _, out _);
                    porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                        curP, targetPlanet, commonParent, rCur, rCapTarg, nowWt);
                    if (!InterplanetaryMath.SolveDirectToSoiEjection(
                        route, pos, vel, nowWt, porkchopSol, desiredTargetAlt, out ejPlan, ejAccel0, ejVe0) || !ejPlan.Valid)
                    {
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] DirectToSoiPlan failed for {originName} -> {planetTargetName}");
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }
                    hasEjPlan = true;
                    nextFallbackRefresh = Time.unscaledTime + 15.0f;
                    double initIgniteWait = Math.Max(0.0, ejPlan.BurnStartWorldTime - nowWt);
                    Debug.Log($"[SFSFlightProgram][Interplanetary] DirectToSoiPlan: ejAng={ejPlan.EjectionPosAngleRad * 180.0 / Math.PI:0.#}° | asymp={ejPlan.AsymptoteAngleRad * 180.0 / Math.PI:0.#}° | dv={ejPlan.BurnDvMs:0.#}m/s | vInf={ejPlan.TargetVInfMs:0.#}m/s | a0={ejAccel0:0.#} | tToIgnite={initIgniteWait:0.#}s | entersSoi={ejPlan.PredictedEncounter.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.PredictedTargetPeAlt)}");
                }

                double tToBurnStart = ejPlan.BurnStartWorldTime - nowWt;

                if ((!refreshedNearEj && tToBurnStart <= 120.0 && tToBurnStart > 20.0) ||
                    (!ejPlan.PredictedEncounter.EntersTargetSoi && tToBurnStart > 45.0 && Time.unscaledTime >= nextFallbackRefresh))
                {
                    if (tToBurnStart <= 120.0) refreshedNearEj = true;
                    nextFallbackRefresh = Time.unscaledTime + 15.0f;
                    ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double ejAccelRef, out _, out double ejVeRef, out _, out _, out _, out _);
                    if (!porkchopSol.Valid)
                    {
                        porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                            curP, targetPlanet, commonParent, rCur, rCapTarg, nowWt);
                    }
                    bool useLocalRef = ejPlan.PredictedEncounter.EntersTargetSoi;
                    if (InterplanetaryMath.SolveDirectToSoiEjection(
                        route, pos, vel, nowWt, porkchopSol, desiredTargetAlt, out DirectToSoiPlan refinedPlan, ejAccelRef, ejVeRef,
                        localRefineOnly: useLocalRef, hintBurnStartWorldTime: ejPlan.BurnStartWorldTime, hintBurnDvMs: ejPlan.BurnDvMs) && refinedPlan.Valid)
                    {
                        double refinedWait = refinedPlan.BurnStartWorldTime - nowWt;
                        if (!ejPlan.PredictedEncounter.EntersTargetSoi || refinedWait <= Math.Max(150.0, tToBurnStart + 45.0))
                        {
                            ejPlan = refinedPlan;
                            tToBurnStart = refinedWait;
                            Debug.Log($"[SFSFlightProgram][Interplanetary] DirectToSoiPlanRefined: ejAng={ejPlan.EjectionPosAngleRad * 180.0 / Math.PI:0.#}° | dv={ejPlan.BurnDvMs:0.#}m/s | vInf={ejPlan.TargetVInfMs:0.#}m/s | a0={ejAccelRef:0.#} | tToIgnite={tToBurnStart:0.#}s | entersSoi={ejPlan.PredictedEncounter.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.PredictedTargetPeAlt)}");
                        }
                    }
                }

                const double AlignLead = 18.0;

                if (tToBurnStart <= 0.5)
                {
                    isPassiveOrbitWaiting = false;
                    break;
                }

                if (tToBurnStart <= AlignLead)
                {
                    isPassiveOrbitWaiting = false;
                    currentSteering = SteeringMode.Prograde;
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    float proErr = vel.sqrMagnitude > 1.0 ? Vector2.Angle(axis, vel.ToVector2.normalized) : 0f;
                    ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 6f);
                    ApplyTransferPhysicsWarp(rocket, allow3x: proErr > 12f && tToBurnStart > 6.0, needPrecision1x: proErr <= 12f || tToBurnStart <= 6.0);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Ejection Align [{planetTargetName}] | T-{tToBurnStart:0.#}s | dV:{ejPlan.BurnDvMs:0}m/s";
                }
                else
                {
                    isPassiveOrbitWaiting = true;
                    currentSteering = SteeringMode.Manual;
                    StepInterplanetaryAutoWarp(rocket, curP, alt, Math.Max(0.0, tToBurnStart - AlignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5, approachingSoiBoundary: false);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Wait Ejection Angle | dV:{ejPlan.BurnDvMs:0}m/s | T-{InterplanetaryMath.FormatDuration(tToBurnStart)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            rocket = GetControlledRocket();
            if (rocket == null) { isExecutingInterplanetary = false; yield break; }

            double tofHint = porkchopSol.Valid && porkchopSol.OptimalTimeOfFlightSec > 100.0
                ? porkchopSol.OptimalTimeOfFlightSec
                : 0.0;
            double solvedDv = hasEjPlan ? ejPlan.BurnDvMs : (porkchopSol.Valid ? porkchopSol.EstEjectionDvMs : phaseWin.EstEjectionDvMs);
            if (GetInterplanetaryState(rocket, out Planet preBurnP, out pos, out vel,
                out double rPreBurn, out _, out _, out _, out _, out double preBurnMu, out _, out _, out _, out _) &&
                preBurnP == originBody)
            {
                double startSpeed = vel.magnitude;
                double targetEjSpeed = startSpeed + solvedDv;
                double plannedVInf = (hasEjPlan && ejPlan.TargetVInfMs > 1.0)
                    ? ejPlan.TargetVInfMs
                    : (porkchopSol.Valid && porkchopSol.DepartureVInfVec.magnitude > 1.0
                        ? porkchopSol.DepartureVInfVec.magnitude
                        : Math.Sqrt(Math.Max(0.0, targetEjSpeed * targetEjSpeed - (2.0 * preBurnMu) / Math.Max(1.0, rPreBurn))));
                float nextEncSimTime = -999f;
                EncounterSolution liveEnc = default(EncounterSolution);
                bool hasLiveEnc = false;
                bool sawEntersSoi = false;
                double bestClosestSeen = double.MaxValue;
                bool hadClosestSample = false;
                bool hasPrevPredPe = false;
                double prevPredPe = double.MaxValue;
                double targetSoiR = (IsFinite(targetPlanet.SOI) && targetPlanet.SOI > targetPlanet.Radius) ? targetPlanet.SOI : targetPlanet.Radius * 12.0;

                Debug.Log($"[SFSFlightProgram][Interplanetary] EjectionBurnStart: target={planetTargetName} | dv={solvedDv:0.#}m/s | vInf={plannedVInf:0.#}m/s");
                SafeMsgLog(Localization.T(
                    $"Memulai Hyperbolic Ejection -> {planetTargetName} (dV: {solvedDv:0} m/s)",
                    $"Starting Hyperbolic Ejection -> {planetTargetName} (dV: {solvedDv:0} m/s)"));

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isExecutingInterplanetary = false;
                        yield break;
                    }

                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        isExecutingInterplanetary = false;
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null) yield break;
                        isExecutingInterplanetary = true;
                    }

                    if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                        out double rNow, out _, out _, out _, out _, out double curMu, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }

                    if (curP == commonParent || curP == targetPlanet || curP == finalTargetBody)
                        break;

                    double curSpd = vel.magnitude;
                    double vReqAtR = Math.Sqrt(Math.Max(0.0, plannedVInf * plannedVInf + (2.0 * curMu) / Math.Max(1.0, rNow)));
                    double dvRem = Math.Max(0.0, vReqAtR - curSpd);
                    double extraDv = curSpd - vReqAtR;
                    double nowWt = GetCurrentWorldTime();
                    double curEnergy = 0.5 * vel.sqrMagnitude - curMu / Math.Max(1.0, rNow);
                    double soiOrigin = IsFinite(curP.SOI) && curP.SOI > curP.Radius ? curP.SOI : curP.Radius * 12.0;
                    double estExitCheck = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin);
                    bool escapedOrigin = curEnergy > 0.0 && IsFinite(estExitCheck);
                    bool nearTargetEnergy = dvRem <= Math.Max(60.0, solvedDv * 0.10) || (hasLiveEnc && liveEnc.EntersTargetSoi);
                    bool nearBullseye = dvRem <= 35.0 ||
                                        (escapedOrigin && hasLiveEnc && (liveEnc.EntersTargetSoi || (IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 6.0)));

                    if ((escapedOrigin || curSpd >= startSpeed + solvedDv * 0.55) && Time.unscaledTime >= nextEncSimTime)
                    {
                        if (hasLiveEnc && liveEnc.EntersTargetSoi && IsFinite(liveEnc.PredictedTargetPeAlt))
                        {
                            prevPredPe = liveEnc.PredictedTargetPeAlt;
                            hasPrevPredPe = true;
                        }

                        hasLiveEnc = InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                            route, pos, vel, nowWt, 0.0, out liveEnc, tofHint);
                        if (hasLiveEnc)
                        {
                            nearTargetEnergy = dvRem <= Math.Max(60.0, solvedDv * 0.10) || liveEnc.EntersTargetSoi;
                            if (liveEnc.EntersTargetSoi)
                                sawEntersSoi = true;
                            if (nearTargetEnergy && IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist < double.MaxValue * 0.5)
                            {
                                if (!hadClosestSample || liveEnc.ClosestApproachDist < bestClosestSeen)
                                    bestClosestSeen = liveEnc.ClosestApproachDist;
                                hadClosestSample = true;
                            }
                        }
                        nearBullseye = dvRem <= 35.0 ||
                                       (escapedOrigin && hasLiveEnc && (liveEnc.EntersTargetSoi || (IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 6.0)));
                        float simInterval = (escapedOrigin && hasLiveEnc && liveEnc.EntersTargetSoi && liveEnc.PredictedTargetPeAlt <= desiredTargetAlt * 8.0)
                            ? 0.0f
                            : ((escapedOrigin && hasLiveEnc && liveEnc.EntersTargetSoi) ? 0.03f : (nearBullseye ? 0.04f : 0.10f));
                        nextEncSimTime = Time.unscaledTime + simInterval;
                    }

                    bool stopBurn = false;
                    double minSafePe = Math.Max(floorTargetAlt + 3000.0, desiredTargetAlt * 0.85);
                    double maxSafePe = Math.Max(desiredTargetAlt * 1.40, desiredTargetAlt + 12000.0);
                    bool enteringSoiFinite = escapedOrigin && hasLiveEnc && liveEnc.EntersTargetSoi && IsFinite(liveEnc.PredictedTargetPeAlt);
                    bool inSafePeBand = enteringSoiFinite &&
                        liveEnc.PredictedTargetPeAlt >= minSafePe &&
                        liveEnc.PredictedTargetPeAlt <= maxSafePe;
                    bool crossedDownBelowMinSafe = enteringSoiFinite &&
                        hasPrevPredPe && prevPredPe > minSafePe && liveEnc.PredictedTargetPeAlt <= minSafePe;
                    bool divingBelowMinSafe = enteringSoiFinite &&
                        liveEnc.PredictedTargetPeAlt < minSafePe &&
                        hasPrevPredPe && liveEnc.PredictedTargetPeAlt < prevPredPe;
                    bool belowMinSafeNearEnergy = enteringSoiFinite &&
                        liveEnc.PredictedTargetPeAlt < minSafePe && nearTargetEnergy;
                    double divergeTol = bestClosestSeen <= targetSoiR * 2.0
                        ? (bestClosestSeen * 1.015 + 100000.0)
                        : (bestClosestSeen * 1.04 + 250000.0);
                    bool allowDiverge = dvRem <= Math.Max(45.0, solvedDv * 0.08) &&
                                        hadClosestSample && bestClosestSeen <= targetSoiR * 12.0;

                    if (escapedOrigin)
                    {
                        if (inSafePeBand || crossedDownBelowMinSafe || divingBelowMinSafe || belowMinSafeNearEnergy)
                        {
                            stopBurn = true;
                        }
                        else if (sawEntersSoi && nearTargetEnergy && (!hasLiveEnc || !liveEnc.EntersTargetSoi))
                        {
                            stopBurn = true;
                        }
                        else if (allowDiverge && hasLiveEnc && liveEnc.ClosestApproachDist > divergeTol)
                        {
                            stopBurn = true;
                        }
                        else if (extraDv >= 35.0)
                        {
                            stopBurn = true;
                        }
                        else if (dvRem <= 0.25 && !hasLiveEnc)
                        {
                            stopBurn = true;
                        }
                    }

                    ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxEjAccel, out _, out _, out _, out _, out int activeEng, out _);
                    float totalFuel = GetRocketFuelPercent(rocket, false);
                    if (stopBurn || activeEng == 0 || totalFuel <= 0.05f)
                    {
                        SetRocketThrottle(rocket, 0f);
                        currentSteering = SteeringMode.Manual;
                        ManageAutoLandEntryRcs(rocket, 0f, false, false);
                        ResetTransferTimewarpTo1x();
                        if (escapedOrigin && (!hasLiveEnc || liveEnc.ClosestApproachDist > 1e30))
                        {
                            hasLiveEnc = InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                                route, pos, vel, nowWt, 0.0, out liveEnc, tofHint);
                        }
                        Debug.Log($"[SFSFlightProgram][Interplanetary] EjectionBurnEnd: escaped={escapedOrigin} | entersSoi={liveEnc.EntersTargetSoi} | closest={InterplanetaryMath.FormatDistanceMeters(liveEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestClosestSeen)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveEnc.PredictedTargetPeAlt)} | dvRem={dvRem:0.#}m/s | fuel={totalFuel:0.#}%");
                        break;
                    }

                    ApplyTransferPhysicsWarp(rocket, allow3x: !nearBullseye, needPrecision1x: nearBullseye);
                    currentSteering = SteeringMode.Prograde;
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    Vector2 proDir = vel.sqrMagnitude > 1.0 ? vel.ToVector2.normalized : axis;
                    float proErr = Vector2.Angle(axis, proDir);
                    ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 5f);

                    float thr = 0f;
                    if (proErr <= 22f)
                    {
                        if (nearBullseye || dvRem < 60.0)
                        {
                            if (curSpd < vReqAtR)
                                thr = Mathf.Clamp((float)(dvRem / Math.Max(12.0, maxEjAccel * 1.6)), 0.03f, 1.0f);
                            else
                                thr = 0.06f;

                            if (hasLiveEnc && IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 1.4)
                                thr = Math.Min(thr, 0.18f);
                            if (hasLiveEnc && liveEnc.EntersTargetSoi && liveEnc.PredictedTargetPeAlt > maxSafePe)
                            {
                                float peFrac = Mathf.Clamp01((float)((liveEnc.PredictedTargetPeAlt - maxSafePe) / Math.Max(80000.0, desiredTargetAlt * 6.0)));
                                float peCap = Mathf.Lerp(0.015f, 0.08f, peFrac);
                                thr = Mathf.Clamp(Math.Min(thr, peCap), 0.015f, 0.08f);
                            }
                        }
                        else
                        {
                            thr = 1.0f;
                        }
                    }
                    SetRocketThrottle(rocket, thr);

                    if (CanUpdateDetailText())
                    {
                        string simInfo = (hasLiveEnc && liveEnc.EntersTargetSoi)
                            ? $"{planetTargetName} Pe:{SfsReflectionHelper.FormatMeters(liveEnc.PredictedTargetPeAlt)}"
                            : $"dV:{dvRem:0}m/s";
                        CurrentDetailText = $"Eject Burn -> {planetTargetName} | {simInfo} | Thr:{thr * 100f:0}%";
                    }

                    yield return null;
                }
            }

            SetRocketThrottle(rocket, 0f);
            currentSteering = SteeringMode.Manual;

            yield return StartCoroutine(ExecuteOriginSoiTrimBurn(route, desiredTargetAlt, tofHint, maxAcceptablePe, 90.0));
            if (HasRunBeenInvalidated(runGen, ref lastWt))
            {
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
                yield break;
            }

            rocket = GetControlledRocket();
            if (rocket == null) { isExecutingInterplanetary = false; yield break; }

            if (!GetInterplanetaryState(rocket, out Planet preExitP, out pos, out vel,
                out _, out _, out alt, out _, out _, out double preExitMu, out _, out _, out _, out _))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            if (preExitP != commonParent && preExitP != targetPlanet && preExitP != finalTargetBody)
            {
                double soiOriginInit = IsFinite(preExitP.SOI) && preExitP.SOI > preExitP.Radius ? preExitP.SOI : preExitP.Radius * 12.0;
                double initSoiSec = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, preExitMu, soiOriginInit);
                if (!IsFinite(initSoiSec))
                {
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] OriginSoiExit Aborted: not on escape trajectory from {originName}");
                    SafeMsgLog(Localization.T(
                        $"Ejection {originName} gagal mencapai kecepatan lepas SOI!",
                        $"{originName} ejection failed to reach SOI escape velocity!"));
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    yield break;
                }

                isPassiveOrbitWaiting = true;
                double maxSoiWorldDur = Math.Max(400000.0, initSoiSec * 2.5);
                double maxExitWt = GetCurrentWorldTime() + maxSoiWorldDur;
                double lastExitEst = initSoiSec;
                float stuckRealTimer = 0f;
                double lastProgAlt = alt;

                Debug.Log($"[SFSFlightProgram][Interplanetary] OriginSoiExit Start: body={originName} | estExit={initSoiSec:0.#}s | maxDur={maxSoiWorldDur:0.#}s");

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        yield break;
                    }

                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null) yield break;
                        isExecutingInterplanetary = true;
                        isPassiveOrbitWaiting = true;
                    }

                    if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                        out _, out _, out alt, out _, out _, out double curMu, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }

                    if (curP == commonParent || curP == targetPlanet || curP == finalTargetBody)
                        break;

                    double soiOrigin = IsFinite(curP.SOI) && curP.SOI > curP.Radius ? curP.SOI : curP.Radius * 12.0;
                    double remSoi = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin);

                    if (Time.timeScale <= 1.1f && alt <= lastProgAlt + 50.0)
                    {
                        stuckRealTimer += Time.unscaledDeltaTime;
                    }
                    else
                    {
                        stuckRealTimer = 0f;
                        if (alt > lastProgAlt) lastProgAlt = alt;
                    }

                    bool timedOut = GetCurrentWorldTime() > maxExitWt;
                    if (!IsFinite(remSoi) || timedOut || stuckRealTimer >= 180.0f)
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        if (IsOnRailsTimewarp())
                            yield return StartCoroutine(DropTimewarpOnceAndYield());

                        string failReason = !IsFinite(remSoi) ? "Not escaping SOI" : (stuckRealTimer >= 180.0f ? "Stuck in real-time" : "WorldTime limit exceeded");
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] OriginSoiExit Aborted at {curP?.codeName}: {failReason} | alt={alt:0}m");
                        SafeMsgLog(Localization.T(
                            $"Keluar SOI {originName} dibatalkan ({failReason})!",
                            $"{originName} SOI exit aborted ({failReason})!"));
                        yield break;
                    }

                    lastExitEst = remSoi;
                    if (lastExitEst <= 20.0)
                        ResetTransferTimewarpTo1x();
                    else
                        StepInterplanetaryAutoWarp(rocket, curP, alt, lastExitEst, allowSurfaceWarp: false, dropToRealtimeSec: 20.0, approachingSoiBoundary: true);
                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Exiting {originName} SOI | T-{InterplanetaryMath.FormatDuration(lastExitEst)}";

                    yield return null;
                }
            }

            isPassiveOrbitWaiting = false;
            DropRailsWarpOnly(WorldTime.main);
            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            float exitPhysWaitStart = Time.unscaledTime;
            while (Time.unscaledTime - exitPhysWaitStart < 1.5f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
                rocket = GetControlledRocket();
                if (rocket == null) { isExecutingInterplanetary = false; yield break; }
                DropRailsWarpOnly(WorldTime.main);
                if (rocket.physics == null || rocket.physics.PhysicsMode)
                    break;
                yield return null;
            }

            rocket = GetControlledRocket();
            if (rocket == null || !GetInterplanetaryState(rocket, out Planet postExitP, out pos, out vel,
                out double postR, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            if (postExitP != commonParent && postExitP != null && postExitP.parentBody == commonParent)
            {
                if (TryRecoverPrematureTargetSoi(rocket, commonParent, targetPlanet, "PostOriginExit"))
                {
                    yield return new WaitForFixedUpdate();
                    yield return new WaitForFixedUpdate();
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isExecutingInterplanetary = false;
                        yield break;
                    }
                    rocket = GetControlledRocket();
                    if (rocket == null || !GetInterplanetaryState(rocket, out postExitP, out pos, out vel,
                        out postR, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                    {
                        isExecutingInterplanetary = false;
                        yield break;
                    }
                }
            }

            if (postExitP == commonParent && originBody != null && originBody.parentBody == commonParent)
            {
                double originSoiClear = ((IsFinite(originBody.SOI) && originBody.SOI > originBody.Radius) ? originBody.SOI : originBody.Radius * 12.0) * 1.015 + 15000.0;
                float clearStart = Time.unscaledTime;
                while (Time.unscaledTime - clearStart < 15.0f)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        yield break;
                    }
                    rocket = GetControlledRocket();
                    if (rocket == null) { isPassiveOrbitWaiting = false; isExecutingInterplanetary = false; yield break; }

                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);

                    if (!GetInterplanetaryState(rocket, out Planet clrP, out Double2 clrPos, out Double2 clrVel,
                        out _, out _, out double clrAlt, out _, out _, out _, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }
                    if (clrP != commonParent)
                    {
                        if (TryRecoverPrematureTargetSoi(rocket, commonParent, targetPlanet, "OriginClearCoast"))
                        {
                            yield return new WaitForFixedUpdate();
                            continue;
                        }
                        break;
                    }

                    double nowClrWt = GetCurrentWorldTime();
                    if (!InterplanetaryMath.TryGetBodyStateAtTime(originBody, nowClrWt, out Double2 origHPos, out Double2 origHVel))
                        break;

                    Double2 relOrig = clrPos - origHPos;
                    double dFromOrig = relOrig.magnitude;
                    if (dFromOrig >= originSoiClear)
                        break;

                    double vOut = Math.Max(50.0, Double2.Dot(relOrig / Math.Max(1.0, dFromOrig), clrVel - origHVel));
                    double tClear = (originSoiClear - dFromOrig) / vOut;
                    isPassiveOrbitWaiting = true;
                    if (tClear > 40.0)
                        StepInterplanetaryAutoWarp(rocket, commonParent, clrAlt, tClear, allowSurfaceWarp: false, dropToRealtimeSec: 2.0, approachingSoiBoundary: false);
                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Clearing {originName} SOI | T-{InterplanetaryMath.FormatDuration(tClear)}";

                    yield return null;
                }

                isPassiveOrbitWaiting = false;
                DropRailsWarpOnly(WorldTime.main);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null || !GetInterplanetaryState(rocket, out postExitP, out pos, out vel,
                    out postR, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            double postExitSoiR = (postExitP != null && IsFinite(postExitP.SOI) && postExitP.SOI > postExitP.Radius)
                ? postExitP.SOI
                : (postExitP != null ? postExitP.Radius * 12.0 : 0.0);
            bool skipHelioStage = false;
            if ((postExitP == targetPlanet || postExitP == finalTargetBody) && postR <= postExitSoiR * 1.08)
            {
                skipHelioStage = true;
            }
            else if (postExitP != commonParent)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Expected {InterplanetaryMath.GetBodyDisplayName(commonParent)} SOI after OriginSoiExit, got {InterplanetaryMath.GetBodyDisplayName(postExitP)} (r={postR:0}m). Aborting!");
                AbortProgram();
                yield break;
            }
            else
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] EnteredCommonParentSoi: body={InterplanetaryMath.GetBodyDisplayName(postExitP)} | r={InterplanetaryMath.FormatDistanceMeters(pos.magnitude)} | spd={vel.magnitude:0.#}m/s");
            }

            if (!skipHelioStage)
            {
                double baseTof = porkchopSol.Valid && porkchopSol.OptimalTimeOfFlightSec > 100.0
                    ? porkchopSol.OptimalTimeOfFlightSec
                    : Math.Max(300000.0, phaseWin.TransferTimeSec);
                double helioMaxCoastSec = Math.Max(3000000.0, baseTof * 2.5);
                double maxHelioCoastWt = GetCurrentWorldTime() + helioMaxCoastSec;

                double mccMinSafePe = Math.Max(floorTargetAlt, desiredTargetAlt * 0.80);
                double mccMaxOkPe = maxAcceptablePe;
                int mccCount = 0;
                bool mcc2Executed = false;
                float lastMccEndUnscaledTime = -999f;

                rocket = GetControlledRocket();
                if (rocket != null && GetInterplanetaryState(rocket, out Planet chkP, out Double2 chkPos, out Double2 chkVel,
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _) && chkP == commonParent)
                {
                    if (InterplanetaryMath.SimulateHeliocentricEncounter(commonParent, targetPlanet, chkPos, chkVel, GetCurrentWorldTime(), Double2.zero, helioMaxCoastSec, out EncounterSolution helioCheck) &&
                        helioCheck.EntersTargetSoi &&
                        helioCheck.PredictedTargetPeAlt >= mccMinSafePe &&
                        helioCheck.PredictedTargetPeAlt <= mccMaxOkPe)
                    {
                        Debug.Log($"[SFSFlightProgram][Interplanetary] HelioCoast -> Direct Intercept Locked (Skipping MCC; SoiEdgePeTrim will refine Pe) | predPe={InterplanetaryMath.FormatDistanceMeters(helioCheck.PredictedTargetPeAlt)}");
                    }
                    else
                    {
                        mccCount = 1;
                        yield return StartCoroutine(ExecuteMidCourseCorrectionBurn(commonParent, targetPlanet, desiredTargetAlt, helioMaxCoastSec, "MCC#1"));
                        lastMccEndUnscaledTime = Time.unscaledTime;
                        if (HasRunBeenInvalidated(runGen, ref lastWt))
                        {
                            isExecutingInterplanetary = false;
                            isPassiveOrbitWaiting = false;
                            ResetTransferTimewarpTo1x();
                            yield break;
                        }

                        ResetTransferTimewarpTo1x();
                        for (int pf = 0; pf < 3; pf++)
                        {
                            yield return null;
                            if (HasRunBeenInvalidated(runGen, ref lastWt))
                            {
                                isExecutingInterplanetary = false;
                                isPassiveOrbitWaiting = false;
                                ResetTransferTimewarpTo1x();
                                yield break;
                            }
                        }

                        rocket = GetControlledRocket();
                        if (rocket != null && GetInterplanetaryState(rocket, out Planet polP, out Double2 polPos, out Double2 polVel,
                            out _, out _, out _, out _, out _, out _, out _, out _, out _, out _) && polP == commonParent)
                        {
                            if (InterplanetaryMath.SimulateHeliocentricEncounter(commonParent, targetPlanet, polPos, polVel, GetCurrentWorldTime(), Double2.zero, helioMaxCoastSec, out EncounterSolution postMcc1Enc) &&
                                postMcc1Enc.TimeToSoiOrClosestSec > 100000.0 &&
                                (!postMcc1Enc.EntersTargetSoi || postMcc1Enc.PredictedTargetPeAlt < mccMinSafePe || postMcc1Enc.PredictedTargetPeAlt > mccMaxOkPe))
                            {
                                yield return StartCoroutine(ExecuteMidCourseCorrectionBurn(commonParent, targetPlanet, desiredTargetAlt, helioMaxCoastSec, "MCC#1b"));
                                lastMccEndUnscaledTime = Time.unscaledTime;
                                if (HasRunBeenInvalidated(runGen, ref lastWt))
                                {
                                    isExecutingInterplanetary = false;
                                    isPassiveOrbitWaiting = false;
                                    ResetTransferTimewarpTo1x();
                                    yield break;
                                }
                            }
                        }
                    }
                }

                double initialRemainingSoiSec = helioMaxCoastSec * 0.5;
                bool seededInitialSoiTime = false;
                float nextHelioCheck = -999f;
                float nextCoastLogTime = -999f;
                double estTimeToTargetSoi = baseTof;
                double prevEstTimeToTargetSoi = double.NaN;
                double targetSoiCoast = (IsFinite(targetPlanet.SOI) && targetPlanet.SOI > targetPlanet.Radius) ? targetPlanet.SOI : targetPlanet.Radius * 12.0;
                double minDistSeen = double.MaxValue;
                int helioPrematureRecoveries = 0;
                const int MaxHelioPrematureRecoveries = 5;
                isPassiveOrbitWaiting = true;

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }

                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null) yield break;
                        isExecutingInterplanetary = true;
                        isPassiveOrbitWaiting = true;
                    }

                    if (!GetInterplanetaryState(rocket, out Planet curP, out pos, out vel,
                        out double rHelio, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }

                    if (curP == targetPlanet || curP == finalTargetBody)
                    {
                        double tgtSoiCheck = (IsFinite(curP.SOI) && curP.SOI > curP.Radius) ? curP.SOI : curP.Radius * 12.0;
                        if (rHelio <= tgtSoiCheck * 1.08)
                            break;

                        if (helioPrematureRecoveries < MaxHelioPrematureRecoveries &&
                            TryRecoverPrematureTargetSoi(rocket, commonParent, curP, "HelioCoast"))
                        {
                            helioPrematureRecoveries++;
                            yield return new WaitForFixedUpdate();
                            nextHelioCheck = -999f;
                            continue;
                        }

                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        SetRocketThrottle(rocket, 0f);
                        currentSteering = SteeringMode.Manual;
                        DropRailsWarpOnly(WorldTime.main);
                        Debug.LogError($"[SFSFlightProgram][Interplanetary] HelioCoast Aborted: unrecoverable premature SOI jump at {curP.codeName} (r={rHelio:0}m)");
                        SafeMsgLog(Localization.T(
                            $"Coast dibatalkan: gangguan SOI prematur di {InterplanetaryMath.GetBodyDisplayName(curP)}!",
                            $"Coast aborted: unrecoverable premature SOI jump at {InterplanetaryMath.GetBodyDisplayName(curP)}!"));
                        AbortProgram();
                        yield break;
                    }

                    if (curP != commonParent)
                    {
                        if (helioPrematureRecoveries < MaxHelioPrematureRecoveries &&
                            TryRecoverPrematureTargetSoi(rocket, commonParent, curP, "HelioCoastOther"))
                        {
                            helioPrematureRecoveries++;
                            yield return new WaitForFixedUpdate();
                            nextHelioCheck = -999f;
                            continue;
                        }
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] HelioCoastUnexpectedSoi: {InterplanetaryMath.GetBodyDisplayName(curP)} (r={rHelio:0}m)");
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        SetRocketThrottle(rocket, 0f);
                        currentSteering = SteeringMode.Manual;
                        DropRailsWarpOnly(WorldTime.main);
                        AbortProgram();
                        yield break;
                    }

                    double nowWt = GetCurrentWorldTime();
                    if (nowWt > maxHelioCoastWt)
                    {
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] HelioCoastTimeout -> {planetTargetName}");
                        SafeMsgLog(Localization.T(
                            $"Coast interplanet ke {planetTargetName} melewati batas waktu!",
                            $"Interplanetary coast to {planetTargetName} timed out!"));
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        SetRocketThrottle(rocket, 0f);
                        currentSteering = SteeringMode.Manual;
                        DropRailsWarpOnly(WorldTime.main);
                        AbortProgram();
                        yield break;
                    }

                    double distToTarget = double.MaxValue;
                    double relVr = double.NaN;
                    if (InterplanetaryMath.TryGetBodyStateAtTime(targetPlanet, nowWt, out Double2 targHelioPos, out Double2 targHelioVel))
                    {
                        Double2 relP = pos - targHelioPos;
                        Double2 relV = vel - targHelioVel;
                        distToTarget = relP.magnitude;
                        relVr = Double2.Dot(relP, relV) / Math.Max(1.0, distToTarget);
                        if (IsFinite(distToTarget) && distToTarget < minDistSeen)
                            minDistSeen = distToTarget;
                    }

                    if (Time.unscaledTime >= nextHelioCheck)
                    {
                        nextHelioCheck = Time.unscaledTime + 0.45f;
                        if (InterplanetaryMath.SimulateHeliocentricEncounter(curP, targetPlanet, pos, vel, nowWt, Double2.zero, Math.Max(120000.0, maxHelioCoastWt - nowWt), out EncounterSolution hEnc))
                        {
                            estTimeToTargetSoi = hEnc.TimeToSoiOrClosestSec;
                            if (!seededInitialSoiTime && estTimeToTargetSoi > 600.0)
                            {
                                seededInitialSoiTime = true;
                                initialRemainingSoiSec = estTimeToTargetSoi;
                            }

                            bool passedClosestApproach = !hEnc.EntersTargetSoi &&
                                ((hEnc.TimeToSoiOrClosestSec <= 10.0 && IsFinite(relVr) && relVr >= -0.5) ||
                                 (IsFinite(relVr) && relVr > 1.0 &&
                                  IsFinite(minDistSeen) && minDistSeen < double.MaxValue * 0.5 &&
                                  IsFinite(distToTarget) &&
                                  distToTarget > minDistSeen * 1.02 + targetSoiCoast * 0.5) ||
                                 (mccCount >= 3 && IsFinite(prevEstTimeToTargetSoi) &&
                                  (estTimeToTargetSoi - prevEstTimeToTargetSoi) > 1500000.0));
                            prevEstTimeToTargetSoi = estTimeToTargetSoi;

                            if (passedClosestApproach)
                            {
                                isPassiveOrbitWaiting = false;
                                isExecutingInterplanetary = false;
                                SetRocketThrottle(rocket, 0f);
                                currentSteering = SteeringMode.Manual;
                                DropRailsWarpOnly(WorldTime.main);
                                if (IsOnRailsTimewarp())
                                    yield return StartCoroutine(DropTimewarpOnceAndYield());
                                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Melewati jarak terdekat ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}, relVr={relVr:0.#}m/s, ETA={estTimeToTargetSoi:0.#}s) tanpa masuk SOI {planetTargetName} — Transfer dihentikan!");
                                SafeMsgLog(Localization.T(
                                    $"Melewati jarak terdekat ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}) tanpa masuk SOI {planetTargetName} — Transfer dihentikan!",
                                    $"Passed closest approach ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}) without entering {planetTargetName} SOI — Transfer aborted!"));
                                AbortProgram();
                                yield break;
                            }

                            bool trajNeedsMcc = !hEnc.EntersTargetSoi || hEnc.PredictedTargetPeAlt < mccMinSafePe || hEnc.PredictedTargetPeAlt > mccMaxOkPe;
                            bool mccCooldownReady = (Time.unscaledTime - lastMccEndUnscaledTime) >= 3.0f;
                            bool needDeferredMcc1 = mccCount == 0 && seededInitialSoiTime &&
                                estTimeToTargetSoi <= initialRemainingSoiSec * 0.55 &&
                                estTimeToTargetSoi > 300.0 &&
                                trajNeedsMcc;
                            bool needScheduledPolishMcc = !mcc2Executed && mccCount < 3 && seededInitialSoiTime &&
                                estTimeToTargetSoi <= initialRemainingSoiSec * 0.50 &&
                                estTimeToTargetSoi > 300.0 &&
                                trajNeedsMcc && mccCooldownReady;
                            bool needSafetyRetryMcc = mccCount >= 1 && mccCount < 3 &&
                                estTimeToTargetSoi > 600.0 &&
                                !hEnc.EntersTargetSoi && mccCooldownReady;

                            if (needDeferredMcc1 || needScheduledPolishMcc || needSafetyRetryMcc)
                            {
                                mccCount++;
                                if (needScheduledPolishMcc || mccCount >= 3) mcc2Executed = true;
                                string mccLabel = $"MCC#{mccCount}";
                                isPassiveOrbitWaiting = false;
                                yield return StartCoroutine(ExecuteMidCourseCorrectionBurn(curP, targetPlanet, desiredTargetAlt, Math.Max(120000.0, maxHelioCoastWt - nowWt), mccLabel));
                                lastMccEndUnscaledTime = Time.unscaledTime;
                                if (HasRunBeenInvalidated(runGen, ref lastWt))
                                {
                                    isExecutingInterplanetary = false;
                                    ResetTransferTimewarpTo1x();
                                    yield break;
                                }
                                isPassiveOrbitWaiting = true;
                                nextHelioCheck = -999f;
                                continue;
                            }

                            if (Time.unscaledTime >= nextCoastLogTime)
                            {
                                nextCoastLogTime = Time.unscaledTime + 5.0f;
                                Debug.Log($"[SFSFlightProgram][Interplanetary] HelioCoast -> {planetTargetName} | enters={hEnc.EntersTargetSoi} | closest={InterplanetaryMath.FormatDistanceMeters(hEnc.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(hEnc.PredictedTargetPeAlt)} | ETA={estTimeToTargetSoi:0.#}s");
                            }
                        }
                    }

                    StepInterplanetaryAutoWarp(rocket, curP, alt, estTimeToTargetSoi, allowSurfaceWarp: false, dropToRealtimeSec: 20.0, approachingSoiBoundary: true);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Interplanetary Coast -> {planetTargetName} | ETA:{InterplanetaryMath.FormatDuration(estTimeToTargetSoi)}";

                    yield return null;
                }

                isPassiveOrbitWaiting = false;
                if (IsOnRailsTimewarp())
                {
                    yield return StartCoroutine(DropTimewarpOnceAndYield());
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isExecutingInterplanetary = false;
                        yield break;
                    }
                }
            }

            rocket = GetControlledRocket();
            if (rocket == null || !GetInterplanetaryState(rocket, out Planet capBody, out _, out _,
                out double capR, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
                yield break;
            }

            double capSoiR = (capBody != null && capBody.parentBody != null && IsFinite(capBody.SOI) && capBody.SOI > capBody.Radius)
                ? capBody.SOI
                : 0.0;
            if ((capBody != targetPlanet && capBody != finalTargetBody) || (capSoiR > 0.0 && capR > capSoiR * 1.10))
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Stage6 Guard Aborted: expected target SOI {planetTargetName}, got {InterplanetaryMath.GetBodyDisplayName(capBody)} (r={capR:0}m, SOI={capSoiR:0}m)!");
                SafeMsgLog(Localization.T(
                    $"Capture dibatalkan: roket tidak berada di SOI {planetTargetName}!",
                    $"Capture aborted: rocket is not inside {planetTargetName} SOI!"));
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
                DropRailsWarpOnly(WorldTime.main);
                AbortProgram();
                yield break;
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] EnteredTargetSoi: body={planetTargetName} -> starting SOI-Edge Pe Trim & CaptureOrbit");
            SafeMsgLog(Localization.T(
                $"Memasuki SOI {planetTargetName}! Trim Pe & Capture Orbit...",
                $"Entered {planetTargetName} SOI! Starting Pe Trim & Capture..."));

            float capAlt = (finalTargetBody == targetPlanet) ? targetOrbitAltMeters : 0f;
            double soiTrimLowAlt = (finalTargetBody == targetPlanet) ? desiredTargetAlt : InterplanetaryMath.GetIdealLowCaptureAlt(capBody);
            yield return StartCoroutine(ExecuteSoiEdgePeTrim(capBody, soiTrimLowAlt));
            if (HasRunBeenInvalidated(runGen, ref lastWt))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            yield return StartCoroutine(ExecuteCaptureOrbit(capAlt, capBody));
            if (HasRunBeenInvalidated(runGen, ref lastWt))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            if (finalTargetBody != targetPlanet)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] Chaining final leg -> {finalTargetName}");
                yield return StartCoroutine(ExecuteTransferToOrbit(finalTargetName, targetOrbitAltMeters));
            }

            isExecutingInterplanetary = false;
            isPassiveOrbitWaiting = false;
        }

        IEnumerator ExecuteOriginSoiTrimBurn(
            BodyTransferRoute route,
            double desiredTargetAlt,
            double tofHint,
            double maxAcceptablePe,
            double maxBudgetDvMs)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            if (!GetInterplanetaryState(rocket, out Planet curP, out Double2 pos, out Double2 vel,
                out _, out _, out double alt, out _, out _, out double curMu, out _, out _, out _, out _))
            {
                yield break;
            }
            if (curP != route.OriginBody)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: notInOriginBody ({InterplanetaryMath.GetBodyDisplayName(curP)})");
                yield break;
            }

            double soiOrigin = IsFinite(curP.SOI) && curP.SOI > curP.Radius ? curP.SOI : curP.Radius * 12.0;
            if (alt >= soiOrigin * 0.35)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: altTooHigh (alt={alt:0}m >= {soiOrigin * 0.35:0}m)");
                yield break;
            }

            double estExitSec = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin);
            if (!IsFinite(estExitSec))
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: notEscaping");
                yield break;
            }

            double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(route.TargetAncestor);
            double floorAlt = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(route.TargetAncestor);
            double minSafePe = Math.Max(floorAlt, idealLowAlt * 0.85);

            double budget = Math.Min(maxBudgetDvMs, 95.0);
            EstimateBurnDurationForDv(rocket, budget, out _, out double availDv, out _);
            if (!double.IsInfinity(availDv))
                budget = Math.Min(budget, Math.Max(10.0, availDv * 0.50));
            if (budget < 0.8)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: lowBudget (budget={budget:0.#}m/s)");
                yield break;
            }

            double nowWt = GetCurrentWorldTime();
            bool baseOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                route, pos, vel, nowWt, Double2.zero, out EncounterSolution baseEnc, tofHint);

            if (baseOk && baseEnc.EntersTargetSoi &&
                baseEnc.PredictedTargetPeAlt >= minSafePe &&
                baseEnc.PredictedTargetPeAlt <= maxAcceptablePe)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: alreadyInBand (predPe={InterplanetaryMath.FormatDistanceMeters(baseEnc.PredictedTargetPeAlt)}, band=[{minSafePe:0},{maxAcceptablePe:0}]m)");
                yield break;
            }

            double trimWaitAlt = Math.Min(soiOrigin * 0.20, Math.Max(curP.Radius * 0.65, 250000.0));
            if (alt < trimWaitAlt)
            {
                while (alt < trimWaitAlt)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) { isPassiveOrbitWaiting = false; ResetTransferTimewarpTo1x(); yield break; }
                    rocket = GetControlledRocket();
                    if (rocket == null) { isPassiveOrbitWaiting = false; ResetTransferTimewarpTo1x(); yield break; }
                    if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                        out _, out _, out alt, out _, out _, out curMu, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }
                    if (curP != route.OriginBody) { isPassiveOrbitWaiting = false; ResetTransferTimewarpTo1x(); yield break; }

                    double tToTrimAlt = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, curP.Radius + trimWaitAlt);
                    if (!IsFinite(tToTrimAlt)) break;

                    isPassiveOrbitWaiting = true;
                    currentSteering = SteeringMode.Manual;
                    StepInterplanetaryAutoWarp(rocket, curP, alt, tToTrimAlt, allowSurfaceWarp: false, dropToRealtimeSec: 2.0, approachingSoiBoundary: false);
                    if (CanUpdateDetailText())
                        CurrentDetailText = $"In-SOI Trim Coast | Alt:{FormatAltShort(alt)}/{FormatAltShort(trimWaitAlt)}";
                    yield return null;
                }

                isPassiveOrbitWaiting = false;
                if (IsOnRailsTimewarp())
                {
                    yield return StartCoroutine(DropTimewarpOnceAndYield());
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null) yield break;
                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out alt, out _, out _, out curMu, out _, out _, out _, out _) ||
                    curP != route.OriginBody)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: leftOriginDuringCoast");
                    yield break;
                }

                nowWt = GetCurrentWorldTime();
                baseOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                    route, pos, vel, nowWt, Double2.zero, out baseEnc, tofHint);
                if (baseOk && baseEnc.EntersTargetSoi &&
                    baseEnc.PredictedTargetPeAlt >= minSafePe &&
                    baseEnc.PredictedTargetPeAlt <= maxAcceptablePe)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: alreadyInBandAfterCoast (predPe={InterplanetaryMath.FormatDistanceMeters(baseEnc.PredictedTargetPeAlt)})");
                    yield break;
                }
            }

            if (!InterplanetaryMath.SolveOriginSoiTrim(
                route, pos, vel, nowWt, budget, desiredTargetAlt, tofHint,
                out Double2 trimDv, out EncounterSolution trimSol))
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: solverNoImprove (baseEnters={baseEnc.EntersTargetSoi}, baseClosest={InterplanetaryMath.FormatDistanceMeters(baseEnc.ClosestApproachDist)}, basePe={InterplanetaryMath.FormatDistanceMeters(baseEnc.PredictedTargetPeAlt)})");
                yield break;
            }

            bool baseInBand = baseOk && baseEnc.EntersTargetSoi &&
                              baseEnc.PredictedTargetPeAlt >= minSafePe &&
                              baseEnc.PredictedTargetPeAlt <= maxAcceptablePe;
            double minTrimDv = baseInBand ? 0.8 : 0.08;
            double plannedDvMag = trimDv.magnitude;
            if (plannedDvMag < minTrimDv || plannedDvMag > 45.0)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: dvOutOfRange (dv={plannedDvMag:0.00}m/s, minDv={minTrimDv:0.00}m/s)");
                yield break;
            }
            if (!trimSol.EntersTargetSoi && baseOk && trimSol.ClosestApproachDist > baseEnc.ClosestApproachDist * 0.70)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: insufficientClosestImprove ({InterplanetaryMath.FormatDistanceMeters(trimSol.ClosestApproachDist)} vs {InterplanetaryMath.FormatDistanceMeters(baseEnc.ClosestApproachDist)})");
                yield break;
            }

            Double2 trimDirWorld = trimDv / plannedDvMag;
            string trimTargetName = route.TargetAncestor != null ? route.TargetAncestor.codeName : "Target";
            ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double initTrimNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Start: dv={plannedDvMag:0.00}m/s | target={trimTargetName} | noseErr={initTrimNoseErr:0.#}° | predEnters={trimSol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(trimSol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(trimSol.PredictedTargetPeAlt)}");

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            float physWaitStart = Time.unscaledTime;
            while (Time.unscaledTime - physWaitStart < 1.5f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                DropRailsWarpOnly(WorldTime.main);
                if (rocket.physics == null || rocket.physics.PhysicsMode)
                    break;
                yield return null;
            }

            float alignElapsed = 0f;
            bool trimAligned = false;
            double lastNoseErr = initTrimNoseErr;
            float lastCurPitch = 0f;
            float lastTgtPitch = 0f;
            while (alignElapsed < 45.0f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }
                if (curP != route.OriginBody) { ResetTransferTimewarpTo1x(); yield break; }

                bool physEngaged = rocket.physics == null || rocket.physics.PhysicsMode;
                if (!physEngaged)
                    DropRailsWarpOnly(WorldTime.main);
                else
                    alignElapsed += Time.unscaledDeltaTime;

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double noseErr);
                ManageAutoLandEntryRcs(rocket, (float)noseErr, true, noseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: noseErr > 12.0, needPrecision1x: noseErr <= 8.0);

                Vector2 localUpLog = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                Double2 liveNoseLog = GetRocketLiveNoseWorldDir(rocket);
                lastCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseLog.x, (float)liveNoseLog.y), localUpLog);
                lastTgtPitch = targetFixedPitch;
                lastNoseErr = noseErr;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"In-SOI Trim Align | dV:{plannedDvMag:0.0}m/s | Err:{noseErr:0.#}°";

                double alignTol = alignElapsed >= 25.0f ? 3.0 : 1.5;
                if (physEngaged && noseErr <= alignTol)
                {
                    trimAligned = true;
                    break;
                }

                yield return null;
            }

            if (!trimAligned)
            {
                rocket = GetControlledRocket();
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] InSoiTrim Aborted: AlignmentTimeout | noseErr={lastNoseErr:0.#}° | currentPitch={lastCurPitch:0.#}° | targetFixedPitch={lastTgtPitch:0.#}°");
                yield break;
            }

            ResetTransferTimewarpTo1x();
            rocket = GetControlledRocket();
            if (rocket == null ||
                !GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out curMu, out _, out _, out _, out _) ||
                curP != route.OriginBody)
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                yield break;
            }

            double postWt = GetCurrentWorldTime();
            bool postBaseOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                route, pos, vel, postWt, Double2.zero, out EncounterSolution postBaseEnc, tofHint);
            if (postBaseOk && postBaseEnc.EntersTargetSoi &&
                postBaseEnc.PredictedTargetPeAlt >= minSafePe &&
                postBaseEnc.PredictedTargetPeAlt <= maxAcceptablePe)
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: postSlewAlreadyInBand (predPe={InterplanetaryMath.FormatDistanceMeters(postBaseEnc.PredictedTargetPeAlt)})");
                yield break;
            }

            if (!InterplanetaryMath.SolveOriginSoiTrim(
                route, pos, vel, postWt, budget, desiredTargetAlt, tofHint,
                out Double2 refDv, out EncounterSolution refSol))
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: postSlewSolverFailed");
                yield break;
            }

            bool postBaseInBand = postBaseOk && postBaseEnc.EntersTargetSoi &&
                                  postBaseEnc.PredictedTargetPeAlt >= minSafePe &&
                                  postBaseEnc.PredictedTargetPeAlt <= maxAcceptablePe;
            double postMinTrimDv = postBaseInBand ? 0.8 : 0.08;
            double refMag = refDv.magnitude;
            bool rescuesImpactOrBand = !postBaseInBand && refSol.EntersTargetSoi &&
                ((refSol.PredictedTargetPeAlt >= minSafePe && refSol.PredictedTargetPeAlt <= maxAcceptablePe) ||
                 (postBaseOk && postBaseEnc.EntersTargetSoi && postBaseEnc.PredictedTargetPeAlt < floorAlt && refSol.PredictedTargetPeAlt >= floorAlt));
            bool improvesPost = rescuesImpactOrBand ||
                                refSol.EntersTargetSoi ||
                                !postBaseOk ||
                                refSol.ClosestApproachDist <= postBaseEnc.ClosestApproachDist * 0.70;
            if (refMag < postMinTrimDv || refMag > 45.0 || !improvesPost)
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Skipped: postSlewNoImprove (dv={refMag:0.00}m/s, minDv={postMinTrimDv:0.00}m/s, improves={improvesPost})");
                yield break;
            }

            trimDv = refDv;
            trimSol = refSol;
            plannedDvMag = refMag;
            trimDirWorld = trimDv / plannedDvMag;
            Double2 liveNosePost = GetRocketLiveNoseWorldDir(rocket);
            double refAngleDiff = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Double2.Dot(liveNosePost, trimDirWorld)))) * (180.0 / Math.PI);
            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Refined: dv={plannedDvMag:0.0}m/s | angDiff={refAngleDiff:0.#}° | predEnters={trimSol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(trimSol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(trimSol.PredictedTargetPeAlt)}");

            if (refAngleDiff > 1.5)
            {
                float fineStart = Time.unscaledTime;
                bool fineAligned = false;
                while (Time.unscaledTime - fineStart < 15.0f)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                    rocket = GetControlledRocket();
                    if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                    if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                        out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }
                    if (curP != route.OriginBody) { ResetTransferTimewarpTo1x(); yield break; }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double fineNoseErr);
                    ManageAutoLandEntryRcs(rocket, (float)fineNoseErr, true, fineNoseErr > 3.0);
                    ApplyTransferPhysicsWarp(rocket, allow3x: fineNoseErr > 12.0, needPrecision1x: fineNoseErr <= 8.0);

                    Vector2 localUpFine = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                    Double2 liveNoseFine = GetRocketLiveNoseWorldDir(rocket);
                    lastCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseFine.x, (float)liveNoseFine.y), localUpFine);
                    lastTgtPitch = targetFixedPitch;
                    lastNoseErr = fineNoseErr;

                    double fineTol = (Time.unscaledTime - fineStart) >= 10.0f ? 3.0 : 1.5;
                    if (fineNoseErr <= fineTol)
                    {
                        fineAligned = true;
                        break;
                    }
                    yield return null;
                }
                if (!fineAligned)
                {
                    rocket = GetControlledRocket();
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] InSoiTrim FineSlew Aborted: AlignmentTimeout | noseErr={lastNoseErr:0.#}° | currentPitch={lastCurPitch:0.#}° | targetFixedPitch={lastTgtPitch:0.#}°");
                    yield break;
                }
            }

            ResetTransferTimewarpTo1x();
            rocket = GetControlledRocket();
            if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
            if (!GetInterplanetaryState(rocket, out curP, out pos, out Double2 velBurnStart,
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                ResetTransferTimewarpTo1x();
                yield break;
            }
            if (curP != route.OriginBody) { ResetTransferTimewarpTo1x(); yield break; }

            Double2 liveNose = GetRocketLiveNoseWorldDir(rocket);
            ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double startNoseErr);
            double probeWt = GetCurrentWorldTime();
            EncounterSolution zeroEnc = default(EncounterSolution);
            EncounterSolution probeEnc = default(EncounterSolution);
            if (Double2.Dot(liveNose, trimDirWorld) < 0.998 ||
                !InterplanetaryMath.VerifyOriginSoiBurnProbe(
                    route, pos, velBurnStart, probeWt, liveNose, plannedDvMag, desiredTargetAlt, tofHint,
                    out zeroEnc, out probeEnc))
            {
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] PreIgniteProbe FAILED (InSoiTrim): noseErr={startNoseErr:0.#}° | liveNose=({liveNose.x:0.###},{liveNose.y:0.###}) | planDir=({trimDirWorld.x:0.###},{trimDirWorld.y:0.###})");
                yield break;
            }

            double smallProbeDv = Math.Min(plannedDvMag, Math.Max(0.08, Math.Min(5.0, plannedDvMag * 0.2)));
            EncounterSolution smallProbeEnc = default(EncounterSolution);
            bool smallProbeSimOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                route, pos, velBurnStart, probeWt, liveNose * smallProbeDv, out smallProbeEnc, tofHint);
            bool smallProbeOk = smallProbeSimOk && (!zeroEnc.EntersTargetSoi
                ? (smallProbeEnc.EntersTargetSoi ||
                   (IsFinite(smallProbeEnc.ClosestApproachDist) && IsFinite(zeroEnc.ClosestApproachDist) &&
                    smallProbeEnc.ClosestApproachDist < zeroEnc.ClosestApproachDist))
                : (smallProbeEnc.EntersTargetSoi && IsFinite(smallProbeEnc.PredictedTargetPeAlt) && IsFinite(zeroEnc.PredictedTargetPeAlt) &&
                   Math.Abs(smallProbeEnc.PredictedTargetPeAlt - desiredTargetAlt) <= Math.Abs(zeroEnc.PredictedTargetPeAlt - desiredTargetAlt) + 5000.0));
            if (!smallProbeOk)
            {
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] PreIgniteSmallProbe FAILED (InSoiTrim): stepDv={smallProbeDv:0.0}m/s | zeroClosest={InterplanetaryMath.FormatDistanceMeters(zeroEnc.ClosestApproachDist)} | smallClosest={InterplanetaryMath.FormatDistanceMeters(smallProbeEnc.ClosestApproachDist)} | noseErr={startNoseErr:0.#}°");
                yield break;
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Ignite: noseErr={startNoseErr:0.#}° | dv={plannedDvMag:0.0}m/s | zeroClosest={InterplanetaryMath.FormatDistanceMeters(zeroEnc.ClosestApproachDist)} | probeClosest={InterplanetaryMath.FormatDistanceMeters(probeEnc.ClosestApproachDist)}");

            float nextSim = -999f;
            float nextResolve = Time.unscaledTime + 0.35f;
            EncounterSolution liveZeroDvEnc = zeroEnc;
            bool hasPrevLivePe = liveZeroDvEnc.EntersTargetSoi && IsFinite(liveZeroDvEnc.PredictedTargetPeAlt);
            double prevLivePeAlt = hasPrevLivePe ? liveZeroDvEnc.PredictedTargetPeAlt : double.MaxValue;
            bool sawTrimEntersSoi = liveZeroDvEnc.EntersTargetSoi;
            double bestTrimClosest = (IsFinite(liveZeroDvEnc.ClosestApproachDist) && liveZeroDvEnc.ClosestApproachDist < double.MaxValue * 0.5)
                ? liveZeroDvEnc.ClosestApproachDist
                : double.MaxValue;
            bool hadBestTrimClosest = bestTrimClosest < double.MaxValue * 0.5;

            Double2 gravDvAccum = Double2.zero;
            double initialPlannedDv = plannedDvMag;
            double totalAppliedDv = 0.0;
            double cutoffMinPe = Math.Max(floorAlt, desiredTargetAlt * 0.80);
            double cutoffMaxPe = maxAcceptablePe;
            double peTightTol = Math.Max(2500.0, desiredTargetAlt * 0.18);
            const double MaxSteerRad = 15.0 * (Math.PI / 180.0);
            bool trimWarp3xActive = false;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ResetTransferTimewarpTo1x();
                    yield break;
                }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }

                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out curMu, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP != route.OriginBody)
                    break;

                double rMagNow = Math.Max(1.0, pos.magnitude);
                double dt = Math.Max(0.0, (double)Time.deltaTime);
                if (dt > 0.0)
                    gravDvAccum += (-pos * (curMu / (rMagNow * rMagNow * rMagNow))) * dt;

                double appliedDv = Math.Max(0.0, Double2.Dot((vel - velBurnStart) - gravDvAccum, trimDirWorld));
                double dvRem = Math.Max(0.0, plannedDvMag - appliedDv);
                double nowBurnWt = GetCurrentWorldTime();

                if (dvRem > 1.5 && Time.unscaledTime >= nextResolve)
                {
                    nextResolve = Time.unscaledTime + 0.35f;
                    double remBudget = Math.Max(1.0, budget - (totalAppliedDv + appliedDv));
                    if (InterplanetaryMath.SolveOriginSoiTrim(
                        route, pos, vel, nowBurnWt, remBudget, desiredTargetAlt, tofHint,
                        out Double2 newRemDvVec, out EncounterSolution plannedSol))
                    {
                        double newMag = newRemDvVec.magnitude;
                        bool solveImproves = plannedSol.EntersTargetSoi ||
                            (!liveZeroDvEnc.EntersTargetSoi &&
                             IsFinite(plannedSol.ClosestApproachDist) &&
                             IsFinite(liveZeroDvEnc.ClosestApproachDist) &&
                             plannedSol.ClosestApproachDist < liveZeroDvEnc.ClosestApproachDist * 0.95);
                        if (newMag >= 0.25 && solveImproves)
                        {
                            totalAppliedDv += appliedDv;
                            velBurnStart = vel;
                            gravDvAccum = Double2.zero;
                            trimDirWorld = RotateUnitVectorTowards(trimDirWorld, newRemDvVec / newMag, MaxSteerRad);
                            plannedDvMag = newMag;
                            appliedDv = 0.0;
                            dvRem = newMag;
                        }
                    }
                }

                if (Time.unscaledTime >= nextSim)
                {
                    nextSim = Time.unscaledTime + ((dvRem < 2.0 || liveZeroDvEnc.EntersTargetSoi) ? 0.0f : (dvRem <= 20.0 ? 0.05f : 0.10f));
                    if (InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                        route, pos, vel, nowBurnWt, 0.0, out EncounterSolution simEnc, tofHint))
                    {
                        if (liveZeroDvEnc.EntersTargetSoi && IsFinite(liveZeroDvEnc.PredictedTargetPeAlt))
                        {
                            prevLivePeAlt = liveZeroDvEnc.PredictedTargetPeAlt;
                            hasPrevLivePe = true;
                        }
                        liveZeroDvEnc = simEnc;
                        if (liveZeroDvEnc.EntersTargetSoi)
                            sawTrimEntersSoi = true;
                        if (IsFinite(liveZeroDvEnc.ClosestApproachDist) && liveZeroDvEnc.ClosestApproachDist < double.MaxValue * 0.5)
                        {
                            if (!hadBestTrimClosest || liveZeroDvEnc.ClosestApproachDist < bestTrimClosest)
                                bestTrimClosest = liveZeroDvEnc.ClosestApproachDist;
                            hadBestTrimClosest = true;
                        }
                    }
                }

                bool stillEscaping = IsFinite(InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin));
                bool liveInTargetBand = liveZeroDvEnc.EntersTargetSoi &&
                    liveZeroDvEnc.PredictedTargetPeAlt >= cutoffMinPe &&
                    liveZeroDvEnc.PredictedTargetPeAlt <= cutoffMaxPe;
                bool crossedDesiredPe = liveZeroDvEnc.EntersTargetSoi &&
                    liveZeroDvEnc.PredictedTargetPeAlt >= floorAlt &&
                    hasPrevLivePe &&
                    ((prevLivePeAlt > desiredTargetAlt && liveZeroDvEnc.PredictedTargetPeAlt <= desiredTargetAlt) ||
                     (prevLivePeAlt < desiredTargetAlt && liveZeroDvEnc.PredictedTargetPeAlt >= desiredTargetAlt));
                bool simGood = (liveInTargetBand && Math.Abs(liveZeroDvEnc.PredictedTargetPeAlt - desiredTargetAlt) <= peTightTol) || crossedDesiredPe;
                double curTotalAppliedDv = totalAppliedDv + appliedDv;
                bool pastMinBurn = curTotalAppliedDv >= Math.Min(2.0, initialPlannedDv * 0.15);
                bool overshotOutOfSoi = pastMinBurn && sawTrimEntersSoi && !liveZeroDvEnc.EntersTargetSoi;
                bool divergingClosest = !liveZeroDvEnc.EntersTargetSoi && hadBestTrimClosest &&
                    IsFinite(liveZeroDvEnc.ClosestApproachDist) &&
                    ((curTotalAppliedDv >= Math.Max(2.0, initialPlannedDv * 0.50) && liveZeroDvEnc.ClosestApproachDist > bestTrimClosest * 1.03 + 150000.0) ||
                     liveZeroDvEnc.ClosestApproachDist > bestTrimClosest * 1.15 + 500000.0);

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxTrimAccel, out _, out _, out _, out _, out int activeEng, out _);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                double trimDoneDvEps = Math.Max(0.02, Math.Min(0.25, initialPlannedDv * 0.15));
                if (appliedDv >= plannedDvMag || dvRem <= trimDoneDvEps || simGood || overshotOutOfSoi || divergingClosest || !stillEscaping || activeEng == 0 || totalFuel <= 0.05f)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    if (InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                        route, pos, vel, GetCurrentWorldTime(), 0.0, out EncounterSolution finalZeroEnc, tofHint))
                    {
                        liveZeroDvEnc = finalZeroEnc;
                    }
                    Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim End: appliedDv={curTotalAppliedDv:0.0}m/s | entersSoi={liveZeroDvEnc.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(liveZeroDvEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestTrimClosest)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveZeroDvEnc.PredictedTargetPeAlt)} | escaping={stillEscaping} | fuel={totalFuel:0.#}%");
                    yield break;
                }

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);
                if (dvRem > 120.0 && burnNoseErr <= 2.5)
                    trimWarp3xActive = true;
                else if (dvRem <= 80.0 || burnNoseErr > 4.0)
                    trimWarp3xActive = false;
                ApplyTransferPhysicsWarp(rocket, allow3x: trimWarp3xActive, needPrecision1x: !trimWarp3xActive);

                float thr = 0f;
                if (burnNoseErr <= 3.0)
                {
                    if (dvRem > 20.0)
                        thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxTrimAccel * 1.5)), 0.45f, 1.0f);
                    else
                        thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxTrimAccel * 1.5)), 0.02f, 0.45f);
                    if (liveZeroDvEnc.EntersTargetSoi || dvRem < 2.0)
                        thr = Mathf.Clamp(thr, 0.015f, 0.12f);
                }
                SetRocketThrottle(rocket, thr);
                if (thr > 0.005f && rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null))
                    rocket.throttle.throttleOn.Value = true;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"In-SOI Trim | dV:{dvRem:0.0}m/s | Thr:{thr * 100f:0}%";

                yield return null;
            }
            ResetTransferTimewarpTo1x();
        }

        IEnumerator ExecuteMidCourseCorrectionBurn(
            Planet commonParent,
            Planet targetBody,
            double desiredTargetAlt,
            double maxDurationSec,
            string mccTag)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(targetBody);
            double floorAlt = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(targetBody);
            double minSafePe = Math.Max(floorAlt, desiredTargetAlt * 0.80);
            double maxAcceptablePe = InterplanetaryMath.GetMaxAcceptableTargetPeAlt(targetBody, desiredTargetAlt);

            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            int prematureRecoveries = 0;
            const int MaxPrematureRecoveries = 5;

            if (!GetInterplanetaryState(rocket, out Planet curP, out Double2 pos, out Double2 vel,
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                yield break;
            }
            if (curP != commonParent)
            {
                if (prematureRecoveries < MaxPrematureRecoveries &&
                    TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                {
                    prematureRecoveries++;
                    yield return new WaitForFixedUpdate();
                    rocket = GetControlledRocket();
                    if (rocket == null || !GetInterplanetaryState(rocket, out curP, out pos, out vel,
                        out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }
                }
                if (curP != commonParent)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                    yield break;
                }
            }

            double vCircApprox = Math.Max(100.0, vel.magnitude);
            double budget = Math.Max(180.0, Math.Min(1200.0, 0.25 * vCircApprox));
            EstimateBurnDurationForDv(rocket, budget, out _, out double availMccDv, out _);
            if (!double.IsInfinity(availMccDv))
                budget = Math.Min(budget, Math.Max(20.0, availMccDv * 0.65));

            double nowWt = GetCurrentWorldTime();
            EncounterSolution baseMccEnc = default(EncounterSolution);
            bool baseMccOk = InterplanetaryMath.SimulateHeliocentricEncounter(
                commonParent, targetBody, pos, vel, nowWt, Double2.zero, maxDurationSec, out baseMccEnc);
            bool baseMccInBand = baseMccOk && baseMccEnc.EntersTargetSoi &&
                                 baseMccEnc.PredictedTargetPeAlt >= minSafePe &&
                                 baseMccEnc.PredictedTargetPeAlt <= maxAcceptablePe;
            double minMccDv = baseMccInBand ? 0.8 : 0.08;

            if (!InterplanetaryMath.SolveMidCourseCorrection(
                commonParent, targetBody, pos, vel, nowWt, budget, desiredTargetAlt, maxDurationSec,
                out Double2 mccDv, out EncounterSolution sol))
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Skipped: solverFailed");
                yield break;
            }

            double reqDv = mccDv.magnitude;
            if (reqDv < minMccDv)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Skipped: already on encounter (dv={reqDv:0.00}m/s < minDv={minMccDv:0.00}m/s, enters={sol.EntersTargetSoi}, predClosest={InterplanetaryMath.FormatDistanceMeters(sol.ClosestApproachDist)}, predPe={InterplanetaryMath.FormatDistanceMeters(sol.PredictedTargetPeAlt)})");
                yield break;
            }

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            float mccPhysWaitStart = Time.unscaledTime;
            while (Time.unscaledTime - mccPhysWaitStart < 1.5f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                DropRailsWarpOnly(WorldTime.main);
                if (rocket.physics == null || rocket.physics.PhysicsMode)
                    break;
                yield return null;
            }

            rocket = GetControlledRocket();
            if (rocket == null) yield break;

            Double2 mccDirWorld = mccDv / reqDv;
            ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double initNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Start: dv={reqDv:0.00}m/s | target={InterplanetaryMath.GetBodyDisplayName(targetBody)} | noseErr={initNoseErr:0.#}° | predEnters={sol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(sol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(sol.PredictedTargetPeAlt)}");

            float mccAlignElapsed = 0f;
            bool mccAligned = false;
            double lastMccNoseErr = initNoseErr;
            float lastMccCurPitch = 0f;
            float lastMccTgtPitch = 0f;
            while (mccAlignElapsed < 45.0f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }
                if (curP != commonParent)
                {
                    if (prematureRecoveries < MaxPrematureRecoveries &&
                        TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                    {
                        prematureRecoveries++;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                    ResetTransferTimewarpTo1x();
                    yield break;
                }

                bool physEngaged = rocket.physics == null || rocket.physics.PhysicsMode;
                if (!physEngaged)
                    DropRailsWarpOnly(WorldTime.main);
                else
                    mccAlignElapsed += Time.unscaledDeltaTime;

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double noseErr);
                ManageAutoLandEntryRcs(rocket, (float)noseErr, true, noseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: noseErr > 12.0, needPrecision1x: noseErr <= 8.0);

                Vector2 localUpLog = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                Double2 liveNoseLog = GetRocketLiveNoseWorldDir(rocket);
                lastMccCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseLog.x, (float)liveNoseLog.y), localUpLog);
                lastMccTgtPitch = targetFixedPitch;
                lastMccNoseErr = noseErr;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"{mccTag} Align | dV:{reqDv:0.0}m/s | Err:{noseErr:0.#}°";

                double alignTol = mccAlignElapsed >= 25.0f ? 3.0 : 1.5;
                if (physEngaged && noseErr <= alignTol)
                {
                    mccAligned = true;
                    break;
                }

                yield return null;
            }

            if (!mccAligned)
            {
                rocket = GetControlledRocket();
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] {mccTag} Aborted: AlignmentTimeout | noseErr={lastMccNoseErr:0.#}° | currentPitch={lastMccCurPitch:0.#}° | targetFixedPitch={lastMccTgtPitch:0.#}°");
                yield break;
            }

            ResetTransferTimewarpTo1x();
            rocket = GetControlledRocket();
            if (rocket == null ||
                !GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                yield break;
            }
            if (curP != commonParent)
            {
                if (prematureRecoveries < MaxPrematureRecoveries &&
                    TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                {
                    prematureRecoveries++;
                    yield return new WaitForFixedUpdate();
                    rocket = GetControlledRocket();
                    if (rocket == null || !GetInterplanetaryState(rocket, out curP, out pos, out vel,
                        out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        currentSteering = SteeringMode.Manual;
                        ManageAutoLandEntryRcs(rocket, 0f, false, false);
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }
                }
                if (curP != commonParent)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    yield break;
                }
            }

            double postMccWt = GetCurrentWorldTime();
            EncounterSolution postMccEnc = default(EncounterSolution);
            bool postMccOk = InterplanetaryMath.SimulateHeliocentricEncounter(
                commonParent, targetBody, pos, vel, postMccWt, Double2.zero, maxDurationSec, out postMccEnc);
            bool postMccInBand = postMccOk && postMccEnc.EntersTargetSoi &&
                                 postMccEnc.PredictedTargetPeAlt >= minSafePe &&
                                 postMccEnc.PredictedTargetPeAlt <= maxAcceptablePe;
            double postMinMccDv = postMccInBand ? 0.8 : 0.08;

            if (InterplanetaryMath.SolveMidCourseCorrection(
                commonParent, targetBody, pos, vel, postMccWt, budget, desiredTargetAlt, maxDurationSec,
                out Double2 refMccDv, out EncounterSolution refSol))
            {
                double refMccMag = refMccDv.magnitude;
                bool postRescuesOrImproves = !postMccInBand && refSol.EntersTargetSoi &&
                    ((refSol.PredictedTargetPeAlt >= minSafePe && refSol.PredictedTargetPeAlt <= maxAcceptablePe) ||
                     (postMccOk && postMccEnc.EntersTargetSoi && postMccEnc.PredictedTargetPeAlt < floorAlt && refSol.PredictedTargetPeAlt >= floorAlt));
                if (refMccMag < postMinMccDv && !postRescuesOrImproves)
                {
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Skipped post-slew: dV={refMccMag:0.00}m/s < minDv={postMinMccDv:0.00}m/s");
                    yield break;
                }

                mccDv = refMccDv;
                sol = refSol;
                reqDv = Math.Max(0.08, refMccMag);
                mccDirWorld = mccDv / Math.Max(1e-6, refMccMag);
            }

            Double2 liveNosePost = GetRocketLiveNoseWorldDir(rocket);
            double refAngleDiff = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Double2.Dot(liveNosePost, mccDirWorld)))) * (180.0 / Math.PI);
            if (refAngleDiff > 1.5)
            {
                float fineStart = Time.unscaledTime;
                bool fineAligned = false;
                while (Time.unscaledTime - fineStart < 15.0f)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) { ResetTransferTimewarpTo1x(); yield break; }
                    rocket = GetControlledRocket();
                    if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
                    if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                        out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }
                    if (curP != commonParent)
                    {
                        if (prematureRecoveries < MaxPrematureRecoveries &&
                            TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                        {
                            prematureRecoveries++;
                            yield return new WaitForFixedUpdate();
                            continue;
                        }
                        Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double fineNoseErr);
                    ManageAutoLandEntryRcs(rocket, (float)fineNoseErr, true, fineNoseErr > 3.0);
                    ApplyTransferPhysicsWarp(rocket, allow3x: fineNoseErr > 12.0, needPrecision1x: fineNoseErr <= 8.0);

                    Vector2 localUpFine = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                    Double2 liveNoseFine = GetRocketLiveNoseWorldDir(rocket);
                    lastMccCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseFine.x, (float)liveNoseFine.y), localUpFine);
                    lastMccTgtPitch = targetFixedPitch;
                    lastMccNoseErr = fineNoseErr;

                    double fineTol = (Time.unscaledTime - fineStart) >= 10.0f ? 3.0 : 1.5;
                    if (fineNoseErr <= fineTol)
                    {
                        fineAligned = true;
                        break;
                    }
                    yield return null;
                }
                if (!fineAligned)
                {
                    rocket = GetControlledRocket();
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.LogWarning($"[SFSFlightProgram][Interplanetary] {mccTag} FineSlew Aborted: AlignmentTimeout | noseErr={lastMccNoseErr:0.#}° | currentPitch={lastMccCurPitch:0.#}° | targetFixedPitch={lastMccTgtPitch:0.#}°");
                    yield break;
                }
            }

            ResetTransferTimewarpTo1x();
            rocket = GetControlledRocket();
            if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }
            if (!GetInterplanetaryState(rocket, out curP, out pos, out Double2 velBurnStart,
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                ResetTransferTimewarpTo1x();
                yield break;
            }
            if (curP != commonParent)
            {
                if (prematureRecoveries < MaxPrematureRecoveries &&
                    TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                {
                    prematureRecoveries++;
                    yield return new WaitForFixedUpdate();
                    rocket = GetControlledRocket();
                    if (rocket == null || !GetInterplanetaryState(rocket, out curP, out pos, out velBurnStart,
                        out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }
                }
                if (curP != commonParent)
                {
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                    ResetTransferTimewarpTo1x();
                    yield break;
                }
            }

            Double2 liveNose = GetRocketLiveNoseWorldDir(rocket);
            ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double startNoseErr);
            if (Double2.Dot(liveNose, mccDirWorld) < 0.998 ||
                !InterplanetaryMath.VerifyHelioBurnProbe(
                    commonParent, targetBody, pos, velBurnStart, GetCurrentWorldTime(), liveNose, reqDv, desiredTargetAlt, maxDurationSec,
                    out EncounterSolution zeroEnc, out EncounterSolution probeEnc))
            {
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] PreIgniteProbe FAILED ({mccTag}): noseErr={startNoseErr:0.#}° | liveNose=({liveNose.x:0.###},{liveNose.y:0.###}) | planDir=({mccDirWorld.x:0.###},{mccDirWorld.y:0.###})");
                yield break;
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Ignite: noseErr={startNoseErr:0.#}° | dv={reqDv:0.0}m/s | zeroClosest={InterplanetaryMath.FormatDistanceMeters(zeroEnc.ClosestApproachDist)} | probeClosest={InterplanetaryMath.FormatDistanceMeters(probeEnc.ClosestApproachDist)}");

            float nextSim = -999f;
            float nextResolve = Time.unscaledTime + 0.35f;
            EncounterSolution liveZeroDvEnc = zeroEnc;
            bool hasPrevLivePe = liveZeroDvEnc.EntersTargetSoi && IsFinite(liveZeroDvEnc.PredictedTargetPeAlt);
            double prevLivePeAlt = hasPrevLivePe ? liveZeroDvEnc.PredictedTargetPeAlt : double.MaxValue;
            bool sawMccEntersSoi = liveZeroDvEnc.EntersTargetSoi;
            double bestMccClosest = (IsFinite(liveZeroDvEnc.ClosestApproachDist) && liveZeroDvEnc.ClosestApproachDist < double.MaxValue * 0.5)
                ? liveZeroDvEnc.ClosestApproachDist
                : double.MaxValue;
            bool hadBestMccClosest = bestMccClosest < double.MaxValue * 0.5;
            Double2 gravDvAccum = Double2.zero;
            double initialPlannedDv = reqDv;
            double totalAppliedDv = 0.0;
            double cutoffMinPe = Math.Max(floorAlt, desiredTargetAlt * 0.80);
            double cutoffMaxPe = maxAcceptablePe;
            double peTightTol = Math.Max(2500.0, desiredTargetAlt * 0.18);
            const double MaxSteerRad = 15.0 * (Math.PI / 180.0);
            bool mccWarp3xActive = false;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ResetTransferTimewarpTo1x();
                    yield break;
                }
                rocket = GetControlledRocket();
                if (rocket == null) { ResetTransferTimewarpTo1x(); yield break; }

                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out _, out _, out _, out _, out double curMu, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP != commonParent)
                {
                    if (prematureRecoveries < MaxPrematureRecoveries &&
                        TryRecoverPrematureTargetSoi(rocket, commonParent, targetBody, mccTag))
                    {
                        prematureRecoveries++;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Exited: planet changed {InterplanetaryMath.GetBodyDisplayName(commonParent)} -> {InterplanetaryMath.GetBodyDisplayName(curP)}");
                    ResetTransferTimewarpTo1x();
                    yield break;
                }

                double rMagNow = Math.Max(1.0, pos.magnitude);
                double dt = Math.Max(0.0, (double)Time.deltaTime);
                if (dt > 0.0)
                    gravDvAccum += (-pos * (curMu / (rMagNow * rMagNow * rMagNow))) * dt;

                double dvApplied = Math.Max(0.0, Double2.Dot((vel - velBurnStart) - gravDvAccum, mccDirWorld));
                double dvRem = Math.Max(0.0, reqDv - dvApplied);
                double nowBurnWt = GetCurrentWorldTime();

                if (dvRem > 1.5 && Time.unscaledTime >= nextResolve)
                {
                    nextResolve = Time.unscaledTime + 0.35f;
                    double remBudget = Math.Max(1.0, budget - (totalAppliedDv + dvApplied));
                    if (InterplanetaryMath.SolveMidCourseCorrection(
                        commonParent, targetBody, pos, vel, nowBurnWt, remBudget, desiredTargetAlt, maxDurationSec,
                        out Double2 newRemDvVec, out EncounterSolution plannedSol))
                    {
                        double newMag = newRemDvVec.magnitude;
                        bool solveImproves = plannedSol.EntersTargetSoi ||
                            (!liveZeroDvEnc.EntersTargetSoi &&
                             IsFinite(plannedSol.ClosestApproachDist) &&
                             IsFinite(liveZeroDvEnc.ClosestApproachDist) &&
                             plannedSol.ClosestApproachDist < liveZeroDvEnc.ClosestApproachDist * 0.95);
                        if (newMag >= 0.25 && solveImproves)
                        {
                            totalAppliedDv += dvApplied;
                            velBurnStart = vel;
                            gravDvAccum = Double2.zero;
                            mccDirWorld = RotateUnitVectorTowards(mccDirWorld, newRemDvVec / newMag, MaxSteerRad);
                            reqDv = newMag;
                            dvApplied = 0.0;
                            dvRem = newMag;
                        }
                    }
                }

                if (Time.unscaledTime >= nextSim)
                {
                    nextSim = Time.unscaledTime + ((dvRem < 2.0 || liveZeroDvEnc.EntersTargetSoi) ? 0.0f : (dvRem <= 20.0 ? 0.05f : 0.10f));
                    if (InterplanetaryMath.SimulateHeliocentricEncounter(
                        commonParent, targetBody, pos, vel, nowBurnWt, Double2.zero, maxDurationSec, out EncounterSolution simEnc))
                    {
                        if (liveZeroDvEnc.EntersTargetSoi && IsFinite(liveZeroDvEnc.PredictedTargetPeAlt))
                        {
                            prevLivePeAlt = liveZeroDvEnc.PredictedTargetPeAlt;
                            hasPrevLivePe = true;
                        }
                        liveZeroDvEnc = simEnc;
                        if (liveZeroDvEnc.EntersTargetSoi)
                            sawMccEntersSoi = true;
                        if (IsFinite(liveZeroDvEnc.ClosestApproachDist) && liveZeroDvEnc.ClosestApproachDist < double.MaxValue * 0.5)
                        {
                            if (!hadBestMccClosest || liveZeroDvEnc.ClosestApproachDist < bestMccClosest)
                                bestMccClosest = liveZeroDvEnc.ClosestApproachDist;
                            hadBestMccClosest = true;
                        }
                    }
                }

                bool liveInTargetBand = liveZeroDvEnc.EntersTargetSoi &&
                    liveZeroDvEnc.PredictedTargetPeAlt >= cutoffMinPe &&
                    liveZeroDvEnc.PredictedTargetPeAlt <= cutoffMaxPe;
                bool crossedDesiredPe = liveZeroDvEnc.EntersTargetSoi &&
                    liveZeroDvEnc.PredictedTargetPeAlt >= floorAlt &&
                    hasPrevLivePe &&
                    ((prevLivePeAlt > desiredTargetAlt && liveZeroDvEnc.PredictedTargetPeAlt <= desiredTargetAlt) ||
                     (prevLivePeAlt < desiredTargetAlt && liveZeroDvEnc.PredictedTargetPeAlt >= desiredTargetAlt));
                bool passSimGood = (liveInTargetBand && Math.Abs(liveZeroDvEnc.PredictedTargetPeAlt - desiredTargetAlt) <= peTightTol) || crossedDesiredPe;
                double curTotalAppliedDv = totalAppliedDv + dvApplied;
                bool pastMinBurn = curTotalAppliedDv >= Math.Min(2.0, initialPlannedDv * 0.15);
                bool overshotSoi = pastMinBurn && sawMccEntersSoi && !liveZeroDvEnc.EntersTargetSoi;
                bool diverging = !liveZeroDvEnc.EntersTargetSoi && hadBestMccClosest &&
                    IsFinite(liveZeroDvEnc.ClosestApproachDist) &&
                    ((curTotalAppliedDv >= Math.Max(2.0, initialPlannedDv * 0.50) && liveZeroDvEnc.ClosestApproachDist > bestMccClosest * 1.03 + 150000.0) ||
                     liveZeroDvEnc.ClosestApproachDist > bestMccClosest * 1.15 + 500000.0);

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxMccAccel, out _, out _, out _, out _, out int activeEng, out _);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                double mccDoneDvEps = Math.Max(0.02, Math.Min(0.25, initialPlannedDv * 0.15));
                if (dvApplied >= reqDv || dvRem <= mccDoneDvEps || passSimGood || overshotSoi || diverging || activeEng == 0 || totalFuel <= 0.05f)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    if (InterplanetaryMath.SimulateHeliocentricEncounter(
                        commonParent, targetBody, pos, vel, GetCurrentWorldTime(), Double2.zero, maxDurationSec, out EncounterSolution finalZeroEnc))
                    {
                        liveZeroDvEnc = finalZeroEnc;
                    }
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} End: appliedDv={curTotalAppliedDv:0.0}m/s | entersSoi={liveZeroDvEnc.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(liveZeroDvEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestMccClosest)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveZeroDvEnc.PredictedTargetPeAlt)} | fuel={totalFuel:0.#}%");
                    yield break;
                }

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);
                if (dvRem > 120.0 && burnNoseErr <= 2.5)
                    mccWarp3xActive = true;
                else if (dvRem <= 80.0 || burnNoseErr > 4.0)
                    mccWarp3xActive = false;
                ApplyTransferPhysicsWarp(rocket, allow3x: mccWarp3xActive, needPrecision1x: !mccWarp3xActive);

                float thr = 0f;
                if (burnNoseErr <= 3.0)
                {
                    if (dvRem > 20.0)
                        thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxMccAccel * 1.5)), 0.45f, 1.0f);
                    else
                        thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxMccAccel * 1.5)), 0.02f, 0.45f);
                    if (liveZeroDvEnc.EntersTargetSoi || dvRem < 2.0)
                        thr = Mathf.Clamp(thr, 0.015f, 0.12f);
                }
                SetRocketThrottle(rocket, thr);
                if (thr > 0.005f && rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null))
                    rocket.throttle.throttleOn.Value = true;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"{mccTag} Burn | dV:{dvRem:0.0}m/s | Thr:{thr * 100f:0}%";

                yield return null;
            }
        }

        static string FormatAltShort(double altMeters)
        {
            if (double.IsNaN(altMeters) || double.IsInfinity(altMeters))
                return "-";
            if (Math.Abs(altMeters) < 1000.0)
                return $"{altMeters:0}m";
            return $"{altMeters / 1000.0:0.0}km";
        }

        IEnumerator ExecuteSoiEdgePeTrim(Planet targetBody, double desiredLowAlt)
        {
            if (targetBody == null) yield break;

            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            if (!GetInterplanetaryState(rocket, out Planet curP, out Double2 pos, out Double2 vel,
                out double rInit, out double pRad, out double alt, out double vr, out _, out double mu, out _, out _, out bool hasAtmo, out double atmoH))
            {
                yield break;
            }

            if (curP != targetBody)
                yield break;

            string bodyName = InterplanetaryMath.GetBodyDisplayName(targetBody);
            if (targetBody.parentBody != null && IsFinite(targetBody.SOI) && targetBody.SOI > targetBody.Radius && rInit > targetBody.SOI * 1.15)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Skipped: OutOfSoiGuard (body={bodyName}, alt={alt:0}m > SOI={targetBody.SOI:0}m)");
                yield break;
            }

            double maxTerrain = InterplanetaryMath.GetMaxTerrainHeight(targetBody);
            bool hasSigAtmo = hasAtmo && atmoH > 100.0;
            double peFloor = hasSigAtmo
                ? Math.Max(atmoH + 4000.0, maxTerrain + 2500.0)
                : Math.Max(3000.0, maxTerrain + 2500.0);

            double fallbackLow = InterplanetaryMath.GetIdealLowCaptureAlt(targetBody);
            double targetPe = Math.Max(desiredLowAlt > 100.0 ? desiredLowAlt : fallbackLow, peFloor + 1000.0);
            double peMin = peFloor;
            double peMax = Math.Max(targetPe * 1.45, targetPe + 12000.0);

            if (!InterplanetaryMath.TryComputePeTrimBurnDirection(
                pos, vel, mu, pRad, targetPe, out Double2 burnDir, out double startPe, out double estDv))
            {
                yield break;
            }

            if (vr >= -5.0 || alt < targetPe * 2.2 || estDv < 0.08 || (startPe >= peMin && startPe <= peMax))
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Skipped: body={bodyName} | alt={alt:0}m | vr={vr:0.#}m/s | estDv={estDv:0.00}m/s | startPe={startPe:0}m | band=[{peMin:0}, {peMax:0}]m");
                yield break;
            }

            isPassiveOrbitWaiting = false;
            DropRailsWarpOnly(WorldTime.main);
            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    yield break;
                }
            }

            float trimPhysWaitStart = Time.unscaledTime;
            while (Time.unscaledTime - trimPhysWaitStart < 1.5f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    yield break;
                }
                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    SetRocketThrottle(null, 0f);
                    currentSteering = SteeringMode.Manual;
                    yield break;
                }
                DropRailsWarpOnly(WorldTime.main);
                if (rocket.physics == null || rocket.physics.PhysicsMode)
                    break;
                yield return null;
            }

            ComputeFixedPitchForWorldDir(rocket, pos, burnDir, out double startNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Start: body={bodyName} | alt={alt:0}m | noseErr={startNoseErr:0.#}° | startPe={startPe:0}m | targetPe={targetPe:0}m | estDv={estDv:0.00}m/s");

            double usedDv = 0.0;
            float elapsed = 0f;
            float alignTimer = 0f;
            double livePe = startPe;
            double prevPe = startPe;
            bool hasEverFired = false;
            bool prevPeAboveTarget = startPe > targetPe;

            while (usedDv <= 150.0 && elapsed <= 20.0f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(GetControlledRocket(), 0f, false, false);
                    DropRailsWarpOnly(WorldTime.main);
                    yield break;
                }

                float dtUnscaled = Time.unscaledDeltaTime;
                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    SetRocketThrottle(null, 0f);
                    currentSteering = SteeringMode.Manual;
                    DropRailsWarpOnly(WorldTime.main);
                    yield break;
                }

                if (!GetInterplanetaryState(rocket, out curP, out pos, out vel,
                    out _, out pRad, out alt, out vr, out _, out mu, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP != targetBody || vr >= 0.0)
                    break;

                bool physEngaged = rocket.physics == null || rocket.physics.PhysicsMode;
                if (physEngaged)
                    elapsed += dtUnscaled;

                if (!InterplanetaryMath.TryComputePeTrimBurnDirection(
                    pos, vel, mu, pRad, targetPe, out burnDir, out livePe, out double remDv))
                {
                    break;
                }

                double doneLow = Math.Max(peFloor, targetPe * 0.85);
                double doneHigh = Math.Max(targetPe * 1.18, targetPe + 4000.0);
                bool inTargetBand = livePe >= doneLow && livePe <= doneHigh;
                bool crossedTarget = hasEverFired && livePe >= peFloor &&
                                     ((prevPeAboveTarget && livePe <= targetPe) || (!prevPeAboveTarget && livePe >= targetPe));
                bool dippedBelowFloor = hasEverFired && livePe < peFloor && prevPe >= peFloor;
                if (inTargetBand || remDv < 0.08 || crossedTarget || dippedBelowFloor)
                    break;

                EstimateBurnDurationForDv(rocket, 5.0, out _, out _, out int activeEng);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                if (activeEng == 0 || totalFuel <= 0.05f)
                    break;

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxAccel, out _, out _, out _, out _, out _, out _);

                DropRailsWarpOnly(WorldTime.main);
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, burnDir, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);

                if (burnNoseErr > 5.0)
                {
                    if (physEngaged)
                        alignTimer += dtUnscaled;
                    if (alignTimer > 12.0f)
                    {
                        SetRocketThrottle(rocket, 0f);
                        currentSteering = SteeringMode.Manual;
                        ManageAutoLandEntryRcs(rocket, 0f, false, false);
                        DropRailsWarpOnly(WorldTime.main);
                        Vector2 localUpLog = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                        Double2 liveNoseLog = GetRocketLiveNoseWorldDir(rocket);
                        float curPitchLog = Vector2.SignedAngle(new Vector2((float)liveNoseLog.x, (float)liveNoseLog.y), localUpLog);
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Aborted: AlignTimeout | body={bodyName} | noseErr={burnNoseErr:0.#}° | curPitch={curPitchLog:0.#}° | tgtPitch={targetFixedPitch:0.#}°");
                        yield break;
                    }
                }
                else
                {
                    alignTimer = 0f;
                }

                float thr = 0f;
                if (physEngaged && burnNoseErr <= 5.0)
                {
                    float rawThr = (float)(remDv / Math.Max(1.0, maxAccel * 1.2));
                    thr = Mathf.Clamp(rawThr, 0.015f, 0.35f);
                }

                prevPe = livePe;
                prevPeAboveTarget = livePe > targetPe;
                SetRocketThrottle(rocket, thr);
                if (thr > 0.005f && rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null))
                    rocket.throttle.throttleOn.Value = true;

                bool actuallyFiring = rocket.throttle != null && !object.ReferenceEquals(rocket.throttle.throttleOn, null) &&
                                      rocket.throttle.throttleOn.Value && thr > 0.005f;
                if (actuallyFiring)
                {
                    hasEverFired = true;
                    usedDv += Math.Max(0.0, maxAccel) * thr * Math.Max(0.0, (double)Time.deltaTime);
                }

                if (CanUpdateDetailText())
                {
                    CurrentDetailText = burnNoseErr > 5.0
                        ? $"SOI Pe Trim [{bodyName}] | Align:{burnNoseErr:0.#}° | dV:{remDv:0.0}m/s"
                        : $"SOI Pe Trim [{bodyName}] | Pe:{FormatAltShort(livePe)}->{FormatAltShort(targetPe)} | dV:{remDv:0.0}m/s";
                }

                yield return null;
            }

            rocket = GetControlledRocket();
            SetRocketThrottle(rocket, 0f);
            currentSteering = SteeringMode.Manual;
            ManageAutoLandEntryRcs(rocket, 0f, false, false);
            DropRailsWarpOnly(WorldTime.main);
            Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim End: body={bodyName} | endPe={livePe:0}m | targetPe={targetPe:0}m | dvUsed={usedDv:0.#}m/s");
        }
    }
}
