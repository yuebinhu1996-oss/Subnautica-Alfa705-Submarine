using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Nautilus.Commands;
using Nautilus.Handlers;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AlfaSubMod.Testing
{
    [Serializable]
    public class AutoTestTriggerConfig
    {
        public int iteration = 1;
        public string output_dir = @"C:\gemini2\AlfaSubMod_Next\test_runs\iter_1";
        public bool skip_quit = false;
        public float timeout_seconds = 420f;
        public string[] screenshot_files;
    }

    [Serializable]
    public class FeatureCheckResult
    {
        public string id;
        public string name;
        public bool passed;
        public string details;
        public Dictionary<string, object> metrics = new Dictionary<string, object>();
    }

    [Serializable]
    public class ScreenshotRecord
    {
        public string filename;
        public string path;
        public bool captured;
        public long file_bytes;
        public int width;
        public int height;
        public string camera_note;
    }

    [Serializable]
    public class InGameTestReport
    {
        public int iteration;
        public string timestamp_utc;
        public string unity_version;
        public string color_space;
        public string screen_resolution;
        public bool overall_passed;
        public int pass_count;
        public int fail_count;
        public double spawn_time_ms;
        public float avg_fps;
        public float min_fps;
        public float max_fps;
        public int total_meshes;
        public int total_renderers;
        public int total_materials;
        public int missing_shader_count;
        public int missing_texture_count;
        public List<string> missing_shader_names = new List<string>();
        public List<string> caught_exceptions = new List<string>();
        public List<FeatureCheckResult> features = new List<FeatureCheckResult>();
        public List<ScreenshotRecord> screenshots = new List<ScreenshotRecord>();
    }

    /// <summary>
    /// Interactive console commands and unattended automated live in-game test harness
    /// for the Project 705 Alfa-Class Submarine Mod.
    /// </summary>
    public partial class InGameTestHarness : MonoBehaviour
    {
        public static readonly string TriggerFilePath = Path.Combine(
            Environment.GetEnvironmentVariable("ALFA_TEST_RUNS") ?? @"C:\gemini2\AlfaSubMod_Next\test_runs",
            "AUTO_TEST_TRIGGER.json");
        public const string PlaytestTriggerFilePath = @"C:\gemini2\AlfaSubMod_Next\test_runs\PLAYTEST_TRIGGER.json";
        public const string LiveAuditTriggerFilePath = @"C:\gemini2\AlfaSubMod_Next\test_runs\LIVE_AUDIT_TRIGGER.json";
        public const string LiveSpawnTriggerFilePath = @"C:\gemini2\AlfaSubMod_Next\test_runs\LIVE_SPAWN_TRIGGER.json";
        public const string LiveSpawnResultFilePath = @"C:\gemini2\AlfaSubMod_Next\test_runs\LIVE_SPAWN_RESULT.json";

        [Serializable]
        public class LiveSpawnTriggerConfig
        {
            public string location = "auto";      // "auto" | "ahead" | "open_water"
            public bool board_bridge = false;     // true = place player directly inside Upper Bridge; false = outside Forward Airlock / current spot
            public bool equip_full = true;        // true = 6 rods, 16 torpedoes, 8 upgrades, Prawn Suit
            public bool auto_enter_creative = true;
        }

        private float _nextLiveSpawnPollTime;
        private bool _liveSpawnRunning;

        public static InGameTestHarness Instance { get; private set; }
        public static GameObject ActiveSubmarine { get; internal set; }

        /// <summary>
        /// Delegate wired by Plugin.cs to spawn the submarine synchronously at a world position/rotation.
        /// Signature: (Vector3 pos, Quaternion rot) -> GameObject.
        /// </summary>
        public static Func<Vector3, Quaternion, GameObject> SpawnSubmarineCallback;

        /// <summary>
        /// Delegate wired by Plugin.cs to spawn the submarine asynchronously (ensures vanilla glass materials load first).
        /// </summary>
        public static Func<Vector3, Quaternion, Action<GameObject>, IEnumerator> SpawnSubmarineAsyncCallback;

        /// <summary>
        /// Delegate wired by Plugin.cs to suppress custom IMGUI HUD overlays during clean screenshot captures.
        /// </summary>
        public static Action<bool> CustomSetHudSuppressed;

        /// <summary>
        /// Delegate wired by Plugin.cs to run direct strongly-typed subsystem checks once all modules are integrated.
        /// </summary>
        public static Func<GameObject, InGameTestReport, IEnumerator> SubsystemTestRunner;

        /// <summary>
        /// Delegate wired by Plugin.cs to fully equip the Alfa Submarine & spawn a nearby Prawn Suit for live player playtesting.
        /// </summary>
        public static Func<GameObject, IEnumerator> PreparePlaytestSubmarineCallback;

        private static ManualLogSource Log => Plugin.Log;

        private AutoTestTriggerConfig _triggerConfig;
        internal string RunOutputDirectory => _triggerConfig?.output_dir;
        private string _exitDiagnosticsPath;
        private readonly Dictionary<string, int> _destroyActivationTraces = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _kinematicWarningTraces = new Dictionary<string, int>();
        private bool _autoTestActive;
        private bool _playtestMode;
        private bool _mainMenuTriggered;
        private float _mainMenuReadySince = -1f;
        private float _worldReadySince = -1f;
        private float _streamerReadySince = -1f;
        private bool _worldSuiteStarted;
        private bool _worldSuiteRunning;
        private float _nextHeartbeatTime;
        private float _nextPollTime;
        private Vector3 _lastSubSpawnPos = new Vector3(-460f, -26f, -240f);
        private Quaternion _lastSubSpawnRot = Quaternion.Euler(0f, -25f, 0f);
        private readonly List<string> _caughtExceptions = new List<string>();
        private float _autoTestStartRealtime;

        // Bright sunlit wide-open ocean candidates (open sky above, seabed <= -55m, 0 kelp/rocks/wrecks)
        private static readonly Vector3[] OpenWaterCandidates = new[]
        {
            new Vector3(-460f, -26f, -240f),  // West Grassy Plateaus / Sparse Reef open water
            new Vector3(-280f, -25f, 480f),   // North Grassy Plateaus / Underwater Islands border
            new Vector3(420f, -26f, 380f),    // North-East Mushroom/Grassy open sunlit ocean
            new Vector3(-520f, -26f, 120f),   // Far West Grassy Plateaus bright turquoise open water
            new Vector3(-390f, -26f, 160f),   // Central-West Grassy Plateaus
        };
        private static readonly Vector3 DefaultTestWaterPos = new Vector3(-460f, -26f, -240f);

        private static bool _consoleCommandsRegistered;
        public static bool IsApplicationQuitting { get; private set; }

        static InGameTestHarness()
        {
            Application.quitting += () => IsApplicationQuitting = true;
        }

        public static void Initialize()
        {
            if (Instance == null)
            {
                var go = new GameObject("AlfaSubMod_InGameTestHarness");
                go.hideFlags = HideFlags.HideAndDontSave;
                DontDestroyOnLoad(go);
                Instance = go.AddComponent<InGameTestHarness>();
            }

            if (!_consoleCommandsRegistered)
            {
                _consoleCommandsRegistered = true;
                RegisterConsoleCommands();
            }
        }

        /// <summary>
        /// Rock-solid entry point invoked by Harmony Postfix on uGUI_MainMenu.Update/Start
        /// (and StartScreen) to guarantee the automated test harness is alive and active.
        /// </summary>
        public static void EnsureAutoTestStarted(string source = "unknown")
        {
            if (!File.Exists(TriggerFilePath) && !File.Exists(PlaytestTriggerFilePath)) return;

            if (Instance == null)
            {
                Log?.LogInfo($"[AlfaTestHarness] Re-creating persistent harness from {source}...");
                Initialize();
            }

            if (Instance != null && !Instance._autoTestActive)
            {
                Log?.LogInfo($"[AlfaTestHarness] Activating AutoTest/Playtest from {source}...");
                Instance.CheckForAutoTestTrigger();
            }
        }

        private static void RegisterConsoleCommands()
        {
            try
            {
                ConsoleCommandsHandler.RegisterConsoleCommands(typeof(AlfaConsoleCommands));
                Log?.LogInfo("[AlfaTestHarness] Registered interactive console commands: spawnalfa, alfateleport, alfatest, alfacapture, alfasilent, alfafire");
            }
            catch (Exception ex)
            {
                Log?.LogError($"[AlfaTestHarness] Failed to register console commands: {ex}");
            }
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            gameObject.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(gameObject);
            Application.runInBackground = true;

            Application.logMessageReceived -= OnUnityLogMessage;
            Application.logMessageReceived += OnUnityLogMessage;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;

            CheckForAutoTestTrigger();
        }

        private void OnDestroy()
        {
            if (Instance == this) LaunchAudioCapture.StopActive();
            if (_exitDiagnosticsPath != null)
            {
                try { File.WriteAllText(_exitDiagnosticsPath, JsonConvert.SerializeObject(_destroyActivationTraces, Formatting.Indented)); }
                catch (Exception ex) { Log?.LogWarning("[AlfaTestHarness] Could not save shutdown traces: " + ex.Message); }
            }
            Log?.LogWarning($"[AlfaTestHarness] OnDestroy fired (activeScene={SceneManager.GetActiveScene().name}, autoTestActive={_autoTestActive}, worldSuiteRunning={_worldSuiteRunning})");
            Application.logMessageReceived -= OnUnityLogMessage;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (Instance == this) Instance = null;
        }

        private void OnUnityLogMessage(string condition, string stackTrace, LogType type)
        {
            if (_autoTestActive && type == LogType.Warning && condition != null &&
                condition.StartsWith("Kinematic body only supports Speculative Continuous collision detection", StringComparison.Ordinal))
            {
                string trace = Environment.StackTrace;
                _kinematicWarningTraces.TryGetValue(trace, out int occurrences);
                _kinematicWarningTraces[trace] = occurrences + 1;
            }
            if (_exitDiagnosticsPath != null && type == LogType.Error && condition != null &&
                condition.StartsWith("GameObjects can not be made active when they are being destroyed.", StringComparison.Ordinal))
            {
                string trace = (stackTrace ?? "") + "\n" + Environment.StackTrace;
                _destroyActivationTraces.TryGetValue(trace, out int occurrences);
                _destroyActivationTraces[trace] = occurrences + 1;
            }
            if (type == LogType.Exception || type == LogType.Error)
            {
                // #474: Ignore benign Unity/Subnautica offline telemetry & VR init logs unrelated to AlfaSubMod
                if (!string.IsNullOrEmpty(condition) &&
                    (condition.IndexOf("Unable to complete SSL connection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     condition.IndexOf("error sending request to sentry", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     condition.IndexOf("OpenVR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     condition.IndexOf("UnityAnalytics", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     condition.IndexOf("Curl error", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return;
                }
                if (_caughtExceptions.Count < 100)
                {
                    string shortStack = string.IsNullOrEmpty(stackTrace) ? "" : stackTrace.Split('\n').FirstOrDefault();
                    _caughtExceptions.Add($"[{type}] {condition} | {shortStack}");
                }
            }
        }

        private void CheckForAutoTestTrigger()
        {
            try
            {
                if (File.Exists(TriggerFilePath))
                {
                    string json = File.ReadAllText(TriggerFilePath);
                    _triggerConfig = JsonConvert.DeserializeObject<AutoTestTriggerConfig>(json) ?? new AutoTestTriggerConfig();
                    if (string.IsNullOrWhiteSpace(_triggerConfig.output_dir))
                    {
                        _triggerConfig.output_dir = $@"C:\gemini2\AlfaSubMod_Next\test_runs\iter_{_triggerConfig.iteration}";
                    }
                    Directory.CreateDirectory(_triggerConfig.output_dir);

                    _playtestMode = false;
                    _autoTestActive = true;
                    _autoTestStartRealtime = Time.realtimeSinceStartup;
                    _nextHeartbeatTime = Time.realtimeSinceStartup + 5f;
                    _nextPollTime = Time.realtimeSinceStartup + 0.25f;
                    Application.runInBackground = true;
                    Log?.LogInfo($"[AlfaTestHarness] AUTO_TEST_TRIGGER detected! Iteration={_triggerConfig.iteration}, OutputDir={_triggerConfig.output_dir}. Driving boot state machine in Update() with runInBackground=true.");
                    return;
                }

                if (File.Exists(LiveAuditTriggerFilePath))
                {
                    _liveAuditMode = true;
                    _playtestMode = false;
                    _autoTestActive = true;
                    _autoTestStartRealtime = Time.realtimeSinceStartup;
                    _nextHeartbeatTime = Time.realtimeSinceStartup + 5f;
                    _nextPollTime = Time.realtimeSinceStartup + 0.25f;
                    Application.runInBackground = true;
                    Log?.LogInfo("[AlfaTestHarness] LIVE_AUDIT_TRIGGER detected! Will enter Creative Mode and run continuous 30-minute live multi-phase audit + RPC probe.");
                    return;
                }

                if (File.Exists(PlaytestTriggerFilePath))
                {
                    _playtestMode = true;
                    _autoTestActive = true;
                    _autoTestStartRealtime = Time.realtimeSinceStartup;
                    _nextHeartbeatTime = Time.realtimeSinceStartup + 5f;
                    _nextPollTime = Time.realtimeSinceStartup + 0.25f;
                    Application.runInBackground = true;
                    Log?.LogInfo("[AlfaTestHarness] PLAYTEST_TRIGGER detected! Will auto-enter Creative Mode, spawn fully-equipped Alfa-Class Submarine + nearby Prawn Suit, and hand live control to the player.");
                    return;
                }

                Log?.LogInfo("[AlfaTestHarness] No AUTO_TEST_TRIGGER.json or PLAYTEST_TRIGGER.json found; running in normal interactive mode.");
            }
            catch (Exception ex)
            {
                Log?.LogError($"[AlfaTestHarness] Error reading trigger json: {ex}");
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Log?.LogInfo($"[AlfaTestHarness] Scene loaded: {scene.name} (mode={mode})");
            Application.runInBackground = true;
        }

        internal static Texture2D CaptureProbeImage()
        {
            if (!Application.isBatchMode) return ScreenCapture.CaptureScreenshotAsTexture();
            var camera = Camera.main;
            var oldTarget = camera.targetTexture;
            var oldActive = RenderTexture.active;
            var target = RenderTexture.GetTemporary(640, 360, 24, RenderTextureFormat.ARGB32);
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                image.Apply();
                return image;
            }
            finally
            {
                camera.targetTexture = oldTarget;
                RenderTexture.active = oldActive;
                RenderTexture.ReleaseTemporary(target);
            }
        }
        private readonly bool _quietTest = Environment.GetEnvironmentVariable("ALFA_LOW_IMPACT_TEST") == "1";

        private void Update()
        {
            if (_quietTest)
            {
                if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
                if (Application.targetFrameRate != 15) Application.targetFrameRate = 15;
                if (AudioListener.volume > 0f) AudioListener.volume = 0f;
            }
            LaunchAudioCapture.StopExpired();
            if (!Application.runInBackground)
            {
                Application.runInBackground = true;
            }

            // Poll LIVE_SPAWN_TRIGGER.json every 0.5s even during normal interactive gameplay so an external
            // signal can spawn the fully-equipped Project 705 submarine on demand once the player is ready!
            float liveNow = Time.realtimeSinceStartup;
            if (!_liveSpawnRunning && liveNow >= _nextLiveSpawnPollTime)
            {
                _nextLiveSpawnPollTime = liveNow + 0.5f;
                if (File.Exists(LiveSpawnTriggerFilePath))
                {
                    LiveSpawnTriggerConfig liveCfg = new LiveSpawnTriggerConfig();
                    try
                    {
                        string rawJson = File.ReadAllText(LiveSpawnTriggerFilePath);
                        if (!string.IsNullOrWhiteSpace(rawJson))
                        {
                            liveCfg = JsonConvert.DeserializeObject<LiveSpawnTriggerConfig>(rawJson) ?? new LiveSpawnTriggerConfig();
                        }
                        File.Delete(LiveSpawnTriggerFilePath);
                    }
                    catch (Exception ex)
                    {
                        Log?.LogWarning($"[AlfaTestHarness] LiveSpawn trigger read/delete warning: {ex.Message}");
                    }
                    Log?.LogInfo($"[AlfaTestHarness] LIVE_SPAWN_TRIGGER detected (location={liveCfg.location}, board_bridge={liveCfg.board_bridge}, equip={liveCfg.equip_full})!");
                    StartCoroutine(RunLiveSpawnOnDemandRoutine(liveCfg));
                }
            }

            if (!_autoTestActive) return;

            if (_worldSuiteStarted) return;

            float now = Time.realtimeSinceStartup;
            if (now < _nextPollTime) return;
            _nextPollTime = now + 0.25f;

            string sceneName = SceneManager.GetActiveScene().name;
            bool isMainScene = string.Equals(sceneName, "Main", StringComparison.OrdinalIgnoreCase);
            bool hasMenu = uGUI_MainMenu.main != null && uGUI_MainMenu.main.gameObject.activeInHierarchy;
            bool saveBusy = SaveLoadManager.main != null && SaveLoadManager.main.isLoading;
            bool loadingScreen = isMainScene && uGUI.main != null && uGUI.main.loading != null && uGUI.main.loading.isLoading;
            bool waitScreen = isMainScene && WaitScreen.main != null && WaitScreen.main.isWaiting;
            bool streamerReady = isMainScene && LargeWorldStreamer.main != null && LargeWorldStreamer.main.IsReady();
            bool hasPlayer = isMainScene && Player.main != null;

            if (now >= _nextHeartbeatTime)
            {
                _nextHeartbeatTime = now + 5f;
                Log?.LogInfo($"[AlfaTestHarness] [Heartbeat t={now - _autoTestStartRealtime:F0}s] scene={sceneName}, mainMenu={hasMenu}, saveLoading={saveBusy}, triggered={_mainMenuTriggered}, player={hasPlayer}, streamerReady={streamerReady}, loading={loadingScreen}, wait={waitScreen}");
            }

            // Timeout guard (150s max waiting for world load)
            if (now - _autoTestStartRealtime > 150f && !hasPlayer)
            {
                _worldSuiteStarted = true;
                Log?.LogError("[AlfaTestHarness] Timed out waiting for MainMenu/Player.main!");
                FinalizeAutoTestWithFailure("Timed out waiting for world load / Player.main");
                return;
            }

            // Phase 1: Dismiss splash/disclaimer/StartScreen and launch Creative Mode from MainMenu
            if (!isMainScene || !hasPlayer)
            {
                try
                {
                    var disclaimer = FindObjectOfType<FlashingLightsDisclaimer>();
                    if (disclaimer != null && disclaimer.IsShown())
                    {
                        Log?.LogInfo("[AlfaTestHarness] Dismissing FlashingLightsDisclaimer...");
                        disclaimer.StartHidingDisclaimer();
                    }
                }
                catch { }

                try
                {
                    var startScreen = FindObjectOfType<StartScreen>();
                    if (startScreen != null && startScreen.menuInputEnabled)
                    {
                        Log?.LogInfo("[AlfaTestHarness] Advancing StartScreen...");
                        startScreen.OnLoginFinished(true);
                    }
                }
                catch { }

                if (!_mainMenuTriggered && hasMenu && !saveBusy && !uGUI_MainMenu.main.isStartingNewGame)
                {
                    if (_mainMenuReadySince < 0f)
                    {
                        _mainMenuReadySince = now;
                        Log?.LogInfo("[AlfaTestHarness] uGUI_MainMenu ready & idle! Waiting 1.0s then starting Creative Mode...");
                    }
                    else if (now - _mainMenuReadySince >= 1.0f)
                    {
                        _mainMenuTriggered = true;
                        if (ColdRestoreProbe.Enabled)
                        {
                            UWE.CoroutineHost.StartCoroutine(ColdRestoreProbe.Enter());
                            return;
                        }
                        Log?.LogInfo("[AlfaTestHarness] Triggering uGUI_MainMenu.OnButtonCreative() (hosts StartNewGame safely on UWE.CoroutineHost)...");
                        try
                        {
                            uGUI_MainMenu.main.OnButtonCreative();
                        }
                        catch (Exception ex)
                        {
                            Log?.LogWarning($"[AlfaTestHarness] OnButtonCreative() threw ({ex.Message}); trying UWE.CoroutineHost.StartCoroutine(StartNewGame) fallback...");
                            try
                            {
#pragma warning disable CS0618
                                UWE.CoroutineHost.StartCoroutine(uGUI_MainMenu.main.StartNewGame(GameMode.Creative));
#pragma warning restore CS0618
                            }
                            catch (Exception ex2) { Log?.LogError($"[AlfaTestHarness] CoroutineHost StartNewGame failed: {ex2}"); }
                        }
                    }
                }
                return;
            }

            // Phase 2: Inside Main world — skip lifepod crash intro immediately & wait for streamer ready
            try
            {
                if (uGUI.main != null && uGUI.main.intro != null && uGUI.main.intro.showing)
                {
                    Log?.LogInfo("[AlfaTestHarness] Skipping uGUI_SceneIntro...");
                    uGUI.main.intro.Stop(true);
                }
                if (EscapePod.main != null && EscapePod.main.IsPlayingIntroCinematic())
                {
                    Log?.LogInfo("[AlfaTestHarness] Stopping EscapePod intro cinematic...");
                    EscapePod.main.StopIntroCinematic(true);
                }
            }
            catch { }

            if (hasPlayer && streamerReady)
            {
                if (_streamerReadySince < 0f) _streamerReadySince = now;

                // Safety net: if loading/wait screen hangs > 8s after streamer is ready, dismiss and proceed
                if (!_quietTest && !ColdRestoreProbe.Enabled && (loadingScreen || waitScreen) && now - _streamerReadySince >= 8.0f)
                {
                    Log?.LogWarning("[AlfaTestHarness] Loading/Wait screen still active 8s after LargeWorldStreamer.IsReady(); forcing dismissal to run suite.");
                    try
                    {
                        if (uGUI.main != null && uGUI.main.loading != null) uGUI.main.loading.gameObject.SetActive(false);
                        if (WaitScreen.main != null) WaitScreen.main.gameObject.SetActive(false);
                    }
                    catch { }
                    loadingScreen = false;
                    waitScreen = false;
                }
            }

            if (hasPlayer && streamerReady && !loadingScreen && !waitScreen && ((!ColdRestoreProbe.Enabled && !_quietTest) || (!saveBusy && Time.timeScale > 0f)))
            {
                if (_worldReadySince < 0f)
                {
                    _worldReadySince = now;
                    Log?.LogInfo("[AlfaTestHarness] World ready! Settling lighting & water for 2.5s before spawning Alfa Submarine...");
                }
                else if (now - _worldReadySince >= 2.5f)
                {
                    _worldSuiteStarted = true;
                    if (_liveAuditMode)
                    {
                        Log?.LogInfo("[AlfaTestHarness] Launching 30-Minute Live Multi-Phase Audit & RPC Session!");
                        StartCoroutine(RunLive30MinAuditSession());
                    }
                    else if (_playtestMode)
                    {
                        Log?.LogInfo("[AlfaTestHarness] Launching Interactive Player Playtest Mode Setup!");
                        StartCoroutine(RunInteractivePlaytestSetup());
                    }
                    else
                    {
                        Log?.LogInfo("[AlfaTestHarness] Launching RunFullAutomatedTestSuite on persistent InGameTestHarness!");
                        StartCoroutine(RunFullAutomatedTestSuite(_triggerConfig.iteration, _triggerConfig.output_dir, true));
                    }
                }
            }
        }

        /// <summary>
        /// Sets up a sunlit, fully-equipped Project 705 Alfa-Class Submarine + nearby Prawn Suit
        /// and places the player cleanly outside the Forward Airlock Hatch for live interactive playtesting.
        /// Never quits the application.
        /// </summary>
        private IEnumerator RunInteractivePlaytestSetup()
        {
            Log?.LogInfo("[AlfaTestHarness] [Playtest] Setting bright midday 4546B ocean lighting...");
            try
            {
                if (DayNightCycle.main != null)
                {
                    DayNightCycle.main.SetDayNightTime(0.45f);
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] [Playtest] DayNightCycle warning: {ex.Message}");
            }

            // Teleport player to sunlit open Grassy Plateaus (-460, -26, -240)
            Vector3 spawnCenter = new Vector3(-460f, -26f, -240f);
            Quaternion subRot = Quaternion.Euler(0f, -25f, 0f);
            TeleportPlayer(spawnCenter + new Vector3(0f, 0f, -35f), Quaternion.identity, false);
            Log?.LogInfo($"[AlfaTestHarness] [Playtest] Streaming open Grassy Plateaus at {spawnCenter}...");
            yield return new WaitForSeconds(1.8f);

            // Spawn the 60m Alfa-Class Submarine cleanly using async factory (ensures vanilla glass materials!)
            GameObject sub = null;
            if (SpawnSubmarineAsyncCallback != null)
            {
                if (ActiveSubmarine != null)
                {
                    Destroy(ActiveSubmarine);
                    ActiveSubmarine = null;
                }
                yield return StartCoroutine(SafeRunCoroutine(
                    SpawnSubmarineAsyncCallback(spawnCenter, subRot, spawned => sub = spawned),
                    "PlaytestSpawnSubmarineAsync"));
                ActiveSubmarine = sub;
            }
            else
            {
                sub = SpawnSubmarine(spawnCenter, subRot);
            }

            if (sub == null)
            {
                Log?.LogError("[AlfaTestHarness] [Playtest] Failed to spawn Alfa Submarine!");
                yield break;
            }

            yield return new WaitForSeconds(0.8f);

            // Fully equip submarine (6 reactor rods, 16 torpedoes, all Cyclops upgrades, lights, Prawn Suit below stern bay)
            if (PreparePlaytestSubmarineCallback != null)
            {
                yield return StartCoroutine(SafeRunCoroutine(PreparePlaytestSubmarineCallback(sub), "PreparePlaytestSubmarine"));
            }

            // Place the player cleanly in the sunlit water ~6m outside the Forward Airlock Hatch facing the gleaming bow & hatch!
            var rig = sub.GetComponent<AlfaSubMod.Assets.AlfaSubRig>();
            Vector3 airlockWorld = (rig != null && rig.ForwardAirlockExteriorExit != null)
                ? rig.ForwardAirlockExteriorExit.position
                : sub.transform.TransformPoint(new Vector3(0f, -4.85f, 22.0f));
            Vector3 playerSpot = sub.transform.TransformPoint(new Vector3(-5.5f, -2.6f, 26.5f));
            Quaternion lookAtSub = Quaternion.LookRotation((airlockWorld + Vector3.up * 1.5f) - playerSpot, Vector3.up);
            TeleportPlayer(playerSpot, lookAtSub, false);

            // Ensure full player control, camera, and HUD are active & restored
            CustomSetHudSuppressed?.Invoke(false);
            if (MainCameraControl.main != null) MainCameraControl.main.enabled = true;
            if (uGUI.main != null && uGUI.main.hud != null) uGUI.main.hud.gameObject.SetActive(true);

            // Delete PLAYTEST_TRIGGER.json so future normal launches aren't hijacked
            try
            {
                if (File.Exists(PlaytestTriggerFilePath))
                {
                    File.Delete(PlaytestTriggerFilePath);
                    Log?.LogInfo("[AlfaTestHarness] [Playtest] Deleted PLAYTEST_TRIGGER.json.");
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] [Playtest] Could not delete PLAYTEST_TRIGGER.json: {ex.Message}");
            }

            // Display helpful on-screen welcome messages for the user!
            ErrorMessage.AddMessage("Project 705 Alfa-Class Submarine READY! Swim to the Forward Airlock Hatch (front belly) to board!");
            ErrorMessage.AddMessage("Equipped: 6 Nuclear Rods | 16 Revolver Torpedoes | Depth MK3 + Shield + Sonar + Thermal | Prawn Suit ready below stern bay!");
            ErrorMessage.AddMessage("Quick Console (~): alfateleport bridge/upper/warehouse/torpedo/reactor/prawn | alfasilent | alfafire | spawnalfa");

            _autoTestActive = false;
            WriteLiveSpawnResult("PLAYTEST_READY", sub.transform.position, playerSpot, false);
            Log?.LogInfo($"[AlfaTestHarness] PLAYTEST_READY: Submarine at {sub.transform.position:F1}, Player at {playerSpot:F1}. Handing live control to player (NO Application.Quit).");
        }

        private IEnumerator RunLiveSpawnOnDemandRoutine(LiveSpawnTriggerConfig cfg)
        {
            _liveSpawnRunning = true;
            try
            {
                string sceneName = SceneManager.GetActiveScene().name;
                bool inMainWithPlayer = string.Equals(sceneName, "Main", StringComparison.OrdinalIgnoreCase) && Player.main != null;

                if (!inMainWithPlayer)
                {
                    if (cfg.auto_enter_creative && !_autoTestActive)
                    {
                        Log?.LogInfo("[AlfaTestHarness] [LiveSpawn] Player not in world yet — auto-entering Creative Mode first!");
                        _playtestMode = true;
                        _autoTestActive = true;
                        _autoTestStartRealtime = Time.realtimeSinceStartup;
                        _nextHeartbeatTime = Time.realtimeSinceStartup + 5f;
                        _nextPollTime = Time.realtimeSinceStartup + 0.1f;
                        yield break;
                    }

                    // Wait up to 120s for the user's save/world load to finish
                    float waitDl = Time.realtimeSinceStartup + 120f;
                    while (Time.realtimeSinceStartup < waitDl)
                    {
                        if (string.Equals(SceneManager.GetActiveScene().name, "Main", StringComparison.OrdinalIgnoreCase) &&
                            Player.main != null && LargeWorldStreamer.main != null && LargeWorldStreamer.main.IsReady())
                        {
                            break;
                        }
                        yield return new WaitForSeconds(0.5f);
                    }
                }

                if (Player.main == null)
                {
                    WriteLiveSpawnResult("ERROR_NO_PLAYER", Vector3.zero, Vector3.zero, false);
                    yield break;
                }

                // Dismiss lifepod intro if still playing
                try
                {
                    if (uGUI.main != null && uGUI.main.intro != null && uGUI.main.intro.showing) uGUI.main.intro.Stop(true);
                    if (EscapePod.main != null && EscapePod.main.IsPlayingIntroCinematic()) EscapePod.main.StopIntroCinematic(true);
                    if (DayNightCycle.main != null) DayNightCycle.main.SetDayNightTime(0.45f);
                }
                catch { }

                Vector3 pPos = Player.main.transform.position;
                Vector3 flatFwd = Vector3.ProjectOnPlane(MainCamera.camera != null ? MainCamera.camera.transform.forward : Player.main.transform.forward, Vector3.up);
                if (flatFwd.sqrMagnitude < 0.01f) flatFwd = Vector3.forward;
                flatFwd.Normalize();

                Vector3 candAhead = pPos + flatFwd * 42f;
                float seabedY = -60f;
                if (Physics.Raycast(new Vector3(candAhead.x, 5f, candAhead.z), Vector3.down, out RaycastHit sbHit, 400f, ~0, QueryTriggerInteraction.Ignore))
                {
                    seabedY = sbHit.point.y;
                }

                bool playerInPodOrSub = Player.main.IsInside();
                bool waterDeepEnoughHere = !playerInPodOrSub && seabedY <= -24f;
                string locMode = (cfg.location ?? "auto").Trim().ToLowerInvariant();
                bool useOpenWaterTeleport = (locMode == "open_water") || (locMode == "auto" && !waterDeepEnoughHere);

                Vector3 spawnCenter;
                Quaternion subRot;
                if (useOpenWaterTeleport)
                {
                    spawnCenter = new Vector3(-460f, -26f, -240f);
                    subRot = Quaternion.Euler(0f, -25f, 0f);
                    // Exit EscapePod cleanly if player was inside Lifepod 5
                    try
                    {
                        if (EscapePod.main != null && Player.main.currentEscapePod != null)
                        {
                            Player.main.currentEscapePod = null;
                        }
                        Player.main.SetCurrentSub(null, true);
                        Player.main.SetPrecursorOutOfWater(false);
                    }
                    catch { }
                    TeleportPlayer(spawnCenter + new Vector3(0f, 0f, -35f), Quaternion.identity, false);
                    Log?.LogInfo($"[AlfaTestHarness] [LiveSpawn] Streaming sunlit open Grassy Plateaus at {spawnCenter} (seabed at player was {seabedY:F1}m, inPod={playerInPodOrSub})...");
                    yield return new WaitForSeconds(1.6f);
                }
                else
                {
                    float safeSubY = Mathf.Clamp(Mathf.Min(pPos.y - 1.5f, -14.5f), seabedY + 8.5f, -13.5f);
                    spawnCenter = new Vector3(candAhead.x, safeSubY, candAhead.z);
                    subRot = Quaternion.LookRotation(Vector3.Cross(flatFwd, Vector3.up).sqrMagnitude > 0.1f ? flatFwd : Vector3.forward, Vector3.up);
                }

                GameObject sub = null;
                if (SpawnSubmarineAsyncCallback != null)
                {
                    if (ActiveSubmarine != null)
                    {
                        Destroy(ActiveSubmarine);
                        ActiveSubmarine = null;
                    }
                    yield return StartCoroutine(SafeRunCoroutine(
                        SpawnSubmarineAsyncCallback(spawnCenter, subRot, spawned => sub = spawned),
                        "LiveSpawnSubmarineAsync"));
                    ActiveSubmarine = sub;
                }
                else
                {
                    sub = SpawnSubmarine(spawnCenter, subRot);
                }

                if (sub == null)
                {
                    Log?.LogError("[AlfaTestHarness] [LiveSpawn] Failed to spawn Alfa Submarine!");
                    WriteLiveSpawnResult("ERROR_SPAWN_NULL", spawnCenter, Player.main.transform.position, false);
                    yield break;
                }

                yield return new WaitForSeconds(0.6f);

                if (cfg.equip_full && PreparePlaytestSubmarineCallback != null)
                {
                    yield return StartCoroutine(SafeRunCoroutine(PreparePlaytestSubmarineCallback(sub), "LivePreparePlaytestSubmarine"));
                }

                Vector3 finalPlayerPos = Player.main.transform.position;
                if (cfg.board_bridge)
                {
                    Vector3 bridgeWorld = sub.transform.TransformPoint(new Vector3(0f, 1.38f, 19.6f));
                    if (CustomInteriorEnterAction != null)
                    {
                        CustomInteriorEnterAction(sub, bridgeWorld);
                    }
                    else
                    {
                        TeleportPlayer(bridgeWorld, sub.transform.rotation, true);
                    }
                    finalPlayerPos = bridgeWorld;
                }
                else if (useOpenWaterTeleport)
                {
                    var rig = sub.GetComponent<AlfaSubMod.Assets.AlfaSubRig>();
                    Vector3 airlockWorld = (rig != null && rig.ForwardAirlockExteriorExit != null)
                        ? rig.ForwardAirlockExteriorExit.position
                        : sub.transform.TransformPoint(new Vector3(0f, -4.85f, 22.0f));
                    Vector3 playerSpot = sub.transform.TransformPoint(new Vector3(-5.5f, -2.6f, 26.5f));
                    Quaternion lookAtSub = Quaternion.LookRotation((airlockWorld + Vector3.up * 1.5f) - playerSpot, Vector3.up);
                    TeleportPlayer(playerSpot, lookAtSub, false);
                    finalPlayerPos = playerSpot;
                }

                CustomSetHudSuppressed?.Invoke(false);
                if (MainCameraControl.main != null) MainCameraControl.main.enabled = true;
                if (uGUI.main != null && uGUI.main.hud != null) uGUI.main.hud.gameObject.SetActive(true);

                ErrorMessage.AddMessage("Project 705 Alfa-Class Submarine SPAWNED & FULLY EQUIPPED!");
                ErrorMessage.AddMessage("6 Nuclear Rods | 16 Revolver Torpedoes | 8 Upgrades | Prawn Suit Ready! Swim to front belly Airlock Hatch to board!");

                WriteLiveSpawnResult("SPAWNED_OK", sub.transform.position, finalPlayerPos, cfg.board_bridge);
                Log?.LogInfo($"[AlfaTestHarness] LIVE_SPAWN_READY: Submarine at {sub.transform.position:F1}, Player at {finalPlayerPos:F1}, BoardedBridge={cfg.board_bridge}.");
            }
            finally
            {
                _liveSpawnRunning = false;
            }
        }

        private static void WriteLiveSpawnResult(string status, Vector3 subPos, Vector3 playerPos, bool boardedBridge)
        {
            try
            {
                var payload = new Dictionary<string, object>
                {
                    ["status"] = status,
                    ["timestamp_utc"] = DateTime.UtcNow.ToString("o"),
                    ["sub_pos"] = new[] { Math.Round(subPos.x, 2), Math.Round(subPos.y, 2), Math.Round(subPos.z, 2) },
                    ["player_pos"] = new[] { Math.Round(playerPos.x, 2), Math.Round(playerPos.y, 2), Math.Round(playerPos.z, 2) },
                    ["boarded_bridge"] = boardedBridge
                };
                File.WriteAllText(LiveSpawnResultFilePath, JsonConvert.SerializeObject(payload, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] WriteLiveSpawnResult warning: {ex.Message}");
            }
        }

        public IEnumerator RunFullAutomatedTestSuite(int iteration, string outputDir, bool quitWhenFinished)
        {
            if (_worldSuiteRunning)
            {
                Log?.LogWarning("[AlfaTestHarness] Test suite is already running.");
                yield break;
            }
            _worldSuiteRunning = true;
            Directory.CreateDirectory(outputDir);
            _caughtExceptions.Clear();

            var report = new InGameTestReport
            {
                iteration = iteration,
                timestamp_utc = DateTime.UtcNow.ToString("o"),
                unity_version = Application.unityVersion,
                color_space = QualitySettings.activeColorSpace.ToString(),
                screen_resolution = $"{Screen.width}x{Screen.height}"
            };

            try
            {
                // Set bright midday 4546B sun for crisp ocean visibility & god-rays
                if (DayNightCycle.main != null)
                {
                    DayNightCycle.main.SetDayNightTime(0.45f);
                    Log?.LogInfo("[AlfaTestHarness] Set DayNightCycle to bright midday (0.45).");
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] Could not set DayNightCycle: {ex.Message}");
            }

            bool paired = Environment.GetEnvironmentVariable("ALFA_PAIRED_SUITE") == "1";
            if (ColdRestoreProbe.Phase == "load")
            {
                if (Environment.GetEnvironmentVariable("ALFA_CHUTE_CHECK") == "1")
                {
                    yield return CheckSavedVentralHatch(report);
                    FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                    _worldSuiteRunning = false;
                    yield break;
                }
                if (Environment.GetEnvironmentVariable("ALFA_PLAYER_SLOT_CHECK") == "1")
                {
                    yield return PlayerConstructionProbe.Run(report);
                    FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                    _worldSuiteRunning = false;
                    yield break;
                }
                yield return ColdRestoreProbe.Load(report);
                if (paired && report.features.Exists(f => f.id == "COLD-IDENTITY" && f.passed))
                {
                    var restored = FindObjectOfType<AlfaSubMod.Core.AlfaSubController>();
                    ActiveSubmarine = restored.gameObject;
                    _lastSubSpawnPos = restored.transform.position;
                    _lastSubSpawnRot = restored.transform.rotation;
                    yield return RunSystemsOnShip(ActiveSubmarine, report, outputDir, quitWhenFinished);
                    yield break;
                }
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            // Step 2b: Stream and verify a 100% sunlit, overhang-free, rock/kelp-free open water spawn location!
            Vector3 subSpawnPos = DefaultTestWaterPos;
            Quaternion subSpawnRot = Quaternion.Euler(0f, -25f, 0f);
            bool foundCleanSpot = false;
            foreach (var rawCand in OpenWaterCandidates)
            {
                TeleportPlayer(rawCand, Quaternion.identity, false);
                Log?.LogInfo($"[AlfaTestHarness] Probing sunlit open-water candidate {rawCand} (waiting 1.6s for terrain streaming)...");
                yield return new WaitForSeconds(1.6f);

                if (EvaluateOpenWaterSpawn(rawCand, subSpawnRot, out Vector3 validatedPos, out string diagMsg))
                {
                    subSpawnPos = validatedPos;
                    foundCleanSpot = true;
                    Log?.LogInfo($"[AlfaTestHarness] ACCEPTED sunlit open-water spawn {subSpawnPos}: {diagMsg}");
                    break;
                }
                else
                {
                    Log?.LogInfo($"[AlfaTestHarness] Rejected candidate {rawCand}: {diagMsg}");
                }
            }

            if (!foundCleanSpot)
            {
                // Guaranteed safe fallback: float at sunlit -25m above open water
                subSpawnPos = new Vector3(DefaultTestWaterPos.x, -25f, DefaultTestWaterPos.z);
                Log?.LogWarning($"[AlfaTestHarness] Using fallback sunlit open-water spawn {subSpawnPos}.");
            }

            Vector3 safePos = subSpawnPos - new Vector3(0f, 0f, 38f);
            _lastSubSpawnPos = subSpawnPos;
            _lastSubSpawnRot = subSpawnRot;
            TeleportPlayer(safePos, Quaternion.identity, false);
            yield return new WaitForSeconds(0.5f);

            // Step 3: Spawn Project 705 Alfa-Class Submarine (prefer async so Nautilus Cyclops glass materials load first!)
            Log?.LogInfo($"[AlfaTestHarness] Step 3/6: Spawning Project 705 Alfa-Class Submarine at {subSpawnPos}...");
            var sw = Stopwatch.StartNew();
            GameObject sub = null;
            string spawnError = null;
            if (SpawnSubmarineAsyncCallback != null)
            {
                if (ActiveSubmarine != null)
                {
                    Destroy(ActiveSubmarine);
                    ActiveSubmarine = null;
                }
                yield return StartCoroutine(SafeRunCoroutine(
                    SpawnSubmarineAsyncCallback(subSpawnPos, subSpawnRot, spawned => sub = spawned),
                    "SpawnSubmarineAsync"));
                ActiveSubmarine = sub;
            }
            else
            {
                try
                {
                    sub = SpawnSubmarine(subSpawnPos, subSpawnRot);
                }
                catch (Exception ex)
                {
                    spawnError = ex.ToString();
                    Log?.LogError($"[AlfaTestHarness] Spawn exception: {ex}");
                }
            }
            sw.Stop();
            report.spawn_time_ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2);

            if (sub == null)
            {
                AddCheck(report, "CORE-00", "Submarine Spawn", false, spawnError ?? "SpawnSubmarine returned null");
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }

            ActiveSubmarine = sub;
            AddCheck(report, "CORE-00", "Submarine Spawn", true, $"Spawned '{sub.name}' in {report.spawn_time_ms:F1} ms at {subSpawnPos}",
                new Dictionary<string, object> { ["spawn_time_ms"] = report.spawn_time_ms });

            if (paired && ColdRestoreProbe.Phase == "save" && ColdRestoreProbe.Extended)
            {
                yield return RunSystemsOnShip(sub, report, outputDir, quitWhenFinished);
                yield break;
            }
            if (ColdRestoreProbe.Phase == "save")
            {
                yield return new WaitForSeconds(5f);
                if (ColdRestoreProbe.Equipped)
                {
                    yield return Plugin.PrepareFullyEquippedPlaytestSubmarine(sub);
                    var before = sub.GetComponent<AlfaSubMod.Core.AlfaPersistence>().CaptureState();
                    AddCheck(report, "EQUIPPED-SEED", "Loaded ship before save",
                        before.PrawnDocked && before.InstalledUpgradeModules.Count >= 7 && before.TotalLockerItemCount >= 4,
                        $"prawn={before.DockedPrawnUid}, modules={before.InstalledUpgradeModules.Count}, inventory={before.TotalLockerItemCount}");
                }
                yield return ColdRestoreProbe.Save(sub, report);
                if (!paired)
                {
                    FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                    _worldSuiteRunning = false;
                    yield break;
                }
            }
            yield return RunSystemsOnShip(sub, report, outputDir, quitWhenFinished);
        }

        private IEnumerator CheckSavedVentralHatch(InGameTestReport report)
        {
            const string name = "Interact_ExteriorChuteBottomHatch";
            float deadline = Time.realtimeSinceStartup + 45f;
            HandTarget hatch = null;
            while (!hatch && Time.realtimeSinceStartup < deadline)
            {
                var sub = FindObjectOfType<AlfaSubMod.Core.AlfaSubController>();
                if (sub) hatch = sub.GetComponentsInChildren<HandTarget>().FirstOrDefault(h => h.name == name);
                if (!hatch) yield return new WaitForSecondsRealtime(0.25f);
            }
            if (!hatch || !Camera.main)
            {
                AddCheck(report, "CHUTE-AIM", "Saved ventral hatch is available", false, $"hatch={hatch}, camera={Camera.main}");
                yield break;
            }
            yield return new WaitForSecondsRealtime(3f);
            var hull = hatch.GetComponentInParent<AlfaSubMod.Core.AlfaSubController>().transform;
            var center = hatch.GetComponent<Collider>().bounds.center;
            var camera = Camera.main.transform;
            var position = camera.position;
            var rotation = camera.rotation;
            var details = new List<string>();
            int reachable = 0;
            try
            {
                foreach (var offset in new[] { new Vector3(0,-2,0), new Vector3(-1.3f,-1.5f,0), new Vector3(1.3f,-1.5f,0) })
                {
                    var eye = center + hull.TransformDirection(offset);
                    var blockers = Physics.OverlapSphere(eye, 0.22f, Physics.DefaultRaycastLayers & ~(1 << LayerID.Useable), QueryTriggerInteraction.Ignore);
                    if (blockers.Length > 0)
                    {
                        details.Add($"{eye:F2} occupied by {string.Join(", ", blockers.Select(c => c.transform.root.name + "/" + c.name))}");
                        continue;
                    }
                    camera.position = eye;
                    camera.LookAt(center, hull.up);
                    bool hit = Targeting.GetTarget(Player.main.gameObject, 3f, out var target, out var distance);
                    if (hit && target && target.GetComponentInParent<HandTarget>() == hatch) reachable++;
                    details.Add($"{eye:F2} hit={target?.name} distance={distance:F2}");
                }
            }
            finally { camera.SetPositionAndRotation(position, rotation); }
            AddCheck(report, "CHUTE-AIM", "Saved ventral hatch reachable from a swimming viewpoint", reachable > 0,
                $"{reachable}/3 at hull {hull.position:F2}: {string.Join("; ", details)}");
        }

        private static void EnableBackgroundProbeInput(ref bool __result) => __result = true;

        private static void HoldAscentInDockProbe(ref Vector3 __result) => __result = Vector3.up;

        private IEnumerator CheckVehicleBays(GameObject ship, InGameTestReport report)
        {
            var player = Player.main;
            var bay = ship.GetComponent<Modules.DualDockingBayController>();
            var prefab = CraftData.GetPrefabForTechTypeAsync(TechType.Seamoth, false);
            yield return prefab;
            var moth = Instantiate(prefab.GetResult(), ship.transform.TransformPoint(Modules.DualDockingBayController.VentralApproachLocal), ship.transform.rotation).GetComponent<SeaMoth>();
            moth.gameObject.SetActive(true);
            moth.EnterVehicle(player, true, false);
            float until = Time.time + 12f;
            while (bay.State != Modules.DualDockingBayController.SeamothBayState.DockedShielded && Time.time < until) yield return null;
            bool captured = bay.DockedSeamoth == moth;
            var release = bay.seamothDockPoint.Find("Interact_DockedSeamoth");
            var eye = release.position - ship.transform.up * 3f;
            ship.GetComponent<Core.AlfaInteriorController>().ExitSubmarine(player, eye);
            yield return null;
            var cam = MainCamera.camera.transform;
            cam.SetPositionAndRotation(eye, Quaternion.LookRotation(ship.transform.up, ship.transform.forward));
            Physics.SyncTransforms();
            bool released = Targeting.GetTarget(player.gameObject, 4f, out var target, out _) && target.GetComponentInParent<Core.AlfaBridgeButtonTarget>() == release.GetComponent<Core.AlfaBridgeButtonTarget>();
            if (released) release.GetComponent<Core.AlfaBridgeButtonTarget>().OnHandClick(player.guiHand);
            yield return new WaitForSeconds(1f);
            AddCheck(report, "SEAMOTH-LAUNCH", "Piloted Seamoth capture and release", captured && released && player.GetVehicle() == moth && !moth.docked && !moth.useRigidbody.isKinematic,
                $"capture={captured}, release={released}, seated={player.GetVehicle() == moth}, kinematic={moth.useRigidbody.isKinematic}");
            if (player.GetVehicle() == moth) player.ToNormalMode(false);

            var stern = ship.GetComponent<Modules.PrawnSphericalBayController>();
            Exosuit suit = null;
            yield return stern.SpawnPrawnBelowBayAsync(value => suit = value);
            if (!suit) { AddCheck(report, "PRAWN-CAPTURE", "Spawn Prawn", false, "Missing Exosuit"); yield break; }
            suit.energyInterface.GetValues(out float charge, out float capacity);
            AddCheck(report, "PRAWN-POWER", "Spawn with charged cells", capacity > 0f && charge >= capacity - 0.1f, $"charge={charge}/{capacity}");
            stern.ForceDockImmediateForShowcase(suit);
            ship.GetComponent<Core.AlfaInteriorController>().EnterSubmarine(player, new Vector3(0f, 0.1f, -21f));
            yield return new WaitForSeconds(1f);
            stern.BoardDockedPrawnFromCatwalk();
            yield return LaunchFromSeat();
            AddCheck(report, "PRAWN-FIRST-LAUNCH", "Hold thrust immediately on boarding the prepared suit",
                !stern.DockedPrawn && player.GetVehicle() == suit, $"state={stern.State}, pilot={player.GetVehicle() == suit}");
            if (stern.DockedPrawn) yield break;
            suit.transform.position = ship.transform.TransformPoint(0f, -18f, -23f);
            yield return new WaitForSeconds(6f);
            suit.useRigidbody.velocity = Vector3.zero;
            suit.transform.position = ship.transform.TransformPoint(0f, -5f, -23f);
            until = Time.time + 30f;
            while (stern.State != Modules.PrawnSphericalBayController.BaySequenceState.DockedReady && Time.time < until) yield return null;
            bool locked = stern.DockedPrawn == suit && suit.docked &&
                stern.State == Modules.PrawnSphericalBayController.BaySequenceState.DockedReady;
            AddCheck(report, "PRAWN-CAPTURE", "Capture and seal the piloted suit", locked, $"state={stern.State}, locked={locked}");
            if (!locked) yield break;
            yield return new WaitForSeconds(1.5f);
            var interior = ship.GetComponent<Core.AlfaInteriorController>();
            var local = ship.transform.InverseTransformPoint(player.transform.position);
            bool onWalkway = Vector3.Distance(local, new Vector3(0f, 0.1f, -21f)) < 0.8f ||
                Vector3.Distance(local, new Vector3(-1.65f, 0.1f, -21.5f)) < 0.8f;
            bool transferred = !player.GetVehicle() && interior.IsPlayerInside && onWalkway &&
                player.motorMode == Player.MotorMode.Walk && stern.DockedPrawn == suit;
            AddCheck(report, "PRAWN-CATWALK", "Automatic transfer without exit input", transferred,
                $"inside={interior.IsPlayerInside}, mode={player.motorMode}, local={local:F2}, vehicle={player.GetVehicle()}");
            if (!transferred) yield break;
            stern.BoardDockedPrawnFromCatwalk();
            yield return new WaitForSeconds(1.5f);
            AddCheck(report, "PRAWN-REBOARD", "Reboarding retains the pilot", player.GetVehicle() == suit && suit.docked,
                $"pilot={player.GetVehicle() == suit}, docked={suit.docked}");
            IEnumerator LaunchFromSeat()
            {
                var launchInput = AccessTools.Method(typeof(GameInput), nameof(GameInput.GetMoveDirection), Type.EmptyTypes);
                var launchProbe = new Harmony("alfa.test.docking.launch");
                try
                {
                    launchProbe.Patch(launchInput, postfix: new HarmonyMethod(typeof(InGameTestHarness), nameof(HoldAscentInDockProbe)));
                    yield return new WaitForSeconds(0.8f);
                }
                finally { launchProbe.UnpatchSelf(); }

                float deadline = Time.time + 20f;
                while (stern.DockedPrawn && Time.time < deadline) yield return null;
                yield return new WaitForSeconds(1f);
            }
            yield return LaunchFromSeat();
            bool launch = !stern.DockedPrawn;
            AddCheck(report, "PRAWN-LAUNCH", "Underwater release retains pilot and restores wet vehicle physics", launch && player.GetVehicle() == suit && !suit.precursorOutOfWater && !suit.docked && !suit.useRigidbody.isKinematic && !interior.IsPlayerInside,
                $"launch={launch}, seated={player.GetVehicle() == suit}, dry={suit.precursorOutOfWater}, docked={suit.docked}, kinematic={suit.useRigidbody.isKinematic}, inside={interior.IsPlayerInside}");
            if (player.GetVehicle() != suit) yield break;
            suit.transform.position = ship.transform.TransformPoint(18f, -20f, -23f);
            suit.useRigidbody.velocity = Vector3.zero;
            var input = AccessTools.Method(typeof(GameInput), nameof(GameInput.GetMoveDirection), Type.EmptyTypes);
            var injection = AccessTools.Method(typeof(InGameTestHarness), nameof(HoldAscentInDockProbe));
            var probe = new Harmony("alfa.test.docking.ascent");
            probe.Patch(input, postfix: new HarmonyMethod(injection));
            var focus = AccessTools.Method(typeof(AvatarInputHandler), nameof(AvatarInputHandler.IsEnabled));
            var background = AccessTools.Method(typeof(InGameTestHarness), nameof(EnableBackgroundProbeInput));
            try
            {
                // The isolated batch process has no locked desktop cursor.
                probe.Patch(focus, postfix: new HarmonyMethod(background));
                float start = suit.transform.position.y;
                yield return new WaitForSeconds(1.5f);
                float middle = suit.transform.position.y;
                yield return new WaitForSeconds(1.5f);
                float end = suit.transform.position.y;
                AddCheck(report, "PRAWN-ASCENT", "Sustained native jet ascent in open water", suit.jetsActive && end > middle && middle > start,
                    $"heights={start:F2}/{middle:F2}/{end:F2}, active={suit.jetsActive}, powered={suit.IsPowered()}, underwater={suit.IsUnderwater()}, pilot={suit.GetPilotingMode()}, mode={player.GetMode()}, parent={player.transform.parent?.name}, input={AvatarInputHandler.main.IsEnabled()}, thrust={suit.thrustPower:F2}");
            }
            finally { probe.UnpatchSelf(); }
            // Let the real suit settle under gravity, without teleporting it to the bottom.
            float fallDeadline = Time.time + 32f;
            while (!suit.onGround && Time.time < fallDeadline && suit.transform.position.y > -220f)
                yield return new WaitForSeconds(0.2f);
            // Measure after the suspension settles following first contact.
            yield return new WaitForSeconds(2f);
            float landingHeight = suit.transform.position.y;
            yield return new WaitForSeconds(1f);
            AddCheck(report, "PRAWN-LAND", "Released suit stops on natural terrain",
                suit.onGround && suit.useRigidbody.detectCollisions && Mathf.Abs(suit.transform.position.y - landingHeight) < 1f,
                $"ground={suit.onGround}, height={landingHeight:F2}, final={suit.transform.position.y:F2}, collisions={suit.useRigidbody.detectCollisions}");
            player.ToNormalMode(false);
            yield return new WaitForSeconds(1f);
            AddCheck(report, "PRAWN-SWIM", "Swimming after ocean cockpit exit", player.GetVehicle() == null && player.motorMode == Player.MotorMode.Dive && !interior.IsPlayerInside,
                $"motor={player.motorMode}, inside={interior.IsPlayerInside}, vehicle={player.GetVehicle()}");
        }
        private IEnumerator RunSystemsOnShip(GameObject sub, InGameTestReport report, string outputDir, bool quitWhenFinished)
        {
            if (Environment.GetEnvironmentVariable("ALFA_DOCK_CHECK") == "1")
            {
                yield return SafeRunCoroutine(CheckVehicleBays(sub, report), "VehicleBays");
                AddCheck(report, "BAYS-COMPLETE", "All vehicle checks reached", report.features.Exists(item => item.id == "PRAWN-SWIM"), "Final underwater exit check reached");
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_FURNISHED_WALK") == "1")
            {
                yield return SafeRunCoroutine(ColdRestoreProbe.WalkWithWallLocker(sub, report), "FurnishedWalk");
                yield return SafeRunCoroutine(R2ChairExitTest.Run(sub.GetComponent<AlfaSubMod.Core.AlfaSubController>(), report), "ChairExit");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_PAIRED_OPTICS") == "1")
            {
                yield return SafeRunCoroutine(BowArrayProbe.Run(sub, report, outputDir), "ArrayOptics");
                yield return SafeRunCoroutine(TorpedoVisualProbe.Run(sub, report, outputDir), "LaunchWakeImpact");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (ColdRestoreProbe.Extended)
            {
                yield return SafeRunCoroutine(BowArrayProbe.Run(sub, report, outputDir), "ArrayOptics");
                yield return SafeRunCoroutine(CreaturePassProbe.Run(sub, report), "WorkshopAndRound");
                yield return SafeRunCoroutine(TorpedoVisualProbe.Run(sub, report, outputDir), "LaunchWakeImpact");
                if (ColdRestoreProbe.Phase == "save")
                {
                    var control = sub.GetComponent<AlfaSubMod.Core.AlfaSubController>();
                    control.SetSpeedMode(AlfaSubMod.Core.AlfaSpeedMode.AheadStandard, false);
                    yield return ColdRestoreProbe.Save(sub, report);
                }
                yield return SafeRunCoroutine(ColdRestoreProbe.WalkWithWallLocker(sub, report), "FurnishedWalk");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_RESTORE_PROBE") == "1")
                yield return RestoreProbe.Run(sub.GetComponent<AlfaSubMod.Core.AlfaSubController>(), report);

            // Wait a few frames for Awake/Start/SkyApplier/MarmosetUBER/Colliders to settle
            yield return new WaitForSeconds(1.5f);

            // Measure FPS over 1.5 seconds of live rendering
            yield return StartCoroutine(MeasureFps(report, 1.5f));

            if (Environment.GetEnvironmentVariable("ALFA_BOW_ARRAY_PROBE") == "1")
                yield return SafeRunCoroutine(BowArrayProbe.Run(sub, report, outputDir), "BowArrayProbe");
            if (Environment.GetEnvironmentVariable("ALFA_BOW_ARRAY_PROBE") == "only")
            {
                yield return SafeRunCoroutine(BowArrayProbe.Run(sub, report, outputDir), "BowArrayProbe");
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_PASS_ROUND_ONLY") == "1")
            {
                yield return SafeRunCoroutine(CreaturePassProbe.Run(sub, report), "CreaturePassRound");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_VFX_ONLY") == "1")
            {
                yield return SafeRunCoroutine(TorpedoVisualProbe.Run(sub, report, outputDir), "TorpedoVisualProbe");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_WALK_ONLY") == "1")
            {
                Plugin.IsAutomatedTestRunning = true;
                try
                {
                    yield return SafeRunCoroutine(Plugin.RunAirlockChecks(sub, report), "AirlockChecks");
                    yield return SafeRunCoroutine(Plugin.RunWalkChecks(sub, report), "WalkChecks");
                    yield return SafeRunCoroutine(Plugin.RunSternBoardingChecks(sub, report), "SternBoardingChecks");
                    yield return SafeRunCoroutine(R2ChairExitTest.Run(sub.GetComponent<AlfaSubMod.Core.AlfaSubController>(), report), "ChairExit");
                }
                finally { Plugin.IsAutomatedTestRunning = false; }
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_CONTACT_ONLY") == "1")
            {
                yield return SafeRunCoroutine(FaunaNaturalProbe.Run(sub, report, contactsOnly: true), "FaunaContactOnly");
                report.caught_exceptions.AddRange(_caughtExceptions);
                FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
                _worldSuiteRunning = false;
                yield break;
            }
            if (Environment.GetEnvironmentVariable("ALFA_FAUNA_NATURAL") == "1")
                yield return SafeRunCoroutine(FaunaNaturalProbe.Run(sub, report), "FaunaNaturalProbe");

            if (Environment.GetEnvironmentVariable("ALFA_FAUNA_PROBE") == "1")
                yield return SafeRunCoroutine(FaunaContactProbe.Run(sub, report), "FaunaContactProbe");

            // Audit Meshes / Renderers / Materials / Shaders / Textures
            AuditSubmarineAssets(sub, report);

            // Step 4: Run full 18+5 Feature Self-Test Suite
            Log?.LogInfo("[AlfaTestHarness] Step 4/6: Running 18+5 Feature Self-Test Suite...");
            if (SubsystemTestRunner != null)
            {
                yield return StartCoroutine(SafeRunCoroutine(SubsystemTestRunner(sub, report), "SubsystemTestRunner"));
            }
            else
            {
                Log?.LogWarning("[AlfaTestHarness] SubsystemTestRunner not wired; running reflection fallback checks.");
                AddCheck(report, "SYS-FALLBACK", "Subsystem Runner Hook", false, "SubsystemTestRunner delegate was null");
            }

            // Step 5: Capture ALL 76 real in-game 1920x1080 PNG screenshots across Zones A-H (USER-TEST-4X #233!)
            Log?.LogInfo($"[AlfaTestHarness] Step 5/6: Capturing ALL 76 real in-game 1920x1080 screenshots (Zones A-H) into {outputDir}...");
            if (Environment.GetEnvironmentVariable("ALFA_TEST_SKIP_SCREENSHOTS") != "1")
                yield return StartCoroutine(CaptureAll10Screenshots(sub, outputDir, report));

            // Step 6: Write report, remove trigger, quit cleanly
            report.caught_exceptions.AddRange(_caughtExceptions);
            FinalizeReportAndOptionallyQuit(report, outputDir, quitWhenFinished);
            _worldSuiteRunning = false;
        }

        public static GameObject SpawnSubmarine(Vector3 position, Quaternion rotation)
        {
            if (ActiveSubmarine != null)
            {
                Destroy(ActiveSubmarine);
                ActiveSubmarine = null;
            }

            if (SpawnSubmarineCallback == null)
            {
                Log?.LogError("[AlfaTestHarness] SpawnSubmarineCallback is not wired!");
                return null;
            }

            var sub = SpawnSubmarineCallback(position, rotation);
            ActiveSubmarine = sub;
            return sub;
        }

        /// <summary>
        /// Verifies ALL 4 IT2-02 conditions after terrain streams in:
        /// (1) Open sky above (upward raycast hits nothing),
        /// (2) Zero terrain/wreck/kelp obstacles within 55m sphere around hull,
        /// (3) Seabed depth <= -55m,
        /// (4) All 3 planned exterior camera sightlines (01/02/03) have zero terrain blockage.
        /// </summary>
        private bool EvaluateOpenWaterSpawn(Vector3 candidate, Quaternion subRot, out Vector3 validatedPos, out string diagnostics)
        {
            validatedPos = new Vector3(candidate.x, -26f, candidate.z);

            // 1. Check seabed depth below (ignoring Player & creatures via RaycastAll!)
            float seabedY = -120f;
            var downHits = Physics.RaycastAll(new Vector3(candidate.x, -3f, candidate.z), Vector3.down, 250f);
            Array.Sort(downHits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < downHits.Length; i++)
            {
                if (!IsIgnorableCollider(downHits[i].collider))
                {
                    seabedY = downHits[i].point.y;
                    break;
                }
            }
            if (seabedY > -55f)
            {
                diagnostics = $"seabed too shallow (Y={seabedY:F1}m > -55m)";
                return false;
            }

            // Pick bright sunlit depth (-24m..-28m) with >= 27m seabed clearance
            validatedPos.y = Mathf.Clamp(-26f, seabedY + 28f, -24f);

            // 2. Check open sky directly above (no rock arches or overhangs!)
            if (Physics.Raycast(validatedPos, Vector3.up, out RaycastHit upHit, 100f))
            {
                diagnostics = $"overhead obstruction '{upHit.collider.name}' at dist={upHit.distance:F1}m";
                return false;
            }

            // 3. Check 55m sphere around submarine center for kelp/rocks/wrecks/terrain
            int obstacles = CountAllObstacles(validatedPos, 55f);
            if (obstacles > 0)
            {
                diagnostics = $"{obstacles} terrain/wreck/kelp obstacles within 55m (seabedY={seabedY:F1}m)";
                return false;
            }

            // 4. Verify clear sightlines for all 3 planned exterior cameras (01, 02, 03)
            Vector3[] extCamLocals =
            {
                BlenderToSubLocal(-22.0f, -34.0f, 14.5f), // 01 hero iso
                BlenderToSubLocal(-9.0f, -8.3f, 2.30f),   // 02 bow AESA
                BlenderToSubLocal(70.5f, -10.5f, 3.6f),   // 03 stern 6 pump-jets
            };
            Vector3[] extLookLocals =
            {
                BlenderToSubLocal(25.5f, 0.0f, 0.3f),
                BlenderToSubLocal(2.35f, -0.25f, 0.25f),
                BlenderToSubLocal(57.2f, 0.0f, 0.1f),
            };

            for (int i = 0; i < extCamLocals.Length; i++)
            {
                Vector3 camWorld = validatedPos + subRot * extCamLocals[i];
                Vector3 lookWorld = validatedPos + subRot * extLookLocals[i];
                Vector3 dir = lookWorld - camWorld;
                float dist = dir.magnitude;
                if (Physics.SphereCast(camWorld, 1.5f, dir.normalized, out RaycastHit camHit, dist))
                {
                    if (!IsIgnorableCollider(camHit.collider))
                    {
                        diagnostics = $"ext cam 0{i + 1} blocked by '{camHit.collider.name}' at {camHit.distance:F1}m";
                        return false;
                    }
                }
            }

            diagnostics = $"OPEN SKY, seabedY={seabedY:F1}m, 0 obstacles(55m), 3/3 ext camera sightlines CLEAR";
            return true;
        }

        private static bool IsIgnorableCollider(Collider col)
        {
            if (col == null || col.isTrigger) return true;
            if (Player.main != null && col.transform.IsChildOf(Player.main.transform)) return true;
            // Ignore small fish/creatures so only terrain/rocks/kelp/wrecks reject a spawn
            if (col.GetComponentInParent<Creature>() != null) return true;
            return false;
        }

        private static int CountAllObstacles(Vector3 center, float radius)
        {
            int count = 0;
            try
            {
                var cols = Physics.OverlapSphere(center, radius);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (IsIgnorableCollider(cols[i])) continue;
                    count++;
                }
            }
            catch { }
            return count;
        }

        public static void TeleportPlayer(Vector3 worldPos, Quaternion worldRot, bool insideSub)
        {
            if (Player.main == null) return;
            Player.main.SetPosition(worldPos, worldRot);
            if (!insideSub)
            {
                Player.main.SetCurrentSub(null, true);
                Player.main.SetPrecursorOutOfWater(false);
            }
        }

        private IEnumerator MeasureFps(InGameTestReport report, float durationSeconds)
        {
            float elapsed = 0f;
            int frames = 0;
            float minFps = float.MaxValue;
            float maxFps = 0f;

            while (elapsed < durationSeconds)
            {
                yield return null;
                float dt = Time.unscaledDeltaTime;
                if (dt > 0.0001f)
                {
                    float instFps = 1f / dt;
                    if (instFps < minFps) minFps = instFps;
                    if (instFps > maxFps) maxFps = instFps;
                }
                elapsed += dt;
                frames++;
            }

            report.avg_fps = elapsed > 0f ? (float)Math.Round(frames / elapsed, 1) : 0f;
            report.min_fps = minFps < float.MaxValue ? (float)Math.Round(minFps, 1) : 0f;
            report.max_fps = (float)Math.Round(maxFps, 1);

            Log?.LogInfo($"[AlfaTestHarness] Performance: Avg={report.avg_fps} FPS (Min={report.min_fps}, Max={report.max_fps})");
        }

        private void AuditSubmarineAssets(GameObject sub, InGameTestReport report)
        {
            var meshFilters = sub.GetComponentsInChildren<MeshFilter>(true);
            var renderers = sub.GetComponentsInChildren<Renderer>(true);
            var uniqueMats = new HashSet<Material>();
            int missingShaders = 0;
            int missingTextures = 0;
            var missingShaderNames = new HashSet<string>();

            foreach (var r in renderers)
            {
                var materials = r.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    var m = materials[slot];
                    // Unity reserves the second particle material for trails, even when trails are disabled.
                    if (m == null && slot == 1 && materials.Length == 2 && r is ParticleSystemRenderer psr &&
                        psr.trailMaterial == null && psr.renderMode != ParticleSystemRenderMode.Mesh &&
                        psr.TryGetComponent<ParticleSystem>(out var particles) && !particles.trails.enabled)
                        continue;
                    if (m == null)
                    {
                        missingShaders++;
                        string particleState = r is ParticleSystemRenderer particle ? $" mode={particle.renderMode} trails={particle.GetComponent<ParticleSystem>().trails.enabled}" : "";
                        string detail = $"<null material {slot}/{materials.Length}{particleState}> on {GetTransformPath(r.transform, sub.transform)} ({r.GetType().Name})";
                        missingShaderNames.Add(detail);
                        Log?.LogWarning($"[AlfaTestHarness] {detail}");
                        continue;
                    }
                    if (!uniqueMats.Add(m)) continue;

                    if (m.shader == null || m.shader.name.Contains("Error") || m.shader.name.Contains("Hidden/InternalErrorShader"))
                    {
                        missingShaders++;
                        string detail = $"{m.name} -> {(m.shader != null ? m.shader.name : "null")} on {GetTransformPath(r.transform, sub.transform)}";
                        missingShaderNames.Add(detail);
                        Log?.LogWarning($"[AlfaTestHarness] {detail}");
                    }
                }
            }

            report.total_meshes = meshFilters.Count(mf => mf.sharedMesh != null);
            report.total_renderers = renderers.Length;
            report.total_materials = uniqueMats.Count;
            report.missing_shader_count = missingShaders;
            report.missing_texture_count = missingTextures;
            report.missing_shader_names = missingShaderNames.ToList();

            bool passed = report.total_meshes >= 100 && missingShaders == 0;
            AddCheck(report, "ASSET-01", "Meshes, Materials & MarmosetUBER Shaders", passed,
                $"Meshes={report.total_meshes}, Renderers={report.total_renderers}, UniqueMats={report.total_materials}, MissingShaders={missingShaders}",
                new Dictionary<string, object>
                {
                    ["meshes"] = report.total_meshes,
                    ["renderers"] = report.total_renderers,
                    ["materials"] = report.total_materials,
                    ["missing_shaders"] = missingShaders
                });
        }

        private static string GetTransformPath(Transform t, Transform root)
        {
            if (t == null) return "<null>";
            var stack = new Stack<string>();
            Transform cur = t;
            while (cur != null && cur != root)
            {
                stack.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", stack);
        }

        /// <summary>
        /// Converts exact V4 Blender cinema coordinates (X_b: 0=Bow..60=Stern, Y_b: Port/Stbd, Z_b: Up)
        /// into AlfaSubmarine Unity LH local space (+X=Y_b, +Y=Z_b, +Z=30-X_b).
        /// </summary>
        private static Vector3 BlenderToSubLocal(float xB, float yB, float zB)
        {
            return new Vector3(yB, zB, 30.0f - xB);
        }

        /// <summary>
        /// Captures all 10 required real in-game 1920x1080 screenshots using MainCamera.camera
        /// rendered to an sRGB RenderTexture (reliable even when the game window is unfocused).
        /// Uses live local-to-world transforms on a frozen kinematic hull + exact V4 cinema cameras +
        /// player body hiding + dry interior underwater-post-effect suppression (zero droplets/fog).
        /// </summary>
        public IEnumerator CaptureAll10Screenshots(GameObject sub, string outputDir, InGameTestReport report)
        {
            if (sub == null) yield break;
            Directory.CreateDirectory(outputDir);

            // IT5-01 / VIS5-01 / VIS6-02: Reset submarine cleanly submerged at sunlit Grassy Plateaus (-460,-26,-240)
            // and disable Rigidbody interpolation while kinematic so Shot 01 & Shot 02 NEVER snap/drift!
            Rigidbody subRb = sub.GetComponent<Rigidbody>();
            bool prevKinematic = subRb != null && subRb.isKinematic;
            RigidbodyInterpolation prevInterp = subRb != null ? subRb.interpolation : RigidbodyInterpolation.None;
            if (subRb != null)
            {
                subRb.velocity = Vector3.zero;
                subRb.angularVelocity = Vector3.zero;
                subRb.interpolation = RigidbodyInterpolation.None;
                subRb.isKinematic = true;
                subRb.position = _lastSubSpawnPos;
                subRb.rotation = _lastSubSpawnRot;
            }
            sub.transform.position = _lastSubSpawnPos;
            sub.transform.rotation = _lastSubSpawnRot;
            Physics.SyncTransforms();
            yield return new WaitForFixedUpdate();

            // GI1-09: Gently relocate any Reefback Leviathans within 65m of the hull so none block Shot 06 or cast jagged shadows across 04/05/25!
            try
            {
                int movedReefbacks = 0;
                foreach (var rb in FindObjectsOfType<Reefback>())
                {
                    if (rb == null) continue;
                    Vector3 delta = rb.transform.position - _lastSubSpawnPos;
                    if (delta.magnitude < 75f)
                    {
                        Vector3 pushDir = new Vector3(delta.x, 0f, delta.z);
                        if (pushDir.sqrMagnitude < 1f) pushDir = Vector3.right;
                        rb.transform.position = _lastSubSpawnPos + pushDir.normalized * 125f + Vector3.up * 5f;
                        movedReefbacks++;
                    }
                }
                if (movedReefbacks > 0) Log?.LogInfo($"[AlfaTestHarness] GI1-09 cleared {movedReefbacks} nearby Reefback(s) to >=125m for unobstructed exterior studio shots.");
            }
            catch { }

            Log?.LogInfo($"[AlfaTestHarness] Reset submarine submerged at {_lastSubSpawnPos:F1} (kinematic, interp=None) before 77-shot capture.");

            // Compute Shot 08 (Torpedo Bay) target from actual drum pivots if available
            Vector3 torpCamLocal = BlenderToSubLocal(18.6f, 0.0f, -1.05f);
            Vector3 torpLookLocal = BlenderToSubLocal(12.2f, 0.0f, -1.45f);
            var rig = sub.GetComponent<AlfaSubMod.Assets.AlfaSubRig>();
            if (rig != null && rig.TorpedoDrumLeft != null && rig.TorpedoDrumRight != null)
            {
                Vector3 drumMidLocal = 0.5f * (
                    sub.transform.InverseTransformPoint(rig.TorpedoDrumLeft.position) +
                    sub.transform.InverseTransformPoint(rig.TorpedoDrumRight.position));
                torpLookLocal = new Vector3(0f, drumMidLocal.y, drumMidLocal.z);
                torpCamLocal = new Vector3(0f, drumMidLocal.y + 0.35f, drumMidLocal.z - 5.2f);
                Log?.LogInfo($"[AlfaTestHarness] Torpedo bay camera auto-aligned to drum midpoint local={drumMidLocal:F2} -> cam={torpCamLocal:F2}, look={torpLookLocal:F2}");
            }

            // VIS4-06c (#166) + VIS5-04c: 4-Shot Dedicated Prawn Suit Spherical Docking Showcase (10b -> 10c -> 10d -> 10a live sequence!)
            Vector3 prawnCenterLocal = rig != null && rig.PrawnDockCenter != null
                ? sub.transform.InverseTransformPoint(rig.PrawnDockCenter.position)
                : new Vector3(0f, -1.25f, -23.0f);
            // Compute sphere geometric center (0, -0.35, -23.0) separately from lowered PrawnDockCenter so camera stays cleanly inside R=2.90m sphere!
            Vector3 sphereCenterLocal = new Vector3(0f, -0.35f, -23.0f);
            Vector3 prawn10bCamLocal = sphereCenterLocal + new Vector3(-1.72f, 1.62f, 1.38f); // R=2.74m < 2.88m wall, elevated wide framing full Prawn + 4 hydraulic claws!
            Vector3 prawn10bLookLocal = prawnCenterLocal + new Vector3(0.05f, 0.55f, -0.05f);
            Vector3 prawn10cCamLocal = sphereCenterLocal + new Vector3(1.68f, 1.38f, -1.65f); // R=2.73m aft-stbd catwalk -> full Prawn + 4-arm rack + open 200mm vault gate
            Vector3 prawn10cLookLocal = prawnCenterLocal + new Vector3(-0.30f, 0.55f, 1.55f);
            Vector3 prawn10dCamLocal = sphereCenterLocal + new Vector3(7.40f, -6.20f, -6.80f); // ventral exterior 3/4 drop action
            Vector3 prawn10dLookLocal = sphereCenterLocal + new Vector3(0.0f, -3.10f, 0.0f);
            Vector3 prawn10aCamLocal = sphereCenterLocal + new Vector3(-6.80f, -5.80f, -6.20f); // ventral exterior 3/4 approach w/ both doors open
            Vector3 prawn10aLookLocal = sphereCenterLocal + new Vector3(0.0f, -2.00f, 0.0f);
            Log?.LogInfo($"[AlfaTestHarness] 4-Shot Prawn Docking Showcase configured: dockCenter={prawnCenterLocal:F2}, sphereCenter={sphereCenterLocal:F2} (10b R={Vector3.Distance(prawn10bCamLocal, sphereCenterLocal):F2}m, 10c R={Vector3.Distance(prawn10cCamLocal, sphereCenterLocal):F2}m)");

            // USER-FIX-55/57/70 (#527): Straightened enlarged 1.14x C-03 3-Screen Tactical Desk rotated 90 deg INWARD at (+2.82, 0.06, +19.65), facing -X_u (Bridge Center)!
            Vector3 tacLookLocal = new Vector3(2.82f, 0.96f, 19.65f);
            Vector3 tacCamLocal = new Vector3(0.45f, 1.32f, 19.65f);
            Transform tacNode = rig != null ? (rig.FindNode("Cinema_C03_Tactical_Desk") ?? rig.FindNode("Tactical_Command_Console_HoloScreens_LED")) : null;
            if (tacNode != null)
            {
                var tacRend = tacNode.GetComponent<Renderer>();
                Vector3 tacWorldCenter = tacRend != null ? tacRend.bounds.center : tacNode.position;
                Vector3 p = sub.transform.InverseTransformPoint(tacWorldCenter);
                if (Mathf.Abs(p.x) > 1.2f && p.z > 17.0f)
                {
                    tacLookLocal = new Vector3(p.x, Mathf.Clamp(p.y, 0.85f, 1.20f), p.z);
                    tacCamLocal = new Vector3(p.x - Mathf.Sign(p.x) * 2.35f, 1.32f, p.z - 0.30f);
                }
                Log?.LogInfo($"[AlfaTestHarness] Shot 22 Tactical Workstation auto-aimed: target={tacLookLocal:F2}, cam={tacCamLocal:F2}");
            }

            // Resolve Zone H live external camera mounts directly from AlfaSubRig
            Vector3 extCamKeelPos = rig != null && rig.CamVentralMount != null
                ? sub.transform.InverseTransformPoint(rig.CamVentralMount.position)
                : new Vector3(0f, -4.35f, 3.0f);
            Vector3 extCamConningPos = rig != null && rig.CamDorsalMount != null
                ? sub.transform.InverseTransformPoint(rig.CamDorsalMount.position)
                : new Vector3(0f, 5.25f, 11.2f);
            Vector3 extCamSternPos = rig != null && rig.CamSternMount != null
                ? sub.transform.InverseTransformPoint(rig.CamSternMount.position)
                : new Vector3(0f, 4.25f, -26.0f);

            // Resolve Prawn Arm Swap Rack target directly from Pivot_Prawn_Arm_Rack_Slot_1/2 if exported (IT10-03/IT11-07: stand tightly inside rail behind Moonpool struts!)
            Vector3 rackLookLocal = new Vector3(2.15f, 0.35f, -23.0f);
            Transform rackSlot1 = rig != null ? rig.FindNode("Pivot_Prawn_Arm_Rack_Slot_1") : null;
            if (rackSlot1 != null)
            {
                Vector3 rs = sub.transform.InverseTransformPoint(rackSlot1.position);
                rackLookLocal = new Vector3(rs.x, rs.y - 0.38f, -23.0f);
            }
            float rackSideSign = rackLookLocal.x >= 0f ? 1f : -1f;
            // GI4-19(b): Pull Shot 69 cam back 0.15m inboard (0.68 -> 0.83m, staying cleanly clear of handrail) so all 4 cyan socket collars frame cleanly!
            Vector3 rackCamLocal = new Vector3(rackLookLocal.x - rackSideSign * 0.83f, rackLookLocal.y + 0.36f, rackLookLocal.z);

            // VIS10-02: Auto-locate 8-Slot Upgrade Console & 6 Backup PowerCells rack inside Reactor compartment
            Vector3 upgLookLocal = new Vector3(-0.75f, 0.15f, -12.60f);
            Transform upgNode = sub.transform.Find("Interact_UpgradeConsole8Slot")
                             ?? (rig != null ? rig.FindNode("Upgrade_Console_8Slot") : null);
            if (upgNode != null)
            {
                upgLookLocal = sub.transform.InverseTransformPoint(upgNode.position);
            }
            Vector3 upgCamLocal = new Vector3(upgLookLocal.x, upgLookLocal.y + 0.12f, upgLookLocal.z - 1.75f);

            // IT13-09: Auto-locate Cyclops 3+3 Backup PowerCell wall rack (faces -Z into Reactor room!) so Shot 58 frames all 6 Ion PowerCells dead-center!
            Vector3 backupLookLocal = new Vector3(0.75f, -1.15f, -12.60f);
            Transform backupNode = null;
            foreach (var t in sub.GetComponentsInChildren<Transform>(true))
            {
                if (t != null && (t.name == "VanillaCyclopsPowerCellRackAnchor" || t.name == "VanillaPowerCellSlot_2"))
                {
                    backupNode = t;
                    break;
                }
            }
            if (backupNode == null && rig != null)
            {
                backupNode = rig.FindNode("Reactor_Backup_PowerCells") ?? rig.FindNode("Backup_PowerCell_Rack") ?? rig.FindNode("Backup_PowerCell_01");
            }
            if (backupNode != null)
            {
                var br = backupNode.GetComponent<Renderer>();
                backupLookLocal = sub.transform.InverseTransformPoint(br != null ? br.bounds.center : backupNode.position);
            }
            Vector3 backupCamLocal = new Vector3(backupLookLocal.x, backupLookLocal.y + 0.08f, backupLookLocal.z - 1.65f);

            // GI3-14B + #469 GI3-33: Exact circular 360-deg open floor hatch cutouts (shifted +0.23m off X=12/22 bulkheads!)
            Vector3 lad1LookLocal = new Vector3(1.75f, -0.85f, 18.78f);
            Vector3 lad1CamLocal = new Vector3(-0.75f, -1.15f, 20.65f);
            Vector3[] liveLadShafts =
            {
                new Vector3( 1.75f, 0f,  18.78f), // Hatch 1: Fwd Airlock Port (CAD X=11.22)
                new Vector3(-1.65f, 0f,  17.28f), // Hatch 2: Weapons/Tactical Stbd (CAD X=12.72)
                new Vector3( 1.45f, 0f,   7.22f), // Hatch 3: Warehouse Fwd Port (CAD X=22.78)
                new Vector3(-1.45f, 0f,  -9.85f), // Hatch 4: Warehouse Aft Stbd (CAD X=39.85)
            };
            Vector3 conningHatchLookLocal = new Vector3(0.0f, 2.75f, 9.90f);
            Vector3 conningHatchCamLocal = new Vector3(0.0f, 1.30f, 7.60f);
            foreach (var t in sub.GetComponentsInChildren<Transform>(true))
            {
                if (t == null) continue;
                if (t.name == "VanillaConningSailHatchAnchor")
                {
                    Vector3 cp = sub.transform.InverseTransformPoint(t.position);
                    conningHatchLookLocal = cp;
                    conningHatchCamLocal = new Vector3(cp.x, 1.35f, cp.z - 2.35f);
                }
            }
            // Helper offsets keeping camera strictly inboard toward centerline (X=0) & clear of lockers/bulkheads!
            Vector3 LadCamPos(int idx, float y, float zOff)
            {
                Vector3 p = liveLadShafts[idx];
                float inX = p.x - Mathf.Sign(p.x == 0f ? 1f : p.x) * 1.45f;
                return new Vector3(inX, y, p.z + zOff);
            }
            Vector3 LadLookPos(int idx, float y) => new Vector3(liveLadShafts[idx].x, y, liveLadShafts[idx].z);
            Vector3 lad3LookLocal = new Vector3(-1.45f, -0.90f, -10.15f);
            Vector3 lad3CamLocal = new Vector3(0.75f, -1.20f, -9.45f);

            // USER-TEST-4X (#233): Complete 77-Shot Real 1080p In-Game Suite Covering EVERY Corner of the 60m Submarine (Zones A-H!)
            var shots = new List<(string file, Vector3 localPos, Vector3 localLook, float fov, bool interior, string mode, string note)>
            {
                // ==================== ZONE A: EXTERIOR 360 WALKAROUND (01-12, 12 shots) ====================
                ("01_ext_hero_3quarter_bow.png",
                    BlenderToSubLocal(-22.0f, -34.0f, 14.5f), BlenderToSubLocal(25.5f, 0.0f, 0.3f),
                    36f, false, "normal", "Zone A (01): 3/4 bow-starboard underwater exterior hero in sunlit 4546B ocean"),
                ("02_ext_bow_glass_aesa_single_lamp.png",
                    BlenderToSubLocal(-9.0f, -8.3f, 2.30f), BlenderToSubLocal(2.35f, -0.25f, 0.25f),
                    37f, false, "floodlights", "Zone A (02): Bow glass + AESA hex sonar + exposed single Alterra headlamp (USER-FIX-08)"),
                ("03_ext_aft_6_pumpjets_azimuth.png",
                    BlenderToSubLocal(70.5f, -10.5f, 3.6f), BlenderToSubLocal(57.2f, 0.0f, 0.1f),
                    35f, false, "pumpjets", "Zone A (03): Stern 6 rigid pump-jet pods deflected on radial azimuth pylons (USER-FIX-05)"),
                ("04_ext_port_broadside.png",
                    new Vector3(-53.0f, 2.2f, 0.0f), new Vector3(0.0f, 0.5f, 0.0f),
                    44f, false, "normal", "Zone A (04): Full 60m true Port (-X) broadside silhouette w/ bow & stern pump-jet margin (IA1-001/GI1-09)"),
                ("05_ext_stbd_broadside.png",
                    new Vector3(53.0f, 2.2f, 0.0f), new Vector3(0.0f, 0.5f, 0.0f),
                    44f, false, "normal", "Zone A (05): Full 60m true Starboard (+X) broadside silhouette w/ bow & stern pump-jet margin (IA1-001/GI1-09)"),
                ("06_ext_dorsal_top_down.png",
                    new Vector3(-2.5f, 22.0f, 1.0f), new Vector3(0.0f, 0.0f, 0.0f),
                    64f, false, "normal", "Zone A (06): Underwater dorsal top-down plan view of 60m hull, sail & dorsal chute (IT10-04)"),
                ("07_ext_ventral_keel_underside.png",
                    new Vector3(-6.0f, -38.0f, 2.0f), new Vector3(0.0f, -1.0f, 0.0f),
                    44f, false, "normal", "Zone A (07): Ventral keel underside showing airlock, ventral chute & Prawn fairing"),
                ("08_ext_conning_tower_nameplate.png",
                    new Vector3(-11.8f, 3.6f, 16.5f), new Vector3(-2.0f, 2.2f, 9.0f),
                    40f, false, "normal", "Zone A (08): Conning tower '705' & unburied 'ALFA-705' hull nameplate close-up"),
                ("09_ext_bow_headon_symmetry.png",
                    new Vector3(0.0f, 0.6f, 42.5f), new Vector3(0.0f, 0.2f, 28.0f),
                    42f, false, "floodlights", "Zone A (09): Dead-ahead bow symmetry — exposed single headlamps, AESA & torpedo muzzles"),
                ("10_ext_stern_axial_6jets.png",
                    new Vector3(0.0f, 0.5f, -43.5f), new Vector3(0.0f, 0.0f, -28.0f),
                    40f, false, "pumpjets", "Zone A (10): Dead-astern 6-pumpjet 60-degree radial ring axial view"),
                ("11_ext_pumpjet_90_180_azimuth_closeup.png",
                    BlenderToSubLocal(64.5f, -7.8f, 2.4f), BlenderToSubLocal(58.0f, -1.2f, 0.8f),
                    38f, false, "pumpjets_180", "Zone A (11): Close-up of 180-deg reverse azimuth pump-jet pods & cylindrical turntable bearings"),
                ("12_ext_floodlights_aurora_hero.png",
                    new Vector3(-18.5f, 3.8f, 38.5f), new Vector3(-1.2f, 1.4f, 15.5f),
                    48f, false, "floodlights", "Zone A (12): Full bow + tucked headlamp beams + ALFA-705 + Aurora twilight hero (GI1-09)"),

                // ==================== ZONE B: AR DOME COCKPIT & BRIDGE (13-24, 12 shots) ====================
                ("13_bridge_ar_normal_wide.png",
                    new Vector3(1.35f, 1.55f, 19.30f), new Vector3(-1.10f, 0.72f, 21.60f),
                    64f, true, "ardome", "Zone B (13): AR Dome cockpit Normal wide view + pod chair + 3D hologram"),
                ("14_bridge_silent_running_red.png",
                    new Vector3(1.35f, 1.55f, 19.30f), new Vector3(-1.10f, 0.72f, 21.60f),
                    64f, true, "silent", "Zone B (14): AR Dome cockpit Silent Running crimson alert + red integrity bar"),
                ("15_bridge_ar2x_color_to_sonar_forward.png",
                    new Vector3(0.0f, 0.55f, 20.65f), new Vector3(0.0f, 0.20f, 26.50f),
                    78f, true, "ar2x_closeup", "Zone B (15): 768x768 1.5x AR Dome live natural swimmer-view ocean feed w/ finite 95m underwater fog (USER-FIX-69)"),
                ("16_bridge_ar_dome_up_left.png",
                    new Vector3(0.0f, 0.45f, 21.20f), new Vector3(2.8f, 2.6f, 26.5f),
                    74f, true, "ardome", "Zone B (16): AR Dome looking up-port showing 0.1x hairline radial & horizontal seams"),
                ("17_bridge_ar_dome_down_right.png",
                    new Vector3(0.0f, 0.65f, 21.20f), new Vector3(-2.8f, -1.9f, 26.5f),
                    74f, true, "ardome", "Zone B (17): AR Dome looking down-starboard into lower AR bowl"),
                ("18_bridge_pilot_chair_elevated_pov.png",
                    new Vector3(0.0f, 0.18f, 22.35f), new Vector3(0.0f, 0.05f, 28.0f),
                    78f, true, "pilot_hud", "Zone B (18): Elevating Pilot Chair first-person piloting POV w/ Alterra holographic telemetry HUD & zero center wireframe (IA2-072/073)"),
                ("19_bridge_pilot_chair_lower_boarding.png",
                    new Vector3(1.25f, -0.95f, 19.35f), new Vector3(0.0f, -1.55f, 22.15f),
                    66f, true, "chair_lower", "Zone B (19): Exquisite Pilot Chair clamped above airlock hatch riding twin sci-fi precision guide rails (USER-FIX-22/25)"),
                ("20_bridge_wing_left_pedestal.png",
                    new Vector3(0.45f, 1.48f, 19.65f), new Vector3(-2.65f, 1.30f, 20.45f),
                    68f, true, "ardome", "Zone B (20): Port (-X) 90-deg inward-facing Unified Wing Pedestal + 1.95x Ship Status Holo + Raised Fire/Lights Wall Screen (USER-FIX-54/56/67/70)"),
                ("21_bridge_wing_right_and_noise_sphere.png",
                    new Vector3(-0.45f, 1.48f, 19.65f), new Vector3(2.75f, 1.30f, 20.45f),
                    68f, true, "ardome", "Zone B (21): Starboard (+X) 1.90x Noise Sphere + 90-deg inward-facing C-03 3-Screen Desk + Raised SubName Wall Screen (USER-FIX-55/56/57/67/70)"),
                ("22_bridge_tactical_3screens_minisub.png",
                    tacCamLocal, tacLookLocal,
                    58f, true, "normal", "Zone B (22): 90-deg inward-facing 1.14x C-03 3-Screen Tactical Desk & desktop mini-sub holo clear of Ladder 1 (USER-FIX-55/57/70)"),
                ("23_bridge_fire_suppression_wall.png",
                    new Vector3(-0.95f, 1.48f, 20.40f), new Vector3(-2.885f, 1.78f, 20.75f),
                    58f, true, "normal", "Zone B (23): Raised Port curved-wall Fire Suppression & Lighting bezel w/ full-fill icons clear of pedestal below (USER-FIX-54/56)"),
                ("24_bridge_upper_balcony_looking_down.png",
                    new Vector3(0.0f, 1.55f, 20.45f), new Vector3(0.0f, -1.95f, 24.8f),
                    66f, true, "ardome", "Zone B (24): Upper bridge balcony glass looking down into double-height AR bowl"),

                // ==================== ZONE C: AIRLOCK, TORPEDO BAY & FORWARD LADDERS (25-34, 10 shots) ====================
                ("25_airlock_exterior_approach.png",
                    new Vector3(-4.5f, -7.2f, 26.8f), new Vector3(0.0f, -3.6f, 22.0f),
                    54f, false, "normal", "Zone C (25): Exterior underwater approach to Forward Airlock Hatch (VIS10-03)"),
                ("26_airlock_interior_flush_boots.png",
                    BlenderToSubLocal(10.85f, 0.35f, -0.95f), BlenderToSubLocal(7.90f, 0.0f, -2.15f),
                    58f, true, "normal", "Zone C (26): Interior Forward Airlock orange hatch cover & flush boarding deck"),
                ("27_airlock_ceiling_and_ladder1.png",
                    lad1CamLocal, lad1LookLocal,
                    66f, true, "normal", "Zone C (27): Forward Lower Deck Ladder 1 shaft & ceiling access hatch (GI3-14)"),
                ("28_torpedo_room_wide.png",
                    torpCamLocal, torpLookLocal,
                    58f, true, "torpedoes", "Zone C (28): Twin 2x8 skeletonized revolver torpedo bay wide view"),
                ("29_torpedo_port_drum_closeup.png",
                    new Vector3(0.25f, -1.25f, 10.6f), new Vector3(1.85f, -1.35f, 13.4f),
                    56f, true, "torpedoes", "Zone C (29): Port 8-chamber revolver drum & bead-blasted gunmetal gears close-up"),
                ("30_torpedo_stbd_drum_loader.png",
                    new Vector3(-0.25f, -1.25f, 10.6f), new Vector3(-1.85f, -1.35f, 13.4f),
                    56f, true, "torpedoes", "Zone C (30): Starboard 8-chamber revolver drum & loading console close-up"),
                ("31_torpedo_bow_tubes_closeup.png",
                    new Vector3(-0.35f, -1.10f, 20.65f), new Vector3(-2.65f, -1.25f, 19.45f),
                    56f, true, "torpedoes", "Zone C (31): Forward bow torpedo launch tube, gunmetal collars, chrome hex bolts & cyan status bar close-up (GI3-14B)"),
                ("32_fwd_upper_bulkhead_decoy.png",
                    new Vector3(0.45f, 1.25f, 14.2f), new Vector3(-1.85f, 1.15f, 16.4f),
                    60f, true, "normal", "Zone C (32): Forward upper bulkhead doorway & Creature Decoy loading tube"),
                ("33_conning_sail_hatch_ladder.png",
                    conningHatchCamLocal, conningHatchLookLocal,
                    68f, true, "normal", "Zone C (33): Conning tower dorsal sail ceiling hatch framed cleanly (GI3-14)"),
                ("34_arched_ceiling_glass_ducts.png",
                    new Vector3(0.0f, 1.45f, 4.5f), new Vector3(0.0f, 3.35f, -3.5f),
                    68f, true, "normal", "Zone C (34): Transparent arched ceiling glass showing smooth high-poly overhead air ducts"),

                // ==================== ZONE D: 20M UPPER HALL & 20M LOWER WAREHOUSE (35-48, 14 shots) ====================
                ("35_upper_hall_looking_aft.png",
                    BlenderToSubLocal(22.65f, 0.0f, 1.38f), BlenderToSubLocal(39.5f, 0.0f, 1.45f),
                    54f, true, "normal", "Zone D (35): 20m Clean Upper Living Hall looking aft (glass-smooth white curved walls)"),
                ("36_upper_hall_looking_fwd.png",
                    BlenderToSubLocal(39.2f, 0.0f, 1.38f), BlenderToSubLocal(22.0f, 0.0f, 1.40f),
                    54f, true, "normal", "Zone D (36): 20m Clean Upper Living Hall looking forward toward Tactical Room"),
                ("37_upper_hall_port_wall_ceiling.png",
                    new Vector3(-1.25f, 1.35f, 0.5f), new Vector3(2.85f, 1.95f, -2.5f),
                    60f, true, "normal", "Zone D (37): Upper hall Port curved porcelain wall & cove strip seam detail"),
                ("38_upper_hall_stbd_wall_floor.png",
                    new Vector3(1.25f, 1.25f, 0.5f), new Vector3(-2.65f, 0.35f, -2.5f),
                    60f, true, "normal", "Zone D (38): Upper hall Starboard curved wall & longitudinal Cyclops steel deck runners"),
                ("39_upper_midship_ladder2_extinguisher.png",
                    new Vector3(-0.35f, 1.25f, 5.8f), new Vector3(1.85f, 0.85f, 8.2f),
                    60f, true, "normal", "Zone D (39): Upper midship Ladder 2 well & wall-mounted Fire Extinguisher"),
                ("40_upper_aft_bulkhead_customization.png",
                    new Vector3(-0.35f, 1.25f, 11.4f), new Vector3(2.45f, 1.15f, 13.2f),
                    56f, true, "normal", "Zone D (40): Upper aft bulkhead & Submarine Name/Color Customization Terminal"),
                ("41_warehouse_looking_aft.png",
                    BlenderToSubLocal(23.0f, 0.0f, -1.02f), BlenderToSubLocal(39.0f, 0.0f, -1.65f),
                    54f, true, "logistics", "Zone D (41): 20m Lower Warehouse looking aft (28 lockers + KUKA + 4680 keel + chute)"),
                ("42_warehouse_looking_fwd.png",
                    BlenderToSubLocal(38.2f, 0.0f, -1.05f), BlenderToSubLocal(22.5f, 0.0f, -1.45f),
                    54f, true, "logistics", "Zone D (42): 20m Lower Warehouse looking forward toward Torpedo Bay bulkhead"),
                ("43_warehouse_port_lockers_oled.png",
                    new Vector3(-0.55f, -1.05f, 5.4f), new Vector3(1.85f, -1.05f, 3.8f),
                    52f, true, "logistics", "Zone D (43): Port 3-identical-tier hull-flush Alterra lockers clear of KUKA box (USER-FIX-17/VIS13-02)"),
                ("44_warehouse_stbd_lockers_oled.png",
                    new Vector3(0.55f, -1.05f, 5.4f), new Vector3(-1.85f, -1.05f, 3.8f),
                    52f, true, "logistics", "Zone D (44): Starboard 3-identical-tier hull-flush Alterra lockers clear of KUKA box (USER-FIX-17/VIS13-02)"),
                ("45_warehouse_kuka_arm1_closeup.png",
                    new Vector3(-0.55f, -0.75f, 5.2f), new Vector3(0.0f, -0.45f, 1.8f),
                    54f, true, "logistics", "Zone D (45): KUKA Arm #1 reaching into automatically opened single compartment door (0mm clip, USER-FIX-11/17)"),
                ("46_warehouse_kuka_arm2_midreach.png",
                    new Vector3(0.55f, -0.75f, -2.0f), new Vector3(0.0f, -0.45f, -5.8f),
                    54f, true, "logistics", "Zone D (46): Aft KUKA arm — 0-deg rail-locked carriage + single auto-opening compartment (USER-FIX-11/17)"),
                ("47_warehouse_keel_4680_glass_closeup.png",
                    new Vector3(0.0f, -1.35f, 2.2f), new Vector3(0.0f, -3.10f, -0.8f),
                    58f, true, "logistics", "Zone D (47): Floor glass close-up of smooth 24-seg circular 1,113 Tesla-4680 keel batteries"),
                ("48_warehouse_aft_glass_chute_interior.png",
                    new Vector3(0.95f, -1.15f, -8.2f), new Vector3(0.0f, -1.15f, -11.25f),
                    58f, true, "logistics", "Zone D (48): Lower aft curved bi-parting clamshell doors flush on glass logistics chute (USER-FIX-30)"),

                // ==================== ZONE E: LOGISTICS CHUTE & X=42M CYCLOPS WATERTIGHT SIDE GATES (49-54, 6 shots) ====================
                ("49_x42_lower_port_doorway.png",
                    BlenderToSubLocal(37.40f, -1.15f, -1.05f), BlenderToSubLocal(45.50f, -1.55f, -1.05f),
                    64f, true, "reactor", "Zone E (49): Lower X=42m PORT Cyclops-style watertight side gate into Reactor (USER-FIX-15)"),
                ("50_x42_lower_stbd_doorway_intercom.png",
                    BlenderToSubLocal(37.40f, 1.05f, -1.05f), BlenderToSubLocal(45.50f, 1.55f, -1.05f),
                    64f, true, "reactor", "Zone E (50): Lower X=42m STBD Cyclops-style watertight side gate + center pier intercom (USER-FIX-15)"),
                ("51_x42_upper_reactor_doorway_hv.png",
                    new Vector3(0.0f, 1.30f, -6.9f), new Vector3(0.0f, 1.15f, -12.0f),
                    74f, true, "reactor", "Zone E (51): Upper X=42m BOTH Port/Stbd Cyclops watertight side gates flanking central glass chute (USER-FIX-15)"),
                ("52_ext_dorsal_chute_hatch.png",
                    new Vector3(-3.8f, 7.2f, -9.2f), new Vector3(0.0f, 4.0f, -11.25f),
                    48f, false, "normal", "Zone E (52): Exterior dorsal top pressurized logistics chute watertight hatch close-up"),
                ("53_ext_ventral_chute_hatch.png",
                    new Vector3(-3.8f, -7.2f, -9.2f), new Vector3(0.0f, -4.0f, -11.25f),
                    48f, false, "normal", "Zone E (53): Exterior ventral bottom pressurized logistics chute watertight hatch close-up"),
                ("54_aft_ladder_climbing_view.png",
                    lad3CamLocal, lad3LookLocal,
                    68f, true, "normal", "Zone E (54): Aft warehouse vertical Ladder 4 shaft & yellow ceiling hatch cutout framed cleanly (GI3-14B)"),

                // ==================== ZONE F: NUCLEAR REACTOR COMPARTMENT (55-62, 8 shots) ====================
                ("55_reactor_wide_hero.png",
                    new Vector3(2.98f, 1.92f, -12.95f), new Vector3(-0.15f, 0.20f, -15.65f),
                    78f, true, "reactor", "Zone F (55): Enlarged R=2.85m Reactor pit + doubled core w/ seated 6 fuel silos & clean walls (USER-FIX-60/76/77/78)"),
                ("56_reactor_core_6_silos_closeup.png",
                    new Vector3(-1.85f, 1.05f, -12.65f), new Vector3(0.0f, -0.05f, -15.65f),
                    58f, true, "reactor", "Zone F (56): Reactor glowing cobalt Cherenkov core & 6 fuel rod silos seated flush into dome (USER-FIX-78)"),
                ("57_reactor_8slot_upgrade_console.png",
                    upgCamLocal, upgLookLocal,
                    56f, true, "reactor", "Zone F (57): 8-Slot Cyclops Upgrade Console crisp 2K OLED display close-up (VIS10-02)"),
                ("58_reactor_backup_powercells_rack.png",
                    backupCamLocal, backupLookLocal,
                    62f, true, "reactor", "Zone F (58): 6 Backup PowerCell / Ion PowerCell sockets rack close-up (VIS10-02)"),
                ("59_reactor_stbd_perimeter_catwalk.png",
                    new Vector3(3.20f, 1.15f, -12.65f), new Vector3(3.15f, 0.65f, -18.25f),
                    62f, true, "reactor", "Zone F (59): Starboard Nuclear Reactor widened perimeter catwalk looking aft (USER-FIX-76/77)"),
                ("60_reactor_port_perimeter_catwalk.png",
                    new Vector3(-3.20f, 1.15f, -12.65f), new Vector3(-3.15f, 0.65f, -18.25f),
                    62f, true, "reactor", "Zone F (60): Port Nuclear Reactor widened perimeter catwalk looking aft (USER-FIX-76/77)"),
                ("61_reactor_prawn_vault_gate_closed.png",
                    new Vector3(0.0f, 0.42f, -17.82f), new Vector3(0.0f, -0.45f, -20.60f),
                    70f, true, "vault_closed", "Zone F (61): Deeper sunken C-09 vestibule (Y=-1.06m) + 5-step stairs + refitted watertight door CLOSED clear of pipe (USER-FIX-63)"),
                ("62_reactor_prawn_vault_gate_open.png",
                    new Vector3(0.0f, 0.42f, -17.82f), new Vector3(0.0f, -0.45f, -22.50f),
                    70f, true, "vault_open", "Zone F (62): Deeper sunken C-09 vestibule (Y=-1.06m) + 5-step stairs + refitted watertight door OPEN into Prawn Bay (USER-FIX-63)"),

                // ==================== ZONE G: PRAWN SPHERICAL BAY 10-SHOT CHOREOGRAPHY (63-72, 10 shots) ====================
                // Ordered smoothly to match live docking/undocking state machine while saving exact 63..72 filenames!
                ("63_prawn_ext_closed_flush_fairing.png",
                    sphereCenterLocal + new Vector3(-6.2f, -5.2f, -5.8f), sphereCenterLocal + new Vector3(0.0f, -2.5f, 0.0f),
                    45f, false, "prawn_closed", "Zone G (63): Exterior ventral view of CLOSED single conformal blast gate 100% flush with curved belly hull (USER-FIX-20)"),
                ("66_prawn_docked_4arms_wide.png",
                    prawn10bCamLocal, prawn10bLookLocal,
                    78f, true, "prawn_docked", "Zone G (66): Docked Prawn Suit wide hero — 4 Moonpool side-clamping arms, top hatch 100% open (USER-FIX-01)"),
                ("67_prawn_docked_shoulder_clamp_closeup.png",
                    sphereCenterLocal + new Vector3(-1.35f, 0.85f, 1.15f), prawnCenterLocal + new Vector3(-0.65f, 1.45f, 0.0f),
                    58f, true, "prawn_docked", "Zone G (67): Close-up of Moonpool side-clamping rubberized pad gripping Prawn shoulder (0mm piercing)"),
                ("68_prawn_docked_topdown_open_hatch.png",
                    sphereCenterLocal + new Vector3(0.0f, 2.38f, 0.55f), prawnCenterLocal + new Vector3(0.0f, 0.45f, 0.0f),
                    78f, true, "prawn_docked", "Zone G (68): Top-down view inside D=5.8m sphere proving Prawn top hatch 100% open & zero railing clip"),
                ("69_prawn_arm_swap_rack_4_vanilla_arms.png",
                    rackCamLocal, rackLookLocal,
                    78f, true, "prawn_docked", "Zone G (69): Unobstructed close-up of 4 right-side-up official vanilla Prawn Arms flush in collars (USER-FIX-02/IT11-07)"),
                ("70_prawn_catwalk_terminal_open_vault.png",
                    prawn10cCamLocal, prawn10cLookLocal,
                    80f, true, "prawn_docked", "Zone G (70): 360-deg equator catwalk across Prawn toward 4-arm rack & OPEN 200mm Reactor Vault Gate"),
                ("71_prawn_undock_drop_exterior.png",
                    prawn10dCamLocal, prawn10dLookLocal,
                    46f, false, "prawn_drop", "Zone G (71): Live undock drop — single conformal blast gate swung +102 deg on obliquely trimmed hull tube + 4 extended arms (USER-FIX-12/20)"),
                ("72_prawn_post_undock_resealing.png",
                    sphereCenterLocal + new Vector3(6.6f, -5.6f, -6.0f), sphereCenterLocal + new Vector3(0.0f, -2.5f, 0.0f),
                    46f, false, "prawn_reseal", "Zone G (72): Post-undock single conformal bottom blast gate resealing flush to hull (USER-FIX-20)"),
                ("64_prawn_approach_side_aft_rear_hinge.png",
                    prawn10aCamLocal, sphereCenterLocal + new Vector3(0.0f, -2.65f, 0.0f),
                    48f, false, "prawn_approach", "Zone G (64): Single conformal rear-hinged gate on obliquely trimmed tube (USER-FIX-20) + 4 long arms extending OUT into ocean (USER-FIX-12)"),
                ("65_prawn_approach_underside_hinge_knuckles.png",
                    sphereCenterLocal + new Vector3(0.0f, -8.8f, -5.2f), sphereCenterLocal + new Vector3(0.0f, -2.7f, -0.4f),
                    56f, false, "prawn_approach", "Zone G (65): Underside view of obliquely trimmed tube rim, rear hinge knuckles, conformal gate & 4 extended arms (USER-FIX-12/20)"),

                // ==================== ZONE H: LIVE EXTERNAL CAMERAS & EMERGENCY SYSTEMS (73-77, 5 shots) ====================
                ("73_extcam_ventral_keel_view.png",
                    extCamKeelPos + new Vector3(0f, -0.08f, 0.14f), extCamKeelPos + new Vector3(0f, -3.5f, 14.0f),
                    65f, false, "floodlights", "Zone H (73): Live External Camera 2 — Ventral Keel obstacle & chute monitoring POV (VIS13-01)"),
                ("74_extcam_dorsal_conning_view.png",
                    extCamConningPos + new Vector3(0f, 0.35f, 0.14f), extCamConningPos + new Vector3(0f, -1.15f, 22.0f),
                    65f, false, "floodlights", "Zone H (74): Live External Camera 1 — Raised Dorsal Conning Tower forward bow POV (<25% hull, GI1-04)"),
                ("75_extcam_stern_pumpjet_view.png",
                    extCamSternPos + new Vector3(0f, -0.06f, -0.14f), extCamSternPos + new Vector3(0f, -3.5f, -12.0f),
                    65f, false, "pumpjets", "Zone H (75): Live External Camera 3 — Stern 6-PumpJet & Prawn drop monitoring POV (VIS13-01)"),
                ("76_emergency_fire_suppression_red.png",
                    new Vector3(2.98f, 1.92f, -12.95f), new Vector3(-0.15f, 0.20f, -15.65f),
                    78f, true, "fire_suppression", "Zone H (76): Emergency Fire Suppression Halon/CO2 foam + Silent Running red lighting unobstructed in Reactor (IT12-03/USER-FIX-76)!"),
                ("77_upper_scanner_room_holomap.png",
                    new Vector3(1.95f, 1.62f, 10.35f), new Vector3(0.15f, 0.88f, 13.15f),
                    72f, true, "normal", "Zone H (77): Mobile Scanner Room w/ Scheme A D=2.50m S-01 Holo Map Console, live MiniWorld & S-02 Decoy Dispenser Tower (USER-FIX-75)!"),

                // ==================== ZONE I: 100-SHOT CINEMA EDITION AUDIT — ALL 4 LADDERS, GATES, C-01..C-16 & SCANNER HUD (78-100, 23 shots) ====================
                // All 4 Inter-Deck Vertical Ladder Shafts: Bottom Looking UP + Top Looking DOWN (P0-BOARD-04 + #415 open floor hatches)
                ("78_ladder1_bottom_looking_up.png",
                    LadCamPos(0, -1.75f, 1.15f), LadLookPos(0, 0.35f),
                    66f, true, "normal", "Zone I (78): Hatch 1 (Fwd Airlock Port) bottom looking UP through open floor cutout (P0-BOARD-04)"),
                ("79_ladder1_top_looking_down.png",
                    LadCamPos(0, 1.55f, 1.15f), LadLookPos(0, -1.20f),
                    66f, true, "normal", "Zone I (79): Hatch 1 (Upper Bridge Port) top looking DOWN into unobstructed shaft (P0-BOARD-04)"),
                ("80_ladder2_bottom_looking_up.png",
                    LadCamPos(1, -1.75f, -1.25f), LadLookPos(1, 0.35f),
                    66f, true, "normal", "Zone I (80): Hatch 2 (Weapons/Torpedo Stbd) bottom looking UP through open floor cutout (P0-BOARD-04)"),
                ("81_ladder2_top_looking_down.png",
                    LadCamPos(1, 1.55f, -1.25f), LadLookPos(1, -1.20f),
                    66f, true, "normal", "Zone I (81): Hatch 2 (Upper Scanner/Tactical Stbd) top looking DOWN into unobstructed shaft (P0-BOARD-04)"),
                ("82_ladder3_bottom_looking_up.png",
                    LadCamPos(2, -1.75f, -1.25f), LadLookPos(2, 0.35f),
                    66f, true, "normal", "Zone I (82): Hatch 3 (Warehouse Fwd Port) bottom looking UP through open floor cutout (P0-BOARD-04)"),
                ("83_ladder3_top_looking_down.png",
                    LadCamPos(2, 1.55f, -1.25f), LadLookPos(2, -1.20f),
                    66f, true, "normal", "Zone I (83): Hatch 3 (Upper Hall Fwd Port) top looking DOWN into unobstructed shaft (P0-BOARD-04)"),
                ("84_ladder4_bottom_looking_up.png",
                    LadCamPos(3, -1.75f, 1.15f), LadLookPos(3, 0.35f),
                    66f, true, "normal", "Zone I (84): Hatch 4 (Warehouse Aft Stbd) bottom looking UP through open floor cutout (P0-BOARD-04)"),
                ("85_ladder4_top_looking_down.png",
                    LadCamPos(3, 1.55f, 1.15f), LadLookPos(3, -1.20f),
                    66f, true, "normal", "Zone I (85): Hatch 4 (Upper Hall Aft Stbd) top looking DOWN into unobstructed shaft (P0-BOARD-04)"),

                // All Swapped Gates & Doors Open vs Closed (P0-BOARD-02: C-08, C-09, C-13, C-15, C-16)
                ("86_gate_c08_x42_upper_closed.png",
                    new Vector3(0.0f, 1.30f, -7.80f), new Vector3(0.0f, 1.15f, -12.00f),
                    70f, true, "doors_closed", "Zone I (86): Upper X=42m BOTH swapped C-08 heavy watertight doors CLOSED flush (P0-BOARD-02)"),
                ("87_gate_c08_x42_lower_closed.png",
                    new Vector3(0.0f, -1.15f, -7.80f), new Vector3(0.0f, -1.15f, -12.00f),
                    70f, true, "doors_closed", "Zone I (87): Lower X=42m BOTH swapped C-08 heavy watertight doors CLOSED flush (P0-BOARD-02)"),
                ("88_gate_c08_x42_closeup_detail.png",
                    new Vector3(-0.35f, 1.25f, -10.25f), new Vector3(-1.72f, 1.10f, -12.00f),
                    54f, true, "doors_closed", "Zone I (88): C-08 watertight door macro — 12-bolt porthole, crank lock-dogs, hinges & UV textures (P0-BOARD-01/02)"),
                ("89_hatch_c13_bridge_airlock_macro.png",
                    new Vector3(1.25f, -0.70f, 20.35f), new Vector3(0.0f, -2.35f, 22.00f),
                    58f, true, "normal", "Zone I (89): C-13 Bridge Circular Airlock Hatch macro seated dead-flush in lower deck (P0-BOARD-01/02)"),
                ("90_well_c15_ventral_airlock_closeup.png",
                    new Vector3(-1.85f, -5.65f, 24.15f), new Vector3(0.0f, -3.96f, 22.00f),
                    54f, false, "floodlights", "Zone I (90): C-15 Ventral Personnel Airlock Collar, luminous cyan beacon ring & illuminated well (P0-BOARD-02)"),
                ("91_gate_c16_prawn_belly_inner_star.png",
                    sphereCenterLocal + new Vector3(-3.2f, -4.8f, 2.4f), sphereCenterLocal + new Vector3(0.0f, -4.1f, -2.0f),
                    54f, false, "prawn_approach", "Zone I (91): C-16 +112-deg open 220mm belly blast gate inner 8-spoke brushed-titanium star & cyan hub dead-center (#439/USER-FIX-38)"),

                // Dedicated Macro Close-Ups of C-01..C-14, Full-Length Torpedoes (P0-BOARD-03) & UV Texture Verification (P0-BOARD-01)
                ("92_detail_c01_c02_guide_pillar_chair_macro.png",
                    new Vector3(-1.35f, -0.45f, 20.15f), new Vector3(0.0f, -0.85f, 21.75f),
                    56f, true, "ardome", "Zone I (92): C-01 Dual Linear Guide Pillars + C-02 Pilot Pod Chair macro UV/texture detail (P0-BOARD-01)"),
                ("93_detail_c03_tactical_desk_macro.png",
                    tacCamLocal + new Vector3(-0.35f, 0.15f, -0.25f), tacLookLocal,
                    48f, true, "normal", "Zone I (93): C-03 3-Screen Tactical Desk macro — 3 distinct 2K screens, switches & textured ceramic/titanium"),
                ("94_detail_c04_holo_pedestal_macro.png",
                    new Vector3(0.45f, 1.32f, 19.85f), new Vector3(2.75f, 1.28f, 21.00f),
                    56f, true, "ardome", "Zone I (94): Forward-shifted C-04 Noise Sphere Pedestal + 1.90x Noise Sphere + Raised SubName Screen macro (USER-FIX-55/56/67)"),
                ("95_detail_c05_c06_locker_kuka_texture_macro.png",
                    new Vector3(0.15f, -0.95f, 2.25f), new Vector3(1.55f, -1.05f, 1.15f),
                    50f, true, "logistics", "Zone I (95): C-05 28x3 Hull-Flush Locker + C-06 KUKA arm macro proving crisp MarmosetUBER textures (P0-BOARD-01)"),
                ("96_detail_c10_ceiling_dplenum_macro.png",
                    new Vector3(0.0f, 1.65f, 2.50f), new Vector3(0.0f, 3.05f, -0.50f),
                    62f, true, "normal", "Zone I (96): C-10 Flat Louvered LED Ceiling + Skylights + D-Plenum Pipes strictly inside hull arc"),
                ("97_detail_c11_torpedo_full_length_macro.png",
                    new Vector3(0.15f, -1.15f, 10.10f), new Vector3(2.05f, -1.28f, 13.85f),
                    54f, true, "torpedoes", "Zone I (97): C-11 Full-Length 533mm Torpedoes inside 8-chamber revolver drum side macro (P0-BOARD-03)"),
                ("98_detail_c14_reactor_dual_cabinets_macro.png",
                    new Vector3(0.00f, -0.95f, -13.55f), new Vector3(0.00f, -1.15f, -12.50f),
                    68f, true, "reactor", "Zone I (98): C-14 Reactor Dual Cabinets — Left 3x2 PowerCell Dock + Right 8-Slot Upgrade Console side-by-side"),

                // Interactive Mobile Scanner Room Live Screen Telemetry & 3D Ocean HUD Tracking (USER-FIX-37 + VIS19-05)
                ("99_scanner_room_4slot_rack_and_port_screen.png",
                    new Vector3(1.25f, 1.52f, 11.95f), new Vector3(-2.15f, 1.25f, 15.35f),
                    72f, true, "normal", "Zone I (99): Interactive Mobile Scanner Room Port Wall Screen live telemetry + physical 4-Slot Upgrade Rack framed cleanly (VIS19-05)"),
                ("100_scanner_room_live_ocean_hud_markers.png",
                    new Vector3(0.0f, 0.55f, 20.65f), new Vector3(0.0f, -0.55f, 26.50f),
                    76f, true, "scanner_hud", "Zone I (100): AR Dome forward-down POV with Mobile Scanner Room actively scanning + live 3D orange ocean HUD resource markers (VIS19-05)"),

                // ScreenSpaceOverlay uGUI Verification Shots (USER-FIX-103 & USER-FIX-110)
                ("101_ui_smart_logistics_modal_ugui.png",
                    new Vector3(0.0f, -1.05f, 5.20f), new Vector3(0.0f, -1.15f, 0.50f),
                    62f, true, "logistics_modal", "Zone J (101): 100% Vanilla Alterra Smart Logistics Network ScreenSpaceOverlay uGUI Modal (USER-FIX-110)"),
                ("102_ui_construction_progress_ugui.png",
                    BlenderToSubLocal(-19.5f, -31.0f, 13.0f), BlenderToSubLocal(26.5f, 0.0f, 0.5f),
                    38f, false, "construction_hud", "Zone J (102): Project 705 Alfa-Class Progressive Fabrication Top-Center Alterra uGUI Card & 3D Laser Scan Ring (USER-FIX-103/110)")
            };

            // Save camera / HUD / player state
            Camera mainCam = MainCamera.camera != null ? MainCamera.camera : Camera.main;
            if (mainCam == null)
            {
                Log?.LogError("[AlfaTestHarness] MainCamera is null; cannot capture screenshots!");
                if (subRb != null) subRb.isKinematic = prevKinematic;
                yield break;
            }

            bool prevCamCtrlEnabled = MainCameraControl.main != null && MainCameraControl.main.enabled;
            bool prevHudActive = uGUI.main != null && uGUI.main.hud != null && uGUI.main.hud.gameObject.activeSelf;
            Transform origParent = mainCam.transform.parent;
            Vector3 origLocalPos = mainCam.transform.localPosition;
            Quaternion origLocalRot = mainCam.transform.localRotation;
            float origFov = mainCam.fieldOfView;
            float origNear = mainCam.nearClipPlane;

            // Hide all Player body/viewmodel renderers so the player dive suit NEVER blocks a screenshot!
            var savedPlayerRenderers = new List<(Renderer r, bool wasEnabled)>();
            if (Player.main != null)
            {
                foreach (var r in Player.main.GetComponentsInChildren<Renderer>(true))
                {
                    if (r != null)
                    {
                        savedPlayerRenderers.Add((r, r.enabled));
                        r.enabled = false;
                    }
                }
            }

            // IT6-03: Collect underwater fog vs droplet camera effects separately so exterior shots ALWAYS get
            // rich turquoise 4546B WaterscapeVolume fog (even when REAL-04 ended inside!) and NEVER get surface droplet streaks!
            var waterFogEffects = new List<(Behaviour b, bool wasEnabled)>();
            var waterDropletEffects = new List<(Behaviour b, bool wasEnabled)>();
            var camRootGo = SNCameraRoot.main != null ? SNCameraRoot.main.gameObject : mainCam.gameObject;
            foreach (var b in camRootGo.GetComponentsInChildren<Behaviour>(true))
            {
                if (b == null) continue;
                string tn = b.GetType().Name;
                if (tn.IndexOf("WaterscapeVolumeOnCamera", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tn.IndexOf("WaterSunShafts", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    waterFogEffects.Add((b, b.enabled));
                }
                else if (tn.IndexOf("WaterSurfaceOnCamera", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         tn.IndexOf("LensWater", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         tn.IndexOf("WaterBlur", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         tn.IndexOf("PlayerMask", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    waterDropletEffects.Add((b, b.enabled));
                }
            }

            // VIS6-01: Globally disable LensWaterController & LensWater (on Player & MainCamera) for the entire 18-shot capture
            // so ZERO dripping refraction streaks can EVER trigger when transitioning between interior/exterior shots!
            var savedLensWaterCtrls = new List<(LensWaterController c, bool wasEnabled)>();
            foreach (var c in FindObjectsOfType<LensWaterController>())
            {
                if (c != null)
                {
                    savedLensWaterCtrls.Add((c, c.enabled));
                    c.enabled = false;
                }
            }
            var savedLensWaters = new List<(LensWater lw, bool wasEnabled)>();
            foreach (var lw in FindObjectsOfType<LensWater>())
            {
                if (lw != null)
                {
                    savedLensWaters.Add((lw, lw.enabled));
                    lw.startTime = -9999f;
                    lw.enabled = false;
                }
            }

            WaterscapeVolume waterscapeVol = FindObjectOfType<WaterscapeVolume>();
            bool prevFogEnabled = waterscapeVol != null && waterscapeVol.fogEnabled;
            bool prevRenderSettingsFog = RenderSettings.fog;

            if (MainCameraControl.main != null) MainCameraControl.main.enabled = false;
            if (uGUI.main != null && uGUI.main.hud != null) uGUI.main.hud.gameObject.SetActive(false);
            CustomSetHudSuppressed?.Invoke(true);

            // Detach camera temporarily to move freely in world space
            mainCam.transform.SetParent(null, true);
            mainCam.nearClipPlane = 0.05f;

            bool subTemporarilyMoved = false;
            bool? lastShotInterior = null;

            foreach (var s in shots)
            {
                if (_triggerConfig?.screenshot_files?.Length > 0 && Array.IndexOf(_triggerConfig.screenshot_files, s.file) < 0)
                    continue;
                // Restore submarine cleanly to sunlit level anchor after ar2x_closeup dipped near the seabed!
                if (subTemporarilyMoved && s.mode != "ar2x_closeup")
                {
                    if (subRb != null)
                    {
                        subRb.position = _lastSubSpawnPos;
                        subRb.rotation = _lastSubSpawnRot;
                    }
                    sub.transform.position = _lastSubSpawnPos;
                    sub.transform.rotation = _lastSubSpawnRot;
                    if (Player.main != null)
                    {
                        Player.main.SetPosition(sub.transform.TransformPoint(new Vector3(0f, 1.35f, 0f)));
                    }
                    Physics.SyncTransforms();
                    subTemporarilyMoved = false;
                    yield return new WaitForFixedUpdate();
                }

                // GI1-09: Set dramatic twilight (0.78) strictly for Shot 12 floodlights hero, then restore bright midday (0.45)!
                bool twilightSetForShot = false;
                if (s.file.StartsWith("12_", StringComparison.OrdinalIgnoreCase) && DayNightCycle.main != null)
                {
                    try { DayNightCycle.main.SetDayNightTime(0.78f); twilightSetForShot = true; } catch { }
                }

                // IT15-01 + GI1-14: Hide ALL MapRoomCamera pod housings AND any sub renderers within 0.85m of the lens strictly during 73/74/75 extcam POV shots!
                List<GameObject> hiddenCamPods = null;
                List<Renderer> hiddenNearLensRenderers = null;
                bool isExtCamShot = s.file.IndexOf("_extcam_", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isExtCamShot)
                {
                    hiddenCamPods = new List<GameObject>();
                    foreach (var tf in sub.GetComponentsInChildren<Transform>(true))
                    {
                        if (tf != null &&
                            (tf.name == "Vanilla_MapRoomCamera_Housing" || tf.name.IndexOf("MapRoomCamera_Pod", StringComparison.OrdinalIgnoreCase) >= 0) &&
                            tf.gameObject.activeSelf)
                        {
                            tf.gameObject.SetActive(false);
                            hiddenCamPods.Add(tf.gameObject);
                        }
                    }
                    hiddenNearLensRenderers = new List<Renderer>();
                    Vector3 camWorldPos = sub.transform.TransformPoint(s.localPos);
                    foreach (var r in sub.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null || !r.enabled) continue;
                        if (Vector3.Distance(r.bounds.center, camWorldPos) < 0.85f && r.bounds.size.magnitude < 1.8f)
                        {
                            r.enabled = false;
                            hiddenNearLensRenderers.Add(r);
                        }
                    }
                }

                bool isScreenOverlayUiShot = s.mode == "scanner_hud" || s.mode == "pilot_hud" || s.mode == "logistics_modal" || s.mode == "construction_hud";
                if (isScreenOverlayUiShot)
                {
                    // Un-suppress HUD BEFORE PrepareShotVisualState so ScreenSpaceOverlay uGUI canvases (Logistics Modal, Construction Card, Helm HUD, Scanner Pings) open & stay active!
                    CustomSetHudSuppressed?.Invoke(false);
                }

                // Prepare submarine visual state for this shot (sync + optional async multi-phase animation!)
                PrepareShotVisualState(sub, s.mode);
                if (CustomAsyncShotModePreparer != null && (s.mode == "prawn_drop" || s.mode == "prawn_approach" || s.mode == "ar2x_closeup" || s.mode == "scanner_hud"))
                {
                    yield return StartCoroutine(SafeRunCoroutine(CustomAsyncShotModePreparer(sub, s.mode), $"AsyncShotMode_{s.mode}"));
                    if (s.mode == "ar2x_closeup" || s.mode == "scanner_hud") subTemporarilyMoved = true;
                }

                // Compute live world coordinates from current submarine transform!
                Vector3 worldPos = sub.transform.TransformPoint(s.localPos);
                Vector3 worldLook = sub.transform.TransformPoint(s.localLook);

                // Place player inside or outside sub & explicitly force authentic dry-interior OR rich turquoise underwater fog!
                if (s.interior)
                {
                    PrepareInteriorDryCamera(sub, sub.transform.TransformPoint(BlenderToSubLocal(30f, 0f, 1.0f)));
                    foreach (var item in waterFogEffects) if (item.b != null) item.b.enabled = false;
                    foreach (var item in waterDropletEffects) if (item.b != null) item.b.enabled = false;
                    if (waterscapeVol != null) waterscapeVol.fogEnabled = false;
                    RenderSettings.fog = false;
                    if (Player.main != null) Player.main.SetDisplaySurfaceWater(false);
                }
                else
                {
                    // VIS6-01: Keep Player deeply submerged at submarine depth (never near surface Y=0!) so underwater volume stays 100% lush turquoise
                    PrepareExteriorUnderwaterCamera(sub, new Vector3(worldPos.x, Mathf.Min(worldPos.y, -26f), worldPos.z));
                    foreach (var item in waterFogEffects)
                    {
                        if (item.b == null) continue;
                        item.b.enabled = true;
                        if (item.b is WaterscapeVolumeOnCamera wvoc) wvoc.visible = true;
                    }
                    foreach (var item in waterDropletEffects) if (item.b != null) item.b.enabled = false;
                    foreach (var lw in savedLensWaters)
                    {
                        if (lw.lw != null) { lw.lw.startTime = -9999f; lw.lw.enabled = false; }
                    }
                    if (waterscapeVol != null) waterscapeVol.fogEnabled = true;
                    RenderSettings.fog = true;
                    if (Player.main != null) Player.main.SetDisplaySurfaceWater(false);
                }

                mainCam.transform.position = worldPos;
                mainCam.transform.LookAt(worldLook, sub.transform.up);
                mainCam.fieldOfView = s.fov;

                // Wait frames for lighting, AR Dome RenderTexture, animations, cavitation bubble wakes, and WaterscapeVolume
                if (s.mode == "pumpjets" || s.mode == "pumpjets_180" || s.mode == "fire_suppression")
                {
                    yield return new WaitForSeconds(0.40f);
                }
                else if (lastShotInterior == null || lastShotInterior.Value != s.interior)
                {
                    yield return null;
                    yield return null;
                    yield return null;
                }
                else
                {
                    yield return null;
                    yield return null;
                }
                // Re-lock deterministic mechanical showcase poses right before capture so Update() cannot drift vault/blast gates or KUKA doors during settle frames!
                if (s.mode == "vault_closed" || s.mode == "vault_open" || s.mode == "prawn_closed" || s.mode == "prawn_reseal" || s.mode == "prawn_docked" || s.mode == "logistics")
                {
                    PrepareShotVisualState(sub, s.mode);
                }
                lastShotInterior = s.interior;
                yield return new WaitForEndOfFrame();

                // Re-lock dry vs underwater camera fog state & kill LensWater right before Render() so nothing overrides it!
                foreach (var lw in savedLensWaters)
                {
                    if (lw.lw != null) { lw.lw.startTime = -9999f; lw.lw.enabled = false; }
                }
                if (s.interior)
                {
                    foreach (var item in waterFogEffects) if (item.b != null) item.b.enabled = false;
                    foreach (var item in waterDropletEffects) if (item.b != null) item.b.enabled = false;
                    if (waterscapeVol != null) waterscapeVol.fogEnabled = false;
                    RenderSettings.fog = false;
                }
                else
                {
                    foreach (var item in waterFogEffects)
                    {
                        if (item.b == null) continue;
                        item.b.enabled = true;
                        if (item.b is WaterscapeVolumeOnCamera wvoc) wvoc.visible = true;
                    }
                    foreach (var item in waterDropletEffects) if (item.b != null) item.b.enabled = false;
                    if (waterscapeVol != null) waterscapeVol.fogEnabled = true;
                    RenderSettings.fog = true;
                }

                // Re-lock camera transform right before Render() so nothing can nudge it
                mainCam.transform.position = worldPos;
                mainCam.transform.LookAt(worldLook, sub.transform.up);
                mainCam.fieldOfView = s.fov;

                // IA2-131 (#495): Attach crisp Alterra World-Space External Camera HUD overlay directly onto mainCam for Shots 73/74/75!
                AlfaSubMod.Core.AlfaExternalCameras extCamHud = null;
                if (isExtCamShot)
                {
                    extCamHud = sub.GetComponent<AlfaSubMod.Core.AlfaExternalCameras>();
                    if (extCamHud != null)
                    {
                        int camIdx = s.file.StartsWith("74_", StringComparison.OrdinalIgnoreCase) ? 0
                                   : (s.file.StartsWith("73_", StringComparison.OrdinalIgnoreCase) ? 1 : 2);
                        extCamHud.ShowScreenshotHudOverlay(mainCam, camIdx);
                    }
                }

                string fullPath = Path.Combine(outputDir, s.file);
                ScreenshotRecord rec;
                if (isScreenOverlayUiShot)
                {
                    // Shot 18 (Pilot Helm uGUI), Shot 100 (Scanner 3D Ocean Pings), Shot 101 (Smart Logistics uGUI Modal) & Shot 102 (Construction Progress uGUI):
                    CustomSetHudSuppressed?.Invoke(false);
                    mainCam.transform.position = worldPos;
                    mainCam.transform.LookAt(worldLook, sub.transform.up);
                    mainCam.fieldOfView = s.fov;
                    if (s.mode == "pilot_hud")
                    {
                        sub.GetComponent<AlfaSubMod.Modules.ARDomeCockpitController>()?.RenderLiveOceanPortalFrame();
                    }
                    else if (s.mode == "logistics_modal" || s.mode == "construction_hud")
                    {
                        PrepareShotVisualState(sub, s.mode);
                    }
                    yield return null;
                    mainCam.transform.position = worldPos;
                    mainCam.transform.LookAt(worldLook, sub.transform.up);
                    mainCam.fieldOfView = s.fov;
                    if (s.mode == "pilot_hud")
                    {
                        sub.GetComponent<AlfaSubMod.Modules.ARDomeCockpitController>()?.RenderLiveOceanPortalFrame();
                    }
                    yield return new WaitForEndOfFrame();
                    rec = CaptureBackbufferOrCameraToPng(mainCam, fullPath, 1920, 1080, s.note);
                    if (s.mode == "logistics_modal")
                    {
                        sub.GetComponent<AlfaSubMod.Modules.LogisticsArmSystem>()?.CloseUnifiedLogisticsUI();
                    }
                    else if (s.mode == "construction_hud")
                    {
                        sub.GetComponent<AlfaSubMod.Core.AlfaSubConstructionDirector>()?.SetShowcaseHudPreview(false);
                    }
                    CustomSetHudSuppressed?.Invoke(true);
                }
                else
                {
                    rec = CaptureCameraToPng(mainCam, fullPath, 1920, 1080, s.note);
                }
                if (extCamHud != null)
                {
                    extCamHud.HideScreenshotHudOverlay();
                }
                report?.screenshots.Add(rec);

                // Restore temporary per-shot hides & Shot 12 twilight strictly AFTER CaptureCameraToPng!
                if (hiddenNearLensRenderers != null)
                {
                    foreach (var r in hiddenNearLensRenderers)
                    {
                        if (r != null) r.enabled = true;
                    }
                }
                if (hiddenCamPods != null)
                {
                    foreach (var pod in hiddenCamPods)
                    {
                        if (pod != null) pod.SetActive(true);
                    }
                }
                if (twilightSetForShot && DayNightCycle.main != null)
                {
                    try { DayNightCycle.main.SetDayNightTime(0.45f); } catch { }
                }

                Log?.LogInfo($"[AlfaTestHarness] Captured {s.file}: ok={rec.captured}, bytes={rec.file_bytes}, localPos={s.localPos:F2}, localLook={s.localLook:F2}, fov={s.fov:F0}, interior={s.interior}");
            }

            yield return CaptureR3VisualReview(sub, mainCam, outputDir, report, waterFogEffects, waterscapeVol);

            if (report != null && _triggerConfig?.iteration >= 3 && Player.main != null)
            {
                // Sample in a stationary, occupied ship. Once camera teardown releases the player,
                // a falling player streams additional world cells and their materials.
                var interior = sub.GetComponent<AlfaSubMod.Core.AlfaInteriorController>();
                var occupiedPoint = new Vector3(0f, 1.42f, 19.6f);
                interior?.EnterSubmarine(Player.main, occupiedPoint);
                var anchor = sub.transform.TransformPoint(occupiedPoint);
                Vector3 hullPosition = sub.transform.position;
                Quaternion hullRotation = sub.transform.rotation;
                IEnumerator HoldStation(float seconds)
                {
                    // Keep streaming coordinates fixed while Unity continues simulating/rendering.
                    // The screenshot rig has already detached the main camera from the player.
                    float until = Time.realtimeSinceStartup + seconds;
                    do
                    {
                        if (subRb != null)
                        {
                            subRb.position = hullPosition;
                            subRb.rotation = hullRotation;
                        }
                        Player.main.SetPosition(anchor);
                        yield return null;
                    } while (Time.realtimeSinceStartup < until);
                    Player.main.SetPosition(anchor);
                    Physics.SyncTransforms();
                }
                yield return HoldStation(12f);
                var samples = new List<string>();
                Material[] previous = Resources.FindObjectsOfTypeAll<Material>();
                int initial = previous.Length;
                int stableSeconds = 0;
                Vector3 startPlayer = Player.main.transform.position;
                for (int sample = 0; sample < 24 && stableSeconds < 12; sample++)
                {
                    yield return HoldStation(3f);
                    Material[] current = Resources.FindObjectsOfTypeAll<Material>();
                    var ids = new HashSet<int>(previous.Where(m => m != null).Select(m => m.GetInstanceID()));
                    var created = current.Where(m => !ids.Contains(m.GetInstanceID())).ToArray();
                    stableSeconds = created.Length == 0 && current.Length == previous.Length ? stableSeconds + 3 : 0;
                    string names = string.Join(", ", created.GroupBy(m => m.name).OrderByDescending(g => g.Count())
                        .Take(10).Select(g => $"{g.Key} x{g.Count()}"));
                    samples.Add($"{(sample+1)*3}s: total={current.Length}, new={created.Length}, player={Player.main.transform.position:F2}, added={names}");
                    previous = current;
                }
                File.WriteAllLines(Path.Combine(outputDir, "r3_material_samples.txt"), samples);
                float travel = Vector3.Distance(startPlayer, Player.main.transform.position);
                AddCheck(report, "R3-MATERIALS", "Occupied stationary ship, stable material count and identities",
                    stableSeconds >= 12 && travel < 1f,
                    $"initial={initial}, final={previous.Length}, stationary window={stableSeconds}s, displacement={travel:F2}m; see r3_material_samples.txt");
            }
            // Reset Silent Running back to normal & restore all camera, water effect, player renderer, and rigidbody states
            PrepareShotVisualState(sub, "normal");

            foreach (var item in waterFogEffects)
            {
                if (item.b != null) item.b.enabled = true;
            }
            foreach (var item in waterDropletEffects)
            {
                if (item.b != null) item.b.enabled = item.wasEnabled;
            }
            if (waterscapeVol != null) waterscapeVol.fogEnabled = true;
            RenderSettings.fog = prevRenderSettingsFog;

            foreach (var pr in savedPlayerRenderers)
            {
                if (pr.r != null) pr.r.enabled = pr.wasEnabled;
            }

            mainCam.transform.SetParent(origParent, false);
            mainCam.transform.localPosition = origLocalPos;
            mainCam.transform.localRotation = origLocalRot;
            mainCam.fieldOfView = origFov;
            mainCam.nearClipPlane = origNear;

            foreach (var lw in savedLensWaters)
            {
                if (lw.lw != null) lw.lw.enabled = lw.wasEnabled;
            }
            foreach (var lwc in savedLensWaterCtrls)
            {
                if (lwc.c != null) lwc.c.enabled = lwc.wasEnabled;
            }
            if (MainCameraControl.main != null) MainCameraControl.main.enabled = prevCamCtrlEnabled;
            if (!IsApplicationQuitting && uGUI.main != null && uGUI.main.hud != null) uGUI.main.hud.gameObject.SetActive(prevHudActive);
            CustomSetHudSuppressed?.Invoke(false);
            if (subRb != null)
            {
                subRb.isKinematic = prevKinematic;
                subRb.interpolation = prevInterp;
            }

            // Leave Player cleanly outside the sub before test shutdown to prevent any SubRoot teardown SetActive warnings
            if (Player.main != null)
            {
                Player.main.SetCurrentSub(null, true);
                Player.main.SetPrecursorOutOfWater(false);
            }
        }

        /// <summary>
        /// Delegate that Plugin.cs can override to match asset-runtime-builder's exact coordinate convention.
        /// Default: Unity +Z = Forward (Bow at +30m, Stern at -30m), +Y = Up, +X = Starboard.
        /// </summary>
        public static Func<GameObject, float, float, float, Vector3> CustomCadToSubLocal;

        /// <summary>
        /// Delegate that Plugin.cs can override to toggle Silent Running, Floodlights, AR Dome, Pump-Jet gimbal, etc. for screenshots.
        /// </summary>
        public static Action<GameObject, string> CustomShotModePreparer;

        /// <summary>
        /// Optional async shot preparer for multi-phase animated sequences (e.g. Prawn Suit undock drop 10d & approach 10a).
        /// </summary>
        public static Func<GameObject, string, IEnumerator> CustomAsyncShotModePreparer;

        /// <summary>
        /// Delegate that Plugin.cs can override to put player cleanly inside the submarine's dry interior.
        /// </summary>
        public static Action<GameObject, Vector3> CustomInteriorEnterAction;

        public static Vector3 CadToSubLocal(GameObject sub, float cadX, float cadY, float cadZ)
        {
            if (CustomCadToSubLocal != null)
            {
                return CustomCadToSubLocal(sub, cadX, cadY, cadZ);
            }
            // Standard Unity Subnautica coordinate mapping:
            // CAD X in [0..60] (0=Bow, 60=Stern) -> local Z = 30f - cadX
            // CAD Y (Up) -> local Y = cadY
            // CAD Z (Starboard) -> local X = cadZ
            return new Vector3(cadZ, cadY, 30f - cadX);
        }

        private void PrepareShotVisualState(GameObject sub, string mode)
        {
            try
            {
                CustomShotModePreparer?.Invoke(sub, mode);
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] PrepareShotVisualState('{mode}') warning: {ex.Message}");
            }
        }

        private void PrepareInteriorDryCamera(GameObject sub, Vector3 insidePos)
        {
            try
            {
                if (CustomInteriorEnterAction != null)
                {
                    CustomInteriorEnterAction(sub, insidePos);
                }
                else if (Player.main != null)
                {
                    Player.main.SetPosition(insidePos);
                    var subRoot = sub.GetComponent<SubRoot>();
                    if (subRoot != null) Player.main.SetCurrentSub(subRoot, true);
                    Player.main.SetPrecursorOutOfWater(true);
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] PrepareInteriorDryCamera warning: {ex.Message}");
            }
        }

        private void PrepareExteriorUnderwaterCamera(GameObject sub, Vector3 outsidePos)
        {
            try
            {
                if (Player.main != null)
                {
                    Player.main.SetCurrentSub(null, true);
                    Player.main.SetPrecursorOutOfWater(false);
                    Player.main.SetPosition(outsidePos);
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] PrepareExteriorUnderwaterCamera warning: {ex.Message}");
            }
        }

        private ScreenshotRecord CaptureBackbufferOrCameraToPng(Camera cam, string filePath, int width, int height, string note)
        {
            try
            {
                Texture2D bb = ScreenCapture.CaptureScreenshotAsTexture();
                if (bb != null && bb.width >= 640 && bb.height >= 360)
                {
                    byte[] png = bb.EncodeToPNG();
                    int bw = bb.width;
                    int bh = bb.height;
                    Destroy(bb);
                    if (png != null && png.Length > 8192)
                    {
                        File.WriteAllBytes(filePath, png);
                        return new ScreenshotRecord
                        {
                            filename = Path.GetFileName(filePath),
                            path = filePath,
                            captured = true,
                            file_bytes = png.Length,
                            width = bw,
                            height = bh,
                            camera_note = note
                        };
                    }
                }
                else if (bb != null)
                {
                    Destroy(bb);
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[AlfaTestHarness] Backbuffer capture fallback for '{Path.GetFileName(filePath)}': {ex.Message}");
            }
            return CaptureCameraToPng(cam, filePath, width, height, note);
        }

        private ScreenshotRecord CaptureCameraToPng(Camera cam, string filePath, int width, int height, string note)
        {
            var rec = new ScreenshotRecord
            {
                filename = Path.GetFileName(filePath),
                path = filePath,
                width = width,
                height = height,
                camera_note = note,
                captured = false
            };

            RenderTexture rt = null;
            Texture2D tex = null;
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture prevTarget = cam.targetTexture;

            try
            {
                var rw = QualitySettings.activeColorSpace == ColorSpace.Linear
                    ? RenderTextureReadWrite.sRGB
                    : RenderTextureReadWrite.Default;

                rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, rw);
                rt.antiAliasing = 2;

                cam.targetTexture = rt;
                cam.Render();

                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGB24, false, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                tex.Apply(false, false);

                byte[] png = ImageConversion.EncodeToPNG(tex);
                File.WriteAllBytes(filePath, png);

                rec.captured = true;
                rec.file_bytes = png.Length;
            }
            catch (Exception ex)
            {
                Log?.LogError($"[AlfaTestHarness] CaptureCameraToPng failed for {filePath}: {ex}");
                rec.camera_note += $" | ERROR: {ex.Message}";
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tex != null) Destroy(tex);
            }

            return rec;
        }

        public static void AddCheck(InGameTestReport report, string id, string name, bool passed, string details, Dictionary<string, object> metrics = null)
        {
            if (report == null) return;
            report.features.Add(new FeatureCheckResult
            {
                id = id,
                name = name,
                passed = passed,
                details = details,
                metrics = metrics ?? new Dictionary<string, object>()
            });
            Log?.LogInfo($"[AlfaTestHarness] [{(passed ? "PASS" : "FAIL")}] {id} {name}: {details}");
        }

        private IEnumerator SafeRunCoroutine(IEnumerator routine, string label)
        {
            if (routine == null) yield break;
            while (true)
            {
                object current;
                try
                {
                    if (!routine.MoveNext()) break;
                    current = routine.Current;
                }
                catch (Exception ex)
                {
                    Log?.LogError($"[AlfaTestHarness] Exception inside {label}: {ex}");
                    _caughtExceptions.Add($"[{label}] {ex.GetType().Name}: {ex.Message}");
                    break;
                }
                yield return current;
            }
        }

        private void FinalizeAutoTestWithFailure(string reason)
        {
            string outDir = _triggerConfig?.output_dir ?? @"C:\gemini2\AlfaSubMod_Next\test_runs\iter_1";
            Directory.CreateDirectory(outDir);
            var report = new InGameTestReport
            {
                iteration = _triggerConfig?.iteration ?? 1,
                timestamp_utc = DateTime.UtcNow.ToString("o"),
                unity_version = Application.unityVersion,
                color_space = QualitySettings.activeColorSpace.ToString(),
                screen_resolution = $"{Screen.width}x{Screen.height}",
                caught_exceptions = new List<string>(_caughtExceptions)
            };
            AddCheck(report, "BOOT-00", "Auto-Enter Test World", false, reason);
            FinalizeReportAndOptionallyQuit(report, outDir, true);
        }

        private void FinalizeReportAndOptionallyQuit(InGameTestReport report, string outputDir, bool quitWhenFinished)
        {
            report.pass_count = report.features.Count(f => f.passed);
            report.fail_count = report.features.Count(f => !f.passed);
            report.overall_passed = report.fail_count == 0 && report.caught_exceptions.Count == 0;

            string resultPath = Path.Combine(outputDir, "test_result.json");
            string tmpPath = resultPath + ".tmp";

            try
            {
                string json = JsonConvert.SerializeObject(report, Formatting.Indented);
                File.WriteAllText(tmpPath, json);
                if (File.Exists(resultPath)) File.Delete(resultPath);
                File.Move(tmpPath, resultPath);
                Log?.LogInfo($"[AlfaTestHarness] Wrote test report to {resultPath} (PASS={report.pass_count}, FAIL={report.fail_count}, Exceptions={report.caught_exceptions.Count})");
            }
            catch (Exception ex)
            {
                Log?.LogError($"[AlfaTestHarness] Failed writing test_result.json: {ex}");
            }

            if (_autoTestActive)
            {
                try
                {
                    File.WriteAllText(Path.Combine(outputDir, "kinematic_warning_traces.json"),
                        JsonConvert.SerializeObject(_kinematicWarningTraces, Formatting.Indented));
                }
                catch (Exception ex) { Log?.LogWarning("[AlfaTestHarness] Could not save physics warning traces: " + ex.Message); }
                try
                {
                    if (File.Exists(TriggerFilePath))
                    {
                        File.Delete(TriggerFilePath);
                        Log?.LogInfo("[AlfaTestHarness] Deleted AUTO_TEST_TRIGGER.json.");
                    }
                }
                catch (Exception ex)
                {
                    Log?.LogWarning($"[AlfaTestHarness] Could not delete AUTO_TEST_TRIGGER.json: {ex.Message}");
                }
            }

            Log?.LogInfo("[AlfaTestHarness] AUTO_TEST_COMPLETE");

            if (quitWhenFinished && (_triggerConfig == null || !_triggerConfig.skip_quit))
            {
                Log?.LogInfo("[AlfaTestHarness] Calling Application.Quit() cleanly...");
                _exitDiagnosticsPath = Path.Combine(outputDir, "shutdown_activation_traces.json");
                Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.Full);
                Application.Quit();
            }
        }
    }

    /// <summary>
    /// Interactive developer console commands registered via Nautilus.
    /// </summary>
    public static class AlfaConsoleCommands
    {
        public static Action<GameObject> OnToggleSilentRunning;
        public static Action<GameObject> OnFireTorpedoes;

        [ConsoleCommand("spawnalfa")]
        public static string SpawnAlfa()
        {
            if (Player.main == null) return "Player not in world yet.";
            Vector3 pos = Player.main.transform.position + Player.main.transform.forward * 40f;
            pos.y = Mathf.Min(pos.y, -15f);
            Quaternion rot = Quaternion.LookRotation(Player.main.transform.forward, Vector3.up);
            var sub = InGameTestHarness.SpawnSubmarine(pos, rot);
            return sub != null
                ? $"Spawned Project 705 Alfa-Class Submarine at {pos:F1}."
                : "Failed to spawn Alfa Submarine. Check BepInEx log.";
        }

        [ConsoleCommand("alfainspect")]
        public static string AlfaInspect()
        {
            var ship = InGameTestHarness.ActiveSubmarine;
            if (ship == null && Player.main != null && Player.main.currentSub != null)
                ship = Player.main.currentSub.gameObject;
            return AlfaSurfaceInspection.Inspect(ship != null ? ship.transform : null, Camera.main);
        }

        [ConsoleCommand("alfateleport")]
        public static string AlfaTeleport(string zone = "bridge")
        {
            if (Player.main == null) return "Player not in world.";
            string z = (zone ?? "bridge").Trim().ToLowerInvariant();

            // World biome shortcuts
            if (z == "shallows") { InGameTestHarness.TeleportPlayer(new Vector3(-150f, -20f, -120f), Quaternion.identity, false); return "Teleported to Safe Shallows edge."; }
            if (z == "grassy") { InGameTestHarness.TeleportPlayer(new Vector3(-250f, -35f, -180f), Quaternion.identity, false); return "Teleported to Grassy Plateaus."; }
            if (z == "lostriver") { InGameTestHarness.TeleportPlayer(new Vector3(-700f, -720f, -350f), Quaternion.identity, false); return "Teleported to Lost River."; }
            if (z == "lava") { InGameTestHarness.TeleportPlayer(new Vector3(-250f, -1250f, 150f), Quaternion.identity, false); return "Teleported to Inactive Lava Zone."; }

            var sub = InGameTestHarness.ActiveSubmarine;
            if (sub == null) return "No active Alfa Submarine spawned. Run 'spawnalfa' first.";

            Vector3 cadPos;
            bool inside = true;
            switch (z)
            {
                case "bridge": cadPos = new Vector3(11.5f, 1.0f, 0f); break;
                case "upper": cadPos = new Vector3(26.0f, 1.0f, 0f); break;
                case "warehouse": cadPos = new Vector3(28.0f, -1.5f, 0f); break;
                case "torpedo": cadPos = new Vector3(15.0f, -1.5f, 0f); break;
                case "reactor": cadPos = new Vector3(45.0f, 0.5f, 0f); break;
                case "prawn": cadPos = new Vector3(51.5f, 0.5f, 0f); break;
                case "bow": cadPos = new Vector3(-8.0f, 1.0f, 0f); inside = false; break;
                case "stern": cadPos = new Vector3(68.0f, 1.0f, 0f); inside = false; break;
                case "outside": cadPos = new Vector3(25.0f, 8.0f, 22.0f); inside = false; break;
                default: return "Unknown zone. Try: bridge, upper, warehouse, torpedo, reactor, prawn, bow, stern, outside, shallows, grassy, lostriver, lava";
            }

            Vector3 worldPos = sub.transform.TransformPoint(InGameTestHarness.CadToSubLocal(sub, cadPos.x, cadPos.y, cadPos.z));
            if (inside && InGameTestHarness.CustomInteriorEnterAction != null)
            {
                InGameTestHarness.CustomInteriorEnterAction(sub, worldPos);
            }
            else
            {
                InGameTestHarness.TeleportPlayer(worldPos, sub.transform.rotation, inside);
            }
            return $"Teleported to Alfa Submarine zone '{z}' ({worldPos:F1}).";
        }

        [ConsoleCommand("alfatest")]
        public static string AlfaTest()
        {
            if (InGameTestHarness.Instance == null) return "Test harness not initialized.";
            string outDir = @"C:\gemini2\AlfaSubMod_Next\test_runs\manual_run";
            InGameTestHarness.Instance.StartCoroutine(InGameTestHarness.Instance.RunFullAutomatedTestSuite(0, outDir, false));
            return $"Started automated 18+5 test suite -> {outDir}";
        }

        [ConsoleCommand("alfacapture")]
        public static string AlfaCapture()
        {
            if (InGameTestHarness.Instance == null || InGameTestHarness.ActiveSubmarine == null)
                return "Spawn the Alfa Submarine first ('spawnalfa').";
            string outDir = @"C:\gemini2\AlfaSubMod_Next\test_runs\manual_capture";
            InGameTestHarness.Instance.StartCoroutine(InGameTestHarness.Instance.CaptureAll10Screenshots(InGameTestHarness.ActiveSubmarine, outDir, null));
            return $"Capturing 10 multi-camera screenshots -> {outDir}";
        }

        [ConsoleCommand("alfasilent")]
        public static string AlfaSilent()
        {
            if (InGameTestHarness.ActiveSubmarine == null) return "No active Alfa Submarine.";
            OnToggleSilentRunning?.Invoke(InGameTestHarness.ActiveSubmarine);
            return "Toggled Alfa Submarine Silent Running mode.";
        }

        [ConsoleCommand("alfafire")]
        public static string AlfaFire()
        {
            if (InGameTestHarness.ActiveSubmarine == null) return "No active Alfa Submarine.";
            OnFireTorpedoes?.Invoke(InGameTestHarness.ActiveSubmarine);
            return "Fired Alfa Submarine twin revolver torpedoes.";
        }
    }

    /// <summary>
    /// Harmony backup triggers ensuring automated test mode ALWAYS fires once StartScreen or
    /// uGUI_MainMenu loads, even if BepInEx's manager object was cleared during Single scene load.
    /// </summary>
    [HarmonyPatch(typeof(uGUI_MainMenu))]
    internal static class MainMenuAutoTestPatch
    {
        private static bool _updateTriggered;

        [HarmonyPatch(nameof(uGUI_MainMenu.Start))]
        [HarmonyPostfix]
        private static void OnMainMenuStart()
        {
            Plugin.Log?.LogInfo("[AlfaTestHarness] Harmony Postfix: uGUI_MainMenu.Start fired!");
            InGameTestHarness.EnsureAutoTestStarted("uGUI_MainMenu.Start");
        }

        [HarmonyPatch(nameof(uGUI_MainMenu.Update))]
        [HarmonyPostfix]
        private static void OnMainMenuUpdate()
        {
            if (_updateTriggered) return;
            _updateTriggered = true;
            Plugin.Log?.LogInfo("[AlfaTestHarness] Harmony Postfix: uGUI_MainMenu.Update first frame!");
            InGameTestHarness.EnsureAutoTestStarted("uGUI_MainMenu.Update");
        }
    }

    [HarmonyPatch(typeof(StartScreen), nameof(StartScreen.Start))]
    internal static class StartScreenAutoTestPatch
    {
        [HarmonyPostfix]
        private static void OnStartScreenStart()
        {
            InGameTestHarness.EnsureAutoTestStarted("StartScreen.Start");
        }
    }
}





