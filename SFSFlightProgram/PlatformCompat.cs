using System;
using System.Reflection;
using HarmonyLib;
using SFS.UI.ModGUI;
using UnityEngine;
using UnityEngine.UI;

namespace SFSFlightProgram
{
    public static class PlatformCompat
    {
        public static bool ForceMobileLayout = false;

        public static bool IsMobile => Application.isMobilePlatform || ForceMobileLayout;
        public static bool IsAndroid => Application.platform == RuntimePlatform.Android;

        public static float GetUiScaleFactor(float designWidth, float designHeight, bool reserveBottomControls = true)
        {
            if (!IsMobile)
                return 1f;

            float sw = Mathf.Max(320f, Screen.width);
            float sh = Mathf.Max(240f, Screen.height);
            float horizMarginFrac = 0.04f;
            float topMarginFrac = 0.04f;
            float bottomMarginFrac = reserveBottomControls ? 0.16f : 0.05f;

            float availW = sw * (1f - 2f * horizMarginFrac);
            float availH = sh * (1f - topMarginFrac - bottomMarginFrac);

            float scaleW = designWidth > 1f ? availW / designWidth : 1f;
            float scaleH = designHeight > 1f ? availH / designHeight : 1f;
            return Mathf.Clamp(Mathf.Min(scaleW, scaleH, 1f), 0.35f, 1f);
        }

        public static void ApplyMobileWindowLayout(
            GameObject holder,
            Window win,
            float designWidth,
            float designHeight,
            bool dockTopRight = false,
            bool reserveBottomControls = true)
        {
            if (!IsMobile || holder == null || win == null)
                return;

            try
            {
                RectTransform winRect = ((Transform)win).GetComponent<RectTransform>();
                if (winRect == null)
                    return;

                float canvasW = Mathf.Max(320f, Screen.width);
                float canvasH = Mathf.Max(240f, Screen.height);

                Canvas rootCanvas = holder.GetComponentInParent<Canvas>();
                if (rootCanvas != null)
                {
                    RectTransform canvasRect = rootCanvas.GetComponent<RectTransform>();
                    if (canvasRect != null && canvasRect.rect.width > 100f && canvasRect.rect.height > 100f)
                    {
                        canvasW = canvasRect.rect.width;
                        canvasH = canvasRect.rect.height;
                    }
                    else if (rootCanvas.scaleFactor > 0.01f)
                    {
                        canvasW = Screen.width / rootCanvas.scaleFactor;
                        canvasH = Screen.height / rootCanvas.scaleFactor;
                    }
                }

                float sideMargin = canvasW * 0.03f;
                float topMargin = canvasH * 0.04f;
                float bottomMargin = canvasH * (reserveBottomControls ? 0.16f : 0.04f);

                float availW = Mathf.Max(240f, canvasW - 2f * sideMargin);
                float availH = Mathf.Max(200f, canvasH - topMargin - bottomMargin);

                float scaleX = designWidth > 1f ? availW / designWidth : 1f;
                float scaleY = designHeight > 1f ? availH / designHeight : 1f;
                float scale = Mathf.Clamp(Mathf.Min(scaleX, scaleY, 1f), 0.35f, 1f);

                winRect.localScale = new Vector3(scale, scale, 1f);

                float scaledW = Mathf.Max(1f, designWidth) * scale;
                float scaledH = Mathf.Max(1f, designHeight) * scale;

                float minX = -canvasW * 0.5f + sideMargin + scaledW * 0.5f;
                float maxX = canvasW * 0.5f - sideMargin - scaledW * 0.5f;
                float minY = -canvasH * 0.5f + bottomMargin + scaledH * 0.5f;
                float maxY = canvasH * 0.5f - topMargin - scaledH * 0.5f;

                Vector2 pos = winRect.anchoredPosition;
                if (designWidth >= 700f)
                {
                    pos.x = 0f;
                    pos.y = reserveBottomControls ? Mathf.Max(0f, (bottomMargin - topMargin) * 0.5f) : 0f;
                }
                else if (dockTopRight)
                {
                    pos.x = maxX;
                    pos.y = maxY;
                }

                if (minX <= maxX)
                    pos.x = Mathf.Clamp(pos.x, minX, maxX);
                else
                    pos.x = 0f;

                if (minY <= maxY)
                    pos.y = Mathf.Clamp(pos.y, minY, maxY);
                else
                    pos.y = (minY + maxY) * 0.5f;

                winRect.anchoredPosition = pos;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram][Compat] ApplyMobileWindowLayout skipped: {ex.Message}");
            }
        }

        public static bool HasHarmonyPatchAttribute(System.Type type)
        {
            if (type == null) return false;
            try
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0)
                    return true;

                MethodInfo[] methods = type.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Static | BindingFlags.Instance |
                    BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    if (methods[i].GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        public static int ApplyHarmonyPatchesSafely(Harmony harmony, Action<Harmony> extraFinalizers = null)
        {
            if (harmony == null) return 0;

            int okCount = 0;
            int skipCount = 0;

            System.Type[] allTypes = AccessTools.GetTypesFromAssembly(Assembly.GetExecutingAssembly());
            for (int i = 0; i < allTypes.Length; i++)
            {
                System.Type type = allTypes[i];
                if (!HasHarmonyPatchAttribute(type))
                    continue;

                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                    okCount++;
                    Debug.Log($"[SFSFlightProgram][Compat] Patch OK: {type.Name}");
                }
                catch (Exception patchEx)
                {
                    skipCount++;
                    Debug.LogWarning($"[SFSFlightProgram][Compat] Patch SKIPPED on this platform: {type.Name} -> {patchEx.Message}");
                }
            }

            if (extraFinalizers != null)
            {
                try
                {
                    extraFinalizers(harmony);
                }
                catch (Exception finEx)
                {
                    skipCount++;
                    Debug.LogWarning($"[SFSFlightProgram][Compat] Compatibility finalizers skipped: {finEx.Message}");
                }
            }

            Debug.Log($"[SFSFlightProgram][Compat] Harmony startup complete: patched={okCount}, skipped={skipCount}");
            return okCount;
        }
    }
}

