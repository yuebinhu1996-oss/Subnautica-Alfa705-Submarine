using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// USER-FIX-110: Unified Subnautica 2.0 (Living Large) Vanilla uGUI Theme & Runtime Asset Harvester.
    /// Eliminates all legacy Unity IMGUI (OnGUI), Arial.ttf, and 3D TextMesh usages in favor of
    /// Unknown Worlds' native TMP_FontAsset (Aller SDF + CJK fallback), SpriteManager icons,
    /// 9-slice rounded Alterra glass panels/bezels, Radial360 ring gauges, and harvested HUD templates.
    /// </summary>
    public static class AlfaVanillaUiTheme
    {
        // ── Official Alterra Teal-Glass Color Palette ──
        public static readonly Color PanelDeepBg = new Color(0.020f, 0.095f, 0.149f, 0.94f);
        public static readonly Color PanelGlassFill = new Color(0.035f, 0.145f, 0.220f, 0.88f);
        public static readonly Color HeaderBarFill = new Color(0.045f, 0.205f, 0.305f, 0.92f);
        public static readonly Color CardIdleFill = new Color(0.043f, 0.180f, 0.265f, 0.84f);
        public static readonly Color CardHoverFill = new Color(0.085f, 0.340f, 0.465f, 0.94f);
        public static readonly Color CardActiveFill = new Color(0.110f, 0.455f, 0.595f, 0.96f);

        public static readonly Color RimCyan = new Color(0.173f, 0.902f, 1.000f, 0.88f);
        public static readonly Color RimHoverBright = new Color(0.520f, 0.980f, 1.000f, 1.00f);
        public static readonly Color RimDim = new Color(0.140f, 0.520f, 0.660f, 0.48f);

        public static readonly Color TextBright = new Color(0.930f, 0.990f, 1.000f, 1.00f);
        public static readonly Color TextCyan = new Color(0.280f, 0.925f, 1.000f, 1.00f);
        public static readonly Color TextMuted = new Color(0.560f, 0.790f, 0.865f, 0.92f);
        public static readonly Color AccentEmerald = new Color(0.180f, 0.950f, 0.620f, 1.00f);
        public static readonly Color AccentAmber = new Color(1.000f, 0.740f, 0.180f, 1.00f);
        public static readonly Color AccentRed = new Color(1.000f, 0.270f, 0.240f, 1.00f);

        private static TMP_FontAsset _cachedVanillaTmpFont;
        private static Sprite _roundedPanelSprite;
        private static Sprite _roundedOutlineSprite;
        private static Sprite _pillSprite;
        private static Sprite _radialRingSprite;
        private static Sprite _pingRingSprite;
        private static Sprite _solidDiscSprite;

        /// <summary>
        /// Harvests Subnautica's native Aller SDF TMP_FontAsset (including full CJK/Cyrillic fallback tables).
        /// </summary>
        public static TMP_FontAsset GetSubnauticaTmpFont()
        {
            if (_cachedVanillaTmpFont != null)
            {
                return _cachedVanillaTmpFont;
            }

            try
            {
                if (HandReticle.main != null && HandReticle.main.compTextHand != null && HandReticle.main.compTextHand.font != null)
                {
                    _cachedVanillaTmpFont = HandReticle.main.compTextHand.font;
                    return _cachedVanillaTmpFont;
                }

                if (uGUI_PDA.main != null && uGUI_PDA.main.backButtonText != null && uGUI_PDA.main.backButtonText.font != null)
                {
                    _cachedVanillaTmpFont = uGUI_PDA.main.backButtonText.font;
                    return _cachedVanillaTmpFont;
                }

                if (uGUI_CameraCyclops.main != null && uGUI_CameraCyclops.main.textTitle != null && uGUI_CameraCyclops.main.textTitle.font != null)
                {
                    _cachedVanillaTmpFont = uGUI_CameraCyclops.main.textTitle.font;
                    return _cachedVanillaTmpFont;
                }

                if (AlfaVanillaReuseLibrary.CachedCyclopsPrefab != null)
                {
                    TextMeshProUGUI cycTmp = AlfaVanillaReuseLibrary.CachedCyclopsPrefab.GetComponentInChildren<TextMeshProUGUI>(true);
                    if (cycTmp != null && cycTmp.font != null)
                    {
                        _cachedVanillaTmpFont = cycTmp.font;
                        return _cachedVanillaTmpFont;
                    }
                }
            }
            catch { }

            return TMP_Settings.defaultFontAsset;
        }

        public static void ApplyTmpFont(TMP_Text textComp)
        {
            if (textComp == null) return;
            TMP_FontAsset font = GetSubnauticaTmpFont();
            if (font != null && textComp.font != font)
            {
                textComp.font = font;
            }
        }

        public static TextMeshProUGUI CreateTmpText(
            Transform parent,
            string name,
            string text,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment = TextAlignmentOptions.Center,
            FontStyles fontStyle = FontStyles.Normal,
            bool raycastTarget = false)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = GetSubnauticaTmpFont();
            if (font != null)
            {
                tmp.font = font;
            }
            tmp.text = text ?? string.Empty;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.fontStyle = fontStyle;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = raycastTarget;
            return tmp;
        }

        /// <summary>
        /// Crisp anti-aliased 64x64 9-slice rounded rectangle sprite (corner radius 12px, border 16px).
        /// Pure white RGB so Image.color tints accurately to any Alterra glass shade.
        /// </summary>
        public static Sprite GetRoundedPanelSprite()
        {
            if (_roundedPanelSprite != null) return _roundedPanelSprite;
            _roundedPanelSprite = BuildSdfRoundedRectSprite("Alfa_AlterraRoundedFill_9Slice", 64, 12f, 0f);
            return _roundedPanelSprite;
        }

        /// <summary>
        /// Crisp anti-aliased 64x64 9-slice rounded bezel border sprite (corner radius 12px, stroke 2.4px, border 16px).
        /// </summary>
        public static Sprite GetRoundedOutlineSprite()
        {
            if (_roundedOutlineSprite != null) return _roundedOutlineSprite;
            _roundedOutlineSprite = BuildSdfRoundedRectSprite("Alfa_AlterraRoundedRim_9Slice", 64, 12f, 2.4f);
            return _roundedOutlineSprite;
        }

        /// <summary>
        /// Capsule / pill-shaped 9-slice rounded sprite (corner radius 20px, border 22px).
        /// </summary>
        public static Sprite GetPillSprite()
        {
            if (_pillSprite != null) return _pillSprite;
            _pillSprite = BuildSdfRoundedRectSprite("Alfa_AlterraPill_9Slice", 64, 20f, 0f, 22f);
            return _pillSprite;
        }

        /// <summary>
        /// 128x128 anti-aliased circular gauge ring sprite for Image.Type.Filled (Radial360).
        /// </summary>
        public static Sprite GetRadialRingSprite()
        {
            if (_radialRingSprite != null) return _radialRingSprite;
            _radialRingSprite = BuildSdfCircleRingSprite("Alfa_AlterraRadialRing_128", 128, 0.74f, 0.94f);
            return _radialRingSprite;
        }

        /// <summary>
        /// 96x96 anti-aliased thin target/ping reticle ring sprite (matches uGUI_ResourceTracker blip ring).
        /// </summary>
        public static Sprite GetPingRingSprite()
        {
            if (_pingRingSprite != null) return _pingRingSprite;
            _pingRingSprite = BuildSdfCircleRingSprite("Alfa_AlterraPingRing_96", 96, 0.78f, 0.93f);
            return _pingRingSprite;
        }

        /// <summary>
        /// 64x64 anti-aliased solid circular disc sprite.
        /// </summary>
        public static Sprite GetSolidDiscSprite()
        {
            if (_solidDiscSprite != null) return _solidDiscSprite;
            _solidDiscSprite = BuildSdfCircleRingSprite("Alfa_AlterraDisc_64", 64, 0.0f, 0.94f);
            return _solidDiscSprite;
        }

        /// <summary>
        /// Safely resolves a native Subnautica item/module/arm icon Sprite via SpriteManager.
        /// </summary>
        public static Sprite GetTechSprite(TechType techType)
        {
            if (techType == TechType.None)
            {
                return GetSolidDiscSprite();
            }

            try
            {
                Sprite fallback = SpriteManager.defaultSprite != null ? SpriteManager.defaultSprite : GetSolidDiscSprite();
                Sprite sp = SpriteManager.Get(techType, fallback);
                return sp != null ? sp : fallback;
            }
            catch
            {
                return GetSolidDiscSprite();
            }
        }

        /// <summary>
        /// Safely resolves Subnautica's circular/hex item background Sprite via SpriteManager.GetBackground.
        /// </summary>
        public static Sprite GetTechBackgroundSprite(TechType techType)
        {
            try
            {
                Sprite bg = SpriteManager.GetBackground(techType);
                if (bg != null) return bg;
            }
            catch { }

            return GetSolidDiscSprite();
        }

        /// <summary>
        /// Harvests uGUI_ResourceTracker's blip template GameObject if initialized in uGUI.main.
        /// </summary>
        public static GameObject GetResourceTrackerBlipTemplate()
        {
            try
            {
                if (uGUI.main != null)
                {
                    uGUI_ResourceTracker tracker = uGUI.main.GetComponentInChildren<uGUI_ResourceTracker>(true);
                    if (tracker != null && tracker.blip != null)
                    {
                        return tracker.blip;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Harvests CyclopsHelmHUDManager from the cached Cyclops prefab if loaded.
        /// </summary>
        public static CyclopsHelmHUDManager GetCyclopsHelmHudTemplate()
        {
            try
            {
                if (AlfaVanillaReuseLibrary.CachedCyclopsPrefab != null)
                {
                    return AlfaVanillaReuseLibrary.CachedCyclopsPrefab.GetComponentInChildren<CyclopsHelmHUDManager>(true);
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Harvests uGUI_SceneProgressBar's fill bar sprite if available, falling back to rounded panel sprite.
        /// </summary>
        public static Sprite GetSceneProgressBarSprite()
        {
            try
            {
                if (uGUI.main != null && uGUI.main.progressBar != null &&
                    uGUI.main.progressBar.loadingBar != null && uGUI.main.progressBar.loadingBar.sprite != null)
                {
                    return uGUI.main.progressBar.loadingBar.sprite;
                }
            }
            catch { }
            return GetRoundedPanelSprite();
        }

        /// <summary>
        /// Creates a 9-slice Alterra rounded glass panel with an inner/outer glowing 9-slice rounded rim.
        /// </summary>
        public static Image CreateAlterraGlassCard(
            Transform parent,
            string name,
            Color fillColor,
            Color rimColor,
            out Image rimImage,
            bool raycastTarget = false)
        {
            GameObject cardGo = new GameObject(name);
            cardGo.transform.SetParent(parent, false);
            RectTransform rt = cardGo.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            Image fill = cardGo.AddComponent<Image>();
            fill.sprite = GetRoundedPanelSprite();
            fill.type = Image.Type.Sliced;
            fill.color = fillColor;
            fill.raycastTarget = raycastTarget;

            GameObject rimGo = new GameObject("Rim");
            rimGo.transform.SetParent(cardGo.transform, false);
            RectTransform rimRt = rimGo.AddComponent<RectTransform>();
            rimRt.anchorMin = Vector2.zero;
            rimRt.anchorMax = Vector2.one;
            rimRt.offsetMin = Vector2.zero;
            rimRt.offsetMax = Vector2.zero;

            rimImage = rimGo.AddComponent<Image>();
            rimImage.sprite = GetRoundedOutlineSprite();
            rimImage.type = Image.Type.Sliced;
            rimImage.color = rimColor;
            rimImage.raycastTarget = false;

            return fill;
        }

        private static Sprite BuildSdfRoundedRectSprite(string name, int size, float cornerRadius, float ringThickness, float sliceBorder = 16f)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name + "_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color32[] pixels = new Color32[size * size];
            float half = size * 0.5f;
            float bx = half - 1.5f - cornerRadius;
            float by = half - 1.5f - cornerRadius;

            for (int y = 0; y < size; y++)
            {
                float py = (y + 0.5f) - half;
                for (int x = 0; x < size; x++)
                {
                    float px = (x + 0.5f) - half;
                    float qx = Mathf.Abs(px) - bx;
                    float qy = Mathf.Abs(py) - by;
                    float outside = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                    float inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
                    float sdf = outside + inside - cornerRadius;

                    float alpha;
                    if (ringThickness <= 0.001f)
                    {
                        alpha = Mathf.Clamp01(0.5f - sdf);
                    }
                    else
                    {
                        float outerA = Mathf.Clamp01(0.5f - sdf);
                        float innerA = Mathf.Clamp01(0.5f - (sdf + ringThickness));
                        alpha = Mathf.Clamp01(outerA - innerA);
                    }

                    byte aByte = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, aByte);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);

            Sprite sp = Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                new Vector4(sliceBorder, sliceBorder, sliceBorder, sliceBorder));
            sp.name = name;
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        private static Sprite BuildSdfCircleRingSprite(string name, int size, float innerRadiusNorm, float outerRadiusNorm)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name + "_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color32[] pixels = new Color32[size * size];
            float half = size * 0.5f;
            float rOuter = outerRadiusNorm * half;
            float rInner = innerRadiusNorm * half;

            for (int y = 0; y < size; y++)
            {
                float dy = (y + 0.5f) - half;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float outerA = Mathf.Clamp01(0.65f - (r - rOuter));
                    float innerA = innerRadiusNorm <= 0.001f ? 0f : Mathf.Clamp01(0.65f - (r - rInner));
                    float alpha = Mathf.Clamp01(outerA - innerA);
                    byte aByte = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, aByte);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);

            Sprite sp = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            sp.name = name;
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }
    }
}
