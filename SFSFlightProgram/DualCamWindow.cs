using System;
using System.Collections.Generic;
using System.Globalization;
using SFS.World;
using UnityEngine;
using UnityEngine.UI;
using SFS.UI.ModGUI;
using ModGuiType = SFS.UI.ModGUI.Type;

namespace SFSFlightProgram
{
    public class DualCamWindow : MonoBehaviour
    {
        public static DualCamWindow Instance { get; private set; }
        public static bool IsVisible => Instance != null && Instance.isWindowVisible;

        static readonly int CamWinID = Builder.GetRandomID();

        readonly List<FlightComputer> candidateComputers = new List<FlightComputer>();

        GameObject windowHolder;
        Window camWin;
        Label titleNameLabel;
        Label bottomTelemLabel;
        GameObject rawImageGo;
        RawImage rawImage;
        GameObject onRailsOverlayGo;
        Label onRailsTextLabel;

        RenderTexture renderTexture;
        GameObject pipCameraObj;
        Camera pipCamera;

        FlightComputer currentTargetComputer;
        Rocket currentTargetRocket;
        bool isTargetLoadedForRender = false;
        bool isWindowVisible = false;
        bool autoOpenedThisFlight = false;
        bool userManuallyClosed = false;
        int manualTargetIndex = 0;

        float zoomSize = 45f;
        float lastRenderUnscaledTime = -999f;
        float nextUiRefreshUnscaledTime = -999f;

        void Awake()
        {
            Instance = this;
        }

        void OnDestroy()
        {
            try
            {
                CleanupGraphicsAndUi();
            }
            catch { }

            if (Instance == this)
                Instance = null;
        }

        public static bool IsObservingRocket(Rocket rocket)
        {
            return Instance != null &&
                   Instance.isWindowVisible &&
                   rocket != null &&
                   Instance.currentTargetRocket == rocket &&
                   Instance.isTargetLoadedForRender;
        }

        public static void ToggleUserVisibility()
        {
            if (Instance == null)
                return;

            Instance.ToggleVisibleInternal();
        }

        public static void ResetForNewFlight()
        {
            if (Instance == null)
                return;

            Instance.ResetInternal();
        }

        public static void NotifyDualFlightAutoOpen()
        {
            if (PlatformCompat.IsMobile)
                return;
            if (Instance == null)
                return;

            try
            {
                Instance.RefreshTargetAndAutoOpen(allowAutoOpen: true);
                FlightComputerManager.SyncPiPVisualExclusion();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DualCam_AutoOpen", "DualCamWindow.NotifyDualFlightAutoOpen error", ex);
            }
        }

        void ResetInternal()
        {
            autoOpenedThisFlight = false;
            userManuallyClosed = false;
            manualTargetIndex = 0;
            currentTargetComputer = null;
            currentTargetRocket = null;
            isTargetLoadedForRender = false;
            SetWindowVisible(false);
            FlightComputerManager.SyncPiPVisualExclusion();
        }

        void ToggleVisibleInternal()
        {
            if (isWindowVisible)
            {
                userManuallyClosed = true;
                SetWindowVisible(false);
            }
            else
            {
                userManuallyClosed = false;
                RefreshTargetAndAutoOpen(allowAutoOpen: false);
                SetWindowVisible(true);
            }
            FlightComputerManager.SyncPiPVisualExclusion();
        }

        void EnsureUiAndCameraBuilt()
        {
            if (renderTexture == null)
            {
                renderTexture = new RenderTexture(320, 200, 16, RenderTextureFormat.ARGB32);
                renderTexture.name = "SFSFlightProgram_PiPRT";
                renderTexture.Create();
            }

            if (pipCamera == null)
            {
                pipCameraObj = new GameObject("SFSFlightProgram_PiPCamera");
                pipCamera = pipCameraObj.AddComponent<Camera>();
                pipCamera.enabled = false;
                pipCamera.orthographic = true;
                pipCamera.orthographicSize = zoomSize;
                pipCamera.clearFlags = CameraClearFlags.SolidColor;
                pipCamera.backgroundColor = Color.black;
                pipCamera.targetTexture = renderTexture;
            }

            if (windowHolder != null)
                return;

            windowHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "SFSFlightProgramDualCam");
            camWin = Builder.CreateWindow(windowHolder.transform, CamWinID, 344, 304, 380, 220, true, true, 0.95f,
                Localization.T("Cam", "Cam"));
            camWin.CreateLayoutGroup(ModGuiType.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(10, 10, 6, 8));
            PlatformCompat.ApplyMobileWindowLayout(windowHolder, camWin, 344f, 304f, dockTopRight: true, reserveBottomControls: true);

            Container topBar = Builder.CreateContainer(camWin);
            topBar.CreateLayoutGroup(ModGuiType.Horizontal, TextAnchor.MiddleCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)topBar, 320, 30);

            titleNameLabel = Builder.CreateLabel(topBar, 130, 28, 0, 0, "Cam");
            titleNameLabel.Color = Color.white;
            titleNameLabel.FontSize = 13f;
            titleNameLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(titleNameLabel, 513);

            Builder.CreateButton(topBar, 30, 28, 0, 0, () => AdjustZoom(1.35f), "-");
            Builder.CreateButton(topBar, 30, 28, 0, 0, () => AdjustZoom(1f / 1.35f), "+");
            Builder.CreateButton(topBar, 46, 28, 0, 0, CycleNextTarget, "Next");
            Builder.CreateButton(topBar, 36, 28, 0, 0, SwitchFocusToObservedRocket, "Go");
            Builder.CreateButton(topBar, 28, 28, 0, 0, () =>
            {
                userManuallyClosed = true;
                SetWindowVisible(false);
                FlightComputerManager.SyncPiPVisualExclusion();
            }, "X");

            Box feedBox = Builder.CreateBox(camWin, 320, 200, 0, 0, 0.25f);
            ModUiStyleHelper.SetFixedSize((Transform)feedBox, 320, 200);
            Transform feedTransform = (Transform)feedBox;

            rawImageGo = new GameObject("PiPRawImage");
            rawImageGo.transform.SetParent(feedTransform, false);
            RectTransform rawRt = rawImageGo.AddComponent<RectTransform>();
            rawRt.anchorMin = Vector2.zero;
            rawRt.anchorMax = Vector2.one;
            rawRt.offsetMin = Vector2.zero;
            rawRt.offsetMax = Vector2.zero;
            rawImage = rawImageGo.AddComponent<RawImage>();
            rawImage.texture = renderTexture;
            rawImage.raycastTarget = false;

            onRailsOverlayGo = new GameObject("OnRailsOverlay");
            onRailsOverlayGo.transform.SetParent(feedTransform, false);
            RectTransform ovRt = onRailsOverlayGo.AddComponent<RectTransform>();
            ovRt.anchorMin = Vector2.zero;
            ovRt.anchorMax = Vector2.one;
            ovRt.offsetMin = Vector2.zero;
            ovRt.offsetMax = Vector2.zero;
            Image ovBg = onRailsOverlayGo.AddComponent<Image>();
            ovBg.color = new Color(0.05f, 0.08f, 0.14f, 0.92f);
            ovBg.raycastTarget = false;

            Box ovLabelBox = Builder.CreateBox(onRailsOverlayGo.transform, 300, 120, 0, 0, 0.0f);
            RectTransform ovLblBoxRt = ((Transform)ovLabelBox).GetComponent<RectTransform>();
            if (ovLblBoxRt != null)
            {
                ovLblBoxRt.anchorMin = new Vector2(0.5f, 0.5f);
                ovLblBoxRt.anchorMax = new Vector2(0.5f, 0.5f);
                ovLblBoxRt.anchoredPosition = Vector2.zero;
            }
            onRailsTextLabel = Builder.CreateLabel(ovLabelBox, 290, 110, 0, 0, "On Rails · Orbit");
            onRailsTextLabel.Color = new Color(0.86f, 0.90f, 0.95f, 1.0f);
            onRailsTextLabel.FontSize = 14f;
            onRailsTextLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(onRailsTextLabel, 514);
            onRailsOverlayGo.SetActive(false);

            bottomTelemLabel = Builder.CreateLabel(camWin, 320, 26, 0, 0, "-");
            bottomTelemLabel.Color = new Color(0.86f, 0.90f, 0.96f, 1.0f);
            bottomTelemLabel.FontSize = 12f;
            bottomTelemLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(bottomTelemLabel, 514);

            windowHolder.SetActive(isWindowVisible);
        }

        void SetWindowVisible(bool visible)
        {
            isWindowVisible = visible;
            if (visible)
                EnsureUiAndCameraBuilt();
            if (windowHolder != null)
                windowHolder.SetActive(visible);
        }

        void AdjustZoom(float factor)
        {
            zoomSize = Mathf.Clamp(zoomSize * factor, 15f, 250f);
            if (pipCamera != null)
                pipCamera.orthographicSize = zoomSize;
        }

        void CycleNextTarget()
        {
            RefreshCandidates();
            if (candidateComputers.Count <= 1)
                return;
            manualTargetIndex = (manualTargetIndex + 1) % candidateComputers.Count;
            RefreshTargetAndAutoOpen(allowAutoOpen: false);
            FlightComputerManager.SyncPiPVisualExclusion();
        }

        void SwitchFocusToObservedRocket()
        {
            try
            {
                if (currentTargetRocket != null && PlayerController.main != null)
                {
                    PlayerController.main.player.Value = currentTargetRocket;
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DualCam_Switch", "DualCamWindow switch focus error", ex);
            }
        }

        void RefreshCandidates()
        {
            candidateComputers.Clear();
            Rocket focused = FlightComputer.GetActivePlayerRocket();

            var seenRockets = new HashSet<Rocket>();
            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null) continue;
                Rocket r = fc.GetControlledRocket();
                if (r == null || seenRockets.Contains(r)) continue;
                if (focused != null && r == focused) continue;
                seenRockets.Add(r);
                candidateComputers.Add(fc);
            }

            if (candidateComputers.Count == 0)
            {
                for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
                {
                    FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                    if (fc == null) continue;
                    Rocket r = fc.GetControlledRocket();
                    if (r == null || seenRockets.Contains(r)) continue;
                    seenRockets.Add(r);
                    candidateComputers.Add(fc);
                }
            }
        }

        void RefreshTargetAndAutoOpen(bool allowAutoOpen)
        {
            var distinctAll = new HashSet<Rocket>();
            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null) continue;
                Rocket r = fc.GetControlledRocket();
                if (r != null)
                    distinctAll.Add(r);
            }

            if (distinctAll.Count >= 2 && allowAutoOpen && !autoOpenedThisFlight && !userManuallyClosed)
            {
                autoOpenedThisFlight = true;
                SetWindowVisible(true);
            }

            RefreshCandidates();
            if (candidateComputers.Count == 0)
            {
                currentTargetComputer = null;
                currentTargetRocket = null;
                isTargetLoadedForRender = false;
                return;
            }

            if (manualTargetIndex < 0 || manualTargetIndex >= candidateComputers.Count)
                manualTargetIndex = 0;

            currentTargetComputer = candidateComputers[manualTargetIndex];
            currentTargetRocket = currentTargetComputer != null ? currentTargetComputer.GetControlledRocket() : null;
            isTargetLoadedForRender = currentTargetRocket != null &&
                                      currentTargetRocket.physics != null &&
                                      currentTargetRocket.physics.loader != null &&
                                      currentTargetRocket.physics.loader.Loaded;
        }

        void LateUpdate()
        {
            try
            {
                RefreshTargetAndAutoOpen(allowAutoOpen: true);

                if (!isWindowVisible)
                    return;

                EnsureUiAndCameraBuilt();
                FlightComputerManager.SyncPiPVisualExclusion();

                Rocket target = currentTargetRocket;
                FlightComputer targetFc = currentTargetComputer;

                bool loaded = target != null &&
                              target.physics != null &&
                              target.physics.loader != null &&
                              target.physics.loader.Loaded;
                isTargetLoadedForRender = loaded;

                if (Time.unscaledTime >= nextUiRefreshUnscaledTime)
                {
                    nextUiRefreshUnscaledTime = Time.unscaledTime + 0.15f;
                    UpdateLabelsAndOverlay(target, targetFc, loaded);
                }

                if (loaded && (Time.unscaledTime - lastRenderUnscaledTime) >= 0.04f)
                {
                    lastRenderUnscaledTime = Time.unscaledTime;
                    RenderPiPFrame(target);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("DualCam_LateUpdate", "DualCamWindow.LateUpdate error", ex);
            }
        }

        void UpdateLabelsAndOverlay(Rocket target, FlightComputer targetFc, bool loaded)
        {
            if (target == null || targetFc == null)
            {
                if (titleNameLabel != null) titleNameLabel.Text = "Cam";
                if (bottomTelemLabel != null) bottomTelemLabel.Text = Localization.T("Tidak ada target", "No target");
                if (rawImageGo != null) rawImageGo.SetActive(false);
                if (onRailsOverlayGo != null) onRailsOverlayGo.SetActive(true);
                if (onRailsTextLabel != null) onRailsTextLabel.Text = Localization.T("Menunggu target", "Waiting for target");
                return;
            }

            string progName = !string.IsNullOrEmpty(targetFc.LinkedProgramName)
                ? targetFc.LinkedProgramName
                : (!string.IsNullOrEmpty(target.rocketName) ? target.rocketName : "Rocket");
            if (progName.Length > 18)
                progName = progName.Substring(0, 17) + "~";
            if (titleNameLabel != null)
                titleNameLabel.Text = progName;

            string phaseTxt = targetFc.AutoLandPhaseShortName;
            SfsReflectionHelper.ComputeOrbitalTelemetry(target, out double alt, out double ap, out double pe, out _);
            double spd = 0.0;
            try
            {
                spd = target.physics != null && target.physics.PhysicsMode && target.rb2d != null && WorldView.main != null
                    ? WorldView.ToGlobalVelocity(target.rb2d.linearVelocity).magnitude
                    : (target.location != null && !object.ReferenceEquals(target.location.velocity, null)
                        ? target.location.velocity.Value.magnitude
                        : 0.0);
            }
            catch { }

            float fuelPct = FlightComputer.GetRocketFuelPercentStatic(target, false);
            string altStr = SfsReflectionHelper.FormatMeters(alt);
            string padStr = targetFc.IsAutoLandActive
                ? SfsReflectionHelper.FormatMeters(Math.Abs(targetFc.LastPadErrorMeters))
                : "--";
            string spdStr = spd.ToString("0", CultureInfo.InvariantCulture);
            string fuelStr = fuelPct.ToString("0", CultureInfo.InvariantCulture);

            if (bottomTelemLabel != null)
            {
                bottomTelemLabel.Text = targetFc.IsAutoLandActive
                    ? $"{phaseTxt}   Alt {altStr}   {spdStr} m/s   Pad {padStr}   Fuel {fuelStr}%"
                    : $"{phaseTxt}   Alt {altStr}   Ap {SfsReflectionHelper.FormatMeters(ap)}   Fuel {fuelStr}%";
            }

            if (rawImageGo != null) rawImageGo.SetActive(loaded);
            if (onRailsOverlayGo != null) onRailsOverlayGo.SetActive(!loaded);

            if (!loaded && onRailsTextLabel != null)
            {
                onRailsTextLabel.Text =
                    $"On Rails · Orbit\n" +
                    $"Phase {phaseTxt}\n" +
                    $"Alt {altStr}\n" +
                    $"Ap {SfsReflectionHelper.FormatMeters(ap)}   Pe {SfsReflectionHelper.FormatMeters(pe)}";
            }
        }

        void RenderPiPFrame(Rocket target)
        {
            if (pipCamera == null || target == null || renderTexture == null)
                return;

            Camera mainCam = Camera.main;
            if (mainCam == null && WorldView.main != null && WorldView.main.worldCamera != null)
                mainCam = WorldView.main.worldCamera.camera;

            int uiLayer = LayerMask.NameToLayer("UI");
            if (mainCam != null)
            {
                int mask = mainCam.cullingMask;
                if (uiLayer >= 0)
                    mask &= ~(1 << uiLayer);
                pipCamera.cullingMask = mask;
                pipCamera.nearClipPlane = mainCam.nearClipPlane;
                pipCamera.farClipPlane = mainCam.farClipPlane;
            }
            else
            {
                pipCamera.cullingMask = uiLayer >= 0 ? ~(1 << uiLayer) : -1;
            }

            float camZ = mainCam != null ? mainCam.transform.position.z : -100f;
            Vector2 camXY = target.rb2d != null
                ? target.rb2d.worldCenterOfMass
                : (Vector2)target.transform.position;
            pipCamera.transform.position = new Vector3(camXY.x, camXY.y, camZ);

            float rotDeg = 0f;
            try
            {
                Double2 gPos = WorldView.main != null
                    ? WorldView.ToGlobalPosition(camXY)
                    : (target.location != null ? target.location.Value.position : new Double2(0.0, 1.0));
                if (gPos.sqrMagnitude > 1.0)
                    rotDeg = Mathf.Atan2((float)gPos.y, (float)gPos.x) * Mathf.Rad2Deg - 90f;
            }
            catch { }
            pipCamera.transform.rotation = Quaternion.Euler(0f, 0f, rotDeg);

            Color bgColor = Color.black;
            try
            {
                if (target.location != null && !object.ReferenceEquals(target.location.planet, null))
                {
                    var planet = target.location.planet.Value;
                    SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
                    double alt = target.location.Value.Height;
                    if (hasAtmo && atmoHeight > 100.0 && alt < atmoHeight)
                    {
                        float tSky = Mathf.Clamp01(1f - (float)(alt / atmoHeight));
                        bgColor = Color.Lerp(Color.black, new Color(0.28f, 0.56f, 0.88f, 1f), tSky);
                    }
                }
            }
            catch { }

            pipCamera.backgroundColor = bgColor;
            pipCamera.orthographicSize = zoomSize;
            pipCamera.targetTexture = renderTexture;
            pipCamera.Render();
        }

        void CleanupGraphicsAndUi()
        {
            if (pipCamera != null)
                pipCamera.targetTexture = null;

            if (renderTexture != null)
            {
                renderTexture.Release();
                UnityEngine.Object.Destroy(renderTexture);
                renderTexture = null;
            }

            if (pipCameraObj != null)
            {
                UnityEngine.Object.Destroy(pipCameraObj);
                pipCameraObj = null;
                pipCamera = null;
            }

            if (windowHolder != null)
            {
                UnityEngine.Object.Destroy(windowHolder);
                windowHolder = null;
                camWin = null;
            }
        }
    }
}
