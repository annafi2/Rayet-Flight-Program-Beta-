using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using SFS.UI;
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

        void ResetTransferTimewarpTo1x()
        {
            WorldTime wt = WorldTime.main;
            if (wt != null && (transferAutoPhysWarpActive || !wt.realtimePhysics.Value || wt.timewarpSpeed > 1.01))
                SetInterplanetaryWarpState(wt, 1.0, realtime: true);
            transferAutoPhysWarpActive = false;
        }

        void ApplyTransferPhysicsWarp(Rocket rocket, bool allow3x, bool needPrecision1x)
        {
            WorldTime wt = WorldTime.main;
            if (wt == null || rocket == null || !IsPlayerFocusedRocket(rocket))
                return;

            if (needPrecision1x)
            {
                if (transferAutoPhysWarpActive || !wt.realtimePhysics.Value || wt.timewarpSpeed > 1.01)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                transferAutoPhysWarpActive = false;
                return;
            }

            if (allow3x)
            {
                if (!wt.realtimePhysics.Value || (!transferAutoPhysWarpActive && wt.timewarpSpeed < 1.1))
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
                    double bestDiff = double.MaxValue;
                    for (int rIdx = 1; rIdx <= railsCount; rIdx++)
                    {
                        try
                        {
                            double spdAtIdx = (double)worldTimeGetRailsSpeedMethod.Invoke(null, new object[] { rIdx });
                            if (IsFinite(spdAtIdx) && spdAtIdx >= 5.0)
                            {
                                double diff = Math.Abs(spdAtIdx - speed);
                                if (diff < bestDiff)
                                {
                                    bestDiff = diff;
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

                DualFlightTimewarpPatch.SyncRailsWarpIndex(wt, speed);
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
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, speed);
                    wt.SetState(speed, true, false);
                }
                else
                {
                    SyncInterplanetaryRailsIndex(wt, speed, out _);
                    wt.SetState(speed, false, false);
                }
            }
            catch { }
        }

        void StepInterplanetaryAutoWarp(Rocket rocket, Planet planet, double altSeaLevel, double timeToEventSec, bool allowSurfaceWarp, double dropToRealtimeSec = 6.0)
        {
            WorldTime wt = WorldTime.main;
            if (wt == null || rocket == null || !IsPlayerFocusedRocket(rocket))
                return;

            bool throttleOff = rocket.throttle == null || !rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value <= 0.005f;
            if (!throttleOff || timeToEventSec <= dropToRealtimeSec)
            {
                if (transferAutoPhysWarpActive || !wt.realtimePhysics.Value || wt.timewarpSpeed > 1.01)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                transferAutoPhysWarpActive = false;
                return;
            }

            bool clamp3x = FlightComputerManager.ShouldClampTimewarpToPhysics3x() ||
                           FlightComputerManager.AnyOtherComputerNeedsRealtime(this);
            bool onSurfaceNow = IsRocketOnSurface(rocket);
            double safeOrbAlt = InterplanetaryMath.GetSafeOrbitalTimewarpAlt(planet);
            bool safeForRails = (allowSurfaceWarp && onSurfaceNow) || altSeaLevel > safeOrbAlt;

            if (!safeForRails)
            {
                if (transferAutoPhysWarpActive || !wt.realtimePhysics.Value || wt.timewarpSpeed > 1.01)
                    SetInterplanetaryWarpState(wt, 1.0, realtime: true);
                transferAutoPhysWarpActive = false;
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

            if (timeToEventSec > 60.0)
            {
                double maxGameWarp = WorldTime.MaxTimewarpSpeed;
                double maxRailsCap = Math.Max(25000000.0, IsFinite(maxGameWarp) ? maxGameWarp : 25000000.0);
                double desiredWarp = timeToEventSec / 2.5;
                double dtFrame = Math.Max(0.016, Math.Min(0.06, (double)Time.unscaledDeltaTime));
                double safeMax = (timeToEventSec - 45.0) / (dtFrame * 3.0);
                double targetRails = Math.Min(maxRailsCap, Math.Min(desiredWarp, Math.Max(1.0, safeMax)));

                if (targetRails >= 5.0 && (!wt.realtimePhysics.Value || WorldTime.CanTimewarp(false, false, out _) || onSurfaceNow))
                {
                    transferAutoPhysWarpActive = false;
                    if (wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - targetRails) > Math.Max(1.0, targetRails * 0.08))
                        SetInterplanetaryWarpState(wt, targetRails, realtime: false);
                    return;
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
                    if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
                        yield return StartCoroutine(DropTimewarpOnceAndYield());

                    SafeMsgLog(Localization.T(
                        $"Launch Window terbuka! -> {targetLabel} (dV ~{win.EstEjectionDvMs:0} m/s)",
                        $"Launch Window OPEN! -> {targetLabel} (dV ~{win.EstEjectionDvMs:0} m/s)"));
                    yield break;
                }

                double waitRem = Math.Max(0.0, win.TimeToWindowSec - effLead);
                StepInterplanetaryAutoWarp(rocket, curPlanet, alt, waitRem, allowSurfaceWarp: onSurfaceNow, dropToRealtimeSec: 1.5);

                if (CanUpdateDetailText())
                {
                    string clampTag = FlightComputerManager.ShouldClampTimewarpToPhysics3x() ? " [Wait3x]" : "";
                    CurrentDetailText = $"Wait Window [{targetLabel}]{clampTag} | Phase:{curDeg:0.#}°/{idealDeg:0.#}° | T-{InterplanetaryMath.FormatDuration(waitRem)}";
                }

                yield return null;
            }
        }

        IEnumerator ExecuteCaptureOrbit(float targetOrbitAltMeters)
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

            double captureTargetAlt = 0.0;
            string bodyName = "Body";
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
                    out _, out double pRad, out double alt, out double vr, out _, out double mu, out double ap, out double pe, out bool hasAtmo, out double atmoH))
                {
                    yield return null;
                    continue;
                }

                bodyName = InterplanetaryMath.GetBodyDisplayName(planet);
                double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(planet);
                double peSafetyFloor = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(planet);
                captureTargetAlt = targetOrbitAltMeters > 100f
                    ? Math.Max((double)targetOrbitAltMeters, peSafetyFloor + 1000.0)
                    : idealLowAlt;
                double effectiveCaptureApTarget = Math.Max(captureTargetAlt, Math.Max(pe, alt) * 1.05 + 1500.0);
                double maxCapturedSoiAp = IsFinite(planet.SOI) && planet.SOI > pRad
                    ? (planet.SOI - pRad) * 0.75
                    : double.MaxValue;

                InterplanetaryMath.ComputeTimeToPeriapsis(pos, vel, mu, out double timeToPe, out double peRadius, out double vAtPe, out double energy);
                if (!loggedStart)
                {
                    loggedStart = true;
                    Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureStart: body={bodyName} | atmo={atmoH:0}m | alt={alt:0}m | Pe={pe:0}m | targetAlt={captureTargetAlt:0}m | peFloor={peSafetyFloor:0}m | tToPe={timeToPe:0.#}s | energy={energy:0.#}");
                }

                if (energy < 0.0 && !double.IsInfinity(ap) && ap < maxCapturedSoiAp &&
                    pe >= peSafetyFloor && ap <= effectiveCaptureApTarget)
                {
                    isPassiveOrbitWaiting = false;
                    isExecutingInterplanetary = false;
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    Debug.Log($"[SFSFlightProgram][Interplanetary] CaptureSkipped: already stable at {bodyName} (Ap={ap:0}m, Pe={pe:0}m)");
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

                if (vr >= 0.0 || timeToPe <= igniteLead)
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
                    StepInterplanetaryAutoWarp(rocket, planet, alt, Math.Max(0.0, timeToPe - alignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Capture Coast [{bodyName}] | Pe:{SfsReflectionHelper.FormatMeters(pe)} | T-Pe:{InterplanetaryMath.FormatDuration(timeToPe)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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

                double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(planet);
                double peSafetyFloor = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(planet);
                captureTargetAlt = targetOrbitAltMeters > 100f
                    ? Math.Max((double)targetOrbitAltMeters, peSafetyFloor + 1000.0)
                    : idealLowAlt;
                double effectiveCaptureApTarget = Math.Max(captureTargetAlt, Math.Max(pe, alt) * 1.05 + 1500.0);
                double maxCapturedSoiAp = IsFinite(planet.SOI) && planet.SOI > pRad
                    ? (planet.SOI - pRad) * 0.75
                    : double.MaxValue;

                InterplanetaryMath.ComputeTimeToPeriapsis(pos, vel, mu, out _, out double peR, out _, out double energy);
                double rGoalPe = Math.Max(pRad + peSafetyFloor, Math.Min(r, peR));
                double rGoalAp = pRad + Math.Max(effectiveCaptureApTarget, Math.Max(pe, alt));
                double aCap = 0.5 * (rGoalPe + rGoalAp);
                double vNowGoal = Math.Sqrt(Math.Max(0.0, mu * (2.0 / r - 1.0 / aCap)));
                double dvRem = Math.Max(0.0, vel.magnitude - vNowGoal);

                bool capturedDone = energy < 0.0 && !double.IsInfinity(ap) && ap < maxCapturedSoiAp &&
                                    ap <= effectiveCaptureApTarget;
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
                    yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters));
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
                    yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters));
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
                    StepInterplanetaryAutoWarp(rocket, curP, alt, Math.Max(0.0, win.TimeToWindowSec - alignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Transfer Window [{targetLabel}] | dV:{plannedBurnDv:0}m/s | T-{InterplanetaryMath.FormatDuration(win.TimeToWindowSec)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
                if (Time.unscaledTime >= nextSimCheckTime)
                {
                    nextSimCheckTime = Time.unscaledTime + 0.15f;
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
                double dvRemEst = Math.Max(0.0, goalSpeedEst - vel.magnitude);

                if (route.Kind == TransferRouteKind.ParentToMoon && hasLiveSim)
                {
                    if (liveEnc.EntersTargetSoi && liveEnc.PredictedTargetPeAlt >= peFloorAlt)
                    {
                        hadSafeEncounter = true;
                        if (liveEnc.PredictedTargetPeAlt <= desiredTargetAlt * 1.35 ||
                            liveEnc.PredictedTargetPeAlt < idealTargetAlt * 0.85)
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

                ApplyTransferPhysicsWarp(rocket, allow3x: dvRemEst > 25.0, needPrecision1x: dvRemEst <= 25.0);
                currentSteering = SteeringMode.Prograde;
                Vector2 axis = GetRocketThrustAxis(rocket);
                Vector2 proDir = vel.sqrMagnitude > 1.0 ? vel.ToVector2.normalized : axis;
                float proErr = Vector2.Angle(axis, proDir);
                ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 5f);

                float thr = 0f;
                if (proErr <= 22f)
                {
                    if (route.Kind == TransferRouteKind.ParentToMoon && hasLiveSim && liveEnc.EntersTargetSoi)
                        thr = 0.25f;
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
            double maxCoastWt = GetCurrentWorldTime() + Math.Max(3600.0, initWin.TransferTimeSec * 2.2);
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
                    if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
                    }
                    else if (route.Kind == TransferRouteKind.MoonToParent &&
                             InterplanetaryMath.SimulateMoonToParentEscape(curP, targetBody, pos, vel, nowWt, 0.0, out bool ex, out _, out double tEx) && ex)
                    {
                        lastValidTimeToSoi = tEx;
                    }
                }

                StepInterplanetaryAutoWarp(rocket, curP, alt, lastValidTimeToSoi, allowSurfaceWarp: false);

                if (CanUpdateDetailText())
                    CurrentDetailText = $"Coast -> {targetLabel} SOI | ETA:{InterplanetaryMath.FormatDuration(lastValidTimeToSoi)}";

                yield return null;
            }

            isPassiveOrbitWaiting = false;
            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
            yield return StartCoroutine(ExecuteCaptureOrbit(targetOrbitAltMeters));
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
                StepInterplanetaryAutoWarp(rocket, curP, alt, waitRem, allowSurfaceWarp: false, dropToRealtimeSec: 1.5);

                if (CanUpdateDetailText())
                {
                    CurrentDetailText = $"Porkchop Wait [{planetTargetName}] | dV:{porkchopSol.EstEjectionDvMs:0}m/s | T-{InterplanetaryMath.FormatDuration(waitRem)}";
                }

                yield return null;
            }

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
                double hRocket = pos.x * vel.y - pos.y * vel.x;
                double dirSign = Math.Abs(hRocket) > 100.0 ? (hRocket >= 0.0 ? 1.0 : -1.0) : -1.0;
                double omegaRocket = Math.Abs(hRocket) > 100.0
                    ? (hRocket / Math.Max(1.0, rCur * rCur))
                    : (dirSign * Math.Sqrt(curMu / Math.Max(1.0, rCur * rCur * rCur)));
                double rocketAngle = Math.Atan2(pos.y, pos.x);

                if (!hasEjPlan)
                {
                    ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double ejAccel0, out _, out double ejVe0, out _, out _, out _, out _);
                    porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                        curP, targetPlanet, commonParent, rCur, rCapTarg, nowWt);
                    if (!InterplanetaryMath.SolveDirectToSoiEjection(
                        route, rCur, vel.magnitude, dirSign, rocketAngle, nowWt, porkchopSol, desiredTargetAlt, out ejPlan, ejAccel0, ejVe0) || !ejPlan.Valid)
                    {
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] DirectToSoiPlan failed for {originName} -> {planetTargetName}");
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }
                    hasEjPlan = true;
                    nextFallbackRefresh = Time.unscaledTime + 15.0f;
                    Debug.Log($"[SFSFlightProgram][Interplanetary] DirectToSoiPlan: ejAng={ejPlan.EjectionPosAngleRad * 180.0 / Math.PI:0.#}° | asymp={ejPlan.AsymptoteAngleRad * 180.0 / Math.PI:0.#}° | dv={ejPlan.BurnDvMs:0.#}m/s | tToEj={ejPlan.TimeToEjectionSec:0.#}s | entersSoi={ejPlan.PredictedEncounter.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.PredictedTargetPeAlt)}");
                }

                double tToEj = InterplanetaryMath.ComputeTimeToAngleSec(rocketAngle, ejPlan.EjectionPosAngleRad, omegaRocket);

                if ((!refreshedNearEj && tToEj <= 120.0) ||
                    (!ejPlan.PredictedEncounter.EntersTargetSoi && tToEj > 45.0 && Time.unscaledTime >= nextFallbackRefresh))
                {
                    if (tToEj <= 120.0) refreshedNearEj = true;
                    nextFallbackRefresh = Time.unscaledTime + 15.0f;
                    ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double ejAccelRef, out _, out double ejVeRef, out _, out _, out _, out _);
                    porkchopSol = InterplanetaryMath.SolveOptimalInterplanetaryWindow(
                        curP, targetPlanet, commonParent, rCur, rCapTarg, nowWt);
                    if (InterplanetaryMath.SolveDirectToSoiEjection(
                        route, rCur, vel.magnitude, dirSign, rocketAngle, nowWt, porkchopSol, desiredTargetAlt, out DirectToSoiPlan refinedPlan, ejAccelRef, ejVeRef) && refinedPlan.Valid)
                    {
                        ejPlan = refinedPlan;
                        tToEj = InterplanetaryMath.ComputeTimeToAngleSec(rocketAngle, ejPlan.EjectionPosAngleRad, omegaRocket);
                        Debug.Log($"[SFSFlightProgram][Interplanetary] DirectToSoiPlanRefined: ejAng={ejPlan.EjectionPosAngleRad * 180.0 / Math.PI:0.#}° | dv={ejPlan.BurnDvMs:0.#}m/s | tToEj={tToEj:0.#}s | entersSoi={ejPlan.PredictedEncounter.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(ejPlan.PredictedEncounter.PredictedTargetPeAlt)}");
                    }
                }

                EstimateBurnDurationForDv(rocket, ejPlan.BurnDvMs, out double tBurn, out _, out _);
                double halfBurn = tBurn * 0.5;
                double igniteLead = halfBurn;
                double alignLead = halfBurn + 15.0;

                if (tToEj <= igniteLead)
                {
                    isPassiveOrbitWaiting = false;
                    break;
                }

                if (tToEj <= alignLead)
                {
                    isPassiveOrbitWaiting = false;
                    currentSteering = SteeringMode.Prograde;
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    float proErr = vel.sqrMagnitude > 1.0 ? Vector2.Angle(axis, vel.ToVector2.normalized) : 0f;
                    ManageAutoLandEntryRcs(rocket, proErr, true, proErr > 6f);
                    ApplyTransferPhysicsWarp(rocket, allow3x: proErr > 12f && tToEj > igniteLead + 4.0, needPrecision1x: proErr <= 12f || tToEj <= igniteLead + 4.0);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Ejection Align [{planetTargetName}] | T-{tToEj:0.#}s | dV:{ejPlan.BurnDvMs:0}m/s";
                }
                else
                {
                    isPassiveOrbitWaiting = true;
                    currentSteering = SteeringMode.Manual;
                    StepInterplanetaryAutoWarp(rocket, curP, alt, Math.Max(0.0, tToEj - alignLead), allowSurfaceWarp: false, dropToRealtimeSec: 1.5);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Wait Ejection Angle | dV:{ejPlan.BurnDvMs:0}m/s | T-{InterplanetaryMath.FormatDuration(tToEj)}";
                }

                yield return null;
            }

            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _) &&
                preBurnP == originBody)
            {
                double startSpeed = vel.magnitude;
                double targetEjSpeed = startSpeed + solvedDv;
                float nextEncSimTime = -999f;
                EncounterSolution liveEnc = default(EncounterSolution);
                bool hasLiveEnc = false;
                bool sawEntersSoi = false;
                double bestClosestSeen = double.MaxValue;
                bool hadClosestSample = false;
                double targetSoiR = (IsFinite(targetPlanet.SOI) && targetPlanet.SOI > targetPlanet.Radius) ? targetPlanet.SOI : targetPlanet.Radius * 12.0;

                Debug.Log($"[SFSFlightProgram][Interplanetary] EjectionBurnStart: target={planetTargetName} | dv={solvedDv:0.#}m/s | tgtSpeed={targetEjSpeed:0.#}m/s");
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
                        out _, out _, out _, out _, out _, out double curMu, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }

                    if (curP == commonParent || curP == targetPlanet || curP == finalTargetBody)
                        break;

                    double curSpd = vel.magnitude;
                    double dvRem = Math.Max(0.0, targetEjSpeed - curSpd);
                    double extraDv = curSpd - targetEjSpeed;
                    double nowWt = GetCurrentWorldTime();
                    double curEnergy = 0.5 * vel.sqrMagnitude - curMu / Math.Max(1.0, pos.magnitude);
                    double soiOrigin = IsFinite(curP.SOI) && curP.SOI > curP.Radius ? curP.SOI : curP.Radius * 12.0;
                    double estExitCheck = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin);
                    bool escapedOrigin = curEnergy > 0.0 && IsFinite(estExitCheck);
                    bool nearBullseye = dvRem <= 45.0 ||
                                        (escapedOrigin && hasLiveEnc && IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 2.5);

                    if ((escapedOrigin || curSpd >= startSpeed + solvedDv * 0.55) && Time.unscaledTime >= nextEncSimTime)
                    {
                        nextEncSimTime = Time.unscaledTime + (nearBullseye ? 0.04f : 0.10f);
                        hasLiveEnc = InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                            route, pos, vel, nowWt, 0.0, out liveEnc, tofHint);
                        if (hasLiveEnc)
                        {
                            if (liveEnc.EntersTargetSoi)
                                sawEntersSoi = true;
                            if (IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist < double.MaxValue * 0.5)
                            {
                                if (!hadClosestSample || liveEnc.ClosestApproachDist < bestClosestSeen)
                                    bestClosestSeen = liveEnc.ClosestApproachDist;
                                hadClosestSample = true;
                            }
                        }
                        nearBullseye = dvRem <= 45.0 ||
                                       (escapedOrigin && hasLiveEnc && IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 2.5);
                    }

                    bool stopBurn = false;
                    double cutoffMinPe = Math.Max(floorTargetAlt, idealTargetAlt * 0.5);
                    bool inGoodSoiBand = hasLiveEnc && liveEnc.EntersTargetSoi &&
                        liveEnc.PredictedTargetPeAlt >= cutoffMinPe &&
                        liveEnc.PredictedTargetPeAlt <= maxAcceptablePe;
                    double divergeTol = bestClosestSeen <= targetSoiR * 2.0
                        ? (bestClosestSeen * 1.015 + 100000.0)
                        : (bestClosestSeen * 1.04 + 250000.0);

                    if (escapedOrigin)
                    {
                        if (inGoodSoiBand)
                        {
                            stopBurn = true;
                        }
                        else if (sawEntersSoi && (!hasLiveEnc || !liveEnc.EntersTargetSoi))
                        {
                            stopBurn = true;
                        }
                        else if (hadClosestSample && hasLiveEnc &&
                                 liveEnc.ClosestApproachDist > divergeTol)
                        {
                            stopBurn = true;
                        }
                        else if (curSpd >= targetEjSpeed + 25.0)
                        {
                            stopBurn = true;
                        }
                        else if (curSpd >= targetEjSpeed - 0.25 && !hasLiveEnc && extraDv >= 0.0)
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
                        Debug.Log($"[SFSFlightProgram][Interplanetary] EjectionBurnEnd: escaped={escapedOrigin} | entersSoi={liveEnc.EntersTargetSoi} | closest={InterplanetaryMath.FormatDistanceMeters(liveEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestClosestSeen)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveEnc.PredictedTargetPeAlt)} | fuel={totalFuel:0.#}%");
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
                            if (curSpd < targetEjSpeed)
                                thr = Mathf.Clamp((float)(dvRem / Math.Max(12.0, maxEjAccel * 1.6)), 0.03f, 1.0f);
                            else
                                thr = 0.06f;

                            if (hasLiveEnc && IsFinite(liveEnc.ClosestApproachDist) && liveEnc.ClosestApproachDist <= targetSoiR * 1.4)
                                thr = Math.Min(thr, 0.18f);
                            if (hasLiveEnc && liveEnc.EntersTargetSoi && liveEnc.PredictedTargetPeAlt > maxAcceptablePe)
                                thr = Math.Min(thr, 0.12f);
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
                        if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
                            yield return StartCoroutine(DropTimewarpOnceAndYield());

                        string failReason = !IsFinite(remSoi) ? "Not escaping SOI" : (stuckRealTimer >= 180.0f ? "Stuck in real-time" : "WorldTime limit exceeded");
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] OriginSoiExit Aborted at {curP?.codeName}: {failReason} | alt={alt:0}m");
                        SafeMsgLog(Localization.T(
                            $"Keluar SOI {originName} dibatalkan ({failReason})!",
                            $"{originName} SOI exit aborted ({failReason})!"));
                        yield break;
                    }

                    lastExitEst = remSoi;
                    StepInterplanetaryAutoWarp(rocket, curP, alt, lastExitEst, allowSurfaceWarp: false);
                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Exiting {originName} SOI | T-{InterplanetaryMath.FormatDuration(lastExitEst)}";

                    yield return null;
                }
            }

            isPassiveOrbitWaiting = false;
            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingInterplanetary = false;
                    yield break;
                }
            }

            yield return new WaitForSeconds(0.5f);
            if (HasRunBeenInvalidated(runGen, ref lastWt))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            rocket = GetControlledRocket();
            if (rocket == null || !GetInterplanetaryState(rocket, out Planet postExitP, out pos, out vel,
                out _, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
            {
                isExecutingInterplanetary = false;
                yield break;
            }

            bool skipHelioStage = false;
            if (postExitP == targetPlanet || postExitP == finalTargetBody)
            {
                skipHelioStage = true;
            }
            else if (postExitP != commonParent)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Expected {InterplanetaryMath.GetBodyDisplayName(commonParent)} SOI after OriginSoiExit, got {InterplanetaryMath.GetBodyDisplayName(postExitP)}. Aborting!");
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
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

                double mccMinSafePe = Math.Max(floorTargetAlt, idealTargetAlt * 0.70);
                double mccMaxOkPe = Math.Max(maxAcceptablePe,
                    (IsFinite(targetPlanet.SOI) && targetPlanet.SOI > targetPlanet.Radius) ? targetPlanet.SOI * 0.45 : maxAcceptablePe);
                int mccCount = 0;
                bool mcc2Executed = false;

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
                        if (HasRunBeenInvalidated(runGen, ref lastWt))
                        {
                            isExecutingInterplanetary = false;
                            isPassiveOrbitWaiting = false;
                            ResetTransferTimewarpTo1x();
                            yield break;
                        }
                    }
                }

                double initialRemainingSoiSec = helioMaxCoastSec * 0.5;
                bool seededInitialSoiTime = false;
                float nextHelioCheck = -999f;
                float nextCoastLogTime = -999f;
                double estTimeToTargetSoi = baseTof;
                double targetSoiCoast = (IsFinite(targetPlanet.SOI) && targetPlanet.SOI > targetPlanet.Radius) ? targetPlanet.SOI : targetPlanet.Radius * 12.0;
                double mcc2MinPe = Math.Max(floorTargetAlt, idealTargetAlt * 0.60);
                double minDistSeen = double.MaxValue;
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
                        out _, out _, out alt, out _, out _, out _, out _, out _, out _, out _))
                    {
                        yield return null;
                        continue;
                    }

                    if (curP == targetPlanet || curP == finalTargetBody)
                        break;

                    if (curP != commonParent)
                    {
                        Debug.LogWarning($"[SFSFlightProgram][Interplanetary] HelioCoastUnexpectedSoi: {InterplanetaryMath.GetBodyDisplayName(curP)}");
                        isPassiveOrbitWaiting = false;
                        isExecutingInterplanetary = false;
                        ResetTransferTimewarpTo1x();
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
                        ResetTransferTimewarpTo1x();
                        yield break;
                    }

                    double distToTarget = double.MaxValue;
                    if (InterplanetaryMath.TryGetBodyStateAtTime(targetPlanet, nowWt, out Double2 targHelioPos, out _))
                    {
                        distToTarget = (pos - targHelioPos).magnitude;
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

                            if (!hEnc.EntersTargetSoi &&
                                hEnc.TimeToSoiOrClosestSec <= 60.0 &&
                                IsFinite(minDistSeen) && minDistSeen < double.MaxValue * 0.5 &&
                                IsFinite(distToTarget) &&
                                distToTarget > minDistSeen * 1.01 + targetSoiCoast * 0.1)
                            {
                                isPassiveOrbitWaiting = false;
                                isExecutingInterplanetary = false;
                                ResetTransferTimewarpTo1x();
                                if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
                                    yield return StartCoroutine(DropTimewarpOnceAndYield());
                                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Melewati jarak terdekat ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}) tanpa masuk SOI {planetTargetName} — Transfer dihentikan!");
                                SafeMsgLog(Localization.T(
                                    $"Melewati jarak terdekat ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}) tanpa masuk SOI {planetTargetName} — Transfer dihentikan!",
                                    $"Passed closest approach ({InterplanetaryMath.FormatDistanceMeters(minDistSeen)}) without entering {planetTargetName} SOI — Transfer aborted!"));
                                yield break;
                            }

                            bool needDeferredMcc1 = mccCount == 0 && seededInitialSoiTime &&
                                estTimeToTargetSoi <= initialRemainingSoiSec * 0.55 &&
                                estTimeToTargetSoi > 300.0 &&
                                (!hEnc.EntersTargetSoi || hEnc.PredictedTargetPeAlt < mccMinSafePe || hEnc.PredictedTargetPeAlt > mccMaxOkPe);
                            bool needSafetyMcc2 = mccCount >= 1 && !mcc2Executed && seededInitialSoiTime &&
                                estTimeToTargetSoi <= initialRemainingSoiSec * 0.45 &&
                                estTimeToTargetSoi > 300.0 &&
                                (!hEnc.EntersTargetSoi || hEnc.PredictedTargetPeAlt < mcc2MinPe);

                            if (needDeferredMcc1 || needSafetyMcc2)
                            {
                                string mccLabel = needDeferredMcc1 ? "MCC#1" : "MCC#2";
                                if (needDeferredMcc1) mccCount = 1;
                                else { mccCount = 2; mcc2Executed = true; }
                                isPassiveOrbitWaiting = false;
                                yield return StartCoroutine(ExecuteMidCourseCorrectionBurn(curP, targetPlanet, desiredTargetAlt, Math.Max(120000.0, maxHelioCoastWt - nowWt), mccLabel));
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

                    StepInterplanetaryAutoWarp(rocket, curP, alt, estTimeToTargetSoi, allowSurfaceWarp: false);

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Interplanetary Coast -> {planetTargetName} | ETA:{InterplanetaryMath.FormatDuration(estTimeToTargetSoi)}";

                    yield return null;
                }

                isPassiveOrbitWaiting = false;
                if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
                yield break;
            }

            if (capBody != targetPlanet && capBody != finalTargetBody)
            {
                Debug.LogWarning($"[SFSFlightProgram][Interplanetary] Stage6 Guard Aborted: expected target SOI {planetTargetName}, got {InterplanetaryMath.GetBodyDisplayName(capBody)}!");
                SafeMsgLog(Localization.T(
                    $"Capture dibatalkan: roket tidak berada di SOI {planetTargetName}!",
                    $"Capture aborted: rocket is not inside {planetTargetName} SOI!"));
                isExecutingInterplanetary = false;
                isPassiveOrbitWaiting = false;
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

            yield return StartCoroutine(ExecuteCaptureOrbit(capAlt));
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
            if (curP != route.OriginBody) yield break;

            double soiOrigin = IsFinite(curP.SOI) && curP.SOI > curP.Radius ? curP.SOI : curP.Radius * 12.0;
            if (alt >= soiOrigin * 0.35) yield break;

            double estExitSec = InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin);
            if (!IsFinite(estExitSec)) yield break;

            double idealLowAlt = InterplanetaryMath.GetIdealLowCaptureAlt(route.TargetAncestor);
            double floorAlt = InterplanetaryMath.GetPlanetCaptureSafetyFloorAlt(route.TargetAncestor);
            double minSafePe = Math.Max(floorAlt, idealLowAlt * 0.85);

            double budget = Math.Min(maxBudgetDvMs, 95.0);
            EstimateBurnDurationForDv(rocket, budget, out _, out double availDv, out _);
            if (!double.IsInfinity(availDv))
                budget = Math.Min(budget, Math.Max(10.0, availDv * 0.50));
            if (budget < 0.8) yield break;

            double nowWt = GetCurrentWorldTime();
            bool baseOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                route, pos, vel, nowWt, Double2.zero, out EncounterSolution baseEnc, tofHint);

            if (baseOk && baseEnc.EntersTargetSoi &&
                baseEnc.PredictedTargetPeAlt >= minSafePe &&
                baseEnc.PredictedTargetPeAlt <= maxAcceptablePe)
            {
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
                    StepInterplanetaryAutoWarp(rocket, curP, alt, tToTrimAlt, allowSurfaceWarp: false, dropToRealtimeSec: 2.0);
                    if (CanUpdateDetailText())
                        CurrentDetailText = $"In-SOI Trim Coast | Alt:{FormatAltShort(alt)}/{FormatAltShort(trimWaitAlt)}";
                    yield return null;
                }

                isPassiveOrbitWaiting = false;
                if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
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
                    yield break;
                }

                nowWt = GetCurrentWorldTime();
                baseOk = InterplanetaryMath.SimulateInterplanetaryFromOriginSoiVec(
                    route, pos, vel, nowWt, Double2.zero, out baseEnc, tofHint);
                if (baseOk && baseEnc.EntersTargetSoi &&
                    baseEnc.PredictedTargetPeAlt >= minSafePe &&
                    baseEnc.PredictedTargetPeAlt <= maxAcceptablePe)
                {
                    yield break;
                }
            }

            if (!InterplanetaryMath.SolveOriginSoiTrim(
                route, pos, vel, nowWt, budget, desiredTargetAlt, tofHint,
                out Double2 trimDv, out EncounterSolution trimSol))
            {
                yield break;
            }

            double plannedDvMag = trimDv.magnitude;
            if (plannedDvMag < 0.8 || plannedDvMag > 95.0) yield break;
            if (!trimSol.EntersTargetSoi && baseOk && trimSol.ClosestApproachDist > baseEnc.ClosestApproachDist * 0.70)
                yield break;

            Double2 trimDirWorld = trimDv / plannedDvMag;
            string trimTargetName = route.TargetAncestor != null ? route.TargetAncestor.codeName : "Target";
            ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double initTrimNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Start: dv={plannedDvMag:0.0}m/s | target={trimTargetName} | noseErr={initTrimNoseErr:0.#}° | predEnters={trimSol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(trimSol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(trimSol.PredictedTargetPeAlt)}");

            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            float alignStart = Time.unscaledTime;
            bool trimAligned = false;
            double lastNoseErr = initTrimNoseErr;
            float lastCurPitch = 0f;
            float lastTgtPitch = 0f;
            while (Time.unscaledTime - alignStart < 45.0f)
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
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double noseErr);
                ManageAutoLandEntryRcs(rocket, (float)noseErr, true, noseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: noseErr > 12.0, needPrecision1x: noseErr <= 12.0);

                Vector2 localUpLog = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                Double2 liveNoseLog = GetRocketLiveNoseWorldDir(rocket);
                lastCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseLog.x, (float)liveNoseLog.y), localUpLog);
                lastTgtPitch = targetFixedPitch;
                lastNoseErr = noseErr;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"In-SOI Trim Align | dV:{plannedDvMag:0.0}m/s | Err:{noseErr:0.#}°";

                if (noseErr <= 5.5)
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
                yield break;
            }

            if (!InterplanetaryMath.SolveOriginSoiTrim(
                route, pos, vel, postWt, budget, desiredTargetAlt, tofHint,
                out Double2 refDv, out EncounterSolution refSol))
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                yield break;
            }

            double refMag = refDv.magnitude;
            bool improvesPost = refSol.EntersTargetSoi ||
                                !postBaseOk ||
                                refSol.ClosestApproachDist <= postBaseEnc.ClosestApproachDist * 0.70;
            if (refMag < 0.8 || refMag > 95.0 || !improvesPost)
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                yield break;
            }

            trimDv = refDv;
            trimSol = refSol;
            plannedDvMag = refMag;
            trimDirWorld = trimDv / plannedDvMag;
            Double2 liveNosePost = GetRocketLiveNoseWorldDir(rocket);
            double refAngleDiff = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Double2.Dot(liveNosePost, trimDirWorld)))) * (180.0 / Math.PI);
            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Refined: dv={plannedDvMag:0.0}m/s | angDiff={refAngleDiff:0.#}° | predEnters={trimSol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(trimSol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(trimSol.PredictedTargetPeAlt)}");

            if (refAngleDiff > 5.5)
            {
                float fineStart = Time.unscaledTime;
                bool fineAligned = false;
                while (Time.unscaledTime - fineStart < 10.0f)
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
                    ApplyTransferPhysicsWarp(rocket, allow3x: fineNoseErr > 12.0, needPrecision1x: fineNoseErr <= 12.0);

                    Vector2 localUpFine = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                    Double2 liveNoseFine = GetRocketLiveNoseWorldDir(rocket);
                    lastCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseFine.x, (float)liveNoseFine.y), localUpFine);
                    lastTgtPitch = targetFixedPitch;
                    lastNoseErr = fineNoseErr;

                    if (fineNoseErr <= 5.5)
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
            if (!InterplanetaryMath.VerifyOriginSoiBurnProbe(
                route, pos, velBurnStart, GetCurrentWorldTime(), liveNose, plannedDvMag, desiredTargetAlt, tofHint,
                out EncounterSolution zeroEnc, out EncounterSolution probeEnc))
            {
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] PreIgniteProbe FAILED (InSoiTrim): zeroClosest={zeroEnc.ClosestApproachDist:0} | probeClosest={probeEnc.ClosestApproachDist:0} | liveNose=({liveNose.x:0.###},{liveNose.y:0.###}) | planDir=({trimDirWorld.x:0.###},{trimDirWorld.y:0.###}) | noseErr={startNoseErr:0.#}°");
                yield break;
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim Ignite: noseErr={startNoseErr:0.#}° | dv={plannedDvMag:0.0}m/s | zeroClosest={InterplanetaryMath.FormatDistanceMeters(zeroEnc.ClosestApproachDist)} | probeClosest={InterplanetaryMath.FormatDistanceMeters(probeEnc.ClosestApproachDist)}");

            float nextSim = -999f;
            EncounterSolution liveTrimEnc = zeroEnc;
            bool sawTrimEntersSoi = zeroEnc.EntersTargetSoi;
            double bestTrimClosest = (IsFinite(zeroEnc.ClosestApproachDist) && zeroEnc.ClosestApproachDist < double.MaxValue * 0.5)
                ? zeroEnc.ClosestApproachDist
                : double.MaxValue;
            bool hadBestTrimClosest = bestTrimClosest < double.MaxValue * 0.5;

            Double2 gravDvAccum = Double2.zero;
            double cutoffTrimMinPe = Math.Max(floorAlt, idealLowAlt * 0.6);
            double minGuardDv = Math.Min(2.0, plannedDvMag * 0.15);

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

                if (Time.unscaledTime >= nextSim)
                {
                    nextSim = Time.unscaledTime + (dvRem <= 15.0 ? 0.05f : 0.10f);
                    if (InterplanetaryMath.SimulateInterplanetaryFromOriginSoi(
                        route, pos, vel, GetCurrentWorldTime(), 0.0, out liveTrimEnc, tofHint))
                    {
                        if (liveTrimEnc.EntersTargetSoi)
                            sawTrimEntersSoi = true;
                        if (IsFinite(liveTrimEnc.ClosestApproachDist) && liveTrimEnc.ClosestApproachDist < double.MaxValue * 0.5)
                        {
                            if (!hadBestTrimClosest || liveTrimEnc.ClosestApproachDist < bestTrimClosest)
                                bestTrimClosest = liveTrimEnc.ClosestApproachDist;
                            hadBestTrimClosest = true;
                        }
                    }
                }

                bool stillEscaping = IsFinite(InterplanetaryMath.ComputeTimeToReachRadius(pos, vel, curMu, soiOrigin));
                bool simGood = liveTrimEnc.EntersTargetSoi &&
                               liveTrimEnc.PredictedTargetPeAlt >= cutoffTrimMinPe &&
                               liveTrimEnc.PredictedTargetPeAlt <= maxAcceptablePe;
                bool pastMinBurn = appliedDv >= minGuardDv;
                bool overshotOutOfSoi = pastMinBurn && sawTrimEntersSoi && !liveTrimEnc.EntersTargetSoi;
                bool divergingClosest = pastMinBurn && hadBestTrimClosest &&
                                        IsFinite(liveTrimEnc.ClosestApproachDist) &&
                                        liveTrimEnc.ClosestApproachDist > bestTrimClosest * 1.03 + 150000.0;

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxTrimAccel, out _, out _, out _, out _, out int activeEng, out _);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                if (appliedDv >= plannedDvMag || dvRem <= 0.25 || simGood || overshotOutOfSoi || divergingClosest || !stillEscaping || activeEng == 0 || totalFuel <= 0.05f)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] InSoiTrim End: appliedDv={appliedDv:0.0}/{plannedDvMag:0.0}m/s | entersSoi={liveTrimEnc.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(liveTrimEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestTrimClosest)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveTrimEnc.PredictedTargetPeAlt)} | escaping={stillEscaping} | fuel={totalFuel:0.#}%");
                    yield break;
                }

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, trimDirWorld, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: dvRem > 25.0, needPrecision1x: dvRem <= 25.0);

                float thr = 0f;
                if (burnNoseErr <= 6.0)
                {
                    thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxTrimAccel * 1.5)), 0.025f, 0.45f);
                    if (liveTrimEnc.EntersTargetSoi && liveTrimEnc.PredictedTargetPeAlt > maxAcceptablePe)
                        thr = Math.Min(thr, 0.12f);
                }
                SetRocketThrottle(rocket, thr);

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
            double minSafePe = Math.Max(floorAlt, idealLowAlt * 0.70);
            double soiLimit = (IsFinite(targetBody.SOI) && targetBody.SOI > targetBody.Radius) ? targetBody.SOI * 0.45 : double.MaxValue;
            double maxAcceptablePe = Math.Max(InterplanetaryMath.GetMaxAcceptableTargetPeAlt(targetBody, desiredTargetAlt), soiLimit);

            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            if (!GetInterplanetaryState(rocket, out Planet curP, out Double2 pos, out Double2 vel,
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
            {
                yield break;
            }
            if (curP != commonParent) yield break;

            double vCircApprox = Math.Max(100.0, vel.magnitude);
            double budget = Math.Max(180.0, Math.Min(1200.0, 0.25 * vCircApprox));
            EstimateBurnDurationForDv(rocket, budget, out _, out double availMccDv, out _);
            if (!double.IsInfinity(availMccDv))
                budget = Math.Min(budget, Math.Max(20.0, availMccDv * 0.65));

            double nowWt = GetCurrentWorldTime();
            if (!InterplanetaryMath.SolveMidCourseCorrection(
                commonParent, targetBody, pos, vel, nowWt, budget, desiredTargetAlt, maxDurationSec,
                out Double2 mccDv, out EncounterSolution sol))
            {
                yield break;
            }

            double reqDv = mccDv.magnitude;
            if (reqDv < 0.8)
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Skipped: already on encounter (enters={sol.EntersTargetSoi}, predClosest={InterplanetaryMath.FormatDistanceMeters(sol.ClosestApproachDist)}, predPe={InterplanetaryMath.FormatDistanceMeters(sol.PredictedTargetPeAlt)})");
                yield break;
            }

            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            rocket = GetControlledRocket();
            if (rocket == null) yield break;

            Double2 mccDirWorld = mccDv / reqDv;
            ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double initNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Start: dv={reqDv:0.0}m/s | target={InterplanetaryMath.GetBodyDisplayName(targetBody)} | noseErr={initNoseErr:0.#}° | predEnters={sol.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(sol.ClosestApproachDist)} | predPe={InterplanetaryMath.FormatDistanceMeters(sol.PredictedTargetPeAlt)}");

            float alignStart = Time.unscaledTime;
            bool mccAligned = false;
            double lastMccNoseErr = initNoseErr;
            float lastMccCurPitch = 0f;
            float lastMccTgtPitch = 0f;
            while (Time.unscaledTime - alignStart < 45.0f)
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
                if (curP != commonParent) { ResetTransferTimewarpTo1x(); yield break; }

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double noseErr);
                ManageAutoLandEntryRcs(rocket, (float)noseErr, true, noseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: noseErr > 12.0, needPrecision1x: noseErr <= 12.0);

                Vector2 localUpLog = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                Double2 liveNoseLog = GetRocketLiveNoseWorldDir(rocket);
                lastMccCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseLog.x, (float)liveNoseLog.y), localUpLog);
                lastMccTgtPitch = targetFixedPitch;
                lastMccNoseErr = noseErr;

                if (CanUpdateDetailText())
                    CurrentDetailText = $"{mccTag} Align | dV:{reqDv:0.0}m/s | Err:{noseErr:0.#}°";

                if (noseErr <= 5.5)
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
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _) ||
                curP != commonParent)
            {
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                yield break;
            }

            if (InterplanetaryMath.SolveMidCourseCorrection(
                commonParent, targetBody, pos, vel, GetCurrentWorldTime(), budget, desiredTargetAlt, maxDurationSec,
                out Double2 refMccDv, out EncounterSolution refSol))
            {
                double refMccMag = refMccDv.magnitude;
                if (refMccMag < 0.8)
                {
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Skipped post-slew: dV={refMccMag:0.0}m/s");
                    yield break;
                }

                mccDv = refMccDv;
                sol = refSol;
                reqDv = refMccMag;
                mccDirWorld = mccDv / reqDv;
            }

            Double2 liveNosePost = GetRocketLiveNoseWorldDir(rocket);
            double refAngleDiff = Math.Acos(Math.Max(-1.0, Math.Min(1.0, Double2.Dot(liveNosePost, mccDirWorld)))) * (180.0 / Math.PI);
            if (refAngleDiff > 5.5)
            {
                float fineStart = Time.unscaledTime;
                bool fineAligned = false;
                while (Time.unscaledTime - fineStart < 10.0f)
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
                    if (curP != commonParent) { ResetTransferTimewarpTo1x(); yield break; }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double fineNoseErr);
                    ManageAutoLandEntryRcs(rocket, (float)fineNoseErr, true, fineNoseErr > 3.0);
                    ApplyTransferPhysicsWarp(rocket, allow3x: fineNoseErr > 12.0, needPrecision1x: fineNoseErr <= 12.0);

                    Vector2 localUpFine = pos.sqrMagnitude > 1.0 ? pos.normalized.ToVector2 : Vector2.up;
                    Double2 liveNoseFine = GetRocketLiveNoseWorldDir(rocket);
                    lastMccCurPitch = Vector2.SignedAngle(new Vector2((float)liveNoseFine.x, (float)liveNoseFine.y), localUpFine);
                    lastMccTgtPitch = targetFixedPitch;
                    lastMccNoseErr = fineNoseErr;

                    if (fineNoseErr <= 5.5)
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
                out _, out _, out _, out _, out _, out _, out _, out _, out _, out _) ||
                curP != commonParent)
            {
                ResetTransferTimewarpTo1x();
                yield break;
            }

            Double2 liveNose = GetRocketLiveNoseWorldDir(rocket);
            ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double startNoseErr);
            if (!InterplanetaryMath.VerifyHelioBurnProbe(
                commonParent, targetBody, pos, velBurnStart, GetCurrentWorldTime(), liveNose, reqDv, desiredTargetAlt, maxDurationSec,
                out EncounterSolution zeroEnc, out EncounterSolution probeEnc))
            {
                SetRocketThrottle(rocket, 0f);
                currentSteering = SteeringMode.Manual;
                ManageAutoLandEntryRcs(rocket, 0f, false, false);
                ResetTransferTimewarpTo1x();
                Debug.Log($"[SFSFlightProgram][Interplanetary] PreIgniteProbe FAILED ({mccTag}): zeroClosest={zeroEnc.ClosestApproachDist:0} | probeClosest={probeEnc.ClosestApproachDist:0} | liveNose=({liveNose.x:0.###},{liveNose.y:0.###}) | planDir=({mccDirWorld.x:0.###},{mccDirWorld.y:0.###}) | noseErr={startNoseErr:0.#}°");
                yield break;
            }

            Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} Ignite: noseErr={startNoseErr:0.#}° | dv={reqDv:0.0}m/s | zeroClosest={InterplanetaryMath.FormatDistanceMeters(zeroEnc.ClosestApproachDist)} | probeClosest={InterplanetaryMath.FormatDistanceMeters(probeEnc.ClosestApproachDist)}");

            float nextSim = -999f;
            EncounterSolution liveMccEnc = zeroEnc;
            bool sawMccEntersSoi = zeroEnc.EntersTargetSoi;
            double bestMccClosest = (IsFinite(zeroEnc.ClosestApproachDist) && zeroEnc.ClosestApproachDist < double.MaxValue * 0.5)
                ? zeroEnc.ClosestApproachDist
                : double.MaxValue;
            bool hadBestMccClosest = bestMccClosest < double.MaxValue * 0.5;
            double minGuardDv = Math.Min(2.0, reqDv * 0.15);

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
                    out _, out _, out _, out _, out _, out _, out _, out _, out _, out _))
                {
                    yield return null;
                    continue;
                }

                if (curP != commonParent)
                {
                    ResetTransferTimewarpTo1x();
                    yield break;
                }

                double dvApplied = Math.Max(0.0, Double2.Dot(vel - velBurnStart, mccDirWorld));
                double dvRem = Math.Max(0.0, reqDv - dvApplied);

                if (Time.unscaledTime >= nextSim)
                {
                    nextSim = Time.unscaledTime + (dvRem <= 20.0 ? 0.05f : 0.10f);
                    if (InterplanetaryMath.SimulateHeliocentricEncounter(
                        commonParent, targetBody, pos, vel, GetCurrentWorldTime(), Double2.zero, maxDurationSec, out liveMccEnc))
                    {
                        if (liveMccEnc.EntersTargetSoi)
                            sawMccEntersSoi = true;
                        if (IsFinite(liveMccEnc.ClosestApproachDist) && liveMccEnc.ClosestApproachDist < double.MaxValue * 0.5)
                        {
                            if (!hadBestMccClosest || liveMccEnc.ClosestApproachDist < bestMccClosest)
                                bestMccClosest = liveMccEnc.ClosestApproachDist;
                            hadBestMccClosest = true;
                        }
                    }
                }

                bool passSimGood = liveMccEnc.EntersTargetSoi &&
                                   liveMccEnc.PredictedTargetPeAlt >= minSafePe &&
                                   liveMccEnc.PredictedTargetPeAlt <= maxAcceptablePe;
                bool pastMinBurn = dvApplied >= minGuardDv;
                bool overshotSoi = pastMinBurn && sawMccEntersSoi && !liveMccEnc.EntersTargetSoi;
                bool diverging = pastMinBurn && hadBestMccClosest &&
                                 IsFinite(liveMccEnc.ClosestApproachDist) &&
                                 liveMccEnc.ClosestApproachDist > bestMccClosest * 1.03 + 150000.0;

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxMccAccel, out _, out _, out _, out _, out int activeEng, out _);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                if (dvApplied >= reqDv || dvRem <= 0.25 || passSimGood || overshotSoi || diverging || activeEng == 0 || totalFuel <= 0.05f)
                {
                    SetRocketThrottle(rocket, 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(rocket, 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    Debug.Log($"[SFSFlightProgram][Interplanetary] {mccTag} End: appliedDv={dvApplied:0.0}/{reqDv:0.0}m/s | entersSoi={liveMccEnc.EntersTargetSoi} | predClosest={InterplanetaryMath.FormatDistanceMeters(liveMccEnc.ClosestApproachDist)} | bestClosest={InterplanetaryMath.FormatDistanceMeters(bestMccClosest)} | predPe={InterplanetaryMath.FormatDistanceMeters(liveMccEnc.PredictedTargetPeAlt)} | fuel={totalFuel:0.#}%");
                    yield break;
                }

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, mccDirWorld, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: dvRem > 25.0, needPrecision1x: dvRem <= 25.0);

                float thr = 0f;
                if (burnNoseErr <= 6.0)
                {
                    thr = Mathf.Clamp((float)(dvRem / Math.Max(10.0, maxMccAccel * 1.5)), 0.025f, 0.45f);
                    if (liveMccEnc.EntersTargetSoi && liveMccEnc.PredictedTargetPeAlt > maxAcceptablePe)
                        thr = Math.Min(thr, 0.10f);
                }
                SetRocketThrottle(rocket, thr);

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
                out _, out double pRad, out double alt, out double vr, out _, out double mu, out _, out _, out bool hasAtmo, out double atmoH))
            {
                yield break;
            }

            if (curP != targetBody)
                yield break;

            string bodyName = InterplanetaryMath.GetBodyDisplayName(targetBody);
            double maxTerrain = InterplanetaryMath.GetMaxTerrainHeight(targetBody);
            bool hasSigAtmo = hasAtmo && atmoH > 100.0;
            double peFloor = hasSigAtmo
                ? Math.Max(atmoH + 4000.0, maxTerrain + 2500.0)
                : Math.Max(3000.0, maxTerrain + 2500.0);

            double fallbackLow = InterplanetaryMath.GetIdealLowCaptureAlt(targetBody);
            double targetPe = Math.Max(desiredLowAlt > 100.0 ? desiredLowAlt : fallbackLow, peFloor + 1000.0);
            double peMin = peFloor;
            double peMax = Math.Max(targetPe * 1.55, targetPe + 12000.0);

            if (!InterplanetaryMath.TryComputePeTrimBurnDirection(
                pos, vel, mu, pRad, targetPe, out Double2 burnDir, out double startPe, out double estDv))
            {
                yield break;
            }

            if (vr >= -5.0 || alt < targetPe * 2.2 || (startPe >= peMin && startPe <= peMax))
            {
                Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Skipped: body={bodyName} | alt={alt:0}m | vr={vr:0.#}m/s | startPe={startPe:0}m | band=[{peMin:0}, {peMax:0}]m");
                yield break;
            }

            isPassiveOrbitWaiting = false;
            if (IsOnRailsTimewarp() || (WorldTime.main != null && WorldTime.main.timewarpSpeed > 1.01))
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    yield break;
                }
            }

            ComputeFixedPitchForWorldDir(rocket, pos, burnDir, out double startNoseErr);
            Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim Start: body={bodyName} | alt={alt:0}m | noseErr={startNoseErr:0.#}° | startPe={startPe:0}m | targetPe={targetPe:0}m | estDv={estDv:0.#}m/s");

            double usedDv = 0.0;
            float elapsed = 0f;
            double livePe = startPe;

            while (usedDv <= 150.0 && elapsed <= 60.0f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    SetRocketThrottle(GetControlledRocket(), 0f);
                    currentSteering = SteeringMode.Manual;
                    ManageAutoLandEntryRcs(GetControlledRocket(), 0f, false, false);
                    ResetTransferTimewarpTo1x();
                    yield break;
                }

                elapsed += Time.unscaledDeltaTime;
                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    SetRocketThrottle(null, 0f);
                    currentSteering = SteeringMode.Manual;
                    ResetTransferTimewarpTo1x();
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

                if (!InterplanetaryMath.TryComputePeTrimBurnDirection(
                    pos, vel, mu, pRad, targetPe, out burnDir, out livePe, out double remDv))
                {
                    break;
                }

                double doneLow = Math.Max(peFloor, targetPe * 0.88);
                double doneHigh = Math.Max(targetPe * 1.15, targetPe + 3500.0);
                if (livePe >= doneLow && livePe <= doneHigh)
                    break;

                EstimateBurnDurationForDv(rocket, 5.0, out _, out _, out int activeEng);
                float totalFuel = GetRocketFuelPercent(rocket, false);
                if (activeEng == 0 || totalFuel <= 0.05f)
                    break;

                ComputeActiveEnginePhysics(rocket, GetRocketThrustAxis(rocket), out _, out double maxAccel, out _, out _, out _, out _, out _, out _);

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, pos, burnDir, out double burnNoseErr);
                ManageAutoLandEntryRcs(rocket, (float)burnNoseErr, true, burnNoseErr > 3.0);
                ApplyTransferPhysicsWarp(rocket, allow3x: remDv > 25.0 || burnNoseErr > 12.0, needPrecision1x: remDv <= 25.0 && burnNoseErr <= 12.0);

                float thr = 0f;
                if (burnNoseErr <= 6.0)
                {
                    thr = Mathf.Clamp((float)(remDv / Math.Max(12.0, maxAccel * 1.5)), 0.025f, 0.45f);
                    double absErr = Math.Abs(livePe - targetPe);
                    double taperSpan = Math.Max(12000.0, targetPe * 0.45);
                    if (absErr < taperSpan)
                    {
                        float fineCap = Mathf.Clamp((float)(absErr / taperSpan) * 0.30f, 0.025f, 0.30f);
                        thr = Math.Min(thr, fineCap);
                    }
                    usedDv += Math.Max(0.0, maxAccel) * thr * Math.Max(0.0, (double)Time.deltaTime);
                }

                SetRocketThrottle(rocket, thr);

                if (CanUpdateDetailText())
                    CurrentDetailText = $"SOI Pe Trim [{bodyName}] | Pe:{FormatAltShort(livePe)} -> {FormatAltShort(targetPe)}";

                yield return null;
            }

            rocket = GetControlledRocket();
            SetRocketThrottle(rocket, 0f);
            currentSteering = SteeringMode.Manual;
            ManageAutoLandEntryRcs(rocket, 0f, false, false);
            ResetTransferTimewarpTo1x();
            Debug.Log($"[SFSFlightProgram][Interplanetary] SoiEdgePeTrim End: body={bodyName} | endPe={livePe:0}m | targetPe={targetPe:0}m | dvUsed={usedDv:0.#}m/s");
        }
    }
}
