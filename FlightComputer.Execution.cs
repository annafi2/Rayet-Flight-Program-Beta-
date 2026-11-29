using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using SFS.UI;
using SFS.World;
using UnityEngine;

namespace SFSFlightProgram
{
    public partial class FlightComputer : MonoBehaviour
    {
        IEnumerator ExecuteProgram()
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            float waitElapsed = 0f;
            bool loggedWaitWarn = false;
            bool loggedUnboundDiag = false;

            while (GetControlledRocket() == null)
            {
                if ((IsProbeLinked || hadInitialBoundProbe) && BoundProbePart == null)
                {
                    AbortDueToLostRocket();
                    yield break;
                }
                waitElapsed += Time.unscaledDeltaTime;
                if (waitElapsed > 1.5f)
                {
                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = Localization.T("Menunggu roket aktif...", "Waiting for active rocket...");
                        if (FlightMonitorUI.IsBoundTo(this))
                            FlightMonitorUI.RefreshDisplay();
                    }
                    if (!loggedWaitWarn)
                    {
                        loggedWaitWarn = true;
                        Debug.LogWarning("[SFSFlightProgram] Waiting for controlled rocket");
                    }
                }
                if (waitElapsed > 2.5f && !loggedUnboundDiag)
                {
                    loggedUnboundDiag = true;
                    try
                    {
                        if (GameManager.main != null && GameManager.main.rockets != null && GameManager.main.rockets.Count == 1)
                        {
                            Rocket candidate = GameManager.main.rockets[0];
                            string rName = candidate != null
                                ? (!string.IsNullOrEmpty(candidate.rocketName) ? candidate.rocketName : candidate.name)
                                : "null";
                            int pCount = (candidate != null && candidate.partHolder != null && candidate.partHolder.parts != null)
                                ? candidate.partHolder.parts.Count
                                : -1;
                            Debug.LogWarning($"[SFSFlightProgram] Diagnostic: GameManager.main.rockets.Count == 1 ('{rName}', {pCount} parts) while controlled rocket is unbound.");
                        }
                    }
                    catch { }
                }
                yield return null;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            Rocket initialRocket = GetControlledRocket();
            try
            {
                ResolvePartTargetsOnLaunchpad(initialRocket);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("ResolveOnLaunchpad", "ResolvePartTargetsOnLaunchpad error", ex);
            }

            try
            {
                if (!launchpadCaptured && initialRocket != null && initialRocket.location != null && IsRocketRestingNearLaunchpad(initialRocket, 2.0))
                {
                    Location startLoc = initialRocket.location.Value;
                    double comAngleRad = Math.Atan2(startLoc.position.y, startLoc.position.x);
                    double capturedAngleRad = comAngleRad;
                    if (BoundProbePart != null && initialRocket.physics != null && initialRocket.physics.PhysicsMode && WorldView.main != null)
                    {
                        Double2 probeGlobal = WorldView.ToGlobalPosition(BoundProbePart.transform.position);
                        if (probeGlobal.magnitude > 100.0)
                        {
                            capturedAngleRad = Math.Atan2(probeGlobal.y, probeGlobal.x);
                            double planetR = startLoc.planet != null ? Math.Max(1.0, startLoc.planet.Radius) : Math.Max(1.0, probeGlobal.magnitude);
                            double offsetMeters = SfsReflectionHelper.WrapAngleRadians(capturedAngleRad - comAngleRad) * planetR;
                            string probeName = !string.IsNullOrEmpty(BoundProbePart.name) ? BoundProbePart.name : "Probe";
                            Debug.Log($"[SFSFlightProgram] Launchpad ref anchored to linked probe '{probeName}' (offset from combined CoM: {offsetMeters:F1}m)");
                        }
                    }

                    launchpadAngleRad = capturedAngleRad;
                    launchpadSurfaceHeight = Math.Max(0.0, SfsReflectionHelper.GetTerrainHeightAtAngle(startLoc.planet, launchpadAngleRad));
                    launchPlanetName = SfsReflectionHelper.GetPlanetName(startLoc.planet);
                    launchpadCaptured = true;
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("CaptureLaunchpad", "Launchpad capture error", ex);
            }

            try
            {
                if (initialRocket != null)
                {
                    string rName = !string.IsNullOrEmpty(initialRocket.rocketName) ? initialRocket.rocketName : initialRocket.name;
                    int pCount = (initialRocket.partHolder != null && initialRocket.partHolder.parts != null)
                        ? initialRocket.partHolder.parts.Count
                        : 0;
                    ComputeActiveEnginePhysics(
                        initialRocket,
                        GetRocketThrustAxis(initialRocket),
                        out _,
                        out _,
                        out _,
                        out _,
                        out double initMass,
                        out _,
                        out int activeEngCount,
                        out _);
                    float fuelPct = GetRocketFuelPercent(initialRocket, false);
                    CompatLog.Info($"Active rocket detected: '{rName}' | parts={pCount} | activeEngines={activeEngCount} | mass={initMass:0.##}t | fuel={fuelPct:0.#}%");
                }
            }
            catch { }

            if (StartTrigger == ProbeStartTrigger.OnSeparation && !HasSeparatedFromMaster(initialRocket))
            {
                IsArmedWaiting = true;
                IsRunning = false;
                HasFinishedProgram = false;
                StatusState = MonitorStatusState.Armed;
                StatusBadge = "ARMED";
                CurrentPhaseName = "ARMED";
                CurrentRunningText = "ARMED";
                CurrentDetailText = Localization.T("Menunggu pemisahan stage...", "Waiting for stage separation...");
                BuildUpcomingQueue(0, -1, -1, false);
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    Rocket curRocket = GetControlledRocket();
                    if (curRocket == null)
                    {
                        AbortDueToLostRocket();
                        yield break;
                    }
                    if (HasSeparatedFromMaster(curRocket))
                        break;
                    yield return null;
                }

                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                IsArmedWaiting = false;
                IsRunning = true;
                hasSeparatedFromInitialStack = true;
                if (separationEventCounter == 0)
                    separationEventCounter = 1;
                Rocket sepRocket = GetControlledRocket();
                if (sepRocket == null)
                {
                    AbortDueToLostRocket();
                    yield break;
                }

                boundRocket = sepRocket;
                cachedLandRocket = null;
                cachedLandPartCount = -1;
                cachedRcsCheckRocket = null;
                cachedRcsPartCount = -1;
                RevalidateOrResolvePartTargetsAfterSeparation(sepRocket);
                SafeMsgLog(Localization.T(
                    "Terpisah -> Program dimulai!",
                    "Separated -> Program started!"));
            }
            else if (StartTrigger == ProbeStartTrigger.OnPrimaryComplete &&
                     primaryComputer != null &&
                     !primaryComputer.HasFinishedProgram)
            {
                IsArmedWaiting = true;
                IsRunning = false;
                HasFinishedProgram = false;
                StatusState = MonitorStatusState.Armed;
                StatusBadge = "ARMED";
                CurrentPhaseName = "ARMED";
                CurrentRunningText = "ARMED";
                CurrentDetailText = Localization.T("Menunggu program utama selesai...", "Waiting for primary program to finish...");
                BuildUpcomingQueue(0, -1, -1, false);
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    Rocket curRocket = GetControlledRocket();
                    if (curRocket == null)
                    {
                        AbortDueToLostRocket();
                        yield break;
                    }
                    if (primaryComputer == null || primaryComputer.HasFinishedProgram)
                        break;
                    yield return null;
                }

                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                IsArmedWaiting = false;
                IsRunning = true;
                Rocket readyRocket = GetControlledRocket();
                if (readyRocket == null)
                {
                    AbortDueToLostRocket();
                    yield break;
                }

                boundRocket = readyRocket;
                cachedLandRocket = null;
                cachedLandPartCount = -1;
                cachedRcsCheckRocket = null;
                cachedRcsPartCount = -1;
                RevalidateOrResolvePartTargetsAfterSeparation(readyRocket);
                SafeMsgLog(Localization.T(
                    "Program utama selesai -> Memulai Stage 2!",
                    "Primary program finished -> Starting Stage 2!"));
            }
            else
            {
                IsArmedWaiting = false;
                IsRunning = true;
                HasFinishedProgram = false;
                CurrentPhaseName = Localization.T("Persiapan", "Standby");
                CurrentRunningText = Localization.T("Memulai dalam 1 detik...", "Starting in 1 second...");
                BuildUpcomingQueue(0, -1, -1, false);
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();

                yield return new WaitForSeconds(1f);
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            IsArmedWaiting = false;
            IsRunning = true;
            StatusState = MonitorStatusState.Running;
            StatusBadge = Localization.T("BERJALAN", "RUNNING");
            SafeMsgLog(Localization.T("Flight Program Dimulai!", "Flight Program Started!"));

            int groupCount = instanceProgramGroups != null ? instanceProgramGroups.Count : 0;
            for (int g = 0; g < groupCount; g++)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                if (g >= instanceProgramGroups.Count) break;
                var group = instanceProgramGroups[g];
                if (group == null || group.Commands == null || group.Commands.Count == 0) continue;

                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                if (GetControlledRocket() == null)
                {
                    SafeMsgLog(Localization.T("Roket aktif tidak ditemukan, menghentikan program.", "Active rocket lost, stopping program."));
                    break;
                }

                CurrentPhaseName = group.Name;
                CurrentRunningText = Localization.T($"Memulai Fase: {group.Name}", $"Starting Phase: {group.Name}");
                CurrentDetailText = "";
                BuildUpcomingQueue(g, 0, -1, false);
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
                SafeMsgLog(Localization.T($"=== Fase: {group.Name} ===", $"=== Phase: {group.Name} ==="));
                yield return null;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                int cmdCount = group.Commands.Count;
                for (int c = 0; c < cmdCount; c++)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (c >= group.Commands.Count) break;
                    yield return StartCoroutine(ExecuteSingleCommand(g, c, -1, group.Commands[c]));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (landAbortedByFailure)
                    {
                        IsRunning = false;
                        HasFinishedProgram = true;
                        StatusState = MonitorStatusState.Aborted;
                        StatusBadge = Localization.T("GAGAL", "FAILED");
                        CurrentRunningText = Localization.T("Auto-Land gagal (mendarat tidak tegak)", "Auto-Land failed (non-upright impact)");
                        UpcomingQueue.Clear();
                        if (FlightMonitorUI.IsBoundTo(this))
                            FlightMonitorUI.RefreshDisplay();
                        yield break;
                    }
                }
            }

            if (HasRunBeenInvalidated(runGen, ref lastWt) || landAbortedByFailure) yield break;

            Rocket finalRocket = GetControlledRocket();
            ClearRcsThrustOutput(finalRocket);

            if (currentSteering != SteeringMode.Manual)
            {
                isWaitingForAttitudeAlign = true;
                float settleElapsed = 0f;
                while (settleElapsed < 30f)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isWaitingForAttitudeAlign = false;
                        yield break;
                    }

                    finalRocket = GetControlledRocket();
                    if (finalRocket == null)
                    {
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt))
                        {
                            isWaitingForAttitudeAlign = false;
                            yield break;
                        }
                        finalRocket = GetControlledRocket();
                        if (finalRocket == null) break;
                    }

                    if (TryGetAttitudeStatus(finalRocket, out float angleErr, out float pitchRate))
                    {
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T(
                                $"Menstabilkan arah: selisih {angleErr:0.#}°",
                                $"Aligning attitude: err {angleErr:0.#}°");
                        if (Mathf.Abs(angleErr) <= 1.5f && Mathf.Abs(pitchRate) <= 1.5f)
                            break;
                    }
                    else
                    {
                        break;
                    }

                    settleElapsed += Time.deltaTime;
                    yield return null;
                }
                isWaitingForAttitudeAlign = false;

                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                HasFinishedProgram = true;
                StatusState = MonitorStatusState.Hold;
                StatusBadge = Localization.T("HOLD AUTOPILOT", "AUTOPILOT HOLD");
                CurrentRunningText = Localization.T("Selesai (Autopilot menahan arah)", "Completed (Autopilot holding)");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
                SafeMsgLog(Localization.T("Flight Program Selesai (Autopilot Hold)!", "Flight Program Completed (Autopilot Hold)!"));
            }
            else
            {
                if (finalRocket != null && HasControlAuthorityForSelf(finalRocket) && finalRocket.arrowkeys != null)
                    finalRocket.arrowkeys.turnAxis.Value = 0f;

                currentTurnOutput = 0f;
                IsRunning = false;
                HasFinishedProgram = true;
                StatusState = MonitorStatusState.Completed;
                StatusBadge = Localization.T("SELESAI", "COMPLETED");
                CurrentRunningText = Localization.T("Semua perintah selesai!", "All commands completed!");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
                SafeMsgLog(Localization.T("Flight Program Selesai!", "Flight Program Completed!"));
            }
        }

        IEnumerator ExecuteSingleCommand(int gIdx, int cIdx, int sIdx, FlightCommand cmd)
        {
            if (cmd == null) yield break;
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

            CurrentRunningText = cmd.GetDisplayText();
            CurrentDetailText = "";
            nextDetailTextTime = 0f;
            BuildUpcomingQueue(gIdx, cIdx, sIdx, cmd.IsLogicBlock);
            if (FlightMonitorUI.IsBoundTo(this))
                FlightMonitorUI.RefreshDisplay();

            switch (cmd.Type)
            {
                case CommandType.SetThrottle:
                    if (HasControlAuthorityForSelf(rocket) && rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = cmd.Value;
                        rocket.throttle.throttleOn.Value = cmd.Value > 0f;
                    }
                    SafeMsgLog($"Throttle -> {(int)(cmd.Value * 100)}%");
                    break;

                case CommandType.SmoothThrottle:
                    yield return StartCoroutine(ExecuteSmoothThrottle(cmd.Value, cmd.Value2));
                    break;

                case CommandType.WaitSeconds:
                    float remaining = cmd.Value;
                    while (remaining > 0f)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T($"Sisa: {remaining:0.0} dtk", $"Remaining: {remaining:0.0} s");
                        yield return null;
                        remaining -= Time.deltaTime;
                    }
                    break;

                case CommandType.ActivateStage:
                    ActivateNextStage(rocket);
                    yield return new WaitForSeconds(0.25f);
                    break;

                case CommandType.ActivateParts:
                    ActivateTargetedParts(cmd, rocket);
                    yield return new WaitForSeconds(0.25f);
                    break;

                case CommandType.AutoSeparation:
                {
                    if (IsOnRailsTimewarp())
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) yield break;
                        }
                    }

                    int beforeRocketCount = (GameManager.main != null && GameManager.main.rockets != null)
                        ? GameManager.main.rockets.Count
                        : 0;
                    int beforePartCount = (rocket.partHolder != null && rocket.partHolder.parts != null)
                        ? rocket.partHolder.parts.Count
                        : 0;

                    List<SFS.Parts.Part> sepParts = FindAutoSeparationParts(rocket);
                    if (sepParts.Count == 0)
                    {
                        SafeMsgLog(Localization.T(
                            "Auto Separation: Tidak ada part pemisah ditemukan!",
                            "Auto Separation: No separation part found!"));
                        if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                            yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                        break;
                    }

                    SFS.Parts.UsePartData.SharedData sharedData = new SFS.Parts.UsePartData.SharedData(true);
                    SFS.Parts.Part firstSepPart = sepParts[0];
                    Stage firstStageBefore = (rocket.staging != null && rocket.staging.stages != null && rocket.staging.stages.Count > 0)
                        ? rocket.staging.stages[0]
                        : null;
                    bool anyFromFirstStage = false;
                    int triggeredCount = 0;

                    for (int i = 0; i < sepParts.Count; i++)
                    {
                        SFS.Parts.Part sp = sepParts[i];
                        if (sp == null) continue;
                        if (firstStageBefore != null && firstStageBefore.parts != null && firstStageBefore.parts.Contains(sp))
                            anyFromFirstStage = true;
                        try
                        {
                            if (TriggerSeparationPart(sp, sharedData))
                                triggeredCount++;
                        }
                        catch (Exception ex)
                        {
                            CompatLog.ErrorThrottled("AutoSep_Trigger", "AutoSeparation TriggerSeparationPart error", ex);
                        }
                    }

                    try
                    {
                        sharedData.onPostPartsActivation?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        CompatLog.ErrorThrottled("AutoSep_PostAct", "AutoSeparation onPostPartsActivation error", ex);
                    }

                    if (anyFromFirstStage && firstStageBefore != null && rocket != null && rocket.staging != null)
                    {
                        try
                        {
                            for (int i = 0; i < sepParts.Count; i++)
                            {
                                SFS.Parts.Part sp = sepParts[i];
                                if (sp != null && firstStageBefore.parts != null && firstStageBefore.parts.Contains(sp))
                                    firstStageBefore.RemovePart(sp, false);
                            }
                            if (firstStageBefore.parts == null || firstStageBefore.parts.Count == 0)
                                rocket.staging.RemoveStage(firstStageBefore, false);
                        }
                        catch { }
                    }

                    yield return new WaitForFixedUpdate();
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    yield return null;
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                    rocket = GetControlledRocket();
                    int afterRocketCount = (GameManager.main != null && GameManager.main.rockets != null)
                        ? GameManager.main.rockets.Count
                        : 0;
                    int afterPartCount = (rocket != null && rocket.partHolder != null && rocket.partHolder.parts != null)
                        ? rocket.partHolder.parts.Count
                        : 0;
                    Debug.Log($"[SFSFlightProgram][AutoSep] Executed ({triggeredCount}/{sepParts.Count} part(s)) | rockets={beforeRocketCount}->{afterRocketCount} | parts={beforePartCount}->{afterPartCount}");

                    FlightComputerManager.NotifySeparationEvent(
                        rocket,
                        firstSepPart,
                        isFairingSplit: false,
                        isRocketSplit: true,
                        source: "AutoSeparationBlock");

                    hasSeparatedFromInitialStack = true;
                    if (separationEventCounter <= lastConsumedSeparationCounter)
                        separationEventCounter = lastConsumedSeparationCounter + 1;
                    lastConsumedSeparationCounter = Math.Max(lastConsumedSeparationCounter, separationEventCounter);

                    if (rocket != null)
                    {
                        boundRocket = rocket;
                        cachedLandRocket = null;
                        cachedLandPartCount = -1;
                        cachedRcsCheckRocket = null;
                        cachedRcsPartCount = -1;
                        RevalidateOrResolvePartTargetsAfterSeparation(rocket);
                    }

                    DualCamWindow.NotifyDualFlightAutoOpen();
                    SafeMsgLog(Localization.T(
                        $"Auto Separation selesai ({sepParts.Count} part) -> Dual-Flight aktif!",
                        $"Auto Separation executed ({sepParts.Count} part(s)) -> Dual-Flight active!"));

                    if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;
                }

                case CommandType.LockPitch:
                    targetFixedPitch = cmd.Value;
                    currentSteering = SteeringMode.FixedPitch;
                    SafeMsgLog($"Autopilot Pitch -> {cmd.Value:0.#}°");
                    break;

                case CommandType.SmoothPitchByAltitude:
                    yield return StartCoroutine(ExecuteSmoothPitchByAltitude(cmd.Value, cmd.Value2, cmd.Value3, cmd.Value4));
                    break;

                case CommandType.LockPrograde:
                    currentSteering = SteeringMode.Prograde;
                    SafeMsgLog("Autopilot -> Lock Prograde");
                    break;

                case CommandType.LockRetrograde:
                    currentSteering = SteeringMode.Retrograde;
                    SafeMsgLog("Autopilot -> Lock Retrograde");
                    break;

                case CommandType.UnlockSteering:
                    currentSteering = SteeringMode.Manual;
                    currentTurnOutput = 0f;
                    if (HasControlAuthorityForSelf(rocket) && rocket.arrowkeys != null)
                        rocket.arrowkeys.turnAxis.Value = 0f;
                    SafeMsgLog("Autopilot Pitch -> Manual");
                    break;

                case CommandType.AutoLandLandmark:
                    float tdSpeed = cmd.Value > 0.1f ? cmd.Value : AutoLandTuning.DefaultTouchdownSpeed;
                    yield return StartCoroutine(ExecuteAutoLand(cmd.TextParam, tdSpeed, cmd.GetAutoLandMode()));
                    break;

                case CommandType.SuperHeavyCatch:
                    yield return StartCoroutine(ExecuteMechazillaCatch(cmd, isStarship: false));
                    break;

                case CommandType.StarshipCatch:
                    yield return StartCoroutine(ExecuteMechazillaCatch(cmd, isStarship: true));
                    break;

                case CommandType.MechazillaTowerLink:
                    yield return StartCoroutine(ExecuteMechazillaTowerLink(cmd));
                    break;

                case CommandType.SetRcsState:
                    if (HasControlAuthorityForSelf(rocket) && rocket.arrowkeys != null)
                    {
                        bool turnOn = cmd.Value >= 0.5f;
                        if (turnOn && GetRcsModules(rocket).Length == 0)
                        {
                            SafeMsgLog(Localization.T("Roket tidak punya RCS!", "Rocket has no RCS!"));
                        }
                        else
                        {
                            if (!turnOn)
                                ClearRcsThrustOutput(rocket);
                            rocket.arrowkeys.rcs.Value = turnOn;
                            SafeMsgLog(turnOn ? "RCS -> ON" : "RCS -> OFF");
                        }
                    }
                    break;

                case CommandType.RcsThrust:
                    yield return StartCoroutine(ExecuteRcsThrust(cmd.TextParam, cmd.Value));
                    break;

                case CommandType.WaitAltitudeAbove:
                case CommandType.WhenAltitudeAbove:
                {
                    bool hasPrev = false;
                    double prevAlt = 0.0;
                    double prevVr = 0.0;
                    double prevAp = 0.0;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }

                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out _, out double vr);
                        bool crossed = hasPrev && prevAlt < cmd.Value && alt >= cmd.Value;
                        bool passedPeak = hasPrev && prevVr > 0.0 && vr <= 0.0 && prevAp >= cmd.Value;
                        if (alt >= cmd.Value || crossed || passedPeak) break;

                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";

                        prevAlt = alt;
                        prevVr = vr;
                        prevAp = ap;
                        hasPrev = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (cmd.IsLogicBlock)
                            yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;
                }

                case CommandType.WaitAltitudeBelow:
                case CommandType.WhenAltitudeBelow:
                {
                    bool hasPrev = false;
                    double prevAlt = 0.0;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }

                        double alt = rocket.location != null ? rocket.location.Value.Height : 0.0;
                        bool crossed = hasPrev && prevAlt > cmd.Value && alt <= cmd.Value;
                        if (alt <= cmd.Value || crossed) break;

                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(alt)} -> <= {SfsReflectionHelper.FormatMeters(cmd.Value)}";

                        prevAlt = alt;
                        hasPrev = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (cmd.IsLogicBlock)
                            yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;
                }

                case CommandType.WaitApoapsisAbove:
                case CommandType.WhenApoapsisAbove:
                {
                    bool hasPrev = false;
                    double prevAp = 0.0;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }

                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out _, out double ap, out _, out _);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Ap: {SfsReflectionHelper.FormatMeters(ap)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";

                        bool crossed = hasPrev && prevAp < cmd.Value && ap >= cmd.Value;
                        if (ap >= cmd.Value || crossed) break;

                        prevAp = ap;
                        hasPrev = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (cmd.IsLogicBlock)
                            yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;
                }

                case CommandType.WaitPeriapsisAbove:
                case CommandType.WhenPeriapsisAbove:
                {
                    bool hasPrev = false;
                    double prevPe = 0.0;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }

                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out _, out _, out double pe, out _);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Pe: {SfsReflectionHelper.FormatMeters(pe)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";

                        bool crossed = hasPrev && prevPe < cmd.Value && pe >= cmd.Value;
                        if (pe >= cmd.Value || crossed) break;

                        prevPe = pe;
                        hasPrev = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (cmd.IsLogicBlock)
                            yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;
                }

                case CommandType.WaitReachApoapsis:
                case CommandType.WhenReachApoapsis:
                    yield return StartCoroutine(WaitUntilReachApoapsis());
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitReachPeriapsis:
                case CommandType.WhenReachPeriapsis:
                    yield return StartCoroutine(WaitUntilReachPeriapsis());
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.MakeOrbit:
                    yield return StartCoroutine(ExecuteMakeOrbit(cmd.Value, cmd.Value2));
                    break;

                case CommandType.WhenFuelBelow:
                case CommandType.IfFuelBelow:
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }
                        float f = GetRocketFuelPercent(rocket, false);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Total Fuel: {f:0.#}% -> <= {cmd.Value:0.#}%";
                        if (f <= cmd.Value + 0.05f) break;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        SafeMsgLog(Localization.T(
                            $"Fuel <= {cmd.Value:0.#}%! Menjalankan {cmd.SubCommands.Count} sub-blok...",
                            $"Fuel <= {cmd.Value:0.#}%! Running {cmd.SubCommands.Count} sub-block(s)..."));
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;

                case CommandType.WhenStageFuelBelow:
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }
                        float f = GetRocketFuelPercent(rocket, true);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Stage Fuel: {f:0.#}% -> <= {cmd.Value:0.#}%";
                        if (f <= cmd.Value + 0.05f) break;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null)
                    {
                        SafeMsgLog(Localization.T(
                            $"Stage Fuel <= {cmd.Value:0.#}%! Menjalankan {cmd.SubCommands.Count} sub-blok...",
                            $"Stage Fuel <= {cmd.Value:0.#}%! Running {cmd.SubCommands.Count} sub-block(s)..."));
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;

                case CommandType.WaitSeparation:
                case CommandType.WhenSeparation:
                {
                    string progName = !string.IsNullOrEmpty(LinkedProgramName)
                        ? LinkedProgramName
                        : (ProgramStorage.CurrentProgramName ?? "Default");
                    int entryPartCount = (rocket != null && rocket.partHolder != null && rocket.partHolder.parts != null)
                        ? rocket.partHolder.parts.Count
                        : 0;

                    RefreshSeparationStatus(rocket);
                    bool hasUnconsumedPriorSep = (separationEventCounter > lastConsumedSeparationCounter) ||
                                                 (hasSeparatedFromInitialStack && lastConsumedSeparationCounter == 0);
                    if (hasUnconsumedPriorSep)
                    {
                        string priorReason = (StartTrigger == ProbeStartTrigger.OnSeparation && lastConsumedSeparationCounter == 0)
                            ? "onSeparationStartTrigger"
                            : (separationEventCounter > lastConsumedSeparationCounter ? "priorSepEvent" : "alreadySeparatedFromInitialStack");
                        hasSeparatedFromInitialStack = true;
                        if (separationEventCounter <= lastConsumedSeparationCounter)
                            separationEventCounter = lastConsumedSeparationCounter + 1;
                        lastConsumedSeparationCounter = separationEventCounter;
                        Debug.Log($"[SFSFlightProgram][Sep] Triggered ({cmd.Type}) on '{progName}': reason={priorReason} | parts={initialPartCount}->{entryPartCount}");

                        if (rocket != null)
                        {
                            yield return StartCoroutine(DropTimewarpOnceAndYield());
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket != null)
                            {
                                lastConsumedSeparationCounter = Math.Max(lastConsumedSeparationCounter, separationEventCounter);
                                boundRocket = rocket;
                                cachedLandRocket = null;
                                cachedLandPartCount = -1;
                                cachedRcsCheckRocket = null;
                                cachedRcsPartCount = -1;
                                RevalidateOrResolvePartTargetsAfterSeparation(rocket);
                                SafeMsgLog(Localization.T(
                                    "Pemisahan sudah aktif -> Lanjut otomatis!",
                                    "Separation already active -> Proceeding!"));
                                if (cmd.IsLogicBlock)
                                    yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                            }
                        }
                        break;
                    }

                    Rocket baselineRocket = rocket;
                    int baselinePartCount = entryPartCount;
                    int baselineRocketCount = (GameManager.main != null && GameManager.main.rockets != null)
                        ? GameManager.main.rockets.Count
                        : 0;
                    int lastObservedRocketCount = baselineRocketCount;
                    float lastRocketCountIncreaseTime = -999f;
                    int baselineSepEventCounter = Math.Max(separationEventCounter, lastConsumedSeparationCounter);
                    bool masterAttachedAtStart = masterProbePart != null && ResolveRocketForPart(masterProbePart) == baselineRocket;

                    List<SFS.Parts.Part> attachedSiblings = new List<SFS.Parts.Part>();
                    if (siblingLinkedProbes != null)
                    {
                        for (int i = 0; i < siblingLinkedProbes.Count; i++)
                        {
                            SFS.Parts.Part sib = siblingLinkedProbes[i];
                            if (sib != null && ResolveRocketForPart(sib) == baselineRocket)
                                attachedSiblings.Add(sib);
                        }
                    }

                    List<SFS.Parts.Part> attachedOtherProbes = new List<SFS.Parts.Part>();
                    if (baselineRocket != null && baselineRocket.partHolder != null && baselineRocket.partHolder.parts != null)
                    {
                        var bParts = baselineRocket.partHolder.parts;
                        for (int i = 0; i < bParts.Count; i++)
                        {
                            SFS.Parts.Part p = bParts[i];
                            if (p != null && p != BoundProbePart && ProbeLinkManager.IsControllableProbePart(p))
                                attachedOtherProbes.Add(p);
                        }
                    }

                    string triggerReason = null;
                    int triggerCurPartCount = baselinePartCount;

                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) break;
                        }

                        int curPartCount = (rocket.partHolder != null && rocket.partHolder.parts != null)
                            ? rocket.partHolder.parts.Count
                            : 0;
                        int curRocketCount = (GameManager.main != null && GameManager.main.rockets != null)
                            ? GameManager.main.rockets.Count
                            : 0;

                        if (curRocketCount > lastObservedRocketCount && !WasRecentPureFairingSplit())
                            lastRocketCountIncreaseTime = Time.unscaledTime;
                        lastObservedRocketCount = curRocketCount;

                        RefreshSeparationStatus(rocket);

                        if (separationEventCounter > baselineSepEventCounter)
                            triggerReason = "sepEvent";
                        else if (baselineRocket != null && rocket != baselineRocket)
                            triggerReason = "rocketChanged";
                        else if (masterAttachedAtStart && masterProbePart != null &&
                                 ResolveRocketForPart(masterProbePart) != rocket)
                            triggerReason = "masterDetached";

                        if (triggerReason == null)
                        {
                            for (int i = 0; i < attachedSiblings.Count; i++)
                            {
                                SFS.Parts.Part sib = attachedSiblings[i];
                                if (sib == null || ResolveRocketForPart(sib) != rocket)
                                {
                                    triggerReason = "siblingDetached";
                                    break;
                                }
                            }
                        }

                        if (triggerReason == null)
                        {
                            for (int i = 0; i < attachedOtherProbes.Count; i++)
                            {
                                SFS.Parts.Part p = attachedOtherProbes[i];
                                if (p != null && ResolveRocketForPart(p) != null && ResolveRocketForPart(p) != rocket)
                                {
                                    triggerReason = "otherProbeDetached";
                                    break;
                                }
                            }
                        }

                        if (triggerReason == null &&
                            baselinePartCount > 0 &&
                            curPartCount > 0 &&
                            curPartCount < baselinePartCount)
                        {
                            if (WasRecentPureFairingSplit())
                            {
                                baselinePartCount = curPartCount;
                                baselineRocketCount = curRocketCount;
                            }
                            else if (curRocketCount > baselineRocketCount ||
                                     (Time.unscaledTime - lastRocketCountIncreaseTime) <= 1.5f)
                            {
                                triggerReason = "partDropAndRocketSpawn";
                            }
                        }

                        if (triggerReason != null)
                        {
                            triggerCurPartCount = curPartCount;
                            hasSeparatedFromInitialStack = true;
                            if (separationEventCounter <= baselineSepEventCounter)
                                separationEventCounter = baselineSepEventCounter + 1;
                            lastConsumedSeparationCounter = separationEventCounter;
                            Debug.Log($"[SFSFlightProgram][Sep] Triggered ({cmd.Type}) on '{progName}': reason={triggerReason} | parts={baselinePartCount}->{triggerCurPartCount}");
                            break;
                        }

                        if (CanUpdateDetailText())
                        {
                            CurrentDetailText = Localization.T(
                                "Menunggu Pemisahan...",
                                "Waiting Separation...");
                        }

                        yield return null;
                    }

                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    if (rocket != null && triggerReason != null)
                    {
                        yield return StartCoroutine(DropTimewarpOnceAndYield());
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket != null)
                        {
                            hasSeparatedFromInitialStack = true;
                            lastConsumedSeparationCounter = Math.Max(lastConsumedSeparationCounter, separationEventCounter);
                            boundRocket = rocket;
                            cachedLandRocket = null;
                            cachedLandPartCount = -1;
                            cachedRcsCheckRocket = null;
                            cachedRcsPartCount = -1;
                            RevalidateOrResolvePartTargetsAfterSeparation(rocket);
                            SafeMsgLog(Localization.T("Pemisahan terdeteksi!", "Separation detected!"));
                            if (cmd.IsLogicBlock)
                                yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                        }
                    }
                    break;
                }
            }
        }

        IEnumerator ExecuteSubCommands(int gIdx, int cIdx, List<FlightCommand> subCommands)
        {
            if (subCommands == null) yield break;
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            for (int s = 0; s < subCommands.Count; s++)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                yield return StartCoroutine(ExecuteSingleCommand(gIdx, cIdx, s, subCommands[s]));
            }
        }

        void ActivateTargetedParts(FlightCommand cmd, Rocket rocket)
        {
            if (cmd == null) return;
            List<Component> validTargets = new List<Component>();
            if (resolvedPartTargets.TryGetValue(cmd, out List<Component> targets) && targets != null)
            {
                foreach (var p in targets)
                {
                    if (p != null) validTargets.Add(p);
                }
            }

            if (validTargets.Count == 0 && cmd.TargetParts != null && cmd.TargetParts.Count > 0 && rocket != null)
            {
                ResolveSingleCommandParts(cmd, rocket);
                if (resolvedPartTargets.TryGetValue(cmd, out targets) && targets != null)
                {
                    foreach (var p in targets)
                    {
                        if (p != null) validTargets.Add(p);
                    }
                }
            }

            if (validTargets.Count == 0)
            {
                SafeMsgLog(Localization.T("Part target tidak ditemukan!", "Target parts not found!"));
                return;
            }

            SFS.Parts.UsePartData.SharedData sharedData = new SFS.Parts.UsePartData.SharedData(true);

            int activated = 0;
            foreach (var part in validTargets)
            {
                if (part == null) continue;
                try
                {
                    if (ActivateSinglePart(part, sharedData))
                        activated++;
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("ActivateTargetedParts", "ActivateTargetedParts part error", ex);
                    continue;
                }
            }

            try
            {
                sharedData.onPostPartsActivation?.Invoke();
            }
            catch { }

            SafeMsgLog(Localization.T(
                $"Aktifkan {activated} part terpilih!",
                $"Activated {activated} selected part(s)!"));
        }

        bool ActivateSinglePart(Component part, SFS.Parts.UsePartData.SharedData sharedData)
        {
            if (part == null) return false;
            try
            {
                if (part is SFS.Parts.Part sfsPart && sfsPart.onPartUsed != null && sharedData != null)
                {
                    SFS.Parts.UsePartData useData = new SFS.Parts.UsePartData(sharedData, null);
                    sfsPart.onPartUsed.Invoke(useData);
                    return true;
                }
            }
            catch { }

            bool anyTriggered = false;
            try
            {
                var engines = part.GetComponentsInChildren<SFS.Parts.Modules.EngineModule>(true);
                if (engines != null)
                {
                    for (int i = 0; i < engines.Length; i++)
                    {
                        try
                        {
                            if (engines[i] != null)
                            {
                                engines[i].ToggleEngine();
                                anyTriggered = true;
                            }
                        }
                        catch { continue; }
                    }
                }
            }
            catch { }

            try
            {
                var boosters = part.GetComponentsInChildren<SFS.Parts.Modules.BoosterModule>(true);
                if (boosters != null)
                {
                    for (int i = 0; i < boosters.Length; i++)
                    {
                        try
                        {
                            if (boosters[i] != null)
                            {
                                boosters[i].Fire();
                                anyTriggered = true;
                            }
                        }
                        catch { continue; }
                    }
                }
            }
            catch { }

            try
            {
                var moves = part.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
                if (moves != null)
                {
                    for (int i = 0; i < moves.Length; i++)
                    {
                        try
                        {
                            if (moves[i] != null)
                            {
                                moves[i].Toggle();
                                anyTriggered = true;
                            }
                        }
                        catch { continue; }
                    }
                }
            }
            catch { }

            return anyTriggered;
        }

        static readonly Dictionary<Type, MethodInfo> cachedDockUndockMethods = new Dictionary<Type, MethodInfo>();
        static readonly Dictionary<Type, MemberInfo> cachedDockOccupiedMembers = new Dictionary<Type, MemberInfo>();

        static bool PartNameContainsAny(string partName, string[] keywords)
        {
            if (string.IsNullOrEmpty(partName) || keywords == null)
                return false;
            string lower = partName.ToLowerInvariant();
            for (int i = 0; i < keywords.Length; i++)
            {
                if (lower.IndexOf(keywords[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        static readonly string[] AutoSepKeywords = new string[]
        {
            "separator",
            "decoupler",
            "interstage",
            "hotstage"
        };

        static bool IsDockingPortOccupied(SFS.Parts.Modules.DockingPortModule dock)
        {
            if (dock == null)
                return false;
            try
            {
                if (!object.ReferenceEquals(dock.isOccupied, null))
                    return dock.isOccupied.Value;
            }
            catch { }

            try
            {
                Type t = dock.GetType();
                if (!cachedDockOccupiedMembers.TryGetValue(t, out MemberInfo mem))
                {
                    BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                    mem = (MemberInfo)t.GetProperty("IsOccupied", flags) ??
                          (MemberInfo)t.GetProperty("isOccupied", flags) ??
                          (MemberInfo)t.GetField("occupied", flags) ??
                          (MemberInfo)t.GetField("isOccupied", flags);
                    cachedDockOccupiedMembers[t] = mem;
                }
                if (mem is PropertyInfo pi)
                {
                    object val = pi.GetValue(dock, null);
                    if (val is bool b) return b;
                }
                else if (mem is FieldInfo fi)
                {
                    object val = fi.GetValue(dock);
                    if (val is bool b) return b;
                }
            }
            catch { }

            return false;
        }

        static bool HasFairingSplitModule(SFS.Parts.Part part)
        {
            if (part == null) return false;
            try
            {
                SFS.Parts.Modules.SplitModule[] splits = part.GetModules<SFS.Parts.Modules.SplitModule>();
                if (splits == null || splits.Length == 0)
                    splits = part.GetComponentsInChildren<SFS.Parts.Modules.SplitModule>(true);
                if (splits != null)
                {
                    for (int i = 0; i < splits.Length; i++)
                    {
                        if (splits[i] != null && splits[i].fairing)
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static float GetPartLocalY(SFS.Parts.Part part)
        {
            if (part == null) return 0f;
            if (part.transform != null)
                return part.transform.localPosition.y;
            return part.Position.y;
        }

        static Vector2 GetPartLocalPos2D(SFS.Parts.Part part)
        {
            if (part == null) return Vector2.zero;
            if (part.transform != null)
            {
                Vector3 lp = part.transform.localPosition;
                return new Vector2(lp.x, lp.y);
            }
            return part.Position;
        }

        List<SFS.Parts.Part> FindAutoSeparationParts(Rocket rocket)
        {
            List<SFS.Parts.Part> result = new List<SFS.Parts.Part>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return result;

            List<SFS.Parts.Part> allParts = rocket.partHolder.parts;
            List<SFS.Parts.Part> candidates = new List<SFS.Parts.Part>();

            for (int i = 0; i < allParts.Count; i++)
            {
                SFS.Parts.Part p = allParts[i];
                if (p == null) continue;

                SFS.Parts.Modules.DockingPortModule[] docks = null;
                try
                {
                    docks = p.GetModules<SFS.Parts.Modules.DockingPortModule>();
                    if (docks == null || docks.Length == 0)
                        docks = p.GetComponentsInChildren<SFS.Parts.Modules.DockingPortModule>(true);
                }
                catch { }

                bool hasDockingPort = docks != null && docks.Length > 0;
                if (hasDockingPort)
                {
                    bool anyOccupied = false;
                    for (int d = 0; d < docks.Length; d++)
                    {
                        if (IsDockingPortOccupied(docks[d]))
                        {
                            anyOccupied = true;
                            break;
                        }
                    }
                    if (anyOccupied)
                        candidates.Add(p);
                    continue;
                }

                SFS.Parts.Modules.DetachModule[] detaches = null;
                try
                {
                    detaches = p.GetModules<SFS.Parts.Modules.DetachModule>();
                    if (detaches == null || detaches.Length == 0)
                        detaches = p.GetComponentsInChildren<SFS.Parts.Modules.DetachModule>(true);
                }
                catch { }

                if (detaches != null && detaches.Length > 0)
                {
                    bool pureFairing = HasFairingSplitModule(p) && !PartNameContainsAny(p.name, AutoSepKeywords);
                    if (!pureFairing)
                        candidates.Add(p);
                }
            }

            if (candidates.Count == 0)
            {
                for (int i = 0; i < allParts.Count; i++)
                {
                    SFS.Parts.Part p = allParts[i];
                    if (p == null || p.onPartUsed == null) continue;
                    if (PartNameContainsAny(p.name, AutoSepKeywords) && !HasFairingSplitModule(p))
                        candidates.Add(p);
                }
            }

            if (candidates.Count == 0)
                return result;

            // Priority 1: Next Stage Match
            if (rocket.staging != null && rocket.staging.stages != null && rocket.staging.stages.Count > 0)
            {
                Stage firstStage = rocket.staging.stages[0];
                if (firstStage != null && firstStage.parts != null && firstStage.parts.Count > 0)
                {
                    List<SFS.Parts.Part> stageMatches = new List<SFS.Parts.Part>();
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        if (firstStage.parts.Contains(candidates[i]))
                            stageMatches.Add(candidates[i]);
                    }
                    if (stageMatches.Count > 0)
                        return stageMatches;
                }
            }

            // Priority 2: Dual-Flight Probe Boundary Match
            if (BoundProbePart != null && ResolveRocketForPart(BoundProbePart) == rocket)
            {
                List<SFS.Parts.Part> otherProbes = new List<SFS.Parts.Part>();
                if (siblingLinkedProbes != null)
                {
                    for (int i = 0; i < siblingLinkedProbes.Count; i++)
                    {
                        SFS.Parts.Part sib = siblingLinkedProbes[i];
                        if (sib != null && sib != BoundProbePart && ResolveRocketForPart(sib) == rocket && !otherProbes.Contains(sib))
                            otherProbes.Add(sib);
                    }
                }
                for (int i = 0; i < allParts.Count; i++)
                {
                    SFS.Parts.Part p = allParts[i];
                    if (p != null && p != BoundProbePart && ProbeLinkManager.IsControllableProbePart(p) && !otherProbes.Contains(p))
                        otherProbes.Add(p);
                }

                if (otherProbes.Count > 0)
                {
                    Vector2 boundPos = GetPartLocalPos2D(BoundProbePart);
                    SFS.Parts.Part nearestProbe = null;
                    float bestDist = float.MaxValue;
                    for (int i = 0; i < otherProbes.Count; i++)
                    {
                        float dist = Vector2.Distance(boundPos, GetPartLocalPos2D(otherProbes[i]));
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            nearestProbe = otherProbes[i];
                        }
                    }

                    if (nearestProbe != null)
                    {
                        float yBound = GetPartLocalY(BoundProbePart);
                        float yOther = GetPartLocalY(nearestProbe);
                        float yMin = Mathf.Min(yBound, yOther) - 1.5f;
                        float yMax = Mathf.Max(yBound, yOther) + 1.5f;
                        float yMid = 0.5f * (yBound + yOther);

                        SFS.Parts.Part chosen = null;
                        float bestMidDist = float.MaxValue;
                        for (int i = 0; i < candidates.Count; i++)
                        {
                            float cy = GetPartLocalY(candidates[i]);
                            if (cy >= yMin && cy <= yMax)
                            {
                                float dMid = Mathf.Abs(cy - yMid);
                                if (dMid < bestMidDist)
                                {
                                    bestMidDist = dMid;
                                    chosen = candidates[i];
                                }
                            }
                        }

                        if (chosen != null)
                        {
                            float chosenY = GetPartLocalY(chosen);
                            for (int i = 0; i < candidates.Count; i++)
                            {
                                if (Mathf.Abs(GetPartLocalY(candidates[i]) - chosenY) <= 1.2f)
                                    result.Add(candidates[i]);
                            }
                            if (result.Count > 0)
                                return result;
                        }
                    }
                }
            }

            // Priority 3: Default Lowest Layer
            float lowestY = float.MaxValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                float cy = GetPartLocalY(candidates[i]);
                if (cy < lowestY)
                    lowestY = cy;
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                if (Mathf.Abs(GetPartLocalY(candidates[i]) - lowestY) <= 1.2f)
                    result.Add(candidates[i]);
            }
            return result;
        }

        bool TriggerSeparationPart(SFS.Parts.Part part, SFS.Parts.UsePartData.SharedData sharedData)
        {
            if (part == null)
                return false;

            bool triggered = false;
            Action postBefore = sharedData != null ? sharedData.onPostPartsActivation : null;
            if (ActivateSinglePart(part, sharedData))
                triggered = true;
            bool postChanged = sharedData != null && sharedData.onPostPartsActivation != postBefore;

            try
            {
                SFS.Parts.Modules.DetachModule[] detaches = part.GetModules<SFS.Parts.Modules.DetachModule>();
                if (detaches == null || detaches.Length == 0)
                    detaches = part.GetComponentsInChildren<SFS.Parts.Modules.DetachModule>(true);
                if (detaches != null && !postChanged)
                {
                    for (int i = 0; i < detaches.Length; i++)
                    {
                        SFS.Parts.Modules.DetachModule dm = detaches[i];
                        if (dm == null) continue;
                        try
                        {
                            SFS.Parts.UsePartData useData = new SFS.Parts.UsePartData(sharedData, null);
                            dm.Detach(useData);
                            triggered = true;
                        }
                        catch { }
                    }
                }
            }
            catch { }

            try
            {
                SFS.Parts.Modules.DockingPortModule[] docks = part.GetModules<SFS.Parts.Modules.DockingPortModule>();
                if (docks == null || docks.Length == 0)
                    docks = part.GetComponentsInChildren<SFS.Parts.Modules.DockingPortModule>(true);
                if (docks != null)
                {
                    for (int i = 0; i < docks.Length; i++)
                    {
                        SFS.Parts.Modules.DockingPortModule dock = docks[i];
                        if (dock == null || !IsDockingPortOccupied(dock)) continue;
                        try
                        {
                            Type dt = dock.GetType();
                            if (!cachedDockUndockMethods.TryGetValue(dt, out MethodInfo undockMethod))
                            {
                                BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                                undockMethod = dt.GetMethod("Undock", flags, null, Type.EmptyTypes, null) ??
                                               dt.GetMethod("Detach", flags, null, Type.EmptyTypes, null);
                                cachedDockUndockMethods[dt] = undockMethod;
                            }
                            if (undockMethod != null)
                            {
                                undockMethod.Invoke(dock, null);
                                triggered = true;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return triggered;
        }

        void ActivateNextStage(Rocket rocket)
        {
            if (rocket == null) return;
            if (rocket.staging == null || rocket.staging.stages == null || rocket.staging.stages.Count == 0)
            {
                SafeMsgLog(Localization.T("Tidak ada Stage tersisa!", "No stages remaining!"));
                return;
            }

            Stage nextStage = rocket.staging.stages[0];

            if (IsPlayerFocusedRocket(rocket))
            {
                StagingDrawer drawer = StagingDrawer.main ?? UnityEngine.Object.FindFirstObjectByType<StagingDrawer>();
                if (drawer != null)
                {
                    if (stagingDrawerUseStageMethod != null)
                    {
                        stagingDrawerUseStageMethod.Invoke(drawer, new object[] { nextStage });
                        SafeMsgLog(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                        return;
                    }

                    if (stagingDrawerUseFirstMethod != null)
                    {
                        stagingDrawerUseFirstMethod.Invoke(drawer, null);
                        SafeMsgLog(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                        return;
                    }
                }

                if (stageDirectUseMethod != null)
                {
                    stageDirectUseMethod.Invoke(nextStage, new object[] { rocket });
                    SafeMsgLog(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                    return;
                }

                SafeMsgLog(Localization.T("Gagal memicu Stage.", "Failed to activate stage."));
                return;
            }

            SFS.Parts.UsePartData.SharedData sharedData = new SFS.Parts.UsePartData.SharedData(true);
            int activated = 0;
            if (nextStage != null && nextStage.parts != null)
            {
                List<SFS.Parts.Part> stageParts = new List<SFS.Parts.Part>(nextStage.parts);
                for (int i = 0; i < stageParts.Count; i++)
                {
                    SFS.Parts.Part part = stageParts[i];
                    if (part == null) continue;
                    try
                    {
                        if (ActivateSinglePart(part, sharedData))
                            activated++;
                    }
                    catch (Exception ex)
                    {
                        CompatLog.ErrorThrottled("BackgroundStagePart", "Background ActivateNextStage part error", ex);
                    }
                }
            }

            try
            {
                sharedData.onPostPartsActivation?.Invoke();
            }
            catch { }

            try
            {
                rocket.staging.RemoveStage(nextStage, false);
            }
            catch
            {
                try { rocket.staging.stages.Remove(nextStage); } catch { }
            }

            SafeMsgLog(Localization.T(
                $"Stage Diaktifkan ({activated} part)!",
                $"Stage Activated ({activated} part(s))!"));
        }

        IEnumerator ExecuteSmoothThrottle(float targetPercent, float durationSeconds)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            targetPercent = Mathf.Clamp(targetPercent, 0f, 100f);
            durationSeconds = Mathf.Max(0f, durationSeconds);

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            Rocket rocket = GetControlledRocket();
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
                if (rocket == null) yield break;
            }

            isSmoothThrottling = true;
            float startPct = 0f;
            if (rocket.throttle != null)
            {
                startPct = rocket.throttle.throttleOn.Value
                    ? Mathf.Clamp(rocket.throttle.throttlePercent.Value * 100f, 0f, 100f)
                    : 0f;
            }

            if (durationSeconds > 0.02f && Mathf.Abs(targetPercent - startPct) > 0.05f)
            {
                float elapsed = 0f;
                while (elapsed < durationSeconds)
                {
                    yield return new WaitForFixedUpdate();
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isSmoothThrottling = false;
                        yield break;
                    }

                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        isSmoothThrottling = false;
                        yield break;
                    }

                    elapsed += Time.fixedDeltaTime;
                    float t = Mathf.Clamp01(elapsed / durationSeconds);
                    float curPct = Mathf.Lerp(startPct, targetPercent, t);

                    if (HasControlAuthorityForSelf(rocket) && rocket.throttle != null)
                    {
                        rocket.throttle.throttlePercent.Value = Mathf.Clamp01(curPct / 100f);
                        rocket.throttle.throttleOn.Value = curPct > 0.1f;
                    }

                    if (CanUpdateDetailText())
                    {
                        float rem = Mathf.Max(0f, durationSeconds - elapsed);
                        CurrentDetailText = Localization.T(
                            $"Throttle: {curPct:0}% -> {targetPercent:0}% ({rem:0.0} dtk)",
                            $"Throttle: {curPct:0}% -> {targetPercent:0}% ({rem:0.0} s)");
                    }
                }
            }

            isSmoothThrottling = false;
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            rocket = GetControlledRocket();
            if (rocket != null && HasControlAuthorityForSelf(rocket) && rocket.throttle != null)
            {
                if (targetPercent <= 0.1f)
                {
                    rocket.throttle.throttlePercent.Value = 0f;
                    rocket.throttle.throttleOn.Value = false;
                }
                else
                {
                    rocket.throttle.throttlePercent.Value = Mathf.Clamp01(targetPercent / 100f);
                    rocket.throttle.throttleOn.Value = true;
                }
            }

            SafeMsgLog($"Smooth Throttle -> {targetPercent:0.#}%");
        }

        void ComputeOrbitBurnTelemetry(
            Rocket rocket,
            out double alt,
            out double ap,
            out double pe,
            out double vr,
            out double vt,
            out double r,
            out double planetRadius,
            out double mu,
            out double timeToAp,
            out bool pastApRecently,
            out bool hasAtmo,
            out double atmoHeight)
        {
            alt = 0.0;
            ap = 0.0;
            pe = 0.0;
            vr = 0.0;
            vt = 0.0;
            r = 1.0;
            planetRadius = 1.0;
            mu = 0.0;
            timeToAp = 0.0;
            pastApRecently = false;
            hasAtmo = false;
            atmoHeight = 0.0;

            if (rocket == null) return;

            SFS.WorldBase.Planet planet;
            Double2 pos;
            Double2 vel;
            Double2 upD;
            Double2 rightD;

            if (TryGetLivePlanetaryKinematics(rocket, out planet, out pos, out vel, out upD, out rightD))
            {
                r = pos.magnitude;
            }
            else
            {
                Location loc = rocket.location.Value;
                planet = loc.planet;
                pos = loc.position;
                vel = loc.velocity;
                r = pos.magnitude;
                if (r >= 1.0)
                {
                    upD = new Double2(pos.x / r, pos.y / r);
                    rightD = new Double2(upD.y, -upD.x);
                }
                else
                {
                    upD = Double2.up;
                    rightD = Double2.right;
                }
            }

            if (r < 1.0)
            {
                alt = rocket.location.Value.Height;
                ap = alt;
                pe = alt;
                return;
            }

            double rx = pos.x;
            double ry = pos.y;
            double vx = vel.x;
            double vy = vel.y;

            planetRadius = (planet != null && planet.Radius > 1.0)
                ? planet.Radius
                : Math.Max(1.0, r - rocket.location.Value.Height);
            alt = r - planetRadius;
            hasAtmo = planet != null && planet.HasAtmospherePhysics;
            atmoHeight = hasAtmo ? planet.AtmosphereHeightPhysics : 0.0;

            vr = upD.x * vx + upD.y * vy;
            vt = rightD.x * vx + rightD.y * vy;

            double gAtR = SfsReflectionHelper.GetPlanetGravityAtRadius(planet, r, planetRadius);
            mu = gAtR * r * r;
            SfsReflectionHelper.ComputeOrbitalElements(rx, ry, vx, vy, r, planetRadius, gAtR, out ap, out pe);

            double v2 = vx * vx + vy * vy;
            double h = rx * vy - ry * vx;
            double energy = 0.5 * v2 - mu / r;
            if (mu <= 0.0 || energy >= -1e-9 || double.IsInfinity(ap))
            {
                timeToAp = 0.0;
                pastApRecently = true;
                return;
            }

            double a = -mu / (2.0 * energy);
            double n = Math.Sqrt(mu / (a * a * a));
            if (n <= 1e-12)
            {
                timeToAp = 0.0;
                pastApRecently = true;
                return;
            }

            double ex = (vy * h) / mu - (rx / r);
            double ey = (-vx * h) / mu - (ry / r);
            double e = Math.Sqrt(ex * ex + ey * ey);

            if (e < 1e-5)
            {
                timeToAp = 0.0;
                pastApRecently = vr < 0.0;
                return;
            }

            double cosNu = Math.Max(-1.0, Math.Min(1.0, (ex * rx + ey * ry) / (e * r)));
            double nu = Math.Acos(cosNu);
            if (vr < 0.0) nu = -nu;

            double halfNu = 0.5 * nu;
            double E = 2.0 * Math.Atan2(
                Math.Sqrt(Math.Max(0.0, 1.0 - e)) * Math.Sin(halfNu),
                Math.Sqrt(1.0 + e) * Math.Cos(halfNu));
            double M = E - e * Math.Sin(E);

            if (vr >= 0.0)
            {
                timeToAp = Math.Max(0.0, Math.PI - M) / n;
                pastApRecently = false;
            }
            else
            {
                double mPastAp = Math.PI + M;
                bool suborbitalOrNearAp =
                    pe < (hasAtmo ? atmoHeight : 0.0) ||
                    mPastAp < 0.35 ||
                    alt >= ap - Math.Max(3000.0, 0.15 * Math.Max(0.0, ap));

                if (suborbitalOrNearAp)
                {
                    timeToAp = 0.0;
                    pastApRecently = true;
                }
                else
                {
                    timeToAp = Math.Max(0.0, Math.PI - M) / n;
                    pastApRecently = false;
                }
            }
        }

        void EstimateOrbitBurnTimeAndDv(
            Rocket rocket,
            double alt,
            double ap,
            double pe,
            double targetPe,
            double planetRadius,
            double mu,
            out double dvReq,
            out double tBurn,
            out double availFuelMass,
            out int activeEngines)
        {
            double refAp = Math.Max(ap, alt);
            double ra = planetRadius + refAp;
            double rpCur = planetRadius + pe;
            double rpTgt = planetRadius + Math.Min(targetPe, refAp);

            double vCur = Math.Sqrt(Math.Max(0.0, mu * (2.0 / ra - 2.0 / Math.Max(1.0, ra + rpCur))));
            double vReq = Math.Sqrt(Math.Max(0.0, mu * (2.0 / ra - 2.0 / Math.Max(1.0, ra + rpTgt))));
            dvReq = Math.Max(0.0, vReq - vCur);

            ComputeActiveEnginePhysics(
                rocket,
                GetRocketThrustAxis(rocket),
                out double maxThrust,
                out _,
                out double maxMassFlow,
                out double ve,
                out double liveMass,
                out availFuelMass,
                out activeEngines,
                out _);

            if (maxThrust > 1e-4 && liveMass > 0.05)
            {
                if (ve > 10.0 && maxMassFlow > 1e-6)
                {
                    double mFinal = liveMass * Math.Exp(-dvReq / ve);
                    tBurn = Math.Max(0.0, (liveMass - mFinal) / maxMassFlow);
                }
                else
                {
                    tBurn = (liveMass * dvReq) / maxThrust;
                }
            }
            else
            {
                double gFallback = Math.Max(1.0, mu / (ra * ra));
                tBurn = dvReq / Math.Max(5.0, gFallback * 1.5);
            }
        }

        IEnumerator ExecuteMakeOrbit(float modeVal, float customPeMeters)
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

            bool isCircular = modeVal < 0.5f;
            ComputeOrbitBurnTelemetry(
                rocket,
                out double alt,
                out double ap,
                out double pe,
                out double vr,
                out double vt,
                out double r,
                out double planetRadius,
                out double mu,
                out double timeToAp,
                out bool pastApRecently,
                out bool hasAtmo,
                out double atmoHeight);

            double targetPe;
            if (isCircular)
            {
                targetPe = ap;
                if (hasAtmo && ap > atmoHeight)
                    targetPe = Math.Max(targetPe, atmoHeight + 2000.0);
            }
            else
            {
                targetPe = Math.Max(0.0, (double)customPeMeters);
            }

            if (pe >= targetPe || double.IsInfinity(ap))
            {
                SetRocketThrottle(rocket, 0f);
                SafeMsgLog(Localization.T("Orbit sudah tercapai!", "Target orbit already achieved!"));
                yield break;
            }

            // Phase 1: Coasting & Pre-Align to Apoapsis
            SetRocketThrottle(rocket, 0f);

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isPassiveOrbitWaiting = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    isPassiveOrbitWaiting = false;
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                }

                ComputeOrbitBurnTelemetry(
                    rocket,
                    out alt,
                    out ap,
                    out pe,
                    out vr,
                    out vt,
                    out r,
                    out planetRadius,
                    out mu,
                    out timeToAp,
                    out pastApRecently,
                    out hasAtmo,
                    out atmoHeight);

                if (isCircular && hasAtmo && alt < atmoHeight && ap > atmoHeight)
                    targetPe = Math.Max(ap, atmoHeight + 2000.0);

                if (pe >= targetPe || double.IsInfinity(ap))
                {
                    isPassiveOrbitWaiting = false;
                    SetRocketThrottle(rocket, 0f);
                    SafeMsgLog(Localization.T("Orbit sudah tercapai!", "Target orbit already achieved!"));
                    yield break;
                }

                EstimateOrbitBurnTimeAndDv(
                    rocket, alt, ap, pe, targetPe, planetRadius, mu,
                    out double dvReq, out double tBurn, out _, out _);

                double halfBurn = tBurn * 0.5;
                double igniteLead = halfBurn + 1.0;
                double alignLead = halfBurn + 8.0;

                if (pastApRecently || timeToAp <= igniteLead)
                {
                    isPassiveOrbitWaiting = false;
                    break;
                }

                isPassiveOrbitWaiting = timeToAp > alignLead + 12.0;

                double timeUntilBurn = Math.Max(0.0, timeToAp - halfBurn);

                if (timeToAp <= alignLead)
                {
                    if (IsOnRailsTimewarp() && SFS.World.WorldTime.main != null)
                    {
                        if (FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                        {
                            DualFlightTimewarpPatch.SyncPhysicsWarpIndex(SFS.World.WorldTime.main, 3.0);
                            SFS.World.WorldTime.main.SetState(3.0, true, false);
                        }
                        else
                        {
                            SFS.World.WorldTime.main.StopTimewarp(false);
                        }
                    }

                    if (Math.Abs(vt) > 10.0)
                    {
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = (vt >= 0.0 ? 1f : -1f) * 90f;
                    }
                    else
                    {
                        currentSteering = SteeringMode.Prograde;
                    }

                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = Localization.T(
                            $"Menyelaraskan Horizontal | Burn dalam {timeUntilBurn:0.0} dtk",
                            $"Aligning Horizontal | Burn in {timeUntilBurn:0.0} s");
                    }
                }
                else if (CanUpdateDetailText())
                {
                    CurrentDetailText = Localization.T(
                        $"Menunggu Burn Orbit | Ap: {SfsReflectionHelper.FormatMeters(ap)} | Burn dalam {timeUntilBurn:0.0} dtk",
                        $"Waiting Orbit Burn | Ap: {SfsReflectionHelper.FormatMeters(ap)} | Burn in {timeUntilBurn:0.0} s");
                }

                yield return null;
            }

            isPassiveOrbitWaiting = false;

            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

            if (IsOnRailsTimewarp())
            {
                yield return StartCoroutine(DropTimewarpOnceAndYield());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            }

            rocket = GetControlledRocket();
            if (rocket == null) yield break;

            // Phase 2: Closed-Loop Orbital Insertion Burn (Horizontal + V-Speed Hold)
            isExecutingOrbitBurn = true;
            ComputeOrbitBurnTelemetry(
                rocket,
                out alt,
                out ap,
                out pe,
                out vr,
                out vt,
                out r,
                out planetRadius,
                out mu,
                out timeToAp,
                out pastApRecently,
                out hasAtmo,
                out atmoHeight);

            float burnDirSign = vt >= 0.0 ? 1f : -1f;
            currentSteering = SteeringMode.FixedPitch;
            targetFixedPitch = burnDirSign * 90f;

            double burnTargetPe = isCircular
                ? (hasAtmo && ap > atmoHeight ? Math.Max(ap, atmoHeight + 2000.0) : ap)
                : targetPe;

            double minSpread = double.MaxValue;
            string stopReason = "";

            SafeMsgLog(Localization.T(
                $"Memulai Burn Orbit (Target Pe: {SfsReflectionHelper.FormatMeters(burnTargetPe)})",
                $"Starting Orbit Burn (Target Pe: {SfsReflectionHelper.FormatMeters(burnTargetPe)})"));

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                {
                    isExecutingOrbitBurn = false;
                    yield break;
                }

                rocket = GetControlledRocket();
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        isExecutingOrbitBurn = false;
                        yield break;
                    }
                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        isExecutingOrbitBurn = false;
                        yield break;
                    }
                }

                ComputeOrbitBurnTelemetry(
                    rocket,
                    out alt,
                    out ap,
                    out pe,
                    out vr,
                    out vt,
                    out r,
                    out planetRadius,
                    out mu,
                    out timeToAp,
                    out pastApRecently,
                    out hasAtmo,
                    out atmoHeight);

                if (Math.Abs(vt) > 15.0)
                    burnDirSign = vt >= 0.0 ? 1f : -1f;

                float pitchMag = 90f;
                if (vr < 0.0)
                {
                    float upBias = Mathf.Clamp((float)(-vr * 0.4), 0f, 22f);
                    pitchMag = 90f - upBias;
                }
                else if (vr > 5.0)
                {
                    float downBias = Mathf.Clamp((float)((vr - 5.0) * 0.15), 0f, 10f);
                    pitchMag = 90f + downBias;
                }
                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = burnDirSign * pitchMag;

                EstimateOrbitBurnTimeAndDv(
                    rocket, alt, ap, pe, burnTargetPe, planetRadius, mu,
                    out double dvReq, out _, out double availFuelMass, out int activeEngines);

                bool infiniteFuel = false;
                try
                {
                    if (SandboxSettings.main != null && SandboxSettings.main.settings != null)
                        infiniteFuel = SandboxSettings.main.settings.infiniteFuel;
                }
                catch { }

                if (double.IsInfinity(ap))
                {
                    stopReason = Localization.T("Lintasan lepas terdeteksi, memotong mesin.", "Escape trajectory reached, cutting engine.");
                    break;
                }

                double minSafePe = hasAtmo ? atmoHeight + 2000.0 : 2000.0;
                double vCirc = Math.Sqrt(Math.Max(0.0, mu / Math.Max(1.0, r)));
                double vTan = Math.Abs(vt);
                double dvCircularRem = Math.Max(0.0, vCirc - vTan);
                double spread = Math.Max(0.0, ap - pe);

                if (isCircular)
                {
                    if (pe >= minSafePe && spread < minSpread)
                        minSpread = spread;

                    if (pe >= minSafePe && spread <= 600.0)
                        break;

                    if (pe >= minSafePe && minSpread < 50000.0 && spread > minSpread + 250.0)
                        break;

                    if (pe >= alt - 300.0 && pe >= minSafePe && vTan >= vCirc)
                        break;

                    double runawayApCap = Math.Max(burnTargetPe, alt) + Math.Max(15000.0, burnTargetPe * 0.25);
                    if (pe >= minSafePe && ap > runawayApCap)
                    {
                        stopReason = Localization.T(
                            "Batas aman Ap tercapai, menghentikan burn sirkularisasi.",
                            "Safe Ap ceiling reached, ending circularization burn.");
                        break;
                    }
                }
                else
                {
                    if (pe >= burnTargetPe - 100.0)
                        break;

                    if (pe >= alt - 250.0 && pe >= minSafePe && ap > Math.Max(burnTargetPe, alt) + 5000.0)
                    {
                        stopReason = Localization.T(
                            "Pe mendekati ketinggian saat ini; mesin dimatikan agar Ap tidak terus naik.",
                            "Pe reached current altitude; cutting engine to prevent runaway Ap.");
                        break;
                    }
                }

                if (activeEngines > 0 && !infiniteFuel && availFuelMass <= 1e-4)
                {
                    stopReason = Localization.T("Bahan bakar habis saat Make Orbit.", "Out of fuel during Make Orbit.");
                    break;
                }

                if (TryGetAttitudeStatus(rocket, out float angleErr, out _) &&
                    Mathf.Abs(angleErr) > 35f &&
                    timeToAp > 3.0 &&
                    !pastApRecently)
                {
                    SetRocketThrottle(rocket, 0f);
                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = Localization.T(
                            $"Menyelaraskan Horizontal ({angleErr:0.#}°) | dV: {(isCircular ? dvCircularRem : dvReq):0} m/s",
                            $"Aligning Horizontal ({angleErr:0.#}°) | dV: {(isCircular ? dvCircularRem : dvReq):0} m/s");
                    }
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                float throttle = 1.0f;
                if (isCircular)
                {
                    if (dvCircularRem < 35.0 || (pe >= minSafePe && spread < 4000.0))
                    {
                        float fDv = (float)Math.Max(0.0, Math.Min(1.0, dvCircularRem / 35.0));
                        float fSpread = pe >= minSafePe
                            ? (float)Math.Max(0.0, Math.Min(1.0, spread / 4000.0))
                            : 1.0f;
                        throttle = Mathf.Lerp(0.08f, 1.0f, Math.Min(fDv, fSpread));
                    }
                }
                else
                {
                    double peRem = Math.Max(0.0, burnTargetPe - pe);
                    if (dvReq < 35.0 || peRem < 2000.0)
                    {
                        float fDv = (float)Math.Max(0.0, Math.Min(1.0, dvReq / 35.0));
                        float fPe = (float)Math.Max(0.0, Math.Min(1.0, peRem / 2000.0));
                        throttle = Mathf.Lerp(0.10f, 1.0f, Math.Min(fDv, fPe));
                    }
                }

                SetRocketThrottle(rocket, throttle);

                if (CanUpdateDetailText())
                {
                    double dispDv = isCircular ? dvCircularRem : dvReq;
                    CurrentDetailText = Localization.T(
                        $"Burn Orbit | Pe: {SfsReflectionHelper.FormatMeters(pe)} / {SfsReflectionHelper.FormatMeters(burnTargetPe)} | Ap: {SfsReflectionHelper.FormatMeters(ap)} | dV: {dispDv:0} m/s",
                        $"Orbit Burn | Pe: {SfsReflectionHelper.FormatMeters(pe)} / {SfsReflectionHelper.FormatMeters(burnTargetPe)} | Ap: {SfsReflectionHelper.FormatMeters(ap)} | dV: {dispDv:0} m/s");
                }

                yield return new WaitForFixedUpdate();
            }

            isExecutingOrbitBurn = false;
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

            // Phase 3: Clean Engine Cutoff
            rocket = GetControlledRocket();
            SetRocketThrottle(rocket, 0f);

            if (!string.IsNullOrEmpty(stopReason))
                SafeMsgLog(stopReason);

            SafeMsgLog(Localization.T(
                $"Orbit Selesai! Ap: {SfsReflectionHelper.FormatMeters(ap)} | Pe: {SfsReflectionHelper.FormatMeters(pe)}",
                $"Orbit Complete! Ap: {SfsReflectionHelper.FormatMeters(ap)} | Pe: {SfsReflectionHelper.FormatMeters(pe)}"));
        }

        IEnumerator ExecuteMechazillaCatch(FlightCommand cmd, bool isStarship)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            ResetAutoLandState();

            yield return StartCoroutine(WaitForActiveRocket(5f));
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            SfsReflectionHelper.TryResolveLandmark(
                rocket,
                "Launchpad",
                launchpadAngleRad,
                launchPlanetName,
                launchpadCaptured,
                out string resolvedBaseName,
                out double baseAngleRad,
                out double baseTerrainH);

            SFS.WorldBase.Planet startPlanet = rocket.location != null ? rocket.location.Value.planet : null;
            SfsReflectionHelper.GetPlanetAtmosphereInfo(startPlanet, out bool startHasAtmo, out _);

            landIsCatchMode = true;
            landCatchIsStarship = isStarship;
            landCatchUseTowerLink = Mathf.RoundToInt(cmd.Value4) == 0;
            landCatchHeightParam = cmd.Value;
            landCatchOffsetX = Mathf.Clamp(cmd.Value2, -50f, 50f);
            landCatchDescentSpeed = cmd.Value3 > 0.1f ? Mathf.Clamp(cmd.Value3, 0.4f, 3.0f) : 1.0f;
            landCatchHoverGateTimer = 0f;
            landCatchHoverGateActive = false;
            landCatchCaptureStableTimer = 0f;
            landCatchSignalSent = false;
            landCatchLinkedTowerRocket = null;
            landCatchBaseAngleRad = baseAngleRad;
            landCatchBaseTerrainHeight = baseTerrainH;

            landTargetAngleRad = baseAngleRad;
            landTargetTerrainHeight = baseTerrainH;
            landResolvedName = landCatchUseTowerLink ? "Mechazilla" : resolvedBaseName;

            AutoLandMode reqMode = isStarship ? AutoLandMode.StarshipBellyflop : AutoLandMode.Normal;
            landRequestedMode = reqMode;
            landEffectiveMode = reqMode;
            if (isStarship && !startHasAtmo)
            {
                landEffectiveMode = AutoLandMode.Normal;
                landCatchIsStarship = false;
                SafeMsgLog(Localization.T(
                    "Starship Catch butuh atmosfer -> otomatis pakai SuperHeavy Catch.",
                    "Starship Catch needs atmosphere -> auto-switched to SuperHeavy Catch."));
            }

            landTouchdownSpeed = Mathf.Clamp(landCatchDescentSpeed, 0.4f, 3.0f);
            RefreshLandingComponentCache(rocket);
            autoLandActive = true;

            string label = isStarship ? "Starship Catch" : "Super Heavy Catch";
            string tgtTxt = landCatchUseTowerLink ? "Mechazilla Link (Fallback Pad)" : $"{resolvedBaseName} @{landCatchHeightParam:0.#}m";
            SafeMsgLog($"{label} -> {tgtTxt}");

            while (autoLandActive)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        if (!landCompleted)
                            ResetAutoLandState();
                        break;
                    }
                }

                yield return null;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
            }
        }

        IEnumerator ExecuteMechazillaTowerLink(FlightCommand cmd)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            isRunningMechazillaTowerLink = true;

            try
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                Rocket rocket = GetControlledRocket();
                if (rocket == null) yield break;

                double armOffsetY = Mathf.Clamp(cmd.Value, -50f, 50f);
                double armOffsetX = Mathf.Clamp(cmd.Value2, -50f, 50f);
                int triggerAction = Mathf.RoundToInt(cmd.Value3);
                float boxRadius = cmd.Value4 > 0.2f ? Mathf.Clamp(cmd.Value4, 0.5f, 15f) : 2.5f;

                if (cmd.TargetParts != null && cmd.TargetParts.Count > 0)
                    ResolveSingleCommandParts(cmd, rocket);

                bool hasCachedLocalOffset = false;
                double cachedArmDeltaRadius = 0.0;
                double cachedArmDeltaAngleRad = 0.0;

                SafeMsgLog(Localization.T(
                    "Mechazilla Tower Link aktif & memantau posisi lengan!",
                    "Mechazilla Tower Link active & tracking arm anchor!"));

                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null || rocket.location == null)
                        yield break;

                    SFS.WorldBase.Planet planet = rocket.location.Value.planet;
                    if (planet == null)
                    {
                        yield return null;
                        continue;
                    }

                    double planetRadius = Math.Max(1.0, planet.Radius);
                    SFS.Parts.Part anchorPart = BoundProbePart;
                    Double2 rocketGlobalPos = (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                        ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                        : rocket.location.Value.position;
                    Double2 anchorGlobalPos = rocketGlobalPos;

                    if (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null)
                    {
                        if (cmd.TargetParts != null && cmd.TargetParts.Count > 0 &&
                            (!resolvedPartTargets.TryGetValue(cmd, out List<Component> armTargets) || armTargets == null || armTargets.Count == 0))
                        {
                            ResolveSingleCommandParts(cmd, rocket);
                        }

                        Vector3 sumWorldPos = Vector3.zero;
                        int validCount = 0;
                        SFS.Parts.Part firstArmPart = null;

                        if (resolvedPartTargets.TryGetValue(cmd, out List<Component> targets) && targets != null)
                        {
                            for (int i = 0; i < targets.Count; i++)
                            {
                                Component comp = targets[i];
                                if (comp == null || comp.transform == null) continue;
                                sumWorldPos += comp.transform.position;
                                validCount++;
                                if (firstArmPart == null && comp is SFS.Parts.Part p)
                                    firstArmPart = p;
                            }
                        }

                        if (validCount > 0)
                        {
                            Vector3 avgPos = sumWorldPos / validCount;
                            anchorGlobalPos = WorldView.ToGlobalPosition(new Vector2(avgPos.x, avgPos.y));
                            if (firstArmPart != null)
                                anchorPart = firstArmPart;
                        }
                        else if (BoundProbePart != null && BoundProbePart.transform != null)
                        {
                            Vector3 pPos = BoundProbePart.transform.position;
                            anchorGlobalPos = WorldView.ToGlobalPosition(new Vector2(pPos.x, pPos.y));
                        }

                        double rMag = rocketGlobalPos.magnitude;
                        double aMag = anchorGlobalPos.magnitude;
                        if (rMag > 1.0 && aMag > 1.0)
                        {
                            cachedArmDeltaRadius = aMag - rMag;
                            cachedArmDeltaAngleRad = SfsReflectionHelper.WrapAngleRadians(
                                Math.Atan2(anchorGlobalPos.y, anchorGlobalPos.x) - Math.Atan2(rocketGlobalPos.y, rocketGlobalPos.x));
                            hasCachedLocalOffset = true;
                        }
                    }
                    else if (hasCachedLocalOffset && rocketGlobalPos.magnitude > 1.0)
                    {
                        double baseAng = Math.Atan2(rocketGlobalPos.y, rocketGlobalPos.x) + cachedArmDeltaAngleRad;
                        double baseRad = rocketGlobalPos.magnitude + cachedArmDeltaRadius;
                        anchorGlobalPos = new Double2(baseRad * Math.Cos(baseAng), baseRad * Math.Sin(baseAng));
                    }

                    double anchorAngleRad = Math.Atan2(anchorGlobalPos.y, anchorGlobalPos.x);
                    double targetAngleRad = anchorAngleRad - (armOffsetX / planetRadius);
                    double terrainHeight = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, targetAngleRad);
                    double armAltAboveTerrain = Math.Max(1.0, (anchorGlobalPos.magnitude - planetRadius - terrainHeight) + armOffsetY);

                    MechazillaCatchCoordinator.RegisterOrUpdateTower(
                        this,
                        rocket,
                        anchorPart,
                        planet,
                        targetAngleRad,
                        terrainHeight,
                        armAltAboveTerrain,
                        armOffsetX,
                        armOffsetY,
                        triggerAction,
                        boxRadius);

                    if (MechazillaCatchCoordinator.TryGetTowerState(this, out MechazillaCatchCoordinator.TowerAnchorState towerState) &&
                        towerState != null)
                    {
                        if (towerState.CatchRequested)
                        {
                            if (triggerAction == 0)
                            {
                                if (cmd.TargetParts != null && cmd.TargetParts.Count > 0)
                                    ActivateTargetedParts(cmd, rocket);
                            }
                            else if (triggerAction == 1)
                            {
                                ActivateNextStage(rocket);
                            }

                            MechazillaCatchCoordinator.MarkArmsTriggered(rocket);
                            SafeMsgLog(Localization.T(
                                "Mechazilla: Lengan menutup menangkap roket!",
                                "Mechazilla: Chopsticks closing to catch!"));
                        }
                        else if (towerState.ArmsTriggered && (Time.unscaledTime - towerState.LastArmsTriggeredUnscaledTime) >= 8.0f)
                        {
                            MechazillaCatchCoordinator.ResetTriggerForNextVehicle(rocket);
                        }

                        if (CanUpdateDetailText())
                        {
                            if (towerState.ArmsTriggered)
                            {
                                float rem = Mathf.Max(0f, 8.0f - (Time.unscaledTime - towerState.LastArmsTriggeredUnscaledTime));
                                CurrentDetailText = $"Mechazilla Caught! | Cooldown:{rem:0.0}s";
                            }
                            else
                            {
                                CurrentDetailText = $"Mechazilla Ready | ArmH:{armAltAboveTerrain:0.#}m | Waiting...";
                            }
                        }
                    }

                    yield return null;
                }
            }
            finally
            {
                isRunningMechazillaTowerLink = false;
                MechazillaCatchCoordinator.UnregisterTower(this);
            }
        }

    }
}
