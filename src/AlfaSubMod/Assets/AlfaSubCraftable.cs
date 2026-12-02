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
                new Ingredient(TechType.PlasteelIngot, 6),
                new Ingredient(TechType.EnameledGlass, 4),
                new Ingredient(TechType.AdvancedWiringKit, 2),
                new Ingredient(TechType.Lubricant, 3),
                new Ingredient(TechType.Lead, 6),
                new Ingredient(TechType.ReactorRod, 2)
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
                    "5. Twin 2x8 Skeletonized Revolver Torpedo Complex: 16-round forward bow torpedo battery with rotating 45-degree drums.\n" +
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
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaSubCraftable] Non-fatal PDA databank registration warning: {ex.Message}");
            }
        }
    }
}
