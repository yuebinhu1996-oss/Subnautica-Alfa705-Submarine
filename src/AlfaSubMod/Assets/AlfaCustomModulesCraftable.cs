using System;
using System.Collections;
using System.Collections.Generic;
using AlfaSubMod.Core;
using Nautilus.Assets;
using Nautilus.Assets.Gadgets;
using Nautilus.Crafting;
using Nautilus.Handlers;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    /// <summary>
    /// [B2-07] Registers the 3 signature Project 705 Alfa-Class custom upgrade modules with Nautilus:
    ///   1. AlfaMhdOverdriveModule   — [LeftShift] 2.8s 2.1x Supercavitation Forward/Strafe Boost
    ///   2. AlfaAnechoicCoatingModule — -35% Acoustic Noise Radius, 2 E/s Silent Running, -75% Sonar Noise Spike
    ///   3. AlfaCherenkovCogenModule — +45% Flank Cooling, Waste-Heat-to-4680 Energy Recovery, 2.4x Docked Fast-Charge/Repair
    /// Craftable at Vehicle Upgrade Console / Fabricator and installable in the 8-Slot Upgrade Console.
    /// </summary>
    public static class AlfaCustomModulesCraftable
    {
        public static TechType MhdOverdriveTechType { get; private set; } = TechType.None;
        public static TechType AnechoicCoatingTechType { get; private set; } = TechType.None;
        public static TechType CherenkovCogenTechType { get; private set; } = TechType.None;

        public const string ExplosiveRoundId = "AlfaExplosiveTorpedo";
        public static TechType ExplosiveRound { get; private set; }

        private static void RegisterExplosiveRound()
        {
            const string name = "Alfa Explosive Torpedo";
            const string description = "Explosive ammunition for the Alfa submarine.";
            var info = PrefabInfo.WithTechType(ExplosiveRoundId, name, description, unlockAtStart: true)
                .WithIcon(AlfaVanillaUiTheme.GetTechSprite(TechType.GasTorpedo));
            var prefab = new CustomPrefab(info);
            prefab.SetGameObject(new Nautilus.Assets.PrefabTemplates.CloneTemplate(info, TechType.GasTorpedo));
            prefab.SetRecipe(new RecipeData(new List<Ingredient> {
                new Ingredient(TechType.Titanium, 1), new Ingredient(TechType.CrashPowder, 1)
            })).WithFabricatorType(CraftTree.Type.CyclopsFabricator).WithCraftingTime(3f);
            prefab.Register();
            ExplosiveRound = info.TechType;
            AlfaLoc.Reg(ExplosiveRoundId, name, "阿尔法爆炸鱼雷");
            AlfaLoc.Reg("Tooltip_" + ExplosiveRoundId, description, "用于阿尔法潜艇的爆炸鱼雷。");
        }

        private static bool _registered;

        public static void RegisterAll()
        {
            if (_registered) return;
            _registered = true;

            try
            {
                RegisterExplosiveRound();
                MhdOverdriveTechType = RegisterModule(
                    classId: "AlfaMhdOverdriveModule",
                    enName: "Alfa-705 MHD Supercavitation Overdrive",
                    zhName: "阿尔法-705 磁流体超空泡过载增压模块",
                    enDesc: "Press [LeftShift] while piloting to ignite a 2.8s 2.1x supercavitation thrust & lateral dodge burst (12s cooldown).",
                    zhDesc: "掌舵时按 [LeftShift] 激发 2.8 秒 2.1 倍超空泡正向突防或横向闪避冲刺（冷却 12 秒）。",
                    iconFallback: TechType.CyclopsThermalReactorModule,
                    ingredients: new List<Ingredient>
                    {
                        new Ingredient(TechType.Nickel, 2),
                        new Ingredient(TechType.Sulphur, 2),
                        new Ingredient(TechType.Aerogel, 2),
                        new Ingredient(TechType.Magnetite, 2)
                    });

                AnechoicCoatingTechType = RegisterModule(
                    classId: "AlfaAnechoicCoatingModule",
                    enName: "Project 705 Anechoic Stealth Coating",
                    zhName: "705工程复合消声瓦与低截获声呐模块",
                    enDesc: "Reduces propulsion noise radius by 35%, lowers Silent Running drain to 2 E/s, and suppresses active sonar acoustic spike by 75%.",
                    zhDesc: "全档位推进噪声半径降低 35%，静默潜航耗电降至 2 电/秒，并将主动声呐噪声暴露尖峰压缩 75%。",
                    iconFallback: TechType.CyclopsSonarModule,
                    ingredients: new List<Ingredient>
                    {
                        new Ingredient(TechType.StalkerTooth, 2),
                        new Ingredient(TechType.Silicone, 3),
                        new Ingredient(TechType.Polyaniline, 2),
                        new Ingredient(TechType.Lead, 2)
                    });

                CherenkovCogenTechType = RegisterModule(
                    classId: "AlfaCherenkovCogenModule",
                    enName: "Cherenkov Thermal Cogeneration & Fast-Charge",
                    zhName: "切伦科夫余热联产与机库超充模块",
                    enDesc: "Boosts Ahead Flank cooling by +45%, recovers engine heat into the 4680 battery bank, and accelerates docked Prawn/Seamoth charging & repair by 2.4x.",
                    zhDesc: "全速散热速率提升 +45% 并将余热回收发电充入 4680 电池阵，同时令停靠海虾/海蛾充修速度提升 2.4 倍。",
                    iconFallback: TechType.PowerUpgradeModule,
                    ingredients: new List<Ingredient>
                    {
                        new Ingredient(TechType.Kyanite, 2),
                        new Ingredient(TechType.PrecursorIonCrystal, 1),
                        new Ingredient(TechType.AdvancedWiringKit, 1),
                        new Ingredient(TechType.CopperWire, 2)
                    });

                Plugin.Log?.LogInfo($"[AlfaCustomModules] Registered 3 custom Alfa-705 modules: MHD={MhdOverdriveTechType}, Anechoic={AnechoicCoatingTechType}, Cogen={CherenkovCogenTechType}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaCustomModules] Registration warning: {ex.Message}");
            }
        }

        private static TechType RegisterModule(
            string classId,
            string enName,
            string zhName,
            string enDesc,
            string zhDesc,
            TechType iconFallback,
            List<Ingredient> ingredients)
        {
            Sprite icon = AlfaVanillaUiTheme.GetTechSprite(iconFallback);

            PrefabInfo info = PrefabInfo
                .WithTechType(classId, enName, enDesc, unlockAtStart: true)
                .WithIcon(icon);

            AlfaLoc.Reg(classId, enName, zhName);
            AlfaLoc.Reg("Tooltip_" + classId, enDesc, zhDesc);

            CustomPrefab cp = new CustomPrefab(info);
            cp.SetGameObject(CloneUpgradeModuleTemplateAsync);
            cp.SetEquipment(EquipmentType.CyclopsModule);
            cp.SetRecipe(new RecipeData(ingredients))
              .WithFabricatorType(CraftTree.Type.CyclopsFabricator)
              .WithCraftingTime(5f);
            cp.SetPdaGroupCategory(TechGroup.Cyclops, TechCategory.CyclopsUpgrades);
            cp.Register();

            return info.TechType;
        }

        private static IEnumerator CloneUpgradeModuleTemplateAsync(IOut<GameObject> gameObject)
        {
            CoroutineTask<GameObject> task = CraftData.GetPrefabForTechTypeAsync(TechType.CyclopsShieldModule, false);
            yield return task;
            GameObject template = task.GetResult();
            if (template != null)
            {
                GameObject clone = UnityEngine.Object.Instantiate(template);
                clone.SetActive(false);
                gameObject.Set(clone);
                yield break;
            }

            GameObject fallback = GameObject.CreatePrimitive(PrimitiveType.Cube);
            fallback.transform.localScale = new Vector3(0.25f, 0.12f, 0.35f);
            fallback.EnsureComponent<PrefabIdentifier>();
            fallback.EnsureComponent<TechTag>();
            fallback.EnsureComponent<Pickupable>();
            fallback.SetActive(false);
            gameObject.Set(fallback);
        }
    }
}
