using System;
using System.Collections.Generic;
using HarmonyLib;
using Nautilus.Handlers;
using UnityEngine;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// [B3-02 / B4-06 / NEXT-03 / NEXT-28] Centralized Bilingual (Chinese / English) Localization &amp; Custom PingType Registry
    /// for Project 705 Alfa-Class Submarine. Automatically adapts all uGUI panels, HandReticle prompts,
    /// subtitles, and KUKA/Docking state names to Subnautica's active client language in real time, and provides
    /// an anti-aliased transparent-background Alfa-705 teardrop silhouette sprite for HUD Ping beacons.
    /// </summary>
    public static class AlfaLoc
    {
        private static bool _registered;
        private static bool _pingSpriteRegistered;
        private static Sprite _cachedAlfaPingSprite;
        private static readonly Dictionary<string, (string en, string zh)> _table = new Dictionary<string, (string en, string zh)>(StringComparer.OrdinalIgnoreCase);

        public const string CustomPingTypeName = "Alfa705Submarine";
        public static PingType CustomAlfaPingType { get; private set; } = PingType.Cyclops;

        public static bool IsRussianLanguage()
        {
            string lang = Language.main != null ? Language.main.GetCurrentLanguage() : null;
            return string.Equals(lang, "Russian", StringComparison.OrdinalIgnoreCase)
                || string.Equals(lang, "Русский", StringComparison.OrdinalIgnoreCase) || lang == "ru" || lang == "ru-RU";
        }

        public static string Pick(string en, string zh, string ru) =>
            IsRussianLanguage() ? ru : Pick(en, zh);

        public static bool IsChineseLanguage()
        {
            try
            {
                string lang = Language.main != null ? Language.main.GetCurrentLanguage() : null;
                if (!string.IsNullOrEmpty(lang))
                {
                    return lang.IndexOf("Chin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           lang.IndexOf("中文", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Inline bilingual selector ("EN", "中文") for rapid UI / Reticle rendering without key ceremony.
        /// </summary>
        public static string Pick(string en, string zh)
        {
            return IsChineseLanguage() ? (zh ?? en) : (en ?? zh);
        }

        public static void RegisterAll(Sprite customPingSprite = null)
        {
            if (_registered)
            {
                if (customPingSprite != null || !_pingSpriteRegistered)
                {
                    EnsurePingSpriteRegistered(customPingSprite);
                }
                return;
            }
            _registered = true;
            Reg("Alfa_MedKitProduction", "First-aid kit production", "急救包生产进度", "Изготовление аптечки");

            // Submarine Identity & Encyclopedia
            Reg("AlfaSubmarine", "Project 705 Alfa-Class Submarine", "705工程“阿尔法级”核动力移动基地潜艇");
            Reg("Tooltip_AlfaSubmarine",
                "60m titanium-hulled Alterra flagship mobile base with 6 vectored pump-jets, hemispherical AR bridge, 150 E/s nuclear reactor, 30-bay KUKA smart warehouse, twin 2x8 revolver torpedoes, and dual Prawn/Seamoth bays.",
                "60米钛合金旗舰移动深海基地：配备6组全向矢量泵喷推进器、半球全息球幕舰桥、150电/秒液态金属核反应堆、30柜KUKA智能物流仓、双8联装左轮鱼雷及海虾/海蛾双机库。");

            // Bridge & Helm HUD (NEXT-03: dedicated Alfa-Class Customization prompt & title, zero Cyclops text!)
            Reg("Alfa_SubNameConsole", "Alfa-Class Customization", "阿尔法级自定义");
            Reg("Alfa_Helm_WingHeader", "ALFA-705 UNIFIED PROPULSION & TACTICAL", "阿尔法-705 推进与战术主控台");
            Reg("Alfa_Helm_WallHeader", "DAMAGE CONTROL & ILLUMINATION", "应急损管与光学照明总线");
            Reg("Alfa_Helm_Offline", "OFFLINE — 0% POWER", "电力中断 — 0% 离线待机");
            Reg("Alfa_Preset_Alterra", "ALTERRA", "阿尔特拉标准");
            Reg("Alfa_Preset_Stealth", "STEALTH", "深渊隐身黑");
            Reg("Alfa_Preset_Arctic", "ARCTIC", "极地科考白");
            Reg("Alfa_Preset_Proj705", "PROJ-705", "705钛金灰");

            // Scanner Room
            Reg("Alfa_Scanner_Header", "SCANNER ROOM  //  TACTICAL RESOURCE ARRAY", "移动扫描室  //  相控阵资源探测阵列");
            Reg("Alfa_Scanner_AutoBiome", "AUTO-BIOME", "生态优选");
            Reg("Alfa_Scanner_DrillOnly", "LARGE VEINS", "仅看大矿脉");
            Reg("Alfa_Scanner_PromptScan", "Scan {0}", "扫描 {0}");
            Reg("Alfa_Scanner_PromptCancel", "Cancel {0} Scan", "停止扫描 {0}");

            // Smart Logistics Network
            Reg("Alfa_Logistics_Header", "PROJECT 705 ALFA-CLASS  //  SMART LOGISTICS NETWORK", "阿尔法-705  //  全艇智能自动化物流网络");
            Reg("Alfa_Logistics_FilterHint", "Filter stocked items...", "输入名称筛选全艇库存物资...");
            Reg("Alfa_Logistics_PullPinned", "PULL PINNED RECIPE", "提取钉选配方材料");
            Reg("Alfa_Logistics_Staging", "STAGING BUFFER (PDA)", "自动入库缓存仓 (PDA)");
            Reg("Alfa_Logistics_DepositAll", "DEPOSIT ALL", "一键存入杂物");
            Reg("Alfa_Logistics_AutoSort", "AUTO-SORT", "智能归类整理");

            // Prawn & Seamoth Bays
            Reg("Alfa_Prawn_StorageHeader", "EXOSUIT CARGO STORAGE", "海虾号机甲货舱存储");
            Reg("Alfa_Prawn_StatusHeader", "SPHERICAL DOCKING BAY  //  LAUNCH & TELEMETRY", "球形停靠船坞  //  弹射投放与遥测");
            Reg("Alfa_Prawn_UpgradeHeader", "EXOSUIT MODULES & ARM RACK", "海虾号升级模块与机械臂整备架");
            Reg("Alfa_Prawn_OffloadHint", "[LMB] Open Cargo (PDA)  •  [R] Offload All to Smart Warehouse", "[左键] 打开机甲货舱 (PDA)  •  [R] 一键抽吸全部矿石入智能仓库");

            // Voice Subtitles
            Reg("Alfa_Sub_Welcome", "Welcome aboard, Captain. All systems online.", "欢迎登舰，舰长。全艇系统在线就绪。");
            Reg("Alfa_Sub_NoPower", "Warning: Main reactor and keel battery bank depleted. Emergency lighting only.", "警告：主核反应堆与龙骨电池组已耗尽，仅维持应急微光。");
            Reg("Alfa_Sub_SilentOn", "Rigging for silent running. Acoustic signature minimized.", "进入静默潜航模式，声学特征已降至最低。");
            Reg("Alfa_Sub_SilentOff", "Silent running disengaged. Normal shipboard operations resumed.", "静默潜航已解除，恢复常规航行照明。");
            Reg("Alfa_Sub_AnchorOn", "Deploying hydraulic seabed mooring skids. Locking +6.5m keel clearance.", "正在展开液压海底驻泊支腿，锁定龙骨净空 6.5 米。");
            Reg("Alfa_Sub_AnchorOff", "Retracting seabed mooring skids. Vectored pump-jets standing by.", "正在收起海底驻泊支腿，全向矢量泵喷推进待命。");
            Reg("Alfa_Sub_ShoreSupply", "Wireless shore-power link established. Supplying nearby seabase at 60 E/s.", "无线岸电激光链路已建立，正以 60 电/秒向邻近海基地供电。");
            Reg("Alfa_Sub_PrawnDocked", "Exosuit secured in spherical bay. Auto-repair and fast charging engaged.", "海虾号已在球形船坞锁紧就绪，自动维修与快充已启动。");
            Reg("Alfa_Sub_SeamothDocked", "Seamoth secured in ventral bay. Hull pressure shielding active.", "海蛾号已在腹部船坞锁紧，深渊耐压壳体庇护已激活。");

            // Register custom PingType ("Alfa705Submarine") + transparent silhouette Sprite for HUD & PDA Beacon Manager [B4-06 / NEXT-28]
            try
            {
                if (EnumHandler.TryAddEntry<PingType>(CustomPingTypeName, out var builder))
                {
                    CustomAlfaPingType = builder.Value;
                    EnsurePingSpriteRegistered(customPingSprite);
                    LanguageHandler.SetLanguageLine(CustomPingTypeName, "Alfa-Class Submarine", "English");
                    LanguageHandler.SetLanguageLine(CustomPingTypeName, "Подлодка «Альфа»", "Russian");
                    LanguageHandler.SetLanguageLine(CustomPingTypeName, "阿尔法级核潜艇", "Chinese (Simplified)");
                    LanguageHandler.SetLanguageLine(CustomPingTypeName, "阿尔法级核潜艇", "Chinese");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaLoc] Custom PingType registration fallback to Cyclops: {ex.Message}");
                CustomAlfaPingType = PingType.Cyclops;
            }
        }

        public static void EnsurePingSpriteRegistered(Sprite customPingSprite = null)
        {
            try
            {
                Sprite pingSprite = customPingSprite != null ? customPingSprite : GetOrCreateAlfaPingSilhouetteSprite();
                if (pingSprite != null && (!_pingSpriteRegistered || customPingSprite != null))
                {
                    _cachedAlfaPingSprite = pingSprite;
                    SpriteHandler.RegisterSprite(SpriteManager.Group.Pings, CustomPingTypeName, pingSprite);
                    _pingSpriteRegistered = true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaLoc] Non-fatal Ping sprite registration warning: {ex.Message}");
            }
        }

        /// <summary>
        /// NEXT-28: Procedurally synthesizes a crisp 256x256 anti-aliased white silhouette Sprite (RGB=1, Alpha=0 background,
        /// smooth SDF contour Alpha for hull) of the Project 705 "Alfa-Class" (Lira) teardrop submarine side profile so
        /// Subnautica's uGUI_Pings renders a sharp tinted submarine icon instead of SpriteManager.defaultSprite's solid square.
        /// </summary>
        public static Sprite GetOrCreateAlfaPingSilhouetteSprite()
        {
            if (_cachedAlfaPingSprite != null && _cachedAlfaPingSprite.texture != null)
            {
                return _cachedAlfaPingSprite;
            }

            const int size = 256;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true)
            {
                name = "Alfa705_PingBeacon_Silhouette_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var pixels = new Color32[size * size];

            static float DistSegment(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 ab = b - a;
                float denom = Vector2.Dot(ab, ab);
                float t = denom > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / denom) : 0f;
                return Vector2.Distance(p, a + ab * t);
            }

            // Normalized [0..1] coordinates: x = stern (0.06) -> bow (0.94), y = bottom (0) -> top (1)
            const float hullCenterY = 0.455f;
            const float xStern = 0.085f;
            const float xBow = 0.925f;
            const float maxHalfH = 0.096f;
            float invScale = size;

            for (int py = 0; py < size; py++)
            {
                float ny = (py + 0.5f) / size;
                for (int px = 0; px < size; px++)
                {
                    float nx = (px + 0.5f) / size;
                    Vector2 p = new Vector2(nx, ny);

                    // 1. Streamlined Project 705 teardrop pressure hull SDF
                    float sdfHull;
                    if (nx >= xStern && nx <= xBow)
                    {
                        float halfH;
                        if (nx > 0.72f)
                        {
                            // Parabolic / elliptical hemispherical AR bow nose
                            float u = Mathf.Clamp01((nx - 0.72f) / (xBow - 0.72f));
                            halfH = maxHalfH * Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
                        }
                        else if (nx < 0.34f)
                        {
                            // Hydrodynamic tapered stern cone ending at shrouded pump-jet hub
                            float u = Mathf.Clamp01((0.34f - nx) / (0.34f - xStern));
                            halfH = maxHalfH * Mathf.Lerp(1.0f, 0.24f, Mathf.Pow(u, 1.35f));
                        }
                        else
                        {
                            halfH = maxHalfH;
                        }
                        sdfHull = Mathf.Abs(ny - hullCenterY) - halfH;
                    }
                    else if (nx < xStern)
                    {
                        sdfHull = Vector2.Distance(p, new Vector2(xStern, hullCenterY)) - maxHalfH * 0.24f;
                    }
                    else
                    {
                        // Smooth exterior distance past bow nose tip (x > xBow -> strictly outside > 0, zero nose bump!)
                        float dxBow = nx - xBow;
                        float dyBow = ny - hullCenterY;
                        sdfHull = Mathf.Sqrt(dxBow * dxBow + dyBow * dyBow);
                    }

                    // 2. Signature Alfa-705 swept blended "limousine" Conning Sail (x in [0.425, 0.715], negative SDF inside!)
                    float sdfSail = 9f;
                    if (nx >= 0.42f && nx <= 0.72f && ny >= hullCenterY)
                    {
                        // Smoothly raked leading edge & faired trailing fillet dipping cleanly inside hull spine
                        float uLead = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((0.715f - nx) / 0.105f));
                        float uTrail = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((nx - 0.425f) / 0.135f));
                        float sailProfile = uLead * uTrail;
                        if (sailProfile > 0.005f)
                        {
                            float sailTop = hullCenterY + maxHalfH * 0.78f + 0.125f * sailProfile;
                            float edgeIn = Mathf.Min(nx - 0.425f, 0.715f - nx);
                            sdfSail = Mathf.Max(ny - sailTop, -edgeIn);
                        }
                    }

                    // 3. Optronic periscope & radar mast atop the Conning Sail
                    float sdfMast1 = DistSegment(p, new Vector2(0.585f, hullCenterY + maxHalfH + 0.07f), new Vector2(0.585f, 0.725f)) - 0.0105f;
                    float sdfMastPod = Vector2.Distance(p, new Vector2(0.592f, 0.728f)) - 0.015f;
                    float sdfMast2 = DistSegment(p, new Vector2(0.545f, hullCenterY + maxHalfH + 0.06f), new Vector2(0.545f, 0.685f)) - 0.008f;

                    // 4. Stern cruciform stabilizer fins + shrouded pump-jet duct ring + forward bow dive plane
                    float sdfUpperFin = DistSegment(p, new Vector2(0.175f, hullCenterY + 0.03f), new Vector2(0.105f, hullCenterY + 0.132f)) - 0.018f;
                    float sdfLowerFin = DistSegment(p, new Vector2(0.175f, hullCenterY - 0.03f), new Vector2(0.105f, hullCenterY - 0.126f)) - 0.017f;
                    float sdfPumpRing = DistSegment(p, new Vector2(0.082f, hullCenterY - 0.064f), new Vector2(0.082f, hullCenterY + 0.064f)) - 0.013f;
                    float sdfBowPlane = DistSegment(p, new Vector2(0.755f, hullCenterY + 0.012f), new Vector2(0.815f, hullCenterY + 0.012f)) - 0.010f;

                    float sdfSub = Mathf.Min(
                        Mathf.Min(sdfHull, sdfSail),
                        Mathf.Min(
                            Mathf.Min(sdfMast1, Mathf.Min(sdfMastPod, sdfMast2)),
                            Mathf.Min(Mathf.Min(sdfUpperFin, sdfLowerFin), sdfPumpRing)));

                    // 5. Crisp vanilla-style negative-space interior cut lines (AR bow dome window + longitudinal deck chine + sail window)
                    //    so the HUD silhouette reads unmistakably as a detailed Alterra flagship submarine rather than a flat blob!
                    float cutChine = DistSegment(p, new Vector2(0.22f, hullCenterY - 0.012f), new Vector2(0.76f, hullCenterY - 0.012f)) - 0.0085f;
                    float cutBowViewport = Mathf.Max(
                        Mathf.Abs(Vector2.Distance(p, new Vector2(0.795f, hullCenterY + 0.016f)) - 0.066f) - 0.011f,
                        0.825f - nx);
                    float cutSailSlot = DistSegment(p, new Vector2(0.565f, hullCenterY + maxHalfH + 0.052f), new Vector2(0.648f, hullCenterY + maxHalfH + 0.048f)) - 0.0085f;
                    // Re-add raised bow dive plane fin cleanly over the chine groove
                    float cuts = Mathf.Min(cutChine, Mathf.Min(cutBowViewport, cutSailSlot));
                    float sdfFinal = Mathf.Min(Mathf.Max(sdfSub, -cuts), sdfBowPlane * 1.15f < -0.001f ? sdfBowPlane : 9f);

                    // Convert normalized SDF to pixel distance & smooth 1.4px anti-aliased alpha ramp
                    float pxDist = sdfFinal * invScale;
                    float alpha01 = Mathf.Clamp01(0.5f - pxDist / 1.45f);

                    // Strictly RGB = (255, 255, 255) on ALL pixels (even Alpha = 0!) so mipmaps & bilinear filtering NEVER bleed dark edges
                    byte aByte = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha01 * 255f), 0, 255);
                    pixels[py * size + px] = new Color32(255, 255, 255, aByte);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: true, makeNoLongerReadable: false);

            Sprite sprite = Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect);
            sprite.name = "Alfa705Submarine_PingSprite";
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _cachedAlfaPingSprite = sprite;
            return sprite;
        }

        internal static bool IsAlfaPingKey(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (string.Equals(name, CustomPingTypeName, StringComparison.OrdinalIgnoreCase)) return true;
            if (CustomAlfaPingType != PingType.Cyclops &&
                (string.Equals(name, CustomAlfaPingType.ToString(), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(name, ((int)CustomAlfaPingType).ToString(), StringComparison.Ordinal)))
            {
                return true;
            }
            return false;
        }

        public static void Reg(string key, string en, string zh, string ru)
        {
            AlfaRussian.Lines[key] = ru;
            Reg(key, en, zh);
        }

        public static void Reg(string key, string en, string zh)
        {
            _table[key] = (en, zh);
            try
            {
                LanguageHandler.SetLanguageLine(key, en, "English");
                if (AlfaRussian.Lines.TryGetValue(key, out var russian)) LanguageHandler.SetLanguageLine(key, russian, "Russian");
                LanguageHandler.SetLanguageLine(key, zh, "Chinese (Simplified)");
                LanguageHandler.SetLanguageLine(key, zh, "Chinese");
            }
            catch { }
        }

        public static string Get(string key)
        {
            if (_table.TryGetValue(key, out var pair))
            {
                if (IsRussianLanguage() && AlfaRussian.Lines.TryGetValue(key, out var russian)) return russian;
                return IsChineseLanguage() ? pair.zh : pair.en;
            }
            try
            {
                if (Language.main != null && Language.main.Contains(key))
                    return Language.main.Get(key);
            }
            catch { }
            return key;
        }

        public static string Format(string key, params object[] args)
        {
            try
            {
                return string.Format(Get(key), args);
            }
            catch
            {
                return Get(key);
            }
        }

        public static string FormatKukaState(string rawStateName)
        {
            if (IsRussianLanguage())
            {
                switch (rawStateName)
                {
                    case "Idle": return "Ожидание";
                    case "MovingToSource": return "Перемещение к ячейке";
                    case "OpeningSourceDoor": return "Открытие ячейки";
                    case "PickingCrate": return "Захват груза";
                    case "ClosingSourceDoor": return "Закрытие ячейки";
                    case "MovingToDest": return "Доставка груза";
                    default: return rawStateName ?? "Ожидание";
                }
            }
            if (!IsChineseLanguage())
            {
                switch (rawStateName)
                {
                    case "Idle": return "Standby";
                    case "MovingToSource": return "Slewing to Locker";
                    case "OpeningSourceDoor": return "Opening Bay Door";
                    case "PickingCrate": return "Retrieving Cargo Pod";
                    case "ClosingSourceDoor": return "Sealing Bay Door";
                    case "MovingToDest": return "Delivering Cargo";
                    default: return rawStateName ?? "Standby";
                }
            }
            else
            {
                switch (rawStateName)
                {
                    case "Idle": return "待命就绪";
                    case "MovingToSource": return "滑行前往目标货柜";
                    case "OpeningSourceDoor": return "开启单格舱门";
                    case "PickingCrate": return "抓取物资单元";
                    case "ClosingSourceDoor": return "闭锁复位舱门";
                    case "MovingToDest": return "输送物资至终端";
                    default: return rawStateName ?? "待命就绪";
                }
            }
        }
    }

    /// <summary>
    /// NEXT-28: Belt-and-suspenders Harmony hook ensuring SpriteManager.Get(SpriteManager.Group.Pings, "Alfa705Submarine")
    /// ALWAYS resolves to our anti-aliased transparent-background Alfa-705 submarine silhouette Sprite and NEVER falls back
    /// to SpriteManager.defaultSprite (solid white Alpha=1 square).
    /// </summary>
    [HarmonyPatch(typeof(SpriteManager))]
    internal static class AlfaPingSpriteGuaranteePatch
    {
        [HarmonyPostfix]
        [HarmonyPatch(nameof(SpriteManager.Get), typeof(SpriteManager.Group), typeof(string), typeof(Sprite))]
        private static void GetGroupSpritePostfix(SpriteManager.Group group, string name, ref Sprite __result)
        {
            if (group != SpriteManager.Group.Pings) return;
            if (!AlfaLoc.IsAlfaPingKey(name)) return;

            if (__result == null || __result == SpriteManager.defaultSprite || __result.texture == Texture2D.whiteTexture)
            {
                __result = AlfaLoc.GetOrCreateAlfaPingSilhouetteSprite();
            }
        }
    }
}
