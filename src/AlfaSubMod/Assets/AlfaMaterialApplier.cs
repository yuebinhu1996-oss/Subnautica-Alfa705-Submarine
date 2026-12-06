using System;
using System.Collections.Generic;
using System.IO;
using Nautilus.Utility;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AlfaSubMod.Assets
{
    /// <summary>
    /// Loads all 48 core MarmosetUBER textures + 24 staged 4K decals/UI/4680 battery PNGs from
    /// <c>textures_marmoset/</c>, constructs shared Subnautica <c>MarmosetUBER</c> &amp; cloned vanilla
    /// Cyclops glass materials (<c>ExteriorGlassMaterial</c> / <c>InteriorGlassMaterial</c> /
    /// <c>ShinyGlassMaterial</c>), and wires <c>SkyApplier</c> so in-game visuals match vanilla
    /// Subnautica &amp; V4 lookdev renders 1:1.
    /// </summary>
    public static class AlfaMaterialApplier
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int SpecTexId = Shader.PropertyToID("_SpecTex");
        private static readonly int SpecColorId = Shader.PropertyToID("_SpecColor");
        private static readonly int SpecIntId = Shader.PropertyToID("_SpecInt");
        private static readonly int ShininessId = Shader.PropertyToID("_Shininess");
        private static readonly int FresnelId = Shader.PropertyToID("_Fresnel");
        private static readonly int IllumId = Shader.PropertyToID("_Illum");
        private static readonly int GlowColorId = Shader.PropertyToID("_GlowColor");
        private static readonly int GlowStrengthId = Shader.PropertyToID("_GlowStrength");
        private static readonly int GlowStrengthNightId = Shader.PropertyToID("_GlowStrengthNight");
        private static readonly int EnableGlowId = Shader.PropertyToID("_EnableGlow");
        private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");

        private static readonly Dictionary<string, Texture2D> TextureCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        private sealed class ManifestMatInfo
        {
            public string MainTex;
            public string BumpMap;
            public string SpecTex;
            public string Illum;
            public float Shininess = 4.8f;
            public float SpecInt = 1.15f;
            public float Fresnel = 0.25f;
            public float GlowStrength = 0f;
            public string VanillaGlassSwap;
        }

        private sealed class VisualOverride
        {
            public Color BaseColor = Color.white;
            public string OverrideMainTex;
            public string FallbackMainTex;
            public string OverrideBumpTex;
            public string OverrideSpecTex;
            public string OverrideIllumTex;
            public string FallbackIllumTex;
            public bool UseSolidWhiteTexture;
            public Vector2 Tiling = Vector2.one;
            public bool IsDecalCutout;
            public bool IsEmissive;
            public bool DisableEmission;
            public Color GlowColor = Color.black;
            public float GlowStrength = 1.5f;
            public bool IsTransparentHologram;
            public float? ShininessOverride;
            public float? SpecIntOverride;
            public float? FresnelOverride;
        }

        public sealed class AppliedMaterialsResult
        {
            public Dictionary<string, Material> SharedMaterials;
            public SkyApplier SkyApplier;
            public int TotalMaterialCount;
            public int MarmosetMaterialCount;
            public int MissingTextureCount;
        }

        /// <summary>
        /// Builds per-instance shared materials (so hull color customization, Silent Running red
        /// glow, and 4680 battery glow are independent per submarine instance!), applies native
        /// Subnautica <c>MarmosetUBER</c> + vanilla Cyclops glass, and attaches <c>SkyApplier</c>.
        /// </summary>
        public static AppliedMaterialsResult ApplyAllMaterials(
            GameObject submarineRoot,
            Dictionary<Renderer, string[]> rendererMaterialNames,
            string assetRootDir)
        {
            var manifestInfo = ParseManifest(assetRootDir);
            var overrides = BuildVisualOverrides();
            string texDir = Path.Combine(assetRootDir, "textures_marmoset");

            // Collect unique material names referenced by this submarine
            var uniqueNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in rendererMaterialNames)
            {
                if (kv.Value == null) continue;
                for (int i = 0; i < kv.Value.Length; i++)
                {
                    uniqueNames.Add(ExteriorArrayMaterial(kv.Key.name, kv.Value[i]));
                }
            }

            var sharedMaterials = new Dictionary<string, Material>(uniqueNames.Count, StringComparer.Ordinal);
            int marmosetCount = 0;
            int missingTexCount = 0;

            foreach (string matName in uniqueNames)
            {
                manifestInfo.TryGetValue(matName, out var info);
                overrides.TryGetValue(matName, out var ov);

                Material mat = CreateMaterial(matName, info, ov, assetRootDir, texDir, ref marmosetCount, ref missingTexCount);
                sharedMaterials[matName] = mat;
            }

            // Assign materials cleanly onto all 465 visual renderers
            var allRenderers = new List<Renderer>(rendererMaterialNames.Count);
            foreach (var kv in rendererMaterialNames)
            {
                Renderer r = kv.Key;
                string[] names = kv.Value;
                if (r == null || names == null) continue;

                var mats = new Material[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    string materialName = ExteriorArrayMaterial(r.name, names[i]);
                    mats[i] = sharedMaterials.TryGetValue(materialName, out var m) ? m : sharedMaterials["MAT_Alterra_Hull_White"];
                }
                r.sharedMaterials = mats;
                allRenderers.Add(r);
            }

            // Attach & wire SkyApplier so underwater biome lighting, fog, and caustics match Cyclops 100%
            // [A4-03 / B4-01] dynamic = false prevents SkyAnchor from cloning material arrays across 504 renderers!
            var skyApplier = submarineRoot.GetComponent<SkyApplier>();
            if (skyApplier == null)
            {
                skyApplier = submarineRoot.AddComponent<SkyApplier>();
            }
            skyApplier.renderers = allRenderers.ToArray();
            skyApplier.anchorSky = Skies.Auto;
            skyApplier.dynamic = false;
            skyApplier.emissiveFromPower = false;

            Plugin.Log?.LogInfo(
                $"[AlfaMaterialApplier] Applied {sharedMaterials.Count} materials ({marmosetCount} MarmosetUBER/VanillaGlass, " +
                $"missingTex={missingTexCount}) across {allRenderers.Count} renderers + SkyApplier.");

            return new AppliedMaterialsResult
            {
                SharedMaterials = sharedMaterials,
                SkyApplier = skyApplier,
                TotalMaterialCount = sharedMaterials.Count,
                MarmosetMaterialCount = marmosetCount,
                MissingTextureCount = missingTexCount
            };
        }

        private static string ExteriorArrayMaterial(string part, string imported)
        {
            if (part.StartsWith("Bow_Glass_", StringComparison.OrdinalIgnoreCase))
                return "MAT_AESA_Sonar_Bezel";
            if (part.StartsWith("Bow_Sonar_Optical_Lenses", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("Bow_Sonar_Hex_Array_Tiles", StringComparison.OrdinalIgnoreCase))
                return "MAT_AESA_Sonar_Ceramic";
            if (part.StartsWith("Bow_Sonar_Hex_Array_Emitters", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("Bow_Sonar_Lidar_Bezels", StringComparison.OrdinalIgnoreCase))
                return "MAT_AESA_Sonar_Transducer";
            if (part.StartsWith("Bow_Sonar_Hex_Array_Bezels", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("Bow_Sonar_Optical_Bezel", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("Bow_Sonar_Core_Sphere", StringComparison.OrdinalIgnoreCase))
                return "MAT_AESA_Sonar_Bezel";
            return imported;
        }

        private static Material CreateMaterial(
            string matName,
            ManifestMatInfo info,
            VisualOverride ov,
            string assetRootDir,
            string texDir,
            ref int marmosetCount,
            ref int missingTexCount)
        {
            if (matName == "MAT_Glass_Bow_Dome")
            {
                // The stock Cyclops glass reflection clips across this tightly curved convex shell.
                // A lit, alpha-blended dielectric keeps the array visible without a grazing emission band.
                var glassShader = Shader.Find("Legacy Shaders/Transparent/Diffuse") ?? Shader.Find("Transparent/Diffuse")
                    ?? Shader.Find("Standard");
                var cover = new Material(glassShader) { name = "Alfa_Bow_ExteriorGlass", enableInstancing = true };
                cover.color = new Color(.31f,.43f,.46f,.11f);
                if (glassShader.name == "Standard")
                {
                    cover.SetFloat("_Mode",2f);
                    cover.SetInt("_SrcBlend",(int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    cover.SetInt("_DstBlend",(int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    cover.SetInt("_ZWrite",0);
                    cover.EnableKeyword("_ALPHABLEND_ON");
                    cover.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    cover.SetFloat("_Glossiness",0f);
                    cover.SetFloat("_GlossyReflections",0f);
                    cover.SetFloat("_SpecularHighlights",0f);
                    cover.renderQueue=(int)UnityEngine.Rendering.RenderQueue.Transparent;
                }
                return cover;
            }
            // 1. Direct vanilla Cyclops/Base glass swaps (GI1-13: keep pure unmodified vanilla ExteriorGlassMaterial —
            //    manual _Color/_Fresnel overrides break MarmosetUBER glass curve & cause solid cyan over-bloom!)
            if (info != null && info.VanillaGlassSwap == "MaterialUtils.ExteriorGlassMaterial")
            {
                if (MaterialUtils.ExteriorGlassMaterial != null)
                {
                    var glass = new Material(MaterialUtils.ExteriorGlassMaterial) { name = "Alfa_Bow_ExteriorGlass" };
                    glass.enableInstancing = true;
                    marmosetCount++;
                    return glass;
                }
            }
            else if (matName == "MAT_Glass_Bow_Interior" || (info != null && info.VanillaGlassSwap == "MaterialUtils.InteriorGlassMaterial"))
            {
                if (MaterialUtils.InteriorGlassMaterial != null)
                {
                    var glass = new Material(MaterialUtils.InteriorGlassMaterial) { name = "Alfa_Bow_InteriorGlass" };
                    glass.enableInstancing = true;
                    marmosetCount++;
                    return glass;
                }
            }
            else if (matName == "MAT_Glass_Interior_Clear" || (info != null && info.VanillaGlassSwap == "MaterialUtils.ShinyGlassMaterial"))
            {
                Material srcGlass = MaterialUtils.InteriorGlassMaterial ?? MaterialUtils.ShinyGlassMaterial ?? MaterialUtils.GlassMaterial;
                if (srcGlass != null)
                {
                    var glass = new Material(srcGlass) { name = "Alfa_Interior_ClearGlass" };
                    if (glass.HasProperty(ColorId))
                    {
                        Color c = glass.GetColor(ColorId);
                        glass.SetColor(ColorId, new Color(c.r, c.g, c.b, Mathf.Clamp(c.a, 0.24f, 0.30f)));
                    }
                    // IA2-090 (Pass 8): Bind beveled frosted-edge specular & micro-bump maps + crisp optical reflection sheen
                    // so the 4680 battery armored deck glass, Prawn bay balustrade & Bridge balcony rail read unmistakably as armored glass!
                    Texture2D glassSpec = LoadTextureCached(Path.Combine(texDir, "glass_subnautica_SpecTex.png"), isLinear: false);
                    if (glassSpec != null && glass.HasProperty(SpecTexId))
                    {
                        glass.SetTexture(SpecTexId, glassSpec);
                        glass.EnableKeyword("MARMO_SPECMAP");
                    }
                    Texture2D glassBump = LoadTextureCached(Path.Combine(texDir, "glass_subnautica_BumpMap.png"), isLinear: true);
                    if (glassBump != null && glass.HasProperty(BumpMapId))
                    {
                        glass.SetTexture(BumpMapId, glassBump);
                        glass.EnableKeyword("MARMO_NORMALMAP");
                    }
                    if (glass.HasProperty(SpecColorId)) glass.SetColor(SpecColorId, new Color(0.88f, 0.96f, 1.0f, 1.0f));
                    if (glass.HasProperty(SpecIntId)) glass.SetFloat(SpecIntId, 1.45f);
                    if (glass.HasProperty(FresnelId)) glass.SetFloat(FresnelId, 0.56f);
                    if (glass.HasProperty(ShininessId)) glass.SetFloat(ShininessId, 7.8f);
                    glass.enableInstancing = true;
                    marmosetCount++;
                    return glass;
                }
            }

            // 2. Build native Subnautica MarmosetUBER material
            Shader uber = MaterialUtils.Shaders.MarmosetUBER;
            Shader shaderToUse = uber != null ? uber : Shader.Find("Standard");
            var mat = new Material(shaderToUse) { name = matName };

            float shininess = ov?.ShininessOverride ?? (info?.Shininess ?? 4.8f);
            float specInt = ov?.SpecIntOverride ?? (info?.SpecInt ?? 1.15f);
            float fresnel = ov?.FresnelOverride ?? (info?.Fresnel ?? 0.25f);
            float glowStr = ov != null && ov.IsEmissive ? ov.GlowStrength : (info?.GlowStrength ?? 0f);

            MaterialUtils.MaterialType matType = MaterialUtils.MaterialType.Opaque;
            if (ov != null && ov.IsDecalCutout)
            {
                matType = MaterialUtils.MaterialType.Cutout;
            }
            else if ((ov != null && ov.IsTransparentHologram) ||
                     matName.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                matType = MaterialUtils.MaterialType.Transparent;
            }

            // Load textures (preferring exact 4K decal/UI/4680 override if staged in textures_marmoset/, with optional fallback)
            bool solidWhite = ov != null && ov.UseSolidWhiteTexture;
            Texture2D mainTex = null;
            if (solidWhite)
            {
                mainTex = Texture2D.whiteTexture;
            }
            else
            {
                if (ov != null && !string.IsNullOrEmpty(ov.OverrideMainTex))
                {
                    mainTex = LoadTextureCached(Path.Combine(texDir, ov.OverrideMainTex), isLinear: false);
                }
                if (mainTex == null && ov != null && !string.IsNullOrEmpty(ov.FallbackMainTex))
                {
                    mainTex = LoadTextureCached(Path.Combine(texDir, ov.FallbackMainTex), isLinear: false);
                }
                if (mainTex == null && info != null && !string.IsNullOrEmpty(info.MainTex))
                {
                    mainTex = LoadTextureCached(ResolveTexturePath(assetRootDir, info.MainTex), isLinear: false);
                    if (mainTex == null) missingTexCount++;
                }
            }

            Texture2D bumpTex = null;
            if (!solidWhite && (ov == null || !ov.IsDecalCutout))
            {
                if (ov != null && !string.IsNullOrEmpty(ov.OverrideBumpTex))
                {
                    bumpTex = LoadTextureCached(Path.Combine(texDir, ov.OverrideBumpTex), isLinear: true);
                }
                if (bumpTex == null && info != null && !string.IsNullOrEmpty(info.BumpMap))
                {
                    bumpTex = LoadTextureCached(ResolveTexturePath(assetRootDir, info.BumpMap), isLinear: true);
                }
            }

            Texture2D specTex = null;
            if (!solidWhite)
            {
                if (ov != null && !string.IsNullOrEmpty(ov.OverrideSpecTex))
                {
                    specTex = LoadTextureCached(Path.Combine(texDir, ov.OverrideSpecTex), isLinear: false);
                }
                if (specTex == null && info != null && !string.IsNullOrEmpty(info.SpecTex))
                {
                    specTex = LoadTextureCached(ResolveTexturePath(assetRootDir, info.SpecTex), isLinear: false);
                }
            }

            Texture2D illumTex = null;
            if (solidWhite)
            {
                illumTex = Texture2D.whiteTexture;
            }
            else if (ov?.DisableEmission != true)
            {
                if (ov != null && !string.IsNullOrEmpty(ov.OverrideIllumTex))
                {
                    illumTex = LoadTextureCached(Path.Combine(texDir, ov.OverrideIllumTex), isLinear: false);
                }
                if (illumTex == null && ov != null && !string.IsNullOrEmpty(ov.FallbackIllumTex))
                {
                    illumTex = LoadTextureCached(Path.Combine(texDir, ov.FallbackIllumTex), isLinear: false);
                }
                if (illumTex == null && info != null && !string.IsNullOrEmpty(info.Illum))
                {
                    illumTex = LoadTextureCached(ResolveTexturePath(assetRootDir, info.Illum), isLinear: false);
                }
            }

            // Apply base color & maps
            Color baseColor = ov != null ? ov.BaseColor : Color.white;
            if (matName.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 && uber != null)
            {
                baseColor = new Color(0.75f, 0.92f, 1.0f, 0.22f);
            }

            mat.SetColor(ColorId, baseColor);
            if (mainTex != null)
            {
                mat.SetTexture(MainTexId, mainTex);
            }

            // Configure MarmosetUBER keywords & properties identically to MaterialUtils.ApplyUBERShader
            if (uber != null && mat.shader == uber)
            {
                marmosetCount++;

                if (specInt > 0f)
                {
                    mat.EnableKeyword("MARMO_SPECMAP");
                    mat.SetTexture(SpecTexId, specTex != null ? specTex : (mainTex != null ? mainTex : Texture2D.whiteTexture));
                    mat.SetColor(SpecColorId, Color.white);
                    mat.SetFloat(SpecIntId, specInt);
                    mat.SetFloat(ShininessId, shininess);
                    mat.SetFloat(FresnelId, fresnel);
                }

                if (bumpTex != null)
                {
                    mat.SetTexture(BumpMapId, bumpTex);
                    mat.EnableKeyword("MARMO_NORMALMAP");
                }

                bool hasEmission = ov?.DisableEmission != true && ((ov != null && ov.IsEmissive) || (illumTex != null && glowStr > 0.01f));
                if (hasEmission)
                {
                    mat.EnableKeyword("MARMO_EMISSION");
                    mat.SetFloat(EnableGlowId, 1f);
                    mat.SetTexture(IllumId, illumTex != null ? illumTex : (mainTex != null ? mainTex : Texture2D.whiteTexture));
                    Color glowCol = (ov != null && ov.IsEmissive) ? ov.GlowColor : Color.white;
                    mat.SetColor(GlowColorId, glowCol);
                    mat.SetFloat(GlowStrengthId, glowStr);
                    mat.SetFloat(GlowStrengthNightId, glowStr * 1.15f);
                }

                mat.EnableKeyword("_ZWRITE_ON");
                mat.enableInstancing = true;

                switch (matType)
                {
                    case MaterialUtils.MaterialType.Transparent:
                        MaterialUtils.SetMaterialCutout(mat, false);
                        MaterialUtils.SetMaterialTransparent(mat, true);
                        break;
                    case MaterialUtils.MaterialType.Cutout:
                        MaterialUtils.SetMaterialTransparent(mat, false);
                        MaterialUtils.SetMaterialCutout(mat, true);
                        if (mat.HasProperty(CutoffId)) mat.SetFloat(CutoffId, 0.35f);
                        break;
                    default:
                        MaterialUtils.SetMaterialTransparent(mat, false);
                        MaterialUtils.SetMaterialCutout(mat, false);
                        break;
                }
            }

            if (ov?.DisableEmission == true)
            {
                mat.DisableKeyword("MARMO_EMISSION");
                mat.DisableKeyword("_EMISSION");
                if (mat.HasProperty(GlowColorId)) mat.SetColor(GlowColorId, Color.black);
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
                if (mat.HasProperty(IllumId)) mat.SetTexture(IllumId, null);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                if (mat.HasProperty(EnableGlowId)) mat.SetFloat(EnableGlowId, 0f);
                if (mat.HasProperty(GlowStrengthId)) mat.SetFloat(GlowStrengthId, 0f);
                if (mat.HasProperty(GlowStrengthNightId)) mat.SetFloat(GlowStrengthNightId, 0f);
            }
            // Apply UV tiling scale matching V4 lookdev renders
            if (ov != null && ov.Tiling != Vector2.one)
            {
                mat.mainTextureScale = ov.Tiling;
                if (mat.HasProperty(BumpMapId)) mat.SetTextureScale(BumpMapId, ov.Tiling);
                if (mat.HasProperty(SpecTexId)) mat.SetTextureScale(SpecTexId, ov.Tiling);
            }

            return mat;
        }

        private static string ResolveTexturePath(string assetRootDir, string relPath)
        {
            if (Path.IsPathRooted(relPath)) return relPath;
            string normalized = relPath.Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(assetRootDir, normalized);
        }

        /// <summary>
        /// Loads a PNG texture once and caches it with mipmaps + bilinear filtering for crisp
        /// 4546B underwater rendering. Uses <c>ImageConversion.LoadImage</c> with fallback to
        /// <c>Nautilus.Utility.ImageUtils.LoadTextureFromFile</c>.
        /// </summary>
        public static Texture2D LoadTextureCached(string fullPath, bool isLinear = false)
        {
            if (string.IsNullOrEmpty(fullPath)) return null;
            string key = fullPath + (isLinear ? "|L" : "|S");
            if (TextureCache.TryGetValue(key, out var cached) && cached != null)
            {
                return cached;
            }

            if (!File.Exists(fullPath))
            {
                return null;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true, linear: isLinear)
                {
                    name = Path.GetFileNameWithoutExtension(fullPath),
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 8,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };

                if (ImageConversion.LoadImage(tex, bytes, markNonReadable: true))
                {
                    TextureCache[key] = tex;
                    return tex;
                }

                UnityEngine.Object.Destroy(tex);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaMaterialApplier] Failed ImageConversion.LoadImage for {fullPath}: {ex.Message}");
            }

            try
            {
                var fallback = ImageUtils.LoadTextureFromFile(fullPath, TextureFormat.RGBA32);
                if (fallback != null)
                {
                    fallback.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    TextureCache[key] = fallback;
                    return fallback;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[AlfaMaterialApplier] Fallback ImageUtils load failed for {fullPath}: {ex.Message}");
            }

            return null;
        }

        private static Dictionary<string, ManifestMatInfo> ParseManifest(string assetRootDir)
        {
            var dict = new Dictionary<string, ManifestMatInfo>(StringComparer.Ordinal);
            string manifestPath = Path.Combine(assetRootDir, "material_manifest.json");
            if (!File.Exists(manifestPath))
            {
                Plugin.Log?.LogWarning($"[AlfaMaterialApplier] material_manifest.json not found at {manifestPath}");
                return dict;
            }

            try
            {
                var root = JObject.Parse(File.ReadAllText(manifestPath));
                var matsObj = root["materials"] as JObject;
                if (matsObj == null) return dict;

                foreach (var prop in matsObj.Properties())
                {
                    var entry = prop.Value as JObject;
                    if (entry == null) continue;

                    var tex = entry["marmoset_textures"] as JObject;
                    var prm = entry["marmoset_params"] as JObject;

                    dict[prop.Name] = new ManifestMatInfo
                    {
                        MainTex = tex?["_MainTex"]?.Value<string>(),
                        BumpMap = tex?["_BumpMap"]?.Value<string>(),
                        SpecTex = tex?["_SpecTex"]?.Value<string>(),
                        Illum = tex?["_Illum"]?.Value<string>(),
                        Shininess = prm?["_Shininess"]?.Value<float>() ?? 4.8f,
                        SpecInt = prm?["_SpecInt"]?.Value<float>() ?? 1.15f,
                        Fresnel = prm?["_Fresnel"]?.Value<float>() ?? 0.25f,
                        GlowStrength = prm?["_GlowStrength"]?.Value<float>() ?? 0f,
                        VanillaGlassSwap = entry["nautilus_vanilla_glass_swap"]?.Value<string>()
                    };
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[AlfaMaterialApplier] Failed to parse material_manifest.json: {ex}");
            }

            return dict;
        }

        private static Dictionary<string, VisualOverride> BuildVisualOverrides()
        {
            return new Dictionary<string, VisualOverride>(StringComparer.Ordinal)
            {
                // Alterra Porcelain Exterior & Interior Palette (GI1-05B + GI4-08/10: bright cool Exosuit-matched porcelain white, capped spec -> no blowout AND no mustard belly!)
                ["MAT_Alterra_Hull_White"] = new VisualOverride { BaseColor = new Color(0.76f, 0.82f, 0.89f, 1f), Tiling = new Vector2(0.35f, 0.35f), ShininessOverride = 2.4f, SpecIntOverride = 0.22f, FresnelOverride = 0.08f },
                ["MAT_Alterra_Interior_White"] = new VisualOverride { BaseColor = new Color(0.86f, 0.91f, 0.96f, 1f), Tiling = new Vector2(0.45f, 0.45f), ShininessOverride = 4.4f, SpecIntOverride = 0.62f, FresnelOverride = 0.16f },
                ["MAT_Alterra_Hull_Gray"] = new VisualOverride { BaseColor = new Color(0.60f, 0.66f, 0.73f, 1f), Tiling = new Vector2(0.40f, 0.40f) },
                ["MAT_Alterra_Navy"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.27f, 1f), Tiling = new Vector2(0.40f, 0.40f), ShininessOverride = 5.6f, SpecIntOverride = 1.25f },
                ["MAT_Alterra_Safety_Orange"] = new VisualOverride { BaseColor = new Color(0.91f, 0.32f, 0.05f, 1f), Tiling = new Vector2(0.55f, 0.55f), ShininessOverride = 4.2f, SpecIntOverride = 0.78f, FresnelOverride = 0.16f },
                ["MAT_Alterra_Hazard_Yellow"] = new VisualOverride { BaseColor = Color.white, OverrideMainTex = "decal_hazard_tileable.png", Tiling = new Vector2(1.6f, 1.6f) },
                ["MAT_Brushed_Titanium"] = new VisualOverride { BaseColor = new Color(0.84f, 0.89f, 0.94f, 1f), Tiling = new Vector2(0.65f, 0.65f), ShininessOverride = 5.8f, SpecIntOverride = 1.40f, FresnelOverride = 0.30f },
                ["MAT_Anodized_Charcoal"] = new VisualOverride { BaseColor = new Color(0.44f, 0.50f, 0.58f, 1f), Tiling = new Vector2(0.75f, 0.75f), ShininessOverride = 4.4f, SpecIntOverride = 0.95f, FresnelOverride = 0.22f },
                ["MAT_Scratched_Steel"] = new VisualOverride { BaseColor = new Color(0.68f, 0.72f, 0.77f, 1f), Tiling = new Vector2(0.60f, 0.60f) },
                ["MAT_Deck_Grating_Antislip"] = new VisualOverride { BaseColor = new Color(0.58f, 0.63f, 0.68f, 1f), Tiling = new Vector2(0.75f, 0.75f), ShininessOverride = 3.2f, SpecIntOverride = 0.95f },
                ["MAT_Copper_Alloy"] = new VisualOverride { BaseColor = new Color(0.85f, 0.77f, 0.65f, 1f), Tiling = new Vector2(0.80f, 0.80f), ShininessOverride = 6.0f, SpecIntOverride = 1.45f, FresnelOverride = 0.28f },
                ["MAT_Torpedo_Red"] = new VisualOverride { BaseColor = new Color(0.80f, 0.11f, 0.10f, 1f), Tiling = new Vector2(0.60f, 0.60f), ShininessOverride = 5.4f },

                // USER-FIX-23: Dedicated realistic dark gunmetal bolted flanges & polished chrome-steel bolts on Torpedo Launch Tubes!
                ["MAT_Torpedo_Flange_Gunmetal"] = new VisualOverride
                {
                    BaseColor = new Color(0.56f, 0.60f, 0.66f, 1f),
                    OverrideMainTex = "torpedo_flange_gunmetal_MainTex.png",
                    OverrideBumpTex = "torpedo_flange_gunmetal_BumpMap.png",
                    OverrideSpecTex = "torpedo_flange_gunmetal_SpecTex.png",
                    Tiling = new Vector2(1.1f, 1.1f),
                    ShininessOverride = 5.6f,
                    SpecIntOverride = 1.55f,
                    FresnelOverride = 0.34f
                },
                ["MAT_Torpedo_Bolts_ChromeSteel"] = new VisualOverride
                {
                    BaseColor = new Color(0.92f, 0.96f, 1.00f, 1f),
                    OverrideMainTex = "torpedo_bolts_chromesteel_MainTex.png",
                    OverrideBumpTex = "torpedo_bolts_chromesteel_BumpMap.png",
                    OverrideSpecTex = "torpedo_bolts_chromesteel_SpecTex.png",
                    Tiling = new Vector2(1.4f, 1.4f),
                    ShininessOverride = 7.4f,
                    SpecIntOverride = 2.15f,
                    FresnelOverride = 0.48f
                },

                // #174-1: Ultra-fine 0.1x faintly visible translucent hairline seams on hemispherical AR Dome
                ["MAT_AR_Dome_Hairline_Seam"] = new VisualOverride { BaseColor = new Color(0.08f, 0.18f, 0.26f, 0.32f), UseSolidWhiteTexture = true, IsTransparentHologram = true, ShininessOverride = 2.0f, SpecIntOverride = 0.25f },

                // Passive exterior surfaces pick up environmental light in both sonar states.
                ["MAT_AESA_Sonar_Ceramic"] = new VisualOverride { BaseColor = new Color(0.14f, 0.18f, 0.24f, 1f), Tiling = new Vector2(1.6f, 1.6f), DisableEmission = true, GlowStrength = 0f, SpecIntOverride = 0.32f, FresnelOverride = 0.14f },
                ["MAT_AESA_Sonar_Bezel"] = new VisualOverride { DisableEmission = true, GlowStrength = 0f, SpecIntOverride = .24f, FresnelOverride = .10f, BaseColor = new Color(0.12f, 0.15f, 0.20f, 1f), Tiling = new Vector2(1.2f, 1.2f) },
                ["MAT_AESA_Sonar_Transducer"] = new VisualOverride { DisableEmission = true, GlowStrength = 0f, SpecIntOverride = .26f, FresnelOverride = .12f, BaseColor = new Color(.34f, .39f, .43f, 1f), Tiling = new Vector2(1.6f, 1.6f) },

                // 1,113 Tesla-4680 Subnautica Batteries (#174-2: glow halved from 1.65 -> 0.80 for refined deep-emerald look!)
                ["MAT_Battery_4680_Barrel"] = new VisualOverride { BaseColor = new Color(0.14f, 0.24f, 0.44f, 1f), OverrideMainTex = "battery_4680_barrel_navy_albedo.png", Tiling = new Vector2(1.4f, 1.4f) },
                ["MAT_Battery_4680_Collar"] = new VisualOverride { BaseColor = new Color(0.95f, 0.68f, 0.12f, 1f), OverrideMainTex = "battery_4680_collar_gold_albedo.png", Tiling = new Vector2(1.4f, 1.4f) },
                ["MAT_Battery_4680_Terminal"] = new VisualOverride { BaseColor = new Color(0.32f, 0.37f, 0.44f, 1f), OverrideMainTex = "battery_4680_top_albedo.png" },
                ["MAT_Emissive_Battery_Green"] = new VisualOverride { BaseColor = new Color(0.03f, 0.48f, 0.20f, 1f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.03f, 0.86f, 0.35f), GlowStrength = 0.80f },

                // Hero Emissives, AR Dome, Consoles, Cherenkov Core & Holograms
                ["MAT_Emissive_AR_Dome"] = new VisualOverride { BaseColor = new Color(0.05f, 0.16f, 0.28f, 1f), OverrideMainTex = "ui_ar_dome_standby_cyan.png", OverrideIllumTex = "ui_ar_dome_standby_cyan.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.25f, ShininessOverride = 2.0f, SpecIntOverride = 0.20f },
                ["MAT_Emissive_Console_UI"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.22f, 1f), OverrideMainTex = "ui_bridge_telemetry.png", OverrideIllumTex = "ui_bridge_telemetry.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.40f },
                // GI2-05 + GI4-11: 3 Distinct Bridge Tactical Monitor Materials (zero 3x copy-paste in Shot 22!) + bespoke Prawn Bay Docking UI (GI4-04)!
                ["MAT_Emissive_Tactical_Left"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.22f, 1f), OverrideMainTex = "ui_tactical_left_MainTex.png", FallbackMainTex = "ui_reactor_console.png", OverrideIllumTex = "ui_tactical_left_Illum.png", FallbackIllumTex = "ui_reactor_console_emissive.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.40f },
                ["MAT_Emissive_Tactical_Right"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.22f, 1f), OverrideMainTex = "ui_tactical_right_MainTex.png", FallbackMainTex = "ui_ar_dome_standby_cyan.png", OverrideIllumTex = "ui_tactical_right_Illum.png", FallbackIllumTex = "ui_ar_dome_standby_cyan.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.35f },
                ["MAT_Emissive_PrawnBay_UI"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.22f, 1f), OverrideMainTex = "prawn_bay_docking_ui_MainTex.png", FallbackMainTex = "ui_reactor_console.png", OverrideIllumTex = "prawn_bay_docking_ui_Illum.png", FallbackIllumTex = "ui_reactor_console_emissive.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.45f },
                ["MAT_Emissive_Reactor_Console"] = new VisualOverride { BaseColor = new Color(0.06f, 0.14f, 0.22f, 1f), OverrideMainTex = "ui_reactor_console.png", OverrideIllumTex = "ui_reactor_console_emissive.png", IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.50f },
                ["MAT_Emissive_Locker_Screen"] = new VisualOverride { BaseColor = Color.white, IsEmissive = true, GlowColor = Color.white, GlowStrength = 1.35f },
                ["MAT_Emissive_Cherenkov_Core"] = new VisualOverride { BaseColor = new Color(0.10f, 0.54f, 1.0f, 1f), IsEmissive = true, GlowColor = new Color(0.12f, 0.62f, 1.0f), GlowStrength = 0.65f },
                // #184-6: Crisp pure translucent Fresnel cyan hologram (ZERO blurry stretched hex bitmap!)
                ["MAT_Emissive_Hologram_Blue"] = new VisualOverride { BaseColor = new Color(0.05f, 0.72f, 0.98f, 0.24f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.08f, 0.88f, 1.0f), GlowStrength = 1.55f, IsTransparentHologram = true, FresnelOverride = 0.75f, ShininessOverride = 6.5f },
                // #184-4, VIS6-04 & USER-FIX-14: Crisp translucent Fresnel cyan hologram on genuine 1:64 ALFA-705 replica (sharp hull+sail+6-jet contours!)
                ["MAT_Hologram_Sub_Core"] = new VisualOverride { BaseColor = new Color(0.04f, 0.32f, 0.52f, 0.56f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.08f, 0.84f, 1.0f), GlowStrength = 0.72f, IsTransparentHologram = true, FresnelOverride = 0.92f, ShininessOverride = 7.2f, SpecIntOverride = 1.55f },
                // VIS5-05c: Ultra-soft ethereal holographic projector light cone under 3D mini-sub (NO opaque teal bucket!)
                ["MAT_Holo_Beam_Cone"] = new VisualOverride { BaseColor = new Color(0.04f, 0.72f, 0.96f, 0.14f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.08f, 0.88f, 1.0f), GlowStrength = 0.75f, IsTransparentHologram = true, FresnelOverride = 0.40f, ShininessOverride = 4.0f },
                // NEXT-17: Cozy ~3350K warm-white / warm-gold interior ceiling luminaires & cove lighting across all compartments!
                ["MAT_Emissive_Interior_Cove"] = new VisualOverride { BaseColor = new Color(1.00f, 0.90f, 0.74f, 1f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(1.00f, 0.87f, 0.66f), GlowStrength = 0.80f, ShininessOverride = 2.0f, SpecIntOverride = 0.22f },
                ["MAT_Emissive_Cyan_Accent"] = new VisualOverride { BaseColor = new Color(0.12f, 0.78f, 0.96f, 1f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.14f, 0.86f, 1.0f), GlowStrength = 1.45f },
                ["MAT_Emissive_Floodlight"] = new VisualOverride { BaseColor = new Color(0.95f, 0.98f, 1.0f, 1f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.92f, 0.98f, 1.0f), GlowStrength = 1.65f },
                ["MAT_Emissive_SilentRunning_Red"] = new VisualOverride { BaseColor = new Color(0.22f, 0.02f, 0.02f, 1f), UseSolidWhiteTexture = true, IsEmissive = false, GlowColor = new Color(0.92f, 0.05f, 0.04f), GlowStrength = 0.0f },
                ["MAT_Emissive_PumpJet_Plasma"] = new VisualOverride { BaseColor = new Color(0.06f, 0.66f, 0.98f, 1f), UseSolidWhiteTexture = true, IsEmissive = true, GlowColor = new Color(0.08f, 0.86f, 1.0f), GlowStrength = 2.4f },

                // All 12 Flush 4K Alterra Exterior & Interior Decal Plaques (Alpha Cutout!)
                ["MAT_Decal_ALFA705"] = new VisualOverride { OverrideMainTex = "decal_alfa_705_hero.png", IsDecalCutout = true, ShininessOverride = 4.5f, SpecIntOverride = 0.9f },
                ["MAT_Decal_ALTERRA"] = new VisualOverride { OverrideMainTex = "decal_alterra_logo.png", IsDecalCutout = true, ShininessOverride = 4.5f, SpecIntOverride = 0.9f },
                ["MAT_Decal_Stern_Caution"] = new VisualOverride { OverrideMainTex = "decal_pumpjets_caution.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
                ["MAT_Decal_Sail_705"] = new VisualOverride { OverrideMainTex = "decal_sail_705.png", IsDecalCutout = true, ShininessOverride = 4.5f, SpecIntOverride = 0.9f },
                ["MAT_Decal_Torpedo_01"] = new VisualOverride { OverrideMainTex = "decal_torpedo_tube_01.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
                ["MAT_Decal_Torpedo_02"] = new VisualOverride { OverrideMainTex = "decal_torpedo_tube_02.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
                ["MAT_Decal_Project_705_LIRA"] = new VisualOverride { OverrideMainTex = "decal_project_705_lira.png", IsDecalCutout = true, ShininessOverride = 4.5f, SpecIntOverride = 0.9f },
                ["MAT_Decal_Logistics_Chute"] = new VisualOverride { OverrideMainTex = "decal_logistics_chute.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
                ["MAT_Decal_Prawn_Bay"] = new VisualOverride { OverrideMainTex = "decal_prawn_bay.png", IsDecalCutout = true, ShininessOverride = 3.4f, SpecIntOverride = 0.70f },
                ["MAT_Decal_HV_4680"] = new VisualOverride { OverrideMainTex = "decal_4680_hv.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
                ["MAT_Decal_Nuclear_Sector05"] = new VisualOverride { OverrideMainTex = "decal_nuclear_sector05.png", IsDecalCutout = true, ShininessOverride = 3.8f, SpecIntOverride = 0.80f },
                ["MAT_Decal_Draft_Marks"] = new VisualOverride { OverrideMainTex = "decal_draft_marks.png", IsDecalCutout = true, ShininessOverride = 4.2f, SpecIntOverride = 0.85f },
            };
        }
    }
}
