using System;
using System.Collections.Generic;
using Nautilus.Handlers;
using UnityEngine;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// [B3-02 / B4-06] Centralized Bilingual (Chinese / English) Localization & Custom PingType Registry
    /// for Project 705 Alfa-Class Submarine. Automatically adapts all uGUI panels, HandReticle prompts,
    /// subtitles, and KUKA/Docking state names to Subnautica's active client language in real time.
    /// </summary>
    public static class AlfaLoc
    {
        private static bool _registered;
        private static readonly Dictionary<string, (string en, string zh)> _table = new Dictionary<string, (string en, string zh)>(StringComparer.OrdinalIgnoreCase);

        public static PingType CustomAlfaPingType { get; private set; } = PingType.Cyclops;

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
            if (_registered) return;
            _registered = true;

            // Submarine Identity & Encyclopedia
            Reg("AlfaSubmarine", "Project 705 Alfa-Class Submarine", "705工程“阿尔法级”核动力移动基地潜艇");
            Reg("Tooltip_AlfaSubmarine",
                "60m titanium-hulled Alterra flagship mobile base with 6 vectored pump-jets, hemispherical AR bridge, 150 E/s nuclear reactor, 30-bay KUKA smart warehouse, twin 2x8 revolver torpedoes, and dual Prawn/Seamoth bays.",
                "60米钛合金旗舰移动深海基地：配备6组全向矢量泵喷推进器、半球全息球幕舰桥、150电/秒液态金属核反应堆、30柜KUKA智能物流仓、双8联装左轮鱼雷及海虾/海蛾双机库。");

            // Bridge & Helm HUD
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

            // Register custom PingType ("Alfa705Submarine") for distinct PDA Beacon Manager icon & label [B4-06]
            try
            {
                if (EnumHandler.TryAddEntry<PingType>("Alfa705Submarine", out var builder))
                {
                    CustomAlfaPingType = builder.Value;
                    if (customPingSprite != null)
                    {
                        SpriteHandler.RegisterSprite(SpriteManager.Group.Pings, "Alfa705Submarine", customPingSprite);
                    }
                    LanguageHandler.SetLanguageLine("Alfa705Submarine", "Alfa-Class Submarine", "English");
                    LanguageHandler.SetLanguageLine("Alfa705Submarine", "阿尔法级核潜艇", "Chinese (Simplified)");
                    LanguageHandler.SetLanguageLine("Alfa705Submarine", "阿尔法级核潜艇", "Chinese");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaLoc] Custom PingType registration fallback to Cyclops: {ex.Message}");
                CustomAlfaPingType = PingType.Cyclops;
            }
        }

        public static void Reg(string key, string en, string zh)
        {
            _table[key] = (en, zh);
            try
            {
                LanguageHandler.SetLanguageLine(key, en, "English");
                LanguageHandler.SetLanguageLine(key, zh, "Chinese (Simplified)");
                LanguageHandler.SetLanguageLine(key, zh, "Chinese");
            }
            catch { }
        }

        public static string Get(string key)
        {
            if (_table.TryGetValue(key, out var pair))
            {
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
}
