using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Nautilus.Assets;
using Nautilus.Assets.Gadgets;
using Nautilus.Crafting;
using Nautilus.Handlers;
using Nautilus.Utility;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    /// <summary>
    /// Registers the Project 705 Alfa-Class Mobile Base Submarine with Nautilus for
    /// Mobile Vehicle Bay (<c>CraftTree.Type.Constructor</c>) construction, PDA blueprint &amp;
    /// databank entry, <c>TechType AlfaSubmarine</c>, and exposes clean sync/async spawn APIs.
    /// </summary>
    public static class AlfaSubCraftable
    {
        public const string ClassId = "AlfaSubmarine";
        public const string DisplayName = "Project 705 Alfa-Class Submarine";
        public const float ConstructorBuildDurationSeconds = 60f;
        public const string Description =
            "60-meter titanium-hulled Alterra flagship mobile base featuring 6 vectored pump-jets with zero-radius turning, " +
            "double-height hemispherical AR bridge with AESA bow sonar, giant nuclear reactor + 1,113 4680 keel battery bank, " +
            "28-locker automated KUKA warehouse with exterior logistics chute, twin 2x8 revolver torpedo bays, and a D=5.8m Prawn Suit spherical docking bay.";

        public static TechType TechType { get; private set; }
        public static PrefabInfo PrefabInfo { get; private set; }
        public static CustomPrefab CustomPrefab { get; private set; }

        private static bool _registered;

        /// <summary>
        /// Registers the Alfa-Class Submarine blueprint, Mobile Vehicle Bay recipe, PDA encyclopedia
        /// entry, and prefab factory with Nautilus. Safe to call once from <c>Plugin.Awake()</c>.
        /// </summary>
        public static void Register()
        {
            if (_registered) return;
            _registered = true;

            Core.AlfaLoc.RegisterAll();
            Core.AlfaLoc.EnsurePingSpriteRegistered();

            Sprite icon = LoadOrFallbackIcon();

            PrefabInfo = PrefabInfo
                .WithTechType(
                    classId: ClassId,
                    displayName: DisplayName,
                    description: Description,
                    unlockAtStart: true)
                .WithIcon(icon);

            TechType = PrefabInfo.TechType;

            var prefab = new CustomPrefab(PrefabInfo);
            prefab.SetGameObject(AlfaPrefabBuilder.BuildPrefabAsync);

            var recipe = new RecipeData(new List<Ingredient>
            {
                new Ingredient(TechType.PlasteelIngot, 12),
                new Ingredient(TechType.EnameledGlass, 8),
                new Ingredient(TechType.AdvancedWiringKit, 4),
                new Ingredient(TechType.Lubricant, 6),
                new Ingredient(TechType.Lead, 12),
                new Ingredient(TechType.ReactorRod, 4)
            });

            prefab
                .SetRecipe(recipe)
                .WithFabricatorType(CraftTree.Type.Constructor)
                .WithStepsToFabricatorTab("Vehicles")
                .WithCraftingTime(ConstructorBuildDurationSeconds);

            prefab.SetPdaGroupCategory(TechGroup.Constructor, TechCategory.Constructor);
            prefab.Register();
            CustomPrefab = prefab;

            RegisterPdaDatabankEntry(icon);

            Plugin.Log?.LogInfo($"[AlfaSubCraftable] Registered TechType '{ClassId}' ({TechType}) on Mobile Vehicle Bay (Constructor/Vehicles) + PDA Databank.");
        }

        /// <summary>
        /// Clean synchronous spawn API for automated testing, console commands, or scripted spawns.
        /// Places the 60m submarine at <paramref name="worldPosition"/> / <paramref name="worldRotation"/>
        /// and ensures all <c>AlfaSubRig</c>, <c>MarmosetUBER</c>, and attached controllers are active.
        /// </summary>
        public static GameObject SpawnSubmarine(Vector3 worldPosition, Quaternion worldRotation)
        {
            GameObject sub = AlfaPrefabBuilder.BuildSubmarineInternal(worldPosition, worldRotation, active: true);

            var rig = sub.GetComponent<AlfaSubRig>();
            if (rig != null && rig.SkyApplier != null)
            {
                rig.SkyApplier.RefreshDirtySky();
            }

            Plugin.Log?.LogInfo(
                $"[AlfaSubCraftable] Spawned live Alfa-Class Submarine at {worldPosition} " +
                $"(meshes={rig?.LoadedMeshCount ?? 0}, mats={rig?.LoadedMaterialCount ?? 0}, marmoset={rig?.MarmosetMaterialCount ?? 0}).");

            return sub;
        }

        /// <summary>
        /// Coroutine spawn API that waits for Nautilus glass materials before instantiating.
        /// </summary>
        public static IEnumerator SpawnSubmarineAsync(Vector3 worldPosition, Quaternion worldRotation, Action<GameObject> onSpawned = null)
        {
            float waited = 0f;
            while (!MaterialUtils.IsReady && waited < 3.0f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            GameObject sub = SpawnSubmarine(worldPosition, worldRotation);
            onSpawned?.Invoke(sub);
        }

        private static Sprite LoadOrFallbackIcon()
        {
            try
            {
                string texDir = Path.Combine(AlfaPrefabBuilder.AssetRootDirectory, "textures_marmoset");
                string[] iconCandidates =
                {
                    Path.Combine(texDir, "decal_alfa_705_hero.png"),
                    Path.Combine(texDir, "ui_ar_dome_standby_cyan.png")
                };

                for (int i = 0; i < iconCandidates.Length; i++)
                {
                    if (File.Exists(iconCandidates[i]))
                    {
                        var sprite = ImageUtils.LoadSpriteFromFile(iconCandidates[i], TextureFormat.RGBA32);
                        if (sprite != null) return sprite;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaSubCraftable] Custom icon load failed, falling back to Cyclops icon: {ex.Message}");
            }

            return SpriteManager.Get(TechType.Cyclops);
        }

        private static void RegisterPdaDatabankEntry(Sprite popupIcon)
        {
            try
            {
                const string encyText =
                    "PROJECT 705 'ALFA-CLASS' MOBILE BASE SUBMARINE (ALTERRA DEEP-OCEAN VARIANT)\n\n" +
                    "Length: 60.0 m | Beam: 8.0 m | Height: 9.0 m (incl. Conning Tower) | Hull: Titanium-Alloy Double Pressure Hull\n\n" +
                    "KEY ARCHITECTURAL SYSTEMS:\n" +
                    "1. 6x 60-Degree Radial Vectored Pump-Jets: Independent gimbal nozzles enabling true 6DOF thrust and zero-radius in-place yaw turning.\n" +
                    "2. Double-Height Hemispherical AR Bridge & AESA Bow Sonar: 410-tile ceramic phased-array sonar behind optical sapphire bow glass, feeding a live panoramic AR dome around an auto-elevating sphere-center pilot pod.\n" +
                    "3. Hybrid Nuclear-Battery Power Grid: Aft integrated liquid-metal nuclear reactor (6 fuel rod silos) paired with 1,113 keel-mounted 4680 cells visible beneath the armored glass lower walkway + 8-slot Cyclops-compatible upgrade console.\n" +
                    "4. 20m Automated Logistics Warehouse: 28 super-deep Alterra lockers unified into a ship-wide inventory network, serviced by twin ceiling KUKA robotic arms and a transparent dual-hatch vertical pressurized logistics chute accessible from outside the hull.\n" +
                    "5. Twin 2x8 Skeletonized Revolver Torpedo Complex: 18-round forward bow torpedo battery (16 in drums and 2 in tubes) with rotating 45-degree drums.\n" +
                    "6. D=5.8m Prawn Suit Spherical Docking Bay: 3-door double-hull pressure lock and 4 extended docking arms with automated recharging and hull repair.";

                Texture2D encyImg = null;
                string imgPath = Path.Combine(AlfaPrefabBuilder.AssetRootDirectory, "textures_marmoset", "ui_ar_dome_standby_cyan.png");
                if (File.Exists(imgPath))
                {
                    encyImg = AlfaMaterialApplier.LoadTextureCached(imgPath);
                }

                PDAHandler.AddEncyclopediaEntry(
                    key: ClassId,
                    path: "Tech/Vehicles",
                    title: DisplayName,
                    desc: encyText,
                    image: encyImg,
                    popupImage: popupIcon,
                    unlockSound: null,
                    voiceLog: null);

                LanguageHandler.SetLanguageLine("Ency_" + ClassId, "Подводная лодка проекта 705 «Альфа»", "Russian");
                LanguageHandler.SetLanguageLine("EncyDesc_" + ClassId,
                    "Глубоководная мобильная база «Альтерры». Длина — 60 м, ширина — 8 м, высота с рубкой — 9 м. Двойной прочный корпус из титанового сплава.\n\n"
                    + "Шесть поворотных водомётов обеспечивают движение вбок и разворот на месте. Сонар с решёткой из 410 элементов передаёт данные на панорамный дисплей мостика.\n\n"
                    + "Реактор с шестью топливными стержнями питает килевую батарею из 1113 элементов. На борту есть восемь гнёзд для улучшений, склад с двумя манипуляторами KUKA и наружный грузовой шлюз.\n\n"
                    + "Боезапас — 18 торпед: по восемь в двух барабанах и по одной в аппаратах. Сферический док диаметром 5,8 м принимает костюм «КРАБ», а нижний док — «Мотылёк».", "Russian");
                const string encyTitleZh = "705工程“阿尔法级”核动力移动基地潜艇";
                const string encyTextZh =
                    "705工程“阿尔法级”核动力移动深海基地潜艇（阿尔特拉深渊科考改型）\n\n" +
                    "全长：60.0 米 | 艇宽：8.0 米 | 全高：9.0 米（含流线指挥围壳） | 艇体：双层钛合金耐压壳体\n\n" +
                    "核心舰载系统架构：\n" +
                    "1. 6组60°环向全向矢量泵喷推进器：独立万向喷口驱动，支持六自由度机动、Q/E横向平移与零半径原地转向。\n" +
                    "2. 双层挑高半球形AR全景球幕舰桥与舰首AESA相控阵声呐：蓝宝石整流罩内集成410单元相控阵声呐，配合自动升降球心驾驶座提供全彩增强现实视野。\n" +
                    "3. 核电—龙骨电池混合动力电网：尾部球形托卡马克液态金属核反应堆（6燃料棒井）配1,113节龙骨4680高能电池阵与8槽升级模块台。\n" +
                    "4. 20米KUKA全自动智能物流仓储舱：全艇智能联网储物柜配合双顶置KUKA机械臂及舰外直通耐压物流传输井。\n" +
                    "5. 双8联装左轮鱼雷武器舱：18 发鱼雷（双弹鼓 16 发、两发射管各 1 发），支持驾驶台准星架束导引。\n" +
                    "6. 尾部球形海虾号船坞与腹部海蛾号磁吸对接坞：支持双载具自动收放、维修与快充。";
                LanguageHandler.SetLanguageLine("Ency_" + ClassId, encyTitleZh, "Chinese (Simplified)");
                LanguageHandler.SetLanguageLine("Ency_" + ClassId, encyTitleZh, "Chinese");
                LanguageHandler.SetLanguageLine("EncyDesc_" + ClassId, encyTextZh, "Chinese (Simplified)");
                LanguageHandler.SetLanguageLine("EncyDesc_" + ClassId, encyTextZh, "Chinese");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaSubCraftable] Non-fatal PDA databank registration warning: {ex.Message}");
            }
        }
    }
}
