using System.Collections;
using System.Collections.Generic;
using AlfaSubMod.Core;
using Nautilus.Assets;
using Nautilus.Assets.Gadgets;
using Nautilus.Assets.PrefabTemplates;
using Nautilus.Crafting;
using Nautilus.Handlers;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    internal static class AlfaWorkshop
    {
        internal static CraftTree.Type Tree;
        internal static readonly Dictionary<int, TechType> Modules = new Dictionary<int, TechType>();
        internal static readonly Dictionary<TechType, TechType> Effect = new Dictionary<TechType, TechType>();
        internal static readonly TechType[] Rounds = new TechType[5];
        internal static string StableId(TechType type)
        {
            if (type == TechType.None) return "None";
            foreach (var pair in Modules) if (pair.Value == type) return "Alfa705M" + pair.Key.ToString("00");
            int index = System.Array.IndexOf(Rounds,type);
            return index == 4 ? "Alfa705T09" : index >= 0 ? "Alfa705T0" + (1 + index) : type.ToString();
        }

        internal static bool TryRead(string id, out TechType type)
        {
            type = TechType.None;
            if (string.IsNullOrEmpty(id) || id.Length != 10 || !id.StartsWith("Alfa705", System.StringComparison.Ordinal)
                || !int.TryParse(id.Substring(8),out int index)) return false;
            if (id[7] == 'M') return Modules.TryGetValue(index,out type);
            if (id[7] != 'T' || (index != 9 && (index < 1 || index > 4))) return false;
            if (index == 9) index = 5;
            type = Rounds[index-1];
            return type != TechType.None;
        }

        internal static void Register()
        {
            var tree = EnumHandler.AddEntry<CraftTree.Type>("Alfa705Workshop");
            tree.CreateCraftTreeRoot(out var root);
            Tree = tree.Value;
            var mods = root.AddTabNode("Modules", "Upgrade modules", AlfaVanillaUiTheme.GetTechSprite(TechType.CyclopsHullModule1));
            AlfaLoc.Reg("Alfa705Workshop_Modules","Upgrade modules","大型升级模块","Модули улучшения");
            AlfaLoc.Reg("Alfa705Workshop_Ammo","Large torpedoes","大型鱼雷","Большие торпеды");
            AlfaLoc.Reg("Alfa705UseWorkshop","Use Alfa workshop","使用本舰专用制造台","Открыть изготовитель «Альфы»");
            var ammo = root.AddTabNode("Ammo", "Large torpedoes", AlfaVanillaUiTheme.GetTechSprite(TechType.GasTorpedo));
            void Add(string id, string name, string zh, TechType template, TechType reference, int number, bool module)
            {
                var info = PrefabInfo.WithTechType("Alfa705" + id, name, zh, unlockAtStart: true)
                    .WithIcon(AlfaVanillaUiTheme.GetTechSprite(template));
                var prefab = new CustomPrefab(info);
                prefab.SetGameObject(new CloneTemplate(info, template));
                if (module) prefab.SetEquipment(EquipmentType.CyclopsModule);
                var ingredients = new List<Ingredient>();
                var source = CraftDataHandler.GetRecipeData(reference);
                if (source == null || source.Ingredients.Count == 0)
                    throw new System.InvalidOperationException("Missing recipe reference for " + id + ": " + reference);
                // Compare unit costs. For example, one native gas recipe yields two torpedoes.
                // Reduce the threefold price and output by their common factor when possible.
                int referenceYield = System.Math.Max(1, source.craftAmount);
                int divisor = referenceYield % 3 == 0 ? 3 : 1;
                foreach (var item in source.Ingredients)
                {
                    if ((number == 2 || number == 3) && module && item.techType == (number == 2 ? TechType.CyclopsHullModule1 : TechType.CyclopsHullModule2))
                        ingredients.Add(new Ingredient(Modules[number - 1], 1));
                    else ingredients.Add(new Ingredient(item.techType, item.amount * 3 / divisor));
                }
                prefab.SetRecipe(new RecipeData(ingredients) { craftAmount = referenceYield / divisor }).WithCraftingTime(5f);
                prefab.Register();
                AlfaLoc.Reg("Alfa705" + id, name, zh);
                AlfaLoc.Reg("Tooltip_Alfa705" + id, name + " · Alfa workshop", zh + " · 本舰专用制造台",
                    AlfaRussian.Lines["Alfa705" + id] + " · Изготовитель «Альфы»");
                if (module)
                {
                    Modules[number] = info.TechType;
                    Effect[info.TechType] = number == 21 ? AlfaCustomModulesCraftable.MhdOverdriveTechType : template;
                    mods.AddCraftingNode(info.TechType);
                }
                else
                {
                    Rounds[number == 9 ? 4 : number - 1] = info.TechType;
                    ammo.AddCraftingNode(info.TechType);
                }
            }
            void M(int n, string en, string zh, TechType reference) =>
                Add("M" + n.ToString("00"), en, zh, reference, reference, n, true);
            M(1,"Alfa depth I","一级耐压模块",TechType.CyclopsHullModule1);
            M(2,"Alfa depth II","二级耐压模块",TechType.CyclopsHullModule2);
            M(3,"Alfa depth III","三级耐压模块",TechType.CyclopsHullModule3);
            M(4,"Proximity rangefinder","近壁测距模块",TechType.CyclopsSonarModule);
            M(6,"Propulsion efficiency","推进能效模块",TechType.PowerUpgradeModule);
            M(7,"Thermal charger","热能充电模块",TechType.CyclopsThermalReactorModule);
            M(8,"Emergency power isolation","应急电力隔离模块",TechType.PowerUpgradeModule);
            M(11,"Cave return log","洞穴回程记录模块",TechType.CyclopsSonarModule);
            M(12,"Prawn survey link","海虾勘探数据链",TechType.CyclopsSonarModule);
            M(13,"Shield generator","护盾发生模块",TechType.CyclopsShieldModule);
            M(14,"Compartment fire suppression","分舱灭火模块",TechType.CyclopsFireSuppressionModule);
            M(15,"Decoy capacity","生物诱饵扩容模块",TechType.CyclopsDecoyModule);
            M(17,"Docked Prawn repair","海虾停靠维修模块",TechType.CyclopsSeamothRepairModule);
            M(21,"Supercavitation sprint","超空泡冲刺模块",TechType.CyclopsThermalReactorModule);
            M(22,"Hull auto-repair","自动维修模块",TechType.CyclopsSeamothRepairModule);
            foreach (var n in new[]{4,8,11,12,22}) Effect[Modules[n]] = TechType.None;
            void T(int n, string en, string zh, TechType reference) =>
                Add("T0"+n,en,zh,TechType.GasTorpedo,reference,n,false);
            T(1,"Large shock torpedo","大型震荡鱼雷",TechType.GasTorpedo);
            T(2,"Large gas torpedo","大型毒云鱼雷",TechType.GasTorpedo);
            T(3,"Large decoy torpedo","大型拟饵鱼雷",TechType.CyclopsDecoy);
            T(4,"Large vortex torpedo","大型涡流鱼雷",TechType.WhirlpoolTorpedo);
            T(9,"Flechette burst torpedo","箭形破片近炸鱼雷",TechType.WhirlpoolTorpedo);
        }

        internal static void RestoreFixturePhysics(Transform ship)
        {
            Transform desk = ship.Find("Alfa705Workshop");
            if (desk == null) return;
            // Older saves serialized this generated fixture as a second vanilla Fabricator.
            // Only remove a direct child with the original class and matching authored mount pose.
            for (int i = ship.childCount - 1; i >= 0; --i)
            {
                var child = ship.GetChild(i);
                if (child == desk || child.name != "Fabricator(Clone)" ||
                    (child.localPosition - desk.localPosition).sqrMagnitude > 0.0625f ||
                    Quaternion.Angle(child.localRotation, desk.localRotation) > 1f) continue;
                var prefab = child.GetComponent<PrefabIdentifier>();
                if (prefab == null || prefab.ClassId != "9f16d82b-11f4-4eeb-aedf-f2fa2bfca8e3" ||
                    child.GetComponentInChildren<Fabricator>(true) == null) continue;
                Debug.Log($"[AlfaWorkshop] Removing serialized duplicate fixed workshop at {child.localPosition:F3}");
                child.gameObject.SetActive(false);
                Object.Destroy(child.gameObject);
            }
            foreach (var body in desk.GetComponentsInChildren<Rigidbody>(true))
            {
                body.isKinematic = true;
                body.useGravity = false;
            }
        }

        internal static IEnumerator Mount(Transform ship, Vector3 position)
        {
            var request = CraftData.GetPrefabForTechTypeAsync(TechType.Fabricator, false);
            yield return request;
            var template = request.GetResult();
            if (ship == null || template == null || Tree == CraftTree.Type.None || ship.Find("Alfa705Workshop") != null) yield break;
            var desk = Object.Instantiate(template, ship, false);
            desk.name = "Alfa705Workshop";
            desk.transform.localPosition = position;
            var fab = desk.GetComponentInChildren<Fabricator>(true);
            if (fab == null)
            {
                Object.Destroy(desk);
                yield break;
            }
            var construction = desk.GetComponent<Constructable>();
            if (construction != null)
            {
                construction.SetState(true);
                construction.deconstructionAllowed = false;
                // Only the native crafting interaction belongs to this permanent fitting.
                // A Constructable would be adopted and reparented as player furniture.
                Object.Destroy(construction);
            }
            foreach (var renderer in desk.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
            foreach (var collider in desk.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            fab.enabled = true;
            fab.craftTree = Tree;
            fab.handOverText = "Alfa705UseWorkshop";
            fab.powerRelay = ship.GetComponent<PowerRelay>();
            var consumer = desk.GetComponentInChildren<PowerConsumer>(true);
            if (consumer != null) consumer.powerRelay = ship.GetComponent<PowerRelay>();
            var hit = fab.gameObject.AddComponent<BoxCollider>();
            hit.size = new Vector3(0.7f,0.26f,0.72f);
            AlfaSubMod.Modules.NuclearPowerGridSystem.ConfigureInteractableCollider(fab.gameObject, hit);
            // The workshop is reconstructed from the ship model on every load.
            foreach (var id in desk.GetComponentsInChildren<UniqueIdentifier>(true))
                Object.Destroy(id);
            RestoreFixturePhysics(ship);
            desk.SetActive(true);
            // The interactable remains a solid raycast target, but fixed fittings must not
            // transmit impulses to their own moving hull through a nested kinematic body.
            var hullBody = ship.GetComponent<Rigidbody>();
            if (hit.attachedRigidbody != hullBody)
                foreach (var other in ship.GetComponentsInChildren<Collider>(true))
                    if (other.enabled && !other.isTrigger && other.attachedRigidbody == hullBody)
                        Physics.IgnoreCollision(hit, other, true);
        }
    }
}
