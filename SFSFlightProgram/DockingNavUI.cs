using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.UI.ModGUI;
using SFS.World;
using SFS.World.Maps;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ModType = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;

namespace SFSFlightProgram
{
    [HarmonyPatch(typeof(PlayerController), "TrackPlayer")]
    internal static class PlayerControllerTrackPlayerDockPatch
    {
        static bool Prefix()
        {
            if (DockingNavUI.IsRemoteCameraFocusActive)
            {
                DockingNavUI.ApplyRemoteTrackPlayerOverride();
                return false;
            }
            return true;
        }

        static void Postfix()
        {
            DockingNavUI.ApplyCameraFocusOverrideIfActive();
        }
    }

    [HarmonyPatch(typeof(PlayerController), "ClampTrackingOffset")]
    internal static class PlayerControllerClampTrackingOffsetDockPatch
    {
        static bool Prefix(Vector2 newValue, ref Vector2 __result)
        {
            if (DockingNavUI.IsRemoteCameraFocusActive)
            {
                __result = newValue;
                return false;
            }
            return true;
        }
    }

    public static class DockingNavUI
    {
        enum PickMode
        {
            None = 0,
            PickTargetPort = 1,
            PickMyPort = 2
        }

        sealed class PortHighlightVisual
        {
            public LineRenderer Ring;
            public LineRenderer Arrow;
            public GameObject PillBg;
            public RectTransform PillRt;
            public Text Label;
        }

        sealed class DockingOverlayRunner : MonoBehaviour
        {
            float uiTimer = 0f;
            float rescanTimer = 0f;

            void Update()
            {
                try
                {
                    if (pickMode != PickMode.None)
                        HandlePickInput();

                    UpdateWorldPortMarkers();
                    UpdatePickPortHighlightsAndBanner();

                    if (IsOpen)
                    {
                        uiTimer += Time.unscaledDeltaTime;
                        rescanTimer += Time.unscaledDeltaTime;
                        if (uiTimer >= 0.20f)
                        {
                            uiTimer = 0f;
                            bool rescan = rescanTimer >= 1.0f;
                            if (rescan) rescanTimer = 0f;
                            RefreshContents(forceRescan: rescan);
                        }
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("DockingNavUI_Runner", "DockingNavUI.Runner error", ex);
                }
            }

            void LateUpdate()
            {
                try
                {
                    ApplyCameraFocusOverrideIfActive();
                }
                catch { }
            }
        }

        const int RowsPerPage = 4;
        const int CircleSegments = 20;
        static readonly int WinID = Builder.GetRandomID();

        static GameObject overlayHost;
        static LineRenderer targetAxisLine;
        static LineRenderer targetDiamondLine;
        static LineRenderer myPortLine;
        static readonly List<PortHighlightVisual> pickHighlightPool = new List<PortHighlightVisual>(8);

        static GameObject pickBannerRoot;
        static GameObject pickBannerBoxGo;
        static Label pickBannerLabel;
        static Canvas pickLabelsCanvas;
        static Font cachedBannerFont;

        static GameObject holder;
        static Button pickTargetBtn;
        static Button pickMyPortBtn;
        static Label tgtCycleLabel;
        static Label myCycleLabel;
        static Label statusLabel;
        static Button[] rocketRowButtons = new Button[RowsPerPage];
        static Label pageLabel;
        static Label telemetryLabel;
        static Button engageDockBtn;
        static Button rendezvousHoldBtn;
        static Button abortClearBtn;

        static PickMode pickMode = PickMode.None;
        static bool isCameraFocusActive = false;
        static bool hasFramedFocusDistance = false;
        static Rocket focusCameraRocket = null;
        static Rocket savedOriginRocket = null;
        static Vector2 savedCameraOffset = Vector2.zero;
        static float savedCameraDistance = 30f;
        static bool isPointerTracking = false;
        static Vector2 pointerDownScreenPos = Vector2.zero;
        const float DragThresholdPx = 10f;
        static DockingPortModule hoveredPortModule = null;
        static string hoveredPortLabel = "";

        static string feedbackMsg = "";
        static float feedbackExpireTime = -999f;
        static readonly List<Rocket> cachedTargetRockets = new List<Rocket>();
        static int scrollOffset = 0;

        static readonly List<RaycastResult> uiRaycastHits = new List<RaycastResult>(16);
        static readonly MethodInfo trackPlayerMethod = AccessTools.Method(typeof(PlayerController), "TrackPlayer");
        static Func<KeyCode, bool> getKeyDownFn;
        static bool keyInputChecked = false;

        static readonly Color ColorTextPrimary = Color.white;
        static readonly Color ColorTextSoft = new Color(0.88f, 0.90f, 0.94f, 1f);
        static readonly Color ColorTextMuted = new Color(0.64f, 0.68f, 0.74f, 1f);
        static readonly Color ColorReticleIdle = new Color(0.92f, 0.95f, 0.98f, 0.85f);
        static readonly Color ColorReticleHover = new Color(0.96f, 0.82f, 0.44f, 1f);
        static readonly Color ColorCorridorGuide = new Color(0.82f, 0.89f, 0.96f, 0.45f);
        static readonly Color ColorPillBg = new Color(0.06f, 0.08f, 0.10f, 0.84f);
        static readonly Color ColorPillBorder = new Color(1f, 1f, 1f, 0.16f);

        public static bool IsOpen => holder != null && holder.activeSelf;
        public static bool IsRemoteCameraFocusActive => isCameraFocusActive && pickMode == PickMode.PickTargetPort;

        static void SetButtonState(Button btn, Color textColor, float alpha)
        {
            if (btn == null || (Transform)btn == null) return;
            btn.TextColor = textColor;
            GameObject go = ((Transform)btn).gameObject;
            CanvasGroup cg = go.GetComponent<CanvasGroup>();
            if (cg == null) cg = go.AddComponent<CanvasGroup>();
            cg.alpha = Mathf.Clamp(alpha, 0.25f, 1f);
        }

        static void AddDivider(Window win, float width)
        {
            GameObject div = new GameObject("Divider");
            div.transform.SetParent((Transform)win, false);
            UnityEngine.UI.Image img = div.AddComponent<UnityEngine.UI.Image>();
            img.color = new Color(1f, 1f, 1f, 0.08f);
            img.raycastTarget = false;
            ModUiStyleHelper.SetFixedSize(div.transform, width, 1f);
        }

        static bool IsEscapeKeyDown()
        {
            if (!keyInputChecked)
            {
                keyInputChecked = true;
                try
                {
                    System.Type inputType = AccessTools.TypeByName("UnityEngine.Input");
                    MethodInfo m = inputType != null ? AccessTools.Method(inputType, "GetKeyDown", new[] { typeof(KeyCode) }) : null;
                    if (m != null)
                        getKeyDownFn = (Func<KeyCode, bool>)Delegate.CreateDelegate(typeof(Func<KeyCode, bool>), m);
                }
                catch { getKeyDownFn = null; }
            }

            if (getKeyDownFn == null) return false;
            try { return getKeyDownFn(KeyCode.Escape); }
            catch { return false; }
        }

        static void EnsureOverlayHost()
        {
            if (overlayHost != null) return;
            overlayHost = new GameObject("SFSFlightProgram_DockingOverlay");
            overlayHost.AddComponent<DockingOverlayRunner>();
        }

        public static void ToggleGUI()
        {
            if (IsOpen) CloseGUI();
            else OpenGUI();
        }

        public static void CloseGUI()
        {
            ExitPickModeAndRestoreCamera();
            try
            {
                if (holder != null)
                    UnityEngine.Object.Destroy(holder);
            }
            catch { }

            holder = null;
            pickTargetBtn = null;
            pickMyPortBtn = null;
            tgtCycleLabel = null;
            myCycleLabel = null;
            statusLabel = null;
            pageLabel = null;
            telemetryLabel = null;
            engageDockBtn = null;
            rendezvousHoldBtn = null;
            abortClearBtn = null;
            for (int i = 0; i < rocketRowButtons.Length; i++)
                rocketRowButtons[i] = null;
            cachedTargetRockets.Clear();
            scrollOffset = 0;
        }

        public static void CleanupAll()
        {
            CloseGUI();
            DestroyWorldPortMarkers();
            DestroyPickHighlightPool();
            DestroyPickBanner();
            try
            {
                if (overlayHost != null)
                    UnityEngine.Object.Destroy(overlayHost);
            }
            catch { }
            overlayHost = null;
            feedbackMsg = "";
            feedbackExpireTime = -999f;
        }

        public static void OpenGUI()
        {
            try
            {
                CloseGUI();
                EnsureOverlayHost();

                holder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "DockingNavUIWindow");
                Window win = Builder.CreateWindow(holder.transform, WinID, 476, 646, 210, 120, true, true, 0.92f,
                    Localization.T("Rendezvous", "Rendezvous"));
                win.CreateLayoutGroup(ModType.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(12, 12, 8, 14));
                PlatformCompat.ApplyMobileWindowLayout(holder, win, 476f, 646f, dockTopRight: false, reserveBottomControls: true);

                Container headerRow = Builder.CreateContainer(win);
                headerRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleRight, 6);
                ModUiStyleHelper.SetFixedSize((Transform)headerRow, 452, 30);

                Builder.CreateButton(headerRow, 108, 28, 0, 0, () => RefreshContents(forceRescan: true),
                    Localization.T("Segarkan", "Refresh"));
                Builder.CreateButton(headerRow, 102, 28, 0, 0, CloseGUI,
                    Localization.T("Tutup", "Close"));

                Container pickRow = Builder.CreateContainer(win);
                pickRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8);
                ModUiStyleHelper.SetFixedSize((Transform)pickRow, 452, 34);

                pickTargetBtn = Builder.CreateButton(pickRow, 222, 32, 0, 0, OnTogglePickTargetClicked,
                    Localization.T("Pilih Port Target", "Select Target Port"));
                pickMyPortBtn = Builder.CreateButton(pickRow, 222, 32, 0, 0, OnTogglePickMyPortClicked,
                    Localization.T("Pilih Port Saya", "Select My Port"));

                Container tgtCycleRow = Builder.CreateContainer(win);
                tgtCycleRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)tgtCycleRow, 452, 26);

                Label tgtPrefix = Builder.CreateLabel(tgtCycleRow, 66, 24, 0, 0, Localization.T("Target", "Target"));
                tgtPrefix.Color = ColorTextMuted;
                tgtPrefix.FontSize = 12.5f;
                ModUiStyleHelper.SetLabelAlignment(tgtPrefix, 513);

                Builder.CreateButton(tgtCycleRow, 36, 26, 0, 0, () => CyclePort(isTarget: true, -1), "<");

                tgtCycleLabel = Builder.CreateLabel(tgtCycleRow, 294, 24, 0, 0, "-");
                tgtCycleLabel.Color = ColorTextPrimary;
                tgtCycleLabel.FontSize = 12.5f;
                tgtCycleLabel.AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(tgtCycleLabel, 514);

                Builder.CreateButton(tgtCycleRow, 36, 26, 0, 0, () => CyclePort(isTarget: true, +1), ">");

                Container myCycleRow = Builder.CreateContainer(win);
                myCycleRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)myCycleRow, 452, 26);

                Label myPrefix = Builder.CreateLabel(myCycleRow, 66, 24, 0, 0, Localization.T("Wahana", "Vessel"));
                myPrefix.Color = ColorTextMuted;
                myPrefix.FontSize = 12.5f;
                ModUiStyleHelper.SetLabelAlignment(myPrefix, 513);

                Builder.CreateButton(myCycleRow, 36, 26, 0, 0, () => CyclePort(isTarget: false, -1), "<");

                myCycleLabel = Builder.CreateLabel(myCycleRow, 294, 24, 0, 0, "-");
                myCycleLabel.Color = ColorTextPrimary;
                myCycleLabel.FontSize = 12.5f;
                myCycleLabel.AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(myCycleLabel, 514);

                Builder.CreateButton(myCycleRow, 36, 26, 0, 0, () => CyclePort(isTarget: false, +1), ">");

                statusLabel = Builder.CreateLabel(win, 452, 42, 0, 0, "");
                statusLabel.Color = ColorTextSoft;
                statusLabel.FontSize = 12.5f;
                statusLabel.AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(statusLabel, 513);

                AddDivider(win, 452);

                Box listBox = Builder.CreateBox(win, 452, 198, 0, 0, 0.24f);
                listBox.CreateLayoutGroup(ModType.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(8, 8, 6, 6));
                ModUiStyleHelper.SetFixedSize((Transform)listBox, 452, 198);

                Label listHdr = Builder.CreateLabel(listBox, 434, 18, 0, 0,
                    Localization.T("Wahana", "Vessels"));
                listHdr.Color = ColorTextMuted;
                listHdr.FontSize = 12f;
                ModUiStyleHelper.SetLabelAlignment(listHdr, 513);

                for (int i = 0; i < RowsPerPage; i++)
                {
                    int slot = i;
                    rocketRowButtons[i] = Builder.CreateButton(listBox, 434, 32, 0, 0, () => OnRocketRowClicked(slot), "");
                }

                Container pageRow = Builder.CreateContainer(listBox);
                pageRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8);
                ModUiStyleHelper.SetFixedSize((Transform)pageRow, 434, 26);

                Builder.CreateButton(pageRow, 110, 24, 0, 0, () => ChangeScroll(-RowsPerPage),
                    Localization.T("Sebelumnya", "Prev"));

                pageLabel = Builder.CreateLabel(pageRow, 198, 24, 0, 0, "1 / 1");
                pageLabel.Color = ColorTextMuted;
                pageLabel.FontSize = 12f;
                ModUiStyleHelper.SetLabelAlignment(pageLabel, 514);

                Builder.CreateButton(pageRow, 110, 24, 0, 0, () => ChangeScroll(RowsPerPage),
                    Localization.T("Berikutnya", "Next"));

                telemetryLabel = Builder.CreateLabel(win, 452, 40, 0, 0, "Dist --   Rel --   Idle\nLat --   Angle --   RCS Off");
                telemetryLabel.Color = ColorTextSoft;
                telemetryLabel.FontSize = 12f;
                telemetryLabel.AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(telemetryLabel, 514);

                Container actionRow1 = Builder.CreateContainer(win);
                actionRow1.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8);
                ModUiStyleHelper.SetFixedSize((Transform)actionRow1, 452, 34);

                engageDockBtn = Builder.CreateButton(actionRow1, 222, 32, 0, 0, OnEngageAutoDockClicked,
                    Localization.T("Auto Dock", "Auto Dock"));
                rendezvousHoldBtn = Builder.CreateButton(actionRow1, 222, 32, 0, 0, OnRendezvousHoldClicked,
                    Localization.T("Tahan", "Hold"));

                abortClearBtn = Builder.CreateButton(win, 452, 32, 0, 0, OnAbortOrClearClicked,
                    Localization.T("Hapus", "Clear"));

                Rocket active = FlightComputer.GetActivePlayerRocket();
                if (active != null)
                {
                    FlightComputer fc = ResolveComputer(active, createIfMissing: false);
                    fc?.EnsureDefaultMyPort(active);
                }

                RefreshContents(forceRescan: true);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DockingNavUI_Open", "DockingNavUI.OpenGUI error", ex);
            }
        }

        static FlightComputer ResolveComputer(Rocket activeRocket, bool createIfMissing)
        {
            if (activeRocket == null) return null;
            FlightComputer fc = FlightComputerManager.GetComputerForRocket(activeRocket);
            if (fc == null && createIfMissing)
                fc = FlightComputerManager.GetOrCreateAdHocComputerForRocket(activeRocket);
            return fc;
        }

        static void SetFeedback(string msg, bool isError, float durationSec = 4.5f)
        {
            feedbackMsg = msg ?? "";
            feedbackExpireTime = Time.unscaledTime + durationSec;
        }

        static void EnforceRealtime1xForRemotePick()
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

        internal static void ApplyRemoteTrackPlayerOverride()
        {
            if (!IsRemoteCameraFocusActive || focusCameraRocket == null)
                return;
            if (WorldView.main == null)
                return;

            try
            {
                if (!RendezvousMath.TryGetRocketGlobalKinematics(focusCameraRocket, out SFS.WorldBase.Planet planet, out Double2 gPos, out Double2 gVel, out _))
                    return;

                if (!hasFramedFocusDistance && RendezvousMath.IsRocketLoadedAndRendered(focusCameraRocket))
                {
                    hasFramedFocusDistance = true;
                    float fitZoom = Mathf.Clamp(RendezvousMath.EstimateRocketBoundingRadius(focusCameraRocket) * 3.2f, 35f, 240f);
                    if (PlayerController.main != null && !object.ReferenceEquals(PlayerController.main.cameraDistance, null))
                        PlayerController.main.cameraDistance.Value = fitZoom;
                }

                Vector2 panOffset = (PlayerController.main != null && !object.ReferenceEquals(PlayerController.main.cameraOffset, null))
                    ? PlayerController.main.cameraOffset.Value
                    : Vector2.zero;

                Double2 camGlobalPos = gPos + new Double2(panOffset.x, panOffset.y);
                Location baseLoc = focusCameraRocket.location != null ? focusCameraRocket.location.Value : default(Location);
                double locTime = WorldTime.main != null ? WorldTime.main.worldTime : baseLoc.time;
                Location viewLoc = new Location(locTime, planet, camGlobalPos, gVel);
                WorldView.main.SetViewLocation(viewLoc);

                float camDist = (PlayerController.main != null && !object.ReferenceEquals(PlayerController.main.cameraDistance, null))
                    ? PlayerController.main.cameraDistance.Value
                    : 75f;
                if (!object.ReferenceEquals(WorldView.main.viewDistance, null))
                    WorldView.main.viewDistance.Value = camDist;

                if (WorldView.main.worldCamera != null)
                {
                    if (!object.ReferenceEquals(WorldView.main.worldCamera.position, null))
                        WorldView.main.worldCamera.position.Value = WorldView.ToLocalPosition(camGlobalPos);
                    if (!object.ReferenceEquals(WorldView.main.worldCamera.distance, null))
                        WorldView.main.worldCamera.distance.Value = camDist;
                }
            }
            catch { }
        }

        internal static void ApplyCameraFocusOverrideIfActive()
        {
            if (!isCameraFocusActive || focusCameraRocket == null)
                return;
            if (WorldView.main == null || WorldView.main.worldCamera == null)
                return;

            if (IsRemoteCameraFocusActive)
            {
                ApplyRemoteTrackPlayerOverride();
                return;
            }

            if (!RendezvousMath.IsRocketLoadedAndRendered(focusCameraRocket))
                return;

            if (RendezvousMath.TryGetRocketVisualCenterUnity(focusCameraRocket, out Vector2 centerUnity))
            {
                if (!object.ReferenceEquals(WorldView.main.worldCamera.position, null))
                    WorldView.main.worldCamera.position.Value = centerUnity;
            }
        }

        static void SaveCameraStateOnce()
        {
            if (isCameraFocusActive || PlayerController.main == null)
                return;

            try
            {
                savedCameraOffset = !object.ReferenceEquals(PlayerController.main.cameraOffset, null)
                    ? PlayerController.main.cameraOffset.Value
                    : Vector2.zero;
                savedCameraDistance = !object.ReferenceEquals(PlayerController.main.cameraDistance, null)
                    ? PlayerController.main.cameraDistance.Value
                    : 30f;
            }
            catch
            {
                savedCameraOffset = Vector2.zero;
                savedCameraDistance = 30f;
            }
        }

        static void EnsureMapViewClosed()
        {
            try
            {
                if (Map.manager != null && !object.ReferenceEquals(Map.manager.mapMode, null) && Map.manager.mapMode.Value)
                    Map.manager.mapMode.Value = false;
            }
            catch { }
        }

        static void ExitPickModeAndRestoreCamera()
        {
            pickMode = PickMode.None;
            focusCameraRocket = null;
            hoveredPortModule = null;
            hoveredPortLabel = "";
            isPointerTracking = false;
            hasFramedFocusDistance = false;
            HideAllPickHighlights();
            HidePickBanner();

            Rocket originToRestore = savedOriginRocket;
            savedOriginRocket = null;

            bool wasFocusActive = isCameraFocusActive;
            isCameraFocusActive = false;
            Main.IsRemotePortPicking = false;

            if (!wasFocusActive)
                return;

            try
            {
                if (PlayerController.main != null)
                {
                    if (!object.ReferenceEquals(PlayerController.main.cameraOffset, null))
                        PlayerController.main.cameraOffset.Value = savedCameraOffset;
                    if (!object.ReferenceEquals(PlayerController.main.cameraDistance, null))
                        PlayerController.main.cameraDistance.Value = savedCameraDistance;
                }

                Rocket restoreRocket = originToRestore ?? FlightComputer.GetActivePlayerRocket();
                if (WorldView.main != null && restoreRocket != null && restoreRocket.location != null)
                    WorldView.main.SetViewLocation(restoreRocket.location.Value);

                if (PlayerController.main != null)
                    trackPlayerMethod?.Invoke(PlayerController.main, null);
                else if (WorldView.main != null)
                    WorldView.main.SetViewLocation(WorldView.main.ViewLocation);
            }
            catch { }
        }

        static void EnterPickTargetPortMode(Rocket preferredTarget = null)
        {
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;

            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            Rocket focusRocket = preferredTarget;
            if (focusRocket == null && fc.dockTargetRocket != null && fc.dockTargetRocket != active &&
                RendezvousMath.GetUnoccupiedPorts(fc.dockTargetRocket).Count > 0)
            {
                focusRocket = fc.dockTargetRocket;
            }
            if (focusRocket == null)
            {
                List<Rocket> candidates = RendezvousMath.GetSamePlanetRocketsWithFreePorts(active);
                if (candidates.Count > 0)
                    focusRocket = candidates[0];
            }

            if (focusRocket == null)
            {
                ExitPickModeAndRestoreCamera();
                string noTargets = Localization.T(
                    "Tidak ada roket dengan port kosong",
                    "No vessel with free docking port");
                SetFeedback(noTargets, true, 5.0f);
                MsgDrawer.main?.Log(noTargets);
                RefreshContents(forceRescan: true);
                return;
            }

            List<DockingPortInfo> freePorts = RendezvousMath.GetUnoccupiedPorts(focusRocket);
            if (freePorts.Count == 0)
            {
                ExitPickModeAndRestoreCamera();
                SetFeedback(Localization.T("Docking port sudah terpakai", "Docking port occupied"), true);
                RefreshContents(forceRescan: true);
                return;
            }

            if (fc.dockTargetRocket != focusRocket || fc.dockTargetPort == null || fc.dockTargetPort.Rocket != focusRocket)
            {
                DockingPortInfo? best = RendezvousMath.SelectBestDefaultPort(freePorts);
                if (best.HasValue)
                {
                    fc.EnsureDefaultMyPort(active);
                    fc.SetDockingTargetPort(focusRocket, best.Value.PortModule);
                }
            }

            EnsureOverlayHost();
            EnsureMapViewClosed();
            EnforceRealtime1xForRemotePick();
            SaveCameraStateOnce();

            savedOriginRocket = active;
            Main.IsRemotePortPicking = true;

            bool alreadyLoaded = RendezvousMath.IsRocketLoadedAndRendered(focusRocket);
            float focusZoom = alreadyLoaded
                ? Mathf.Clamp(RendezvousMath.EstimateRocketBoundingRadius(focusRocket) * 3.2f, 35f, 240f)
                : 90f;

            hasFramedFocusDistance = alreadyLoaded;
            isCameraFocusActive = true;
            focusCameraRocket = focusRocket;
            pickMode = PickMode.PickTargetPort;

            if (PlayerController.main != null)
            {
                if (!object.ReferenceEquals(PlayerController.main.cameraOffset, null))
                    PlayerController.main.cameraOffset.Value = Vector2.zero;
                if (!object.ReferenceEquals(PlayerController.main.cameraDistance, null))
                    PlayerController.main.cameraDistance.Value = focusZoom;
            }

            ApplyRemoteTrackPlayerOverride();
            string friendlyFocus = RendezvousMath.GetRocketDisplayName(focusRocket, "Target Vessel");
            SetFeedback(Localization.T(
                $"Pilih docking port pada {friendlyFocus}",
                $"Select docking port on {friendlyFocus}"), false, 8f);
            RefreshContents(forceRescan: false);
        }

        static void EnterPickMyPortMode()
        {
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;

            List<DockingPortInfo> myFree = RendezvousMath.GetUnoccupiedPorts(active);
            if (myFree.Count == 0)
            {
                ExitPickModeAndRestoreCamera();
                SetFeedback(Localization.T("Tidak ada docking port kosong di roket ini", "No unoccupied docking port on active vessel"), true);
                RefreshContents(forceRescan: false);
                return;
            }

            if (!RendezvousMath.IsRocketLoadedAndRendered(active))
            {
                ExitPickModeAndRestoreCamera();
                return;
            }

            EnsureOverlayHost();
            EnsureMapViewClosed();
            SaveCameraStateOnce();

            float focusZoom = Mathf.Clamp(RendezvousMath.EstimateRocketBoundingRadius(active) * 3.8f, 20f, 55f);
            isCameraFocusActive = true;
            focusCameraRocket = active;
            pickMode = PickMode.PickMyPort;

            if (PlayerController.main != null)
            {
                if (!object.ReferenceEquals(PlayerController.main.cameraOffset, null))
                    PlayerController.main.cameraOffset.Value = Vector2.zero;
                if (!object.ReferenceEquals(PlayerController.main.cameraDistance, null))
                    PlayerController.main.cameraDistance.Value = focusZoom;
            }

            ApplyCameraFocusOverrideIfActive();
            SetFeedback(Localization.T(
                "Pilih docking port pada roket aktif",
                "Select docking port on active vessel"), false, 8f);
            RefreshContents(forceRescan: false);
        }

        static void OnTogglePickTargetClicked()
        {
            if (pickMode == PickMode.PickTargetPort)
            {
                ExitPickModeAndRestoreCamera();
                RefreshContents(forceRescan: false);
                return;
            }
            EnterPickTargetPortMode();
        }

        static void OnTogglePickMyPortClicked()
        {
            if (pickMode == PickMode.PickMyPort)
            {
                ExitPickModeAndRestoreCamera();
                RefreshContents(forceRescan: false);
                return;
            }
            EnterPickMyPortMode();
        }

        static void CyclePort(bool isTarget, int delta)
        {
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;
            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            Rocket owner = isTarget ? fc.dockTargetRocket : active;
            if (owner == null)
            {
                SetFeedback(Localization.T("Pilih roket target", "Select target vessel"), true);
                RefreshContents(forceRescan: false);
                return;
            }

            List<DockingPortInfo> free = RendezvousMath.GetUnoccupiedPorts(owner);
            if (free.Count == 0)
            {
                SetFeedback(Localization.T("Docking port sudah terpakai", "Docking port occupied"), true);
                RefreshContents(forceRescan: true);
                return;
            }

            DockingPortModule current = isTarget ? fc.dockTargetPort : fc.dockMyPort;
            int idx = -1;
            for (int i = 0; i < free.Count; i++)
            {
                if (free[i].PortModule == current)
                {
                    idx = i;
                    break;
                }
            }

            int nextIdx = idx < 0
                ? 0
                : ((idx + delta) % free.Count + free.Count) % free.Count;

            DockingPortInfo chosen = free[nextIdx];
            if (isTarget)
            {
                fc.EnsureDefaultMyPort(active);
                fc.SetDockingTargetPort(owner, chosen.PortModule);
                string tName = RendezvousMath.GetRocketDisplayName(owner, "Target Vessel");
                SetFeedback(Localization.T(
                    $"Target port: {tName} ({chosen.PortLabel})",
                    $"Target port: {tName} ({chosen.PortLabel})"), false, 3.5f);
            }
            else
            {
                fc.SetDockingMyPort(chosen.PortModule);
                SetFeedback(Localization.T($"Port aktif: {chosen.PortLabel}", $"Active port: {chosen.PortLabel}"), false, 3.5f);
            }

            RefreshContents(forceRescan: false);
        }

        static void ChangeScroll(int delta)
        {
            scrollOffset += delta;
            RefreshContents(forceRescan: false);
        }

        static void OnRocketRowClicked(int slot)
        {
            int idx = scrollOffset + slot;
            if (idx < 0 || idx >= cachedTargetRockets.Count) return;

            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;

            Rocket target = cachedTargetRockets[idx];
            if (target == null) return;

            List<DockingPortInfo> free = RendezvousMath.GetUnoccupiedPorts(target);
            DockingPortInfo? best = RendezvousMath.SelectBestDefaultPort(free);
            if (!best.HasValue)
            {
                SetFeedback(Localization.T("Docking port sudah terpakai", "Docking port occupied"), true);
                RefreshContents(forceRescan: true);
                return;
            }

            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            fc.EnsureDefaultMyPort(active);
            fc.SetDockingTargetPort(target, best.Value.PortModule);

            if (pickMode == PickMode.PickTargetPort)
            {
                EnterPickTargetPortMode(target);
                return;
            }

            string tName = RendezvousMath.GetRocketDisplayName(target, "Target Vessel");
            SetFeedback(Localization.T(
                $"Target port: {tName} ({best.Value.PortLabel})",
                $"Target port: {tName} ({best.Value.PortLabel})"), false, 4.0f);
            RefreshContents(forceRescan: false);
        }

        static void OnEngageAutoDockClicked()
        {
            ExitPickModeAndRestoreCamera();
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;
            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            if (fc.isExecutingRendezvous && fc.dockHoldStandoffOnly)
            {
                fc.SwitchStandoffHoldToAutoDock();
                SetFeedback(Localization.T("Auto-Dock aktif", "Auto-Dock engaged"), false);
                RefreshContents(forceRescan: false);
                return;
            }

            if (!fc.TryStartAutoDock(holdStandoffOnly: false, out string failReason))
                SetFeedback(failReason, true, 5.5f);
            else
                SetFeedback(Localization.T("Auto-Dock aktif", "Auto-Dock engaged"), false, 3.0f);

            RefreshContents(forceRescan: false);
        }

        static void OnRendezvousHoldClicked()
        {
            ExitPickModeAndRestoreCamera();
            Rocket active = FlightComputer.GetActivePlayerRocket();
            if (active == null) return;
            FlightComputer fc = ResolveComputer(active, createIfMissing: true);
            if (fc == null) return;

            if (!fc.TryStartAutoDock(holdStandoffOnly: true, out string failReason))
                SetFeedback(failReason, true, 5.5f);
            else
                SetFeedback(Localization.T("Rendezvous aktif", "Rendezvous engaged"), false, 3.0f);

            RefreshContents(forceRescan: false);
        }

        static void OnAbortOrClearClicked()
        {
            ExitPickModeAndRestoreCamera();
            Rocket active = FlightComputer.GetActivePlayerRocket();
            FlightComputer fc = ResolveComputer(active, createIfMissing: false);
            if (fc != null)
            {
                fc.AbortAutoDock(clearSelection: true);
                SetFeedback(Localization.T("Docking dibatalkan", "Docking aborted"), false, 3.0f);
            }
            RefreshContents(forceRescan: true);
        }

        static bool IsScreenPosOverUI(Vector2 screenPos)
        {
            try
            {
                if (EventSystem.current != null)
                {
                    PointerEventData ped = new PointerEventData(EventSystem.current) { position = screenPos };
                    uiRaycastHits.Clear();
                    EventSystem.current.RaycastAll(ped, uiRaycastHits);
                    if (uiRaycastHits.Count > 0)
                        return true;
                }
            }
            catch { }

            try
            {
                if (holder != null && holder.activeInHierarchy)
                {
                    RectTransform[] rects = holder.GetComponentsInChildren<RectTransform>(false);
                    for (int i = 0; i < rects.Length; i++)
                    {
                        RectTransform rt = rects[i];
                        if (rt != null && rt.rect.width > 100f && rt.rect.height > 100f &&
                            RectTransformUtility.RectangleContainsScreenPoint(rt, screenPos, null))
                        {
                            return true;
                        }
                    }
                }

                if (pickBannerRoot != null && pickBannerRoot.activeInHierarchy && pickBannerBoxGo != null)
                {
                    RectTransform bannerRt = pickBannerBoxGo.GetComponent<RectTransform>();
                    if (bannerRt != null && RectTransformUtility.RectangleContainsScreenPoint(bannerRt, screenPos, null))
                        return true;
                }
            }
            catch { }

            return false;
        }

        static void HandlePickInput()
        {
            if (IsEscapeKeyDown() || MouseInputHelper.GetMouseDown(1))
            {
                ExitPickModeAndRestoreCamera();
                string cancelMsg = Localization.T("Pemilihan port dibatalkan", "Port selection cancelled");
                SetFeedback(cancelMsg, false, 3.0f);
                MsgDrawer.main?.Log(cancelMsg);
                RefreshContents(forceRescan: false);
                return;
            }

            Vector2 screenPos = MouseInputHelper.MousePosition;
            bool overUI = IsScreenPosOverUI(screenPos);
            bool focusLoaded = focusCameraRocket != null && RendezvousMath.IsRocketLoadedAndRendered(focusCameraRocket);

            if (!overUI && focusLoaded &&
                RendezvousMath.TryGetHoveredFreePort(screenPos, focusCameraRocket, out DockingPortInfo hovered))
            {
                hoveredPortModule = hovered.PortModule;
                hoveredPortLabel = hovered.PortLabel;
            }
            else
            {
                hoveredPortModule = null;
                hoveredPortLabel = "";
            }

            if (MouseInputHelper.GetMouseDown(0))
            {
                if (!overUI)
                {
                    isPointerTracking = true;
                    pointerDownScreenPos = screenPos;
                }
                else
                {
                    isPointerTracking = false;
                }
            }

            if (!MouseInputHelper.GetMouseUp(0))
                return;

            bool wasTracking = isPointerTracking;
            isPointerTracking = false;
            if (!wasTracking || overUI || !focusLoaded)
                return;

            if (Vector2.Distance(screenPos, pointerDownScreenPos) > DragThresholdPx)
                return;

            Rocket active = savedOriginRocket ?? FlightComputer.GetActivePlayerRocket();
            if (active == null)
            {
                ExitPickModeAndRestoreCamera();
                return;
            }

            bool pickOwn = pickMode == PickMode.PickMyPort;
            PortPickResult res = RendezvousMath.TryPickDockingPortAtScreenPosition(
                screenPos, active, pickOwn, out DockingPortInfo picked, out string msg);

            if (res == PortPickResult.Success && picked.IsValid && picked.PortModule != null)
            {
                FlightComputer fc = ResolveComputer(active, createIfMissing: true);
                if (fc != null)
                {
                    if (pickOwn)
                    {
                        fc.SetDockingMyPort(picked.PortModule);
                        msg = Localization.T(
                            $"Port aktif: {picked.PortLabel}",
                            $"Active port: {picked.PortLabel}");
                    }
                    else
                    {
                        fc.EnsureDefaultMyPort(active);
                        fc.SetDockingTargetPort(picked.Rocket, picked.PortModule);
                        string tName = RendezvousMath.GetRocketDisplayName(picked.Rocket, "Target Vessel");
                        msg = Localization.T(
                            $"Target port: {tName} ({picked.PortLabel})",
                            $"Target port: {tName} ({picked.PortLabel})");
                    }
                }

                ExitPickModeAndRestoreCamera();
                SetFeedback(msg, false, 4.5f);
                MsgDrawer.main?.Log(msg);
                RefreshContents(forceRescan: false);
            }
            else if (res == PortPickResult.NotADockingPort ||
                     res == PortPickResult.PortOccupied ||
                     res == PortPickResult.WrongRocket)
            {
                SetFeedback(msg, true, 5.0f);
                MsgDrawer.main?.Log(msg);
                RefreshContents(forceRescan: false);
            }
            else if (!string.IsNullOrEmpty(msg))
            {
                SetFeedback(msg, true, 3.0f);
                RefreshContents(forceRescan: false);
            }
        }

        static LineRenderer CreateMarkerLine(string name, Color color, int vertexCount, int sortOrder = 500)
        {
            EnsureOverlayHost();
            GameObject go = new GameObject(name);
            go.transform.SetParent(overlayHost.transform, false);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("UI/Default");
            if (shader != null) lr.material = new Material(shader);
            lr.useWorldSpace = true;
            lr.loop = false;
            lr.positionCount = vertexCount;
            lr.startColor = color;
            lr.endColor = color;
            lr.sortingOrder = sortOrder;
            lr.enabled = false;
            return lr;
        }

        static void DestroyWorldPortMarkers()
        {
            if (targetAxisLine != null) { UnityEngine.Object.Destroy(targetAxisLine.gameObject); targetAxisLine = null; }
            if (targetDiamondLine != null) { UnityEngine.Object.Destroy(targetDiamondLine.gameObject); targetDiamondLine = null; }
            if (myPortLine != null) { UnityEngine.Object.Destroy(myPortLine.gameObject); myPortLine = null; }
        }

        static void EnsurePickLabelsCanvas()
        {
            if (pickLabelsCanvas != null) return;
            EnsureOverlayHost();
            GameObject cGo = new GameObject("DockPickLabelsCanvas");
            cGo.transform.SetParent(overlayHost.transform, false);
            pickLabelsCanvas = cGo.AddComponent<Canvas>();
            pickLabelsCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            pickLabelsCanvas.sortingOrder = 580;

            CanvasGroup cg = cGo.AddComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.interactable = false;
        }

        static void DestroyPickHighlightPool()
        {
            for (int i = 0; i < pickHighlightPool.Count; i++)
            {
                if (pickHighlightPool[i].Ring != null) UnityEngine.Object.Destroy(pickHighlightPool[i].Ring.gameObject);
                if (pickHighlightPool[i].Arrow != null) UnityEngine.Object.Destroy(pickHighlightPool[i].Arrow.gameObject);
                if (pickHighlightPool[i].PillBg != null) UnityEngine.Object.Destroy(pickHighlightPool[i].PillBg);
                else if (pickHighlightPool[i].Label != null) UnityEngine.Object.Destroy(pickHighlightPool[i].Label.gameObject);
            }
            pickHighlightPool.Clear();

            if (pickLabelsCanvas != null)
            {
                UnityEngine.Object.Destroy(pickLabelsCanvas.gameObject);
                pickLabelsCanvas = null;
            }
        }

        static void HideAllPickHighlights()
        {
            for (int i = 0; i < pickHighlightPool.Count; i++)
            {
                SetLineEnabled(pickHighlightPool[i].Ring, false);
                SetLineEnabled(pickHighlightPool[i].Arrow, false);
                if (pickHighlightPool[i].PillBg != null && pickHighlightPool[i].PillBg.activeSelf)
                    pickHighlightPool[i].PillBg.SetActive(false);
                else if (pickHighlightPool[i].Label != null && pickHighlightPool[i].Label.gameObject.activeSelf)
                    pickHighlightPool[i].Label.gameObject.SetActive(false);
            }
        }

        static PortHighlightVisual GetOrCreatePickHighlight(int index)
        {
            EnsurePickLabelsCanvas();
            while (pickHighlightPool.Count <= index)
            {
                int idx = pickHighlightPool.Count;
                GameObject pillGo = new GameObject($"DockPickPill_{idx}");
                pillGo.transform.SetParent(pickLabelsCanvas.transform, false);
                RectTransform pillRt = pillGo.AddComponent<RectTransform>();
                pillRt.sizeDelta = new Vector2(96f, 20f);
                pillRt.pivot = new Vector2(0.5f, 0.5f);

                Image pillImg = pillGo.AddComponent<Image>();
                pillImg.sprite = ModUiStyleHelper.CreateRoundedFillSprite(7);
                pillImg.type = Image.Type.Sliced;
                pillImg.color = ColorPillBg;
                pillImg.raycastTarget = false;

                GameObject borderGo = new GameObject("Border");
                borderGo.transform.SetParent(pillGo.transform, false);
                RectTransform borderRt = borderGo.AddComponent<RectTransform>();
                borderRt.anchorMin = Vector2.zero;
                borderRt.anchorMax = Vector2.one;
                borderRt.offsetMin = Vector2.zero;
                borderRt.offsetMax = Vector2.zero;
                Image borderImg = borderGo.AddComponent<Image>();
                borderImg.sprite = ModUiStyleHelper.CreateRoundedBorderSprite(7, 1f);
                borderImg.type = Image.Type.Sliced;
                borderImg.color = ColorPillBorder;
                borderImg.raycastTarget = false;

                GameObject lblGo = new GameObject("Text");
                lblGo.transform.SetParent(pillGo.transform, false);
                RectTransform rt = lblGo.AddComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = new Vector2(6f, 1f);
                rt.offsetMax = new Vector2(-6f, -1f);

                Text lbl = lblGo.AddComponent<Text>();
                lbl.font = ResolveBannerFont();
                lbl.fontSize = PlatformCompat.IsMobile ? 11 : 12;
                lbl.fontStyle = FontStyle.Normal;
                lbl.alignment = TextAnchor.MiddleCenter;
                lbl.color = ColorReticleIdle;
                lbl.raycastTarget = false;

                pillGo.SetActive(false);

                pickHighlightPool.Add(new PortHighlightVisual
                {
                    Ring = CreateMarkerLine($"DockPickRing_{idx}", ColorReticleIdle, CircleSegments + 1, 520),
                    Arrow = CreateMarkerLine($"DockPickArrow_{idx}", ColorReticleIdle, 4, 520),
                    PillBg = pillGo,
                    PillRt = pillRt,
                    Label = lbl
                });
            }
            return pickHighlightPool[index];
        }

        static Font ResolveBannerFont()
        {
            if (cachedBannerFont != null) return cachedBannerFont;
            try { cachedBannerFont = UnityEngine.Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (cachedBannerFont == null)
            {
                try { cachedBannerFont = UnityEngine.Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { }
            }
            if (cachedBannerFont == null)
            {
                try { cachedBannerFont = Font.CreateDynamicFontFromOSFont("Arial", 16); } catch { }
            }
            return cachedBannerFont;
        }

        static void EnsurePickBanner()
        {
            if (pickBannerRoot != null) return;
            EnsureOverlayHost();

            pickBannerRoot = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "DockPickHudBanner");

            Box bannerBox = Builder.CreateBox(pickBannerRoot.transform, 412, 40, 0, 0, 0.88f);
            bannerBox.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 8, new RectOffset(14, 8, 5, 5));
            ModUiStyleHelper.SetFixedSize((Transform)bannerBox, 412, 40);
            pickBannerBoxGo = ((Transform)bannerBox).gameObject;

            RectTransform bgRt = pickBannerBoxGo.GetComponent<RectTransform>();
            if (bgRt != null)
            {
                bgRt.anchorMin = new Vector2(0.5f, 1f);
                bgRt.anchorMax = new Vector2(0.5f, 1f);
                bgRt.pivot = new Vector2(0.5f, 1f);
                bgRt.anchoredPosition = new Vector2(0f, -72f);
            }

            pickBannerLabel = Builder.CreateLabel(bannerBox, 294, 26, 0, 0, "");
            pickBannerLabel.Color = ColorTextPrimary;
            pickBannerLabel.FontSize = 13.5f;
            pickBannerLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(pickBannerLabel, 513);

            Builder.CreateButton(bannerBox, 88, 28, 0, 0, () =>
            {
                ExitPickModeAndRestoreCamera();
                RefreshContents(forceRescan: false);
            }, Localization.T("Kembali", "Return"));

            pickBannerRoot.SetActive(false);
        }

        static void HidePickBanner()
        {
            if (pickBannerRoot != null && pickBannerRoot.activeSelf)
                pickBannerRoot.SetActive(false);
        }

        static void DestroyPickBanner()
        {
            if (pickBannerRoot != null)
            {
                UnityEngine.Object.Destroy(pickBannerRoot);
                pickBannerRoot = null;
                pickBannerBoxGo = null;
                pickBannerLabel = null;
            }
        }

        static void UpdatePickPortHighlightsAndBanner()
        {
            bool inMap = false;
            try
            {
                inMap = Map.manager != null && !object.ReferenceEquals(Map.manager.mapMode, null) && Map.manager.mapMode.Value;
            }
            catch { inMap = false; }

            if (pickMode == PickMode.None || focusCameraRocket == null || inMap)
            {
                HideAllPickHighlights();
                HidePickBanner();
                return;
            }

            string fallbackLabel = pickMode == PickMode.PickMyPort ? "Active Vessel" : "Target Vessel";
            string rName = RendezvousMath.GetRocketDisplayName(focusCameraRocket, fallbackLabel);

            if (!RendezvousMath.IsRocketLoadedAndRendered(focusCameraRocket))
            {
                HideAllPickHighlights();
                EnsurePickBanner();
                if (pickBannerRoot != null && !pickBannerRoot.activeSelf)
                    pickBannerRoot.SetActive(true);
                if (pickBannerLabel != null)
                {
                    pickBannerLabel.Color = ColorTextPrimary;
                    pickBannerLabel.Text = Localization.T(
                        $"Memuat {rName}...",
                        $"Loading {rName}...");
                }
                return;
            }

            List<DockingPortInfo> freePorts = RendezvousMath.GetUnoccupiedPorts(focusCameraRocket);
            if (freePorts.Count == 0)
            {
                HideAllPickHighlights();
                EnsurePickBanner();
                if (pickBannerRoot != null && !pickBannerRoot.activeSelf)
                    pickBannerRoot.SetActive(true);
                if (pickBannerLabel != null)
                {
                    pickBannerLabel.Color = ColorTextSoft;
                    pickBannerLabel.Text = Localization.T(
                        $"Tidak ada port kosong pada {rName}",
                        $"No free port on {rName}");
                }
                return;
            }

            float viewSpan = 25f;
            try
            {
                if (WorldView.main != null && WorldView.main.worldCamera != null &&
                    !object.ReferenceEquals(WorldView.main.worldCamera.distance, null))
                {
                    viewSpan = Mathf.Max(4f, WorldView.main.worldCamera.distance.Value);
                }
            }
            catch { }

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4.5f);
            float baseRadius = Mathf.Clamp(viewSpan * 0.024f, 0.70f, 4.0f) * (1f + 0.08f * pulse);
            float baseWidth = Mathf.Clamp(viewSpan * 0.0045f, 0.06f, 0.75f);
            Camera mainCam = Camera.main;

            for (int i = 0; i < freePorts.Count; i++)
            {
                DockingPortInfo p = freePorts[i];
                bool isHovered = hoveredPortModule != null && p.PortModule == hoveredPortModule;

                PortHighlightVisual vis = GetOrCreatePickHighlight(i);
                Color col = isHovered ? ColorReticleHover : ColorReticleIdle;
                float r = isHovered ? baseRadius * 1.25f : baseRadius;
                float w = isHovered ? baseWidth * 1.50f : baseWidth;

                vis.Ring.startColor = col;
                vis.Ring.endColor = col;
                vis.Ring.startWidth = w;
                vis.Ring.endWidth = w;

                Vector2 c = p.WorldPosUnity;
                for (int s = 0; s <= CircleSegments; s++)
                {
                    float ang = (s / (float)CircleSegments) * Mathf.PI * 2f;
                    vis.Ring.SetPosition(s, new Vector3(c.x + Mathf.Cos(ang) * r, c.y + Mathf.Sin(ang) * r, -0.6f));
                }
                SetLineEnabled(vis.Ring, true);

                Vector2 n = p.OutwardNormalUnity;
                Vector2 perp = new Vector2(-n.y, n.x);
                float arrowLen = r * 1.65f;
                Vector2 tip = c + n * arrowLen;
                Vector2 headBase = c + n * (arrowLen - r * 0.40f);
                vis.Arrow.startColor = col;
                vis.Arrow.endColor = col;
                vis.Arrow.startWidth = w;
                vis.Arrow.endWidth = w;
                vis.Arrow.SetPosition(0, new Vector3(c.x + n.x * r, c.y + n.y * r, -0.6f));
                vis.Arrow.SetPosition(1, new Vector3(tip.x, tip.y, -0.6f));
                vis.Arrow.SetPosition(2, new Vector3(headBase.x + perp.x * (r * 0.30f), headBase.y + perp.y * (r * 0.30f), -0.6f));
                vis.Arrow.SetPosition(3, new Vector3(tip.x, tip.y, -0.6f));
                SetLineEnabled(vis.Arrow, true);

                if (vis.PillBg != null && vis.PillRt != null && vis.Label != null && mainCam != null)
                {
                    Vector2 lblWorld = c + n * (r * 2.55f + 1.0f);
                    Vector3 sp = mainCam.WorldToScreenPoint(new Vector3(lblWorld.x, lblWorld.y, 0f));
                    if (sp.z > 0f)
                    {
                        string portTxt = p.PortLabel ?? "";
                        float pillW = Mathf.Clamp(portTxt.Length * 7.2f + 16f, 64f, 132f);
                        vis.PillRt.sizeDelta = new Vector2(pillW, 20f);
                        vis.PillRt.position = new Vector3(sp.x, sp.y, 0f);
                        vis.Label.text = portTxt;
                        vis.Label.color = isHovered ? ColorReticleHover : ColorTextPrimary;
                        if (!vis.PillBg.activeSelf)
                            vis.PillBg.SetActive(true);
                    }
                    else if (vis.PillBg.activeSelf)
                    {
                        vis.PillBg.SetActive(false);
                    }
                }
            }

            for (int i = freePorts.Count; i < pickHighlightPool.Count; i++)
            {
                SetLineEnabled(pickHighlightPool[i].Ring, false);
                SetLineEnabled(pickHighlightPool[i].Arrow, false);
                if (pickHighlightPool[i].PillBg != null && pickHighlightPool[i].PillBg.activeSelf)
                    pickHighlightPool[i].PillBg.SetActive(false);
            }

            EnsurePickBanner();
            if (pickBannerRoot != null && !pickBannerRoot.activeSelf)
                pickBannerRoot.SetActive(true);

            if (pickBannerLabel != null)
            {
                if (hoveredPortModule != null && !string.IsNullOrEmpty(hoveredPortLabel))
                {
                    pickBannerLabel.Color = ColorReticleHover;
                    pickBannerLabel.Text = Localization.T(
                        $"Pilih {hoveredPortLabel}",
                        $"Lock {hoveredPortLabel}");
                }
                else
                {
                    pickBannerLabel.Color = ColorTextPrimary;
                    pickBannerLabel.Text = Localization.T(
                        $"Pilih port pada {rName}",
                        $"Select port on {rName}");
                }
            }
        }

        static void SetLineEnabled(LineRenderer lr, bool active)
        {
            if (lr != null && lr.enabled != active)
                lr.enabled = active;
        }

        static void UpdateWorldPortMarkers()
        {
            bool inMap = false;
            try
            {
                inMap = Map.manager != null && !object.ReferenceEquals(Map.manager.mapMode, null) && Map.manager.mapMode.Value;
            }
            catch { inMap = false; }

            Rocket active = FlightComputer.GetActivePlayerRocket();
            FlightComputer fc = ResolveComputer(active, createIfMissing: false);

            if (inMap || active == null || fc == null || WorldView.main == null)
            {
                SetLineEnabled(targetAxisLine, false);
                SetLineEnabled(targetDiamondLine, false);
                SetLineEnabled(myPortLine, false);
                return;
            }

            float viewSpan = 25f;
            try
            {
                if (WorldView.main.worldCamera != null && !object.ReferenceEquals(WorldView.main.worldCamera.distance, null))
                    viewSpan = Mathf.Max(4f, WorldView.main.worldCamera.distance.Value);
            }
            catch { }

            float lineW = Mathf.Clamp(viewSpan * 0.0040f, 0.045f, 0.75f);
            float markerR = Mathf.Clamp(viewSpan * 0.016f, 0.45f, 3.6f);

            DockingPortInfo tgtInfo = default(DockingPortInfo);
            bool showTarget = fc.dockTargetRocket != null &&
                              fc.dockTargetPort != null &&
                              RendezvousMath.IsRocketLoadedInPhysics(fc.dockTargetRocket) &&
                              RendezvousMath.TryGetPortInfo(fc.dockTargetRocket, fc.dockTargetPort, out tgtInfo) &&
                              tgtInfo.IsValid;

            if (showTarget)
            {
                if (targetAxisLine == null)
                    targetAxisLine = CreateMarkerLine("DockTargetAxisLine", ColorCorridorGuide, 2);
                if (targetDiamondLine == null)
                    targetDiamondLine = CreateMarkerLine("DockTargetDiamondLine", ColorReticleIdle, 5);

                float standoff = RendezvousMath.ComputeStandoffDistance(active, fc.dockTargetRocket);
                Vector2 p0 = tgtInfo.WorldPosUnity;
                Vector2 p1 = p0 + tgtInfo.OutwardNormalUnity * standoff;

                targetAxisLine.startColor = ColorCorridorGuide;
                targetAxisLine.endColor = new Color(ColorCorridorGuide.r, ColorCorridorGuide.g, ColorCorridorGuide.b, 0.10f);
                targetAxisLine.startWidth = lineW;
                targetAxisLine.endWidth = lineW * 0.6f;
                targetAxisLine.SetPosition(0, new Vector3(p0.x, p0.y, -0.5f));
                targetAxisLine.SetPosition(1, new Vector3(p1.x, p1.y, -0.5f));
                SetLineEnabled(targetAxisLine, true);

                targetDiamondLine.startColor = ColorReticleIdle;
                targetDiamondLine.endColor = ColorReticleIdle;
                targetDiamondLine.startWidth = lineW;
                targetDiamondLine.endWidth = lineW;
                targetDiamondLine.SetPosition(0, new Vector3(p0.x, p0.y + markerR, -0.5f));
                targetDiamondLine.SetPosition(1, new Vector3(p0.x + markerR, p0.y, -0.5f));
                targetDiamondLine.SetPosition(2, new Vector3(p0.x, p0.y - markerR, -0.5f));
                targetDiamondLine.SetPosition(3, new Vector3(p0.x - markerR, p0.y, -0.5f));
                targetDiamondLine.SetPosition(4, new Vector3(p0.x, p0.y + markerR, -0.5f));
                SetLineEnabled(targetDiamondLine, true);
            }
            else
            {
                SetLineEnabled(targetAxisLine, false);
                SetLineEnabled(targetDiamondLine, false);
            }

            DockingPortInfo myInfo = default(DockingPortInfo);
            bool showMyPort = fc.dockMyPort != null &&
                              fc.dockMyPort.Rocket == active &&
                              RendezvousMath.IsRocketLoadedInPhysics(active) &&
                              RendezvousMath.TryGetPortInfo(active, fc.dockMyPort, out myInfo) &&
                              myInfo.IsValid;

            if (showMyPort)
            {
                if (myPortLine == null)
                    myPortLine = CreateMarkerLine("DockMyPortLine", ColorReticleHover, 7);

                Vector2 mp = myInfo.WorldPosUnity;
                Vector2 tip = mp + myInfo.OutwardNormalUnity * Mathf.Max(2.8f, markerR * 2.0f);
                float r = markerR * 0.78f;

                myPortLine.startColor = ColorReticleHover;
                myPortLine.endColor = ColorReticleHover;
                myPortLine.startWidth = lineW;
                myPortLine.endWidth = lineW;
                myPortLine.SetPosition(0, new Vector3(mp.x, mp.y + r, -0.5f));
                myPortLine.SetPosition(1, new Vector3(mp.x + r, mp.y, -0.5f));
                myPortLine.SetPosition(2, new Vector3(mp.x, mp.y - r, -0.5f));
                myPortLine.SetPosition(3, new Vector3(mp.x - r, mp.y, -0.5f));
                myPortLine.SetPosition(4, new Vector3(mp.x, mp.y + r, -0.5f));
                myPortLine.SetPosition(5, new Vector3(mp.x, mp.y, -0.5f));
                myPortLine.SetPosition(6, new Vector3(tip.x, tip.y, -0.5f));
                SetLineEnabled(myPortLine, true);
            }
            else
            {
                SetLineEnabled(myPortLine, false);
            }
        }

        static string ResolveDisambiguatedPortLabel(Rocket owner, DockingPortModule port)
        {
            if (owner == null || port == null) return "-";
            List<DockingPortInfo> all = RendezvousMath.GetUnoccupiedPorts(owner);
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].PortModule == port)
                    return all[i].PortLabel;
            }
            DockingPortInfo info = default(DockingPortInfo);
            return RendezvousMath.TryGetPortInfo(owner, port, out info) ? info.PortLabel : "-";
        }

        static void RefreshContents(bool forceRescan)
        {
            if (!IsOpen) return;
            try
            {
                Rocket active = FlightComputer.GetActivePlayerRocket();
                FlightComputer fc = ResolveComputer(active, createIfMissing: false);

                if (pickTargetBtn != null)
                {
                    bool activePick = pickMode == PickMode.PickTargetPort;
                    pickTargetBtn.Text = activePick
                        ? Localization.T("Batal", "Cancel")
                        : Localization.T("Pilih Port Target", "Select Target Port");
                    SetButtonState(pickTargetBtn, ColorTextPrimary, activePick ? 1.0f : 0.90f);
                }

                if (pickMyPortBtn != null)
                {
                    bool activePick = pickMode == PickMode.PickMyPort;
                    pickMyPortBtn.Text = activePick
                        ? Localization.T("Batal", "Cancel")
                        : Localization.T("Pilih Port Saya", "Select My Port");
                    SetButtonState(pickMyPortBtn, ColorTextPrimary, activePick ? 1.0f : 0.90f);
                }

                if (active == null)
                {
                    cachedTargetRockets.Clear();
                    if (tgtCycleLabel != null) tgtCycleLabel.Text = "-";
                    if (myCycleLabel != null) myCycleLabel.Text = "-";
                    UpdateStatusBanner(ColorTextMuted, Localization.T("Tidak ada roket aktif", "No active vessel"));
                    RenderRocketRows(null);
                    if (telemetryLabel != null)
                        telemetryLabel.Text = "Dist --   Rel --   Idle\nLat --   Angle --   RCS Off";
                    return;
                }

                if (forceRescan || cachedTargetRockets.Count == 0)
                {
                    cachedTargetRockets.Clear();
                    cachedTargetRockets.AddRange(RendezvousMath.GetSamePlanetRocketsWithFreePorts(active));
                }

                if (fc != null && !fc.isExecutingRendezvous)
                    fc.RefreshLiveDockingTelemetry(active);

                string myPortStr = "-";
                if (fc != null && fc.dockMyPort != null && fc.dockMyPort.Rocket == active)
                    myPortStr = ResolveDisambiguatedPortLabel(active, fc.dockMyPort);

                bool hasTarget = fc != null && fc.dockTargetRocket != null && fc.dockTargetPort != null &&
                                 fc.dockTargetPort.Rocket == fc.dockTargetRocket;
                string tgtPortOnly = "-";
                string tgtVesselName = "Target Vessel";
                if (hasTarget)
                {
                    tgtPortOnly = ResolveDisambiguatedPortLabel(fc.dockTargetRocket, fc.dockTargetPort);
                    tgtVesselName = RendezvousMath.GetRocketDisplayName(fc.dockTargetRocket, "Target Vessel");
                }

                if (tgtCycleLabel != null)
                    tgtCycleLabel.Text = hasTarget ? $"{tgtVesselName} · {tgtPortOnly}" : "-";
                if (myCycleLabel != null)
                    myCycleLabel.Text = myPortStr;

                string portLine = hasTarget
                    ? $"{myPortStr}  ·  {tgtVesselName} · {tgtPortOnly}"
                    : $"{myPortStr}  ·  {Localization.T("Belum ada target", "No target")}";

                bool hasTransient = !string.IsNullOrEmpty(feedbackMsg) && Time.unscaledTime < feedbackExpireTime;
                if (hasTransient)
                {
                    UpdateStatusBanner(ColorTextPrimary, $"{portLine}\n{feedbackMsg}");
                }
                else if (fc != null && fc.isExecutingRendezvous)
                {
                    UpdateStatusBanner(ColorTextPrimary, $"{portLine}\n{fc.dockStatusText}");
                }
                else if (fc != null && !string.IsNullOrEmpty(fc.dockLastErrorText))
                {
                    UpdateStatusBanner(ColorTextMuted, $"{portLine}\n{fc.dockLastErrorText}");
                }
                else if (hasTarget)
                {
                    string warn = "";
                    bool ready = fc != null && fc.ValidateDockingReadiness(active, out warn);
                    UpdateStatusBanner(
                        ready ? ColorTextSoft : ColorTextMuted,
                        ready ? $"{portLine}\n{Localization.T("Siap", "Ready")}" : $"{portLine}\n{warn}");
                }
                else
                {
                    UpdateStatusBanner(ColorTextMuted, $"{portLine}\n{Localization.T("Pilih wahana di bawah", "Select a vessel below")}");
                }

                RenderRocketRows(fc != null ? fc.dockTargetRocket : null);

                if (telemetryLabel != null && (Transform)telemetryLabel != null)
                {
                    bool rcsOn = active.arrowkeys != null && active.arrowkeys.rcs.Value;
                    string rcsTxt = rcsOn ? "On" : "Off";
                    if (fc != null && fc.dockTargetRocket != null)
                    {
                        string distTxt = SfsReflectionHelper.FormatMeters(fc.dockDistM);
                        string phaseTxt = fc.isExecutingRendezvous ? FormatDockPhaseTitle(fc.currentDockingPhase) : "Ready";
                        bool showLongRange = fc.currentDockingPhase == DockingPhase.PhasingSetup ||
                                             fc.currentDockingPhase == DockingPhase.WaitTransferWindow ||
                                             fc.currentDockingPhase == DockingPhase.TransferBurn ||
                                             fc.currentDockingPhase == DockingPhase.InterceptCoast ||
                                             fc.currentDockingPhase == DockingPhase.MidCourseTrim ||
                                             (!fc.isExecutingRendezvous && fc.dockDistM > 5000.0);
                        if (showLongRange)
                        {
                            string tStr = fc.dockTimeToBurnSec > 0.5 ? FormatCompactTime(fc.dockTimeToBurnSec) : "--";
                            string closeTxt = fc.dockPredictedCloseAppM > 0.1
                                ? SfsReflectionHelper.FormatMeters(fc.dockPredictedCloseAppM)
                                : "--";
                            string relStr = fc.dockRelSpeedMs.ToString("0.0", CultureInfo.InvariantCulture);
                            telemetryLabel.Text =
                                $"Dist {distTxt}   Rel {relStr} m/s   {phaseTxt}\n" +
                                $"Burn {tStr}   Approach {closeTxt}   RCS {rcsTxt}";
                        }
                        else
                        {
                            string relStr = fc.dockRelSpeedMs.ToString("0.00", CultureInfo.InvariantCulture);
                            string latStr = fc.dockLateralErrM.ToString("0.00", CultureInfo.InvariantCulture);
                            string angStr = fc.dockPortAngleErrDeg.ToString("0.0", CultureInfo.InvariantCulture);
                            telemetryLabel.Text =
                                $"Dist {distTxt}   Rel {relStr} m/s   {phaseTxt}\n" +
                                $"Lat {latStr} m   Angle {angStr}°   RCS {rcsTxt}";
                        }
                    }
                    else
                    {
                        telemetryLabel.Text = $"Dist --   Rel --   Idle\nLat --   Angle --   RCS {rcsTxt}";
                    }
                }

                if (engageDockBtn != null)
                {
                    bool canSwitchFromHold = fc != null && fc.isExecutingRendezvous && fc.dockHoldStandoffOnly;
                    engageDockBtn.Text = canSwitchFromHold
                        ? Localization.T("Lanjut Dock", "Proceed")
                        : Localization.T("Auto Dock", "Auto Dock");
                    SetButtonState(
                        engageDockBtn,
                        hasTarget ? ColorTextPrimary : ColorTextMuted,
                        hasTarget ? 1.0f : 0.55f);
                }

                if (rendezvousHoldBtn != null)
                {
                    SetButtonState(
                        rendezvousHoldBtn,
                        hasTarget ? ColorTextPrimary : ColorTextMuted,
                        hasTarget ? 0.92f : 0.55f);
                }

                if (abortClearBtn != null)
                {
                    bool executing = fc != null && fc.isExecutingRendezvous;
                    bool canClear = executing || hasTarget || (fc != null && fc.dockMyPort != null);
                    abortClearBtn.Text = executing
                        ? Localization.T("Batalkan", "Abort")
                        : Localization.T("Hapus", "Clear");
                    SetButtonState(
                        abortClearBtn,
                        executing ? ColorTextPrimary : (canClear ? ColorTextSoft : ColorTextMuted),
                        executing ? 1.0f : (canClear ? 0.88f : 0.55f));
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DockingNavUI_Refresh", "DockingNavUI.RefreshContents error", ex);
            }
        }

        static string FormatDockPhaseTitle(DockingPhase phase)
        {
            switch (phase)
            {
                case DockingPhase.PhasingSetup: return "Phasing";
                case DockingPhase.WaitTransferWindow: return "Wait Window";
                case DockingPhase.TransferBurn: return "Transfer Burn";
                case DockingPhase.InterceptCoast: return "Coasting";
                case DockingPhase.MidCourseTrim: return "Course Trim";
                case DockingPhase.RelVelKill: return "Braking";
                case DockingPhase.RcsFlyAround: return "Fly Around";
                case DockingPhase.RcsBaySlideIn: return "Bay Slide";
                case DockingPhase.RcsStandoffAlign: return "Aligning";
                case DockingPhase.RcsFinalApproach: return "Final Approach";
                case DockingPhase.MagneticCapture: return "Capture";
                case DockingPhase.Docked: return "Docked";
                default: return "Ready";
            }
        }

        static void UpdateStatusBanner(Color textColor, string text)
        {
            if (statusLabel != null && (Transform)statusLabel != null)
            {
                statusLabel.Color = textColor;
                statusLabel.Text = text ?? "";
            }
        }

        static void RenderRocketRows(Rocket selectedRocket)
        {
            int total = cachedTargetRockets.Count;
            int maxOffset = Math.Max(0, ((Math.Max(0, total - 1)) / RowsPerPage) * RowsPerPage);
            scrollOffset = Mathf.Clamp(scrollOffset, 0, maxOffset);

            Rocket active = FlightComputer.GetActivePlayerRocket();
            Double2 myPos = Double2.zero;
            bool hasMyPos = active != null && RendezvousMath.TryGetRocketGlobalKinematics(active, out _, out myPos, out _, out _);

            for (int i = 0; i < RowsPerPage; i++)
            {
                Button btn = rocketRowButtons[i];
                if (btn == null || (Transform)btn == null) continue;
                GameObject go = ((Transform)btn).gameObject;

                int idx = scrollOffset + i;
                if (idx >= total || cachedTargetRockets[idx] == null)
                {
                    if (go != null && go.activeSelf) go.SetActive(false);
                    continue;
                }
                if (go != null && !go.activeSelf) go.SetActive(true);

                Rocket r = cachedTargetRockets[idx];
                int freeCount = RendezvousMath.GetUnoccupiedPorts(r).Count;
                string distTxt = "--";
                if (hasMyPos && RendezvousMath.TryGetRocketGlobalKinematics(r, out _, out Double2 rPos, out _, out _))
                    distTxt = SfsReflectionHelper.FormatMeters((rPos - myPos).magnitude);

                string portWord = freeCount == 1 ? "port" : "ports";
                bool isSelected = r == selectedRocket;
                string prefix = isSelected ? "• " : "";
                btn.Text = $"{prefix}{RendezvousMath.GetRocketDisplayName(r, "Target Vessel")}   {distTxt}   {freeCount} {portWord}";
                SetButtonState(btn, isSelected ? ColorTextPrimary : ColorTextSoft, isSelected ? 1.0f : 0.88f);
            }

            if (pageLabel != null && (Transform)pageLabel != null)
            {
                int pageCur = (scrollOffset / RowsPerPage) + 1;
                int pageMax = Math.Max(1, (total + RowsPerPage - 1) / RowsPerPage);
                pageLabel.Text = $"{pageCur} / {pageMax}";
            }
        }

        static string FormatCompactTime(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec) || sec <= 0.5) return "0s";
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
