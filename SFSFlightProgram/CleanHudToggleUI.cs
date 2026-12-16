using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SFS.Input;
using SFS.UI;
using SFS.UI.ModGUI;
using ModType = SFS.UI.ModGUI.Type;
using ModSlider = SFS.UI.ModGUI.Slider;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using SfsButton = SFS.UI.Button;
using UiButton = UnityEngine.UI.Button;

namespace SFSFlightProgram
{
    public static class CleanHudToggleUI
    {
        public const string MountedButtonObjectName = "SFSFlightProgram_HudToggleButton";
        const string HostObjectName = "SFSFlightProgram_CleanHudHost";
        const string PopoverHolderObjectName = "SFSFP_CleanHudPopover";

        const int StageHidden = 0;
        const int StageDimmed = 1;
        const int StageVisible = 2;

        const float MountRetryIntervalSec = 0.25f;
        const float DynamicGuardIntervalSec = 0.25f;
        const float AutoCloseZeroDelaySec = 0.25f;
        const float HoverPaddingPx = 8f;

        struct SavedCanvasGroupState
        {
            public CanvasGroup Group;
            public float Alpha;
            public bool Interactable;
            public bool BlocksRaycasts;
            public bool WasAdded;
        }

        struct SavedBarImageState
        {
            public Image Img;
            public float Alpha;
        }

        struct SavedButtonSkipState
        {
            public SfsButton Button;
            public bool SkipRaycast;
        }

        sealed class CleanHudHost : MonoBehaviour
        {
            void Update()
            {
                OnHostUpdate();
            }

            void OnDestroy()
            {
                if (hostGo == gameObject)
                {
                    RestoreAllOpacityAndRaycasts();
                    currentStage = StageVisible;
                    hostGo = null;
                    mountedHudButton = null;
                    mountedHudRect = null;
                    mountedHudCg = null;
                    DestroyPopoverObjects();
                }
            }
        }

        sealed class PopoverTouchBlocker : MonoBehaviour, I_Touchable
        {
            void OnEnable()
            {
                TouchElements.AddElement(this);
            }

            void OnDisable()
            {
                TouchElements.RemoveElement(this);
            }

            List<int> I_Touchable.GetPriority()
            {
                return TouchElements.GetPriority(transform);
            }

            bool I_Touchable.PointcastElement(TouchPosition position)
            {
                return TouchElements.PointcastElement(position, transform, false, 0f, 0f, 0f, 0f, 0f);
            }

            void I_Touchable.OnInputStart(OnInputStartData data)
            {
                HandlePopoverPointerDown(data.position.pixel);
            }

            void I_Touchable.OnInputStay(OnInputStayData data)
            {
                if (isDraggingSlider)
                    HandlePopoverPointerDrag(data.position.pixel);
            }

            void I_Touchable.OnInputEnd(OnInputEndData data)
            {
                HandlePopoverPointerUp();
            }

            void I_Touchable.OnTouchLongClick(OnTouchLongClickData data) { }
            void I_Touchable.OnNotStationary(OnNotStationary data) { }

            void I_Touchable.OnDrag(DragData data)
            {
                if (isDraggingSlider)
                {
                    Vector2 pos = TryGetMouseScreenPos(out Vector2 mp) ? mp : (lastTouchPixelPos + data.deltaPixel);
                    HandlePopoverPointerDrag(pos);
                }
            }

            void I_Touchable.OnZoom(ZoomData data) { }
            void I_Touchable.OnMouseEnter() { }
            void I_Touchable.OnMouseExit() { }
        }

        sealed class SliderPointerWatcher : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
        {
            public void OnPointerDown(PointerEventData eventData)
            {
                isDraggingSlider = true;
                pendingAutoCloseTime = -1f;
                ScrubSliderAtScreenPos(eventData.position);
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (isDraggingSlider)
                    ScrubSliderAtScreenPos(eventData.position);
            }

            public void OnPointerUp(PointerEventData eventData)
            {
                HandlePopoverPointerUp();
            }
        }

        static readonly Dictionary<int, SavedCanvasGroupState> savedCanvasGroups = new Dictionary<int, SavedCanvasGroupState>();
        static readonly Dictionary<int, SavedBarImageState> savedBarImages = new Dictionary<int, SavedBarImageState>();
        static readonly Dictionary<int, SavedButtonSkipState> savedSkippedButtons = new Dictionary<int, SavedButtonSkipState>();
        static readonly List<SfsButton> scanButtons = new List<SfsButton>(64);
        static readonly Dictionary<Transform, List<SfsButton>> siblingGroups = new Dictionary<Transform, List<SfsButton>>();
        static readonly Vector3[] worldCorners = new Vector3[4];
        static readonly List<int> staleKeys = new List<int>();

        static GameObject hostGo;
        static GameObject mountedHudButton;
        static RectTransform mountedHudRect;
        static CanvasGroup mountedHudCg;
        static bool pendingClonePostInit;
        static bool barWidthAdjusted;

        static GameObject popoverHolder;
        static RectTransform popoverHolderRect;
        static GameObject popoverBoxGo;
        static RectTransform popoverBoxRect;
        static Label popoverValueLabel;
        static ModSlider popoverSlider;
        static UnityEngine.UI.Slider popoverUnitySlider;
        static RectTransform popoverSliderOuterRect;
        static RectTransform popoverSliderTrackRect;
        static readonly RectTransform[] popoverTickRects = new RectTransform[3];
        static Vector2 lastTouchPixelPos;
        static bool isPopoverOpen;
        static bool isDraggingSlider;
        static bool suppressSliderCallback;
        static float pendingAutoCloseTime = -1f;

        static int currentStage = StageVisible;
        static float nextMountRetryTime;
        static float nextDynamicGuardTime;

        static Sprite cachedEyeSprite;

        static bool inputReflectionInit;
        static Func<KeyCode, bool> inputGetKeyDownFn;
        static Func<int, bool> inputGetMouseButtonDownFn;
        static Func<int, bool> inputGetMouseButtonFn;
        static PropertyInfo inputMousePosProp;

        static bool tmpReflectionInit;
        static System.Type tmpTextBaseType;
        static PropertyInfo tmpTextProp;
        static System.Type tmpInputFieldType;
        static PropertyInfo tmpInputFocusedProp;

        static bool buttonPcReflectionInit;
        static System.Type buttonPcType;
        static FieldInfo buttonPcIconField;
        static FieldInfo buttonPcOverIconField;

        public static bool IsCleanHudActive => currentStage == StageHidden;
        public static int CurrentStage => currentStage;

        public static void InitializeForWorldScene()
        {
            Cleanup();

            hostGo = new GameObject(HostObjectName);
            hostGo.AddComponent<CleanHudHost>();
            currentStage = StageVisible;
            isPopoverOpen = false;
            isDraggingSlider = false;
            pendingAutoCloseTime = -1f;
            nextMountRetryTime = 0f;
            nextDynamicGuardTime = 0f;
            pendingClonePostInit = false;
            barWidthAdjusted = false;
        }

        public static void Cleanup()
        {
            try { RestoreAllOpacityAndRaycasts(); } catch { }
            currentStage = StageVisible;
            isPopoverOpen = false;
            isDraggingSlider = false;
            pendingAutoCloseTime = -1f;
            pendingClonePostInit = false;
            barWidthAdjusted = false;

            DestroyPopoverObjects();

            if (mountedHudButton != null)
            {
                try { UnityEngine.Object.Destroy(mountedHudButton); } catch { }
                mountedHudButton = null;
            }
            mountedHudRect = null;
            mountedHudCg = null;

            if (hostGo != null)
            {
                GameObject oldHost = hostGo;
                hostGo = null;
                try { UnityEngine.Object.Destroy(oldHost); } catch { }
            }
        }

        public static void ToggleSliderPopover()
        {
            if (isPopoverOpen)
                ClosePopover();
            else
                OpenPopover();
        }

        public static void SetHudOpacityStage(int stage)
        {
            int clamped = Mathf.Clamp(stage, StageHidden, StageVisible);
            currentStage = clamped;

            if (clamped == StageVisible)
            {
                RestoreAllOpacityAndRaycasts();
            }
            else
            {
                ApplyOpacityToActiveHud(clamped);
                nextDynamicGuardTime = Time.unscaledTime + DynamicGuardIntervalSec;
            }

            SyncPopoverDisplay();
            UpdateMountedButtonVisualState();
        }

        static string GetStagePercentLabel(int stage)
        {
            if (stage == StageHidden) return "0%";
            if (stage == StageDimmed) return "35%";
            return "100%";
        }

        static float GetStageAlpha(int stage)
        {
            if (stage == StageHidden) return 0f;
            if (stage == StageDimmed) return 0.35f;
            return 1f;
        }

        static void OpenPopover()
        {
            EnsurePopoverCreated();
            if (popoverHolder == null) return;

            isPopoverOpen = true;
            isDraggingSlider = false;
            pendingAutoCloseTime = -1f;
            popoverHolder.SetActive(true);

            Canvas popCanvas = popoverHolder.GetComponent<Canvas>();
            if (popCanvas != null)
            {
                popCanvas.overrideSorting = true;
                popCanvas.sortingOrder = 5000;
            }
            GraphicRaycaster raycaster = popoverHolder.GetComponent<GraphicRaycaster>();
            if (raycaster != null)
                raycaster.enabled = true;

            if (popoverBoxRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(popoverBoxRect);
            SyncPopoverDisplay();
            PositionPopoverUnderHudButton();
            if (popoverBoxRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(popoverBoxRect);
            UpdateMountedButtonVisualState();
        }

        static void ClosePopover()
        {
            isPopoverOpen = false;
            isDraggingSlider = false;
            pendingAutoCloseTime = -1f;
            if (popoverHolder != null && popoverHolder.activeSelf)
                popoverHolder.SetActive(false);
            UpdateMountedButtonVisualState();
        }

        static void DestroyPopoverObjects()
        {
            isPopoverOpen = false;
            isDraggingSlider = false;
            pendingAutoCloseTime = -1f;
            if (popoverHolder != null)
            {
                try { UnityEngine.Object.Destroy(popoverHolder); } catch { }
                popoverHolder = null;
            }
            popoverHolderRect = null;
            popoverBoxGo = null;
            popoverBoxRect = null;
            popoverValueLabel = null;
            popoverSlider = null;
            popoverUnitySlider = null;
            popoverSliderOuterRect = null;
            popoverSliderTrackRect = null;
            popoverTickRects[0] = null;
            popoverTickRects[1] = null;
            popoverTickRects[2] = null;
        }

        static void DisableGraphicRaycasts(GameObject root)
        {
            if (root == null) return;
            Graphic[] graphics = root.GetComponentsInChildren<Graphic>(true);
            for (int i = 0; i < graphics.Length; i++)
            {
                if (graphics[i] != null)
                    graphics[i].raycastTarget = false;
            }
        }

        static void DisableTextRaycasts(GameObject root)
        {
            if (root == null) return;
            Text[] texts = root.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null)
                    texts[i].raycastTarget = false;
            }

            EnsureTmpReflection();
            if (tmpTextBaseType != null)
            {
                Component[] tmps = root.GetComponentsInChildren(tmpTextBaseType, true);
                for (int i = 0; i < tmps.Length; i++)
                {
                    if (tmps[i] is Graphic g)
                        g.raycastTarget = false;
                }
            }
        }

        static void EnsurePopoverCreated()
        {
            if (popoverHolder != null)
                return;

            popoverHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, PopoverHolderObjectName);
            popoverHolderRect = popoverHolder.GetComponent<RectTransform>();
            if (popoverHolderRect == null)
                popoverHolderRect = popoverHolder.AddComponent<RectTransform>();
            popoverHolderRect.anchorMin = Vector2.zero;
            popoverHolderRect.anchorMax = Vector2.one;
            popoverHolderRect.offsetMin = Vector2.zero;
            popoverHolderRect.offsetMax = Vector2.zero;

            Canvas popCanvas = popoverHolder.GetComponent<Canvas>();
            if (popCanvas == null)
                popCanvas = popoverHolder.AddComponent<Canvas>();
            popCanvas.overrideSorting = true;
            popCanvas.sortingOrder = 5000;

            GraphicRaycaster raycaster = popoverHolder.GetComponent<GraphicRaycaster>();
            if (raycaster == null)
                raycaster = popoverHolder.AddComponent<GraphicRaycaster>();
            raycaster.enabled = true;

            CanvasGroup holderCg = popoverHolder.GetComponent<CanvasGroup>();
            if (holderCg == null)
                holderCg = popoverHolder.AddComponent<CanvasGroup>();
            holderCg.ignoreParentGroups = true;
            holderCg.alpha = 1f;
            holderCg.interactable = true;
            holderCg.blocksRaycasts = true;

            Box box = Builder.CreateBox(popoverHolder.transform, 248, 142, 0, 0, 0.92f);
            box.CreateLayoutGroup(ModType.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(14, 14, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)box, 248, 142);

            popoverBoxGo = ((Transform)box).gameObject;
            popoverBoxGo.AddComponent<PopoverTouchBlocker>();
            popoverBoxRect = popoverBoxGo.GetComponent<RectTransform>();
            if (popoverBoxRect != null)
            {
                popoverBoxRect.anchorMin = new Vector2(0.5f, 0.5f);
                popoverBoxRect.anchorMax = new Vector2(0.5f, 0.5f);
                popoverBoxRect.pivot = new Vector2(0f, 1f);
            }

            Container headerRow = Builder.CreateContainer(box);
            headerRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)headerRow, 220, 24);

            Label titleLbl = Builder.CreateLabel(headerRow, 156, 24, 0, 0, "HUD Opacity");
            titleLbl.Color = Color.white;
            titleLbl.FontSize = 14f;
            ModUiStyleHelper.SetLabelAlignment(titleLbl, 513);
            DisableGraphicRaycasts(((Transform)titleLbl).gameObject);

            popoverValueLabel = Builder.CreateLabel(headerRow, 60, 24, 0, 0, GetStagePercentLabel(currentStage));
            popoverValueLabel.Color = Color.white;
            popoverValueLabel.FontSize = 14f;
            ModUiStyleHelper.SetLabelAlignment(popoverValueLabel, 516);
            DisableGraphicRaycasts(((Transform)popoverValueLabel).gameObject);

            popoverSlider = Builder.CreateSlider(
                box,
                220,
                (float)currentStage,
                (0f, 2f),
                true,
                OnSliderValueChanged,
                _ => "");

            if (popoverSlider != null)
            {
                GameObject sliderGo = ((Transform)popoverSlider).gameObject;
                popoverSliderOuterRect = sliderGo.GetComponent<RectTransform>();
                DisableTextRaycasts(sliderGo);

                popoverUnitySlider = sliderGo.GetComponentInChildren<UnityEngine.UI.Slider>(true);
                if (popoverUnitySlider != null)
                {
                    popoverUnitySlider.enabled = true;
                    popoverUnitySlider.interactable = true;
                    popoverUnitySlider.wholeNumbers = true;
                    popoverUnitySlider.minValue = 0f;
                    popoverUnitySlider.maxValue = 2f;
                    popoverUnitySlider.SetValueWithoutNotify((float)currentStage);

                    RectTransform handleParent = popoverUnitySlider.handleRect != null ? popoverUnitySlider.handleRect.parent as RectTransform : null;
                    RectTransform fillParent = popoverUnitySlider.fillRect != null ? popoverUnitySlider.fillRect.parent as RectTransform : null;
                    if (handleParent != null && handleParent.rect.width > 20f)
                        popoverSliderTrackRect = handleParent;
                    else if (fillParent != null && fillParent.rect.width > 20f)
                        popoverSliderTrackRect = fillParent;
                    else
                        popoverSliderTrackRect = popoverUnitySlider.GetComponent<RectTransform>();

                    if (popoverUnitySlider.gameObject.GetComponent<SliderPointerWatcher>() == null)
                        popoverUnitySlider.gameObject.AddComponent<SliderPointerWatcher>();
                }
                else
                {
                    popoverSliderTrackRect = popoverSliderOuterRect;
                }
            }

            Container tickRow = Builder.CreateContainer(box);
            tickRow.CreateLayoutGroup(ModType.Horizontal, TextAnchor.MiddleCenter, 0);
            ModUiStyleHelper.SetFixedSize((Transform)tickRow, 220, 24);

            Color tickColor = new Color(0.84f, 0.87f, 0.92f, 1f);
            Label tick0 = Builder.CreateLabel(tickRow, 73, 24, 0, 0, "0%");
            tick0.Color = tickColor;
            tick0.FontSize = 13f;
            ModUiStyleHelper.SetLabelAlignment(tick0, 513);
            GameObject tick0Go = ((Transform)tick0).gameObject;
            DisableGraphicRaycasts(tick0Go);
            popoverTickRects[0] = tick0Go.GetComponent<RectTransform>();

            Label tick1 = Builder.CreateLabel(tickRow, 74, 24, 0, 0, "35%");
            tick1.Color = tickColor;
            tick1.FontSize = 13f;
            ModUiStyleHelper.SetLabelAlignment(tick1, 514);
            GameObject tick1Go = ((Transform)tick1).gameObject;
            DisableGraphicRaycasts(tick1Go);
            popoverTickRects[1] = tick1Go.GetComponent<RectTransform>();

            Label tick2 = Builder.CreateLabel(tickRow, 73, 24, 0, 0, "100%");
            tick2.Color = tickColor;
            tick2.FontSize = 13f;
            ModUiStyleHelper.SetLabelAlignment(tick2, 516);
            GameObject tick2Go = ((Transform)tick2).gameObject;
            DisableGraphicRaycasts(tick2Go);
            popoverTickRects[2] = tick2Go.GetComponent<RectTransform>();

            popoverHolder.SetActive(false);
        }

        static void OnSliderValueChanged(float rawVal)
        {
            if (suppressSliderCallback)
                return;

            int stage = Mathf.Clamp(Mathf.RoundToInt(rawVal), StageHidden, StageVisible);
            SetHudOpacityStage(stage);

            if (stage == StageHidden)
            {
                if (!isDraggingSlider && isPopoverOpen)
                    pendingAutoCloseTime = Time.unscaledTime + AutoCloseZeroDelaySec;
            }
            else
            {
                pendingAutoCloseTime = -1f;
            }
        }

        static void SyncPopoverDisplay()
        {
            if (popoverValueLabel != null)
                popoverValueLabel.Text = GetStagePercentLabel(currentStage);

            if (popoverUnitySlider != null)
            {
                if (Mathf.Abs(popoverUnitySlider.value - currentStage) > 0.01f)
                    popoverUnitySlider.SetValueWithoutNotify((float)currentStage);
            }
            else if (popoverSlider != null)
            {
                suppressSliderCallback = true;
                try
                {
                    if (Mathf.Abs(popoverSlider.Value - currentStage) > 0.01f)
                        popoverSlider.Value = (float)currentStage;
                }
                finally
                {
                    suppressSliderCallback = false;
                }
            }
        }

        static Camera GetPopoverCanvasCamera()
        {
            if (popoverBoxRect == null) return null;
            Canvas popCanvas = popoverBoxRect.GetComponentInParent<Canvas>();
            return (popCanvas != null && popCanvas.renderMode != RenderMode.ScreenSpaceOverlay) ? popCanvas.worldCamera : null;
        }

        static bool TryResolveSliderTrackRect(out RectTransform trackRect)
        {
            if (popoverUnitySlider != null)
            {
                RectTransform handleParent = popoverUnitySlider.handleRect != null ? popoverUnitySlider.handleRect.parent as RectTransform : null;
                if (handleParent != null && handleParent.rect.width > 10f)
                {
                    trackRect = handleParent;
                    return true;
                }

                RectTransform fillParent = popoverUnitySlider.fillRect != null ? popoverUnitySlider.fillRect.parent as RectTransform : null;
                if (fillParent != null && fillParent.rect.width > 10f)
                {
                    trackRect = fillParent;
                    return true;
                }

                RectTransform sliderRt = popoverUnitySlider.GetComponent<RectTransform>();
                if (sliderRt != null && sliderRt.rect.width > 10f)
                {
                    trackRect = sliderRt;
                    return true;
                }
            }

            trackRect = popoverSliderTrackRect != null ? popoverSliderTrackRect : popoverSliderOuterRect;
            return trackRect != null;
        }

        static bool IsScreenPointInsideRectPadded(RectTransform rt, Vector2 screenPos, Camera cam, float padX, float padY)
        {
            if (rt == null) return false;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screenPos, cam, out Vector2 localPt))
                return false;

            Rect r = rt.rect;
            return localPt.x >= (r.xMin - padX) &&
                   localPt.x <= (r.xMax + padX) &&
                   localPt.y >= (r.yMin - padY) &&
                   localPt.y <= (r.yMax + padY);
        }

        static void ScrubSliderAtScreenPos(Vector2 screenPos)
        {
            if (!TryResolveSliderTrackRect(out RectTransform trackRect))
                return;

            Camera popCam = GetPopoverCanvasCamera();
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(trackRect, screenPos, popCam, out Vector2 localPt))
                return;

            float t = Mathf.Clamp01(Mathf.InverseLerp(trackRect.rect.xMin, trackRect.rect.xMax, localPt.x));
            int stage = t < 0.25f ? StageHidden : (t < 0.75f ? StageDimmed : StageVisible);

            if (popoverUnitySlider != null)
                popoverUnitySlider.SetValueWithoutNotify((float)stage);

            if (stage != currentStage)
                SetHudOpacityStage(stage);
            else
                SyncPopoverDisplay();
        }

        static bool HandlePopoverPointerDown(Vector2 screenPos)
        {
            lastTouchPixelPos = screenPos;
            Camera popCam = GetPopoverCanvasCamera();

            RectTransform sliderHitRect = popoverSliderOuterRect;
            if (sliderHitRect == null)
                TryResolveSliderTrackRect(out sliderHitRect);

            if (IsScreenPointInsideRectPadded(sliderHitRect, screenPos, popCam, 10f, 10f))
            {
                isDraggingSlider = true;
                pendingAutoCloseTime = -1f;
                ScrubSliderAtScreenPos(screenPos);
                return true;
            }

            for (int i = 0; i < popoverTickRects.Length; i++)
            {
                if (IsScreenPointInsideRectPadded(popoverTickRects[i], screenPos, popCam, 4f, 6f))
                {
                    isDraggingSlider = false;
                    SetHudOpacityStage(i);
                    pendingAutoCloseTime = (i == StageHidden && isPopoverOpen)
                        ? (Time.unscaledTime + AutoCloseZeroDelaySec)
                        : -1f;
                    return true;
                }
            }

            return false;
        }

        static void HandlePopoverPointerDrag(Vector2 screenPos)
        {
            lastTouchPixelPos = screenPos;
            if (isDraggingSlider)
                ScrubSliderAtScreenPos(screenPos);
        }

        static void HandlePopoverPointerUp()
        {
            if (!isDraggingSlider)
                return;

            isDraggingSlider = false;
            if (currentStage == StageHidden && isPopoverOpen)
                pendingAutoCloseTime = Time.unscaledTime + AutoCloseZeroDelaySec;
        }

        static void PositionPopoverUnderHudButton()
        {
            if (popoverBoxRect == null || popoverHolderRect == null)
                return;

            popoverHolder.transform.SetAsLastSibling();
            Canvas holderCanvas = popoverHolderRect.GetComponentInParent<Canvas>();
            Camera holderCam = (holderCanvas != null && holderCanvas.renderMode != RenderMode.ScreenSpaceOverlay) ? holderCanvas.worldCamera : null;

            float w = popoverBoxRect.sizeDelta.x;
            float h = popoverBoxRect.sizeDelta.y;
            float minX = popoverHolderRect.rect.xMin + 8f;
            float maxX = Mathf.Max(minX, popoverHolderRect.rect.xMax - w - 8f);
            float maxY = popoverHolderRect.rect.yMax - 8f;
            float minY = Mathf.Min(maxY, popoverHolderRect.rect.yMin + h + 8f);

            if (mountedHudRect != null)
            {
                Canvas btnCanvas = mountedHudRect.GetComponentInParent<Canvas>();
                Camera btnCam = (btnCanvas != null && btnCanvas.renderMode != RenderMode.ScreenSpaceOverlay) ? btnCanvas.worldCamera : null;

                mountedHudRect.GetWorldCorners(worldCorners);
                float btnLeftScreenX = float.PositiveInfinity;
                float btnBottomScreenY = float.PositiveInfinity;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 sp = RectTransformUtility.WorldToScreenPoint(btnCam, worldCorners[i]);
                    if (sp.x < btnLeftScreenX) btnLeftScreenX = sp.x;
                    if (sp.y < btnBottomScreenY) btnBottomScreenY = sp.y;
                }

                float anchorBottomScreenY = btnBottomScreenY;
                if (mountedHudButton != null && mountedHudButton.transform.parent is RectTransform barParentRt)
                {
                    RectTransform barBg = FindTopBarBackgroundRect(barParentRt);
                    if (barBg != null)
                    {
                        Canvas barCanvas = barBg.GetComponentInParent<Canvas>();
                        Camera barCam = (barCanvas != null && barCanvas.renderMode != RenderMode.ScreenSpaceOverlay) ? barCanvas.worldCamera : null;
                        barBg.GetWorldCorners(worldCorners);
                        for (int i = 0; i < 4; i++)
                        {
                            Vector2 sp = RectTransformUtility.WorldToScreenPoint(barCam, worldCorners[i]);
                            if (sp.y < anchorBottomScreenY)
                                anchorBottomScreenY = sp.y;
                        }
                    }
                }

                Vector2 anchorScreen = new Vector2(btnLeftScreenX, anchorBottomScreenY);
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(popoverHolderRect, anchorScreen, holderCam, out Vector2 localPt))
                {
                    float px = Mathf.Clamp(localPt.x, minX, maxX);
                    float py = Mathf.Clamp(localPt.y - 10f, minY, maxY);
                    popoverBoxRect.anchoredPosition = new Vector2(px, py);
                    return;
                }
            }

            popoverBoxRect.anchoredPosition = new Vector2(minX + 4f, maxY - 56f);
        }

        static void OnHostUpdate()
        {
            try
            {
                if (IsF2KeyDown() && !IsAnyTextInputFocused())
                {
                    int nextStage = currentStage == StageVisible ? StageDimmed
                                  : (currentStage == StageDimmed ? StageHidden : StageVisible);
                    SetHudOpacityStage(nextStage);
                    if (nextStage == StageHidden && isPopoverOpen)
                        ClosePopover();
                }

                if (mountedHudButton == null)
                {
                    if (Time.unscaledTime >= nextMountRetryTime)
                    {
                        nextMountRetryTime = Time.unscaledTime + MountRetryIntervalSec;
                        TryMountHudButtonNextToHelp();
                    }
                }
                else if (pendingClonePostInit)
                {
                    pendingClonePostInit = false;
                    FinalizeClonedHudButton();
                }

                bool modalOpen = ScreenManager.main != null && ScreenManager.main.CurrentScreen is Screen_Menu;
                if (isPopoverOpen)
                {
                    if (modalOpen)
                    {
                        ClosePopover();
                    }
                    else
                    {
                        if (pendingAutoCloseTime > 0f && Time.unscaledTime >= pendingAutoCloseTime)
                        {
                            pendingAutoCloseTime = -1f;
                            ClosePopover();
                        }
                        else
                        {
                            if (IsLeftMouseButtonDown() && TryGetMouseScreenPos(out Vector2 downPos))
                            {
                                if (IsPointInsidePopoverBox(downPos))
                                    HandlePopoverPointerDown(downPos);
                                else if (!IsPointInsideMountedHudButton(downPos))
                                    ClosePopover();
                            }

                            if (isDraggingSlider)
                            {
                                if (IsLeftMouseButtonHeld())
                                {
                                    if (TryGetMouseScreenPos(out Vector2 dragPos))
                                        HandlePopoverPointerDrag(dragPos);
                                }
                                else
                                {
                                    HandlePopoverPointerUp();
                                }
                            }
                        }
                    }
                }

                if (currentStage != StageVisible && Time.unscaledTime >= nextDynamicGuardTime)
                {
                    nextDynamicGuardTime = Time.unscaledTime + DynamicGuardIntervalSec;
                    ApplyOpacityToActiveHud(currentStage);
                }

                UpdateMountedButtonVisualState();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("CleanHud_Update", "CleanHudToggleUI.OnHostUpdate error", ex);
            }
        }

        static void UpdateMountedButtonVisualState()
        {
            if (mountedHudButton == null || mountedHudCg == null)
                return;

            mountedHudCg.ignoreParentGroups = true;
            mountedHudCg.interactable = true;
            mountedHudCg.blocksRaycasts = true;

            bool modalOpen = ScreenManager.main != null && ScreenManager.main.CurrentScreen is Screen_Menu;
            float targetAlpha;

            if (currentStage == StageVisible)
            {
                targetAlpha = 1f;
            }
            else if (modalOpen)
            {
                targetAlpha = 0f;
            }
            else
            {
                bool hovered = IsPointerOverMountedHudButton();
                if (currentStage == StageDimmed)
                    targetAlpha = (hovered || isPopoverOpen) ? 1f : 0.35f;
                else
                    targetAlpha = (hovered || isPopoverOpen) ? 0.92f : 0f;
            }

            if (currentStage == StageVisible)
                mountedHudCg.alpha = 1f;
            else
                mountedHudCg.alpha = Mathf.MoveTowards(mountedHudCg.alpha, targetAlpha, Time.unscaledDeltaTime * 8.0f);
        }

        static bool IsPointerOverMountedHudButton()
        {
            if (mountedHudRect == null || !TryGetMouseScreenPos(out Vector2 mousePos))
                return false;

            Canvas canvas = mountedHudRect.GetComponentInParent<Canvas>();
            Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;

            mountedHudRect.GetWorldCorners(worldCorners);
            float minX = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;

            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, worldCorners[i]);
                if (sp.x < minX) minX = sp.x;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.y > maxY) maxY = sp.y;
            }

            return mousePos.x >= (minX - HoverPaddingPx) &&
                   mousePos.x <= (maxX + HoverPaddingPx) &&
                   mousePos.y >= (minY - HoverPaddingPx) &&
                   mousePos.y <= (maxY + HoverPaddingPx);
        }

        static bool IsPointInsidePopoverBox(Vector2 mousePos)
        {
            if (popoverBoxRect == null) return false;
            return RectTransformUtility.RectangleContainsScreenPoint(popoverBoxRect, mousePos, GetPopoverCanvasCamera());
        }

        static bool IsPointInsideMountedHudButton(Vector2 mousePos)
        {
            if (mountedHudRect == null) return false;
            Canvas btnCanvas = mountedHudRect.GetComponentInParent<Canvas>();
            Camera btnCam = (btnCanvas != null && btnCanvas.renderMode != RenderMode.ScreenSpaceOverlay) ? btnCanvas.worldCamera : null;
            return RectTransformUtility.RectangleContainsScreenPoint(mountedHudRect, mousePos, btnCam);
        }

        static void EnsureInputReflection()
        {
            if (inputReflectionInit) return;
            inputReflectionInit = true;
            try
            {
                System.Type inputType = AccessTools.TypeByName("UnityEngine.Input");
                if (inputType != null)
                {
                    MethodInfo getKeyDown = AccessTools.Method(inputType, "GetKeyDown", new System.Type[] { typeof(KeyCode) });
                    if (getKeyDown != null)
                        inputGetKeyDownFn = (Func<KeyCode, bool>)Delegate.CreateDelegate(typeof(Func<KeyCode, bool>), getKeyDown);

                    MethodInfo getMouseDown = AccessTools.Method(inputType, "GetMouseButtonDown", new System.Type[] { typeof(int) });
                    if (getMouseDown != null)
                        inputGetMouseButtonDownFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), getMouseDown);

                    MethodInfo getMouse = AccessTools.Method(inputType, "GetMouseButton", new System.Type[] { typeof(int) });
                    if (getMouse != null)
                        inputGetMouseButtonFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), getMouse);

                    inputMousePosProp = AccessTools.Property(inputType, "mousePosition");
                }
            }
            catch
            {
                inputGetKeyDownFn = null;
                inputGetMouseButtonDownFn = null;
                inputGetMouseButtonFn = null;
                inputMousePosProp = null;
            }
        }

        static bool IsF2KeyDown()
        {
            EnsureInputReflection();
            if (inputGetKeyDownFn == null) return false;
            try { return inputGetKeyDownFn(KeyCode.F2); }
            catch { return false; }
        }

        static bool IsLeftMouseButtonDown()
        {
            EnsureInputReflection();
            if (inputGetMouseButtonDownFn == null) return false;
            try { return inputGetMouseButtonDownFn(0); }
            catch { return false; }
        }

        static bool IsLeftMouseButtonHeld()
        {
            EnsureInputReflection();
            if (inputGetMouseButtonFn == null) return false;
            try { return inputGetMouseButtonFn(0); }
            catch { return false; }
        }

        static bool TryGetMouseScreenPos(out Vector2 pos)
        {
            EnsureInputReflection();
            pos = Vector2.zero;
            if (inputMousePosProp == null) return false;
            try
            {
                object v = inputMousePosProp.GetValue(null, null);
                if (v is Vector3 v3)
                {
                    pos = new Vector2(v3.x, v3.y);
                    return true;
                }
            }
            catch { }
            return false;
        }

        static void EnsureTmpReflection()
        {
            if (tmpReflectionInit) return;
            tmpReflectionInit = true;
            try
            {
                tmpTextBaseType = AccessTools.TypeByName("TMPro.TMP_Text");
                if (tmpTextBaseType != null)
                    tmpTextProp = AccessTools.Property(tmpTextBaseType, "text");

                tmpInputFieldType = AccessTools.TypeByName("TMPro.TMP_InputField");
                if (tmpInputFieldType != null)
                    tmpInputFocusedProp = AccessTools.Property(tmpInputFieldType, "isFocused");
            }
            catch
            {
                tmpTextBaseType = null;
                tmpTextProp = null;
                tmpInputFieldType = null;
                tmpInputFocusedProp = null;
            }
        }

        static void EnsureButtonPcReflection()
        {
            if (buttonPcReflectionInit) return;
            buttonPcReflectionInit = true;
            try
            {
                buttonPcType = AccessTools.TypeByName("SFS.UI.ButtonPC");
                if (buttonPcType != null)
                {
                    buttonPcIconField = AccessTools.Field(buttonPcType, "ButtonIcon");
                    buttonPcOverIconField = AccessTools.Field(buttonPcType, "ButtonOverIcon");
                }
            }
            catch
            {
                buttonPcType = null;
            }
        }

        static bool IsAnyTextInputFocused()
        {
            try
            {
                EventSystem es = EventSystem.current;
                if (es == null || es.currentSelectedGameObject == null)
                    return false;

                GameObject selected = es.currentSelectedGameObject;
                InputField ugUiField = selected.GetComponentInParent<InputField>();
                if (ugUiField != null && ugUiField.isFocused)
                    return true;

                EnsureTmpReflection();
                if (tmpInputFieldType != null && tmpInputFocusedProp != null)
                {
                    Component tmpField = selected.GetComponentInParent(tmpInputFieldType);
                    if (tmpField != null)
                    {
                        object focused = tmpInputFocusedProp.GetValue(tmpField, null);
                        if (focused is bool b && b)
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static string ReadButtonLabel(Component root)
        {
            if (root == null) return "";
            try
            {
                TextAdapter adapter = root.GetComponentInChildren<TextAdapter>(true);
                if (adapter != null && !string.IsNullOrEmpty(adapter.Text))
                    return adapter.Text.Trim();

                Text uiText = root.GetComponentInChildren<Text>(true);
                if (uiText != null && !string.IsNullOrEmpty(uiText.text))
                    return uiText.text.Trim();

                EnsureTmpReflection();
                if (tmpTextBaseType != null && tmpTextProp != null)
                {
                    Component tmp = root.GetComponentInChildren(tmpTextBaseType, true);
                    if (tmp != null)
                    {
                        string t = tmpTextProp.GetValue(tmp, null) as string;
                        if (!string.IsNullOrEmpty(t))
                            return t.Trim();
                    }
                }
            }
            catch { }
            return "";
        }

        static bool MatchesTopBarButtonName(SfsButton btn, string label, out string token)
        {
            token = "";
            if (btn == null) return false;
            string l = label ?? "";
            string n = btn.gameObject.name ?? "";

            if (MatchesKeyword(l, n, "Map") || MatchesKeyword(l, n, "Peta")) { token = "map"; return true; }
            if (MatchesKeyword(l, n, "Save") || MatchesKeyword(l, n, "Quicksave") || MatchesKeyword(l, n, "Simpan")) { token = "save"; return true; }
            if (MatchesKeyword(l, n, "Load") || MatchesKeyword(l, n, "Quickload") || MatchesKeyword(l, n, "Muat")) { token = "load"; return true; }
            if (MatchesKeyword(l, n, "Help") || MatchesKeyword(l, n, "Tutorial") || MatchesKeyword(l, n, "Bantuan")) { token = "help"; return true; }
            return false;
        }

        static bool MatchesKeyword(string label, string objName, string kw)
        {
            return (!string.IsNullOrEmpty(label) && label.Equals(kw, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrEmpty(objName) && objName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static GameObject FindExistingMountedButtonInScenes()
        {
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene sc = SceneManager.GetSceneAt(s);
                if (!sc.isLoaded) continue;
                GameObject[] roots = sc.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    if (roots[r] == null) continue;
                    Transform[] trs = roots[r].GetComponentsInChildren<Transform>(true);
                    for (int t = 0; t < trs.Length; t++)
                    {
                        if (trs[t] != null && string.Equals(trs[t].name, MountedButtonObjectName, StringComparison.Ordinal))
                            return trs[t].gameObject;
                    }
                }
            }
            return null;
        }

        static bool IsExcludedFromTopBarScan(GameObject go)
        {
            if (go == null) return true;
            if (popoverHolder != null && go.transform.IsChildOf(popoverHolder.transform)) return true;
            if (go.GetComponentInParent<SFS.UI.Menu>() != null) return true;
            if (go.GetComponentInParent<Screen_Menu>() != null) return true;
            return false;
        }

        static void TryMountHudButtonNextToHelp()
        {
            GameObject existing = FindExistingMountedButtonInScenes();
            if (existing != null)
            {
                mountedHudButton = existing;
                mountedHudRect = existing.GetComponent<RectTransform>();
                ConfigureClonedHudButton(existing, rebindClicks: true);
                pendingClonePostInit = true;
                return;
            }

            scanButtons.Clear();
            siblingGroups.Clear();

            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene sc = SceneManager.GetSceneAt(s);
                if (!sc.isLoaded) continue;
                if (sc.name.IndexOf("Base", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                GameObject[] roots = sc.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    if (roots[r] == null || roots[r] == popoverHolder || roots[r] == hostGo)
                        continue;

                    SfsButton[] btns = roots[r].GetComponentsInChildren<SfsButton>(false);
                    for (int b = 0; b < btns.Length; b++)
                    {
                        SfsButton btn = btns[b];
                        if (btn == null || !btn.gameObject.activeInHierarchy || IsExcludedFromTopBarScan(btn.gameObject))
                            continue;
                        if (btn.transform.parent == null) continue;
                        scanButtons.Add(btn);
                    }
                }
            }

            if (scanButtons.Count == 0)
                return;

            for (int i = 0; i < scanButtons.Count; i++)
            {
                SfsButton b = scanButtons[i];
                Transform p = b.transform.parent;
                if (!siblingGroups.TryGetValue(p, out List<SfsButton> list))
                {
                    list = new List<SfsButton>(8);
                    siblingGroups[p] = list;
                }
                list.Add(b);
            }

            SfsButton helpButton = null;
            int bestScore = 0;

            foreach (var kvp in siblingGroups)
            {
                List<SfsButton> group = kvp.Value;
                if (group.Count < 3) continue;

                bool hasMap = false;
                bool hasSave = false;
                bool hasLoad = false;
                bool hasHelp = false;
                SfsButton foundHelp = null;
                SfsButton rightmost = null;
                float rightmostX = float.NegativeInfinity;

                for (int i = 0; i < group.Count; i++)
                {
                    SfsButton candidate = group[i];
                    string label = ReadButtonLabel(candidate);
                    if (MatchesTopBarButtonName(candidate, label, out string token))
                    {
                        if (token == "map") hasMap = true;
                        else if (token == "save") hasSave = true;
                        else if (token == "load") hasLoad = true;
                        else if (token == "help")
                        {
                            hasHelp = true;
                            foundHelp = candidate;
                        }
                    }

                    RectTransform rt = candidate.GetComponent<RectTransform>();
                    if (rt != null)
                    {
                        rt.GetWorldCorners(worldCorners);
                        if (worldCorners[2].x > rightmostX)
                        {
                            rightmostX = worldCorners[2].x;
                            rightmost = candidate;
                        }
                    }
                }

                int score = (hasMap ? 1 : 0) + (hasSave ? 1 : 0) + (hasLoad ? 1 : 0) + (hasHelp ? 1 : 0);
                if (score >= 3 && score > bestScore)
                {
                    bestScore = score;
                    helpButton = foundHelp ?? rightmost;
                }
            }

            if (helpButton == null)
                return;

            GameObject clone = UnityEngine.Object.Instantiate(helpButton.gameObject, helpButton.transform.parent);
            clone.name = MountedButtonObjectName;
            clone.transform.SetSiblingIndex(helpButton.transform.GetSiblingIndex() + 1);
            clone.transform.localScale = helpButton.transform.localScale;
            clone.SetActive(true);

            mountedHudButton = clone;
            mountedHudRect = clone.GetComponent<RectTransform>();

            ConfigureClonedHudButton(clone, rebindClicks: true);
            pendingClonePostInit = true;
        }

        static void ConfigureClonedHudButton(GameObject clone, bool rebindClicks)
        {
            if (clone == null) return;

            MonoBehaviour[] behaviours = clone.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                MonoBehaviour mb = behaviours[i];
                if (mb == null) continue;
                System.Type t = mb.GetType();
                string ns = t.Namespace ?? "";
                if (ns.StartsWith("SFS.Translations", StringComparison.Ordinal) ||
                    t.Name.IndexOf("Translation", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    mb.enabled = false;
                    try { UnityEngine.Object.Destroy(mb); } catch { }
                }
            }

            SfsButton[] sfsButtons = clone.GetComponentsInChildren<SfsButton>(true);
            for (int i = 0; i < sfsButtons.Length; i++)
            {
                SfsButton btn = sfsButtons[i];
                if (btn == null) continue;
                btn.skipRaycast = false;
                btn.SetEnabled(true);

                if (rebindClicks)
                {
                    btn.clickEvent = new ClickUnityEvent();
                    btn.holdEvent = new HoldUnityEvent();
                    if (btn.onClick != null) btn.onClick.Clear();
                    if (btn.onHold != null) btn.onHold.Clear();
                    if (btn.onDown != null) btn.onDown.Clear();
                    if (btn.onUp != null) btn.onUp.Clear();
                    if (btn.onRightClick != null) btn.onRightClick.Clear();
                    if (btn.onLongClick != null) btn.onLongClick.Clear();
                    btn.onClick += new Action(ToggleSliderPopover);
                }
            }

            if (rebindClicks)
            {
                UiButton[] unityButtons = clone.GetComponentsInChildren<UiButton>(true);
                for (int i = 0; i < unityButtons.Length; i++)
                {
                    if (unityButtons[i] != null)
                        unityButtons[i].onClick = new UiButton.ButtonClickedEvent();
                }
            }

            CanvasGroup cg = clone.GetComponent<CanvasGroup>();
            if (cg == null)
                cg = clone.AddComponent<CanvasGroup>();
            cg.ignoreParentGroups = true;
            cg.interactable = true;
            cg.blocksRaycasts = true;
            mountedHudCg = cg;

            ApplyButtonText(clone, "HUD");
            ApplyEyeIconToClone(clone);
        }

        static void FinalizeClonedHudButton()
        {
            if (mountedHudButton == null) return;

            ConfigureClonedHudButton(mountedHudButton, rebindClicks: false);

            Transform parent = mountedHudButton.transform.parent;
            if (parent is RectTransform parentRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
            if (parent != null && parent.parent is RectTransform grandRt)
                LayoutRebuilder.ForceRebuildLayoutImmediate(grandRt);

            if (!barWidthAdjusted && parent is RectTransform barRt && mountedHudRect != null)
            {
                barWidthAdjusted = true;
                EnsureTopBarEnclosesClonedButton(barRt);
            }

            UpdateMountedButtonVisualState();
        }

        static void EnsureTopBarEnclosesClonedButton(RectTransform barRt)
        {
            if (barRt == null || mountedHudRect == null) return;

            ContentSizeFitter fitter = barRt.GetComponent<ContentSizeFitter>();
            if (fitter != null && fitter.horizontalFit != ContentSizeFitter.FitMode.Unconstrained)
                return;

            Canvas canvas = barRt.GetComponentInParent<Canvas>();
            Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;

            RectTransform bgTarget = FindTopBarBackgroundRect(barRt);
            if (bgTarget == null) return;

            ContentSizeFitter bgFitter = bgTarget.GetComponent<ContentSizeFitter>();
            if (bgFitter != null && bgFitter.horizontalFit != ContentSizeFitter.FitMode.Unconstrained)
                return;

            LayoutRebuilder.ForceRebuildLayoutImmediate(bgTarget);
            mountedHudRect.GetWorldCorners(worldCorners);
            float btnLeftPx = RectTransformUtility.WorldToScreenPoint(cam, worldCorners[0]).x;
            float btnRightPx = RectTransformUtility.WorldToScreenPoint(cam, worldCorners[2]).x;
            float btnWidthPx = Mathf.Max(40f, btnRightPx - btnLeftPx);

            bgTarget.GetWorldCorners(worldCorners);
            float bgLeftPx = RectTransformUtility.WorldToScreenPoint(cam, worldCorners[0]).x;
            float bgRightPx = RectTransformUtility.WorldToScreenPoint(cam, worldCorners[2]).x;
            float bgScreenW = Mathf.Max(1f, bgRightPx - bgLeftPx);
            float scaleX = Mathf.Max(0.25f, bgScreenW / Mathf.Max(1f, bgTarget.rect.width));

            float overflowPx = (btnRightPx + 10f) - bgRightPx;
            if (overflowPx > 1f)
            {
                float addUnits = Mathf.Clamp(overflowPx / scaleX, 8f, (btnWidthPx / scaleX) * 1.6f);
                Vector2 sd = bgTarget.sizeDelta;
                sd.x += addUnits;
                bgTarget.sizeDelta = sd;

                if (bgTarget.pivot.x > 0.05f && Math.Abs(bgTarget.anchorMax.x - bgTarget.anchorMin.x) < 0.05f)
                {
                    Vector2 ap = bgTarget.anchoredPosition;
                    ap.x += addUnits * bgTarget.pivot.x;
                    bgTarget.anchoredPosition = ap;
                }
                LayoutRebuilder.ForceRebuildLayoutImmediate(bgTarget);
            }
        }

        static RectTransform FindTopBarBackgroundRect(RectTransform barRt)
        {
            if (barRt == null) return null;

            Image barImg = barRt.GetComponent<Image>();
            if (barImg != null && barImg.enabled)
                return barRt;

            if (barRt.parent is RectTransform parentRt)
            {
                for (int i = 0; i < parentRt.childCount; i++)
                {
                    Transform ch = parentRt.GetChild(i);
                    if (ch == null || ch == barRt) continue;
                    string n = ch.name ?? "";
                    if (ch is RectTransform chRt && ch.GetComponent<Image>() != null &&
                        (n.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         n.IndexOf("BG", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         n.IndexOf("Panel", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return chRt;
                    }
                }
                Image parentImg = parentRt.GetComponent<Image>();
                if (parentImg != null && parentImg.enabled)
                    return parentRt;
            }
            return barRt;
        }

        static void ApplyButtonText(GameObject root, string text)
        {
            if (root == null) return;

            TextAdapter[] adapters = root.GetComponentsInChildren<TextAdapter>(true);
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i] != null)
                    adapters[i].Text = text;
            }

            Text[] uiTexts = root.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < uiTexts.Length; i++)
            {
                if (uiTexts[i] != null)
                    uiTexts[i].text = text;
            }

            EnsureTmpReflection();
            if (tmpTextBaseType != null && tmpTextProp != null)
            {
                Component[] tmps = root.GetComponentsInChildren(tmpTextBaseType, true);
                for (int i = 0; i < tmps.Length; i++)
                {
                    if (tmps[i] != null)
                        tmpTextProp.SetValue(tmps[i], text, null);
                }
            }
        }

        static void ApplyEyeIconToClone(GameObject clone)
        {
            if (clone == null) return;
            Sprite eye = GetOrCreateEyeSprite();
            if (eye == null) return;

            bool assigned = false;
            EnsureButtonPcReflection();
            if (buttonPcType != null)
            {
                Component bpc = clone.GetComponentInChildren(buttonPcType, true);
                if (bpc != null)
                {
                    Image iconImg = buttonPcIconField != null ? buttonPcIconField.GetValue(bpc) as Image : null;
                    if (iconImg != null)
                    {
                        iconImg.sprite = eye;
                        iconImg.preserveAspect = true;
                        iconImg.enabled = true;
                        assigned = true;
                    }
                    Image overIconImg = buttonPcOverIconField != null ? buttonPcOverIconField.GetValue(bpc) as Image : null;
                    if (overIconImg != null)
                    {
                        overIconImg.sprite = eye;
                        overIconImg.preserveAspect = true;
                        assigned = true;
                    }
                }
            }

            if (!assigned)
            {
                Image[] imgs = clone.GetComponentsInChildren<Image>(true);
                for (int i = 0; i < imgs.Length; i++)
                {
                    Image img = imgs[i];
                    if (img == null || img.gameObject == clone) continue;
                    string n = img.gameObject.name ?? "";
                    if (n.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        n.IndexOf("Back", StringComparison.OrdinalIgnoreCase) < 0 &&
                        n.IndexOf("Border", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        img.sprite = eye;
                        img.preserveAspect = true;
                        img.enabled = true;
                    }
                }
            }
        }

        static Sprite GetOrCreateEyeSprite()
        {
            if (cachedEyeSprite != null)
                return cachedEyeSprite;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Color[] pixels = new Color[size * size];
            float half = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = (x - half) / 24.0f;
                    float ny = (y - half) / 24.0f;
                    float ax = Mathf.Abs(nx);
                    float ay = Mathf.Abs(ny);

                    float alpha = 0f;
                    if (ax <= 1.0f)
                    {
                        float archY = 0.56f * (1.0f - nx * nx);
                        float distEdge = Mathf.Abs(ay - archY);
                        float edgeAlpha = Mathf.Clamp01(1.0f - (distEdge - 0.075f) / 0.055f);
                        alpha = Mathf.Max(alpha, edgeAlpha);
                    }

                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float irisDist = Mathf.Abs(r - 0.30f);
                    float irisAlpha = Mathf.Clamp01(1.0f - (irisDist - 0.055f) / 0.05f);
                    alpha = Mathf.Max(alpha, irisAlpha);

                    float pupilAlpha = Mathf.Clamp01(1.0f - (r - 0.13f) / 0.05f);
                    alpha = Mathf.Max(alpha, pupilAlpha);

                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply();
            cachedEyeSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            return cachedEyeSprite;
        }

        static bool IsProtectedNode(GameObject go)
        {
            if (go == null) return true;
            if (go == mountedHudButton || go == popoverHolder || go == hostGo)
                return true;
            if (go.GetComponent<SFS.UI.Menu>() != null) return true;
            if (go.GetComponent<Screen_Menu>() != null) return true;
            if (go.GetComponent<LoadingScreen>() != null) return true;

            string n = go.name ?? "";
            return n.IndexOf("Pause", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Cheat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("LoadMenu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("SaveMenu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("OptionsMenu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("ReadMenu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("TextInput", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("LoadingScreen", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Confirm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Dialog", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool HasProtectedDescendant(Transform root)
        {
            if (root == null) return false;
            if (mountedHudButton != null && mountedHudButton.transform.IsChildOf(root)) return true;
            if (popoverHolder != null && popoverHolder.transform.IsChildOf(root)) return true;
            if (root.GetComponentInChildren<SFS.UI.Menu>(true) != null) return true;
            if (root.GetComponentInChildren<Screen_Menu>(true) != null) return true;
            if (root.GetComponentInChildren<LoadingScreen>(true) != null) return true;

            Transform[] trs = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < trs.Length; i++)
            {
                if (trs[i] != null && IsProtectedNode(trs[i].gameObject))
                    return true;
            }
            return false;
        }

        static void ApplyOpacityToDirectImage(GameObject go, float stageAlpha)
        {
            if (go == null) return;
            Image img = go.GetComponent<Image>();
            if (img == null) return;

            int id = img.GetInstanceID();
            if (!savedBarImages.TryGetValue(id, out SavedBarImageState st))
            {
                st = new SavedBarImageState { Img = img, Alpha = img.color.a };
                savedBarImages[id] = st;
            }

            Color c = img.color;
            c.a = st.Alpha * stageAlpha;
            img.color = c;
        }

        static void ApplyOpacityToLeaf(GameObject go, int stage)
        {
            if (go == null || IsProtectedNode(go))
                return;

            int id = go.GetInstanceID();
            CanvasGroup cg = go.GetComponent<CanvasGroup>();
            bool added = false;
            if (cg == null)
            {
                cg = go.AddComponent<CanvasGroup>();
                added = true;
            }

            if (!savedCanvasGroups.TryGetValue(id, out SavedCanvasGroupState st))
            {
                st = new SavedCanvasGroupState
                {
                    Group = cg,
                    Alpha = added ? 1f : cg.alpha,
                    Interactable = added ? true : cg.interactable,
                    BlocksRaycasts = added ? true : cg.blocksRaycasts,
                    WasAdded = added
                };
                savedCanvasGroups[id] = st;
            }

            if (stage == StageHidden)
            {
                cg.alpha = 0f;
                cg.interactable = false;
                cg.blocksRaycasts = false;

                SfsButton[] btns = go.GetComponentsInChildren<SfsButton>(true);
                for (int i = 0; i < btns.Length; i++)
                {
                    SfsButton btn = btns[i];
                    if (btn == null) continue;
                    if (mountedHudButton != null && btn.transform.IsChildOf(mountedHudButton.transform)) continue;
                    if (popoverHolder != null && btn.transform.IsChildOf(popoverHolder.transform)) continue;

                    int bid = btn.GetInstanceID();
                    if (!savedSkippedButtons.ContainsKey(bid))
                    {
                        savedSkippedButtons[bid] = new SavedButtonSkipState
                        {
                            Button = btn,
                            SkipRaycast = btn.skipRaycast
                        };
                    }
                    btn.skipRaycast = true;
                }
            }
            else if (stage == StageDimmed)
            {
                cg.alpha = st.Alpha * 0.35f;
                cg.interactable = st.Interactable;
                cg.blocksRaycasts = st.BlocksRaycasts;

                SfsButton[] btns = go.GetComponentsInChildren<SfsButton>(true);
                for (int i = 0; i < btns.Length; i++)
                {
                    SfsButton btn = btns[i];
                    if (btn == null) continue;
                    int bid = btn.GetInstanceID();
                    if (savedSkippedButtons.TryGetValue(bid, out SavedButtonSkipState bSt))
                    {
                        btn.skipRaycast = bSt.SkipRaycast;
                        savedSkippedButtons.Remove(bid);
                    }
                }
            }
        }

        static void ApplyOpacityToHierarchy(GameObject go, int stage)
        {
            if (go == null || IsProtectedNode(go))
                return;

            if (HasProtectedDescendant(go.transform))
            {
                if (mountedHudButton != null &&
                    (go.transform == mountedHudButton.transform.parent ||
                     (mountedHudButton.transform.parent != null && go.transform == mountedHudButton.transform.parent.parent)))
                {
                    ApplyOpacityToDirectImage(go, GetStageAlpha(stage));
                }

                for (int i = 0; i < go.transform.childCount; i++)
                {
                    Transform child = go.transform.GetChild(i);
                    if (child != null)
                        ApplyOpacityToHierarchy(child.gameObject, stage);
                }
                return;
            }

            if (go.GetComponentInChildren<Canvas>(true) != null ||
                go.GetComponentInChildren<CanvasRenderer>(true) != null)
            {
                ApplyOpacityToLeaf(go, stage);
            }
        }

        static void ApplyOpacityToActiveHud(int stage)
        {
            float stageAlpha = GetStageAlpha(stage);
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene sc = SceneManager.GetSceneAt(s);
                if (!sc.isLoaded) continue;
                bool isBaseMenuScene = sc.name.IndexOf("Base", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       sc.name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0;

                GameObject[] roots = sc.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    GameObject root = roots[i];
                    if (root == null || IsProtectedNode(root))
                        continue;

                    if (isBaseMenuScene)
                    {
                        if (root.name.IndexOf("SFSFlightProgram", StringComparison.OrdinalIgnoreCase) >= 0)
                            ApplyOpacityToHierarchy(root, stage);
                        continue;
                    }

                    if (root.GetComponentInChildren<Canvas>(true) != null ||
                        root.GetComponent<Canvas>() != null)
                    {
                        ApplyOpacityToHierarchy(root, stage);
                    }
                }
            }

            if (MsgDrawer.main != null && MsgDrawer.main.gameObject != null &&
                !IsProtectedNode(MsgDrawer.main.gameObject) &&
                !HasProtectedDescendant(MsgDrawer.main.transform) &&
                MsgDrawer.main.GetComponentInParent<SFS.UI.Menu>() == null &&
                MsgDrawer.main.GetComponentInParent<Screen_Menu>() == null)
            {
                ApplyOpacityToLeaf(MsgDrawer.main.gameObject, stage);
            }

            foreach (var kvp in savedBarImages)
            {
                if (kvp.Value.Img != null)
                {
                    Color c = kvp.Value.Img.color;
                    c.a = kvp.Value.Alpha * stageAlpha;
                    kvp.Value.Img.color = c;
                }
            }

            PruneStaleDictionaries();
        }

        static void PruneStaleDictionaries()
        {
            staleKeys.Clear();
            foreach (var kvp in savedCanvasGroups)
            {
                if (kvp.Value.Group == null) staleKeys.Add(kvp.Key);
            }
            for (int i = 0; i < staleKeys.Count; i++)
                savedCanvasGroups.Remove(staleKeys[i]);

            staleKeys.Clear();
            foreach (var kvp in savedBarImages)
            {
                if (kvp.Value.Img == null) staleKeys.Add(kvp.Key);
            }
            for (int i = 0; i < staleKeys.Count; i++)
                savedBarImages.Remove(staleKeys[i]);

            staleKeys.Clear();
            foreach (var kvp in savedSkippedButtons)
            {
                if (kvp.Value.Button == null) staleKeys.Add(kvp.Key);
            }
            for (int i = 0; i < staleKeys.Count; i++)
                savedSkippedButtons.Remove(staleKeys[i]);
        }

        static void RestoreAllOpacityAndRaycasts()
        {
            foreach (var kvp in savedCanvasGroups)
            {
                SavedCanvasGroupState st = kvp.Value;
                if (st.Group == null) continue;
                try
                {
                    if (st.WasAdded)
                    {
                        UnityEngine.Object.Destroy(st.Group);
                    }
                    else
                    {
                        st.Group.alpha = st.Alpha;
                        st.Group.interactable = st.Interactable;
                        st.Group.blocksRaycasts = st.BlocksRaycasts;
                    }
                }
                catch { }
            }
            savedCanvasGroups.Clear();

            foreach (var kvp in savedBarImages)
            {
                SavedBarImageState st = kvp.Value;
                if (st.Img == null) continue;
                try
                {
                    Color c = st.Img.color;
                    c.a = st.Alpha;
                    st.Img.color = c;
                }
                catch { }
            }
            savedBarImages.Clear();

            foreach (var kvp in savedSkippedButtons)
            {
                SavedButtonSkipState st = kvp.Value;
                if (st.Button == null) continue;
                try { st.Button.skipRaycast = st.SkipRaycast; }
                catch { }
            }
            savedSkippedButtons.Clear();
        }
    }
}
