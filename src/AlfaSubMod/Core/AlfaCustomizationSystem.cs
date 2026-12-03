using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using AlfaSubMod.Assets;

namespace AlfaSubMod.Core
{
    /// <summary>
    /// Interactive bridge terminal target for Submarine Nameplate &amp; Color Customizer (NEXT-03 / REAL-04 / PLAYER-LIVE-01 compatible).
    /// </summary>
    public class AlfaCustomizationTerminalTarget : HandTarget, IHandTarget
    {
        public AlfaCustomizationSystem Customization;

        public void OnHandHover(GUIHand hand)
        {
            if (Customization == null || Customization.IsUIOpen) return;
            try
            {
                HandReticle.main.SetText(
                    HandReticle.TextType.Hand,
                    AlfaLoc.Pick("Alfa-Class Customization", "阿尔法级自定义", "Настройка подлодки «Альфа»"),
                    false,
                    GameInput.Button.LeftHand);
                HandReticle.main.SetText(HandReticle.TextType.HandSubscript, string.Empty, false);
                HandReticle.main.SetIcon(HandReticle.IconType.Rename, 1f);
            }
            catch { }
        }

        public void OnHandClick(GUIHand hand)
        {
            if (Customization == null) return;
            AlfaSoundscapeHarvester.PlayUiClick(transform.position);
            // NEXT-03: Strictly OPEN (never accidentally toggle-close on the same click frame as FPSInputModule!)
            if (!Customization.IsUIOpen)
            {
                Customization.OpenCustomizationUI();
            }
        }
    }

    /// <summary>
    /// USER-FIX-110: Zero-NRE SubName adapter bridging Subnautica's native interactive SubNameInput + uGUI_ColorPicker
    /// directly to AlfaCustomizationSystem's SubmarineName and 4 hull color channels.
    /// </summary>
    public class AlfaSubNameAdapter : SubName
    {
        public AlfaCustomizationSystem Customization;

        public override void Awake()
        {
            rendererInfo = Array.Empty<ColorData>();
            colorsInitialized = 4;
        }

        public override Vector3[] GetColors()
        {
            Vector3[] hsb = new Vector3[4];
            for (int i = 0; i < 4; i++)
            {
                Color c = Customization != null ? Customization.GetChannelColor(i) : Color.white;
                hsb[i] = uGUI_ColorPicker.HSBFromColor(c);
            }
            return hsb;
        }

        public override Vector3 GetColor(int index)
        {
            int clamped = Mathf.Clamp(index, 0, 3);
            Color c = Customization != null ? Customization.GetChannelColor(clamped) : Color.white;
            return uGUI_ColorPicker.HSBFromColor(c);
        }

        public override void SetName(string text)
        {
            string safe = text ?? string.Empty;
            if (hullName != null)
            {
                hullName.text = safe;
            }
            if (pingInstance != null)
            {
                try { pingInstance.SetLabel(safe); } catch { }
            }
            Customization?.SetSubmarineNameFromAdapter(safe);
        }

        public override void SetColor(int index, Vector3 hsb, Color color)
        {
            Customization?.SetChannelColorFromAdapter(Mathf.Clamp(index, 0, 3), color);
        }
    }

    /// <summary>
    /// Cyclops-style Submarine Nameplate & 4-Channel Hull Color Customization System:
    ///   Channel 0: Primary Hull (MAT_Alterra_Hull_White)
    ///   Channel 1: Stripe / Accent (MAT_Alterra_Safety_Orange)
    ///   Channel 2: Secondary Trim (MAT_Alterra_Hull_Gray / MAT_Alterra_Navy)
    ///   Channel 3: 3D Hull Nameplate Text Color
    /// Driven by interactive vanilla SubNameInput + uGUI_ColorPicker + live 3D hull TextMeshPro nameplates.
    /// </summary>
    public class AlfaCustomizationSystem : MonoBehaviour
    {
        [Header("Name & 4-Channel Palette")]
        public string SubmarineName = "ALFA-705";
        // IT21-05 + GI1-27 (Iter 23): Zero-blowout cool ocean porcelain tint paired w/ Pass 8 albedo + Exosuit Skies.Auto & fr=0.00!
        public Color Channel0_PrimaryHull = new Color(0.76f, 0.82f, 0.89f, 1f);
        public Color Channel1_StripeAccent = new Color(0.91f, 0.32f, 0.05f, 1f);
        public Color Channel2_SecondaryTrim = new Color(0.22f, 0.27f, 0.33f, 1f);
        public Color Channel3_NameplateText = new Color(0.05f, 0.90f, 1.0f, 1f);

        private bool _uiOpen;
        private bool _wasBoundSelected;
        private bool _syncingBoundUi;
        private SubNameInput _boundSubNameInput;
        private AlfaSubNameAdapter _boundAdapter;

        public bool IsUIOpen => _uiOpen || (_boundSubNameInput != null && _boundSubNameInput.selected);
        public int TintedMaterialCount { get; private set; }

        private AlfaSubRig _rig;
        private readonly List<Material> _channel0Materials = new List<Material>();
        private readonly List<Material> _channel1Materials = new List<Material>();
        private readonly List<Material> _channel2Materials = new List<Material>();
        private readonly List<TextMeshPro> _hullNameplates = new List<TextMeshPro>();

        private bool _materialsScanned;

        private void Start()
        {
            _rig = GetComponent<AlfaSubRig>();
            ScanHullMaterials();
            EnsureHullNameplates();
            AttachCustomizationTerminal();
            ApplyCustomization();
        }

        private void Update()
        {
            if (_boundSubNameInput != null)
            {
                // NEXT-03: Keep custom bilingual reticle key & generous 6.0m interaction radius enforced every frame
                if (_boundSubNameInput.hoverTextKey != "Alfa_SubNameConsole")
                {
                    _boundSubNameInput.hoverTextKey = "Alfa_SubNameConsole";
                }
                if (_boundSubNameInput.terminationSqrDistance < 36f)
                {
                    _boundSubNameInput.terminationSqrDistance = 36f;
                }

                bool nowSelected = _boundSubNameInput.selected;
                if (nowSelected && !_wasBoundSelected)
                {
                    _uiOpen = true;
                }
                else if (_wasBoundSelected && !nowSelected)
                {
                    _uiOpen = false;
                }
                _wasBoundSelected = nowSelected;
            }

            // Allow crisp Escape or Right-Mouse exit whenever customization screen is open
            if (IsUIOpen && (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1)))
            {
                CloseCustomizationUI();
            }
        }

        private void AttachCustomizationTerminal()
        {
            if (_rig == null || _rig.CustomizationTerminalMount == null) return;
            Transform mount = _rig.CustomizationTerminalMount;
            // USER-FIX-89 + USER-FIX-110: Sits cleanly proud of Solid_BridgeWallBezel_Port (z=+18.180f) for REAL-04 / PLAYER-LIVE-01
            // Targeting.GetTarget raycasts, while tucked 1.2cm behind the interactive SubNameScreen Canvas (z=+18.214f) so
            // uGUI_GraphicRaycaster receives direct clicks on SubNameInput, uGUI_ColorPicker, and the 4 preset buttons!
            mount.localPosition = new Vector3(-1.22f, 1.520f, 18.190f);
            mount.localRotation = Quaternion.Euler(0f, 180f, 0f);
            AlfaCustomizationTerminalTarget ht = mount.GetComponent<AlfaCustomizationTerminalTarget>()
                                                 ?? mount.gameObject.AddComponent<AlfaCustomizationTerminalTarget>();
            ht.Customization = this;
            BoxCollider col = mount.GetComponent<BoxCollider>() ?? mount.gameObject.AddComponent<BoxCollider>();
            col.size = new Vector3(0.76f, 0.58f, 0.024f);
            AlfaVanillaReuseLibrary.ConfigureUseableInteractable(mount.gameObject, col);
        }

        public void BindInteractiveSubNameScreen(SubNameInput subNameInput, AlfaSubNameAdapter adapter)
        {
            _boundSubNameInput = subNameInput;
            _boundAdapter = adapter;

            if (_boundAdapter != null)
            {
                _boundAdapter.Customization = this;
                if (_boundAdapter.pingInstance == null)
                {
                    _boundAdapter.pingInstance = GetComponent<PingInstance>() ?? GetComponentInChildren<PingInstance>(true);
                }
                if (_boundAdapter.hullName == null)
                {
                    Transform existingProxy = _boundAdapter.transform.Find("Alfa_SubNameProxyText");
                    GameObject proxyGo = existingProxy != null ? existingProxy.gameObject : new GameObject("Alfa_SubNameProxyText");
                    proxyGo.transform.SetParent(_boundAdapter.transform, false);
                    RectTransform rt = proxyGo.GetComponent<RectTransform>() ?? proxyGo.AddComponent<RectTransform>();
                    rt.sizeDelta = Vector2.zero;
                    TextMeshProUGUI proxyTmp = proxyGo.GetComponent<TextMeshProUGUI>() ?? proxyGo.AddComponent<TextMeshProUGUI>();
                    AlfaVanillaUiTheme.ApplyTmpFont(proxyTmp);
                    proxyTmp.color = Color.clear;
                    proxyTmp.raycastTarget = false;
                    proxyTmp.text = SubmarineName ?? "ALFA-705";
                    _boundAdapter.hullName = proxyTmp;
                }
                else
                {
                    _boundAdapter.hullName.text = SubmarineName ?? "ALFA-705";
                }
            }

            if (_boundSubNameInput == null) return;

            bool prevSync = _syncingBoundUi;
            _syncingBoundUi = true;
            try
            {
                AlfaLoc.RegisterAll();
                _boundSubNameInput.hoverTextKey = "Alfa_SubNameConsole";
                _boundSubNameInput.terminationSqrDistance = 36f;
                _boundSubNameInput.acceptedMouseButtonsForActivation = new[] { true, false, false };
                if (_boundSubNameInput.uiActive != null) _boundSubNameInput.uiActive.SetActive(true);
                if (_boundSubNameInput.uiInactive != null) _boundSubNameInput.uiInactive.SetActive(false);

                if (_boundSubNameInput.inputField != null)
                {
                    _boundSubNameInput.inputField.characterLimit = 18;
                    _boundSubNameInput.inputField.SetTextWithoutNotify(SubmarineName ?? "ALFA-705");
                }
                _boundSubNameInput.SetTarget(_boundAdapter);
                // Re-assert 6.0m radius & active state after SetTarget()
                _boundSubNameInput.terminationSqrDistance = 36f;
                if (_boundSubNameInput.uiActive != null) _boundSubNameInput.uiActive.SetActive(true);
                if (_boundSubNameInput.uiInactive != null) _boundSubNameInput.uiInactive.SetActive(false);

                // Select Tab 1 (Stripe Accent — vivid 94.5% saturation Alterra Orange) by default without mutating hull colors
                // so uGUI_ColorPicker displays its full vibrant HSB rainbow spectrum instead of desaturated white Channel 0!
                _boundSubNameInput.SetSelected(1);
                if (_boundSubNameInput.inputField != null && _boundSubNameInput.inputField.text != SubmarineName)
                {
                    _boundSubNameInput.inputField.SetTextWithoutNotify(SubmarineName ?? "ALFA-705");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AlfaCustomization] Non-fatal BindInteractiveSubNameScreen warning: {ex.Message}");
            }
            finally
            {
                _syncingBoundUi = prevSync;
            }
        }

        private void SyncBoundSubNameScreen()
        {
            if (_syncingBoundUi) return;
            _syncingBoundUi = true;
            try
            {
                if (_boundAdapter != null && _boundAdapter.hullName != null)
                {
                    _boundAdapter.hullName.text = SubmarineName ?? "ALFA-705";
                }
                if (_boundSubNameInput != null)
                {
                    if (_boundSubNameInput.inputField != null && _boundSubNameInput.inputField.text != SubmarineName)
                    {
                        _boundSubNameInput.inputField.SetTextWithoutNotify(SubmarineName ?? "ALFA-705");
                    }
                    if (_boundAdapter != null)
                    {
                        _boundSubNameInput.OnColorsDeserialize(_boundAdapter.GetColors());
                    }
                }
            }
            catch { }
            finally
            {
                _syncingBoundUi = false;
            }
        }

        internal void SetSubmarineNameFromAdapter(string newName)
        {
            if (_syncingBoundUi) return;

            // [A4-05] Guard against external/accidental TMP_InputField scans or un-opened WorldSpace SubNameInput callbacks
            // overwriting SubmarineName when the user has not opened or focused the Bridge Customization terminal!
            bool userEditingName = IsUIOpen ||
                                   (_boundSubNameInput != null &&
                                    _boundSubNameInput.inputField != null &&
                                    _boundSubNameInput.inputField.isFocused);
            if (!userEditingName)
            {
                SyncBoundSubNameScreen();
                return;
            }

            bool prevSync = _syncingBoundUi;
            _syncingBoundUi = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(newName))
                {
                    SubmarineName = newName.Trim();
                    if (SubmarineName.Length > 18) SubmarineName = SubmarineName.Substring(0, 18);
                }
                if (_boundAdapter != null && _boundAdapter.hullName != null)
                {
                    _boundAdapter.hullName.text = SubmarineName;
                }
                ApplyNameplates();
            }
            finally
            {
                _syncingBoundUi = prevSync;
            }
        }

        internal void SetChannelColorFromAdapter(int channelIndex, Color color)
        {
            if (_syncingBoundUi) return;
            bool prevSync = _syncingBoundUi;
            _syncingBoundUi = true;
            try
            {
                color.a = 1f;
                switch (channelIndex)
                {
                    case 0: Channel0_PrimaryHull = color; break;
                    case 1: Channel1_StripeAccent = color; break;
                    case 2: Channel2_SecondaryTrim = color; break;
                    case 3: Channel3_NameplateText = color; break;
                }
                ApplyCustomization();
            }
            finally
            {
                _syncingBoundUi = prevSync;
            }
        }

        public void ScanHullMaterials()
        {
            _channel0Materials.Clear();
            _channel1Materials.Clear();
            _channel2Materials.Clear();

            var seen = new HashSet<Material>();
            Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer rend = renderers[r];
                if (rend == null) continue;
                string goName = rend.gameObject.name;
                // Skip decals, glass, interior white, and emissives to preserve crisp LookDev fidelity
                if (goName.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (goName.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                Material[] mats = rend.sharedMaterials;
                if (mats == null) continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    Material mat = mats[m];
                    if (mat == null || !seen.Add(mat)) continue;
                    string mn = mat.name;

                    if (mn.IndexOf("Alterra_Hull_White", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _channel0Materials.Add(mat);
                    }
                    else if (mn.IndexOf("Alterra_Safety_Orange", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             mn.IndexOf("Accent_Orange", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _channel1Materials.Add(mat);
                    }
                    else if (mn.IndexOf("Alterra_Hull_Gray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             mn.IndexOf("Alterra_Navy", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _channel2Materials.Add(mat);
                    }
                }
            }

            _materialsScanned = true;
            TintedMaterialCount = _channel0Materials.Count + _channel1Materials.Count + _channel2Materials.Count;
        }

        private void EnsureHullNameplates()
        {
            TMP_FontAsset vanillaFont = AlfaVanillaUiTheme.GetSubnauticaTmpFont();
            if (_hullNameplates.Count >= 2 && _hullNameplates[0] != null)
            {
                if (vanillaFont != null)
                {
                    for (int i = 0; i < _hullNameplates.Count; i++)
                    {
                        if (_hullNameplates[i] != null && _hullNameplates[i].font != vanillaFont)
                        {
                            _hullNameplates[i].font = vanillaFont;
                        }
                    }
                }
                return;
            }
            _hullNameplates.Clear();

            Transform existing = transform.Find("Alfa_3D_Nameplates");
            if (existing == null)
            {
                GameObject root = new GameObject("Alfa_3D_Nameplates");
                root.transform.SetParent(transform, false);
                existing = root.transform;
            }

            // #180: Mount 3D Starboard & Port nameplates cleanly proud (+4.5cm) & tangent to the smooth upper white
            // midship hull shoulder (R=4.0m at Y=+1.68m, Z=+9.2m) — completely clear of the dark S5 sail root collar
            // above, the 705 sail decal, and the lower hull decals, mathematically impossible to bury!
            const float hullRadius = 4.385f;
            const float tiltDeg = 24.8f;
            float rad = tiltDeg * Mathf.Deg2Rad;
            float nx = Mathf.Cos(rad);
            float ny = Mathf.Sin(rad);

            Vector3 stbdNormal = new Vector3(nx, ny, 0f);
            Vector3 stbdUp = new Vector3(-ny, nx, 0f);
            Vector3 portNormal = new Vector3(-nx, ny, 0f);
            Vector3 portUp = new Vector3(ny, nx, 0f);

            var specs = new (string name, Vector3 pos, Quaternion rot)[]
            {
                ("Nameplate_Starboard", new Vector3(nx * hullRadius, ny * hullRadius, 9.2f), Quaternion.LookRotation(-stbdNormal, stbdUp)),
                ("Nameplate_Port", new Vector3(-nx * hullRadius, ny * hullRadius, 9.2f), Quaternion.LookRotation(-portNormal, portUp))
            };

            foreach (var s in specs)
            {
                Transform child = existing.Find(s.name);
                GameObject go = child != null ? child.gameObject : new GameObject(s.name);
                go.transform.SetParent(existing, false);
                go.transform.localPosition = s.pos;
                go.transform.localRotation = s.rot;

                TextMeshPro tmp = go.GetComponent<TextMeshPro>() ?? go.AddComponent<TextMeshPro>();
                if (vanillaFont != null)
                {
                    tmp.font = vanillaFont;
                }
                tmp.text = SubmarineName;
                tmp.fontSize = 5.0f;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.color = Channel3_NameplateText;
                tmp.rectTransform.sizeDelta = new Vector2(4.2f, 0.85f);
                _hullNameplates.Add(tmp);
            }
        }

        // ==================== PUBLIC CUSTOMIZATION API ====================

        public void SetSubmarineName(string newName)
        {
            if (string.IsNullOrWhiteSpace(newName)) return;
            SubmarineName = newName.Trim();
            if (SubmarineName.Length > 18) SubmarineName = SubmarineName.Substring(0, 18);
            ApplyNameplates();
            SyncBoundSubNameScreen();
        }

        public void SetChannelColor(int channelIndex, Color color)
        {
            color.a = 1f;
            switch (channelIndex)
            {
                case 0: Channel0_PrimaryHull = color; break;
                case 1: Channel1_StripeAccent = color; break;
                case 2: Channel2_SecondaryTrim = color; break;
                case 3: Channel3_NameplateText = color; break;
            }
            ApplyCustomization();
        }

        public Color GetChannelColor(int channelIndex)
        {
            switch (Mathf.Clamp(channelIndex, 0, 3))
            {
                case 0: return Channel0_PrimaryHull;
                case 1: return Channel1_StripeAccent;
                case 2: return Channel2_SecondaryTrim;
                case 3: return Channel3_NameplateText;
                default: return Color.white;
            }
        }

        public void ApplyPreset(string presetName)
        {
            string key = (presetName ?? string.Empty).Trim();
            switch (key.ToUpperInvariant())
            {
                case "ALTERRA":
                    Channel0_PrimaryHull = new Color(0.76f, 0.82f, 0.89f, 1f);
                    Channel1_StripeAccent = new Color(0.91f, 0.32f, 0.05f, 1f);
                    Channel2_SecondaryTrim = new Color(0.22f, 0.27f, 0.33f, 1f);
                    Channel3_NameplateText = new Color(0.05f, 0.90f, 1.0f, 1f);
                    break;
                case "STEALTH":
                    Channel0_PrimaryHull = new Color(0.16f, 0.19f, 0.23f, 1f);
                    Channel1_StripeAccent = new Color(0.85f, 0.12f, 0.14f, 1f);
                    Channel2_SecondaryTrim = new Color(0.09f, 0.11f, 0.14f, 1f);
                    Channel3_NameplateText = new Color(1.0f, 0.25f, 0.25f, 1f);
                    break;
                case "ARCTIC":
                    Channel0_PrimaryHull = new Color(0.95f, 0.98f, 1.0f, 1f);
                    Channel1_StripeAccent = new Color(0.08f, 0.62f, 0.95f, 1f);
                    Channel2_SecondaryTrim = new Color(0.35f, 0.45f, 0.54f, 1f);
                    Channel3_NameplateText = new Color(0.2f, 0.85f, 1.0f, 1f);
                    break;
                case "PROJECT705":
                case "PROJ-705":
                case "PROJECT-705":
                    Channel0_PrimaryHull = new Color(0.32f, 0.36f, 0.40f, 1f);
                    Channel1_StripeAccent = new Color(0.76f, 0.20f, 0.16f, 1f);
                    Channel2_SecondaryTrim = new Color(0.14f, 0.16f, 0.19f, 1f);
                    Channel3_NameplateText = new Color(0.95f, 0.85f, 0.35f, 1f);
                    break;
            }
            ApplyCustomization();
        }

        public void ApplyCustomization()
        {
            if (_rig == null) _rig = GetComponent<AlfaSubRig>();
            if (!_materialsScanned) ScanHullMaterials();
            EnsureHullNameplates();

            if (_rig != null)
            {
                _rig.SetHullColors(Channel0_PrimaryHull, Channel1_StripeAccent, Channel2_SecondaryTrim, Channel3_NameplateText);
            }
            ApplyColorToList(_channel0Materials, Channel0_PrimaryHull);
            ApplyColorToList(_channel1Materials, Channel1_StripeAccent);
            ApplyColorToList(_channel2Materials, Channel2_SecondaryTrim);
            ApplyNameplates();
            SyncBoundSubNameScreen();
        }

        private static void ApplyColorToList(List<Material> materials, Color color)
        {
            for (int i = 0; i < materials.Count; i++)
            {
                Material m = materials[i];
                if (m == null) continue;
                if (m.HasProperty("_Color")) m.SetColor("_Color", color);
                else if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            }
        }

        private void ApplyNameplates()
        {
            TMP_FontAsset vanillaFont = AlfaVanillaUiTheme.GetSubnauticaTmpFont();
            for (int i = 0; i < _hullNameplates.Count; i++)
            {
                TextMeshPro tmp = _hullNameplates[i];
                if (tmp == null) continue;
                if (vanillaFont != null && tmp.font != vanillaFont)
                {
                    tmp.font = vanillaFont;
                }
                tmp.text = SubmarineName;
                tmp.color = Channel3_NameplateText;
            }
            if (_boundAdapter != null && _boundAdapter.pingInstance != null)
            {
                try { _boundAdapter.pingInstance.SetLabel(SubmarineName); } catch { }
            }
            SubRoot subRoot = GetComponent<SubRoot>();
            if (subRoot != null)
            {
                subRoot.subName = SubmarineName;
            }
        }

        public void OpenCustomizationUI()
        {
            _uiOpen = true;
            if (_boundSubNameInput != null &&
                Player.main != null &&
                Vector3.Distance(Player.main.transform.position, transform.position) < 40f &&
                !AlfaSubController.SuppressHudForScreenshots)
            {
                try
                {
                    _boundSubNameInput.terminationSqrDistance = 36f;
                    // NEXT-03: Pass lockMovement = !Plugin.IsAutomatedTestRunning so live players get full camera lock +
                    // free WorldSpace cursor over SubNameInput, uGUI_ColorPicker & the 4 preset buttons (disabling GUIHand
                    // click-stealing while open!), while headless automated bots never freeze their scripted walk!
                    bool lockMovement = !Plugin.IsAutomatedTestRunning;
                    _boundSubNameInput.Select(lockMovement);
                    _wasBoundSelected = _boundSubNameInput.selected;
                    if (lockMovement && _boundSubNameInput.inputField != null)
                    {
                        _boundSubNameInput.inputField.ActivateInputField();
                    }
                }
                catch { }
            }
        }

        public void CloseCustomizationUI()
        {
            _uiOpen = false;
            _wasBoundSelected = false;
            if (_boundSubNameInput != null)
            {
                try
                {
                    if (_boundSubNameInput.inputField != null && _boundSubNameInput.inputField.isFocused)
                    {
                        _boundSubNameInput.inputField.DeactivateInputField();
                    }
                    _boundSubNameInput.Deselect();
                }
                catch { }
            }
        }

        public void ToggleCustomizationUI()
        {
            if (IsUIOpen) CloseCustomizationUI();
            else OpenCustomizationUI();
        }
    }
}
