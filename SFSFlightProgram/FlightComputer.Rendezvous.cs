using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace SFSFlightProgram
{
    public enum DockingPhase
    {
        Idle = 0,
        PhasingSetup = 1,
        WaitTransferWindow = 2,
        TransferBurn = 3,
        InterceptCoast = 4,
        MidCourseTrim = 5,
        RelVelKill = 6,
        RcsFlyAround = 7,
        RcsStandoffAlign = 8,
        RcsFinalApproach = 9,
        MagneticCapture = 10,
        Docked = 11,
        RcsBaySlideIn = 12
    }

    public partial class FlightComputer
    {
        public bool isExecutingRendezvous = false;
        public DockingPhase currentDockingPhase = DockingPhase.Idle;
        public Rocket dockTargetRocket = null;
        public DockingPortModule dockTargetPort = null;
        public DockingPortModule dockMyPort = null;
        public bool dockHoldStandoffOnly = false;
        public bool rcsTranslationOverrideActive = false;
        public float rcsCmdHoriz = 0f;
        public float rcsCmdVert = 0f;

        public double dockDistM = 0.0;
        public double dockRelSpeedMs = 0.0;
        public double dockLateralErrM = 0.0;
        public float dockPortAngleErrDeg = 0f;
        public double dockTimeToBurnSec = 0.0;
        public double dockPredictedCloseAppM = 0.0;
        double dockCoastBrakeLeadSec = 22.0;
        public string dockTargetPortLabel = "";
        public int dockTargetPortIndex = -1;
        public SavedPortSignature dockTargetPortSig = default(SavedPortSignature);
        public float dockCustomHoldDistM = 0f;
        public string dockStatusText = "";
        public string dockLastErrorText = "";

        float dockPwmPhase = 0f;

        public void SetDockingTargetPort(Rocket targetRocket, DockingPortModule targetPort)
        {
            dockTargetRocket = targetRocket;
            dockTargetPort = targetPort;
            dockTargetPortLabel = "";
            dockTargetPortIndex = -1;
            dockTargetPortSig = default(SavedPortSignature);
            dockLastErrorText = "";

            if (targetRocket != null && targetPort != null && targetRocket.partHolder != null)
            {
                try
                {
                    dockTargetPortSig = RendezvousMath.CapturePortSignature(targetRocket, targetPort);
                    if (dockTargetPortSig.IsValid)
                    {
                        dockTargetPortIndex = dockTargetPortSig.ModuleIndex;
                        if (!string.IsNullOrEmpty(dockTargetPortSig.PortLabel))
                            dockTargetPortLabel = dockTargetPortSig.PortLabel;
                    }
                }
                catch { }
            }

            RefreshLiveDockingTelemetry(GetControlledRocket() ?? GetActivePlayerRocket());
        }

        public void SetDockingMyPort(DockingPortModule myPort)
        {
            dockMyPort = myPort;
            dockLastErrorText = "";
            RefreshLiveDockingTelemetry(GetControlledRocket() ?? GetActivePlayerRocket());
        }

        public void ClearDockingSelection()
        {
            dockTargetRocket = null;
            dockTargetPort = null;
            dockMyPort = null;
            dockTargetPortLabel = "";
            dockTargetPortIndex = -1;
            dockTargetPortSig = default(SavedPortSignature);
            dockCustomHoldDistM = 0f;
            dockDistM = 0.0;
            dockRelSpeedMs = 0.0;
            dockLateralErrM = 0.0;
            dockPortAngleErrDeg = 0f;
            dockTimeToBurnSec = 0.0;
            dockPredictedCloseAppM = 0.0;
            dockLastErrorText = "";
            if (!isExecutingRendezvous)
                dockStatusText = "";
        }

        public void EnsureDefaultMyPort(Rocket rocket)
        {
            if (rocket == null)
            {
                dockMyPort = null;
                return;
            }

            if (dockMyPort != null && dockMyPort.Rocket == rocket && !RendezvousMath.IsPortOccupied(dockMyPort))
                return;

            List<DockingPortInfo> myFree = RendezvousMath.GetUnoccupiedPorts(rocket);
            DockingPortInfo? best = RendezvousMath.SelectBestDefaultPort(myFree);
            dockMyPort = best.HasValue ? best.Value.PortModule : null;
        }

        void RebindTargetPortAfterLoad()
        {
            if (dockTargetRocket == null || dockTargetRocket.partHolder == null)
                return;

            if (dockTargetPort != null && dockTargetPort.Rocket == dockTargetRocket && !RendezvousMath.IsPortOccupied(dockTargetPort))
                return;

            try
            {
                if (dockTargetPortSig.IsValid)
                {
                    DockingPortInfo? sigMatch = RendezvousMath.ResolvePortFromSignature(dockTargetRocket, dockTargetPortSig);
                    if (sigMatch.HasValue && sigMatch.Value.PortModule != null)
                    {
                        dockTargetPort = sigMatch.Value.PortModule;
                        if (!string.IsNullOrEmpty(sigMatch.Value.PortLabel))
                            dockTargetPortLabel = sigMatch.Value.PortLabel;
                        return;
                    }
                }

                DockingPortModule[] mods = dockTargetRocket.partHolder.GetModules<DockingPortModule>();
                if (mods != null && dockTargetPortIndex >= 0 && dockTargetPortIndex < mods.Length)
                {
                    DockingPortModule candidate = mods[dockTargetPortIndex];
                    if (candidate != null && !RendezvousMath.IsPortOccupied(candidate))
                    {
                        dockTargetPort = candidate;
                        return;
                    }
                }

                List<DockingPortInfo> free = RendezvousMath.GetUnoccupiedPorts(dockTargetRocket);
                if (!string.IsNullOrEmpty(dockTargetPortLabel))
                {
                    for (int i = 0; i < free.Count; i++)
                    {
                        if (string.Equals(free[i].PortLabel, dockTargetPortLabel, StringComparison.Ordinal))
                        {
                            dockTargetPort = free[i].PortModule;
                            return;
                        }
                    }
                }

                DockingPortInfo? best = RendezvousMath.SelectBestDefaultPort(free);
                if (best.HasValue)
                    dockTargetPort = best.Value.PortModule;
            }
            catch { }
        }

        bool HasAnyRcsModuleWithFuel(Rocket rocket, out string failReason)
        {
            failReason = "";
            if (rocket == null || rocket.partHolder == null)
            {
                failReason = Localization.T(
                    "RCS thruster atau bahan bakar tidak tersedia",
                    "RCS thrusters or fuel required");
                return false;
            }

            RcsModule[] modules = GetRcsModules(rocket);
            if (modules == null || modules.Length == 0)
            {
                failReason = Localization.T(
                    "RCS thruster atau bahan bakar tidak tersedia",
                    "RCS thrusters or fuel required");
                return false;
            }

            bool infiniteFuel = false;
            try
            {
                if (SandboxSettings.main != null && SandboxSettings.main.settings != null)
                    infiniteFuel = SandboxSettings.main.settings.infiniteFuel;
            }
            catch { infiniteFuel = false; }

            if (infiniteFuel)
            {
                for (int i = 0; i < modules.Length; i++)
                {
                    RcsModule m = modules[i];
                    if (m != null && m.gameObject != null && m.gameObject.activeInHierarchy &&
                        m.thrusters != null && m.thrusters.Count > 0)
                    {
                        return true;
                    }
                }
            }
            else if (HasUsableRcs(rocket))
            {
                return true;
            }

            failReason = Localization.T(
                "RCS thruster atau bahan bakar tidak tersedia",
                "RCS thrusters or fuel required");
            return false;
        }

        public bool ValidateDockingReadiness(Rocket rocket, out string reason)
        {
            reason = "";
            if (rocket == null)
            {
                reason = Localization.T("Tidak ada roket aktif", "No active vessel");
                return false;
            }

            EnsureDefaultMyPort(rocket);
            if (dockMyPort == null || dockMyPort.Rocket != rocket || RendezvousMath.IsPortOccupied(dockMyPort))
            {
                reason = Localization.T(
                    "Tidak ada docking port kosong di roket ini",
                    "No unoccupied docking port on active vessel");
                return false;
            }

            if (dockTargetRocket == null ||
                GameManager.main == null ||
                GameManager.main.rockets == null ||
                !GameManager.main.rockets.Contains(dockTargetRocket) ||
                dockTargetRocket == rocket)
            {
                reason = Localization.T(
                    "Pilih docking port target",
                    "Select target docking port");
                return false;
            }

            RebindTargetPortAfterLoad();
            if (dockTargetPort == null ||
                dockTargetPort.Rocket != dockTargetRocket ||
                RendezvousMath.IsPortOccupied(dockTargetPort))
            {
                reason = Localization.T(
                    "Docking port target sudah terpakai",
                    "Docking port occupied");
                return false;
            }

            if (!RendezvousMath.TryGetRocketGlobalKinematics(rocket, out Planet myPlanet, out Double2 myPos, out _, out bool myLoaded) ||
                !RendezvousMath.TryGetRocketGlobalKinematics(dockTargetRocket, out Planet tgtPlanet, out Double2 tgtPos, out _, out bool tgtLoaded))
            {
                reason = Localization.T(
                    "Data orbit tidak valid",
                    "Orbital state unavailable");
                return false;
            }

            if (myPlanet != tgtPlanet)
            {
                reason = Localization.T(
                    "Target berada di planet berbeda",
                    "Target orbiting different body");
                return false;
            }

            if (!HasAnyRcsModuleWithFuel(rocket, out reason))
                return false;

            double dist = (tgtPos - myPos).magnitude;
            if (dist > 5000.0 || !myLoaded || !tgtLoaded)
            {
                double safeFloor = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                if (!RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out _, out double myPeAlt, out int myDir) ||
                    myPeAlt <= safeFloor * 0.85)
                {
                    reason = Localization.T(
                        "Capai orbit stabil terlebih dahulu",
                        "Achieve stable orbit first");
                    return false;
                }

                if (!RendezvousMath.GetOrbitalKinematics(dockTargetRocket, out _, out _, out _, out _, out _, out _, out _, out _, out int tgtDir))
                {
                    reason = Localization.T(
                        "Orbit target tidak stabil",
                        "Target trajectory not closed");
                    return false;
                }

                if (myDir != tgtDir)
                {
                    reason = Localization.T(
                        "Arah orbit target berlawanan",
                        "Target orbit is retrograde");
                    return false;
                }
            }

            return true;
        }

        public bool TryStartAutoDock(bool holdStandoffOnly, out string failReason)
        {
            Rocket rocket = GetControlledRocket() ?? GetActivePlayerRocket();
            if (!ValidateDockingReadiness(rocket, out failReason))
            {
                dockLastErrorText = failReason;
                SafeMsgLog(failReason);
                return false;
            }

            Rocket savedTargetRocket = dockTargetRocket;
            DockingPortModule savedTargetPort = dockTargetPort;
            DockingPortModule savedMyPort = dockMyPort;
            string savedTgtLabel = dockTargetPortLabel;
            int savedTgtIdx = dockTargetPortIndex;
            float savedHoldDist = dockCustomHoldDistM;

            ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);

            dockTargetRocket = savedTargetRocket;
            dockTargetPort = savedTargetPort;
            dockMyPort = savedMyPort;
            dockTargetPortLabel = savedTgtLabel;
            dockTargetPortIndex = savedTgtIdx;
            dockCustomHoldDistM = savedHoldDist;
            dockHoldStandoffOnly = holdStandoffOnly;
            dockLastErrorText = "";

            boundRocket = rocket;
            isExecutingRendezvous = true;
            currentDockingPhase = DockingPhase.RelVelKill;
            rcsTranslationOverrideActive = false;
            rcsCmdHoriz = 0f;
            rcsCmdVert = 0f;
            dockPwmPhase = 0f;
            dockTimeToBurnSec = 0.0;
            dockPredictedCloseAppM = 0.0;

            IsArmedWaiting = false;
            IsRunning = true;
            HasFinishedProgram = false;
            StatusState = MonitorStatusState.Running;
            StatusBadge = holdStandoffOnly ? "Hold" : "Auto Dock";
            CurrentPhaseName = "Rendezvous";
            CurrentRunningText = holdStandoffOnly ? "Rendezvous" : "Auto Dock";
            CurrentDetailText = "";
            UpcomingQueue.Clear();

            EnsurePhysicsTimewarpOnly();
            FlightMonitorUI.RefreshDisplay();

            programRoutine = StartCoroutine(ExecuteAutoDockCoroutine());
            return true;
        }

        public void SwitchStandoffHoldToAutoDock()
        {
            if (!isExecutingRendezvous) return;
            dockHoldStandoffOnly = false;
            StatusBadge = "Auto Dock";
            CurrentRunningText = "Auto Dock";
            Debug.Log("[SFSFlightProgram][Docking] Mode switched -> Full Auto-Dock");
            FlightMonitorUI.RefreshDisplay();
        }

        public void AbortAutoDock(bool clearSelection)
        {
            Rocket rocket = GetControlledRocket() ?? GetActivePlayerRocket();
            Rocket savedTgtR = dockTargetRocket;
            DockingPortModule savedTgtP = dockTargetPort;
            DockingPortModule savedMyP = dockMyPort;
            string savedTgtLbl = dockTargetPortLabel;
            int savedTgtIdx = dockTargetPortIndex;

            bool wasActive = isExecutingRendezvous;
            isPassiveOrbitWaiting = false;
            ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: true);

            if (clearSelection)
            {
                ClearDockingSelection();
            }
            else
            {
                dockTargetRocket = savedTgtR;
                dockTargetPort = savedTgtP;
                dockMyPort = savedMyP;
                dockTargetPortLabel = savedTgtLbl;
                dockTargetPortIndex = savedTgtIdx;
            }

            if (wasActive)
            {
                IsArmedWaiting = false;
                IsRunning = false;
                HasFinishedProgram = true;
                StatusState = MonitorStatusState.Aborted;
                StatusBadge = "Aborted";
                CurrentRunningText = Localization.T("Docking dibatalkan", "Docking aborted");
                CurrentDetailText = "";
                dockStatusText = Localization.T("Docking dibatalkan", "Docking aborted");
                Debug.Log("[SFSFlightProgram][Docking] Docking aborted");
                SafeMsgLog(Localization.T("Docking dibatalkan", "Docking aborted"));
            }

            FlightMonitorUI.RefreshDisplay();
        }

        void ResetRendezvousExecutionState()
        {
            isExecutingRendezvous = false;
            currentDockingPhase = DockingPhase.Idle;
            dockHoldStandoffOnly = false;
            rcsTranslationOverrideActive = false;
            rcsCmdHoriz = 0f;
            rcsCmdVert = 0f;
            dockPwmPhase = 0f;
            isPassiveOrbitWaiting = false;
            dockTimeToBurnSec = 0.0;
            dockPredictedCloseAppM = 0.0;
            dockCoastBrakeLeadSec = 22.0;
        }

        public void RefreshLiveDockingTelemetry(Rocket rocket)
        {
            if (rocket == null || dockTargetRocket == null)
            {
                dockDistM = 0.0;
                dockRelSpeedMs = 0.0;
                dockLateralErrM = 0.0;
                dockPortAngleErrDeg = 0f;
                dockTimeToBurnSec = 0.0;
                dockPredictedCloseAppM = 0.0;
                return;
            }

            try
            {
                if (!RendezvousMath.TryGetRocketGlobalKinematics(rocket, out Planet myP, out Double2 myGPos, out Double2 myGVel, out bool myLoaded) ||
                    !RendezvousMath.TryGetRocketGlobalKinematics(dockTargetRocket, out Planet tgtP, out Double2 tgtGPos, out Double2 tgtGVel, out bool tgtLoaded))
                {
                    return;
                }

                DockingPortInfo myInfo = default(DockingPortInfo);
                DockingPortInfo tgtInfo = default(DockingPortInfo);
                bool hasMyPort = dockMyPort != null && RendezvousMath.TryGetPortInfo(rocket, dockMyPort, out myInfo);
                bool hasTgtPort = dockTargetPort != null && RendezvousMath.TryGetPortInfo(dockTargetRocket, dockTargetPort, out tgtInfo);

                if (myLoaded && tgtLoaded && hasMyPort && hasTgtPort)
                {
                    Vector2 delta = tgtInfo.WorldPosUnity - myInfo.WorldPosUnity;
                    dockDistM = delta.magnitude;
                    dockRelSpeedMs = (tgtInfo.GlobalVel - myInfo.GlobalVel).magnitude;

                    Vector2 approachAxis = -tgtInfo.OutwardNormalUnity;
                    float axial = Vector2.Dot(delta, approachAxis);
                    Vector2 lat = delta - approachAxis * axial;
                    dockLateralErrM = lat.magnitude;
                    dockPortAngleErrDeg = Mathf.Abs(Vector2.SignedAngle(myInfo.OutwardNormalUnity, approachAxis));
                    dockTimeToBurnSec = 0.0;
                    dockPredictedCloseAppM = dockDistM;
                }
                else
                {
                    dockDistM = (tgtGPos - myGPos).magnitude;
                    dockRelSpeedMs = (tgtGVel - myGVel).magnitude;
                    dockLateralErrM = 0.0;
                    dockPortAngleErrDeg = 0f;

                    if (myP != null && myP == tgtP &&
                        RendezvousMath.SolveRendezvousPhaseWindow(myP, rocket, dockTargetRocket, GetCurrentWorldTime(), out RendezvousWindowPlan plan))
                    {
                        dockTimeToBurnSec = plan.TimeToWindowSec;
                    }
                }
            }
            catch { }
        }

        public string GetShortDockPhaseTag()
        {
            switch (currentDockingPhase)
            {
                case DockingPhase.PhasingSetup: return "Phasing";
                case DockingPhase.WaitTransferWindow: return "Wait";
                case DockingPhase.TransferBurn: return "Burn";
                case DockingPhase.InterceptCoast: return "Coast";
                case DockingPhase.MidCourseTrim: return "Trim";
                case DockingPhase.RelVelKill: return "RelVel";
                case DockingPhase.RcsFlyAround: return "FlyArnd";
                case DockingPhase.RcsBaySlideIn: return "SlideIn";
                case DockingPhase.RcsStandoffAlign: return "Align";
                case DockingPhase.RcsFinalApproach: return "Apprch";
                case DockingPhase.MagneticCapture: return "Capture";
                case DockingPhase.Docked: return "Docked";
                default: return "Idle";
            }
        }

        public bool IsRendezvousPassiveOrbitCoast()
        {
            if (!isExecutingRendezvous)
                return false;

            Rocket r = GetControlledRocket() ?? GetActivePlayerRocket();
            if (r == null)
                return false;

            if (r.throttle != null && (r.throttle.throttleOn.Value || r.throttle.throttlePercent.Value > 0.005f))
                return false;

            bool passivePhase =
                (currentDockingPhase == DockingPhase.WaitTransferWindow && dockTimeToBurnSec > 35.0) ||
                (currentDockingPhase == DockingPhase.InterceptCoast && dockDistM > 2500.0 && dockTimeToBurnSec > Math.Max(45.0, dockCoastBrakeLeadSec + 20.0));

            if (!passivePhase)
                return false;

            try
            {
                Location loc = r.location != null ? r.location.Value : default(Location);
                Double2 pos = (r.physics != null && r.physics.PhysicsMode && WorldView.main != null && r.rb2d != null)
                    ? WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass)
                    : loc.position;
                double rMag = pos.magnitude;
                if (rMag < 1.0)
                    return false;

                double planetR = loc.planet != null ? Math.Max(1.0, loc.planet.Radius) : Math.Max(1.0, rMag - loc.Height);
                double alt = rMag - planetR;
                double atmoH = InterplanetaryMath.GetPlanetAtmosphereHeight(loc.planet, out bool hasAtmo);
                double twH = (loc.planet != null && loc.planet.data != null && loc.planet.data.basics != null)
                    ? Math.Max(0.0, loc.planet.data.basics.timewarpHeight)
                    : 0.0;
                double safeAlt = Math.Max(twH, hasAtmo ? Math.Max(0.0, atmoH) : 0.0) + 1000.0;
                return alt > safeAlt;
            }
            catch
            {
                return false;
            }
        }

        static void EnsurePhysicsTimewarpOnly()
        {
            try
            {
                WorldTime wt = WorldTime.main;
                if (wt == null) return;
                if (!wt.realtimePhysics.Value)
                {
                    wt.StopTimewarp(false);
                    if (!wt.realtimePhysics.Value)
                        wt.SetState(1.0, true, false);
                }
            }
            catch { }
        }

        static void EnforceDockingRealtime1x()
        {
            try
            {
                WorldTime wt = WorldTime.main;
                if (wt == null) return;
                if (!wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - 1.0) > 0.05)
                {
                    wt.StopTimewarp(false);
                    if (!wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - 1.0) > 0.05)
                        wt.SetState(1.0, true, false);
                }
            }
            catch { }
        }

        void ApplyRendezvousAutoWarp(Rocket rocket, double remainingSec, double brakeLeadSec, bool allowRailsWarp)
        {
            WorldTime wt = WorldTime.main;
            if (wt == null || rocket == null || !IsPlayerFocusedRocket(rocket))
            {
                isPassiveOrbitWaiting = false;
                return;
            }

            bool throttleOff = rocket.throttle == null ||
                               !rocket.throttle.throttleOn.Value ||
                               rocket.throttle.throttlePercent.Value <= 0.005f;
            bool otherNeedsRealtime = FlightComputerManager.AnyOtherComputerNeedsRealtime(this);
            double timeToAction = Math.Max(0.0, remainingSec - brakeLeadSec);

            bool canRails = allowRailsWarp &&
                            throttleOff &&
                            remainingSec > 45.0 &&
                            timeToAction > 20.0 &&
                            !otherNeedsRealtime &&
                            IsRendezvousPassiveOrbitCoast();

            if (canRails)
            {
                isPassiveOrbitWaiting = true;
                if (rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value)
                    rocket.arrowkeys.rcs.Value = false;
                currentSteering = SteeringMode.Manual;

                float dtReal = Time.unscaledDeltaTime > 0.001f ? Time.unscaledDeltaTime : 0.02f;
                double guardCap = Math.Max(5.0, (timeToAction - 10.0) / Math.Max(0.05, dtReal * 4.0));
                double maxDes = Math.Min(25000.0, Math.Min(timeToAction / 3.0, guardCap));
                maxDes = Math.Max(5.0, maxDes);
                double tier = SnapInterplanetaryWarpTier(maxDes);
                if (wt.realtimePhysics.Value || Math.Abs(wt.timewarpSpeed - tier) > 0.5)
                    SetInterplanetaryWarpState(wt, tier, realtime: false);
            }
            else if (timeToAction > 8.0)
            {
                isPassiveOrbitWaiting = false;
                if (!wt.realtimePhysics.Value || wt.timewarpSpeed < 1.1)
                    SetInterplanetaryWarpState(wt, 3.0, realtime: true);
            }
            else if (timeToAction <= 6.0)
            {
                isPassiveOrbitWaiting = false;
                EnforceDockingRealtime1x();
            }
            else
            {
                isPassiveOrbitWaiting = false;
                EnsurePhysicsTimewarpOnly();
            }
        }

        void SetRcsWorldCommand(Vector2 worldDir)
        {
            rcsTranslationOverrideActive = true;
            rcsCmdHoriz = IsFinite(worldDir.x) ? worldDir.x : 0f;
            rcsCmdVert = IsFinite(worldDir.y) ? worldDir.y : 0f;
        }

        void StopAllPropulsionForDocking(Rocket rocket, bool turnRcsOff)
        {
            isPassiveOrbitWaiting = false;
            rcsTranslationOverrideActive = false;
            rcsCmdHoriz = 0f;
            rcsCmdVert = 0f;
            currentSteering = SteeringMode.Manual;
            rcsAttitudeHoldActive = false;
            currentTurnOutput = 0f;

            if (rocket != null && HasControlAuthorityForSelf(rocket))
            {
                if (rocket.throttle != null)
                {
                    rocket.throttle.throttleOn.Value = false;
                    rocket.throttle.throttlePercent.Value = 0f;
                }
                if (rocket.arrowkeys != null)
                {
                    rocket.arrowkeys.turnAxis.Value = 0f;
                    if (turnRcsOff)
                        rocket.arrowkeys.rcs.Value = false;
                }
                ClearRcsThrustOutput(rocket);
            }
        }

        float EstimateRcsLinearAccel(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null) return 1.0f;
            double massTon = 10.0;
            try
            {
                double m = rocket.mass != null ? rocket.mass.GetMass() : 0.0;
                if (!IsFinite(m) || m <= 0.05)
                    m = (rocket.rb2d != null && IsFinite(rocket.rb2d.mass)) ? rocket.rb2d.mass : 10.0;
                massTon = Math.Max(0.2, m);
            }
            catch { massTon = 10.0; }

            RcsModule[] mods = GetRcsModules(rocket);
            double maxPerAxisForce = 0.0;
            for (int i = 0; i < mods.Length; i++)
            {
                RcsModule rm = mods[i];
                if (rm == null || !rm.gameObject.activeInHierarchy || rm.thrusters == null) continue;
                int dirs = Math.Max(1, rm.thrusters.Count / 4);
                maxPerAxisForce += Math.Max(0.1, rm.thrust) * 9.8 * dirs;
            }

            float accel = (float)(maxPerAxisForce / massTon);
            return IsFinite(accel) ? Mathf.Clamp(accel, 0.2f, 12.0f) : 1.0f;
        }

        double EstimateMainEngineAccel(Rocket rocket) => ComputeMainEngineAccelInternal(rocket, includeOffEngines: false);

        double GetPotentialMaxThrustAccel(Rocket rocket)
        {
            double live = ComputeMainEngineAccelInternal(rocket, includeOffEngines: false);
            if (live >= 0.05) return live;
            return ComputeMainEngineAccelInternal(rocket, includeOffEngines: true);
        }

        double ComputeMainEngineAccelInternal(Rocket rocket, bool includeOffEngines)
        {
            if (rocket == null || rocket.partHolder == null) return 0.0;
            double massTon = 10.0;
            try
            {
                double m = rocket.mass != null ? rocket.mass.GetMass() : 0.0;
                if (!IsFinite(m) || m <= 0.05)
                    m = (rocket.rb2d != null && IsFinite(rocket.rb2d.mass)) ? rocket.rb2d.mass : 10.0;
                massTon = Math.Max(0.2, m);
            }
            catch { massTon = 10.0; }

            double totalForce = 0.0;
            Vector2 thrustAxis = GetRocketThrustAxis(rocket);
            try
            {
                EngineModule[] engines = rocket.partHolder.GetModules<EngineModule>();
                if (engines != null)
                {
                    for (int i = 0; i < engines.Length; i++)
                    {
                        EngineModule em = engines[i];
                        if (em == null || !em.gameObject.activeInHierarchy) continue;
                        if (!includeOffEngines && (em.engineOn == null || !em.engineOn.Value)) continue;
                        bool canFlow = em.source == null || em.source.CanFlow(silentRcsLogger);
                        if (!canFlow) continue;
                        Vector2 wf = ComputeEngineWorldForce(em, 1f);
                        double aligned = Vector2.Dot(wf, thrustAxis);
                        if (aligned > 0.0) totalForce += aligned;
                    }
                }
            }
            catch { }

            return IsFinite(totalForce) ? Math.Max(0.0, totalForce / massTon) : 0.0;
        }

        bool EnsureRendezvousMainEngineReady(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null) return false;
            try
            {
                EngineModule[] engines = rocket.partHolder.GetModules<EngineModule>();
                if (engines == null || engines.Length == 0) return false;

                Vector2 thrustAxis = GetRocketThrustAxis(rocket);
                bool anyAlreadyOn = false;
                for (int i = 0; i < engines.Length; i++)
                {
                    EngineModule em = engines[i];
                    if (em == null || !em.gameObject.activeInHierarchy) continue;
                    if (em.engineOn == null || !em.engineOn.Value) continue;
                    bool canFlow = em.source == null || em.source.CanFlow(silentRcsLogger);
                    if (!canFlow) continue;
                    if (Vector2.Dot(ComputeEngineWorldForce(em, 1f), thrustAxis) > 0.0)
                    {
                        anyAlreadyOn = true;
                        break;
                    }
                }
                if (anyAlreadyOn) return true;

                int activated = 0;
                for (int i = 0; i < engines.Length; i++)
                {
                    EngineModule em = engines[i];
                    if (em == null || !em.gameObject.activeInHierarchy || em.engineOn == null) continue;
                    bool canFlow = em.source == null || em.source.CanFlow(silentRcsLogger);
                    if (!canFlow) continue;
                    if (Vector2.Dot(ComputeEngineWorldForce(em, 1f), thrustAxis) > 0.0)
                    {
                        em.engineOn.Value = true;
                        activated++;
                    }
                }

                if (activated > 0)
                {
                    Debug.Log($"[SFSFlightProgram][Docking] Auto-ignited {activated} main engine(s)");
                    return true;
                }
            }
            catch { }
            return false;
        }

        static void SetDockingMainThrottle(Rocket rocket, float throttle)
        {
            if (rocket == null || rocket.throttle == null) return;
            if (throttle > 0.005f)
            {
                rocket.throttle.throttlePercent.Value = Mathf.Clamp01(throttle);
                rocket.throttle.throttleOn.Value = true;
            }
            else
            {
                rocket.throttle.throttleOn.Value = false;
                rocket.throttle.throttlePercent.Value = 0f;
            }
        }

        double GetCurrentThrustAccel(Rocket rocket)
        {
            if (rocket == null || rocket.throttle == null || !rocket.throttle.throttleOn.Value)
                return 0.0;
            float thr = Mathf.Clamp01(rocket.throttle.throttlePercent.Value);
            if (thr <= 0.005f)
                return 0.0;
            return Math.Max(0.0, EstimateMainEngineAccel(rocket) * thr);
        }

        Vector2 SnapWorldDirToMatchingRcs(Rocket rocket, Vector2 desiredWorldDir)
        {
            if (rocket == null || rocket.partHolder == null || desiredWorldDir.sqrMagnitude < 1e-6f)
                return Vector2.zero;

            Vector2 dir = desiredWorldDir.normalized;
            RcsModule[] mods = GetRcsModules(rocket);
            for (int i = 0; i < mods.Length; i++)
            {
                RcsModule m = mods[i];
                if (m == null || m.transform == null || m.thrusters == null) continue;
                float thresh = IsFinite(m.directionAngleThreshold) && m.directionAngleThreshold > 1f
                    ? m.directionAngleThreshold
                    : 35f;
                for (int t = 0; t < m.thrusters.Count; t++)
                {
                    var th = m.thrusters[t];
                    if (th == null) continue;
                    Vector2 tWorld = Transform_Utility.TransformVectorUnscaled(m.transform, th.thrustNormal);
                    if (tWorld.sqrMagnitude > 1e-6f && Vector2.Angle(tWorld, dir) <= thresh)
                        return dir;
                }
            }

            Vector2 up = ((Vector2)rocket.partHolder.transform.up).normalized;
            if (up.sqrMagnitude < 1e-4f) up = Vector2.up;
            Vector2 right = new Vector2(up.y, -up.x);
            float dotUp = Vector2.Dot(dir, up);
            float dotRight = Vector2.Dot(dir, right);
            return Mathf.Abs(dotUp) >= Mathf.Abs(dotRight)
                ? (dotUp >= 0f ? up : -up)
                : (dotRight >= 0f ? right : -right);
        }

        Vector2 ComputeRcsWorldVelocityCommand(
            Rocket rocket,
            Vector2 vErrWorld,
            float deadbandMs,
            float fullBurstErrMs,
            float dt)
        {
            float mag = vErrWorld.magnitude;
            if (!IsFinite(mag) || mag <= deadbandMs)
            {
                dockPwmPhase = 0f;
                return Vector2.zero;
            }

            Vector2 dir = SnapWorldDirToMatchingRcs(rocket, vErrWorld / mag);
            if (dir.sqrMagnitude < 1e-4f)
                return Vector2.zero;

            float aRcs = EstimateRcsLinearAccel(rocket);
            float effectiveFull = Mathf.Max(fullBurstErrMs, aRcs * 0.22f);
            float duty = Mathf.Clamp01((mag - deadbandMs * 0.5f) / Mathf.Max(0.05f, effectiveFull));

            if (duty >= 0.75f)
                return dir;

            dockPwmPhase += Mathf.Max(0.005f, dt) * 8.0f;
            if (dockPwmPhase >= 1.0f)
                dockPwmPhase -= Mathf.Floor(dockPwmPhase);

            float minDuty = 0.22f;
            if (duty < minDuty && mag > deadbandMs)
                duty = minDuty;

            return dockPwmPhase <= duty ? dir : Vector2.zero;
        }

        bool CheckDockingCompleted(Rocket rocket, int preDockPartCount = 0)
        {
            bool myOccupied = dockMyPort != null && RendezvousMath.IsPortOccupied(dockMyPort);
            bool targetOccupied = dockTargetPort != null && RendezvousMath.IsPortOccupied(dockTargetPort);
            bool targetMergedRocket = rocket != null && dockTargetRocket != null && dockTargetRocket == rocket;
            bool targetMergedPort = rocket != null && dockTargetPort != null && dockTargetPort.Rocket == rocket;
            bool myMergedToTarget = dockMyPort != null && dockTargetRocket != null && dockMyPort.Rocket == dockTargetRocket;

            bool targetGone = dockTargetRocket == null ||
                              !dockTargetRocket ||
                              GameManager.main == null ||
                              GameManager.main.rockets == null ||
                              !GameManager.main.rockets.Contains(dockTargetRocket);
            bool partCountGrew = rocket != null &&
                                 rocket.partHolder != null &&
                                 rocket.partHolder.parts != null &&
                                 preDockPartCount > 0 &&
                                 rocket.partHolder.parts.Count > preDockPartCount;

            return myOccupied ||
                   targetOccupied ||
                   targetMergedRocket ||
                   targetMergedPort ||
                   myMergedToTarget ||
                   (targetGone && (dockDistM < 25.0 || partCountGrew));
        }

        void CompleteDockingCleanly(Rocket rocket, string cachedTargetName = null)
        {
            string tgtName = !string.IsNullOrEmpty(cachedTargetName)
                ? cachedTargetName
                : RendezvousMath.GetRocketDisplayName(dockTargetRocket, "Target Vessel");
            StopAllPropulsionForDocking(rocket, turnRcsOff: true);
            ResetRendezvousExecutionState();
            currentDockingPhase = DockingPhase.Docked;
            IsRunning = false;
            HasFinishedProgram = true;
            StatusState = MonitorStatusState.Completed;
            StatusBadge = "Docked";
            string msg = Localization.T($"Terhubung dengan {tgtName}", $"Docked with {tgtName}");
            CurrentRunningText = msg;
            CurrentDetailText = "";
            dockStatusText = msg;
            dockDistM = 0.0;
            dockRelSpeedMs = 0.0;
            dockLateralErrM = 0.0;
            dockPortAngleErrDeg = 0f;

            Debug.Log($"[SFSFlightProgram][Docking] Docked with {tgtName}");
            SafeMsgLog(msg);
            FlightMonitorUI.RefreshDisplay();
        }

        void FailDockingCleanly(Rocket rocket, string reason)
        {
            EnforceDockingRealtime1x();
            StopAllPropulsionForDocking(rocket, turnRcsOff: true);
            ResetRendezvousExecutionState();
            IsRunning = false;
            HasFinishedProgram = true;
            StatusState = MonitorStatusState.Aborted;
            StatusBadge = "Aborted";
            CurrentRunningText = reason;
            CurrentDetailText = "";
            dockStatusText = reason;
            dockLastErrorText = reason;

            Debug.LogWarning($"[SFSFlightProgram][Docking] Aborted: {reason}");
            SafeMsgLog(reason);
            FlightMonitorUI.RefreshDisplay();
        }

        IEnumerator ExecuteAutoDockCoroutine()
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            Rocket initRocket = GetControlledRocket() ?? GetActivePlayerRocket();
            int preDockPartCount = (initRocket != null && initRocket.partHolder != null && initRocket.partHolder.parts != null)
                ? initRocket.partHolder.parts.Count
                : 0;
            string cachedTargetName = RendezvousMath.GetRocketDisplayName(dockTargetRocket, "Target Vessel");

            DockingPhase loggedPhase = DockingPhase.Idle;
            bool phase1Braking = false;
            bool phase1ClosingPush = false;
            bool inRetreatGuard = false;
            bool relVelBrakeGateOpen = false;
            bool relVelCloseGateOpen = false;
            double nextRcsDiagLogTime = -999.0;
            double rcsStallTimer = 0.0;
            DockingBayPlan cachedBayPlan = default(DockingBayPlan);
            double nextBayPlanTime = -999.0;
            bool bayPlanLogged = false;
            float bayGateSignedLat = 0f;

            bool routingInitialized = false;
            bool transferBurnSolved = false;
            bool transferBurnStarted = false;
            bool transferBurnGateOpen = false;
            double transferPlannedDv = 0.0;
            double transferBurnHorizon = 600.0;
            double transferPropDvApplied = 0.0;
            double transferEstBurnSec = 10.0;
            double transferSlewStartWt = 0.0;
            double transferBurnIgniteWt = 0.0;
            double transferStartPeAlt = 0.0;
            double transferZeroThrustTimer = 0.0;
            double prevSimClosestM = double.MaxValue;
            double nextSimPollTime = -999.0;

            bool coastMidCourseChecked = false;
            bool coastInit = false;
            double coastStartRemainSec = 0.0;
            double coastMinDistSeen = double.MaxValue;
            double nextCoastSimTime = -999.0;
            double coastCachedDist = double.MaxValue;
            double coastCachedTClose = 0.0;
            double coastCachedRelVel = 0.0;

            bool trimSolved = false;
            bool trimStarted = false;
            bool trimIsReintercept = false;
            bool trimBurnGateOpen = false;
            Double2 trimDirWorld = Double2.up;
            double trimDvMag = 0.0;
            double trimAppliedDv = 0.0;
            double trimPlannedTofSec = 120.0;
            double trimEstBurnSec = 10.0;
            double trimSlewStartWt = 0.0;
            double trimIgniteWt = 0.0;
            double trimStartPeAlt = 0.0;
            double trimZeroThrustTimer = 0.0;
            double trimBestClose = double.MaxValue;
            bool trimProbeOk = false;

            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                    yield break;

                Rocket rocket = GetControlledRocket() ?? GetActivePlayerRocket();
                if (CheckDockingCompleted(rocket, preDockPartCount))
                {
                    CompleteDockingCleanly(rocket, cachedTargetName);
                    yield break;
                }

                if (rocket == null || !HasControlAuthorityForSelf(rocket))
                {
                    FailDockingCleanly(rocket, Localization.T(
                        "Kehilangan kendali roket",
                        "Control authority lost"));
                    yield break;
                }

                if (dockTargetRocket == null ||
                    GameManager.main == null ||
                    GameManager.main.rockets == null ||
                    !GameManager.main.rockets.Contains(dockTargetRocket) ||
                    dockMyPort == null ||
                    dockMyPort.Rocket != rocket ||
                    RendezvousMath.IsPortOccupied(dockMyPort))
                {
                    FailDockingCleanly(rocket, Localization.T(
                        "Target atau docking port hilang",
                        "Target or docking port lost"));
                    yield break;
                }

                RebindTargetPortAfterLoad();
                if (dockTargetPort == null ||
                    dockTargetPort.Rocket != dockTargetRocket ||
                    RendezvousMath.IsPortOccupied(dockTargetPort))
                {
                    FailDockingCleanly(rocket, Localization.T(
                        "Docking port target sudah terpakai",
                        "Docking port occupied"));
                    yield break;
                }

                if (!TryGetLivePlanetaryKinematics(rocket, out Planet myPlanet, out Double2 myGPos, out Double2 myGVel, out Double2 upD, out _) ||
                    !RendezvousMath.TryGetRocketGlobalKinematics(dockTargetRocket, out Planet tgtPlanet, out Double2 tgtGPos, out Double2 tgtGVel, out bool tgtLoaded))
                {
                    yield return null;
                    continue;
                }

                if (myPlanet != tgtPlanet)
                {
                    FailDockingCleanly(rocket, Localization.T(
                        "Target pindah ke planet berbeda",
                        "Target left planetary SOI"));
                    yield break;
                }

                bool myLoaded = RendezvousMath.IsRocketLoadedInPhysics(rocket);
                Double2 rRelGlobal = tgtGPos - myGPos;
                Double2 vRelGlobal = myGVel - tgtGVel;
                double globalDist = rRelGlobal.magnitude;
                double globalRelSpd = vRelGlobal.magnitude;
                Vector2 localUp = upD.ToVector2;

                if (!routingInitialized)
                {
                    routingInitialized = true;
                    if (globalDist <= 5000.0 && myLoaded && tgtLoaded)
                    {
                        currentDockingPhase = DockingPhase.RelVelKill;
                    }
                    else
                    {
                        if (!RendezvousMath.SolveRendezvousPhaseWindow(myPlanet, rocket, dockTargetRocket, GetCurrentWorldTime(), out RendezvousWindowPlan initPlan))
                        {
                            FailDockingCleanly(rocket, Localization.T(
                                "Capai orbit stabil terlebih dahulu",
                                "Achieve stable orbit first"));
                            yield break;
                        }
                        currentDockingPhase = initPlan.NeedsPhasingOrbit
                            ? DockingPhase.PhasingSetup
                            : DockingPhase.WaitTransferWindow;
                    }
                }

                if (currentDockingPhase != loggedPhase)
                {
                    loggedPhase = currentDockingPhase;
                    Debug.Log($"[SFSFlightProgram][Docking] Phase -> {loggedPhase}");
                }

                if (currentDockingPhase == DockingPhase.PhasingSetup)
                {
                    dockDistM = globalDist;
                    dockRelSpeedMs = globalRelSpd;

                    if (globalDist <= 5000.0 && myLoaded && tgtLoaded)
                    {
                        EnsurePhysicsTimewarpOnly();
                        currentDockingPhase = DockingPhase.RelVelKill;
                        continue;
                    }

                    EnsurePhysicsTimewarpOnly();
                    double safeFloor = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                    if (!RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out double apAlt, out double peAlt, out _))
                    {
                        FailDockingCleanly(rocket, Localization.T("Capai orbit stabil terlebih dahulu", "Achieve stable orbit first"));
                        yield break;
                    }

                    if (!RendezvousMath.SolveRendezvousPhaseWindow(myPlanet, rocket, dockTargetRocket, GetCurrentWorldTime(), out RendezvousWindowPlan phPlan))
                    {
                        currentDockingPhase = DockingPhase.WaitTransferWindow;
                        continue;
                    }

                    double periodDiffFrac = Math.Abs(phPlan.SelfPeriodSec - phPlan.TargetPeriodSec) / Math.Max(1.0, phPlan.TargetPeriodSec);
                    if (periodDiffFrac >= 0.045 || !phPlan.NeedsPhasingOrbit)
                    {
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttleOn.Value = false;
                            rocket.throttle.throttlePercent.Value = 0f;
                        }
                        currentDockingPhase = DockingPhase.WaitTransferWindow;
                        continue;
                    }

                    bool lowerOrbit = phPlan.PhasingDvMs < 0.0;
                    if (lowerOrbit && peAlt <= safeFloor + 2000.0)
                    {
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttleOn.Value = false;
                            rocket.throttle.throttlePercent.Value = 0f;
                        }
                        currentDockingPhase = DockingPhase.WaitTransferWindow;
                        continue;
                    }

                    currentSteering = lowerOrbit ? SteeringMode.Retrograde : SteeringMode.Prograde;
                    if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                        rocket.arrowkeys.rcs.Value = true;

                    bool aligned = TryGetAttitudeStatus(rocket, out float angErr, out _) && Math.Abs(angErr) <= 6.0f;
                    if (aligned && rocket.throttle != null)
                    {
                        EnsureRendezvousMainEngineReady(rocket);
                        float thr = Mathf.Clamp((float)(Math.Abs(phPlan.PhasingDvMs) / 40.0), 0.12f, 0.75f);
                        SetDockingMainThrottle(rocket, thr);
                    }
                    else
                    {
                        SetDockingMainThrottle(rocket, 0f);
                    }

                    dockTimeToBurnSec = 0.0;
                    dockStatusText = Localization.T("Orbit phasing", "Phasing orbit");
                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"Ap {SfsReflectionHelper.FormatMeters(apAlt)}   Pe {SfsReflectionHelper.FormatMeters(peAlt)}   dT {FmtInvariant(periodDiffFrac * 100.0, "0.0")}%";
                    yield return null;
                    continue;
                }

                if (currentDockingPhase == DockingPhase.WaitTransferWindow)
                {
                    dockDistM = globalDist;
                    dockRelSpeedMs = globalRelSpd;

                    if (globalDist <= 5000.0 && myLoaded && tgtLoaded)
                    {
                        EnsurePhysicsTimewarpOnly();
                        currentDockingPhase = DockingPhase.RelVelKill;
                        continue;
                    }

                    if (!RendezvousMath.SolveRendezvousPhaseWindow(myPlanet, rocket, dockTargetRocket, GetCurrentWorldTime(), out RendezvousWindowPlan wPlan))
                    {
                        EnforceDockingRealtime1x();
                        FailDockingCleanly(rocket, Localization.T("Capai orbit stabil terlebih dahulu", "Achieve stable orbit first"));
                        yield break;
                    }

                    if (wPlan.NeedsPhasingOrbit)
                    {
                        EnsurePhysicsTimewarpOnly();
                        currentDockingPhase = DockingPhase.PhasingSetup;
                        continue;
                    }

                    if (wPlan.TimeToWindowSec <= 30.0)
                    {
                        SetDockingMainThrottle(rocket, 0f);
                        EnsureRendezvousMainEngineReady(rocket);
                    }
                    EstimateBurnDurationForDv(rocket, Math.Abs(wPlan.TransferDvMs), out double tBurnEst, out _, out _);
                    double halfBurn = 0.5 * tBurnEst;
                    double waitRem = Math.Max(0.0, wPlan.TimeToWindowSec - halfBurn);
                    dockTimeToBurnSec = waitRem;

                    if (waitRem <= 12.0)
                    {
                        EnsurePhysicsTimewarpOnly();
                        transferBurnSolved = false;
                        transferBurnStarted = false;
                        transferBurnGateOpen = false;
                        prevSimClosestM = double.MaxValue;
                        currentDockingPhase = DockingPhase.TransferBurn;
                        continue;
                    }

                    if (rocket.throttle != null)
                    {
                        rocket.throttle.throttleOn.Value = false;
                        rocket.throttle.throttlePercent.Value = 0f;
                    }

                    if (waitRem <= 25.0)
                    {
                        currentSteering = wPlan.TransferDvMs >= 0.0 ? SteeringMode.Prograde : SteeringMode.Retrograde;
                        if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                            rocket.arrowkeys.rcs.Value = true;
                    }
                    else
                    {
                        currentSteering = SteeringMode.Manual;
                        if (rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value)
                            rocket.arrowkeys.rcs.Value = false;
                    }

                    ApplyRendezvousAutoWarp(rocket, waitRem, 12.0, allowRailsWarp: true);

                    dockStatusText = $"Burn in {FormatCompactSeconds(waitRem)}";
                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"Dist {SfsReflectionHelper.FormatMeters(globalDist)}   dV {FmtInvariant(Math.Abs(wPlan.TransferDvMs), "0.0")} m/s";
                    yield return null;
                    continue;
                }

                if (currentDockingPhase == DockingPhase.TransferBurn)
                {
                    dockDistM = globalDist;
                    dockRelSpeedMs = globalRelSpd;

                    double nowWt = GetCurrentWorldTime();
                    double safeFloor = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                    double curPeAlt = safeFloor + 1000.0;
                    if (RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out _, out double peAltNow, out _))
                        curPeAlt = peAltNow;

                    if (!transferBurnSolved)
                    {
                        SetDockingMainThrottle(rocket, 0f);
                        EnsureRendezvousMainEngineReady(rocket);

                        RendezvousMath.SolveRendezvousPhaseWindow(myPlanet, rocket, dockTargetRocket, nowWt, out RendezvousWindowPlan bPlan);
                        transferBurnHorizon = Math.Max(180.0, bPlan.TransferTimeSec * 1.35);

                        if (RendezvousMath.SolveRendezvousBurnDv(
                            myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                            bPlan.TransferDvMs, bPlan.TransferTimeSec, safeFloor,
                            out double solvedDv, out double predClose, out double predT))
                        {
                            transferPlannedDv = solvedDv;
                            dockPredictedCloseAppM = predClose;
                            dockTimeToBurnSec = predT;
                        }
                        else
                        {
                            transferPlannedDv = bPlan.TransferDvMs;
                        }

                        EstimateBurnDurationForDv(rocket, Math.Abs(transferPlannedDv), out double estT, out _, out _);
                        transferEstBurnSec = Math.Max(2.0, estT);
                        transferPropDvApplied = 0.0;
                        transferBurnGateOpen = false;
                        transferSlewStartWt = nowWt;
                        transferBurnIgniteWt = nowWt;
                        transferStartPeAlt = curPeAlt;
                        transferZeroThrustTimer = 0.0;
                        prevSimClosestM = double.MaxValue;
                        transferBurnSolved = true;
                        nextSimPollTime = -999.0;
                        Debug.Log($"[SFSFlightProgram][Docking] TransferBurn planned dV={transferPlannedDv:0.0} m/s, predClose={dockPredictedCloseAppM:0} m, estT={transferEstBurnSec:0.0}s");
                    }

                    bool progradeBurn = transferPlannedDv >= 0.0;
                    double plannedMag = Math.Abs(transferPlannedDv);
                    double dtPhys = Math.Max(0.001, Math.Min(0.2, (double)Time.fixedDeltaTime));

                    double liveA = 0.0;
                    if (transferBurnStarted)
                    {
                        liveA = GetCurrentThrustAccel(rocket);
                        transferPropDvApplied += liveA * dtPhys;
                        if (rocket.throttle != null && rocket.throttle.throttleOn.Value && rocket.throttle.throttlePercent.Value > 0.02f && liveA < 0.05)
                        {
                            transferZeroThrustTimer += dtPhys;
                            if (transferZeroThrustTimer > 0.3)
                            {
                                EnsureRendezvousMainEngineReady(rocket);
                                transferZeroThrustTimer = 0.0;
                                Debug.Log("[SFSFlightProgram][Docking] Re-ignited main engines");
                            }
                        }
                        else
                        {
                            transferZeroThrustTimer = 0.0;
                        }
                    }

                    double dvRem = Math.Max(0.0, plannedMag - transferPropDvApplied);
                    if (transferBurnStarted && dvRem <= 2.5)
                        EnforceDockingRealtime1x();
                    else
                        EnsurePhysicsTimewarpOnly();

                    currentSteering = progradeBurn ? SteeringMode.Prograde : SteeringMode.Retrograde;
                    if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                        rocket.arrowkeys.rcs.Value = true;

                    bool hasAtt = TryGetAttitudeStatus(rocket, out float angErr, out float pitchRate);
                    float absOmega = Math.Max(Math.Abs(pitchRate), rocket.rb2d != null ? Math.Abs(rocket.rb2d.angularVelocity) : 0f);
                    if (!transferBurnGateOpen)
                    {
                        if (hasAtt && Math.Abs(angErr) <= 6.5f && absOmega <= 5.0f)
                            transferBurnGateOpen = true;
                    }
                    else
                    {
                        if (!hasAtt || Math.Abs(angErr) > 16.0f || absOmega > 15.0f)
                            transferBurnGateOpen = false;
                    }

                    double liveClosest = dockPredictedCloseAppM;
                    if (Time.unscaledTime >= nextSimPollTime)
                    {
                        nextSimPollTime = Time.unscaledTime + 0.05;
                        if (RendezvousMath.SimulateOrbitalRendezvousIntercept(
                            myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                            Double2.zero, transferBurnHorizon,
                            out double cDist, out double tClose, out _))
                        {
                            liveClosest = cDist;
                            dockPredictedCloseAppM = cDist;
                            dockTimeToBurnSec = tClose;
                        }
                    }

                    string exitReason = null;
                    if (plannedMag < 0.5)
                    {
                        exitReason = "NegligibleDv";
                    }
                    else if (!transferBurnStarted)
                    {
                        if ((nowWt - transferSlewStartWt) >= 30.0)
                            exitReason = $"AlignmentTimeout(noseErr={Math.Abs(angErr):0.0}deg, angVel={absOmega:0.0}deg/s)";
                    }
                    else
                    {
                        if (liveClosest < prevSimClosestM)
                            prevSimClosestM = liveClosest;

                        if (transferPropDvApplied >= plannedMag - 0.15)
                            exitReason = "TargetDvReached";
                        else if (liveClosest <= 600.0 && transferPropDvApplied >= Math.Max(0.5, plannedMag * 0.15))
                            exitReason = "BullseyeCloseApp";
                        else if (transferPropDvApplied >= Math.Max(1.0, plannedMag * 0.25) && liveClosest > prevSimClosestM * 1.05 + 250.0)
                            exitReason = "CloseAppMinPassed";
                        else if (curPeAlt <= safeFloor && curPeAlt < transferStartPeAlt - 50.0)
                            exitReason = $"PeSafeFloor({curPeAlt:0}m)";
                        else if ((nowWt - transferBurnIgniteWt) > Math.Max(15.0, transferEstBurnSec * 2.5 + 10.0))
                            exitReason = $"BurnTimeout({nowWt - transferBurnIgniteWt:0.0}s)";
                    }

                    if (exitReason != null)
                    {
                        SetDockingMainThrottle(rocket, 0f);
                        coastMidCourseChecked = false;
                        coastInit = false;
                        coastMinDistSeen = double.MaxValue;
                        nextCoastSimTime = -999.0;
                        currentDockingPhase = DockingPhase.InterceptCoast;
                        Debug.Log($"[SFSFlightProgram][Docking] TransferBurn complete (reason={exitReason}, applied={transferPropDvApplied:0.0}/{plannedMag:0.0} m/s, CloseApp={liveClosest:0} m)");
                        continue;
                    }

                    if (transferBurnGateOpen && rocket.throttle != null)
                    {
                        if (!transferBurnStarted)
                        {
                            EnsureRendezvousMainEngineReady(rocket);
                            transferBurnStarted = true;
                            transferBurnIgniteWt = nowWt;
                            transferZeroThrustTimer = 0.0;
                            transferStartPeAlt = curPeAlt;
                            prevSimClosestM = liveClosest;
                        }
                        double aMain = GetPotentialMaxThrustAccel(rocket);
                        float thr = dvRem < 15.0
                            ? Mathf.Clamp((float)(dvRem / Math.Max(6.0, aMain * 1.5)), 0.04f, 0.85f)
                            : 0.85f;
                        SetDockingMainThrottle(rocket, thr);
                    }
                    else
                    {
                        SetDockingMainThrottle(rocket, 0f);
                    }

                    dockStatusText = $"Transfer Burn   {FmtInvariant(transferPropDvApplied, "0")}/{FmtInvariant(plannedMag, "0")} m/s";
                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"dV {FmtInvariant(transferPropDvApplied, "0.0")}/{FmtInvariant(plannedMag, "0.0")} m/s   Approach {SfsReflectionHelper.FormatMeters(dockPredictedCloseAppM)}";
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                if (currentDockingPhase == DockingPhase.InterceptCoast)
                {
                    dockDistM = globalDist;
                    dockRelSpeedMs = globalRelSpd;

                    if (rocket.throttle != null && (rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value > 0f))
                        SetDockingMainThrottle(rocket, 0f);

                    if (globalDist < coastMinDistSeen)
                        coastMinDistSeen = globalDist;

                    double horizon = Math.Max(120.0, transferBurnHorizon);
                    if (!coastInit || Time.unscaledTime >= nextCoastSimTime)
                    {
                        nextCoastSimTime = Time.unscaledTime + 0.25;
                        if (RendezvousMath.SimulateOrbitalRendezvousIntercept(
                            myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                            Double2.zero, horizon,
                            out double simDist, out double simT, out _, out double simRelVel))
                        {
                            coastCachedDist = simDist;
                            coastCachedTClose = simT;
                            coastCachedRelVel = simRelVel;
                        }
                        else
                        {
                            coastCachedDist = globalDist;
                            coastCachedTClose = 0.0;
                            coastCachedRelVel = globalRelSpd;
                        }
                    }

                    double cDist = coastCachedDist;
                    double tClose = coastCachedTClose;
                    dockPredictedCloseAppM = cDist;
                    dockTimeToBurnSec = tClose;

                    if (!coastInit)
                    {
                        coastInit = true;
                        coastStartRemainSec = Math.Max(60.0, tClose);
                        coastMinDistSeen = globalDist;
                    }

                    double maxAvailAccel = GetPotentialMaxThrustAccel(rocket);
                    if (maxAvailAccel < 0.05)
                        maxAvailAccel = EstimateRcsLinearAccel(rocket);
                    RendezvousMath.EstimateRelativeBraking(coastCachedRelVel, maxAvailAccel, out double brakeTime, out double brakeDist);
                    double brakeLead = Math.Max(brakeTime * 1.15 + 14.0, 22.0);
                    dockCoastBrakeLeadSec = brakeLead;

                    bool exitToBrake =
                        tClose <= brakeLead ||
                        globalDist <= Math.Max(brakeDist * 1.35 + 400.0, 1800.0) ||
                        (globalDist > coastMinDistSeen + 500.0 && coastMinDistSeen < 10000.0);

                    if (exitToBrake)
                    {
                        isPassiveOrbitWaiting = false;
                        EnforceDockingRealtime1x();
                        RebindTargetPortAfterLoad();
                        phase1Braking = false;
                        phase1ClosingPush = false;
                        relVelBrakeGateOpen = false;
                        relVelCloseGateOpen = false;
                        currentDockingPhase = DockingPhase.RelVelKill;
                        Debug.Log($"[SFSFlightProgram][Docking] InterceptCoast -> RelVelKill (dist={globalDist:0}m, tClose={tClose:0.0}s, brakeLead={brakeLead:0.0}s)");
                        continue;
                    }

                    if (!coastMidCourseChecked &&
                        tClose > Math.Max(brakeTime + 45.0, 75.0) &&
                        tClose <= coastStartRemainSec * 0.65 &&
                        cDist > 1200.0)
                    {
                        coastMidCourseChecked = true;
                        double safeFloorTrim = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                        if (RendezvousMath.SolveShortArcOrbitalIntercept(
                            myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                            safeFloorTrim, 40.0,
                            out Double2 dvVecCheck, out double tofCheck, out double optCloseCheck) &&
                            dvVecCheck.magnitude >= 0.4 &&
                            optCloseCheck < cDist * 0.65)
                        {
                            isPassiveOrbitWaiting = false;
                            EnsurePhysicsTimewarpOnly();
                            EnsureRendezvousMainEngineReady(rocket);
                            double nowTrimWt = GetCurrentWorldTime();
                            trimIsReintercept = false;
                            trimDvMag = dvVecCheck.magnitude;
                            trimDirWorld = dvVecCheck / Math.Max(1e-9, dvVecCheck.magnitude);
                            trimAppliedDv = 0.0;
                            trimPlannedTofSec = Math.Max(40.0, tofCheck);
                            trimBurnGateOpen = false;
                            trimStarted = false;
                            trimProbeOk = false;
                            trimBestClose = cDist;
                            trimSlewStartWt = nowTrimWt;
                            trimIgniteWt = nowTrimWt;
                            trimZeroThrustTimer = 0.0;
                            trimStartPeAlt = safeFloorTrim + 1000.0;
                            if (RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out _, out double peTrimInit, out _))
                                trimStartPeAlt = peTrimInit;
                            EstimateBurnDurationForDv(rocket, trimDvMag, out double estTrimSec, out _, out _);
                            trimEstBurnSec = Math.Max(2.0, estTrimSec);
                            dockPredictedCloseAppM = optCloseCheck;
                            dockTimeToBurnSec = tofCheck;
                            trimSolved = true;
                            currentDockingPhase = DockingPhase.MidCourseTrim;
                            Debug.Log($"[SFSFlightProgram][Docking] MidCourseTrim planned dV={trimDvMag:0.0} m/s ({cDist:0}m -> {optCloseCheck:0}m, TOF={tofCheck:0.0}s)");
                            continue;
                        }
                    }

                    double warpRem = tClose;
                    if (!coastMidCourseChecked && cDist > 1200.0 && coastStartRemainSec > 100.0)
                    {
                        double midWindowT = coastStartRemainSec * 0.60;
                        if (tClose > midWindowT + 25.0)
                            warpRem = Math.Max(brakeLead + 15.0, tClose - midWindowT + brakeLead);
                    }
                    ApplyRendezvousAutoWarp(rocket, warpRem, brakeLead, allowRailsWarp: globalDist > 2500.0);
                    currentSteering = SteeringMode.Manual;

                    dockStatusText = $"Coasting   {FormatCompactSeconds(tClose)}";
                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"Dist {SfsReflectionHelper.FormatMeters(globalDist)}   Approach {SfsReflectionHelper.FormatMeters(cDist)}";
                    yield return null;
                    continue;
                }

                if (currentDockingPhase == DockingPhase.MidCourseTrim)
                {
                    dockDistM = globalDist;
                    dockRelSpeedMs = globalRelSpd;

                    double nowWt = GetCurrentWorldTime();
                    double safeFloor = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                    double curPeAlt = safeFloor + 1000.0;
                    if (RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out _, out double peAltNow, out _))
                        curPeAlt = peAltNow;

                    if (!trimSolved)
                    {
                        currentDockingPhase = DockingPhase.InterceptCoast;
                        continue;
                    }

                    double dtPhys = Math.Max(0.001, Math.Min(0.2, (double)Time.fixedDeltaTime));
                    double liveA = 0.0;
                    if (trimStarted)
                    {
                        liveA = GetCurrentThrustAccel(rocket);
                        trimAppliedDv += liveA * dtPhys;
                        if (rocket.throttle != null && rocket.throttle.throttleOn.Value && rocket.throttle.throttlePercent.Value > 0.02f && liveA < 0.05)
                        {
                            trimZeroThrustTimer += dtPhys;
                            if (trimZeroThrustTimer > 0.3)
                            {
                                EnsureRendezvousMainEngineReady(rocket);
                                trimZeroThrustTimer = 0.0;
                                Debug.Log("[SFSFlightProgram][Docking] Re-ignited main engines");
                            }
                        }
                        else
                        {
                            trimZeroThrustTimer = 0.0;
                        }
                    }

                    double remDv = Math.Max(0.0, trimDvMag - trimAppliedDv);
                    if (trimStarted && remDv <= 2.5)
                        EnforceDockingRealtime1x();
                    else
                        EnsurePhysicsTimewarpOnly();

                    double horizonTrim = Math.Max(60.0, trimPlannedTofSec * 1.25);
                    double liveCloseTrim = dockPredictedCloseAppM;
                    if (RendezvousMath.SimulateOrbitalRendezvousIntercept(
                        myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                        Double2.zero, horizonTrim,
                        out double cTrimDist, out double tTrimClose, out _))
                    {
                        liveCloseTrim = cTrimDist;
                        dockPredictedCloseAppM = cTrimDist;
                        dockTimeToBurnSec = tTrimClose;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, myGPos, trimDirWorld, out double noseErrDeg);
                    if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                        rocket.arrowkeys.rcs.Value = true;

                    float pitchRate = 0f;
                    bool hasAtt = TryGetAttitudeStatus(rocket, out _, out pitchRate);
                    float absOmega = Math.Max(Math.Abs(pitchRate), rocket.rb2d != null ? Math.Abs(rocket.rb2d.angularVelocity) : 0f);

                    string exitReason = null;
                    if (!trimStarted)
                    {
                        if ((nowWt - trimSlewStartWt) >= 30.0)
                            exitReason = $"AlignmentTimeout(noseErr={noseErrDeg:0.0}deg, angVel={absOmega:0.0}deg/s)";
                    }
                    else
                    {
                        if (liveCloseTrim < trimBestClose)
                            trimBestClose = liveCloseTrim;

                        if (trimAppliedDv >= trimDvMag - 0.15)
                            exitReason = "TargetDvReached";
                        else if (liveCloseTrim <= 500.0 && trimAppliedDv >= Math.Max(0.4, trimDvMag * 0.15))
                            exitReason = "BullseyeCloseApp";
                        else if (trimAppliedDv >= Math.Max(1.0, trimDvMag * 0.25) && liveCloseTrim > trimBestClose * 1.05 + 250.0)
                            exitReason = "CloseAppMinPassed";
                        else if (curPeAlt <= safeFloor && curPeAlt < trimStartPeAlt - 50.0)
                            exitReason = $"PeSafeFloor({curPeAlt:0}m)";
                        else if ((nowWt - trimIgniteWt) >= Math.Max(15.0, trimEstBurnSec * 2.5 + 8.0))
                            exitReason = $"BurnTimeout({nowWt - trimIgniteWt:0.0}s)";
                    }

                    if (exitReason != null)
                    {
                        SetDockingMainThrottle(rocket, 0f);
                        bool fellBackToWait = trimIsReintercept && !trimStarted;
                        transferBurnHorizon = Math.Max(120.0, trimPlannedTofSec * 1.25);
                        coastInit = false;
                        coastMidCourseChecked = true;
                        coastMinDistSeen = double.MaxValue;
                        nextCoastSimTime = -999.0;
                        currentDockingPhase = fellBackToWait ? DockingPhase.WaitTransferWindow : DockingPhase.InterceptCoast;
                        Debug.Log($"[SFSFlightProgram][Docking] {(trimIsReintercept ? "OrbitalIntercept" : "MidCourseTrim")} ended (reason={exitReason}, applied={trimAppliedDv:0.0}/{trimDvMag:0.0} m/s, CloseApp={liveCloseTrim:0} m)");
                        continue;
                    }

                    if (!trimBurnGateOpen)
                    {
                        if (hasAtt && noseErrDeg <= 6.5 && absOmega <= 5.0f)
                            trimBurnGateOpen = true;
                    }
                    else
                    {
                        if (!hasAtt || noseErrDeg > 16.0 || absOmega > 15.0f)
                            trimBurnGateOpen = false;
                    }

                    if (trimBurnGateOpen)
                    {
                        if (!trimProbeOk)
                        {
                            Double2 liveNoseD = GetRocketLiveNoseWorldDir(rocket);
                            RendezvousMath.SimulateOrbitalRendezvousIntercept(myPlanet, myGPos, myGVel, tgtGPos, tgtGVel, Double2.zero, horizonTrim, out double beforeD, out _, out _);
                            RendezvousMath.SimulateOrbitalRendezvousIntercept(myPlanet, myGPos, myGVel, tgtGPos, tgtGVel, liveNoseD * Math.Min(3.0, trimDvMag * 0.3), horizonTrim, out double probeD, out _, out _);
                            if (probeD > beforeD + 50.0)
                            {
                                Debug.Log($"[SFSFlightProgram][Docking] {(trimIsReintercept ? "OrbitalIntercept" : "MidCourseTrim")} ended (reason=PreIgniteProbeWorse(zeroClose={beforeD:0}m, probeClose={probeD:0}m, noseErr={noseErrDeg:0.0}deg, liveNose=({liveNoseD.x:0.00},{liveNoseD.y:0.00}), planDir=({trimDirWorld.x:0.00},{trimDirWorld.y:0.00})), applied=0.0/{trimDvMag:0.0} m/s, CloseApp={beforeD:0} m)");
                                SetDockingMainThrottle(rocket, 0f);
                                currentDockingPhase = trimIsReintercept
                                    ? DockingPhase.WaitTransferWindow
                                    : DockingPhase.InterceptCoast;
                                continue;
                            }
                            trimProbeOk = true;
                        }

                        if (!trimStarted)
                        {
                            EnsureRendezvousMainEngineReady(rocket);
                            trimStarted = true;
                            trimIgniteWt = nowWt;
                            trimZeroThrustTimer = 0.0;
                            trimStartPeAlt = curPeAlt;
                            trimBestClose = liveCloseTrim;
                        }

                        double aMain = GetPotentialMaxThrustAccel(rocket);
                        float maxThr = trimIsReintercept ? 0.85f : 0.45f;
                        float thr = Mathf.Clamp((float)(remDv / Math.Max(6.0, aMain * 1.5)), 0.04f, maxThr);
                        SetDockingMainThrottle(rocket, thr);
                    }
                    else
                    {
                        SetDockingMainThrottle(rocket, 0f);
                    }

                    string trimTitle = trimIsReintercept ? "Intercept" : "Course Trim";
                    dockStatusText = $"{trimTitle}   {FmtInvariant(trimAppliedDv, "0")}/{FmtInvariant(trimDvMag, "0")} m/s";
                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"dV {FmtInvariant(trimAppliedDv, "0.0")}/{FmtInvariant(trimDvMag, "0.0")} m/s   Approach {SfsReflectionHelper.FormatMeters(dockPredictedCloseAppM)}";
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                EnsurePhysicsTimewarpOnly();
                float dt = Time.fixedDeltaTime > 0.001f ? Time.fixedDeltaTime : 0.02f;

                if (currentDockingPhase == DockingPhase.RelVelKill)
                {
                    Double2 rToTarget = rRelGlobal;
                    Double2 vRel = vRelGlobal;
                    if (myLoaded && tgtLoaded && rocket.rb2d != null && dockTargetRocket.rb2d != null)
                    {
                        Vector2 rDiffU = dockTargetRocket.rb2d.worldCenterOfMass - rocket.rb2d.worldCenterOfMass;
                        Vector2 vDiffU = rocket.rb2d.linearVelocity - dockTargetRocket.rb2d.linearVelocity;
                        rToTarget = new Double2(rDiffU.x, rDiffU.y);
                        vRel = new Double2(vDiffU.x, vDiffU.y);
                    }

                    double dist = rToTarget.magnitude;
                    Double2 losDir = dist > 1e-3 ? (rToTarget / dist) : Double2.up;
                    double relSpeed = vRel.magnitude;

                    dockDistM = dist;
                    dockRelSpeedMs = relSpeed;
                    dockLateralErrM = 0.0;
                    dockPortAngleErrDeg = 0f;
                    dockTimeToBurnSec = 0.0;
                    dockPredictedCloseAppM = dist;

                    if (dist > 2500.0 && relSpeed <= 3.0)
                    {
                        phase1Braking = false;
                        phase1ClosingPush = false;
                        relVelBrakeGateOpen = false;
                        relVelCloseGateOpen = false;
                        SetRcsWorldCommand(Vector2.zero);
                        SetDockingMainThrottle(rocket, 0f);
                        double safeFloorRv = RendezvousMath.ComputeSafeOrbitalFloor(myPlanet);
                        if (dist <= 80000.0)
                        {
                            EnsureRendezvousMainEngineReady(rocket);
                            if (RendezvousMath.SolveShortArcOrbitalIntercept(
                                myPlanet, myGPos, myGVel, tgtGPos, tgtGVel,
                                safeFloorRv, 85.0,
                                out Double2 intDv, out double intTof, out double intClose) &&
                                intDv.magnitude >= 0.5)
                            {
                                double nowIntWt = GetCurrentWorldTime();
                                trimIsReintercept = true;
                                trimDvMag = intDv.magnitude;
                                trimDirWorld = intDv / Math.Max(1e-9, intDv.magnitude);
                                trimAppliedDv = 0.0;
                                trimPlannedTofSec = Math.Max(40.0, intTof);
                                trimBurnGateOpen = false;
                                trimStarted = false;
                                trimProbeOk = false;
                                trimBestClose = dist;
                                trimSlewStartWt = nowIntWt;
                                trimIgniteWt = nowIntWt;
                                trimZeroThrustTimer = 0.0;
                                trimStartPeAlt = safeFloorRv + 1000.0;
                                if (RendezvousMath.GetOrbitalKinematics(rocket, out _, out _, out _, out _, out _, out _, out _, out double peIntInit, out _))
                                    trimStartPeAlt = peIntInit;
                                EstimateBurnDurationForDv(rocket, trimDvMag, out double estIntSec, out _, out _);
                                trimEstBurnSec = Math.Max(2.0, estIntSec);
                                dockPredictedCloseAppM = intClose;
                                dockTimeToBurnSec = intTof;
                                trimSolved = true;
                                currentDockingPhase = DockingPhase.MidCourseTrim;
                                Debug.Log($"[SFSFlightProgram][Docking] RelVelKill mid-range -> OrbitalIntercept dV={trimDvMag:0.0} m/s, CloseApp={intClose:0}m, TOF={intTof:0.0}s");
                                continue;
                            }
                        }

                        currentDockingPhase = DockingPhase.WaitTransferWindow;
                        Debug.Log($"[SFSFlightProgram][Docking] RelVelKill dist={dist:0}m -> WaitTransferWindow");
                        continue;
                    }

                    if (dist <= 300.0 && relSpeed <= 4.0 && myLoaded && tgtLoaded)
                    {
                        phase1Braking = false;
                        phase1ClosingPush = false;
                        relVelBrakeGateOpen = false;
                        relVelCloseGateOpen = false;
                        SetDockingMainThrottle(rocket, 0f);
                        if (rocket.arrowkeys != null)
                            rocket.arrowkeys.rcs.Value = true;
                        SetRcsWorldCommand(Vector2.zero);
                        RebindTargetPortAfterLoad();
                        nextRcsDiagLogTime = -999.0;
                        rcsStallTimer = 0.0;
                        cachedBayPlan = default(DockingBayPlan);
                        nextBayPlanTime = -999.0;
                        bayPlanLogged = false;
                        currentDockingPhase = DockingPhase.RcsFlyAround;
                        dockStatusText = "Fly Around";
                        continue;
                    }

                    double aMain = GetPotentialMaxThrustAccel(rocket);
                    bool useMainEngine = aMain >= 0.05;
                    float aRcs = EstimateRcsLinearAccel(rocket);
                    double brakeAccel = useMainEngine ? aMain : (double)aRcs;
                    RendezvousMath.EstimateRelativeBraking(relSpeed, brakeAccel, out _, out double brakeDist);

                    double vWant = Math.Max(2.5, Math.Min(14.0, Math.Sqrt(2.0 * 0.14 * Math.Max(0.0, dist - 140.0))));
                    Double2 vRelDesired = losDir * vWant;
                    Double2 dvNeeded = vRelDesired - vRel;
                    double dvMag = dvNeeded.magnitude;
                    double vClosing = Double2.Dot(vRel, losDir);
                    double vLateral = (vRel - losDir * vClosing).magnitude;

                    bool needBrake =
                        (dist > 2500.0 && relSpeed > 4.0) ||
                        vClosing > vWant + 2.5 ||
                        (dist <= brakeDist * 1.35 + 160.0 && relSpeed > 3.0) ||
                        (phase1Braking && relSpeed > 1.8);

                    bool needClosingPush =
                        !needBrake &&
                        (dvMag >= 2.2 ||
                         vClosing < vWant * 0.55 ||
                         vLateral > Math.Max(1.8, vWant * 0.30) ||
                         (phase1ClosingPush && dvMag > 0.6));

                    if (needBrake)
                    {
                        phase1Braking = true;
                        phase1ClosingPush = false;
                        relVelCloseGateOpen = false;
                        if (relSpeed <= 3.5)
                            EnforceDockingRealtime1x();

                        Double2 brakeDirD = relSpeed > 0.01 ? (-vRel / relSpeed) : Double2.up;
                        if (useMainEngine && relSpeed >= 3.5)
                        {
                            SetRcsWorldCommand(Vector2.zero);
                            if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                                rocket.arrowkeys.rcs.Value = true;

                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, myGPos, brakeDirD, out double noseErrDeg);
                            float pRateBrake = 0f;
                            bool hasAttBrake = TryGetAttitudeStatus(rocket, out _, out pRateBrake);
                            float absOmegaBrake = Math.Max(Math.Abs(pRateBrake), rocket.rb2d != null ? Math.Abs(rocket.rb2d.angularVelocity) : 0f);

                            if (!relVelBrakeGateOpen)
                            {
                                if (hasAttBrake && noseErrDeg <= 7.0 && absOmegaBrake <= 5.0f)
                                    relVelBrakeGateOpen = true;
                            }
                            else
                            {
                                if (!hasAttBrake || noseErrDeg > 18.0 || absOmegaBrake > 15.0f)
                                    relVelBrakeGateOpen = false;
                            }

                            if (relVelBrakeGateOpen)
                            {
                                EnsureRendezvousMainEngineReady(rocket);
                                float thr = Mathf.Clamp((float)(relSpeed / Math.Max(4.0, aMain * 1.5)), 0.04f, 0.85f);
                                SetDockingMainThrottle(rocket, thr);
                            }
                            else
                            {
                                SetDockingMainThrottle(rocket, 0f);
                            }
                            dockStatusText = $"Braking   {FmtInvariant(relSpeed, "0.0")} m/s";
                        }
                        else
                        {
                            SetDockingMainThrottle(rocket, 0f);
                            if (rocket.arrowkeys != null)
                                rocket.arrowkeys.rcs.Value = true;
                            currentSteering = SteeringMode.Manual;
                            Vector2 cmd = ComputeRcsWorldVelocityCommand(rocket, -new Vector2((float)vRel.x, (float)vRel.y), 0.08f, 1.2f, dt);
                            SetRcsWorldCommand(cmd);
                            dockStatusText = $"RCS Brake   {FmtInvariant(relSpeed, "0.0")} m/s";
                        }
                    }
                    else if (needClosingPush)
                    {
                        phase1Braking = false;
                        phase1ClosingPush = true;
                        relVelBrakeGateOpen = false;

                        if (dist >= 450.0 && dvMag >= 2.2 && useMainEngine)
                        {
                            SetRcsWorldCommand(Vector2.zero);
                            if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                                rocket.arrowkeys.rcs.Value = true;

                            currentSteering = SteeringMode.FixedPitch;
                            Double2 burnDirD = dvMag > 1e-6 ? (dvNeeded / dvMag) : losDir;
                            targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, myGPos, burnDirD, out double noseErrDeg);
                            float pRateClose = 0f;
                            bool hasAttClose = TryGetAttitudeStatus(rocket, out _, out pRateClose);
                            float absOmegaClose = Math.Max(Math.Abs(pRateClose), rocket.rb2d != null ? Math.Abs(rocket.rb2d.angularVelocity) : 0f);

                            if (!relVelCloseGateOpen)
                            {
                                if (hasAttClose && noseErrDeg <= 7.0 && absOmegaClose <= 5.0f)
                                    relVelCloseGateOpen = true;
                            }
                            else
                            {
                                if (!hasAttClose || noseErrDeg > 18.0 || absOmegaClose > 15.0f)
                                    relVelCloseGateOpen = false;
                            }

                            if (relVelCloseGateOpen)
                            {
                                EnsureRendezvousMainEngineReady(rocket);
                                float thr = Mathf.Clamp((float)(dvMag / Math.Max(4.0, aMain * 1.2)), 0.04f, 0.75f);
                                SetDockingMainThrottle(rocket, thr);
                            }
                            else
                            {
                                SetDockingMainThrottle(rocket, 0f);
                            }
                            dockStatusText = $"Closing   {SfsReflectionHelper.FormatMeters(dist)}";
                        }
                        else
                        {
                            if (rocket.throttle != null)
                            {
                                rocket.throttle.throttleOn.Value = false;
                                rocket.throttle.throttlePercent.Value = 0f;
                            }
                            if (rocket.arrowkeys != null)
                                rocket.arrowkeys.rcs.Value = true;
                            currentSteering = SteeringMode.Manual;
                            Vector2 cmd = ComputeRcsWorldVelocityCommand(rocket, new Vector2((float)dvNeeded.x, (float)dvNeeded.y), 0.08f, 1.2f, dt);
                            SetRcsWorldCommand(cmd);
                            dockStatusText = $"RCS Approach   {SfsReflectionHelper.FormatMeters(dist)}";
                        }
                    }
                    else
                    {
                        phase1Braking = false;
                        phase1ClosingPush = false;
                        relVelBrakeGateOpen = false;
                        relVelCloseGateOpen = false;
                        if (rocket.throttle != null)
                        {
                            rocket.throttle.throttleOn.Value = false;
                            rocket.throttle.throttlePercent.Value = 0f;
                        }
                        SetRcsWorldCommand(Vector2.zero);
                        if (relSpeed > 0.5)
                        {
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = ComputeFixedPitchForWorldDir(rocket, myGPos, -vRel / relSpeed, out _);
                            if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                                rocket.arrowkeys.rcs.Value = true;
                        }
                        else
                        {
                            currentSteering = SteeringMode.Manual;
                        }
                        dockStatusText = $"Coasting   {SfsReflectionHelper.FormatMeters(dist)}";
                    }

                    CurrentRunningText = dockStatusText;
                    CurrentDetailText = $"Dist {SfsReflectionHelper.FormatMeters(dockDistM)}   Rel {FmtInvariant(dockRelSpeedMs, "0.0")} m/s";
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                if (globalDist > 900.0 || globalRelSpd > 12.0 || ((!myLoaded || !tgtLoaded) && globalDist > 450.0))
                {
                    currentDockingPhase = DockingPhase.RelVelKill;
                    phase1Braking = false;
                    phase1ClosingPush = false;
                    relVelBrakeGateOpen = false;
                    relVelCloseGateOpen = false;
                    SetRcsWorldCommand(Vector2.zero);
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                if (!myLoaded || !tgtLoaded)
                {
                    SetRcsWorldCommand(Vector2.zero);
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                if (!HasAnyRcsModuleWithFuel(rocket, out string rcsFail))
                {
                    FailDockingCleanly(rocket, rcsFail);
                    yield break;
                }

                if (rocket.throttle != null && (rocket.throttle.throttleOn.Value || rocket.throttle.throttlePercent.Value > 0f))
                {
                    rocket.throttle.throttleOn.Value = false;
                    rocket.throttle.throttlePercent.Value = 0f;
                }
                if (rocket.arrowkeys != null && !rocket.arrowkeys.rcs.Value)
                    rocket.arrowkeys.rcs.Value = true;

                if (!RendezvousMath.TryGetPortInfo(dockTargetRocket, dockTargetPort, out DockingPortInfo tgtPort) ||
                    !RendezvousMath.TryGetPortInfo(rocket, dockMyPort, out DockingPortInfo myPort))
                {
                    yield return new WaitForFixedUpdate();
                    continue;
                }

                Vector2 tgtComUnity = dockTargetRocket.rb2d.worldCenterOfMass;
                Vector2 tgtComVelUnity = dockTargetRocket.rb2d.linearVelocity;
                Vector2 myComUnity = rocket.rb2d.worldCenterOfMass;
                Vector2 myComVelUnity = rocket.rb2d.linearVelocity;

                float myOmegaRad = rocket.rb2d.angularVelocity * Mathf.Deg2Rad;
                float tgtOmegaRad = dockTargetRocket.rb2d.angularVelocity * Mathf.Deg2Rad;
                Vector2 myLever = myPort.WorldPosUnity - myComUnity;
                Vector2 tgtLever = tgtPort.WorldPosUnity - tgtComUnity;
                Vector2 myPortVelUnity = myComVelUnity + new Vector2(-myOmegaRad * myLever.y, myOmegaRad * myLever.x);
                Vector2 tgtPortVelUnity = tgtComVelUnity + new Vector2(-tgtOmegaRad * tgtLever.y, tgtOmegaRad * tgtLever.x);

                Vector2 desiredMyPortNormal = -tgtPort.OutwardNormalUnity;
                Vector2 myThrustAxis = GetRocketThrustAxis(rocket);

                currentSteering = SteeringMode.FixedPitch;
                targetFixedPitch = RendezvousMath.ComputeDesiredRocketPitchForPortAlignment(
                    myThrustAxis,
                    myPort.OutwardNormalUnity,
                    desiredMyPortNormal,
                    localUp,
                    out float portAngleErrDeg);

                Vector2 deltaPorts = tgtPort.WorldPosUnity - myPort.WorldPosUnity;
                Vector2 approachAxis = desiredMyPortNormal;
                float axialDist = Vector2.Dot(deltaPorts, approachAxis);
                Vector2 lateralVec = deltaPorts - approachAxis * axialDist;
                float lateralErr = lateralVec.magnitude;

                if ((currentDockingPhase == DockingPhase.RcsFinalApproach && axialDist <= 10.0f) ||
                    currentDockingPhase == DockingPhase.MagneticCapture)
                {
                    EnforceDockingRealtime1x();
                }

                dockDistM = deltaPorts.magnitude;
                dockRelSpeedMs = (myPortVelUnity - tgtPortVelUnity).magnitude;
                dockLateralErrM = lateralErr;
                dockPortAngleErrDeg = portAngleErrDeg;

                float standoffDist = dockCustomHoldDistM > 5.0f
                    ? Mathf.Clamp(dockCustomHoldDistM, 8.0f, 120.0f)
                    : RendezvousMath.ComputeStandoffDistance(rocket, dockTargetRocket);
                Vector2 standoffPoint = RendezvousMath.ComputeStandoffPoint(tgtPort, standoffDist);

                float signedAlignRad = Vector2.SignedAngle(myPort.OutwardNormalUnity, desiredMyPortNormal) * Mathf.Deg2Rad;
                Vector2 rotatedLeverArm = RendezvousMath.Rotate2D(myPort.WorldPosUnity - myComUnity, signedAlignRad);

                float diagWpDist = dockDistM > 0.0 ? (float)dockDistM : 0f;
                float diagStDist = Vector2.Distance(myPort.WorldPosUnity, standoffPoint);
                bool diagDirect = currentDockingPhase != DockingPhase.RcsFlyAround;
                Vector2 diagRelVel = myComVelUnity - tgtComVelUnity;

                if (!cachedBayPlan.IsValid || (currentDockingPhase == DockingPhase.RcsFlyAround && Time.unscaledTime >= nextBayPlanTime))
                {
                    cachedBayPlan = RendezvousMath.ComputeDockingBayPlan(rocket, myPort, dockTargetRocket, tgtPort, standoffDist);
                    nextBayPlanTime = Time.unscaledTime + 0.45;
                    if (cachedBayPlan.IsRecessedBay && !bayPlanLogged)
                    {
                        bayPlanLogged = true;
                        Debug.Log($"[SFSFlightProgram][Docking] Recessed bay detected: pocketAxial={cachedBayPlan.PocketAxial:0.0}m, frontClear={cachedBayPlan.FrontClearAxial:0.0}m, gateDist={Vector2.Distance(cachedBayPlan.BayGatePos, cachedBayPlan.PocketPos):0.0}m");
                    }
                }

                if (currentDockingPhase == DockingPhase.RcsFlyAround)
                {
                    Vector2 flyDest = cachedBayPlan.IsRecessedBay ? cachedBayPlan.BayGatePos : standoffPoint;
                    Vector2 waypoint = RendezvousMath.ComputeSafeFlyAroundWaypoint(
                        rocket,
                        dockTargetRocket,
                        myPort.WorldPosUnity,
                        tgtPort.WorldPosUnity,
                        flyDest,
                        tgtPort.OutwardNormalUnity,
                        out bool isDirectToStandoff);

                    Vector2 desiredCom = waypoint - rotatedLeverArm;
                    Vector2 posErr = desiredCom - myComUnity;
                    float distToWay = posErr.magnitude;
                    float vWant = distToWay > 2.0f
                        ? Mathf.Clamp(Mathf.Sqrt(2f * 0.22f * distToWay), 0.45f, 4.5f)
                        : Mathf.Clamp(distToWay * 0.35f, 0.05f, 0.9f);
                    Vector2 vRelTarget = distToWay > 0.05f
                        ? (posErr / distToWay) * vWant
                        : Vector2.zero;

                    Vector2 vRelNow = myComVelUnity - tgtComVelUnity;
                    Vector2 vErr = vRelTarget - vRelNow;
                    SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vErr, 0.04f, 1.2f, dt));

                    float distToStandoff = Vector2.Distance(myPort.WorldPosUnity, flyDest);
                    diagWpDist = distToWay;
                    diagStDist = distToStandoff;
                    diagDirect = isDirectToStandoff;
                    diagRelVel = vRelNow;

                    if (cachedBayPlan.IsRecessedBay)
                    {
                        dockStatusText = isDirectToStandoff
                            ? $"Bay Gate   {FmtInvariant(distToStandoff, "0.0")} m"
                            : $"Fly Around   {FmtInvariant(distToStandoff, "0.0")} m";

                        if (isDirectToStandoff && distToStandoff <= 5.5f)
                        {
                            Vector2 perpCCWBay = new Vector2(-tgtPort.OutwardNormalUnity.y, tgtPort.OutwardNormalUnity.x);
                            bayGateSignedLat = Vector2.Dot(cachedBayPlan.BayGatePos - cachedBayPlan.PocketPos, perpCCWBay);
                            currentDockingPhase = DockingPhase.RcsBaySlideIn;
                            Debug.Log($"[SFSFlightProgram][Docking] Phase -> RcsBaySlideIn (gateDist={distToStandoff:0.0}m, pocketAxial={cachedBayPlan.PocketAxial:0.0}m)");
                        }
                    }
                    else
                    {
                        dockStatusText = isDirectToStandoff
                            ? $"Standoff   {FmtInvariant(distToStandoff, "0.0")} m"
                            : $"Fly Around   {FmtInvariant(distToStandoff, "0.0")} m";

                        if (isDirectToStandoff &&
                            (distToStandoff <= 8.0f || (axialDist > 4.0f && axialDist <= standoffDist + 12.0f && lateralErr <= 4.0f)))
                        {
                            currentDockingPhase = DockingPhase.RcsStandoffAlign;
                        }
                    }
                }
                else if (currentDockingPhase == DockingPhase.RcsBaySlideIn)
                {
                    if (!cachedBayPlan.IsRecessedBay)
                    {
                        currentDockingPhase = DockingPhase.RcsFlyAround;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    Vector2 tgtN = tgtPort.OutwardNormalUnity.sqrMagnitude > 1e-4f
                        ? tgtPort.OutwardNormalUnity.normalized
                        : Vector2.up;
                    Vector2 perpCCWBay = new Vector2(-tgtN.y, tgtN.x);
                    float pocketAxial = Mathf.Clamp(cachedBayPlan.PocketAxial, 3.0f, standoffDist);
                    Vector2 livePocketPos = tgtPort.WorldPosUnity + tgtN * pocketAxial;
                    Vector2 liveGatePos = livePocketPos + perpCCWBay * bayGateSignedLat;
                    Vector2 slideAxis = livePocketPos - liveGatePos;
                    float slideTotalLen = Mathf.Max(1.0f, slideAxis.magnitude);
                    Vector2 slideDir = slideAxis / slideTotalLen;
                    float remainSlide = Vector2.Dot(livePocketPos - myPort.WorldPosUnity, slideDir);
                    float axialErr = axialDist - pocketAxial;

                    bool stillOutsideBay = remainSlide > slideTotalLen - 4.0f;
                    float maxAbortAxial = stillOutsideBay
                        ? Mathf.Max(cachedBayPlan.FrontClearAxial + 8.0f, pocketAxial + 12.0f)
                        : cachedBayPlan.FrontClearAxial + 4.0f;
                    if (remainSlide < -6.0f || remainSlide > slideTotalLen + 18.0f ||
                        axialDist > maxAbortAxial || axialDist < 2.2f)
                    {
                        currentDockingPhase = DockingPhase.RcsFlyAround;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    bool needGateAttitudeHold =
                        (stillOutsideBay && (portAngleErrDeg > 4.0f || Mathf.Abs(rocket.rb2d.angularVelocity) > 2.5f || Mathf.Abs(axialErr) > 1.8f)) ||
                        portAngleErrDeg > 6.5f;

                    diagStDist = Mathf.Abs(remainSlide);
                    diagDirect = true;

                    if (needGateAttitudeHold)
                    {
                        if (stillOutsideBay)
                        {
                            Vector2 desiredCom = liveGatePos - rotatedLeverArm;
                            Vector2 posErr = desiredCom - myComUnity;
                            float posErrMag = posErr.magnitude;
                            float vWant = posErrMag > 0.3f
                                ? Mathf.Clamp(posErrMag * 0.40f, 0.20f, 1.5f)
                                : Mathf.Clamp(posErrMag * 0.45f, 0.02f, 0.20f);
                            Vector2 vRelTarget = posErrMag > 0.03f ? (posErr / posErrMag) * vWant : Vector2.zero;
                            Vector2 vRelNow = myComVelUnity - tgtComVelUnity;
                            SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vRelTarget - vRelNow, 0.02f, 0.65f, dt));
                            diagWpDist = posErrMag;
                            diagRelVel = vRelNow;
                            dockStatusText = $"Bay Align   {FmtInvariant(portAngleErrDeg, "0.0")}°";
                        }
                        else
                        {
                            Vector2 vAxialHold = desiredMyPortNormal * Mathf.Clamp(axialErr * 0.85f, -0.9f, 0.9f);
                            Vector2 vRelPort = myPortVelUnity - tgtPortVelUnity;
                            SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vAxialHold - vRelPort, 0.015f, 0.55f, dt));
                            diagWpDist = Mathf.Abs(remainSlide);
                            diagRelVel = vRelPort;
                            dockStatusText = $"Level Hold   {FmtInvariant(portAngleErrDeg, "0.0")}°";
                        }
                    }
                    else
                    {
                        float absRemain = Mathf.Abs(remainSlide);
                        float slideSpd = absRemain > 10.0f
                            ? Mathf.Clamp(absRemain * 0.22f, 0.55f, 1.35f)
                            : (absRemain > 2.5f ? 0.55f : Mathf.Clamp(absRemain * 0.30f, 0.12f, 0.55f));
                        Vector2 vSideSlide = slideDir * (absRemain > 0.12f ? Mathf.Sign(remainSlide) * slideSpd : remainSlide * 0.5f);
                        Vector2 vAxialHold = desiredMyPortNormal * Mathf.Clamp(axialErr * 0.85f, -1.1f, 1.1f);
                        Vector2 vRelTarget = vSideSlide + vAxialHold;
                        Vector2 vRelPort = myPortVelUnity - tgtPortVelUnity;
                        SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vRelTarget - vRelPort, 0.015f, 0.65f, dt));

                        diagWpDist = absRemain;
                        diagRelVel = vRelPort;
                        dockStatusText = $"Bay Slide   {FmtInvariant(absRemain, "0.0")} m   {FmtInvariant(portAngleErrDeg, "0.0")}°";

                        if (absRemain <= 1.1f && Mathf.Abs(axialErr) <= 1.5f && portAngleErrDeg <= 4.0f)
                        {
                            currentDockingPhase = DockingPhase.RcsStandoffAlign;
                            Debug.Log($"[SFSFlightProgram][Docking] Phase -> RcsStandoffAlign (BaySlideIn complete, axial={axialDist:0.0}m, lat={lateralErr:0.00}m)");
                        }
                    }
                }
                else if (currentDockingPhase == DockingPhase.RcsStandoffAlign)
                {
                    if (axialDist < 2.0f)
                    {
                        currentDockingPhase = DockingPhase.RcsFlyAround;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    float minAlignAxial = cachedBayPlan.IsRecessedBay
                        ? Mathf.Clamp(cachedBayPlan.PocketAxial - 0.5f, 3.0f, 12.0f)
                        : 8.0f;
                    float maxAlignAxial = cachedBayPlan.IsRecessedBay
                        ? Mathf.Clamp(cachedBayPlan.FrontClearAxial - 0.5f, minAlignAxial, standoffDist)
                        : standoffDist;
                    float alignAxial = Mathf.Clamp(axialDist, minAlignAxial, maxAlignAxial);
                    Vector2 alignTarget = tgtPort.WorldPosUnity + tgtPort.OutwardNormalUnity * alignAxial;
                    Vector2 desiredCom = alignTarget - rotatedLeverArm;
                    Vector2 posErr = desiredCom - myComUnity;
                    float posErrMag = posErr.magnitude;
                    float vWant = posErrMag > 0.3f
                        ? Mathf.Clamp(posErrMag * 0.35f, 0.25f, 2.0f)
                        : Mathf.Clamp(posErrMag * 0.45f, 0.03f, 0.25f);
                    Vector2 vRelTarget = posErrMag > 0.03f
                        ? (posErr / posErrMag) * vWant
                        : Vector2.zero;

                    Vector2 vRelNow = myComVelUnity - tgtComVelUnity;
                    Vector2 vErr = vRelTarget - vRelNow;
                    SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vErr, 0.02f, 0.65f, dt));

                    diagWpDist = posErrMag;
                    diagRelVel = vRelNow;

                    bool readyApproach = lateralErr <= 0.65f &&
                                         portAngleErrDeg <= 3.5f &&
                                         vRelNow.magnitude <= 0.45f &&
                                         axialDist >= 3.0f;

                    if (dockHoldStandoffOnly)
                    {
                        StatusBadge = "Hold";
                        dockStatusText = readyApproach
                            ? "Standoff Hold"
                            : $"Aligning   {FmtInvariant(portAngleErrDeg, "0.0")}°";
                    }
                    else
                    {
                        dockStatusText = $"Aligning   Lat {FmtInvariant(lateralErr, "0.0")} m   {FmtInvariant(portAngleErrDeg, "0.0")}°";
                        if (readyApproach)
                        {
                            inRetreatGuard = false;
                            currentDockingPhase = DockingPhase.RcsFinalApproach;
                        }
                    }
                }
                else if (currentDockingPhase == DockingPhase.RcsFinalApproach)
                {
                    if (dockHoldStandoffOnly)
                    {
                        currentDockingPhase = DockingPhase.RcsStandoffAlign;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    if (lateralErr > 3.5f && axialDist > 5.0f)
                    {
                        inRetreatGuard = false;
                        currentDockingPhase = DockingPhase.RcsStandoffAlign;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    if (!inRetreatGuard && axialDist < 3.5f && (lateralErr > 1.6f || portAngleErrDeg > 15.0f))
                    {
                        inRetreatGuard = true;
                        Debug.LogWarning($"[SFSFlightProgram][Docking] Auto-Retreat Guard triggered (axial={axialDist:0.0}m, lat={lateralErr:0.0}m, ang={portAngleErrDeg:0.0}°)");
                    }

                    if (inRetreatGuard)
                    {
                        float backSpd = axialDist < 5.5f ? -0.45f : 0f;
                        Vector2 vLatCmd = lateralVec * 0.65f;
                        if (vLatCmd.magnitude > 0.8f) vLatCmd = vLatCmd.normalized * 0.8f;

                        Vector2 vRelTarget = approachAxis * backSpd + vLatCmd;
                        Vector2 vRelPort = myPortVelUnity - tgtPortVelUnity;
                        Vector2 vErr = vRelTarget - vRelPort;
                        SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vErr, 0.02f, 0.55f, dt));
                        diagWpDist = axialDist;
                        diagRelVel = vRelPort;
                        dockStatusText = $"Realigning   Lat {FmtInvariant(lateralErr, "0.0")} m";

                        if (lateralErr <= 0.45f && portAngleErrDeg <= 4.0f && axialDist >= 4.5f)
                            inRetreatGuard = false;
                    }
                    else
                    {
                        float vClose = axialDist > 12.0f
                            ? 1.20f
                            : (axialDist > 5.0f
                                ? 0.75f
                                : (axialDist > 1.5f ? 0.40f : 0.25f));

                        if (axialDist < 3.5f && lateralErr > 0.75f)
                            vClose = 0.08f;

                        Vector2 vLatCmd = lateralVec * 0.55f;
                        if (vLatCmd.magnitude > 0.8f)
                            vLatCmd = vLatCmd.normalized * 0.8f;

                        Vector2 vRelTarget = approachAxis * vClose + vLatCmd;
                        Vector2 vRelPort = myPortVelUnity - tgtPortVelUnity;
                        Vector2 vErr = vRelTarget - vRelPort;
                        SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vErr, 0.015f, 0.45f, dt));
                        diagWpDist = axialDist;
                        diagRelVel = vRelPort;

                        dockStatusText = $"Final Approach   {FmtInvariant(axialDist, "0.0")} m   {FmtInvariant(vClose, "0.00")} m/s";

                        float pullZone = Mathf.Clamp(dockMyPort.pullDistance * 0.85f, 0.9f, 1.4f);
                        if (axialDist <= pullZone && lateralErr <= 0.45f && portAngleErrDeg <= 6.0f)
                            currentDockingPhase = DockingPhase.MagneticCapture;
                    }
                }
                else if (currentDockingPhase == DockingPhase.MagneticCapture)
                {
                    if (axialDist > 2.5f || lateralErr > 1.0f || portAngleErrDeg > 12.0f)
                    {
                        currentDockingPhase = DockingPhase.RcsFinalApproach;
                        yield return new WaitForFixedUpdate();
                        continue;
                    }

                    Vector2 vRelPort = myPortVelUnity - tgtPortVelUnity;
                    float closingSpd = Vector2.Dot(vRelPort, approachAxis);

                    if (axialDist > 0.35f && closingSpd < 0.15f)
                    {
                        Vector2 vErr = approachAxis * (0.25f - closingSpd);
                        SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, vErr, 0.015f, 0.35f, dt));
                    }
                    else
                    {
                        SetRcsWorldCommand(Vector2.zero);
                    }
                    diagWpDist = axialDist;
                    diagRelVel = vRelPort;

                    dockStatusText = $"Capture   {FmtInvariant(axialDist, "0.00")} m";
                }

                if (Time.unscaledTime >= nextRcsDiagLogTime)
                {
                    nextRcsDiagLogTime = Time.unscaledTime + 2.0;
                    Debug.Log($"[SFSFlightProgram][Docking][RCS] phase={currentDockingPhase} | wpDist={diagWpDist:0.0}m | stDist={diagStDist:0.0}m | axial={axialDist:0.0}m | latErr={dockLateralErrM:0.00}m | portAng={dockPortAngleErrDeg:0.0}deg | vRel=({diagRelVel.x:0.00},{diagRelVel.y:0.00}) | cmd=({rcsCmdHoriz:0.00},{rcsCmdVert:0.00}) | direct={diagDirect}");
                }

                bool rcsStalling = diagWpDist > 8.0f &&
                                   (rcsCmdHoriz * rcsCmdHoriz + rcsCmdVert * rcsCmdVert) > 0.09f &&
                                   diagRelVel.magnitude < 0.08f;
                if (rcsStalling)
                {
                    rcsStallTimer += dt;
                    if (rcsStallTimer >= 3.0)
                    {
                        rcsStallTimer = 0.0;
                        RcsModule[] diagMods = GetRcsModules(rocket);
                        int flowOk = 0;
                        Vector2 modAxis = Vector2.zero;
                        for (int mIdx = 0; mIdx < diagMods.Length; mIdx++)
                        {
                            RcsModule rm = diagMods[mIdx];
                            if (rm == null) continue;
                            if (mIdx == 0) modAxis = rm.DirectionalAxis;
                            if (rm.source == null || rm.source.CanFlow(silentRcsLogger)) flowOk++;
                        }
                        bool rcsVal = rocket.arrowkeys != null && rocket.arrowkeys.rcs.Value;
                        Debug.LogWarning($"[SFSFlightProgram][Docking][RCS] Low translation response: wpDist={diagWpDist:0.0}m, vRel={diagRelVel.magnitude:0.00}m/s, cmd=({rcsCmdHoriz:0.00},{rcsCmdVert:0.00}), mods={diagMods.Length}, fuelOk={flowOk}, rcsOn={rcsVal}, modAxis=({modAxis.x:0.00},{modAxis.y:0.00})");
                    }
                }
                else
                {
                    rcsStallTimer = 0.0;
                }

                CurrentRunningText = dockStatusText;
                CurrentDetailText = $"Dist {FmtInvariant(dockDistM, "0.0")} m   Rel {FmtInvariant(dockRelSpeedMs, "0.00")} m/s   Lat {FmtInvariant(dockLateralErrM, "0.00")} m   Ang {FmtInvariant(dockPortAngleErrDeg, "0.0")}°";
                yield return new WaitForFixedUpdate();
            }
        }

        Rocket ResolveProgramDockingTarget(Rocket selfRocket, string nameFilter)
        {
            List<Rocket> candidates = RendezvousMath.GetSamePlanetRocketsWithFreePorts(selfRocket);
            if (candidates.Count == 0)
                return null;

            string q = (nameFilter ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    string n = RendezvousMath.GetRocketDisplayName(candidates[i], "");
                    if (!string.IsNullOrEmpty(n) && n.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        return candidates[i];
                }
            }
            return candidates[0];
        }

        IEnumerator ExecuteProgramRendezvousCommand(string targetNameFilter, float holdDistM, bool holdStandoffOnly)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            yield return StartCoroutine(WaitForActiveRocket(5f));
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            Rocket target = ResolveProgramDockingTarget(rocket, targetNameFilter);
            if (target == null)
            {
                SafeMsgLog(Localization.T("Tidak ada target dengan port kosong", "No vessel with free docking port"));
                yield break;
            }

            List<DockingPortInfo> free = RendezvousMath.GetUnoccupiedPorts(target);
            DockingPortInfo? best = RendezvousMath.SelectBestDefaultPort(free);
            if (!best.HasValue)
            {
                SafeMsgLog(Localization.T("Docking port target sudah terpakai", "Docking port occupied"));
                yield break;
            }

            EnsureDefaultMyPort(rocket);
            SetDockingTargetPort(target, best.Value.PortModule);
            dockCustomHoldDistM = holdStandoffOnly && holdDistM > 5f ? holdDistM : 0f;

            if (!ValidateDockingReadiness(rocket, out string failReason))
            {
                SafeMsgLog(failReason);
                yield break;
            }

            dockHoldStandoffOnly = holdStandoffOnly;
            isExecutingRendezvous = true;
            currentDockingPhase = DockingPhase.RelVelKill;
            rcsTranslationOverrideActive = false;

            if (holdStandoffOnly)
            {
                Coroutine sub = StartCoroutine(ExecuteAutoDockCoroutine());
                float settledTimer = 0f;
                while (isExecutingRendezvous)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                    {
                        if (sub != null) StopCoroutine(sub);
                        yield break;
                    }
                    if (currentDockingPhase == DockingPhase.RcsStandoffAlign && dockLateralErrM <= 0.6 && dockPortAngleErrDeg <= 4f && dockRelSpeedMs <= 0.3)
                    {
                        settledTimer += Time.deltaTime;
                        if (settledTimer >= 1.2f)
                        {
                            if (sub != null) StopCoroutine(sub);
                            StopAllPropulsionForDocking(rocket, turnRcsOff: false);
                            ResetRendezvousExecutionState();
                            break;
                        }
                    }
                    else
                    {
                        settledTimer = 0f;
                    }
                    yield return null;
                }
            }
            else
            {
                yield return StartCoroutine(ExecuteAutoDockCoroutine());
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                IsRunning = true;
                HasFinishedProgram = false;
                StatusState = MonitorStatusState.Running;
                StatusBadge = "RUNNING";
            }
        }

        IEnumerator ExecuteUndockBackAway(float backAwayDistMeters)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();

            yield return StartCoroutine(WaitForActiveRocket(5f));
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

            Rocket rocket = GetControlledRocket();
            if (rocket == null || rocket.partHolder == null) yield break;

            float targetBackDist = backAwayDistMeters > 2f ? backAwayDistMeters : 25f;

            DockingPortModule portToDetach = null;
            if (dockMyPort != null && dockMyPort.Rocket == rocket && RendezvousMath.IsPortOccupied(dockMyPort))
                portToDetach = dockMyPort;

            if (portToDetach == null)
            {
                DockingPortModule[] ports = null;
                try { ports = rocket.partHolder.GetModules<DockingPortModule>(); } catch { ports = null; }
                if (ports != null)
                {
                    for (int i = 0; i < ports.Length; i++)
                    {
                        DockingPortModule p = ports[i];
                        if (p == null || !RendezvousMath.IsPortOccupied(p)) continue;
                        Part part = p.GetComponentInParent<Part>();
                        if (part != null && part.GetModules<DetachModule>() != null && part.GetModules<DetachModule>().Length > 0)
                        {
                            portToDetach = p;
                            break;
                        }
                    }
                }
            }

            if (portToDetach == null)
            {
                SafeMsgLog(Localization.T("Tidak ada docking port terhubung", "No occupied docking port"));
                yield break;
            }

            RendezvousMath.TryGetPortInfo(rocket, portToDetach, out DockingPortInfo portInfo);
            Vector2 detachDirAway = portInfo.IsValid ? -portInfo.OutwardNormalUnity : Vector2.down;
            Vector2 sepOriginUnity = portInfo.IsValid ? portInfo.WorldPosUnity : (rocket.rb2d != null ? rocket.rb2d.worldCenterOfMass : Vector2.zero);

            Part portPart = portToDetach.GetComponentInParent<Part>();
            if (portPart != null)
            {
                try
                {
                    DetachModule[] detaches = portPart.GetModules<DetachModule>();
                    var useData = new UsePartData(new UsePartData.SharedData(false), null);
                    if (detaches != null && detaches.Length > 0)
                        detaches[0].Detach(useData);
                    else if (portPart.onPartUsed != null)
                        portPart.onPartUsed.Invoke(useData);
                }
                catch { }
            }

            float waitElapsed = 0f;
            while (waitElapsed < 0.6f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                waitElapsed += Time.deltaTime;
                yield return null;
            }

            rocket = GetControlledRocket() ?? GetActivePlayerRocket();
            if (rocket == null || !HasControlAuthorityForSelf(rocket)) yield break;

            if (rocket.throttle != null)
            {
                rocket.throttle.throttleOn.Value = false;
                rocket.throttle.throttlePercent.Value = 0f;
            }
            if (rocket.arrowkeys != null && HasUsableRcs(rocket))
                rocket.arrowkeys.rcs.Value = true;

            isExecutingRendezvous = true;
            currentDockingPhase = DockingPhase.RelVelKill;
            Double2 sepOriginGlobal = WorldView.main != null ? WorldView.ToGlobalPosition(sepOriginUnity) : Double2.zero;

            float timer = 0f;
            while (timer < 25.0f)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket() ?? GetActivePlayerRocket();
                if (rocket == null || !HasControlAuthorityForSelf(rocket)) break;

                Double2 myGPos = rocket.rb2d != null && WorldView.main != null
                    ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                    : rocket.location.Value.position;
                double sepDist = (myGPos - sepOriginGlobal).magnitude;
                if (sepDist >= targetBackDist)
                    break;

                if (RendezvousMath.TryGetPortInfo(rocket, portToDetach, out DockingPortInfo curPortInfo))
                    detachDirAway = -curPortInfo.OutwardNormalUnity;

                Vector2 relVel = rocket.rb2d != null ? rocket.rb2d.linearVelocity : Vector2.zero;
                Rocket nearest = null;
                double bestD = 500.0;
                if (GameManager.main != null && GameManager.main.rockets != null)
                {
                    for (int i = 0; i < GameManager.main.rockets.Count; i++)
                    {
                        Rocket r = GameManager.main.rockets[i];
                        if (r == null || r == rocket || !RendezvousMath.IsRocketLoadedInPhysics(r)) continue;
                        double d = Vector2.Distance(r.rb2d.worldCenterOfMass, rocket.rb2d.worldCenterOfMass);
                        if (d < bestD) { bestD = d; nearest = r; }
                    }
                }
                if (nearest != null)
                {
                    sepDist = bestD;
                    if (sepDist >= targetBackDist) break;
                    Vector2 vDiff = rocket.rb2d.linearVelocity - nearest.rb2d.linearVelocity;
                    Vector2 desiredV = detachDirAway * 1.6f;
                    SetRcsWorldCommand(ComputeRcsWorldVelocityCommand(rocket, desiredV - vDiff, 0.05f, 1.0f, Time.fixedDeltaTime));
                }
                else
                {
                    SetRcsWorldCommand(detachDirAway);
                }

                CurrentDetailText = $"Back Away   {FmtInvariant(sepDist, "0.0")}/{FmtInvariant(targetBackDist, "0")} m";
                timer += Time.fixedDeltaTime;
                yield return new WaitForFixedUpdate();
            }

            StopAllPropulsionForDocking(rocket, turnRcsOff: true);
            ResetRendezvousExecutionState();
        }

        static string FmtInvariant(double v, string fmt)
        {
            return v.ToString(fmt, CultureInfo.InvariantCulture);
        }

        static string FormatCompactSeconds(double sec)
        {
            if (!IsFinite(sec) || sec < 0.0) return "0s";
            int total = (int)Math.Round(sec);
            int hrs = total / 3600;
            int mins = (total % 3600) / 60;
            int secs = total % 60;
            if (hrs > 0) return $"{hrs}h {mins:D2}m";
            if (mins > 0) return $"{mins}m {secs:D2}s";
            return $"{secs}s";
        }
    }
}
