using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using SFS.Cameras;
using SFS.World;
using SFS.World.Maps;
using SFS.WorldBase;
using UnityEngine;
using UnityEngine.UI;

namespace SFSFlightProgram
{
    public class RocketTrackingOverlay : MonoBehaviour
    {
        public static RocketTrackingOverlay Instance { get; private set; }
        public static bool TrackingEnabled { get; private set; } = true;

        public static bool ToggleEnabled()
        {
            SetEnabled(!TrackingEnabled);
            return TrackingEnabled;
        }

        public static void SetEnabled(bool enabled)
        {
            TrackingEnabled = enabled;
            if (!enabled && Instance != null)
                Instance.HideAllMarkers();
        }

        const float OnScreenPrimaryAlpha = 0.95f;
        const float OffScreenPrimaryAlpha = 0.88f;
        const float SecondaryAlpha = 0.60f;
        const float CloseFadeStartMeters = 40.0f;
        const float CloseFadeZeroMeters = 16.0f;
        const float ZoomKeepStartViewDist = 60.0f;
        const float ZoomKeepFullViewDist = 100.0f;
        const int InitialPoolSize = 6;
        const int MaxNameLength = 16;

        static Sprite cachedArrowSprite;
        static Sprite cachedDotSprite;
        static Sprite cachedBracketSprite;

        static bool tmpReflectionInitialized;
        static System.Type tmpTextUguiType;
        static System.Type tmpBaseTextType;
        static PropertyInfo tmpTextProp;
        static PropertyInfo tmpFontProp;
        static PropertyInfo tmpFontSharedMatProp;
        static PropertyInfo tmpFontSizeProp;
        static PropertyInfo tmpColorProp;
        static PropertyInfo tmpAlignmentProp;
        static PropertyInfo tmpWordWrapProp;
        static PropertyInfo tmpOverflowProp;
        static PropertyInfo tmpRaycastProp;
        static object tmpAlignLeft;
        static object tmpAlignCenter;
        static object tmpAlignRight;
        static object tmpOverflowMode;

        static object cachedHudTmpFont;
        static Material cachedHudTmpMaterial;
        static Font cachedHudUnityFont;
        static float nextFontScanUnscaledTime = -999f;
        static int fontScanAttempts = 0;

        struct TrackTarget
        {
            public Rocket Rocket;
            public string DisplayName;
            public bool IsSecondary;
        }

        sealed class MarkerItem
        {
            public GameObject Root;
            public RectTransform RootRect;
            public CanvasGroup Group;
            public Image BracketImage;
            public RectTransform BracketRect;
            public Image IconImage;
            public RectTransform IconRect;
            public RectTransform LabelRect;

            public Component TmpShadowComp;
            public Component TmpMainComp;
            public Text FallbackText;
            public Shadow FallbackShadow;
            public bool UsingTmp;

            public string LastText;
            public int LastAlignMode = -1;
            public float LastFontSize = -1f;
            public int LastIconKind = -1;

            public void SetText(string value)
            {
                if (string.Equals(LastText, value, StringComparison.Ordinal))
                    return;
                LastText = value;

                if (UsingTmp && tmpTextProp != null)
                {
                    if (TmpShadowComp != null) tmpTextProp.SetValue(TmpShadowComp, value, null);
                    if (TmpMainComp != null) tmpTextProp.SetValue(TmpMainComp, value, null);
                }
                else if (FallbackText != null)
                {
                    FallbackText.text = value;
                }
            }

            public void SetFontSize(float size)
            {
                if (Mathf.Abs(LastFontSize - size) < 0.25f)
                    return;
                LastFontSize = size;

                if (UsingTmp && tmpFontSizeProp != null)
                {
                    if (TmpShadowComp != null) tmpFontSizeProp.SetValue(TmpShadowComp, size, null);
                    if (TmpMainComp != null) tmpFontSizeProp.SetValue(TmpMainComp, size, null);
                }
                else if (FallbackText != null)
                {
                    FallbackText.fontSize = Mathf.Clamp(Mathf.RoundToInt(size), 10, 26);
                }
            }

            public void SetAlignment(int alignMode)
            {
                if (LastAlignMode == alignMode)
                    return;
                LastAlignMode = alignMode;

                if (UsingTmp && tmpAlignmentProp != null)
                {
                    object val = alignMode == 0 ? tmpAlignLeft : (alignMode == 2 ? tmpAlignRight : tmpAlignCenter);
                    if (val != null)
                    {
                        if (TmpShadowComp != null) tmpAlignmentProp.SetValue(TmpShadowComp, val, null);
                        if (TmpMainComp != null) tmpAlignmentProp.SetValue(TmpMainComp, val, null);
                    }
                }
                else if (FallbackText != null)
                {
                    FallbackText.alignment = alignMode == 0
                        ? TextAnchor.MiddleLeft
                        : (alignMode == 2 ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter);
                }
            }

            public void SetIconKind(int kind)
            {
                if (LastIconKind == kind)
                    return;
                LastIconKind = kind;
                IconImage.sprite = kind == 1 ? GetDotSprite() : GetArrowSprite();
            }

            public void ApplyBorrowedFonts()
            {
                if (UsingTmp)
                {
                    if (cachedHudTmpFont != null && tmpFontProp != null)
                    {
                        if (TmpShadowComp != null) tmpFontProp.SetValue(TmpShadowComp, cachedHudTmpFont, null);
                        if (TmpMainComp != null) tmpFontProp.SetValue(TmpMainComp, cachedHudTmpFont, null);
                    }
                    if (cachedHudTmpMaterial != null && tmpFontSharedMatProp != null)
                    {
                        if (TmpShadowComp != null) tmpFontSharedMatProp.SetValue(TmpShadowComp, cachedHudTmpMaterial, null);
                        if (TmpMainComp != null) tmpFontSharedMatProp.SetValue(TmpMainComp, cachedHudTmpMaterial, null);
                    }
                }
                else if (FallbackText != null && cachedHudUnityFont != null)
                {
                    FallbackText.font = cachedHudUnityFont;
                }
            }
        }

        GameObject canvasObj;
        readonly List<MarkerItem> pool = new List<MarkerItem>(InitialPoolSize);
        readonly List<TrackTarget> targets = new List<TrackTarget>(8);
        readonly HashSet<Rocket> seenRockets = new HashSet<Rocket>();

        void Awake()
        {
            Instance = this;
        }

        void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            if (canvasObj != null)
            {
                Destroy(canvasObj);
                canvasObj = null;
            }
            pool.Clear();
            targets.Clear();
            seenRockets.Clear();
        }

        void LateUpdate()
        {
            try
            {
                if (!TrackingEnabled || !TryResolveActiveWorldCamera(out CameraManager camMgr, out Camera cam, out bool isScaled))
                {
                    HideAllMarkers();
                    return;
                }

                Rocket activeRocket = FlightComputer.GetActivePlayerRocket();
                if (activeRocket == null || activeRocket.location == null)
                {
                    HideAllMarkers();
                    return;
                }

                CollectTargets(activeRocket);
                if (targets.Count == 0)
                {
                    HideAllMarkers();
                    return;
                }

                EnsureOverlayBuilt();
                RefreshNativeHudFontsIfNeeded();

                Double2 activeGlobal = GetRocketGlobalPosition(activeRocket);
                Double2 camGlobal = GetCameraGlobalCenter(camMgr, isScaled);
                double viewDist = GetRealViewDistance(camMgr, isScaled);

                double halfH = cam.orthographic
                    ? Math.Max(1.0, (double)cam.orthographicSize * (isScaled ? (double)WorldView.ScaledSpaceScale : 1.0))
                    : viewDist * Math.Tan((double)cam.fieldOfView * 0.5 * (Math.PI / 180.0));
                double aspect = Math.Max(0.1, (double)cam.aspect);
                double halfW = Math.Max(1.0, halfH * aspect);
                halfH = Math.Max(1.0, halfH);

                Vector3 rVec = cam.transform.right;
                Vector3 uVec = cam.transform.up;
                float camRotZ = cam.transform.eulerAngles.z;

                float screenW = Mathf.Max(320f, Screen.width);
                float screenH = Mathf.Max(240f, Screen.height);
                float halfSw = screenW * 0.5f;
                float halfSh = screenH * 0.5f;

                float uiScale = PlatformCompat.IsMobile
                    ? Mathf.Clamp(screenH / 1080f, 0.85f, 1.85f)
                    : Mathf.Clamp(screenH / 1080f, 0.70f, 1.65f);

                float padLeft = (PlatformCompat.IsMobile ? 44f : 36f) * uiScale;
                float padRight = (PlatformCompat.IsMobile ? 44f : 36f) * uiScale;
                float padTop = (PlatformCompat.IsMobile ? 86f : 78f) * uiScale;
                float padBottom = (PlatformCompat.IsMobile ? 132f : 115f) * uiScale;

                double minNx = Math.Max(-0.98, Math.Min(-0.1, (-halfSw + padLeft) / halfSw));
                double maxNx = Math.Min(0.98, Math.Max(0.1, (halfSw - padRight) / halfSw));
                double minNy = Math.Max(-0.98, Math.Min(-0.1, (-halfSh + padBottom) / halfSh));
                double maxNy = Math.Min(0.98, Math.Max(0.1, (halfSh - padTop) / halfSh));

                float zoomKeep = Mathf.Clamp01((float)((viewDist - ZoomKeepStartViewDist) / (ZoomKeepFullViewDist - ZoomKeepStartViewDist)));
                float fontSize = 13f * uiScale;

                for (int i = 0; i < targets.Count; i++)
                {
                    TrackTarget target = targets[i];
                    MarkerItem marker = GetOrCreateMarker(i);

                    Double2 targetGlobal = GetRocketGlobalPosition(target.Rocket);
                    double distMeters = (targetGlobal - activeGlobal).magnitude;

                    Double2 rel = targetGlobal - camGlobal;
                    double cx = rel.x * (double)rVec.x + rel.y * (double)rVec.y;
                    double cy = rel.x * (double)uVec.x + rel.y * (double)uVec.y;

                    double nx = cx / halfW;
                    double ny = cy / halfH;

                    bool isOffScreen = nx < minNx || nx > maxNx || ny < minNy || ny > maxNy;

                    if (isOffScreen)
                    {
                        double tx = nx > 1e-6 ? (maxNx / nx) : (nx < -1e-6 ? (minNx / nx) : 1e9);
                        double ty = ny > 1e-6 ? (maxNy / ny) : (ny < -1e-6 ? (minNy / ny) : 1e9);
                        double t = Math.Min(1.0, Math.Min(Math.Abs(tx), Math.Abs(ty)));

                        double ex = nx * t;
                        double ey = ny * t;

                        if (!marker.Root.activeSelf)
                            marker.Root.SetActive(true);

                        marker.Group.alpha = target.IsSecondary ? SecondaryAlpha : OffScreenPrimaryAlpha;
                        marker.RootRect.anchoredPosition = new Vector2((float)(ex * halfSw), (float)(ey * halfSh));

                        marker.BracketImage.enabled = false;
                        marker.SetIconKind(0);

                        float arrowSize = 12f * uiScale;
                        marker.IconRect.sizeDelta = new Vector2(arrowSize, arrowSize);
                        marker.IconRect.anchoredPosition = Vector2.zero;
                        float angleDeg = Mathf.Atan2((float)ny, (float)nx) * Mathf.Rad2Deg - 90f;
                        marker.IconRect.localRotation = Quaternion.Euler(0f, 0f, angleDeg);

                        marker.LabelRect.localRotation = Quaternion.identity;

                        bool nearLeft = ex <= minNx + 0.04;
                        bool nearRight = ex >= maxNx - 0.04;
                        bool nearBottom = ey <= minNy + 0.04;
                        bool nearTop = ey >= maxNy - 0.04;

                        float pivotX = nearLeft ? 0f : (nearRight ? 1f : 0.5f);
                        float pivotY = nearBottom ? 0f : (nearTop ? 1f : 0.5f);
                        float offsetX = nearLeft ? (11f * uiScale) : (nearRight ? (-11f * uiScale) : 0f);
                        float offsetY = nearBottom ? (11f * uiScale) : (nearTop ? (-11f * uiScale) : 0f);
                        int alignMode = nearLeft ? 0 : (nearRight ? 2 : 1);

                        marker.LabelRect.pivot = new Vector2(pivotX, pivotY);
                        marker.LabelRect.anchoredPosition = new Vector2(offsetX, offsetY);
                        marker.SetAlignment(alignMode);
                    }
                    else
                    {
                        float distFade = Mathf.Clamp01((float)((distMeters - CloseFadeZeroMeters) / (CloseFadeStartMeters - CloseFadeZeroMeters)));
                        float baseAlpha = target.IsSecondary ? SecondaryAlpha : OnScreenPrimaryAlpha;
                        float finalAlpha = baseAlpha * Mathf.Max(distFade, zoomKeep);
                        if (finalAlpha <= 0.01f)
                        {
                            if (marker.Root.activeSelf)
                                marker.Root.SetActive(false);
                            continue;
                        }

                        if (!marker.Root.activeSelf)
                            marker.Root.SetActive(true);

                        marker.Group.alpha = finalAlpha;
                        marker.RootRect.anchoredPosition = new Vector2((float)(nx * halfSw), (float)(ny * halfSh));

                        marker.BracketImage.enabled = true;
                        float bracketSize = 26f * uiScale;
                        marker.BracketRect.sizeDelta = new Vector2(bracketSize, bracketSize);
                        marker.BracketRect.anchoredPosition = Vector2.zero;
                        marker.BracketRect.localRotation = Quaternion.identity;

                        marker.IconRect.anchoredPosition = Vector2.zero;
                        if (target.IsSecondary)
                        {
                            marker.SetIconKind(1);
                            float dotSize = 7f * uiScale;
                            marker.IconRect.sizeDelta = new Vector2(dotSize, dotSize);
                            marker.IconRect.localRotation = Quaternion.identity;
                        }
                        else
                        {
                            marker.SetIconKind(0);
                            float triSize = 13f * uiScale;
                            marker.IconRect.sizeDelta = new Vector2(triSize, triSize);
                            float rocketWorldAngle = GetRocketWorldAngleDeg(target.Rocket, targetGlobal);
                            marker.IconRect.localRotation = Quaternion.Euler(0f, 0f, rocketWorldAngle - camRotZ);
                        }

                        marker.LabelRect.localRotation = Quaternion.identity;
                        marker.LabelRect.pivot = new Vector2(0.5f, 1f);
                        marker.LabelRect.anchoredPosition = new Vector2(0f, -18f * uiScale);
                        marker.SetAlignment(1);
                    }

                    marker.SetFontSize(fontSize);
                    marker.SetText($"{target.DisplayName}\n{FormatDistance(distMeters)}");
                }

                for (int i = targets.Count; i < pool.Count; i++)
                {
                    if (pool[i].Root != null && pool[i].Root.activeSelf)
                        pool[i].Root.SetActive(false);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("RocketTracking_LateUpdate", "RocketTrackingOverlay.LateUpdate error", ex);
            }
        }

        static bool TryResolveActiveWorldCamera(out CameraManager camMgr, out Camera cam, out bool isScaled)
        {
            camMgr = null;
            cam = null;
            isScaled = false;

            if (WorldView.main == null || GameManager.main == null || PlayerController.main == null)
                return false;
            if (Map.manager != null && !object.ReferenceEquals(Map.manager.mapMode, null) && Map.manager.mapMode.Value)
                return false;

            isScaled = !object.ReferenceEquals(WorldView.main.scaledSpace, null) && WorldView.main.scaledSpace.Value;
            if (isScaled && GameCamerasManager.main != null && GameCamerasManager.main.scaledWorld_Camera != null)
                camMgr = GameCamerasManager.main.scaledWorld_Camera;
            else
                camMgr = WorldView.main.worldCamera;

            if (camMgr == null || camMgr.camera == null)
                return false;

            cam = camMgr.camera;
            return true;
        }

        static Double2 GetCameraGlobalCenter(CameraManager camMgr, bool isScaled)
        {
            if (isScaled)
                return WorldView.main.ViewLocation.position;

            if (camMgr != null && !object.ReferenceEquals(camMgr.position, null))
                return WorldView.ToGlobalPosition(camMgr.position.Value);

            return WorldView.main.ViewLocation.position;
        }

        static double GetRealViewDistance(CameraManager camMgr, bool isScaled)
        {
            if (WorldView.main != null && !object.ReferenceEquals(WorldView.main.viewDistance, null))
            {
                float d = WorldView.main.viewDistance.Value;
                if (d > 0.01f && !float.IsNaN(d) && !float.IsInfinity(d))
                    return (double)d;
            }

            if (camMgr != null && !object.ReferenceEquals(camMgr.distance, null))
            {
                double d = (double)camMgr.distance.Value * (isScaled ? (double)WorldView.ScaledSpaceScale : 1.0);
                if (d > 0.01 && !double.IsNaN(d) && !double.IsInfinity(d))
                    return d;
            }

            return 50.0;
        }

        static float GetRocketWorldAngleDeg(Rocket target, Double2 targetGlobal)
        {
            if (target == null)
                return 0f;

            bool isPhysicsLoaded = target.physics != null &&
                                   target.physics.PhysicsMode &&
                                   target.gameObject.activeInHierarchy;

            if (isPhysicsLoaded && target.partHolder != null)
                return target.partHolder.transform.eulerAngles.z;

            if (target.location != null)
            {
                Double2 vel = target.location.Value.velocity;
                if (vel.magnitude > 0.5)
                    return (float)(Math.Atan2(vel.y, vel.x) * (180.0 / Math.PI) - 90.0);
            }

            if (target.partHolder != null)
            {
                float z = target.partHolder.transform.eulerAngles.z;
                if (!float.IsNaN(z) && !float.IsInfinity(z) && Math.Abs(z) > 0.001f)
                    return z;
            }

            if (targetGlobal.sqrMagnitude > 1.0)
                return (float)(Math.Atan2(targetGlobal.y, targetGlobal.x) * (180.0 / Math.PI) - 90.0);

            return 0f;
        }

        void HideAllMarkers()
        {
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].Root != null && pool[i].Root.activeSelf)
                    pool[i].Root.SetActive(false);
            }
        }

        void CollectTargets(Rocket activeRocket)
        {
            targets.Clear();
            seenRockets.Clear();
            seenRockets.Add(activeRocket);

            Planet activePlanet = activeRocket.location.Value.planet;

            for (int i = 0; i < FlightComputerManager.ActiveComputers.Count; i++)
            {
                FlightComputer fc = FlightComputerManager.ActiveComputers[i];
                if (fc == null) continue;

                Rocket r = fc.GetControlledRocket();
                if (r == null || r == activeRocket || r.location == null) continue;
                if (r.location.Value.planet != activePlanet) continue;

                bool isTrackable = fc.IsRunning ||
                                   fc.IsArmedWaiting ||
                                   fc.HasFinishedProgram ||
                                   !string.IsNullOrEmpty(fc.LinkedProgramName);
                if (!isTrackable) continue;
                if (!seenRockets.Add(r)) continue;

                targets.Add(new TrackTarget
                {
                    Rocket = r,
                    DisplayName = ResolveRocketLabel(r, fc.LinkedProgramName, fallback: "Rocket"),
                    IsSecondary = false
                });
            }

            for (int i = 0; i < MechazillaCatchClamp.ActiveClamps.Count; i++)
            {
                MechazillaCatchClamp clamp = MechazillaCatchClamp.ActiveClamps[i];
                if (clamp == null) continue;

                Rocket counterpart = null;
                if (clamp.CatcherRocket == activeRocket)
                    counterpart = clamp.ClampedTower ?? clamp.PassThroughTower;
                else if (clamp.ClampedTower == activeRocket || clamp.PassThroughTower == activeRocket)
                    counterpart = clamp.CatcherRocket;

                if (counterpart == null || counterpart.location == null) continue;
                if (counterpart.location.Value.planet != activePlanet) continue;
                if (!seenRockets.Add(counterpart)) continue;

                FlightComputer counterpartFc = FlightComputerManager.GetComputerForRocket(counterpart);
                targets.Add(new TrackTarget
                {
                    Rocket = counterpart,
                    DisplayName = ResolveRocketLabel(counterpart, counterpartFc != null ? counterpartFc.LinkedProgramName : null, fallback: "Mechazilla"),
                    IsSecondary = false
                });
            }

            FlightComputer activeFc = FlightComputerManager.GetComputerForRocket(activeRocket) ?? FlightComputer.ActiveInstance;
            LandingWaypoint wp = activeFc != null ? activeFc.ActiveLandingWaypoint : null;
            if (wp != null && wp.Kind == LandingWaypointKind.SurfaceObjectPad && wp.TargetPadRocket != null)
            {
                Rocket pad = wp.TargetPadRocket;
                if (pad != activeRocket && pad.location != null && pad.location.Value.planet == activePlanet && seenRockets.Add(pad))
                {
                    targets.Add(new TrackTarget
                    {
                        Rocket = pad,
                        DisplayName = ResolvePadLabel(pad, wp.DisplayName),
                        IsSecondary = true
                    });
                }
            }
        }

        static string ResolveRocketLabel(Rocket rocket, string programName, string fallback)
        {
            string chosen = null;
            if (!string.IsNullOrWhiteSpace(programName) &&
                !string.Equals(programName.Trim(), "Example", StringComparison.OrdinalIgnoreCase))
            {
                chosen = programName.Trim();
            }
            else if (rocket != null && !string.IsNullOrWhiteSpace(rocket.rocketName))
            {
                chosen = rocket.rocketName.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(programName))
            {
                chosen = programName.Trim();
            }
            else
            {
                chosen = fallback;
            }

            return ClampDisplayName(chosen, MaxNameLength);
        }

        static string ResolvePadLabel(Rocket pad, string wpDisplayName)
        {
            string chosen = null;
            if (!string.IsNullOrWhiteSpace(pad?.rocketName))
                chosen = pad.rocketName.Trim();
            else if (!string.IsNullOrWhiteSpace(wpDisplayName))
                chosen = wpDisplayName.Trim();
            else
                chosen = "Droneship";

            return ClampDisplayName(chosen, MaxNameLength);
        }

        static string ClampDisplayName(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Rocket";
            string s = raw.Trim();
            if (s.Length <= maxLen)
                return s;
            return s.Substring(0, Math.Max(1, maxLen - 1)).TrimEnd() + ".";
        }

        static string FormatDistance(double distMeters)
        {
            if (double.IsNaN(distMeters) || double.IsInfinity(distMeters))
                return "-";
            double d = Math.Max(0.0, distMeters);
            if (d < 1000.0)
                return Math.Round(d).ToString("0", CultureInfo.InvariantCulture) + "m";
            if (d < 100000.0)
                return (d / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "km";
            if (d < 1000000.0)
                return Math.Round(d / 1000.0).ToString("0", CultureInfo.InvariantCulture) + "km";
            return (d / 1000000.0).ToString("0.0", CultureInfo.InvariantCulture) + "Mm";
        }

        static Double2 GetRocketGlobalPosition(Rocket r)
        {
            if (r == null || r.location == null)
                return Double2.zero;
            if (r.physics != null && r.physics.PhysicsMode && r.rb2d != null && r.gameObject.activeInHierarchy)
                return WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass);
            return r.location.Value.position;
        }

        void EnsureOverlayBuilt()
        {
            if (canvasObj != null)
                return;

            canvasObj = new GameObject("SFSFlightProgram_RocketTrackingCanvas");
            canvasObj.transform.SetParent(transform, false);

            Canvas canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;
            canvas.pixelPerfect = false;

            EnsureTmpReflectionInitialized();
            TryScanNativeHudFonts();

            for (int i = 0; i < InitialPoolSize; i++)
            {
                MarkerItem item = CreateMarkerItem(i);
                item.Root.SetActive(false);
                pool.Add(item);
            }
        }

        MarkerItem GetOrCreateMarker(int index)
        {
            while (pool.Count <= index)
            {
                MarkerItem item = CreateMarkerItem(pool.Count);
                item.Root.SetActive(false);
                pool.Add(item);
            }
            return pool[index];
        }

        void RefreshNativeHudFontsIfNeeded()
        {
            if (cachedHudTmpFont != null || fontScanAttempts >= 8)
                return;
            if (Time.unscaledTime < nextFontScanUnscaledTime)
                return;

            nextFontScanUnscaledTime = Time.unscaledTime + 0.75f;
            fontScanAttempts++;

            object prevTmpFont = cachedHudTmpFont;
            Font prevUnityFont = cachedHudUnityFont;
            TryScanNativeHudFonts();

            if ((cachedHudTmpFont != null && !object.ReferenceEquals(prevTmpFont, cachedHudTmpFont)) ||
                (cachedHudUnityFont != null && cachedHudUnityFont != prevUnityFont))
            {
                for (int i = 0; i < pool.Count; i++)
                    pool[i].ApplyBorrowedFonts();
            }
        }

        MarkerItem CreateMarkerItem(int index)
        {
            GameObject root = new GameObject($"TrackMarker_{index}", typeof(RectTransform), typeof(CanvasGroup));
            root.transform.SetParent(canvasObj.transform, false);

            RectTransform rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0.5f, 0.5f);
            rootRect.anchorMax = new Vector2(0.5f, 0.5f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.sizeDelta = Vector2.zero;

            CanvasGroup group = root.GetComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;
            group.alpha = OnScreenPrimaryAlpha;

            GameObject bracketGo = new GameObject("Bracket", typeof(RectTransform), typeof(Image), typeof(Shadow));
            bracketGo.transform.SetParent(root.transform, false);
            RectTransform bracketRect = bracketGo.GetComponent<RectTransform>();
            bracketRect.anchorMin = new Vector2(0.5f, 0.5f);
            bracketRect.anchorMax = new Vector2(0.5f, 0.5f);
            bracketRect.pivot = new Vector2(0.5f, 0.5f);
            bracketRect.sizeDelta = new Vector2(26f, 26f);

            Image bracketImg = bracketGo.GetComponent<Image>();
            bracketImg.sprite = GetBracketSprite();
            bracketImg.color = Color.white;
            bracketImg.raycastTarget = false;
            bracketImg.enabled = false;

            Shadow bracketShadow = bracketGo.GetComponent<Shadow>();
            bracketShadow.effectColor = new Color(0f, 0f, 0f, 0.65f);
            bracketShadow.effectDistance = new Vector2(1f, -1f);

            GameObject iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(Shadow));
            iconGo.transform.SetParent(root.transform, false);
            RectTransform iconRect = iconGo.GetComponent<RectTransform>();
            iconRect.anchorMin = new Vector2(0.5f, 0.5f);
            iconRect.anchorMax = new Vector2(0.5f, 0.5f);
            iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(13f, 13f);

            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.sprite = GetArrowSprite();
            iconImg.color = Color.white;
            iconImg.raycastTarget = false;

            Shadow iconShadow = iconGo.GetComponent<Shadow>();
            iconShadow.effectColor = new Color(0f, 0f, 0f, 0.65f);
            iconShadow.effectDistance = new Vector2(1f, -1f);

            GameObject labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.transform.SetParent(root.transform, false);
            RectTransform labelRect = labelGo.GetComponent<RectTransform>();
            labelRect.anchorMin = new Vector2(0.5f, 0.5f);
            labelRect.anchorMax = new Vector2(0.5f, 0.5f);
            labelRect.pivot = new Vector2(0.5f, 1f);
            labelRect.sizeDelta = new Vector2(160f, 36f);

            MarkerItem item = new MarkerItem
            {
                Root = root,
                RootRect = rootRect,
                Group = group,
                BracketImage = bracketImg,
                BracketRect = bracketRect,
                IconImage = iconImg,
                IconRect = iconRect,
                LabelRect = labelRect
            };

            if (TryAttachTmpPair(labelGo.transform, out Component shadowComp, out Component mainComp))
            {
                item.UsingTmp = true;
                item.TmpShadowComp = shadowComp;
                item.TmpMainComp = mainComp;
            }
            else
            {
                Text txt = labelGo.AddComponent<Text>();
                txt.font = cachedHudUnityFont != null ? cachedHudUnityFont : GetBuiltinFallbackFont();
                txt.fontSize = 13;
                txt.color = Color.white;
                txt.alignment = TextAnchor.MiddleCenter;
                txt.horizontalOverflow = HorizontalWrapMode.Overflow;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
                txt.raycastTarget = false;

                Shadow shadow = labelGo.AddComponent<Shadow>();
                shadow.effectColor = new Color(0f, 0f, 0f, 0.65f);
                shadow.effectDistance = new Vector2(1f, -1f);

                item.UsingTmp = false;
                item.FallbackText = txt;
                item.FallbackShadow = shadow;
            }

            item.ApplyBorrowedFonts();
            return item;
        }

        static bool TryAttachTmpPair(Transform labelParent, out Component shadowComp, out Component mainComp)
        {
            shadowComp = null;
            mainComp = null;
            if (tmpTextUguiType == null || cachedHudTmpFont == null)
                return false;

            try
            {
                GameObject shGo = new GameObject("Shadow", typeof(RectTransform));
                shGo.transform.SetParent(labelParent, false);
                RectTransform shRt = shGo.GetComponent<RectTransform>();
                shRt.anchorMin = Vector2.zero;
                shRt.anchorMax = Vector2.one;
                shRt.offsetMin = new Vector2(1f, -1f);
                shRt.offsetMax = new Vector2(1f, -1f);

                shadowComp = shGo.AddComponent(tmpTextUguiType);
                ConfigureTmpComponent(shadowComp, new Color(0f, 0f, 0f, 0.65f));

                GameObject fgGo = new GameObject("Text", typeof(RectTransform));
                fgGo.transform.SetParent(labelParent, false);
                RectTransform fgRt = fgGo.GetComponent<RectTransform>();
                fgRt.anchorMin = Vector2.zero;
                fgRt.anchorMax = Vector2.one;
                fgRt.offsetMin = Vector2.zero;
                fgRt.offsetMax = Vector2.zero;

                mainComp = fgGo.AddComponent(tmpTextUguiType);
                ConfigureTmpComponent(mainComp, Color.white);
                return true;
            }
            catch
            {
                shadowComp = null;
                mainComp = null;
                return false;
            }
        }

        static void ConfigureTmpComponent(Component comp, Color color)
        {
            if (comp == null) return;
            if (cachedHudTmpFont != null) tmpFontProp?.SetValue(comp, cachedHudTmpFont, null);
            if (cachedHudTmpMaterial != null) tmpFontSharedMatProp?.SetValue(comp, cachedHudTmpMaterial, null);
            tmpColorProp?.SetValue(comp, color, null);
            tmpFontSizeProp?.SetValue(comp, 13f, null);
            tmpWordWrapProp?.SetValue(comp, false, null);
            if (tmpOverflowMode != null) tmpOverflowProp?.SetValue(comp, tmpOverflowMode, null);
            if (tmpAlignCenter != null) tmpAlignmentProp?.SetValue(comp, tmpAlignCenter, null);
            tmpRaycastProp?.SetValue(comp, false, null);
        }

        static void EnsureTmpReflectionInitialized()
        {
            if (tmpReflectionInitialized)
                return;
            tmpReflectionInitialized = true;

            try
            {
                tmpTextUguiType = AccessTools.TypeByName("TMPro.TextMeshProUGUI");
                tmpBaseTextType = AccessTools.TypeByName("TMPro.TMP_Text") ?? tmpTextUguiType;
                if (tmpBaseTextType == null)
                    return;

                tmpTextProp = AccessTools.Property(tmpBaseTextType, "text");
                tmpFontProp = AccessTools.Property(tmpBaseTextType, "font");
                tmpFontSharedMatProp = AccessTools.Property(tmpBaseTextType, "fontSharedMaterial");
                tmpFontSizeProp = AccessTools.Property(tmpBaseTextType, "fontSize");
                tmpColorProp = AccessTools.Property(tmpBaseTextType, "color");
                tmpAlignmentProp = AccessTools.Property(tmpBaseTextType, "alignment");
                tmpWordWrapProp = AccessTools.Property(tmpBaseTextType, "enableWordWrapping");
                tmpOverflowProp = AccessTools.Property(tmpBaseTextType, "overflowMode");
                tmpRaycastProp = AccessTools.Property(tmpBaseTextType, "raycastTarget");

                if (tmpAlignmentProp != null && tmpAlignmentProp.PropertyType.IsEnum)
                {
                    tmpAlignLeft = ResolveEnumValue(tmpAlignmentProp.PropertyType, "Left", 513);
                    tmpAlignCenter = ResolveEnumValue(tmpAlignmentProp.PropertyType, "Center", 514);
                    tmpAlignRight = ResolveEnumValue(tmpAlignmentProp.PropertyType, "Right", 516);
                }

                if (tmpOverflowProp != null && tmpOverflowProp.PropertyType.IsEnum)
                {
                    tmpOverflowMode = ResolveEnumValue(tmpOverflowProp.PropertyType, "Overflow", 0);
                }
            }
            catch { }
        }

        static object ResolveEnumValue(System.Type enumType, string name, int fallbackInt)
        {
            try
            {
                if (Enum.IsDefined(enumType, name))
                    return Enum.Parse(enumType, name);
            }
            catch { }
            try { return Enum.ToObject(enumType, fallbackInt); }
            catch { return null; }
        }

        static bool IsForeignHudCandidate(Component comp)
        {
            if (comp == null || comp.transform == null)
                return false;

            Transform cur = comp.transform;
            while (cur != null)
            {
                string n = cur.name;
                if (!string.IsNullOrEmpty(n) &&
                    (n.IndexOf("FlightMonitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     n.IndexOf("FlightProgram", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     n.IndexOf("SFSFlightProgram", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     n.IndexOf("AutoLandWaypoint", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return false;
                }
                cur = cur.parent;
            }
            return true;
        }

        static void TryScanNativeHudFonts()
        {
            try
            {
                if (tmpTextUguiType != null && cachedHudTmpFont == null)
                {
                    UnityEngine.Object[] foundTmp = UnityEngine.Resources.FindObjectsOfTypeAll(tmpTextUguiType);
                    for (int i = 0; i < foundTmp.Length; i++)
                    {
                        Component c = foundTmp[i] as Component;
                        if (c == null || !c.gameObject.scene.IsValid() || !c.gameObject.activeInHierarchy)
                            continue;
                        if (!IsForeignHudCandidate(c))
                            continue;

                        object f = tmpFontProp?.GetValue(c, null);
                        if (f != null)
                        {
                            cachedHudTmpFont = f;
                            cachedHudTmpMaterial = tmpFontSharedMatProp?.GetValue(c, null) as Material;
                            break;
                        }
                    }
                }

                if (cachedHudUnityFont == null)
                {
                    Text[] texts = UnityEngine.Resources.FindObjectsOfTypeAll<Text>();
                    for (int i = 0; i < texts.Length; i++)
                    {
                        Text t = texts[i];
                        if (t == null || !t.gameObject.scene.IsValid() || !t.gameObject.activeInHierarchy)
                            continue;
                        if (!IsForeignHudCandidate(t) || t.font == null)
                            continue;
                        cachedHudUnityFont = t.font;
                        break;
                    }
                }
            }
            catch { }
        }

        static Font GetBuiltinFallbackFont()
        {
            try { return UnityEngine.Resources.GetBuiltinResource<Font>("Arial.ttf"); }
            catch { return null; }
        }

        static Sprite GetBracketSprite()
        {
            if (cachedBracketSprite != null)
                return cachedBracketSprite;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            const int minEdge = 4;
            const int maxEdge = size - 5;
            const int stroke = 4;
            const int arm = 18;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool inOuter = x >= minEdge && x <= maxEdge && y >= minEdge && y <= maxEdge;
                    if (!inOuter)
                    {
                        pixels[y * size + x] = Color.clear;
                        continue;
                    }

                    bool leftWall = x < minEdge + stroke;
                    bool rightWall = x > maxEdge - stroke;
                    bool bottomWall = y < minEdge + stroke;
                    bool topWall = y > maxEdge - stroke;

                    bool inLeftArm = x < minEdge + arm;
                    bool inRightArm = x > maxEdge - arm;
                    bool inBottomArm = y < minEdge + arm;
                    bool inTopArm = y > maxEdge - arm;

                    bool onCorner =
                        (leftWall && (inBottomArm || inTopArm)) ||
                        (rightWall && (inBottomArm || inTopArm)) ||
                        (bottomWall && (inLeftArm || inRightArm)) ||
                        (topWall && (inLeftArm || inRightArm));

                    pixels[y * size + x] = onCorner ? Color.white : Color.clear;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);
            cachedBracketSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            cachedBracketSprite.hideFlags = HideFlags.HideAndDontSave;
            return cachedBracketSprite;
        }

        static Sprite GetArrowSprite()
        {
            if (cachedArrowSprite != null)
                return cachedArrowSprite;

            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            Vector2 pTip = new Vector2(0.5f, 0.90f);
            Vector2 pLeft = new Vector2(0.16f, 0.16f);
            Vector2 pRight = new Vector2(0.84f, 0.16f);
            Vector2 pNotch = new Vector2(0.5f, 0.30f);

            float aa = 1.6f / size;
            for (int y = 0; y < size; y++)
            {
                float py = (y + 0.5f) / size;
                for (int x = 0; x < size; x++)
                {
                    float px = (x + 0.5f) / size;
                    Vector2 p = new Vector2(px, py);

                    float dLeft = SignedDistTriangle(p, pTip, pLeft, pNotch);
                    float dRight = SignedDistTriangle(p, pTip, pNotch, pRight);
                    float sd = Mathf.Min(dLeft, dRight);
                    float alpha = Mathf.Clamp01(0.5f - sd / aa);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);
            cachedArrowSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            cachedArrowSprite.hideFlags = HideFlags.HideAndDontSave;
            return cachedArrowSprite;
        }

        static Sprite GetDotSprite()
        {
            if (cachedDotSprite != null)
                return cachedDotSprite;

            const int size = 24;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            float half = (size - 1) * 0.5f;
            float rad = size * 0.36f;

            for (int y = 0; y < size; y++)
            {
                float dy = Mathf.Abs(y - half);
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs(x - half);
                    float manhattan = (dx + dy) * 0.70710678f - rad;
                    float alpha = Mathf.Clamp01(0.5f - manhattan);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);
            cachedDotSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            cachedDotSprite.hideFlags = HideFlags.HideAndDontSave;
            return cachedDotSprite;
        }

        static float SignedDistTriangle(Vector2 p, Vector2 p0, Vector2 p1, Vector2 p2)
        {
            Vector2 e0 = p1 - p0; Vector2 e1 = p2 - p1; Vector2 e2 = p0 - p2;
            Vector2 v0 = p - p0;  Vector2 v1 = p - p1;  Vector2 v2 = p - p2;
            Vector2 pq0 = v0 - e0 * Mathf.Clamp01(Vector2.Dot(v0, e0) / Vector2.Dot(e0, e0));
            Vector2 pq1 = v1 - e1 * Mathf.Clamp01(Vector2.Dot(v1, e1) / Vector2.Dot(e1, e1));
            Vector2 pq2 = v2 - e2 * Mathf.Clamp01(Vector2.Dot(v2, e2) / Vector2.Dot(e2, e2));
            float s = Mathf.Sign(e0.x * e2.y - e0.y * e2.x);
            Vector2 d = Vector2.Min(
                Vector2.Min(
                    new Vector2(Vector2.Dot(pq0, pq0), s * (v0.x * e0.y - v0.y * e0.x)),
                    new Vector2(Vector2.Dot(pq1, pq1), s * (v1.x * e1.y - v1.y * e1.x))),
                new Vector2(Vector2.Dot(pq2, pq2), s * (v2.x * e2.y - v2.y * e2.x)));
            return -Mathf.Sqrt(d.x) * Mathf.Sign(d.y);
        }
    }
}
