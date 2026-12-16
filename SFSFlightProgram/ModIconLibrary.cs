using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SFS.UI;
using UnityEngine;
using UnityEngine.UI;
using ModButton = SFS.UI.ModGUI.Button;
using ModLabel = SFS.UI.ModGUI.Label;

namespace SFSFlightProgram
{
    public enum ModIconId
    {
        Monitor,
        Play,
        Pause,
        Stop,
        Fts,
        LandingTarget,
        Booster,
        Starship,
        Docking,
        Camera,
        Track,
        Interplanetary,
        VesselSwitch,
        ChevronDown,
        ChevronUp,
        Refresh,
        Close,
        Eye,
        Queue,
        ReleaseClamp,
        ArrowRight,
        Clock,
        Transfer,
        Orbit,
        Bellyflop,
        Catch,
        Throttle,
        Pitch,
        StageSep,
        Rcs,
        Fuel,
        Altitude,
        Plus,
        DragHandle,
        ChevronLeft,
        ChevronRight,
        SmoothPitch,
        Logic,
        SaveLoad,
        Undo,
        Trash,
        Link,
        Minimize,
        Language
    }

    public static class ModIconLibrary
    {
        const int TexSize = 64;
        const float HalfTex = (TexSize - 1) * 0.5f;
        const float AntiAliasPx = 1.15f;
        const string InlineArrowSpriteName = "arrow_right";

        static readonly Dictionary<ModIconId, Sprite> cachedSprites = new Dictionary<ModIconId, Sprite>();
        static UnityEngine.Object cachedInlineSpriteAsset;
        static bool inlineSpriteInitAttempted;
        static bool inlineSpriteInitFailed;

        static bool tmpReflectionInit;
        static System.Type tmpTextBaseType;
        static PropertyInfo tmpMarginProp;
        static PropertyInfo tmpEnableAutoSizingProp;
        static PropertyInfo tmpFontSizeMinProp;
        static PropertyInfo tmpFontSizeMaxProp;
        static PropertyInfo tmpFontSizeProp;
        static PropertyInfo tmpAlignmentProp;
        static PropertyInfo tmpEnableWordWrappingProp;
        static PropertyInfo tmpTextWrappingModeProp;
        static PropertyInfo tmpSpriteAssetProp;
        static PropertyInfo tmpFontProp;
        static PropertyInfo tmpRichTextProp;
        static MethodInfo tmpForceMeshUpdateMethod;
        static MethodInfo tmpFontHasCharMethod;

        static System.Type tmpSpriteAssetType;
        static System.Type tmpSpriteGlyphType;
        static System.Type tmpSpriteCharacterType;
        static System.Type tmpTextUtilitiesType;
        static System.Type glyphMetricsType;
        static System.Type glyphRectType;
        static ConstructorInfo glyphMetricsCtor;
        static ConstructorInfo glyphRectCtor;
        static ConstructorInfo spriteGlyphCtor;
        static ConstructorInfo spriteCharacterCtor;
        static MethodInfo tmpSimpleHashCodeMethod;
        static FieldInfo spriteAssetSheetField;
        static FieldInfo spriteAssetFallbackField;
        static PropertyInfo spriteAssetVersionProp;
        static PropertyInfo spriteAssetHashCodeProp;
        static PropertyInfo spriteAssetMaterialProp;
        static PropertyInfo spriteAssetMaterialHashCodeProp;
        static PropertyInfo spriteAssetGlyphTableProp;
        static PropertyInfo spriteAssetCharTableProp;
        static MethodInfo spriteAssetUpdateLookupMethod;
        static MethodInfo spriteAssetGetIndexByNameMethod;
        static PropertyInfo spriteCharNameProp;
        static PropertyInfo spriteCharScaleProp;

        public static Sprite GetIcon(ModIconId id)
        {
            if (cachedSprites.TryGetValue(id, out Sprite existing) && existing != null)
                return existing;

            Sprite created = BuildIconSprite(id);
            cachedSprites[id] = created;
            return created;
        }

        public static void SetIcon(Image iconImg, ModIconId iconId, Color? color = null)
        {
            if (iconImg == null) return;
            Sprite sp = GetIcon(iconId);
            if (iconImg.sprite != sp)
                iconImg.sprite = sp;
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;
            if (color.HasValue)
                iconImg.color = color.Value;
        }

        static Transform FindIconTransform(Transform root)
        {
            if (root == null) return null;
            return root.Find("ModIconContent/ModIcon") ?? root.Find("ModIcon");
        }

        public static void SetAttachedIconColor(ModButton btn, Color color)
        {
            if (btn == null) return;
            Transform tr = (Transform)btn;
            if (tr == null) return;
            Transform iconTr = FindIconTransform(tr);
            if (iconTr == null) return;
            Image img = iconTr.GetComponent<Image>();
            if (img != null)
                img.color = color;
        }

        public static Image AttachIconToButton(
            ModButton btn,
            ModIconId iconId,
            float iconSize = 15f,
            float leftPad = 7f,
            float gap = 4f,
            float rightPad = 5f,
            bool iconOnly = false,
            Color? tint = null,
            float autoSizeMin = 9.5f,
            float autoSizeMax = 13.5f)
        {
            if (btn == null) return null;
            Transform tr = (Transform)btn;
            if (tr == null) return null;

            Transform contentTr = tr.Find("ModIconContent");
            Transform iconTr = FindIconTransform(tr);
            GameObject iconGo;
            Image iconImg;
            if (iconTr == null)
            {
                iconGo = new GameObject("ModIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(tr, false);
                iconTr = iconGo.transform;
                iconImg = iconGo.GetComponent<Image>();
            }
            else
            {
                iconGo = iconTr.gameObject;
                iconImg = iconGo.GetComponent<Image>() ?? iconGo.AddComponent<Image>();
            }

            iconImg.sprite = GetIcon(iconId);
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;
            iconImg.color = tint ?? btn.TextColor;

            Transform textTr = (contentTr != null ? contentTr.Find("Text") : null) ?? tr.Find("Text");
            if (textTr == null)
            {
                TextAdapter ta = tr.GetComponentInChildren<TextAdapter>(true);
                if (ta != null && ta.transform != tr)
                    textTr = ta.transform;
            }
            if (textTr == null)
            {
                EnsureTmpReflection();
                if (tmpTextBaseType != null)
                {
                    Component tmp = tr.GetComponentInChildren(tmpTextBaseType, true);
                    if (tmp != null && tmp.transform != tr)
                        textTr = tmp.transform;
                }
            }

            if (iconOnly)
            {
                if (iconTr.parent != tr)
                    iconTr.SetParent(tr, false);

                LayoutElement le = iconGo.GetComponent<LayoutElement>() ?? iconGo.AddComponent<LayoutElement>();
                le.ignoreLayout = true;

                RectTransform iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.anchorMin = new Vector2(0.5f, 0.5f);
                iconRt.anchorMax = new Vector2(0.5f, 0.5f);
                iconRt.pivot = new Vector2(0.5f, 0.5f);
                iconRt.anchoredPosition = Vector2.zero;
                iconRt.sizeDelta = new Vector2(iconSize, iconSize);
                iconTr.SetAsLastSibling();

                ConfigureButtonTextViaReflection(tr.gameObject, 0f, autoSizeMin, autoSizeMax, false);
                return iconImg;
            }

            if (textTr != null && textTr != tr)
            {
                RectTransform btnRt = tr as RectTransform ?? tr.GetComponent<RectTransform>();
                float btnHeight = 38f;
                if (btnRt != null)
                {
                    if (btnRt.sizeDelta.y > 1f) btnHeight = btnRt.sizeDelta.y;
                    else if (btnRt.rect.height > 1f) btnHeight = btnRt.rect.height;
                }

                GameObject contentGo;
                if (contentTr == null)
                {
                    contentGo = new GameObject("ModIconContent", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                    contentGo.transform.SetParent(tr, false);
                    contentTr = contentGo.transform;
                }
                else
                {
                    contentGo = contentTr.gameObject;
                }
                contentTr.SetAsLastSibling();

                LayoutElement contentLe = contentGo.GetComponent<LayoutElement>() ?? contentGo.AddComponent<LayoutElement>();
                contentLe.ignoreLayout = true;

                RectTransform contentRt = contentGo.GetComponent<RectTransform>();
                contentRt.anchorMin = Vector2.zero;
                contentRt.anchorMax = Vector2.one;
                contentRt.pivot = new Vector2(0.5f, 0.5f);
                contentRt.offsetMin = new Vector2(leftPad, 2f);
                contentRt.offsetMax = new Vector2(-rightPad, -2f);

                HorizontalLayoutGroup hlg = contentGo.GetComponent<HorizontalLayoutGroup>() ?? contentGo.AddComponent<HorizontalLayoutGroup>();
                hlg.childAlignment = TextAnchor.MiddleCenter;
                hlg.spacing = gap;
                hlg.padding = new RectOffset(0, 0, 0, 0);
                hlg.childControlWidth = true;
                hlg.childControlHeight = false;
                hlg.childForceExpandWidth = false;
                hlg.childForceExpandHeight = false;

                if (iconTr.parent != contentTr)
                    iconTr.SetParent(contentTr, false);
                iconTr.SetSiblingIndex(0);

                LayoutElement iconLe = iconGo.GetComponent<LayoutElement>() ?? iconGo.AddComponent<LayoutElement>();
                iconLe.ignoreLayout = false;
                iconLe.minWidth = iconSize;
                iconLe.preferredWidth = iconSize;
                iconLe.flexibleWidth = 0f;
                iconLe.minHeight = iconSize;
                iconLe.preferredHeight = iconSize;
                iconLe.flexibleHeight = 0f;

                RectTransform iconRt = iconGo.GetComponent<RectTransform>();
                iconRt.anchorMin = new Vector2(0.5f, 0.5f);
                iconRt.anchorMax = new Vector2(0.5f, 0.5f);
                iconRt.pivot = new Vector2(0.5f, 0.5f);
                iconRt.sizeDelta = new Vector2(iconSize, iconSize);
                iconRt.anchoredPosition = Vector2.zero;

                if (textTr.parent != contentTr)
                    textTr.SetParent(contentTr, false);
                textTr.SetSiblingIndex(1);

                LayoutElement textLe = textTr.GetComponent<LayoutElement>();
                if (textLe != null)
                {
                    textLe.ignoreLayout = false;
                    textLe.minWidth = -1f;
                    textLe.preferredWidth = -1f;
                    textLe.flexibleWidth = 0f;
                }

                RectTransform textRt = textTr.GetComponent<RectTransform>();
                if (textRt != null)
                {
                    textRt.anchorMin = new Vector2(0.5f, 0.5f);
                    textRt.anchorMax = new Vector2(0.5f, 0.5f);
                    textRt.pivot = new Vector2(0.5f, 0.5f);
                    textRt.sizeDelta = new Vector2(40f, Mathf.Max(18f, btnHeight - 4f));
                    textRt.anchoredPosition = Vector2.zero;
                }

                ConfigureButtonTextViaReflection(textTr.gameObject, 0f, autoSizeMin, autoSizeMax, true);
                LayoutRebuilder.MarkLayoutForRebuild(contentRt);
                return iconImg;
            }

            LayoutElement fallbackLe = iconGo.GetComponent<LayoutElement>() ?? iconGo.AddComponent<LayoutElement>();
            fallbackLe.ignoreLayout = true;

            RectTransform fallbackRt = iconGo.GetComponent<RectTransform>();
            fallbackRt.anchorMin = new Vector2(0f, 0.5f);
            fallbackRt.anchorMax = new Vector2(0f, 0.5f);
            fallbackRt.pivot = new Vector2(0f, 0.5f);
            fallbackRt.anchoredPosition = new Vector2(leftPad, 0f);
            fallbackRt.sizeDelta = new Vector2(iconSize, iconSize);
            iconTr.SetAsLastSibling();

            ConfigureButtonTextViaReflection(tr.gameObject, leftPad + iconSize + gap, autoSizeMin, autoSizeMax, false);
            return iconImg;
        }

        public static Image AttachIconToLabel(
            ModLabel lbl,
            ModIconId iconId,
            float iconSize = 14f,
            float leftPad = 0f,
            float gap = 6f,
            Color? tint = null)
        {
            if (lbl == null) return null;
            Transform tr = (Transform)lbl;
            if (tr == null) return null;

            Transform iconTr = tr.Find("ModIcon");
            GameObject iconGo;
            Image iconImg;
            if (iconTr == null)
            {
                iconGo = new GameObject("ModIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(tr, false);
                iconTr = iconGo.transform;
                iconImg = iconGo.GetComponent<Image>();
            }
            else
            {
                iconGo = iconTr.gameObject;
                iconImg = iconGo.GetComponent<Image>() ?? iconGo.AddComponent<Image>();
            }

            LayoutElement le = iconGo.GetComponent<LayoutElement>() ?? iconGo.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            iconImg.sprite = GetIcon(iconId);
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;
            iconImg.color = tint ?? lbl.Color;

            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0f, 0.5f);
            iconRt.anchorMax = new Vector2(0f, 0.5f);
            iconRt.pivot = new Vector2(0f, 0.5f);
            iconRt.anchoredPosition = new Vector2(leftPad, 0f);
            iconRt.sizeDelta = new Vector2(iconSize, iconSize);
            iconTr.SetAsLastSibling();

            SetTmpLeftMargin(tr.gameObject, leftPad + iconSize + gap);
            return iconImg;
        }

        public static Image AttachLeftIconToButton(
            ModButton btn,
            ModIconId iconId,
            float iconSize = 18f,
            float leftPad = 8f,
            float gap = 6f,
            float rightPad = 8f,
            Color? tint = null,
            float autoSizeMin = 9.5f,
            float autoSizeMax = 13.5f)
        {
            if (btn == null) return null;
            Transform tr = (Transform)btn;
            if (tr == null) return null;

            Transform iconTr = tr.Find("ModIcon");
            GameObject iconGo;
            Image iconImg;
            if (iconTr == null)
            {
                iconGo = new GameObject("ModIcon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                iconGo.transform.SetParent(tr, false);
                iconTr = iconGo.transform;
                iconImg = iconGo.GetComponent<Image>();
            }
            else
            {
                iconGo = iconTr.gameObject;
                iconImg = iconGo.GetComponent<Image>() ?? iconGo.AddComponent<Image>();
            }

            LayoutElement le = iconGo.GetComponent<LayoutElement>() ?? iconGo.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            iconImg.sprite = GetIcon(iconId);
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;
            iconImg.color = tint ?? btn.TextColor;

            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0f, 0.5f);
            iconRt.anchorMax = new Vector2(0f, 0.5f);
            iconRt.pivot = new Vector2(0f, 0.5f);
            iconRt.anchoredPosition = new Vector2(leftPad, 0f);
            iconRt.sizeDelta = new Vector2(iconSize, iconSize);
            iconTr.SetAsLastSibling();

            ConfigureLeftIconButtonText(tr.gameObject, leftPad + iconSize + gap, rightPad, autoSizeMin, autoSizeMax);
            return iconImg;
        }

        public static void SetLabelIconVisible(ModLabel lbl, Image iconImg, bool visible, float visibleLeftMargin)
        {
            if (iconImg != null && iconImg.enabled != visible)
                iconImg.enabled = visible;
            if (lbl == null) return;
            Transform tr = (Transform)lbl;
            if (tr == null) return;
            SetTmpLeftMargin(tr.gameObject, visible ? visibleLeftMargin : 0f);
        }

        public static string FormatRichTextIcons(string text, ModLabel label)
        {
            Transform tr = label != null ? (Transform)label : null;
            return FormatRichTextIcons(text, tr != null ? tr.gameObject : null);
        }

        public static string FormatRichTextIcons(string text, ModButton btn)
        {
            Transform tr = btn != null ? (Transform)btn : null;
            return FormatRichTextIcons(text, tr != null ? tr.gameObject : null);
        }

        public static string FormatRichTextIcons(string text, GameObject root)
        {
            EnsureTmpReflection();
            Component tmp = (root != null && tmpTextBaseType != null)
                ? root.GetComponentInChildren(tmpTextBaseType, true)
                : null;
            return FormatRichTextIcons(text, tmp);
        }

        public static string FormatRichTextIcons(string text, Component targetTmp = null)
        {
            EnsureTmpReflection();
            bool spriteReady = targetTmp != null && AttachInlineSpriteAsset(targetTmp);
            if (string.IsNullOrEmpty(text))
                return text ?? "";

            string result = text;
            if (result.IndexOf("->", StringComparison.Ordinal) >= 0)
            {
                if (spriteReady)
                    result = ReplaceAsciiArrows(result, $"<sprite name=\"{InlineArrowSpriteName}\" tint=1>");
                else if (targetTmp != null && HasFontCharacter(targetTmp, '\u2192'))
                    result = ReplaceAsciiArrows(result, "\u2192");
            }

            if (targetTmp != null)
            {
                if (result.IndexOf("<=", StringComparison.Ordinal) >= 0 && HasFontCharacter(targetTmp, '\u2264'))
                    result = result.Replace("<=", "\u2264");
                if (result.IndexOf(">=", StringComparison.Ordinal) >= 0 && HasFontCharacter(targetTmp, '\u2265'))
                    result = result.Replace(">=", "\u2265");
            }

            return result;
        }

        static string ReplaceAsciiArrows(string text, string replacementToken)
        {
            int idx = text.IndexOf("->", StringComparison.Ordinal);
            if (idx < 0) return text;

            var sb = new System.Text.StringBuilder(text.Length + 32);
            int cursor = 0;
            while (idx >= 0)
            {
                int leftEnd = idx;
                while (leftEnd > cursor && text[leftEnd - 1] == ' ')
                    leftEnd--;

                sb.Append(text, cursor, leftEnd - cursor);
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    sb.Append(' ');
                sb.Append(replacementToken);

                int rightStart = idx + 2;
                while (rightStart < text.Length && text[rightStart] == ' ')
                    rightStart++;
                if (rightStart < text.Length)
                    sb.Append(' ');

                cursor = rightStart;
                idx = text.IndexOf("->", cursor, StringComparison.Ordinal);
            }

            if (cursor < text.Length)
                sb.Append(text, cursor, text.Length - cursor);
            return sb.ToString();
        }

        public static ModIconId InferCategoryIconFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return ModIconId.Monitor;
            string s = text.Trim();
            if (s.IndexOf("Bellyflop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("[LAND-BF]", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Bellyflop;
            if (s.IndexOf("Transfer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Capture Orbit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Wait Window", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("[TRANSFER]", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Transfer;
            if (s.IndexOf("Catch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Mechazilla", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Catch;
            if (s.IndexOf("Auto Land", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Landing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("[LAND]", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.LandingTarget;
            if (s.IndexOf("Dock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Rendezvous", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Undock", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Docking;
            if (s.IndexOf("Throttle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Mesin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Engine", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Throttle;
            if (s.IndexOf("Pitch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Prograde", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Retrograde", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Unlock Steering", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Unlock (Manual)", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Pitch;
            if (s.IndexOf("RCS", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Rcs;
            if (s.IndexOf("Fuel", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Fuel;
            if (s.IndexOf("Wait Alt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("When Alt", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Altitude;
            if (s.IndexOf("Orbit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Apoapsis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Periapsis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Ap ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Pe ", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Orbit;
            if (s.IndexOf("Stage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Separation", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Separated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Terpisah", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Activate ", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.StageSep;
            if (s.StartsWith("Wait ", StringComparison.OrdinalIgnoreCase) ||
                s.IndexOf(" sec", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf(" detik", StringComparison.OrdinalIgnoreCase) >= 0)
                return ModIconId.Clock;
            return ModIconId.Play;
        }

        public static UnityEngine.Object GetInlineSpriteAsset()
        {
            if (cachedInlineSpriteAsset != null)
                return cachedInlineSpriteAsset;
            if (inlineSpriteInitAttempted && inlineSpriteInitFailed)
                return null;

            inlineSpriteInitAttempted = true;
            EnsureTmpReflection();

            if (tmpSpriteAssetType == null || tmpSpriteGlyphType == null || tmpSpriteCharacterType == null ||
                glyphMetricsCtor == null || glyphRectCtor == null || spriteGlyphCtor == null || spriteCharacterCtor == null ||
                spriteAssetSheetField == null || spriteAssetMaterialProp == null ||
                spriteAssetGlyphTableProp == null || spriteAssetCharTableProp == null ||
                spriteAssetUpdateLookupMethod == null)
            {
                inlineSpriteInitFailed = true;
                return null;
            }

            try
            {
                Texture2D atlasTex = BuildIconTexture(ModIconId.ArrowRight, makeNoLongerReadable: false);
                atlasTex.name = "ModInlineIconsAtlas";

                UnityEngine.Object assetObj = ScriptableObject.CreateInstance(tmpSpriteAssetType);
                if (assetObj == null)
                {
                    inlineSpriteInitFailed = true;
                    return null;
                }

                assetObj.name = "ModInlineIcons";
                assetObj.hideFlags = HideFlags.HideAndDontSave;

                if (spriteAssetVersionProp != null)
                    spriteAssetVersionProp.SetValue(assetObj, "1.1.0", null);
                if (spriteAssetHashCodeProp != null)
                    spriteAssetHashCodeProp.SetValue(assetObj, ComputeTmpHash(assetObj.name), null);

                spriteAssetSheetField.SetValue(assetObj, atlasTex);

                Shader spriteShader = Shader.Find("TextMeshPro/Sprite") ?? Shader.Find("UI/Default") ?? Shader.Find("Sprites/Default");
                if (spriteShader != null)
                {
                    Material mat = new Material(spriteShader);
                    mat.name = "ModInlineIcons Material";
                    mat.hideFlags = HideFlags.HideAndDontSave;
                    mat.mainTexture = atlasTex;
                    if (mat.HasProperty("_MainTex"))
                        mat.SetTexture("_MainTex", atlasTex);
                    spriteAssetMaterialProp.SetValue(assetObj, mat, null);
                    if (spriteAssetMaterialHashCodeProp != null)
                        spriteAssetMaterialHashCodeProp.SetValue(assetObj, ComputeTmpHash(mat.name), null);
                }

                object rectObj = glyphRectCtor.Invoke(new object[] { 0, 0, TexSize, TexSize });
                object metricsObj = glyphMetricsCtor.Invoke(new object[] { (float)TexSize, (float)TexSize, 2f, 48f, 68f });
                object glyphObj = spriteGlyphCtor.Invoke(new object[] { 0u, metricsObj, rectObj, 0.85f, 0 });
                object charObj = spriteCharacterCtor.Invoke(new object[] { 0xFFFEu, assetObj, glyphObj });

                if (spriteCharNameProp != null)
                    spriteCharNameProp.SetValue(charObj, InlineArrowSpriteName, null);
                if (spriteCharScaleProp != null)
                    spriteCharScaleProp.SetValue(charObj, 1.0f, null);

                IList glyphList = spriteAssetGlyphTableProp.GetValue(assetObj, null) as IList;
                if (glyphList == null)
                {
                    glyphList = Activator.CreateInstance(typeof(List<>).MakeGenericType(tmpSpriteGlyphType)) as IList;
                    spriteAssetGlyphTableProp.SetValue(assetObj, glyphList, null);
                }
                glyphList?.Add(glyphObj);

                IList charList = spriteAssetCharTableProp.GetValue(assetObj, null) as IList;
                if (charList == null)
                {
                    charList = Activator.CreateInstance(typeof(List<>).MakeGenericType(tmpSpriteCharacterType)) as IList;
                    spriteAssetCharTableProp.SetValue(assetObj, charList, null);
                }
                charList?.Add(charObj);

                spriteAssetUpdateLookupMethod.Invoke(assetObj, null);

                if (spriteAssetGetIndexByNameMethod != null)
                {
                    int idx = (int)spriteAssetGetIndexByNameMethod.Invoke(assetObj, new object[] { InlineArrowSpriteName });
                    if (idx < 0)
                    {
                        inlineSpriteInitFailed = true;
                        return null;
                    }
                }

                cachedInlineSpriteAsset = assetObj;
                inlineSpriteInitFailed = false;
                return cachedInlineSpriteAsset;
            }
            catch
            {
                inlineSpriteInitFailed = true;
                return null;
            }
        }

        static int ComputeTmpHash(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            if (tmpSimpleHashCodeMethod != null)
            {
                try { return (int)tmpSimpleHashCodeMethod.Invoke(null, new object[] { s }); }
                catch { }
            }
            int hash = 0;
            for (int i = 0; i < s.Length; i++)
                hash = (hash << 5) + hash ^ s[i];
            return hash;
        }

        static bool AttachInlineSpriteAsset(Component targetTmp)
        {
            if (targetTmp == null || tmpSpriteAssetProp == null) return false;
            UnityEngine.Object inlineAsset = GetInlineSpriteAsset();
            if (inlineAsset == null) return false;

            try
            {
                if (tmpRichTextProp != null)
                    tmpRichTextProp.SetValue(targetTmp, true, null);

                object currentAsset = tmpSpriteAssetProp.GetValue(targetTmp, null);
                if (currentAsset == null || (currentAsset is UnityEngine.Object uo && uo == null))
                {
                    tmpSpriteAssetProp.SetValue(targetTmp, inlineAsset, null);
                    return true;
                }

                if (object.ReferenceEquals(currentAsset, inlineAsset))
                    return true;

                if (spriteAssetFallbackField != null)
                {
                    IList fallbacks = spriteAssetFallbackField.GetValue(currentAsset) as IList;
                    if (fallbacks == null)
                    {
                        fallbacks = Activator.CreateInstance(typeof(List<>).MakeGenericType(tmpSpriteAssetType)) as IList;
                        spriteAssetFallbackField.SetValue(currentAsset, fallbacks);
                    }
                    if (fallbacks != null && !fallbacks.Contains(inlineAsset))
                        fallbacks.Add(inlineAsset);
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        static bool HasFontCharacter(Component targetTmp, char ch)
        {
            if (targetTmp == null || tmpFontProp == null || tmpFontHasCharMethod == null)
                return false;
            try
            {
                object font = tmpFontProp.GetValue(targetTmp, null);
                if (font == null || (font is UnityEngine.Object fo && fo == null))
                    return false;
                return (bool)tmpFontHasCharMethod.Invoke(font, new object[] { ch, true, false });
            }
            catch
            {
                return false;
            }
        }

        static void EnsureTmpReflection()
        {
            if (tmpReflectionInit) return;
            tmpReflectionInit = true;
            try
            {
                tmpTextBaseType = AccessTools.TypeByName("TMPro.TMP_Text");
                if (tmpTextBaseType != null)
                {
                    tmpMarginProp = AccessTools.Property(tmpTextBaseType, "margin");
                    tmpEnableAutoSizingProp = AccessTools.Property(tmpTextBaseType, "enableAutoSizing");
                    tmpFontSizeMinProp = AccessTools.Property(tmpTextBaseType, "fontSizeMin");
                    tmpFontSizeMaxProp = AccessTools.Property(tmpTextBaseType, "fontSizeMax");
                    tmpFontSizeProp = AccessTools.Property(tmpTextBaseType, "fontSize");
                    tmpAlignmentProp = AccessTools.Property(tmpTextBaseType, "alignment");
                    tmpEnableWordWrappingProp = AccessTools.Property(tmpTextBaseType, "enableWordWrapping");
                    tmpTextWrappingModeProp = AccessTools.Property(tmpTextBaseType, "textWrappingMode");
                    tmpSpriteAssetProp = AccessTools.Property(tmpTextBaseType, "spriteAsset");
                    tmpFontProp = AccessTools.Property(tmpTextBaseType, "font");
                    tmpRichTextProp = AccessTools.Property(tmpTextBaseType, "richText");
                    tmpForceMeshUpdateMethod = AccessTools.Method(tmpTextBaseType, "ForceMeshUpdate", new[] { typeof(bool), typeof(bool) });
                }

                System.Type tmpFontType = AccessTools.TypeByName("TMPro.TMP_FontAsset");
                if (tmpFontType != null)
                    tmpFontHasCharMethod = AccessTools.Method(tmpFontType, "HasCharacter", new[] { typeof(char), typeof(bool), typeof(bool) });

                tmpSpriteAssetType = AccessTools.TypeByName("TMPro.TMP_SpriteAsset");
                tmpSpriteGlyphType = AccessTools.TypeByName("TMPro.TMP_SpriteGlyph");
                tmpSpriteCharacterType = AccessTools.TypeByName("TMPro.TMP_SpriteCharacter");
                tmpTextUtilitiesType = AccessTools.TypeByName("TMPro.TMP_TextUtilities");
                glyphMetricsType = AccessTools.TypeByName("UnityEngine.TextCore.GlyphMetrics");
                glyphRectType = AccessTools.TypeByName("UnityEngine.TextCore.GlyphRect");

                if (glyphMetricsType != null)
                    glyphMetricsCtor = AccessTools.Constructor(glyphMetricsType, new[] { typeof(float), typeof(float), typeof(float), typeof(float), typeof(float) });
                if (glyphRectType != null)
                    glyphRectCtor = AccessTools.Constructor(glyphRectType, new[] { typeof(int), typeof(int), typeof(int), typeof(int) });

                if (tmpSpriteGlyphType != null && glyphMetricsType != null && glyphRectType != null)
                    spriteGlyphCtor = AccessTools.Constructor(tmpSpriteGlyphType, new[] { typeof(uint), glyphMetricsType, glyphRectType, typeof(float), typeof(int) });
                if (tmpSpriteCharacterType != null && tmpSpriteAssetType != null && tmpSpriteGlyphType != null)
                {
                    spriteCharacterCtor = AccessTools.Constructor(tmpSpriteCharacterType, new[] { typeof(uint), tmpSpriteAssetType, tmpSpriteGlyphType });
                    spriteCharNameProp = AccessTools.Property(tmpSpriteCharacterType, "name");
                    spriteCharScaleProp = AccessTools.Property(tmpSpriteCharacterType, "scale");
                }
                if (tmpTextUtilitiesType != null)
                    tmpSimpleHashCodeMethod = AccessTools.Method(tmpTextUtilitiesType, "GetSimpleHashCode", new[] { typeof(string) });

                if (tmpSpriteAssetType != null)
                {
                    spriteAssetSheetField = AccessTools.Field(tmpSpriteAssetType, "spriteSheet");
                    spriteAssetFallbackField = AccessTools.Field(tmpSpriteAssetType, "fallbackSpriteAssets");
                    spriteAssetVersionProp = AccessTools.Property(tmpSpriteAssetType, "version");
                    spriteAssetHashCodeProp = AccessTools.Property(tmpSpriteAssetType, "hashCode");
                    spriteAssetMaterialProp = AccessTools.Property(tmpSpriteAssetType, "material");
                    spriteAssetMaterialHashCodeProp = AccessTools.Property(tmpSpriteAssetType, "materialHashCode");
                    spriteAssetGlyphTableProp = AccessTools.Property(tmpSpriteAssetType, "spriteGlyphTable");
                    spriteAssetCharTableProp = AccessTools.Property(tmpSpriteAssetType, "spriteCharacterTable");
                    spriteAssetUpdateLookupMethod = AccessTools.Method(tmpSpriteAssetType, "UpdateLookupTables");
                    spriteAssetGetIndexByNameMethod = AccessTools.Method(tmpSpriteAssetType, "GetSpriteIndexFromName", new[] { typeof(string) });
                }
            }
            catch
            {
                tmpTextBaseType = null;
            }
        }

        public static void ApplySafeButtonTextPadding(
            ModButton btn,
            float horizontalPad = 14f,
            float minSize = 11f,
            float maxSize = 13.5f,
            bool singleLine = true)
        {
            if (btn == null) return;
            Transform tr = (Transform)btn;
            if (tr == null) return;
            EnsureTmpReflection();
            if (tmpTextBaseType == null) return;

            try
            {
                Component tmp = tr.gameObject.GetComponentInChildren(tmpTextBaseType, true);
                if (tmp == null) return;

                if (tmpEnableAutoSizingProp != null) tmpEnableAutoSizingProp.SetValue(tmp, true, null);
                if (tmpFontSizeMinProp != null) tmpFontSizeMinProp.SetValue(tmp, minSize, null);
                if (tmpFontSizeMaxProp != null) tmpFontSizeMaxProp.SetValue(tmp, maxSize, null);
                if (tmpFontSizeProp != null) tmpFontSizeProp.SetValue(tmp, maxSize, null);
                if (singleLine)
                {
                    if (tmpEnableWordWrappingProp != null)
                        tmpEnableWordWrappingProp.SetValue(tmp, false, null);
                    if (tmpTextWrappingModeProp != null)
                    {
                        object noWrapVal = Enum.ToObject(tmpTextWrappingModeProp.PropertyType, 0);
                        tmpTextWrappingModeProp.SetValue(tmp, noWrapVal, null);
                    }
                }
                if (tmpMarginProp != null)
                {
                    Vector4 m = new Vector4(horizontalPad, 2f, horizontalPad, 2f);
                    tmpMarginProp.SetValue(tmp, m, null);
                }
            }
            catch { }
        }

        static void ConfigureLeftIconButtonText(GameObject root, float leftMargin, float rightMargin, float minSize, float maxSize)
        {
            if (root == null) return;
            EnsureTmpReflection();
            if (tmpTextBaseType == null) return;

            try
            {
                Component tmp = root.GetComponentInChildren(tmpTextBaseType, true);
                if (tmp == null) return;

                if (tmpEnableAutoSizingProp != null) tmpEnableAutoSizingProp.SetValue(tmp, true, null);
                if (tmpFontSizeMinProp != null) tmpFontSizeMinProp.SetValue(tmp, minSize, null);
                if (tmpFontSizeMaxProp != null) tmpFontSizeMaxProp.SetValue(tmp, maxSize, null);
                if (tmpFontSizeProp != null) tmpFontSizeProp.SetValue(tmp, maxSize, null);
                if (tmpEnableWordWrappingProp != null) tmpEnableWordWrappingProp.SetValue(tmp, false, null);
                if (tmpTextWrappingModeProp != null)
                {
                    object noWrapVal = Enum.ToObject(tmpTextWrappingModeProp.PropertyType, 0);
                    tmpTextWrappingModeProp.SetValue(tmp, noWrapVal, null);
                }
                if (tmpAlignmentProp != null)
                {
                    object leftVal = Enum.ToObject(tmpAlignmentProp.PropertyType, 513);
                    tmpAlignmentProp.SetValue(tmp, leftVal, null);
                }
                if (tmpMarginProp != null)
                {
                    Vector4 m = Vector4.zero;
                    object cur = tmpMarginProp.GetValue(tmp, null);
                    if (cur is Vector4 existing) m = existing;
                    m.x = leftMargin;
                    m.z = rightMargin;
                    tmpMarginProp.SetValue(tmp, m, null);
                }
            }
            catch { }
        }

        static void ConfigureButtonTextViaReflection(GameObject root, float extraLeftMargin, float minSize, float maxSize, bool centeredInlineContent = false)
        {
            if (root == null) return;
            EnsureTmpReflection();
            if (tmpTextBaseType == null) return;

            try
            {
                Component tmp = root.GetComponentInChildren(tmpTextBaseType, true);
                if (tmp == null) return;

                if (tmpEnableAutoSizingProp != null) tmpEnableAutoSizingProp.SetValue(tmp, true, null);
                if (tmpFontSizeMinProp != null) tmpFontSizeMinProp.SetValue(tmp, minSize, null);
                if (tmpFontSizeMaxProp != null) tmpFontSizeMaxProp.SetValue(tmp, maxSize, null);
                if (tmpFontSizeProp != null) tmpFontSizeProp.SetValue(tmp, maxSize, null);

                if (centeredInlineContent)
                {
                    if (tmpMarginProp != null)
                        tmpMarginProp.SetValue(tmp, Vector4.zero, null);
                    if (tmpEnableWordWrappingProp != null)
                        tmpEnableWordWrappingProp.SetValue(tmp, false, null);
                    if (tmpTextWrappingModeProp != null)
                    {
                        object noWrapVal = Enum.ToObject(tmpTextWrappingModeProp.PropertyType, 0);
                        tmpTextWrappingModeProp.SetValue(tmp, noWrapVal, null);
                    }
                    if (tmpAlignmentProp != null)
                    {
                        object centerVal = Enum.ToObject(tmpAlignmentProp.PropertyType, 514);
                        tmpAlignmentProp.SetValue(tmp, centerVal, null);
                    }
                    if (tmpForceMeshUpdateMethod != null)
                        tmpForceMeshUpdateMethod.Invoke(tmp, new object[] { true, true });
                }
                else if (extraLeftMargin > 0.01f && tmpMarginProp != null)
                {
                    object cur = tmpMarginProp.GetValue(tmp, null);
                    if (cur is Vector4 m)
                    {
                        m.x = extraLeftMargin;
                        tmpMarginProp.SetValue(tmp, m, null);
                    }
                }
            }
            catch { }
        }

        static void SetTmpLeftMargin(GameObject root, float leftMargin)
        {
            if (root == null) return;
            EnsureTmpReflection();
            if (tmpTextBaseType == null || tmpMarginProp == null) return;

            try
            {
                Component tmp = root.GetComponentInChildren(tmpTextBaseType, true);
                if (tmp == null) return;

                object cur = tmpMarginProp.GetValue(tmp, null);
                if (cur is Vector4 m)
                {
                    m.x = leftMargin;
                    tmpMarginProp.SetValue(tmp, m, null);
                }
            }
            catch { }
        }

        static Texture2D BuildIconTexture(ModIconId id, bool makeNoLongerReadable)
        {
            Texture2D tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            {
                float py = y - HalfTex;
                for (int x = 0; x < TexSize; x++)
                {
                    float px = x - HalfTex;
                    float dist = EvaluateIconSdf(id, new Vector2(px, py));
                    float alpha = Mathf.Clamp01(0.5f - dist / AntiAliasPx);
                    pixels[y * TexSize + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, makeNoLongerReadable);
            return tex;
        }

        static Sprite BuildIconSprite(ModIconId id)
        {
            Texture2D tex = BuildIconTexture(id, makeNoLongerReadable: true);
            Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, TexSize, TexSize), new Vector2(0.5f, 0.5f), TexSize);
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        static float EvaluateIconSdf(ModIconId id, Vector2 p)
        {
            switch (id)
            {
                case ModIconId.Monitor: return SdfMonitor(p);
                case ModIconId.Play: return SdfPlay(p);
                case ModIconId.Pause: return SdfPause(p);
                case ModIconId.Stop: return SdfStop(p);
                case ModIconId.Fts: return SdfFts(p);
                case ModIconId.LandingTarget: return SdfLandingTarget(p);
                case ModIconId.Booster: return SdfBooster(p);
                case ModIconId.Starship: return SdfStarship(p);
                case ModIconId.Docking: return SdfDocking(p);
                case ModIconId.Camera: return SdfCamera(p);
                case ModIconId.Track: return SdfTrack(p);
                case ModIconId.Interplanetary: return SdfInterplanetary(p);
                case ModIconId.VesselSwitch: return SdfVesselSwitch(p);
                case ModIconId.ChevronDown: return SdfChevronDown(p);
                case ModIconId.ChevronUp: return SdfChevronUp(p);
                case ModIconId.Refresh: return SdfRefresh(p);
                case ModIconId.Close: return SdfClose(p);
                case ModIconId.Eye: return SdfEye(p);
                case ModIconId.Queue: return SdfQueue(p);
                case ModIconId.ReleaseClamp: return SdfReleaseClamp(p);
                case ModIconId.ArrowRight: return SdfArrowRight(p);
                case ModIconId.Clock: return SdfClock(p);
                case ModIconId.Transfer: return SdfTransfer(p);
                case ModIconId.Orbit: return SdfOrbit(p);
                case ModIconId.Bellyflop: return SdfBellyflop(p);
                case ModIconId.Catch: return SdfCatch(p);
                case ModIconId.Throttle: return SdfThrottle(p);
                case ModIconId.Pitch: return SdfPitch(p);
                case ModIconId.StageSep: return SdfStageSep(p);
                case ModIconId.Rcs: return SdfRcs(p);
                case ModIconId.Fuel: return SdfFuel(p);
                case ModIconId.Altitude: return SdfAltitude(p);
                case ModIconId.Plus: return SdfPlus(p);
                case ModIconId.DragHandle: return SdfDragHandle(p);
                case ModIconId.ChevronLeft: return SdfChevronLeft(p);
                case ModIconId.ChevronRight: return SdfChevronRight(p);
                case ModIconId.SmoothPitch: return SdfSmoothPitch(p);
                case ModIconId.Logic: return SdfLogic(p);
                case ModIconId.SaveLoad: return SdfSaveLoad(p);
                case ModIconId.Undo: return SdfUndo(p);
                case ModIconId.Trash: return SdfTrash(p);
                case ModIconId.Link: return SdfLink(p);
                case ModIconId.Minimize: return SdfMinimize(p);
                case ModIconId.Language: return SdfLanguage(p);
                default: return SdfMonitor(p);
            }
        }

        // SDF icon canvas spans [-31.5, +31.5] with a 3.5-4 px outer margin.

        static float SdfMonitor(Vector2 p)
        {
            float frame = SdRoundedBoxOutline(p, 24.5f, 21.0f, 5.5f, 3.25f);
            float pulse = OpUnion(
                SdSegment(p, new Vector2(-17.0f, 0f), new Vector2(-8.0f, 0f), 3.1f),
                SdSegment(p, new Vector2(-8.0f, 0f), new Vector2(-3.0f, 9.5f), 3.1f));
            pulse = OpUnion(pulse, SdSegment(p, new Vector2(-3.0f, 9.5f), new Vector2(3.0f, -9.5f), 3.1f));
            pulse = OpUnion(pulse, SdSegment(p, new Vector2(3.0f, -9.5f), new Vector2(8.0f, 2.0f), 3.1f));
            pulse = OpUnion(pulse, SdSegment(p, new Vector2(8.0f, 2.0f), new Vector2(17.0f, 0f), 3.1f));
            return OpUnion(frame, pulse);
        }

        static float SdfPlay(Vector2 p)
        {
            float tri = SdTriangle(p, new Vector2(-15.5f, 22.0f), new Vector2(-15.5f, -22.0f), new Vector2(22.5f, 0f));
            return tri - 3.6f;
        }

        static float SdfPause(Vector2 p)
        {
            float leftBar = SdRoundedBox(p - new Vector2(-11.0f, 0f), 6.5f, 23.0f, 3.2f);
            float rightBar = SdRoundedBox(p - new Vector2(11.0f, 0f), 6.5f, 23.0f, 3.2f);
            return OpUnion(leftBar, rightBar);
        }

        static float SdfStop(Vector2 p)
        {
            return SdRoundedBox(p, 22.0f, 22.0f, 5.5f);
        }

        static float SdfFts(Vector2 p)
        {
            float tri = SdTriangle(p, new Vector2(0f, 23.0f), new Vector2(-23.5f, -19.5f), new Vector2(23.5f, -19.5f)) - 4.2f;
            float stem = SdSegment(p, new Vector2(0f, 9.5f), new Vector2(0f, -3.5f), 3.4f);
            float dot = SdCircle(p - new Vector2(0f, -14.0f), 3.6f);
            return OpSubtract(tri, OpUnion(stem, dot));
        }

        static float SdfLandingTarget(Vector2 p)
        {
            Vector2 c = new Vector2(0f, 6.5f);
            float ring = SdRing(p - c, 13.5f, 3.3f);
            float centerDot = SdCircle(p - c, 4.2f);
            float tickTop = SdSegment(p, new Vector2(0f, 17.5f), new Vector2(0f, 24.2f), 3.2f);
            float tickLeft = SdSegment(p, new Vector2(-24.0f, 6.5f), new Vector2(-17.5f, 6.5f), 3.2f);
            float tickRight = SdSegment(p, new Vector2(17.5f, 6.5f), new Vector2(24.0f, 6.5f), 3.2f);
            float padStem = SdSegment(p, new Vector2(0f, -4.5f), new Vector2(0f, -12.5f), 3.2f);
            float padBase = SdSegment(p, new Vector2(-24.0f, -23.5f), new Vector2(24.0f, -23.5f), 3.6f);

            float d = OpUnion(ring, centerDot);
            d = OpUnion(d, tickTop);
            d = OpUnion(d, OpUnion(tickLeft, tickRight));
            d = OpUnion(d, OpUnion(padBase, padStem));
            return d;
        }

        static float SdfBooster(Vector2 p)
        {
            float body = SdSegment(p, new Vector2(0f, -16.0f), new Vector2(0f, 11.5f), 5.6f);
            float nose = SdTriangle(p, new Vector2(0f, 25.5f), new Vector2(-5.6f, 11.5f), new Vector2(5.6f, 11.5f)) - 1.5f;
            float legL = SdSegment(p, new Vector2(-4.5f, -11.5f), new Vector2(-18.0f, -24.5f), 3.2f);
            float legR = SdSegment(p, new Vector2(4.5f, -11.5f), new Vector2(18.0f, -24.5f), 3.2f);
            float finL = SdSegment(p, new Vector2(-5.5f, 5.0f), new Vector2(-12.5f, 1.5f), 2.8f);
            float finR = SdSegment(p, new Vector2(5.5f, 5.0f), new Vector2(12.5f, 1.5f), 2.8f);
            return OpUnion(OpUnion(body, nose), OpUnion(OpUnion(legL, legR), OpUnion(finL, finR)));
        }

        static float SdfStarship(Vector2 p)
        {
            float body = SdSegment(p, new Vector2(0f, -19.0f), new Vector2(0f, 10.5f), 6.2f);
            float nose = SdTriangle(p, new Vector2(0f, 26.0f), new Vector2(-6.2f, 10.5f), new Vector2(6.2f, 10.5f)) - 1.6f;
            float fwdL = SdSegment(p, new Vector2(-5.5f, 12.0f), new Vector2(-15.0f, 4.5f), 3.0f);
            float fwdR = SdSegment(p, new Vector2(5.5f, 12.0f), new Vector2(15.0f, 4.5f), 3.0f);
            float aftL = SdSegment(p, new Vector2(-6.0f, -11.0f), new Vector2(-18.5f, -22.5f), 3.4f);
            float aftR = SdSegment(p, new Vector2(6.0f, -11.0f), new Vector2(18.5f, -22.5f), 3.4f);
            return OpUnion(OpUnion(body, nose), OpUnion(OpUnion(fwdL, fwdR), OpUnion(aftL, aftR)));
        }

        static float SdfDocking(Vector2 p)
        {
            float ringA = SdRing(p - new Vector2(-8.5f, -7.5f), 14.5f, 3.6f);
            float ringB = SdRing(p - new Vector2(8.5f, 7.5f), 14.5f, 3.6f);
            return OpUnion(ringA, ringB);
        }

        static float SdfCamera(Vector2 p)
        {
            float body = SdRoundedBox(p - new Vector2(0f, -3.5f), 27.5f, 18.5f, 6.0f);
            float bump = SdRoundedBox(p - new Vector2(0f, 16.5f), 11.5f, 6.5f, 4.0f);
            float silhouette = OpUnion(body, bump);
            float lensCutout = SdRing(p - new Vector2(0f, -3.5f), 9.5f, 2.75f);
            return OpSubtract(silhouette, lensCutout);
        }

        static float SdfTrack(Vector2 p)
        {
            float dot = SdCircle(p, 7.2f);

            float apx = Mathf.Abs(p.x);
            float apy = Mathf.Abs(p.y);
            Vector2 ap = new Vector2(apx, apy);
            float cornerH = SdSegment(ap, new Vector2(12.5f, 23.5f), new Vector2(23.5f, 23.5f), 3.75f);
            float cornerV = SdSegment(ap, new Vector2(23.5f, 12.5f), new Vector2(23.5f, 23.5f), 3.75f);

            return OpUnion(dot, OpUnion(cornerH, cornerV));
        }

        static float SdfInterplanetary(Vector2 p)
        {
            float planet = SdCircle(p, 12.0f);
            float a = 26.0f;
            float b = 9.0f;
            float ang = -0.45f;
            float ca = Mathf.Cos(ang);
            float sa = Mathf.Sin(ang);
            Vector2 q = new Vector2(ca * p.x + sa * p.y, -sa * p.x + ca * p.y);
            float ell = SdEllipseApprox(q, a, b);
            float ring = Mathf.Abs(ell) - 3.3f;

            bool backHalf = q.y > 0f && SdCircle(p, 15.5f) < 0f;
            if (backHalf)
                return planet;
            return OpUnion(planet, ring);
        }

        static float SdfVesselSwitch(Vector2 p)
        {
            float topShaft = SdSegment(p, new Vector2(-23.0f, 11.0f), new Vector2(18.0f, 11.0f), 3.3f);
            float topHead1 = SdSegment(p, new Vector2(22.0f, 11.0f), new Vector2(11.5f, 21.0f), 3.3f);
            float topHead2 = SdSegment(p, new Vector2(22.0f, 11.0f), new Vector2(11.5f, 1.0f), 3.3f);

            float botShaft = SdSegment(p, new Vector2(23.0f, -11.0f), new Vector2(-18.0f, -11.0f), 3.3f);
            float botHead1 = SdSegment(p, new Vector2(-22.0f, -11.0f), new Vector2(-11.5f, -1.0f), 3.3f);
            float botHead2 = SdSegment(p, new Vector2(-22.0f, -11.0f), new Vector2(-11.5f, -21.0f), 3.3f);

            float topArrow = OpUnion(topShaft, OpUnion(topHead1, topHead2));
            float botArrow = OpUnion(botShaft, OpUnion(botHead1, botHead2));
            return OpUnion(topArrow, botArrow);
        }

        static float SdfChevronDown(Vector2 p)
        {
            float left = SdSegment(p, new Vector2(-19.0f, 8.5f), new Vector2(0f, -10.5f), 4.2f);
            float right = SdSegment(p, new Vector2(0f, -10.5f), new Vector2(19.0f, 8.5f), 4.2f);
            return OpUnion(left, right);
        }

        static float SdfChevronUp(Vector2 p)
        {
            float left = SdSegment(p, new Vector2(-19.0f, -8.5f), new Vector2(0f, 10.5f), 4.2f);
            float right = SdSegment(p, new Vector2(0f, 10.5f), new Vector2(19.0f, -8.5f), 4.2f);
            return OpUnion(left, right);
        }

        static float SdfRefresh(Vector2 p)
        {
            float arc = SdArc(p, 19.5f, 0.35f, 5.20f, 3.6f);
            Vector2 tip = new Vector2(Mathf.Cos(0.35f), Mathf.Sin(0.35f)) * 19.5f;
            float head1 = SdSegment(p, tip, tip + new Vector2(-11.0f, 2.0f), 3.4f);
            float head2 = SdSegment(p, tip, tip + new Vector2(-1.5f, 11.2f), 3.4f);
            return OpUnion(arc, OpUnion(head1, head2));
        }

        static float SdfClose(Vector2 p)
        {
            float d1 = SdSegment(p, new Vector2(-18.5f, -18.5f), new Vector2(18.5f, 18.5f), 4.0f);
            float d2 = SdSegment(p, new Vector2(-18.5f, 18.5f), new Vector2(18.5f, -18.5f), 4.0f);
            return OpUnion(d1, d2);
        }

        static float SdfEye(Vector2 p)
        {
            Vector2 np = p / 27.5f;
            float ax = Mathf.Abs(np.x);
            float ay = Mathf.Abs(np.y);

            float distArch = 10f;
            if (ax <= 1.0f)
            {
                float archY = 0.56f * (1.0f - ax * ax);
                distArch = (Mathf.Abs(ay - archY) - 0.12f) * 27.5f;
            }
            else
            {
                distArch = (new Vector2(ax - 1.0f, ay).magnitude - 0.12f) * 27.5f;
            }

            float iris = SdRing(p, 9.5f, 2.8f);
            float pupil = SdCircle(p, 4.5f);
            return OpUnion(distArch, OpUnion(iris, pupil));
        }

        static float SdfQueue(Vector2 p)
        {
            float d = 100f;
            float[] ys = new float[] { 17.0f, 0f, -17.0f };
            for (int i = 0; i < ys.Length; i++)
            {
                float y = ys[i];
                float dot = SdCircle(p - new Vector2(-21.5f, y), 3.8f);
                float bar = SdSegment(p, new Vector2(-10.0f, y), new Vector2(23.5f, y), 3.4f);
                d = OpUnion(d, OpUnion(dot, bar));
            }
            return d;
        }

        static float SdfReleaseClamp(Vector2 p)
        {
            float jawL1 = SdSegment(p, new Vector2(-23.5f, 13.5f), new Vector2(-14.0f, 0f), 3.5f);
            float jawL2 = SdSegment(p, new Vector2(-14.0f, 0f), new Vector2(-23.5f, -13.5f), 3.5f);
            float jawR1 = SdSegment(p, new Vector2(23.5f, 13.5f), new Vector2(14.0f, 0f), 3.5f);
            float jawR2 = SdSegment(p, new Vector2(14.0f, 0f), new Vector2(23.5f, -13.5f), 3.5f);

            float shaft = SdSegment(p, new Vector2(0f, -19.5f), new Vector2(0f, 18.5f), 3.4f);
            float headL = SdSegment(p, new Vector2(0f, 20.5f), new Vector2(-9.5f, 10.5f), 3.4f);
            float headR = SdSegment(p, new Vector2(0f, 20.5f), new Vector2(9.5f, 10.5f), 3.4f);

            float jaws = OpUnion(OpUnion(jawL1, jawL2), OpUnion(jawR1, jawR2));
            float arrow = OpUnion(shaft, OpUnion(headL, headR));
            return OpUnion(jaws, arrow);
        }

        static float SdfArrowRight(Vector2 p)
        {
            float shaft = SdSegment(p, new Vector2(-22.5f, 0f), new Vector2(15.0f, 0f), 3.8f);
            float head1 = SdSegment(p, new Vector2(5.5f, 14.5f), new Vector2(22.5f, 0f), 4.0f);
            float head2 = SdSegment(p, new Vector2(5.5f, -14.5f), new Vector2(22.5f, 0f), 4.0f);
            return OpUnion(shaft, OpUnion(head1, head2));
        }

        static float SdfClock(Vector2 p)
        {
            float ring = SdRing(p, 22.5f, 3.4f);
            float centerDot = SdCircle(p, 3.8f);
            float handUp = SdSegment(p, new Vector2(0f, 0f), new Vector2(0f, 13.5f), 3.2f);
            float handRight = SdSegment(p, new Vector2(0f, 0f), new Vector2(10.5f, -5.5f), 3.2f);
            return OpUnion(OpUnion(ring, centerDot), OpUnion(handUp, handRight));
        }

        static float SdfTransfer(Vector2 p)
        {
            float originPlanet = SdCircle(p - new Vector2(-12.5f, -10.5f), 9.5f);
            float targetRing = SdRing(p - new Vector2(15.5f, 14.5f), 6.2f, 2.8f);
            float arc = SdArc(p - new Vector2(8.0f, -11.0f), 25.0f, 1.35f, 3.15f, 3.3f);
            return OpUnion(OpUnion(originPlanet, targetRing), arc);
        }

        static float SdfOrbit(Vector2 p)
        {
            float ring = SdRing(p, 21.5f, 3.2f);
            float planet = SdCircle(p, 6.8f);
            Vector2 craftCenter = new Vector2(15.2f, 15.2f);
            float craftGap = SdCircle(p - craftCenter, 7.2f);
            float craftDot = SdCircle(p - craftCenter, 5.2f);
            return OpUnion(OpSubtract(ring, craftGap), OpUnion(planet, craftDot));
        }

        static float SdfBellyflop(Vector2 p)
        {
            float pad = SdSegment(p, new Vector2(-24.0f, -22.5f), new Vector2(24.0f, -22.5f), 3.4f);
            float body = SdSegment(p, new Vector2(-16.0f, 10.5f), new Vector2(12.5f, 10.5f), 5.2f);
            float nose = SdTriangle(p, new Vector2(25.0f, 10.5f), new Vector2(12.5f, 15.7f), new Vector2(12.5f, 5.3f)) - 1.2f;
            float aftFlap = SdSegment(p, new Vector2(-16.5f, 12.0f), new Vector2(-21.5f, 19.0f), 3.0f);
            float fwdFlap = SdSegment(p, new Vector2(8.5f, 13.0f), new Vector2(4.0f, 19.0f), 2.8f);
            float dropShaft = SdSegment(p, new Vector2(0f, -1.0f), new Vector2(0f, -12.5f), 3.0f);
            float dropL = SdSegment(p, new Vector2(-7.5f, -6.0f), new Vector2(0f, -13.5f), 3.0f);
            float dropR = SdSegment(p, new Vector2(7.5f, -6.0f), new Vector2(0f, -13.5f), 3.0f);
            float ship = OpUnion(OpUnion(body, nose), OpUnion(aftFlap, fwdFlap));
            float dropArrow = OpUnion(dropShaft, OpUnion(dropL, dropR));
            return OpUnion(pad, OpUnion(ship, dropArrow));
        }

        static float SdfCatch(Vector2 p)
        {
            float tower = SdSegment(p, new Vector2(-19.5f, -23.5f), new Vector2(-19.5f, 23.5f), 3.8f);
            float armTop = SdSegment(p, new Vector2(-19.5f, 13.0f), new Vector2(16.5f, 13.0f), 3.2f);
            float armMid = SdSegment(p, new Vector2(-19.5f, 2.5f), new Vector2(16.5f, 2.5f), 3.2f);
            float booster = SdSegment(p, new Vector2(7.0f, -21.5f), new Vector2(7.0f, 17.5f), 4.8f);
            float tip = SdTriangle(p, new Vector2(7.0f, 24.5f), new Vector2(2.2f, 17.5f), new Vector2(11.8f, 17.5f)) - 1.0f;
            return OpUnion(OpUnion(tower, OpUnion(armTop, armMid)), OpUnion(booster, tip));
        }

        static float SdfThrottle(Vector2 p)
        {
            float baseBulb = SdCircle(p - new Vector2(0f, -8.0f), 15.5f);
            float cone = SdTriangle(p, new Vector2(0f, 23.5f), new Vector2(-14.5f, -4.0f), new Vector2(14.5f, -4.0f)) - 2.0f;
            float outer = OpUnion(baseBulb, cone);
            float innerBulb = SdCircle(p - new Vector2(0f, -9.5f), 6.2f);
            float innerCone = SdTriangle(p, new Vector2(0f, 5.5f), new Vector2(-6.0f, -8.5f), new Vector2(6.0f, -8.5f)) - 1.0f;
            float cutout = OpUnion(innerBulb, innerCone);
            return OpSubtract(outer, cutout);
        }

        static float SdfPitch(Vector2 p)
        {
            Vector2 o = new Vector2(-15.5f, -15.5f);
            float arc = SdArc(p - o, 30.0f, 0.0f, 1.57f, 3.2f);
            float baseLine = SdSegment(p, o, new Vector2(22.0f, -15.5f), 3.2f);
            float needle = SdSegment(p, o, new Vector2(15.5f, 15.5f), 3.6f);
            float hub = SdCircle(p - o, 5.0f);
            return OpUnion(OpUnion(arc, baseLine), OpUnion(needle, hub));
        }

        static float SdfStageSep(Vector2 p)
        {
            float upper = SdRoundedBox(p - new Vector2(0f, 15.5f), 16.5f, 7.5f, 3.2f);
            float lower = SdRoundedBox(p - new Vector2(0f, -15.5f), 16.5f, 7.5f, 3.2f);
            float chevL = SdSegment(p, new Vector2(-10.0f, -2.5f), new Vector2(0f, 4.5f), 3.1f);
            float chevR = SdSegment(p, new Vector2(10.0f, -2.5f), new Vector2(0f, 4.5f), 3.1f);
            return OpUnion(OpUnion(upper, lower), OpUnion(chevL, chevR));
        }

        static float SdfRcs(Vector2 p)
        {
            float hub = SdRoundedBox(p, 6.2f, 6.2f, 2.2f);
            float armH = SdSegment(p, new Vector2(-21.5f, 0f), new Vector2(21.5f, 0f), 3.2f);
            float armV = SdSegment(p, new Vector2(0f, -21.5f), new Vector2(0f, 21.5f), 3.2f);
            Vector2 ap = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y));
            float tipH = SdSegment(ap, new Vector2(23.0f, -6.5f), new Vector2(23.0f, 6.5f), 3.0f);
            float tipV = SdSegment(ap, new Vector2(-6.5f, 23.0f), new Vector2(6.5f, 23.0f), 3.0f);
            return OpUnion(OpUnion(hub, OpUnion(armH, armV)), OpUnion(tipH, tipV));
        }

        static float SdfFuel(Vector2 p)
        {
            float bulb = SdCircle(p - new Vector2(0f, -8.0f), 15.5f);
            float tip = SdTriangle(p, new Vector2(0f, 23.5f), new Vector2(-13.8f, -3.5f), new Vector2(13.8f, -3.5f)) - 2.0f;
            float drop = OpUnion(bulb, tip);
            float gleam = SdArc(p - new Vector2(0f, -8.0f), 8.2f, 2.5f, 4.0f, 2.3f);
            return OpSubtract(drop, gleam);
        }

        static float SdfAltitude(Vector2 p)
        {
            float shaft = SdSegment(p, new Vector2(0f, -15.5f), new Vector2(0f, 20.5f), 3.4f);
            float topL = SdSegment(p, new Vector2(-11.0f, 9.5f), new Vector2(0f, 21.5f), 3.4f);
            float topR = SdSegment(p, new Vector2(11.0f, 9.5f), new Vector2(0f, 21.5f), 3.4f);
            float botL = SdSegment(p, new Vector2(-11.0f, -4.5f), new Vector2(0f, -16.5f), 3.4f);
            float botR = SdSegment(p, new Vector2(11.0f, -4.5f), new Vector2(0f, -16.5f), 3.4f);
            float ground = SdSegment(p, new Vector2(-21.0f, -24.0f), new Vector2(21.0f, -24.0f), 3.4f);
            float topHead = OpUnion(topL, topR);
            float botHead = OpUnion(botL, botR);
            return OpUnion(OpUnion(shaft, ground), OpUnion(topHead, botHead));
        }

        static float SdfPlus(Vector2 p)
        {
            float barH = SdSegment(p, new Vector2(-19.5f, 0f), new Vector2(19.5f, 0f), 4.0f);
            float barV = SdSegment(p, new Vector2(0f, -19.5f), new Vector2(0f, 19.5f), 4.0f);
            return OpUnion(barH, barV);
        }

        static float SdfDragHandle(Vector2 p)
        {
            float bTop = SdSegment(p, new Vector2(-20.0f, 13.5f), new Vector2(20.0f, 13.5f), 3.4f);
            float bMid = SdSegment(p, new Vector2(-20.0f, 0f), new Vector2(20.0f, 0f), 3.4f);
            float bBot = SdSegment(p, new Vector2(-20.0f, -13.5f), new Vector2(20.0f, -13.5f), 3.4f);
            return OpUnion(bTop, OpUnion(bMid, bBot));
        }

        static float SdfChevronLeft(Vector2 p)
        {
            float top = SdSegment(p, new Vector2(8.5f, 19.0f), new Vector2(-10.5f, 0f), 4.2f);
            float bot = SdSegment(p, new Vector2(-10.5f, 0f), new Vector2(8.5f, -19.0f), 4.2f);
            return OpUnion(top, bot);
        }

        static float SdfChevronRight(Vector2 p)
        {
            float top = SdSegment(p, new Vector2(-8.5f, 19.0f), new Vector2(10.5f, 0f), 4.2f);
            float bot = SdSegment(p, new Vector2(10.5f, 0f), new Vector2(-8.5f, -19.0f), 4.2f);
            return OpUnion(top, bot);
        }

        static float SdfSmoothPitch(Vector2 p)
        {
            float curve = SdArc(p - new Vector2(18.0f, -18.0f), 34.0f, 1.57f, 3.14f, 3.6f);
            float originDot = SdCircle(p - new Vector2(-16.0f, -18.0f), 5.0f);
            float head1 = SdSegment(p, new Vector2(11.0f, 23.0f), new Vector2(20.5f, 16.0f), 3.4f);
            float head2 = SdSegment(p, new Vector2(11.0f, 9.0f), new Vector2(20.5f, 16.0f), 3.4f);
            return OpUnion(OpUnion(curve, originDot), OpUnion(head1, head2));
        }

        static float SdfLogic(Vector2 p)
        {
            float topNode = SdCircle(p - new Vector2(0f, 17.5f), 6.2f);
            float leftNode = SdCircle(p - new Vector2(-15.0f, -16.5f), 5.8f);
            float rightNode = SdCircle(p - new Vector2(15.0f, -16.5f), 5.8f);
            float stem = SdSegment(p, new Vector2(0f, 12.0f), new Vector2(0f, 0f), 3.2f);
            float branchL = SdSegment(p, new Vector2(0f, 0f), new Vector2(-15.0f, -14.0f), 3.2f);
            float branchR = SdSegment(p, new Vector2(0f, 0f), new Vector2(15.0f, -14.0f), 3.2f);
            float nodes = OpUnion(topNode, OpUnion(leftNode, rightNode));
            float lines = OpUnion(stem, OpUnion(branchL, branchR));
            return OpUnion(nodes, lines);
        }

        static float SdfSaveLoad(Vector2 p)
        {
            float body = SdRoundedBox(p, 21.5f, 21.5f, 4.5f);
            float topCut = SdRoundedBox(p - new Vector2(-2.0f, 13.5f), 11.0f, 6.2f, 2.0f);
            float botCut = SdRoundedBox(p - new Vector2(0f, -9.5f), 12.5f, 8.0f, 2.5f);
            float outer = OpSubtract(body, OpUnion(topCut, botCut));
            float tab = SdSegment(p, new Vector2(4.0f, 16.0f), new Vector2(4.0f, 11.0f), 2.3f);
            return OpUnion(outer, tab);
        }

        static float SdfUndo(Vector2 p)
        {
            float arc = SdArc(p - new Vector2(2.0f, -2.5f), 17.5f, -0.55f, 2.65f, 3.6f);
            Vector2 tip = new Vector2(2.0f, -2.5f) + new Vector2(Mathf.Cos(2.65f), Mathf.Sin(2.65f)) * 17.5f;
            float head1 = SdSegment(p, tip, tip + new Vector2(11.5f, 1.5f), 3.4f);
            float head2 = SdSegment(p, tip, tip + new Vector2(0.5f, 11.5f), 3.4f);
            return OpUnion(arc, OpUnion(head1, head2));
        }

        static float SdfTrash(Vector2 p)
        {
            float handle = SdSegment(p, new Vector2(-7.0f, 21.0f), new Vector2(7.0f, 21.0f), 3.1f);
            float lid = SdSegment(p, new Vector2(-19.5f, 14.5f), new Vector2(19.5f, 14.5f), 3.3f);
            float bin = SdRoundedBox(p - new Vector2(0f, -6.5f), 15.5f, 16.0f, 4.0f);
            float slotL = SdSegment(p, new Vector2(-5.5f, 3.5f), new Vector2(-5.5f, -15.5f), 2.2f);
            float slotR = SdSegment(p, new Vector2(5.5f, 3.5f), new Vector2(5.5f, -15.5f), 2.2f);
            float slottedBin = OpSubtract(bin, OpUnion(slotL, slotR));
            return OpUnion(OpUnion(handle, lid), slottedBin);
        }

        static float SdfLink(Vector2 p)
        {
            float c = 0.70710678f;
            Vector2 q = new Vector2(c * p.x + c * p.y, -c * p.x + c * p.y);
            float linkA = SdRoundedBoxOutline(q - new Vector2(-7.5f, 0f), 13.5f, 8.2f, 8.0f, 3.4f);
            float linkB = SdRoundedBoxOutline(q - new Vector2(7.5f, 0f), 13.5f, 8.2f, 8.0f, 3.4f);
            return OpUnion(linkA, linkB);
        }

        static float SdfMinimize(Vector2 p)
        {
            float bar = SdSegment(p, new Vector2(-20.0f, -17.5f), new Vector2(20.0f, -17.5f), 3.6f);
            float shaft = SdSegment(p, new Vector2(0f, 20.5f), new Vector2(0f, -3.5f), 3.6f);
            float headL = SdSegment(p, new Vector2(-11.5f, 7.5f), new Vector2(0f, -4.5f), 3.6f);
            float headR = SdSegment(p, new Vector2(11.5f, 7.5f), new Vector2(0f, -4.5f), 3.6f);
            return OpUnion(bar, OpUnion(shaft, OpUnion(headL, headR)));
        }

        static float SdfLanguage(Vector2 p)
        {
            float outer = SdRing(p, 21.5f, 3.2f);
            float equator = SdSegment(p, new Vector2(-20.5f, 0f), new Vector2(20.5f, 0f), 2.8f);
            float axis = SdSegment(p, new Vector2(0f, -20.5f), new Vector2(0f, 20.5f), 2.8f);
            float ell = Mathf.Abs(SdEllipseApprox(p, 10.5f, 21.5f)) - 2.8f;
            float meridian = OpIntersect(ell, SdCircle(p, 21.5f));
            return OpUnion(OpUnion(outer, equator), OpUnion(axis, meridian));
        }

        static float OpUnion(float a, float b) => Mathf.Min(a, b);

        static float OpSubtract(float a, float b) => Mathf.Max(a, -b);

        static float OpIntersect(float a, float b) => Mathf.Max(a, b);

        static float SdCircle(Vector2 p, float r) => p.magnitude - r;

        static float SdRing(Vector2 p, float r, float halfThickness) => Mathf.Abs(p.magnitude - r) - halfThickness;

        static float SdSegment(Vector2 p, Vector2 a, Vector2 b, float r)
        {
            Vector2 pa = p - a;
            Vector2 ba = b - a;
            float denom = Vector2.Dot(ba, ba);
            float h = denom > 1e-6f ? Mathf.Clamp01(Vector2.Dot(pa, ba) / denom) : 0f;
            return (pa - ba * h).magnitude - r;
        }

        static float SdRoundedBox(Vector2 p, float halfW, float halfH, float r)
        {
            Vector2 q = new Vector2(Mathf.Abs(p.x) - (halfW - r), Mathf.Abs(p.y) - (halfH - r));
            float outDist = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude;
            float inDist = Mathf.Min(Mathf.Max(q.x, q.y), 0f);
            return outDist + inDist - r;
        }

        static float SdRoundedBoxOutline(Vector2 p, float halfW, float halfH, float r, float halfThickness)
        {
            return Mathf.Abs(SdRoundedBox(p, halfW, halfH, r)) - halfThickness;
        }

        static float SdTriangle(Vector2 p, Vector2 p0, Vector2 p1, Vector2 p2)
        {
            Vector2 e0 = p1 - p0;
            Vector2 e1 = p2 - p1;
            Vector2 e2 = p0 - p2;

            Vector2 v0 = p - p0;
            Vector2 v1 = p - p1;
            Vector2 v2 = p - p2;

            Vector2 pq0 = v0 - e0 * Mathf.Clamp01(Vector2.Dot(v0, e0) / Mathf.Max(1e-6f, Vector2.Dot(e0, e0)));
            Vector2 pq1 = v1 - e1 * Mathf.Clamp01(Vector2.Dot(v1, e1) / Mathf.Max(1e-6f, Vector2.Dot(e1, e1)));
            Vector2 pq2 = v2 - e2 * Mathf.Clamp01(Vector2.Dot(v2, e2) / Mathf.Max(1e-6f, Vector2.Dot(e2, e2)));

            float s = Mathf.Sign(e0.x * e2.y - e0.y * e2.x);
            Vector2 d0 = new Vector2(Vector2.Dot(pq0, pq0), s * (v0.x * e0.y - v0.y * e0.x));
            Vector2 d1 = new Vector2(Vector2.Dot(pq1, pq1), s * (v1.x * e1.y - v1.y * e1.x));
            Vector2 d2 = new Vector2(Vector2.Dot(pq2, pq2), s * (v2.x * e2.y - v2.y * e2.x));

            float minSq = Mathf.Min(d0.x, Mathf.Min(d1.x, d2.x));
            float minW = Mathf.Min(d0.y, Mathf.Min(d1.y, d2.y));
            return -Mathf.Sqrt(minSq) * Mathf.Sign(minW);
        }

        static float SdArc(Vector2 p, float r, float startRad, float endRad, float halfThickness)
        {
            float angle = Mathf.Atan2(p.y, p.x);
            if (angle < 0f) angle += Mathf.PI * 2f;

            float span = endRad - startRad;
            float rel = angle - startRad;
            while (rel < 0f) rel += Mathf.PI * 2f;
            while (rel >= Mathf.PI * 2f) rel -= Mathf.PI * 2f;

            if (rel <= span)
                return Mathf.Abs(p.magnitude - r) - halfThickness;

            Vector2 pStart = new Vector2(Mathf.Cos(startRad), Mathf.Sin(startRad)) * r;
            Vector2 pEnd = new Vector2(Mathf.Cos(endRad), Mathf.Sin(endRad)) * r;
            float dStart = (p - pStart).magnitude - halfThickness;
            float dEnd = (p - pEnd).magnitude - halfThickness;
            return Mathf.Min(dStart, dEnd);
        }

        static float SdEllipseApprox(Vector2 p, float a, float b)
        {
            float nx = p.x / Mathf.Max(1e-5f, a);
            float ny = p.y / Mathf.Max(1e-5f, b);
            float f = Mathf.Sqrt(nx * nx + ny * ny) - 1f;
            float gx = nx / Mathf.Max(1e-5f, a);
            float gy = ny / Mathf.Max(1e-5f, b);
            float grad = Mathf.Sqrt(gx * gx + gy * gy);
            return grad > 1e-5f ? (f / grad) : p.magnitude;
        }
    }
}

