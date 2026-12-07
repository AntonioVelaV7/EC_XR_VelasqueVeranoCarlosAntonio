using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Turning;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Controls the player's top-left World Space Life/Oxygen HUD, dynamically drains
/// life/oxygen while inside the smoke-filled office with active fire, progressively
/// closes the player's eyes (fade-to-black blackout) when oxygen drops to <= 3%,
/// triggers the VR World Space GAME OVER panel in complete darkness at 0% oxygen,
/// and performs a full reset to initial spawn on retry.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class PlayerSmokeHealthHUD : MonoBehaviour
{
    [Header("Life / Oxygen Parameters")]
    [Tooltip("Maximum life/oxygen capacity (100%).")]
    [SerializeField]
    private float maxOxygen = 300f;

    [Tooltip("Current remaining life/oxygen.")]
    [SerializeField]
    private float currentOxygen = 300f;

    [Tooltip("Oxygen/life units lost per second at full smoke density.")]
    [SerializeField]
    private float baseDrainRate = 4.0f;

    [Tooltip("Oxygen/life units recovered per second when the player leaves the smoke-filled office.")]
    [SerializeField]
    private float outsideRecoveryRate = 4.0f;

    [Header("Fire Burn Damage (adds on top of smoke)")]
    [Tooltip("Life units lost per second while standing ON / INSIDE the flames (300 = full life, 18 = ~6%/s).")]
    [SerializeField]
    private float fireDirectBurnDrainRate = 18f;

    [Tooltip("Max life units lost per second when too close to the flames (scaled by proximity, ~3%/s at the edge of the flames).")]
    [SerializeField]
    private float fireProximityDrainRate = 10f;

    private float nextHeatWarningTime;

    /// <summary>Current burn intensity from nearby fires (0 = safe, 1 = inside full flames).</summary>
    public float CurrentFireBurnIntensity { get; private set; }

    /// <summary>True while the player is standing on / inside the flames.</summary>
    public bool IsStandingInFlames { get; private set; }

    [Header("Smoke Cough Audio (Every 25% Life Lost)")]
    [Tooltip("AudioSource on Main Camera playing the player's cough sound (non-looping).")]
    [SerializeField]
    private AudioSource coughAudioSource;

    [Tooltip("AudioClip for the male cough sound (Assets/Audio/TosHombre.wav).")]
    [SerializeField]
    private AudioClip coughAudioClip;

    [Tooltip("Volume of the cough sound when triggered at each 25% milestone.")]
    [Range(0.1f, 1f)]
    [SerializeField]
    private float coughVolume = 0.90f;

    [Tooltip("Normalized life/oxygen thresholds (75%, 50%, 25%) where the player coughs once.")]
    [SerializeField]
    private float[] coughThresholds = new float[] { 0.75f, 0.50f, 0.25f };

    [Header("Smoke Detector Alarm Audio ((Prb)SmokeDetector)")]
    [Tooltip("Reference to the ceiling SmokeDetectorAlarm component. Auto-detected if empty.")]
    [SerializeField]
    private SmokeDetectorAlarm smokeDetectorAlarm;

    [Tooltip("Volume control for the continuous smoke detector alarm (0 = silent, 0.22 = moderate default).")]
    [Range(0f, 1f)]
    [SerializeField]
    private float smokeAlarmVolume = 0.22f;

    [Tooltip("If true, mutes the smoke detector alarm.")]
    [SerializeField]
    private bool muteSmokeAlarm = false;

    [Header("Indoor Fire Blackout & Outdoor Daylight Separation")]
    [Tooltip("Main Directional Light (Rendering Layer 1) dimmed while the player is inside the dark smoke-filled office.")]
    [SerializeField]
    private Light directionalLight;

    [Tooltip("Dedicated Directional Sun Light (Rendering Layer 2) that keeps the exterior city in bright daytime permanently.")]
    [SerializeField]
    private Light outdoorDaylightSun;

    [Tooltip("Dedicated Sky Fill Directional Light (Rendering Layer 2) that illuminates shaded exterior building facades in daytime.")]
    [SerializeField]
    private Light outdoorDaylightSkyFill;

    [Tooltip("Root transform of the exterior city environment (Entorno_Ciudad_Exterior) isolated on Rendering Layer 2.")]
    [SerializeField]
    private Transform exteriorCityRoot;

    [Tooltip("Root transform of the indoor office environment (Entorno_Oficina) isolated on Rendering Layer 1.")]
    [SerializeField]
    private Transform indoorOfficeRoot;

    [Tooltip("Dim charcoal ambient color inside the power-outage office (dark enough for emergency atmosphere, bright enough to navigate).")]
    [SerializeField]
    private Color indoorDarkAmbientColor = new Color(0.20f, 0.19f, 0.22f, 1.0f);

    [Tooltip("Low skybox reflection intensity inside the dark office.")]
    [Range(0f, 1f)]
    [SerializeField]
    private float indoorReflectionIntensity = 0.25f;

    [Tooltip("Directional light intensity on Layer 1 (Office Interior) while inside the dark office.")]
    [Range(0f, 1f)]
    [SerializeField]
    private float indoorDirectionalLightIntensity = 0.24f;

    [Tooltip("Directional light intensity on Layer 1 (for player hands/props) when the player evacuates outside to the street.")]
    [Range(0.1f, 2f)]
    [SerializeField]
    private float outdoorDirectionalLightIntensity = 1.25f;

    [Tooltip("Permanent daytime sun intensity on Layer 2 (Entorno_Ciudad_Exterior).")]
    [Range(0.5f, 3f)]
    [SerializeField]
    private float exteriorSunIntensity = 1.45f;

    [Tooltip("Permanent daytime sky fill intensity on Layer 2 (Entorno_Ciudad_Exterior shaded facades).")]
    [Range(0.2f, 2f)]
    [SerializeField]
    private float exteriorSkyFillIntensity = 0.95f;

    [Header("Progressive Smoke Thinning & Residual Particles")]
    [Tooltip("Fraction of initial smoke emission rate that remains as scattered residual smoke after fires are extinguished (0.14 = 14%).")]
    [Range(0.05f, 0.40f)]
    [SerializeField]
    private float residualSmokeEmissionRatio = 0.14f;

    [Tooltip("Fraction of initial smoke particle opacity (alpha) that remains on scattered residual smoke after fires are extinguished.")]
    [Range(0.20f, 0.80f)]
    [SerializeField]
    private float residualSmokeOpacityRatio = 0.42f;

    [Tooltip("Speed at which smoke intensity progressively decreases as fires are sprayed and extinguished.")]
    [Range(0.15f, 2.0f)]
    [SerializeField]
    private float smokeThinningSpeed = 0.65f;

    [Header("Dying Eye-Close / Blackout Effect (<= 3% Oxygen)")]
    [Tooltip("Normalized oxygen threshold (0.03 = 3%) below which the player's eyes progressively close to black.")]
    [Range(0.01f, 0.20f)]
    [SerializeField]
    private float blackoutStartThreshold = 0.03f;

    [Tooltip("World Space Canvas covering the camera view for the closing-eyes blackout transition.")]
    [SerializeField]
    private Canvas blackoutCanvas;

    [Tooltip("Full-screen black Image that darkens the player's vision as oxygen approaches 0%.")]
    [SerializeField]
    private Image darknessVeilImage;

    [Tooltip("Top black eyelid RectTransform that descends toward the center of vision.")]
    [SerializeField]
    private RectTransform topEyelidRect;

    [Tooltip("Bottom black eyelid RectTransform that rises toward the center of vision.")]
    [SerializeField]
    private RectTransform bottomEyelidRect;

    [Header("Hazard & Environment References")]
    [Tooltip("Trigger BoxCollider defining the smoke-filled office interior.")]
    [SerializeField]
    private BoxCollider officeSmokeBounds;

    [Tooltip("Root transform containing all ambient office smoke ParticleSystems.")]
    [SerializeField]
    private Transform officeSmokeRoot;

    [Tooltip("Reference to the office fire hazard(s). Auto-detected if empty.")]
    [SerializeField]
    private ExtinguishableFire[] officeFires;

    [Tooltip("Reference to the fire extinguisher controller. Auto-detected if empty.")]
    [SerializeField]
    private ExtinguisherController extinguisher;

    [Tooltip("Reference to the player's XR Origin root transform. Auto-detected if empty.")]
    [SerializeField]
    private Transform xrOriginTransform;

    [Tooltip("Player camera used to check position inside the office and anchor the top-left HUD.")]
    [SerializeField]
    private Camera playerCamera;

    [Header("World Space Top-Left HUD References")]
    [Tooltip("World Space Canvas attached to Main Camera for the top-left life/oxygen bar.")]
    [SerializeField]
    private Canvas hudCanvas;

    [Tooltip("Outer border Image of the life/oxygen HUD.")]
    [SerializeField]
    private Image borderImage;

    [Tooltip("Filled UI Image representing remaining life/oxygen.")]
    [SerializeField]
    private Image oxygenFillImage;

    [Tooltip("TextMeshPro label showing life/oxygen percentage and state.")]
    [SerializeField]
    private TMP_Text oxygenStatusText;

    [Header("Top-Left Viewport Placement (World Space)")]
    [Tooltip("Distance in meters in front of the VR camera.")]
    [SerializeField]
    private float hudDistance = 0.85f;

    [Tooltip("Normalized viewport X (0 = left edge, 1 = right edge).")]
    [Range(0.01f, 0.5f)]
    [SerializeField]
    private float viewportX = 0.03f;

    [Tooltip("Normalized viewport Y (0 = bottom edge, 1 = top edge).")]
    [Range(0.5f, 0.99f)]
    [SerializeField]
    private float viewportY = 0.94f;

    [Header("Top-Right Evacuation Stopwatch / Cronómetro (World Space)")]
    [Tooltip("World Space Canvas attached to Main Camera for the top-right digital evacuation stopwatch.")]
    [SerializeField]
    private Canvas timerHudCanvas;

    [Tooltip("Normalized viewport X for the top-right stopwatch (0.975 = right edge).")]
    [Range(0.5f, 0.995f)]
    [SerializeField]
    private float timerViewportX = 0.975f;

    [Tooltip("Normalized viewport Y for the top-right stopwatch (0.96 = top edge).")]
    [Range(0.5f, 0.995f)]
    [SerializeField]
    private float timerViewportY = 0.96f;

    [Tooltip("Glowing digital amber-orange color for active 7-segment LED digits (matches 01:06.49 display).")]
    [SerializeField]
    private Color timerActiveSegmentColor = new Color(1.0f, 0.56f, 0.02f, 1.0f);

    [Tooltip("Faint ghost color for unlit 7-segment LED segments.")]
    [SerializeField]
    private Color timerInactiveSegmentColor = new Color(1.0f, 0.56f, 0.02f, 0.055f);

    [Tooltip("Optional TMP_Text storing the formatted MM:SS.cc stopwatch string.")]
    [SerializeField]
    private TMP_Text timerReadoutText;

    [Tooltip("Elapsed evacuation time in seconds since start or last retry.")]
    [SerializeField]
    private float elapsedEvacuationTime = 0f;

    [Tooltip("True while the evacuation stopwatch is actively counting up.")]
    [SerializeField]
    private bool isEvacuationTimerRunning = true;

    [Tooltip("True once the player has successfully evacuated outside the office, locking the final escape time.")]
    [SerializeField]
    private bool hasEvacuatedOutside = false;

    [Header("Game Over VR Panel References")]
    [Tooltip("World Space Canvas displayed in front of the player when oxygen reaches 0%.")]
    [SerializeField]
    private Canvas gameOverCanvas;

    [Tooltip("UI Button to retry/restart the experience.")]
    [SerializeField]
    private Button retryButton;

    [Tooltip("XRSimpleInteractable on the retry button for direct VR ray/poke activation.")]
    [SerializeField]
    private XRSimpleInteractable retryXrInteractable;

    [Tooltip("Distance in meters in front of the player camera where the Game Over / Victory panel appears.")]
    [SerializeField]
    private float gameOverPanelDistance = 1.10f;

    [Tooltip("If true, reloads the Unity scene via SceneManager after resetting XR simulator pose.")]
    [SerializeField]
    private bool reloadSceneOnRetry = false;

    [Header("Victory / Evacuation Goal VR Panel References")]
    [Tooltip("World Space Canvas displayed in front of the player when reaching the evacuation goal point (¡META!).")]
    [SerializeField]
    private Canvas victoryCanvas;

    [Tooltip("UI Button on the Victory panel to retry/restart the experience.")]
    [SerializeField]
    private Button victoryRetryButton;

    [Tooltip("XRSimpleInteractable on the Victory retry button for direct VR ray/poke activation.")]
    [SerializeField]
    private XRSimpleInteractable victoryRetryXrInteractable;

    [Tooltip("TMP_Text on the Victory panel displaying the final stopwatch evacuation time (MM:SS.cc).")]
    [SerializeField]
    private TMP_Text victoryTimeText;

    [Header("Intro Briefing VR Panels (2 Pages Before Game Start)")]
    [Tooltip("If true, shows the 2-page briefing guide before gameplay starts and after clicking Retry.")]
    [SerializeField]
    private bool showIntroOnStart = true;

    [Tooltip("World Space Canvas displaying the 2-page intro briefing in front of the player.")]
    [SerializeField]
    private Canvas introCanvas;

    [Tooltip("Root GameObject for Intro Page 1 (Mission & Debris guide).")]
    [SerializeField]
    private GameObject introPage1Root;

    [Tooltip("Root GameObject for Intro Page 2 (Voice System & Start Game).")]
    [SerializeField]
    private GameObject introPage2Root;

    [Tooltip("Next page arrow Button on Intro Page 1.")]
    [SerializeField]
    private Button introNextButton;

    [Tooltip("XRSimpleInteractable on Intro Page 1 Next arrow button.")]
    [SerializeField]
    private XRSimpleInteractable introNextXrInteractable;

    [Tooltip("Previous page arrow Button on Intro Page 2.")]
    [SerializeField]
    private Button introPrevButton;

    [Tooltip("XRSimpleInteractable on Intro Page 2 Previous arrow button.")]
    [SerializeField]
    private XRSimpleInteractable introPrevXrInteractable;

    [Tooltip("Start Game Button on Intro Page 2.")]
    [SerializeField]
    private Button introStartButton;

    [Tooltip("XRSimpleInteractable on Intro Page 2 Start Game button.")]
    [SerializeField]
    private XRSimpleInteractable introStartXrInteractable;

    [Tooltip("Distance in meters in front of the player camera where the Intro Briefing panel appears.")]
    [SerializeField]
    private float introPanelDistance = 1.05f;

    [Header("HUD Colors")]
    [SerializeField]
    private Color healthyColor = new Color(0.12f, 0.78f, 0.98f, 1.0f);

    [SerializeField]
    private Color cautionColor = new Color(1.0f, 0.65f, 0.08f, 1.0f);

    [SerializeField]
    private Color criticalColor = new Color(0.95f, 0.18f, 0.18f, 1.0f);

    [Header("Runtime State (Read Only)")]
    [SerializeField]
    private bool isPlayerInSmokeZone = true;

    [SerializeField]
    private float currentSmokeIntensity = 1.0f;

    [SerializeField]
    private bool isIntroActive = false;

    [SerializeField]
    private int currentIntroPageIndex = 0;

    [SerializeField]
    private bool isGameOver = false;

    [SerializeField]
    private bool isVictory = false;

    [SerializeField]
    private float currentBlackoutAmount = 0f;

    // Cached initial transform & XRDeviceSimulator states for exact spawn restoration
    private bool initialTransformsCached;
    private Vector3 initialPlayerPos = new Vector3(-3.50f, 0.00f, 2.80f);
    private Quaternion initialPlayerRot = Quaternion.Euler(0f, 180f, 0f);
    private Vector3 initialCameraOffsetLocalPos = Vector3.zero;
    private Quaternion initialCameraOffsetLocalRot = Quaternion.identity;
    private Vector3 initialCameraLocalPos = new Vector3(0f, 1.36144f, 0f);
    private Quaternion initialCameraLocalRot = Quaternion.identity;
    private Vector3 initialLeftCtrlLocalPos = new Vector3(-0.1f, 1.05f, 0.3f);
    private Quaternion initialLeftCtrlLocalRot = Quaternion.identity;
    private Vector3 initialRightCtrlLocalPos = new Vector3(0.1f, 1.05f, 0.3f);
    private Quaternion initialRightCtrlLocalRot = Quaternion.identity;
    private Vector3 initialExtinguisherPos = new Vector3(-4.798f, 1.031f, 3.828f);
    private Quaternion initialExtinguisherRot = Quaternion.Euler(270f, 180f, 0f);
    private float initialCharacterControllerHeight = 1.36144f;
    private XRCharacterControllerGuard ccGuard;
    private LocomotionProvider[] cachedMovementProviders;

    // XRDeviceSimulator reflection cache
    private Component xrSimulatorComp;
    private Component xrLifecycleComp;
    private FieldInfo hmdStateField;
    private FieldInfo leftCtrlStateField;
    private FieldInfo rightCtrlStateField;
    private FieldInfo leftHandStateField;
    private FieldInfo rightHandStateField;
    private FieldInfo centerEyeEulerField;
    private FieldInfo leftCtrlEulerField;
    private FieldInfo rightCtrlEulerField;
    private FieldInfo gripInputField;
    private FieldInfo triggerInputField;
    private FieldInfo primaryButtonInputField;
    private FieldInfo secondaryButtonInputField;
    private FieldInfo menuInputField;
    private FieldInfo primary2DAxisClickInputField;
    private FieldInfo secondary2DAxisClickInputField;
    private FieldInfo axis2DInputField;
    private FieldInfo restingHandAxis2DInputField;
    private FieldInfo manipulatedRestingHandAxis2DField;
    private FieldInfo kbXTranslateInputField;
    private FieldInfo kbYTranslateInputField;
    private FieldInfo kbZTranslateInputField;
    private MethodInfo applyHmdStateMethod;
    private MethodInfo applyCtrlStateMethod;
    private MethodInfo applyHandStateMethod;
    private object initialHmdState;
    private object initialLeftCtrlState;
    private object initialRightCtrlState;
    private object initialLeftHandState;
    private object initialRightHandState;
    private Vector3 initialCenterEyeEuler;
    private Vector3 initialLeftCtrlEuler;
    private Vector3 initialRightCtrlEuler;

    // Re-entrancy and duplicate-click guards for retry/restart and intro navigation
    private int lastRestartFrame = -1;
    private float lastRestartRealtime = -10f;
    private float lastIntroActionRealtime = -10f;
    private Coroutine postRestartCleanupCoroutine;

    // Runtime World Space HUD Toast Banner for Voice & Evacuation feedback
    private Canvas toastCanvas;
    private CanvasGroup toastCanvasGroup;
    private Image toastBorderImage;
    private Image toastBgImage;
    private TMP_Text toastMessageText;
    private float toastRemainingTime = 0f;
    private float toastTotalDuration = 3.0f;

    private readonly Dictionary<ParticleSystem, float> initialSmokeRates = new Dictionary<ParticleSystem, float>();
    private readonly Dictionary<ParticleSystem, float> initialSmokeSizes = new Dictionary<ParticleSystem, float>();
    private readonly Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient> initialSmokeColors = new Dictionary<ParticleSystem, ParticleSystem.MinMaxGradient>();
    private readonly Dictionary<ParticleSystem, float> smoothedEmitterRatios = new Dictionary<ParticleSystem, float>();
    private ParticleSystem.Particle[] liveParticleBuffer = new ParticleSystem.Particle[600];
    private ParticleSystem[] smokeParticleSystems;
    private bool smokeStoppedAfterExtinction;
    private bool[] coughThresholdTriggered;

    // 7-Segment LED digit cache: 6 digits (M1, M0, S1, S0, C1, C0) x 7 segments (A..G)
    private static readonly byte[] SevenSegmentDigitMasks = new byte[10]
    {
        0x3F, // 0: A B C D E F
        0x06, // 1: B C
        0x5B, // 2: A B D E G
        0x4F, // 3: A B C D G
        0x66, // 4: B C F G
        0x6D, // 5: A C D F G
        0x7D, // 6: A C D E F G
        0x07, // 7: A B C
        0x7F, // 8: A B C D E F G
        0x6F  // 9: A B C D F G
    };
    private Image[][] timerDigitSegments;
    private Image[] timerPunctuationImages;
    private int lastDisplayedCentiseconds = -1;
    private readonly int[] cachedTimerDigits = new int[6];
    private int lastDisplayedOxygenPct = -1;
    private int lastDisplayedOxygenState = -1;
    private bool referencesResolved = false;
    private RectTransform cachedHudCanvasRect;
    private RectTransform cachedTimerHudCanvasRect;
    private EmergencyExitDoor cachedEmergencyDoor;
    private Renderer[] cachedExteriorCityRenderers;
    private bool exteriorVisibilityInitialized = false;
    private bool lastExteriorVisibleState = true;

    public float MaxOxygen => maxOxygen;
    public float CurrentOxygen => currentOxygen;
    public float OxygenNormalized => maxOxygen > 0f ? Mathf.Clamp01(currentOxygen / maxOxygen) : 0f;
    public bool IsPlayerInSmokeZone => isPlayerInSmokeZone;
    public float CurrentSmokeIntensity => currentSmokeIntensity;
    /// <summary>Cough sound used by the player; survivors reuse it with a different pitch.</summary>
    public AudioClip CoughClip => coughAudioClip;

    public bool IsIntroActive => isIntroActive;
    public int CurrentIntroPageIndex => currentIntroPageIndex;
    public bool IsGameOver => isGameOver;
    public bool IsVictory => isVictory;
    public float CurrentBlackoutAmount => currentBlackoutAmount;
    public float ElapsedEvacuationTime => elapsedEvacuationTime;
    public bool IsEvacuationTimerRunning => isEvacuationTimerRunning;
    public bool HasEvacuatedOutside => hasEvacuatedOutside;
    public string FormattedEvacuationTime => FormatEvacuationTime(elapsedEvacuationTime);

    private void Awake()
    {
        EnsureReferences();
        if (Application.isPlaying)
        {
            InitializePlayModeState();
        }
        UpdateHudPlacement();
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();
        UpdateIndoorDarknessAndSmokeFog(false);
    }

    private void Start()
    {
        if (Application.isPlaying)
        {
            InitializePlayModeState();
            CacheInitialSpawnTransforms();
            UpdateHudPlacement();
            UpdateHudVisuals();
            UpdateEvacuationTimerVisuals(true);
            UpdateBlackoutEyesEffect();
            UpdateIndoorDarknessAndSmokeFog(true);
        }
    }

    private void InitializePlayModeState()
    {
        EnsureReferences();
        BindRetryEvents();
        lastRestartFrame = -1;
        lastRestartRealtime = -10f;
        lastIntroActionRealtime = -10f;
        initialTransformsCached = false;
        // Always discover all ExtinguishableFire instances in the scene at Play Mode start,
        // even if the Inspector's serialized officeFires array only listed a subset of fires.
        officeFires = Object.FindObjectsByType<ExtinguishableFire>(FindObjectsInactive.Include);
        currentOxygen = maxOxygen;
        isGameOver = false;
        isVictory = false;
        ResetEvacuationTimer();
        ResetCoughThresholds();
        SetGameOverPanelVisible(false);
        SetVictoryPanelVisible(false);
        CacheSmokeParticleBaselines();
        UpdateIndoorDarknessAndSmokeFog(true);

        if (showIntroOnStart && introCanvas != null)
        {
            ShowIntroBriefing(0);
        }
        else
        {
            isIntroActive = false;
            SetIntroBriefingVisible(false, 0);
            SetPlayerMovementProvidersEnabled(true);
        }
    }

    private void OnEnable()
    {
        EnsureReferences();
        BindRetryEvents();
        UpdateHudPlacement();
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();
        UpdateIndoorDarknessAndSmokeFog(false);
    }

    private void OnDisable()
    {
        UnbindRetryEvents();
        SetPlayerMovementProvidersEnabled(true);
        SetExteriorCityVisible(true, true);
        if (outdoorDaylightSun != null) outdoorDaylightSun.enabled = true;
        if (outdoorDaylightSkyFill != null) outdoorDaylightSkyFill.enabled = true;
    }

    private void OnValidate()
    {
        smokeAlarmVolume = Mathf.Clamp01(smokeAlarmVolume);
        if (smokeDetectorAlarm != null)
        {
            smokeDetectorAlarm.AlarmVolume = smokeAlarmVolume;
            smokeDetectorAlarm.MuteAlarm = muteSmokeAlarm;
        }
    }

    private void BindRetryEvents()
    {
        if (retryButton != null)
        {
            retryButton.onClick.RemoveListener(OnRetryUiButtonClicked);
            if (retryButton.onClick.GetPersistentEventCount() == 0)
            {
                retryButton.onClick.AddListener(OnRetryUiButtonClicked);
            }
        }

        if (retryXrInteractable != null)
        {
            retryXrInteractable.selectEntered.RemoveListener(OnRetryXrSelected);
            retryXrInteractable.selectEntered.AddListener(OnRetryXrSelected);
            retryXrInteractable.activated.RemoveListener(OnRetryXrActivated);
        }

        if (victoryRetryButton != null)
        {
            victoryRetryButton.onClick.RemoveListener(OnRetryUiButtonClicked);
            if (victoryRetryButton.onClick.GetPersistentEventCount() == 0)
            {
                victoryRetryButton.onClick.AddListener(OnRetryUiButtonClicked);
            }
        }

        if (victoryRetryXrInteractable != null)
        {
            victoryRetryXrInteractable.selectEntered.RemoveListener(OnRetryXrSelected);
            victoryRetryXrInteractable.selectEntered.AddListener(OnRetryXrSelected);
            victoryRetryXrInteractable.activated.RemoveListener(OnRetryXrActivated);
        }

        if (introNextButton != null)
        {
            introNextButton.onClick.RemoveListener(OnIntroNextPageClicked);
            if (introNextButton.onClick.GetPersistentEventCount() == 0)
            {
                introNextButton.onClick.AddListener(OnIntroNextPageClicked);
            }
        }

        if (introNextXrInteractable != null)
        {
            introNextXrInteractable.selectEntered.RemoveListener(OnIntroNextXrSelected);
            introNextXrInteractable.selectEntered.AddListener(OnIntroNextXrSelected);
        }

        if (introPrevButton != null)
        {
            introPrevButton.onClick.RemoveListener(OnIntroPrevPageClicked);
            if (introPrevButton.onClick.GetPersistentEventCount() == 0)
            {
                introPrevButton.onClick.AddListener(OnIntroPrevPageClicked);
            }
        }

        if (introPrevXrInteractable != null)
        {
            introPrevXrInteractable.selectEntered.RemoveListener(OnIntroPrevXrSelected);
            introPrevXrInteractable.selectEntered.AddListener(OnIntroPrevXrSelected);
        }

        if (introStartButton != null)
        {
            introStartButton.onClick.RemoveListener(OnIntroStartGameClicked);
            if (introStartButton.onClick.GetPersistentEventCount() == 0)
            {
                introStartButton.onClick.AddListener(OnIntroStartGameClicked);
            }
        }

        if (introStartXrInteractable != null)
        {
            introStartXrInteractable.selectEntered.RemoveListener(OnIntroStartXrSelected);
            introStartXrInteractable.selectEntered.AddListener(OnIntroStartXrSelected);
        }
    }

    private void UnbindRetryEvents()
    {
        if (retryButton != null)
        {
            retryButton.onClick.RemoveListener(OnRetryUiButtonClicked);
        }

        if (retryXrInteractable != null)
        {
            retryXrInteractable.selectEntered.RemoveListener(OnRetryXrSelected);
            retryXrInteractable.activated.RemoveListener(OnRetryXrActivated);
        }

        if (victoryRetryButton != null)
        {
            victoryRetryButton.onClick.RemoveListener(OnRetryUiButtonClicked);
        }

        if (victoryRetryXrInteractable != null)
        {
            victoryRetryXrInteractable.selectEntered.RemoveListener(OnRetryXrSelected);
            victoryRetryXrInteractable.activated.RemoveListener(OnRetryXrActivated);
        }

        if (introNextButton != null)
        {
            introNextButton.onClick.RemoveListener(OnIntroNextPageClicked);
        }

        if (introNextXrInteractable != null)
        {
            introNextXrInteractable.selectEntered.RemoveListener(OnIntroNextXrSelected);
        }

        if (introPrevButton != null)
        {
            introPrevButton.onClick.RemoveListener(OnIntroPrevPageClicked);
        }

        if (introPrevXrInteractable != null)
        {
            introPrevXrInteractable.selectEntered.RemoveListener(OnIntroPrevXrSelected);
        }

        if (introStartButton != null)
        {
            introStartButton.onClick.RemoveListener(OnIntroStartGameClicked);
        }

        if (introStartXrInteractable != null)
        {
            introStartXrInteractable.selectEntered.RemoveListener(OnIntroStartXrSelected);
        }
    }

    public void OnIntroNextPageClicked()
    {
        if (!isIntroActive || currentIntroPageIndex != 0)
        {
            return;
        }

        if (Application.isPlaying && (Time.unscaledTime - lastIntroActionRealtime) < 0.22f)
        {
            return;
        }

        lastIntroActionRealtime = Time.unscaledTime;
        ForceReleaseAllXRAndUIInteractions();
        ClearXRSimulatorHeldButtons();
        SetIntroBriefingVisible(true, 1);
    }

    private void OnIntroNextXrSelected(SelectEnterEventArgs args)
    {
        if (!isIntroActive || currentIntroPageIndex != 0)
        {
            if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
            {
                args.manager.SelectCancel(args.interactorObject, args.interactableObject);
            }
            return;
        }

        OnIntroNextPageClicked();
    }

    public void OnIntroPrevPageClicked()
    {
        if (!isIntroActive || currentIntroPageIndex != 1)
        {
            return;
        }

        if (Application.isPlaying && (Time.unscaledTime - lastIntroActionRealtime) < 0.22f)
        {
            return;
        }

        lastIntroActionRealtime = Time.unscaledTime;
        ForceReleaseAllXRAndUIInteractions();
        ClearXRSimulatorHeldButtons();
        SetIntroBriefingVisible(true, 0);
    }

    private void OnIntroPrevXrSelected(SelectEnterEventArgs args)
    {
        if (!isIntroActive || currentIntroPageIndex != 1)
        {
            if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
            {
                args.manager.SelectCancel(args.interactorObject, args.interactableObject);
            }
            return;
        }

        OnIntroPrevPageClicked();
    }

    public void OnIntroStartGameClicked()
    {
        if (!isIntroActive)
        {
            return;
        }

        if (Application.isPlaying && (Time.unscaledTime - lastIntroActionRealtime) < 0.22f)
        {
            return;
        }

        StartGameFromIntro();
    }

    private void OnIntroStartXrSelected(SelectEnterEventArgs args)
    {
        if (!isIntroActive)
        {
            if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
            {
                args.manager.SelectCancel(args.interactorObject, args.interactableObject);
            }
            return;
        }

        OnIntroStartGameClicked();
    }

    /// <summary>
    /// Closes the intro briefing panels, releases all XR/UI selections cleanly,
    /// keeps oxygen at 100%, starts the evacuation stopwatch from 00:00.00, and begins gameplay.
    /// </summary>
    [ContextMenu("Start Game From Intro")]
    public void StartGameFromIntro()
    {
        lastIntroActionRealtime = Time.unscaledTime;
        ForceReleaseAllXRAndUIInteractions();
        ClearXRSimulatorHeldButtons();
        SetIntroBriefingVisible(false, 0);

        isIntroActive = false;
        SetPlayerMovementProvidersEnabled(true);
        if (ccGuard != null)
        {
            ccGuard.EnsureSafeCharacterControllerParameters();
            ccGuard.ClearPendingBodyTransformations();
        }
        currentOxygen = maxOxygen;
        isPlayerInSmokeZone = CheckPlayerInsideOfficeSmoke();
        ResetEvacuationTimer();
        ResetCoughThresholds();

        // Guarantee the extinguisher and emergency exit door begin at their exact initial resting states when starting gameplay
        CacheInitialSpawnTransforms();
        if (extinguisher != null)
        {
            extinguisher.ResetToPose(initialExtinguisherPos, initialExtinguisherRot);
        }
        EmergencyExitDoor.ResetAllDoors();
        SurvivorRoomDoor.ResetAllDoors();
        Physics.SyncTransforms();

        if (smokeDetectorAlarm != null)
        {
            smokeDetectorAlarm.RestartAlarm();
        }

        UpdateHudPlacement();
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();
        UpdateIndoorDarknessAndSmokeFog(true);

        if (Application.isPlaying && isActiveAndEnabled)
        {
            if (postRestartCleanupCoroutine != null)
            {
                StopCoroutine(postRestartCleanupCoroutine);
            }
            postRestartCleanupCoroutine = StartCoroutine(PostRestartInteractionCleanupCoroutine());
        }

        Debug.Log("[PlayerSmokeHealthHUD] ¡Juego iniciado desde los paneles de guía! Oxígeno al 100% y cronómetro en marcha.");
    }

    /// <summary>
    /// Displays the 2-page intro briefing panel in front of the player while freezing
    /// oxygen at 100% and pausing the evacuation stopwatch at 00:00.00.
    /// </summary>
    public void ShowIntroBriefing(int pageIndex = 0)
    {
        EnsureReferences();
        isIntroActive = true;
        SetPlayerMovementProvidersEnabled(false);
        if (ccGuard != null)
        {
            ccGuard.ClearPendingBodyTransformations();
        }
        currentOxygen = maxOxygen;
        isEvacuationTimerRunning = false;
        lastIntroActionRealtime = Time.unscaledTime;

        SetIntroBriefingVisible(true, pageIndex);
        PositionIntroPanelInFrontOfCamera(true);
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();
    }

    public void OnRetryUiButtonClicked()
    {
        if (!isGameOver && !isVictory)
        {
            return;
        }

        RestartGame();
    }

    private void OnRetryXrSelected(SelectEnterEventArgs args)
    {
        if (!isGameOver && !isVictory)
        {
            if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
            {
                args.manager.SelectCancel(args.interactorObject, args.interactableObject);
            }
            return;
        }

        RestartGame();
    }

    private void OnRetryXrActivated(ActivateEventArgs args)
    {
        // Intentionally unused: retry buttons must never re-trigger on Activate while selected.
    }

    private void CacheInitialSpawnTransforms()
    {
        if (initialTransformsCached)
        {
            return;
        }

        if (xrOriginTransform != null)
        {
            initialPlayerPos = xrOriginTransform.position;
            initialPlayerRot = xrOriginTransform.rotation;

            ccGuard = xrOriginTransform.GetComponent<XRCharacterControllerGuard>();
            if (ccGuard == null && Application.isPlaying)
            {
                ccGuard = xrOriginTransform.gameObject.AddComponent<XRCharacterControllerGuard>();
            }

            CharacterController cc = xrOriginTransform.GetComponent<CharacterController>();
            if (cc != null)
            {
                initialCharacterControllerHeight = cc.height > 0.6f ? cc.height : 1.36144f;
            }

            CacheMovementProviders();

            Transform camOffset = xrOriginTransform.Find("Camera Offset");
            if (camOffset != null)
            {
                initialCameraOffsetLocalPos = camOffset.localPosition;
                initialCameraOffsetLocalRot = camOffset.localRotation;

                Transform leftCtrl = camOffset.Find("Left Controller");
                if (leftCtrl != null)
                {
                    initialLeftCtrlLocalPos = leftCtrl.localPosition;
                    initialLeftCtrlLocalRot = leftCtrl.localRotation;
                }

                Transform rightCtrl = camOffset.Find("Right Controller");
                if (rightCtrl != null)
                {
                    initialRightCtrlLocalPos = rightCtrl.localPosition;
                    initialRightCtrlLocalRot = rightCtrl.localRotation;
                }
            }
        }

        if (playerCamera != null)
        {
            initialCameraLocalPos = playerCamera.transform.localPosition;
            initialCameraLocalRot = playerCamera.transform.localRotation;
        }

        // Protect against OpenXR Floor tracking zeroing Camera Offset before simulator applies eye height
        if ((initialCameraOffsetLocalPos.y + initialCameraLocalPos.y) < 0.35f)
        {
            initialCameraOffsetLocalPos.y = 1.36144f;
        }

        if (extinguisher != null)
        {
            initialExtinguisherPos = extinguisher.transform.position;
            initialExtinguisherRot = extinguisher.transform.rotation;
        }

        GameObject simObj = GameObject.Find("XR Device Simulator");
        if (simObj != null)
        {
            xrSimulatorComp = simObj.GetComponent("XRDeviceSimulator");
            xrLifecycleComp = simObj.GetComponent("SimulatedDeviceLifecycleManager");

            if (xrSimulatorComp != null)
            {
                System.Type simType = xrSimulatorComp.GetType();
                BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

                hmdStateField = simType.GetField("m_HMDState", flags);
                leftCtrlStateField = simType.GetField("m_LeftControllerState", flags);
                rightCtrlStateField = simType.GetField("m_RightControllerState", flags);
                leftHandStateField = simType.GetField("m_LeftHandState", flags);
                rightHandStateField = simType.GetField("m_RightHandState", flags);
                centerEyeEulerField = simType.GetField("m_CenterEyeEuler", flags);
                leftCtrlEulerField = simType.GetField("m_LeftControllerEuler", flags);
                rightCtrlEulerField = simType.GetField("m_RightControllerEuler", flags);
                gripInputField = simType.GetField("m_GripInput", flags);
                triggerInputField = simType.GetField("m_TriggerInput", flags);
                primaryButtonInputField = simType.GetField("m_PrimaryButtonInput", flags);
                secondaryButtonInputField = simType.GetField("m_SecondaryButtonInput", flags);
                menuInputField = simType.GetField("m_MenuInput", flags);
                primary2DAxisClickInputField = simType.GetField("m_Primary2DAxisClickInput", flags);
                secondary2DAxisClickInputField = simType.GetField("m_Secondary2DAxisClickInput", flags);
                axis2DInputField = simType.GetField("m_Axis2DInput", flags);
                restingHandAxis2DInputField = simType.GetField("m_RestingHandAxis2DInput", flags);
                manipulatedRestingHandAxis2DField = simType.GetField("m_ManipulatedRestingHandAxis2D", flags);
                kbXTranslateInputField = simType.GetField("m_KeyboardXTranslateInput", flags);
                kbYTranslateInputField = simType.GetField("m_KeyboardYTranslateInput", flags);
                kbZTranslateInputField = simType.GetField("m_KeyboardZTranslateInput", flags);

                if (hmdStateField != null) initialHmdState = hmdStateField.GetValue(xrSimulatorComp);
                if (leftCtrlStateField != null) initialLeftCtrlState = leftCtrlStateField.GetValue(xrSimulatorComp);
                if (rightCtrlStateField != null) initialRightCtrlState = rightCtrlStateField.GetValue(xrSimulatorComp);
                if (leftHandStateField != null) initialLeftHandState = leftHandStateField.GetValue(xrSimulatorComp);
                if (rightHandStateField != null) initialRightHandState = rightHandStateField.GetValue(xrSimulatorComp);
                if (centerEyeEulerField != null) initialCenterEyeEuler = (Vector3)centerEyeEulerField.GetValue(xrSimulatorComp);
                if (leftCtrlEulerField != null) initialLeftCtrlEuler = (Vector3)leftCtrlEulerField.GetValue(xrSimulatorComp);
                if (rightCtrlEulerField != null) initialRightCtrlEuler = (Vector3)rightCtrlEulerField.GetValue(xrSimulatorComp);
            }

            if (xrLifecycleComp != null)
            {
                System.Type lcType = xrLifecycleComp.GetType();
                BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                applyHmdStateMethod = lcType.GetMethod("ApplyHMDState", flags);
                applyCtrlStateMethod = lcType.GetMethod("ApplyControllerState", flags);
                applyHandStateMethod = lcType.GetMethod("ApplyHandState", flags);
            }
        }

        initialTransformsCached = true;
    }

    private void CacheMovementProviders()
    {
        if (xrOriginTransform == null || (cachedMovementProviders != null && cachedMovementProviders.Length > 0))
        {
            return;
        }

        LocomotionProvider[] allProviders = xrOriginTransform.GetComponentsInChildren<LocomotionProvider>(false);
        List<LocomotionProvider> moveList = new List<LocomotionProvider>();
        for (int i = 0; i < allProviders.Length; i++)
        {
            LocomotionProvider p = allProviders[i];
            if (p == null || !p.gameObject.activeInHierarchy)
            {
                continue;
            }

            // Keep Turn and Gravity untouched; only gate positional locomotion (DynamicMove, Teleportation, Climb)
            if (p is ContinuousTurnProvider || p is SnapTurnProvider || p.GetType().Name.Contains("Gravity"))
            {
                continue;
            }

            moveList.Add(p);
        }

        cachedMovementProviders = moveList.ToArray();
    }

    private void SetPlayerMovementProvidersEnabled(bool enableMovement)
    {
        if (!Application.isPlaying)
        {
            return;
        }

        CacheMovementProviders();
        if (cachedMovementProviders == null)
        {
            return;
        }

        for (int i = 0; i < cachedMovementProviders.Length; i++)
        {
            if (cachedMovementProviders[i] != null)
            {
                cachedMovementProviders[i].enabled = enableMovement;
            }
        }
    }

    private void ClearXRSimulatorHeldButtons()
    {
        if (xrSimulatorComp == null)
        {
            return;
        }

        if (gripInputField != null) gripInputField.SetValue(xrSimulatorComp, false);
        if (triggerInputField != null) triggerInputField.SetValue(xrSimulatorComp, false);
        if (primaryButtonInputField != null) primaryButtonInputField.SetValue(xrSimulatorComp, false);
        if (secondaryButtonInputField != null) secondaryButtonInputField.SetValue(xrSimulatorComp, false);
        if (menuInputField != null) menuInputField.SetValue(xrSimulatorComp, false);
        if (primary2DAxisClickInputField != null) primary2DAxisClickInputField.SetValue(xrSimulatorComp, false);
        if (secondary2DAxisClickInputField != null) secondary2DAxisClickInputField.SetValue(xrSimulatorComp, false);

        if (axis2DInputField != null) axis2DInputField.SetValue(xrSimulatorComp, Vector2.zero);
        if (restingHandAxis2DInputField != null) restingHandAxis2DInputField.SetValue(xrSimulatorComp, Vector2.zero);
        if (manipulatedRestingHandAxis2DField != null) manipulatedRestingHandAxis2DField.SetValue(xrSimulatorComp, false);

        if (kbXTranslateInputField != null) kbXTranslateInputField.SetValue(xrSimulatorComp, 0f);
        if (kbYTranslateInputField != null) kbYTranslateInputField.SetValue(xrSimulatorComp, 0f);
        if (kbZTranslateInputField != null) kbZTranslateInputField.SetValue(xrSimulatorComp, 0f);

        // Also zero out any stuck thumbstick axes or buttons in the live simulated controller structs
        if (leftCtrlStateField != null && rightCtrlStateField != null)
        {
            object curLeft = leftCtrlStateField.GetValue(xrSimulatorComp);
            object curRight = rightCtrlStateField.GetValue(xrSimulatorComp);
            if (curLeft is XRSimulatedControllerState ls && curRight is XRSimulatedControllerState rs)
            {
                ls.primary2DAxis = Vector2.zero;
                ls.secondary2DAxis = Vector2.zero;
                ls.buttons = 0;
                ls.trigger = 0f;
                ls.grip = 0f;

                rs.primary2DAxis = Vector2.zero;
                rs.secondary2DAxis = Vector2.zero;
                rs.buttons = 0;
                rs.trigger = 0f;
                rs.grip = 0f;

                leftCtrlStateField.SetValue(xrSimulatorComp, ls);
                rightCtrlStateField.SetValue(xrSimulatorComp, rs);

                if (xrLifecycleComp != null && applyCtrlStateMethod != null)
                {
                    applyCtrlStateMethod.Invoke(xrLifecycleComp, new object[] { ls, rs });
                }
            }
        }
    }

    private void ResetXRSimulatorAndPlayerToSpawn()
    {
        if (xrSimulatorComp != null)
        {
            // Clear all held simulated buttons, thumbstick 2D axes, and keyboard translation inputs
            ClearXRSimulatorHeldButtons();

            object hmdToApply = initialHmdState;
            if (hmdToApply is XRSimulatedHMDState hmdStruct)
            {
                // Workaround for TrackedPoseDriver bug (XRDeviceSimulator.cs:2118): exact Vector3.zero
                // triggers Canceled instead of Performed and fails to update Main Camera localPosition.
                if (hmdStruct.centerEyePosition.sqrMagnitude < 1e-12f)
                {
                    hmdStruct.centerEyePosition = new Vector3(1e-5f, 1e-5f, 1e-5f);
                }
                hmdStruct.devicePosition = hmdStruct.centerEyePosition;
                hmdToApply = hmdStruct;
            }

            object leftToApply = initialLeftCtrlState;
            if (leftToApply is XRSimulatedControllerState leftStruct)
            {
                leftStruct.primary2DAxis = Vector2.zero;
                leftStruct.secondary2DAxis = Vector2.zero;
                leftStruct.buttons = 0;
                leftStruct.trigger = 0f;
                leftStruct.grip = 0f;
                leftToApply = leftStruct;
            }

            object rightToApply = initialRightCtrlState;
            if (rightToApply is XRSimulatedControllerState rightStruct)
            {
                rightStruct.primary2DAxis = Vector2.zero;
                rightStruct.secondary2DAxis = Vector2.zero;
                rightStruct.buttons = 0;
                rightStruct.trigger = 0f;
                rightStruct.grip = 0f;
                rightToApply = rightStruct;
            }

            if (hmdStateField != null && hmdToApply != null)
                hmdStateField.SetValue(xrSimulatorComp, hmdToApply);
            if (leftCtrlStateField != null && leftToApply != null)
                leftCtrlStateField.SetValue(xrSimulatorComp, leftToApply);
            if (rightCtrlStateField != null && rightToApply != null)
                rightCtrlStateField.SetValue(xrSimulatorComp, rightToApply);
            if (leftHandStateField != null && initialLeftHandState != null)
                leftHandStateField.SetValue(xrSimulatorComp, initialLeftHandState);
            if (rightHandStateField != null && initialRightHandState != null)
                rightHandStateField.SetValue(xrSimulatorComp, initialRightHandState);

            if (centerEyeEulerField != null)
                centerEyeEulerField.SetValue(xrSimulatorComp, initialCenterEyeEuler);
            if (leftCtrlEulerField != null)
                leftCtrlEulerField.SetValue(xrSimulatorComp, initialLeftCtrlEuler);
            if (rightCtrlEulerField != null)
                rightCtrlEulerField.SetValue(xrSimulatorComp, initialRightCtrlEuler);

            if (xrLifecycleComp != null)
            {
                if (applyHandStateMethod != null && initialLeftHandState != null && initialRightHandState != null)
                {
                    applyHandStateMethod.Invoke(xrLifecycleComp, new object[] { initialLeftHandState, initialRightHandState });
                }
                if (applyHmdStateMethod != null && hmdToApply != null)
                {
                    applyHmdStateMethod.Invoke(xrLifecycleComp, new object[] { hmdToApply });
                }
                if (applyCtrlStateMethod != null && leftToApply != null && rightToApply != null)
                {
                    applyCtrlStateMethod.Invoke(xrLifecycleComp, new object[] { leftToApply, rightToApply });
                }
            }
        }

        if (xrOriginTransform != null)
        {
            if (ccGuard == null)
            {
                ccGuard = xrOriginTransform.GetComponent<XRCharacterControllerGuard>();
                if (ccGuard == null && Application.isPlaying)
                {
                    ccGuard = xrOriginTransform.gameObject.AddComponent<XRCharacterControllerGuard>();
                }
            }

            if (ccGuard != null)
            {
                ccGuard.ClearPendingBodyTransformations();
            }

            CharacterController cc = xrOriginTransform.GetComponent<CharacterController>();
            if (cc != null)
            {
                cc.enabled = false;
            }

            xrOriginTransform.SetPositionAndRotation(initialPlayerPos, initialPlayerRot);

            Transform camOffset = xrOriginTransform.Find("Camera Offset");
            if (camOffset != null)
            {
                camOffset.localPosition = initialCameraOffsetLocalPos;
                camOffset.localRotation = initialCameraOffsetLocalRot;

                Transform leftCtrl = camOffset.Find("Left Controller");
                if (leftCtrl != null)
                {
                    leftCtrl.localPosition = initialLeftCtrlLocalPos;
                    leftCtrl.localRotation = initialLeftCtrlLocalRot;
                }

                Transform rightCtrl = camOffset.Find("Right Controller");
                if (rightCtrl != null)
                {
                    rightCtrl.localPosition = initialRightCtrlLocalPos;
                    rightCtrl.localRotation = initialRightCtrlLocalRot;
                }
            }

            if (playerCamera != null)
            {
                playerCamera.transform.localPosition = initialCameraLocalPos;
                playerCamera.transform.localRotation = initialCameraLocalRot;
            }

            if (cc != null)
            {
                // CRITICAL: Restore valid PhysX capsule dimensions (height + 2*radius > stepOffset)
                // BEFORE setting cc.enabled = true, otherwise PhysX fails CreateController() and
                // permanently throws "CharacterController.Move called on inactive controller".
                cc.radius = 0.12f;
                if (cc.skinWidth > 0.05f) cc.skinWidth = 0.04f;
                if (cc.stepOffset > 0.30f) cc.stepOffset = 0.25f;

                float physxMinHeight = Mathf.Max(0.65f, cc.stepOffset + cc.radius * 2f + 0.05f);
                float restoredHeight = Mathf.Max(physxMinHeight, initialCharacterControllerHeight);
                cc.height = restoredHeight;
                cc.center = new Vector3(0f, restoredHeight * 0.5f + cc.skinWidth, 0f);
                cc.enabled = true;
            }

            Physics.SyncTransforms();

            // Re-enabling the CharacterController clears Physics.IgnoreCollision pairs: keep fires walk-through.
            ExtinguishableFire.RefreshAllPassThroughCollisions();
        }
    }

    /// <summary>
    /// Cancels all active XR selections and hovers on the retry buttons and all player XR interactors,
    /// and clears EventSystem UI selection so neither controller stays locked after clicking Retry.
    /// </summary>
    private void ForceReleaseAllXRAndUIInteractions()
    {
        ReleaseInteractable(retryXrInteractable);
        ReleaseInteractable(victoryRetryXrInteractable);
        ReleaseInteractable(introNextXrInteractable);
        ReleaseInteractable(introPrevXrInteractable);
        ReleaseInteractable(introStartXrInteractable);

        XRBaseInteractor[] interactors = xrOriginTransform != null
            ? xrOriginTransform.GetComponentsInChildren<XRBaseInteractor>(true)
            : Object.FindObjectsByType<XRBaseInteractor>(FindObjectsInactive.Include);

        if (interactors != null)
        {
            foreach (XRBaseInteractor interactor in interactors)
            {
                if (interactor == null || interactor.interactionManager == null)
                {
                    continue;
                }

                if (interactor is IXRSelectInteractor selectInteractor && selectInteractor.hasSelection)
                {
                    interactor.interactionManager.CancelInteractorSelection(selectInteractor);
                }

                if (interactor is IXRHoverInteractor hoverInteractor && hoverInteractor.hasHover)
                {
                    interactor.interactionManager.CancelInteractorHover(hoverInteractor);
                }
            }
        }

        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    private static void ReleaseInteractable(XRBaseInteractable interactable)
    {
        if (interactable == null || interactable.interactionManager == null)
        {
            return;
        }

        if (interactable is IXRSelectInteractable selectInteractable && selectInteractable.isSelected)
        {
            interactable.interactionManager.CancelInteractableSelection(selectInteractable);
        }

        if (interactable is IXRHoverInteractable hoverInteractable && hoverInteractable.isHovered)
        {
            interactable.interactionManager.CancelInteractableHover(hoverInteractable);
        }
    }

    private IEnumerator PostRestartInteractionCleanupCoroutine()
    {
        // Wait one frame so InputSystem / XRUIInputModule finish processing the click frame,
        // then ensure no stale UI focus or selection on hidden retry interactables remains.
        yield return null;

        if (!isGameOver)
        {
            ReleaseInteractable(retryXrInteractable);
        }

        if (!isVictory)
        {
            ReleaseInteractable(victoryRetryXrInteractable);
        }

        if (!isIntroActive)
        {
            ReleaseInteractable(introNextXrInteractable);
            ReleaseInteractable(introPrevXrInteractable);
            ReleaseInteractable(introStartXrInteractable);
        }
        else
        {
            // One frame after Retry into Intro Briefing, re-confirm extinguisher & emergency door resting poses
            if (extinguisher != null)
            {
                extinguisher.ResetToPose(initialExtinguisherPos, initialExtinguisherRot);
            }
            EmergencyExitDoor.ResetAllDoors();
            SurvivorRoomDoor.ResetAllDoors();
        }

        if (!isGameOver && !isVictory)
        {
            XRBaseInteractor[] interactors = xrOriginTransform != null
                ? xrOriginTransform.GetComponentsInChildren<XRBaseInteractor>(true)
                : null;

            if (interactors != null)
            {
                foreach (XRBaseInteractor interactor in interactors)
                {
                    if (interactor == null || interactor.interactionManager == null)
                    {
                        continue;
                    }

                    if (interactor is IXRSelectInteractor selectInteractor && selectInteractor.hasSelection)
                    {
                        var selected = new List<IXRSelectInteractable>(selectInteractor.interactablesSelected);
                        foreach (var sel in selected)
                        {
                            MonoBehaviour mb = sel as MonoBehaviour;
                            bool isRetryOrDisabled = mb == null
                                || !mb.isActiveAndEnabled
                                || mb == retryXrInteractable
                                || mb == victoryRetryXrInteractable
                                || (!isIntroActive && (mb == introNextXrInteractable || mb == introPrevXrInteractable || mb == introStartXrInteractable));

                            if (isRetryOrDisabled)
                            {
                                interactor.interactionManager.CancelInteractorSelection(selectInteractor);
                                break;
                            }
                        }
                    }
                }
            }

            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
            {
                GameObject selObj = EventSystem.current.currentSelectedGameObject;
                bool isClosedPanelBtn = (retryButton != null && selObj == retryButton.gameObject)
                    || (victoryRetryButton != null && selObj == victoryRetryButton.gameObject)
                    || (!isIntroActive && (
                        (introNextButton != null && selObj == introNextButton.gameObject)
                        || (introPrevButton != null && selObj == introPrevButton.gameObject)
                        || (introStartButton != null && selObj == introStartButton.gameObject)));
                if (isClosedPanelBtn)
                {
                    EventSystem.current.SetSelectedGameObject(null);
                }
            }
        }

        postRestartCleanupCoroutine = null;
    }

    private void Update()
    {
        EnsureReferences();

        if (!Application.isPlaying)
        {
            UpdateHudPlacement();
            UpdateHudVisuals();
            UpdateEvacuationTimerVisuals(false);
            UpdateBlackoutEyesEffect();
            return;
        }

        if (isGameOver || isVictory || isIntroActive)
        {
            CurrentFireBurnIntensity = 0f;
            IsStandingInFlames = false;
        }

        if (isGameOver)
        {
            UpdateBlackoutEyesEffect();
            UpdateGameOverPanelFollow();
            return;
        }

        if (isVictory)
        {
            UpdateVictoryPanelFollow();
            UpdateIndoorDarknessAndSmokeFog(false);
            return;
        }

        if (isIntroActive)
        {
            // Keep player completely safe while reading the 2-page intro guide:
            // oxygen stays locked at 100% and evacuation stopwatch stays paused at 00:00.00.
            currentOxygen = maxOxygen;
            isEvacuationTimerRunning = false;
            UpdateHudVisuals();
            UpdateEvacuationTimerVisuals(false);
            UpdateBlackoutEyesEffect();
            UpdateIntroPanelFollow();
            UpdateIndoorDarknessAndSmokeFog(false);
            return;
        }

        // 1. Evaluate remaining fire intensity (1 = full fire, 0 = all fires extinguished)
        float fireRatio = EvaluateFireIntensity();

        // 2. Dynamically modulate office smoke density based on fire state
        UpdateOfficeSmokeEmission(fireRatio);

        // 3. Check if player is inside the office smoke volume
        isPlayerInSmokeZone = CheckPlayerInsideOfficeSmoke();
        if (!isPlayerInSmokeZone && !hasEvacuatedOutside)
        {
            hasEvacuatedOutside = true;
        }

        // 4. Advance the evacuation stopwatch until the player reaches the final Goal Point (¡META!)
        if (isEvacuationTimerRunning)
        {
            elapsedEvacuationTime += Time.deltaTime;
        }

        // 5. Fire burn damage: standing on the flames or too close to them (independent from the smoke).
        float burnDrain = EvaluateFireBurnDrain();

        // 6. Dynamically drain or recover oxygen/life. Smoke and fire burn ADD together.
        bool smokeDraining = fireRatio > 0.001f && isPlayerInSmokeZone;
        if (smokeDraining || burnDrain > 0f)
        {
            float smokeDrain = smokeDraining ? baseDrainRate * Mathf.Lerp(0.35f, 1.0f, fireRatio) : 0f;

            currentOxygen -= (smokeDrain + burnDrain) * Time.deltaTime;
            if (currentOxygen <= 0f)
            {
                currentOxygen = 0f;
                UpdateHudVisuals();
                UpdateEvacuationTimerVisuals(false);
                TriggerGameOver();
                return;
            }

            CheckAndTriggerCoughMilestones();
        }
        else if ((!isPlayerInSmokeZone || fireRatio <= 0.001f) && currentOxygen < maxOxygen && currentOxygen > 0f)
        {
            currentOxygen = Mathf.Min(maxOxygen, currentOxygen + outsideRecoveryRate * Time.deltaTime);
            RefreshRecoveredCoughMilestones();
        }

        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(false);
        UpdateBlackoutEyesEffect();
        UpdateIndoorDarknessAndSmokeFog(false);
        UpdateHudNotificationToast(Time.deltaTime);
    }

    /// <summary>
    /// Computes the life units per second the fire is burning right now and shows a warning toast.
    /// Standing ON the flames: fireDirectBurnDrainRate. Too close: up to fireProximityDrainRate (smooth falloff).
    /// </summary>
    private float EvaluateFireBurnDrain()
    {
        if (playerCamera == null)
        {
            CurrentFireBurnIntensity = 0f;
            IsStandingInFlames = false;
            return 0f;
        }

        Vector3 headPos = playerCamera.transform.position;
        Vector3 feetPos = xrOriginTransform != null
            ? new Vector3(headPos.x, xrOriginTransform.position.y, headPos.z)
            : headPos - Vector3.up * 1.36f;

        float intensity = ExtinguishableFire.EvaluatePlayerFireBurn(feetPos, headPos, out bool inFlames);
        CurrentFireBurnIntensity = intensity;
        IsStandingInFlames = inFlames;

        if (intensity <= 0.001f)
        {
            return 0f;
        }

        if (Time.time >= nextHeatWarningTime)
        {
            if (inFlames)
            {
                nextHeatWarningTime = Time.time + 3f;
                ShowHudNotification("¡ESTÁS ENCIMA DEL FUEGO! SAL DE LAS LLAMAS", false, 2.2f);
            }
            else if (intensity > 0.25f)
            {
                nextHeatWarningTime = Time.time + 4f;
                ShowHudNotification("¡DEMASIADO CERCA DEL FUEGO! EL CALOR TE QUITA VIDA", false, 2.2f);
            }
        }

        return inFlames ? fireDirectBurnDrainRate * intensity : fireProximityDrainRate * intensity;
    }

    private void LateUpdate()
    {
        UpdateHudPlacement();
        UpdateBlackoutEyesEffect();
        if (Application.isPlaying)
        {
            if (isGameOver)
            {
                HideHudNotificationImmediate();
                UpdateGameOverPanelFollow();
            }
            else if (isVictory)
            {
                HideHudNotificationImmediate();
                UpdateVictoryPanelFollow();
            }
            else if (isIntroActive)
            {
                HideHudNotificationImmediate();
                UpdateIntroPanelFollow();
            }
        }
    }

    /// <summary>
    /// Progressively closes the player's top and bottom eyelids and darkens the view to 100% pitch black
    /// when oxygen falls to or below blackoutStartThreshold (default 3% = 0.03).
    /// </summary>
    public void UpdateBlackoutEyesEffect()
    {
        if (blackoutCanvas == null)
        {
            return;
        }

        float ratio = OxygenNormalized;
        float threshold = Mathf.Max(0.001f, blackoutStartThreshold);

        if (isGameOver || ratio <= 0f)
        {
            currentBlackoutAmount = 1f;
        }
        else if (ratio <= threshold)
        {
            // Normalized dying progress: 0 at 3% oxygen -> 1 at 0% oxygen
            float rawProgress = 1f - Mathf.Clamp01(ratio / threshold);
            // Smooth closing curve with a subtle heavy-eyelid pulse as consciousness fades
            float smooth = Mathf.SmoothStep(0f, 1f, rawProgress);
            float heavyBlink = Mathf.Sin(rawProgress * Mathf.PI * 2.5f) * 0.10f * (1f - rawProgress);
            currentBlackoutAmount = Mathf.Clamp01(smooth + Mathf.Max(0f, heavyBlink));
        }
        else
        {
            currentBlackoutAmount = 0f;
        }

        bool shouldEnableBlackout = currentBlackoutAmount > 0.0001f;
        if (blackoutCanvas.enabled != shouldEnableBlackout)
        {
            blackoutCanvas.enabled = shouldEnableBlackout;
        }

        if (!shouldEnableBlackout)
        {
            return;
        }

        // 1. Darken the entire vision veil up to 100% pitch black at 0% oxygen
        if (darknessVeilImage != null)
        {
            float veilAlpha = Mathf.Clamp01(Mathf.Pow(currentBlackoutAmount, 0.75f));
            if (currentBlackoutAmount >= 0.99f)
            {
                veilAlpha = 1f;
            }
            darknessVeilImage.color = new Color(0f, 0f, 0f, veilAlpha);
        }

        // 2. Close Top Eyelid downward from top edge (1.0) to center (0.48)
        if (topEyelidRect != null)
        {
            float topBottomEdge = Mathf.Lerp(1f, 0.48f, currentBlackoutAmount);
            topEyelidRect.anchorMin = new Vector2(0f, topBottomEdge);
            topEyelidRect.anchorMax = new Vector2(1f, 1f);
            topEyelidRect.offsetMin = Vector2.zero;
            topEyelidRect.offsetMax = Vector2.zero;
        }

        // 3. Close Bottom Eyelid upward from bottom edge (0.0) to center (0.52)
        if (bottomEyelidRect != null)
        {
            float bottomTopEdge = Mathf.Lerp(0f, 0.52f, currentBlackoutAmount);
            bottomEyelidRect.anchorMin = new Vector2(0f, 0f);
            bottomEyelidRect.anchorMax = new Vector2(1f, bottomTopEdge);
            bottomEyelidRect.offsetMin = Vector2.zero;
            bottomEyelidRect.offsetMax = Vector2.zero;
        }
    }

    private void ResetCoughThresholds()
    {
        if (coughThresholds == null || coughThresholds.Length == 0)
        {
            coughThresholds = new float[] { 0.75f, 0.50f, 0.25f };
        }

        if (coughThresholdTriggered == null || coughThresholdTriggered.Length != coughThresholds.Length)
        {
            coughThresholdTriggered = new bool[coughThresholds.Length];
        }

        for (int i = 0; i < coughThresholdTriggered.Length; i++)
        {
            coughThresholdTriggered[i] = false;
        }

        if (coughAudioSource != null && coughAudioSource.isPlaying)
        {
            coughAudioSource.Stop();
        }
    }

    private void CheckAndTriggerCoughMilestones()
    {
        if (coughThresholds == null || coughThresholds.Length == 0)
        {
            return;
        }

        if (coughThresholdTriggered == null || coughThresholdTriggered.Length != coughThresholds.Length)
        {
            coughThresholdTriggered = new bool[coughThresholds.Length];
        }

        float ratio = OxygenNormalized;
        for (int i = 0; i < coughThresholds.Length; i++)
        {
            if (!coughThresholdTriggered[i] && ratio <= coughThresholds[i])
            {
                coughThresholdTriggered[i] = true;
                PlayCoughOnce(Mathf.RoundToInt(coughThresholds[i] * 100f));
                break;
            }
        }
    }

    private void RefreshRecoveredCoughMilestones()
    {
        if (coughThresholds == null || coughThresholdTriggered == null)
        {
            return;
        }

        float ratio = OxygenNormalized;
        int len = Mathf.Min(coughThresholds.Length, coughThresholdTriggered.Length);
        for (int i = 0; i < len; i++)
        {
            if (coughThresholdTriggered[i] && ratio > coughThresholds[i] + 0.05f)
            {
                coughThresholdTriggered[i] = false;
            }
        }
    }

    private void PlayCoughOnce(int milestonePercent)
    {
        if (coughAudioSource == null)
        {
            return;
        }

        if (coughAudioClip != null && coughAudioSource.clip != coughAudioClip)
        {
            coughAudioSource.clip = coughAudioClip;
        }

        if (coughAudioSource.clip != null)
        {
            coughAudioSource.loop = false;
            coughAudioSource.volume = coughVolume;
            coughAudioSource.Stop();
            coughAudioSource.Play();
            Debug.Log(string.Format("[PlayerSmokeHealthHUD] Tos activada al bajar al {0}% de vida/oxígeno.", milestonePercent));
        }
    }

    /// <summary>
    /// Displays the World Space GAME OVER panel in front of the player when oxygen reaches 0%,
    /// with the player's eyes completely closed in pitch-black darkness behind the panel.
    /// </summary>
    [ContextMenu("Simulate Game Over (0% Oxygen)")]
    public void TriggerGameOver()
    {
        currentOxygen = 0f;
        isGameOver = true;
        isEvacuationTimerRunning = false;
        SetPlayerMovementProvidersEnabled(false);
        if (ccGuard != null) ccGuard.ClearPendingBodyTransformations();
        ClearXRSimulatorHeldButtons();
        if (coughAudioSource != null && coughAudioSource.isPlaying)
        {
            coughAudioSource.Stop();
        }
        if (smokeDetectorAlarm != null)
        {
            smokeDetectorAlarm.StopAlarmOnPlayerDeath();
        }
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();

        if (extinguisher != null)
        {
            extinguisher.StopSpraying();
        }

        SetGameOverPanelVisible(true);
        PositionGameOverPanelInFrontOfCamera(true);
        Debug.Log("[PlayerSmokeHealthHUD] ¡GAME OVER! El jugador cerró los ojos por falta de oxígeno.");
    }

    /// <summary>
    /// Displays the World Space VICTORY VR panel in front of the player when they reach the evacuation
    /// goal point (¡META!), freezing the stopwatch, showing the final time on the panel, and offering Retry.
    /// </summary>
    [ContextMenu("Simulate Victory (Reach Goal Point)")]
    public void TriggerVictory()
    {
        if (isGameOver || isVictory)
        {
            return;
        }

        isVictory = true;
        hasEvacuatedOutside = true;
        isEvacuationTimerRunning = false;
        SetPlayerMovementProvidersEnabled(false);
        if (ccGuard != null) ccGuard.ClearPendingBodyTransformations();
        ClearXRSimulatorHeldButtons();

        if (coughAudioSource != null && coughAudioSource.isPlaying)
        {
            coughAudioSource.Stop();
        }

        if (extinguisher != null)
        {
            extinguisher.StopSpraying();
        }

        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();

        if (victoryTimeText != null)
        {
            victoryTimeText.text = string.Format("TIEMPO DE EVACUACIÓN: {0}", FormattedEvacuationTime);
        }

        SetVictoryPanelVisible(true);
        PositionVictoryPanelInFrontOfCamera(true);
        Debug.Log(string.Format("[PlayerSmokeHealthHUD] ¡META ALCANZADA! Evacuación completada en {0}.", FormattedEvacuationTime));
    }

    /// <summary>
    /// Restarts the entire scenario: opens the player's eyes, resets XRDeviceSimulator and teleports
    /// player back to initial spawn, refills and returns the extinguisher, resets all fires and office
    /// smoke, restores oxygen to 100%, resets stopwatch to 00:00.00, and hides Game Over / Victory panels.
    /// </summary>
    [ContextMenu("Restart Game (Retry)")]
    public void RestartGame()
    {
        if (Application.isPlaying)
        {
            if (Time.frameCount == lastRestartFrame || (Time.unscaledTime - lastRestartRealtime) < 0.25f)
            {
                return;
            }
            lastRestartFrame = Time.frameCount;
            lastRestartRealtime = Time.unscaledTime;
        }

        EnsureReferences();
        CacheInitialSpawnTransforms();

        // 1. Immediately release ALL XR selections/hovers and UI focus, and completely disable
        // both retry panels (Canvas, raycasters, Button, Collider, XRSimpleInteractable, children)
        // BEFORE resetting controller states and teleporting, so neither hand remains locked to a retry button.
        ForceReleaseAllXRAndUIInteractions();
        SetGameOverPanelVisible(false);
        SetVictoryPanelVisible(false);
        SetIntroBriefingVisible(false, 0);

        // 2. Reset XRDeviceSimulator pose + held button flags and return player to initial spawn.
        ResetXRSimulatorAndPlayerToSpawn();

        if (reloadSceneOnRetry && Application.isPlaying)
        {
            Scene activeScene = SceneManager.GetActiveScene();
            SceneManager.LoadScene(activeScene.name);
            return;
        }

        isGameOver = false;
        isVictory = false;

        if (extinguisher != null)
        {
            extinguisher.ResetToPose(initialExtinguisherPos, initialExtinguisherRot);
        }

        EvacuationDebrisItem.ResetAllDebrisItems();
        EmergencyExitDoor.ResetAllDoors();
        SurvivorRoomDoor.ResetAllDoors();
        if (EvacuationNPCGroupManager.Instance != null)
        {
            EvacuationNPCGroupManager.Instance.ResetAllNPCsToInitialPositions();
        }
        else
        {
            EvacuationNPCController.ResetAllNPCs();
        }
        Physics.SyncTransforms();
        HideHudNotificationImmediate();

        if (smokeDetectorAlarm != null)
        {
            smokeDetectorAlarm.RestartAlarm();
        }

        ExtinguishableFire.ResetAllFires();
        var regFires = ExtinguishableFire.RegisteredFires;
        if (regFires != null && regFires.Count > 0)
        {
            officeFires = new ExtinguishableFire[regFires.Count];
            for (int i = 0; i < regFires.Count; i++)
            {
                officeFires[i] = regFires[i];
            }
        }
        else
        {
            officeFires = Object.FindObjectsByType<ExtinguishableFire>(FindObjectsInactive.Include);
        }

        smokeStoppedAfterExtinction = false;
        currentSmokeIntensity = 1.0f;
        if (smokeParticleSystems == null || smokeParticleSystems.Length == 0)
        {
            CacheSmokeParticleBaselines();
        }
        if (smokeParticleSystems != null)
        {
            foreach (var ps in smokeParticleSystems)
            {
                if (ps == null) continue;
                smoothedEmitterRatios[ps] = 1.0f;
                if (initialSmokeRates.TryGetValue(ps, out float baseRate))
                {
                    var emission = ps.emission;
                    emission.rateOverTimeMultiplier = baseRate;
                }
                if (initialSmokeSizes.TryGetValue(ps, out float baseSize))
                {
                    var main = ps.main;
                    main.startSizeMultiplier = baseSize;
                }
                if (initialSmokeColors.TryGetValue(ps, out ParticleSystem.MinMaxGradient baseCol))
                {
                    var main = ps.main;
                    main.startColor = baseCol;
                }
                ps.Clear(true);
                ps.Simulate(2.0f, true, true);
                ps.Play(true);
            }
        }

        currentOxygen = maxOxygen;
        isPlayerInSmokeZone = true;
        ResetEvacuationTimer();
        ResetCoughThresholds();
        UpdateIndoorDarknessAndSmokeFog(true);
        UpdateHudPlacement();
        UpdateHudVisuals();
        UpdateEvacuationTimerVisuals(true);
        UpdateBlackoutEyesEffect();

        if (showIntroOnStart && introCanvas != null)
        {
            // Return to Intro Page 1 after Retry so the player reads/confirms "INICIAR JUEGO" again,
            // with oxygen protected at 100% and stopwatch frozen at 00:00.00.
            ShowIntroBriefing(0);
        }
        else
        {
            isIntroActive = false;
            SetIntroBriefingVisible(false, 0);
            SetPlayerMovementProvidersEnabled(true);
        }

        if (Application.isPlaying && isActiveAndEnabled)
        {
            if (postRestartCleanupCoroutine != null)
            {
                StopCoroutine(postRestartCleanupCoroutine);
            }
            postRestartCleanupCoroutine = StartCoroutine(PostRestartInteractionCleanupCoroutine());
        }

        Debug.Log("[PlayerSmokeHealthHUD] ¡Juego reiniciado por completo! Panel de guía restaurado, oxígeno al 100% y cronómetro en 00:00.00.");
    }

    private void SetRetryPanelVisible(Canvas panelCanvas, Button panelButton, XRSimpleInteractable panelInteractable, bool visible)
    {
        if (panelCanvas == null)
        {
            return;
        }

        if (!visible)
        {
            ReleaseInteractable(panelInteractable);

            if (panelInteractable != null)
            {
                panelInteractable.enabled = false;
                Collider col = panelInteractable.GetComponent<Collider>();
                if (col != null) col.enabled = false;
            }

            if (panelButton != null)
            {
                panelButton.interactable = false;
                if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == panelButton.gameObject)
                {
                    EventSystem.current.SetSelectedGameObject(null);
                }
            }

            GraphicRaycaster[] graphicRaycasters = panelCanvas.GetComponents<GraphicRaycaster>();
            for (int i = 0; i < graphicRaycasters.Length; i++)
            {
                if (graphicRaycasters[i] != null) graphicRaycasters[i].enabled = false;
            }

            TrackedDeviceGraphicRaycaster[] trackedRaycasters = panelCanvas.GetComponents<TrackedDeviceGraphicRaycaster>();
            for (int i = 0; i < trackedRaycasters.Length; i++)
            {
                if (trackedRaycasters[i] != null) trackedRaycasters[i].enabled = false;
            }

            // Deactivate visual/interactive children while keeping the root Canvas GameObject active for GameObject.Find()
            for (int i = 0; i < panelCanvas.transform.childCount; i++)
            {
                Transform child = panelCanvas.transform.GetChild(i);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }

            panelCanvas.enabled = false;
        }
        else
        {
            for (int i = 0; i < panelCanvas.transform.childCount; i++)
            {
                Transform child = panelCanvas.transform.GetChild(i);
                if (child != null && !child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(true);
                }
            }

            panelCanvas.enabled = true;

            GraphicRaycaster[] graphicRaycasters = panelCanvas.GetComponents<GraphicRaycaster>();
            for (int i = 0; i < graphicRaycasters.Length; i++)
            {
                if (graphicRaycasters[i] != null) graphicRaycasters[i].enabled = true;
            }

            TrackedDeviceGraphicRaycaster[] trackedRaycasters = panelCanvas.GetComponents<TrackedDeviceGraphicRaycaster>();
            for (int i = 0; i < trackedRaycasters.Length; i++)
            {
                if (trackedRaycasters[i] != null) trackedRaycasters[i].enabled = true;
            }

            if (panelButton != null)
            {
                panelButton.interactable = true;
            }

            if (panelInteractable != null)
            {
                Collider col = panelInteractable.GetComponent<Collider>();
                if (col != null) col.enabled = true;
                panelInteractable.enabled = true;
            }
        }
    }

    private void SetGameOverPanelVisible(bool visible)
    {
        SetRetryPanelVisible(gameOverCanvas, retryButton, retryXrInteractable, visible);
    }

    private void PositionGameOverPanelInFrontOfCamera(bool immediate)
    {
        if (gameOverCanvas == null || playerCamera == null)
        {
            return;
        }

        Vector3 camPos = playerCamera.transform.position;
        Vector3 forward = playerCamera.transform.forward;
        Vector3 flatForward = new Vector3(forward.x, 0f, forward.z);
        if (flatForward.sqrMagnitude < 0.001f)
        {
            flatForward = forward;
        }
        flatForward.Normalize();

        Vector3 targetPos = camPos + flatForward * gameOverPanelDistance;
        targetPos.y = camPos.y - 0.04f;
        Quaternion targetRot = Quaternion.LookRotation(flatForward, Vector3.up);

        if (immediate)
        {
            gameOverCanvas.transform.SetPositionAndRotation(targetPos, targetRot);
        }
        else
        {
            gameOverCanvas.transform.position = Vector3.Lerp(gameOverCanvas.transform.position, targetPos, Time.deltaTime * 4f);
            gameOverCanvas.transform.rotation = Quaternion.Slerp(gameOverCanvas.transform.rotation, targetRot, Time.deltaTime * 4f);
        }
    }

    private void UpdateGameOverPanelFollow()
    {
        if (gameOverCanvas == null || !gameOverCanvas.enabled || playerCamera == null)
        {
            return;
        }

        Vector3 toPanel = gameOverCanvas.transform.position - playerCamera.transform.position;
        float dist = toPanel.magnitude;
        float angle = Vector3.Angle(playerCamera.transform.forward, toPanel);

        if (angle > 38f || Mathf.Abs(dist - gameOverPanelDistance) > 0.35f)
        {
            PositionGameOverPanelInFrontOfCamera(false);
        }
    }

    private void SetVictoryPanelVisible(bool visible)
    {
        SetRetryPanelVisible(victoryCanvas, victoryRetryButton, victoryRetryXrInteractable, visible);
    }

    private void SetIntroButtonInteractive(Button btn, XRSimpleInteractable xrInteractable, bool interactive)
    {
        if (!interactive)
        {
            ReleaseInteractable(xrInteractable);
        }

        if (xrInteractable != null)
        {
            xrInteractable.enabled = interactive;
            Collider col = xrInteractable.GetComponent<Collider>();
            if (col != null) col.enabled = interactive;
        }

        if (btn != null)
        {
            btn.interactable = interactive;
            if (!interactive && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == btn.gameObject)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
        }
    }

    private void SetIntroBriefingVisible(bool visible, int pageIndex)
    {
        if (introCanvas == null)
        {
            return;
        }

        currentIntroPageIndex = Mathf.Clamp(pageIndex, 0, 1);

        if (!visible)
        {
            SetIntroButtonInteractive(introNextButton, introNextXrInteractable, false);
            SetIntroButtonInteractive(introPrevButton, introPrevXrInteractable, false);
            SetIntroButtonInteractive(introStartButton, introStartXrInteractable, false);

            GraphicRaycaster[] graphicRaycasters = introCanvas.GetComponents<GraphicRaycaster>();
            for (int i = 0; i < graphicRaycasters.Length; i++)
            {
                if (graphicRaycasters[i] != null) graphicRaycasters[i].enabled = false;
            }

            TrackedDeviceGraphicRaycaster[] trackedRaycasters = introCanvas.GetComponents<TrackedDeviceGraphicRaycaster>();
            for (int i = 0; i < trackedRaycasters.Length; i++)
            {
                if (trackedRaycasters[i] != null) trackedRaycasters[i].enabled = false;
            }

            if (introPage1Root != null) introPage1Root.SetActive(false);
            if (introPage2Root != null) introPage2Root.SetActive(false);

            for (int i = 0; i < introCanvas.transform.childCount; i++)
            {
                Transform child = introCanvas.transform.GetChild(i);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(false);
                }
            }

            introCanvas.enabled = false;
        }
        else
        {
            for (int i = 0; i < introCanvas.transform.childCount; i++)
            {
                Transform child = introCanvas.transform.GetChild(i);
                if (child != null && !child.gameObject.activeSelf)
                {
                    child.gameObject.SetActive(true);
                }
            }

            introCanvas.enabled = true;

            GraphicRaycaster[] graphicRaycasters = introCanvas.GetComponents<GraphicRaycaster>();
            for (int i = 0; i < graphicRaycasters.Length; i++)
            {
                if (graphicRaycasters[i] != null) graphicRaycasters[i].enabled = true;
            }

            TrackedDeviceGraphicRaycaster[] trackedRaycasters = introCanvas.GetComponents<TrackedDeviceGraphicRaycaster>();
            for (int i = 0; i < trackedRaycasters.Length; i++)
            {
                if (trackedRaycasters[i] != null) trackedRaycasters[i].enabled = true;
            }

            bool showPage1 = (currentIntroPageIndex == 0);
            bool showPage2 = (currentIntroPageIndex == 1);

            // Disable inactive page buttons BEFORE toggling pages so no XR selection lingers
            if (!showPage1)
            {
                SetIntroButtonInteractive(introNextButton, introNextXrInteractable, false);
            }
            if (!showPage2)
            {
                SetIntroButtonInteractive(introPrevButton, introPrevXrInteractable, false);
                SetIntroButtonInteractive(introStartButton, introStartXrInteractable, false);
            }

            if (introPage1Root != null) introPage1Root.SetActive(showPage1);
            if (introPage2Root != null) introPage2Root.SetActive(showPage2);

            if (showPage1)
            {
                SetIntroButtonInteractive(introNextButton, introNextXrInteractable, true);
            }
            if (showPage2)
            {
                SetIntroButtonInteractive(introPrevButton, introPrevXrInteractable, true);
                SetIntroButtonInteractive(introStartButton, introStartXrInteractable, true);
            }
        }
    }

    private void PositionIntroPanelInFrontOfCamera(bool immediate)
    {
        if (introCanvas == null || playerCamera == null)
        {
            return;
        }

        Vector3 camPos = playerCamera.transform.position;
        Vector3 forward = playerCamera.transform.forward;
        Vector3 flatForward = new Vector3(forward.x, 0f, forward.z);
        if (flatForward.sqrMagnitude < 0.001f)
        {
            flatForward = forward;
        }
        flatForward.Normalize();

        Vector3 targetPos = camPos + flatForward * introPanelDistance;
        targetPos.y = camPos.y - 0.04f;
        Quaternion targetRot = Quaternion.LookRotation(flatForward, Vector3.up);

        if (immediate)
        {
            introCanvas.transform.SetPositionAndRotation(targetPos, targetRot);
        }
        else
        {
            introCanvas.transform.position = Vector3.Lerp(introCanvas.transform.position, targetPos, Time.deltaTime * 4f);
            introCanvas.transform.rotation = Quaternion.Slerp(introCanvas.transform.rotation, targetRot, Time.deltaTime * 4f);
        }
    }

    private void UpdateIntroPanelFollow()
    {
        if (introCanvas == null || !introCanvas.enabled || playerCamera == null)
        {
            return;
        }

        Vector3 toPanel = introCanvas.transform.position - playerCamera.transform.position;
        float dist = toPanel.magnitude;
        float angle = Vector3.Angle(playerCamera.transform.forward, toPanel);

        if (angle > 38f || Mathf.Abs(dist - introPanelDistance) > 0.35f)
        {
            PositionIntroPanelInFrontOfCamera(false);
        }
    }

    private void PositionVictoryPanelInFrontOfCamera(bool immediate)
    {
        if (victoryCanvas == null || playerCamera == null)
        {
            return;
        }

        Vector3 camPos = playerCamera.transform.position;
        Vector3 forward = playerCamera.transform.forward;
        Vector3 flatForward = new Vector3(forward.x, 0f, forward.z);
        if (flatForward.sqrMagnitude < 0.001f)
        {
            flatForward = forward;
        }
        flatForward.Normalize();

        Vector3 targetPos = camPos + flatForward * gameOverPanelDistance;
        targetPos.y = camPos.y - 0.04f;
        Quaternion targetRot = Quaternion.LookRotation(flatForward, Vector3.up);

        if (immediate)
        {
            victoryCanvas.transform.SetPositionAndRotation(targetPos, targetRot);
        }
        else
        {
            victoryCanvas.transform.position = Vector3.Lerp(victoryCanvas.transform.position, targetPos, Time.deltaTime * 4f);
            victoryCanvas.transform.rotation = Quaternion.Slerp(victoryCanvas.transform.rotation, targetRot, Time.deltaTime * 4f);
        }
    }

    private void UpdateVictoryPanelFollow()
    {
        if (victoryCanvas == null || !victoryCanvas.enabled || playerCamera == null)
        {
            return;
        }

        Vector3 toPanel = victoryCanvas.transform.position - playerCamera.transform.position;
        float dist = toPanel.magnitude;
        float angle = Vector3.Angle(playerCamera.transform.forward, toPanel);

        if (angle > 38f || Mathf.Abs(dist - gameOverPanelDistance) > 0.35f)
        {
            PositionVictoryPanelInFrontOfCamera(false);
        }
    }

    private void EnsureReferences()
    {
        if (Application.isPlaying && referencesResolved && playerCamera != null)
        {
            return;
        }

        if (playerCamera == null)
        {
            playerCamera = Camera.main;
        }

        if (coughAudioSource == null && playerCamera != null)
        {
            coughAudioSource = playerCamera.GetComponent<AudioSource>();
        }

        if (smokeDetectorAlarm == null)
        {
            smokeDetectorAlarm = Object.FindAnyObjectByType<SmokeDetectorAlarm>();
        }

        if (directionalLight == null)
        {
            GameObject dirLightObj = GameObject.Find("Directional Light");
            if (dirLightObj != null)
            {
                directionalLight = dirLightObj.GetComponent<Light>();
            }
        }

        if (outdoorDaylightSun == null)
        {
            GameObject sunObj = GameObject.Find("Outdoor_Daylight_Sun");
            if (sunObj != null)
            {
                outdoorDaylightSun = sunObj.GetComponent<Light>();
            }
        }

        if (outdoorDaylightSkyFill == null)
        {
            GameObject fillObj = GameObject.Find("Outdoor_Daylight_SkyFill");
            if (fillObj != null)
            {
                outdoorDaylightSkyFill = fillObj.GetComponent<Light>();
            }
        }

        if (exteriorCityRoot == null)
        {
            GameObject cityObj = GameObject.Find("Entorno_Ciudad_Exterior");
            if (cityObj != null)
            {
                exteriorCityRoot = cityObj.transform;
            }
        }

        if (indoorOfficeRoot == null)
        {
            GameObject officeObj = GameObject.Find("Entorno_Oficina");
            if (officeObj != null)
            {
                indoorOfficeRoot = officeObj.transform;
            }
        }

        if (xrOriginTransform == null)
        {
            GameObject xrObj = GameObject.Find("XR Origin Hands (XR Rig)");
            if (xrObj != null) xrOriginTransform = xrObj.transform;
        }

        if (extinguisher == null)
        {
            extinguisher = Object.FindAnyObjectByType<ExtinguisherController>();
        }

        if (officeSmokeRoot == null)
        {
            GameObject zoneObj = GameObject.Find("OfficeSmokeZone");
            if (zoneObj != null)
            {
                officeSmokeRoot = zoneObj.transform;
            }
        }

        if (officeSmokeBounds == null && officeSmokeRoot != null)
        {
            officeSmokeBounds = officeSmokeRoot.GetComponent<BoxCollider>();
        }

        if (officeFires == null || officeFires.Length == 0 || officeFires.Length < ExtinguishableFire.RegisteredFires.Count)
        {
            officeFires = Object.FindObjectsByType<ExtinguishableFire>(FindObjectsInactive.Include);
        }

        if (hudCanvas == null && playerCamera != null)
        {
            Transform canvasTr = playerCamera.transform.Find("PlayerOxygenHUDCanvas");
            if (canvasTr != null)
            {
                hudCanvas = canvasTr.GetComponent<Canvas>();
            }
        }

        if (hudCanvas != null)
        {
            if (borderImage == null)
            {
                Transform bTr = hudCanvas.transform.Find("BorderFrame");
                if (bTr != null) borderImage = bTr.GetComponent<Image>();
            }
            if (oxygenFillImage == null)
            {
                Transform fTr = hudCanvas.transform.Find("BorderFrame/InnerBackground/OxygenFillBar");
                if (fTr != null) oxygenFillImage = fTr.GetComponent<Image>();
            }
            if (oxygenStatusText == null)
            {
                oxygenStatusText = hudCanvas.GetComponentInChildren<TMP_Text>(true);
            }
        }

        if (timerHudCanvas == null && playerCamera != null)
        {
            Transform tCanvasTr = playerCamera.transform.Find("PlayerTimerHUDCanvas");
            if (tCanvasTr != null)
            {
                timerHudCanvas = tCanvasTr.GetComponent<Canvas>();
            }
        }

        if (timerHudCanvas != null)
        {
            if (timerReadoutText == null)
            {
                timerReadoutText = timerHudCanvas.GetComponentInChildren<TMP_Text>(true);
            }
            CacheSevenSegmentReferences();
        }

        if (blackoutCanvas == null && playerCamera != null)
        {
            Transform blkTr = playerCamera.transform.Find("BlackoutEyesCanvas");
            if (blkTr != null)
            {
                blackoutCanvas = blkTr.GetComponent<Canvas>();
            }
        }

        if (blackoutCanvas != null)
        {
            if (darknessVeilImage == null)
            {
                Transform veilTr = blackoutCanvas.transform.Find("DarknessVeil");
                if (veilTr != null) darknessVeilImage = veilTr.GetComponent<Image>();
            }
            if (topEyelidRect == null)
            {
                Transform topTr = blackoutCanvas.transform.Find("TopEyelid");
                if (topTr != null) topEyelidRect = topTr.GetComponent<RectTransform>();
            }
            if (bottomEyelidRect == null)
            {
                Transform botTr = blackoutCanvas.transform.Find("BottomEyelid");
                if (botTr != null) bottomEyelidRect = botTr.GetComponent<RectTransform>();
            }
        }

        if (gameOverCanvas == null)
        {
            GameObject goCanvasObj = GameObject.Find("GameOverVRCanvas");
            if (goCanvasObj != null)
            {
                gameOverCanvas = goCanvasObj.GetComponent<Canvas>();
            }
        }

        if (gameOverCanvas != null)
        {
            if (retryButton == null)
            {
                retryButton = gameOverCanvas.GetComponentInChildren<Button>(true);
            }
            if (retryXrInteractable == null)
            {
                retryXrInteractable = gameOverCanvas.GetComponentInChildren<XRSimpleInteractable>(true);
            }
        }

        if (victoryCanvas == null)
        {
            GameObject vicCanvasObj = GameObject.Find("VictoryVRCanvas");
            if (vicCanvasObj != null)
            {
                victoryCanvas = vicCanvasObj.GetComponent<Canvas>();
            }
        }

        if (victoryCanvas != null)
        {
            if (victoryRetryButton == null)
            {
                victoryRetryButton = victoryCanvas.GetComponentInChildren<Button>(true);
            }
            if (victoryRetryXrInteractable == null)
            {
                victoryRetryXrInteractable = victoryCanvas.GetComponentInChildren<XRSimpleInteractable>(true);
            }
            if (victoryTimeText == null)
            {
                Transform timeTr = victoryCanvas.transform.Find("VictoryBorder/VictoryPanel/VictoryTimeBadge/VictoryTimeText");
                if (timeTr != null)
                {
                    victoryTimeText = timeTr.GetComponent<TMP_Text>();
                }
            }
        }

        if (introCanvas == null)
        {
            GameObject introCanvasObj = GameObject.Find("IntroBriefingVRCanvas");
            if (introCanvasObj != null)
            {
                introCanvas = introCanvasObj.GetComponent<Canvas>();
            }
        }

        if (introCanvas != null)
        {
            if (introPage1Root == null)
            {
                Transform p1Tr = introCanvas.transform.Find("IntroBorder/IntroPanelBg/Page1_Mision");
                if (p1Tr != null) introPage1Root = p1Tr.gameObject;
            }
            if (introPage2Root == null)
            {
                Transform p2Tr = introCanvas.transform.Find("IntroBorder/IntroPanelBg/Page2_VozInicio");
                if (p2Tr != null) introPage2Root = p2Tr.gameObject;
            }
            if (introNextButton == null && introPage1Root != null)
            {
                Transform nextTr = introPage1Root.transform.Find("NextPageButton");
                if (nextTr != null)
                {
                    introNextButton = nextTr.GetComponent<Button>();
                    introNextXrInteractable = nextTr.GetComponent<XRSimpleInteractable>();
                }
            }
            if (introNextXrInteractable == null && introNextButton != null)
            {
                introNextXrInteractable = introNextButton.GetComponent<XRSimpleInteractable>();
            }
            if (introPrevButton == null && introPage2Root != null)
            {
                Transform prevTr = introPage2Root.transform.Find("PrevPageButton");
                if (prevTr != null)
                {
                    introPrevButton = prevTr.GetComponent<Button>();
                    introPrevXrInteractable = prevTr.GetComponent<XRSimpleInteractable>();
                }
            }
            if (introPrevXrInteractable == null && introPrevButton != null)
            {
                introPrevXrInteractable = introPrevButton.GetComponent<XRSimpleInteractable>();
            }
            if (introStartButton == null && introPage2Root != null)
            {
                Transform startTr = introPage2Root.transform.Find("StartGameButton");
                if (startTr != null)
                {
                    introStartButton = startTr.GetComponent<Button>();
                    introStartXrInteractable = startTr.GetComponent<XRSimpleInteractable>();
                }
            }
            if (introStartXrInteractable == null && introStartButton != null)
            {
                introStartXrInteractable = introStartButton.GetComponent<XRSimpleInteractable>();
            }
        }

        if (hudCanvas != null && cachedHudCanvasRect == null)
        {
            cachedHudCanvasRect = hudCanvas.GetComponent<RectTransform>();
        }

        if (timerHudCanvas != null && cachedTimerHudCanvasRect == null)
        {
            cachedTimerHudCanvasRect = timerHudCanvas.GetComponent<RectTransform>();
        }

        if (cachedEmergencyDoor == null)
        {
            cachedEmergencyDoor = Object.FindAnyObjectByType<EmergencyExitDoor>();
        }

        if (exteriorCityRoot != null && (cachedExteriorCityRenderers == null || cachedExteriorCityRenderers.Length == 0))
        {
            Renderer[] allExt = exteriorCityRoot.GetComponentsInChildren<Renderer>(true);
            var filtered = new List<Renderer>(allExt.Length);
            for (int i = 0; i < allExt.Length; i++)
            {
                if (allExt[i] != null && allExt[i].GetComponentInParent<EvacuationGoalZone>() == null)
                {
                    filtered.Add(allExt[i]);
                }
            }
            cachedExteriorCityRenderers = filtered.ToArray();
        }

        if (Application.isPlaying && playerCamera != null)
        {
            referencesResolved = true;
        }
    }

    private void CacheSmokeParticleBaselines()
    {
        if (officeSmokeRoot == null)
        {
            return;
        }

        smokeParticleSystems = officeSmokeRoot.GetComponentsInChildren<ParticleSystem>(true);
        foreach (var ps in smokeParticleSystems)
        {
            if (ps == null) continue;

            if (!initialSmokeRates.ContainsKey(ps))
            {
                initialSmokeRates[ps] = ps.emission.rateOverTimeMultiplier;
            }
            if (!initialSmokeSizes.ContainsKey(ps))
            {
                initialSmokeSizes[ps] = ps.main.startSizeMultiplier;
            }
            if (!initialSmokeColors.ContainsKey(ps))
            {
                initialSmokeColors[ps] = ps.main.startColor;
            }
            if (!smoothedEmitterRatios.ContainsKey(ps))
            {
                smoothedEmitterRatios[ps] = 1.0f;
            }
        }
    }

    private float EvaluateFireIntensity()
    {
        if (officeFires == null || officeFires.Length == 0)
        {
            currentSmokeIntensity = 1f;
            return 1f;
        }

        float totalMax = 0f;
        float totalCurrent = 0f;
        bool anyActiveFire = false;

        foreach (var fire in officeFires)
        {
            if (fire == null) continue;
            totalMax += Mathf.Max(1f, fire.MaxHealth);
            if (!fire.IsExtinguished)
            {
                anyActiveFire = true;
                totalCurrent += Mathf.Max(0f, fire.CurrentHealth);
            }
        }

        float targetRatio = (!anyActiveFire || totalMax <= 0f) ? 0f : Mathf.Clamp01(totalCurrent / totalMax);
        if (Application.isPlaying)
        {
            currentSmokeIntensity = Mathf.MoveTowards(currentSmokeIntensity, targetRatio, Time.deltaTime * smokeThinningSpeed);
        }
        else
        {
            currentSmokeIntensity = targetRatio;
        }

        return currentSmokeIntensity;
    }

    private float EvaluateLocalFireRatioForEmitter(Vector3 emitterPos, float globalFireRatio)
    {
        if (officeFires == null || officeFires.Length == 0)
        {
            return globalFireRatio;
        }

        float weightedCurrent = 0f;
        float weightedMax = 0f;

        foreach (var fire in officeFires)
        {
            if (fire == null) continue;
            float dist = Vector3.Distance(emitterPos, fire.transform.position);
            // Fires within 5m of this smoke emitter have strong local influence
            float weight = 1f / (1f + dist * dist * 0.12f);
            float maxH = Mathf.Max(1f, fire.MaxHealth);
            float curH = fire.IsExtinguished ? 0f : Mathf.Max(0f, fire.CurrentHealth);
            weightedMax += maxH * weight;
            weightedCurrent += curH * weight;
        }

        if (weightedMax <= 0.0001f)
        {
            return globalFireRatio;
        }

        float localRatio = Mathf.Clamp01(weightedCurrent / weightedMax);
        return Mathf.Lerp(globalFireRatio, localRatio, 0.65f);
    }

    private void UpdateOfficeSmokeEmission(float fireRatio)
    {
        if (officeSmokeRoot == null)
        {
            return;
        }

        if (smokeParticleSystems == null || smokeParticleSystems.Length == 0)
        {
            CacheSmokeParticleBaselines();
        }

        if (smokeParticleSystems == null)
        {
            return;
        }

        smokeStoppedAfterExtinction = fireRatio <= 0.001f;

        foreach (var ps in smokeParticleSystems)
        {
            if (ps == null) continue;

            bool isAshes = ps.name.Contains("Ashes");
            if (isAshes)
            {
                if (fireRatio <= 0.001f)
                {
                    if (ps.isPlaying)
                    {
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    }
                }
                else if (initialSmokeRates.TryGetValue(ps, out float ashBaseRate))
                {
                    var ashEmission = ps.emission;
                    ashEmission.rateOverTimeMultiplier = ashBaseRate * fireRatio;
                    if (!ps.isPlaying) ps.Play(true);
                }
                continue;
            }

            // Compute target ratio for this specific smoke emitter (blending local + global fire progress)
            float targetEmitterRatio = EvaluateLocalFireRatioForEmitter(ps.transform.position, fireRatio);
            float prevSmoothed = smoothedEmitterRatios.TryGetValue(ps, out float curVal) ? curVal : 1.0f;
            float smoothedRatio = Mathf.MoveTowards(prevSmoothed, targetEmitterRatio, Time.deltaTime * smokeThinningSpeed);
            smoothedEmitterRatios[ps] = smoothedRatio;

            // Keep emitter playing so scattered residual smoke particles remain even when fireRatio == 0
            if (!ps.isPlaying)
            {
                ps.Play(true);
            }

            if (initialSmokeRates.TryGetValue(ps, out float baseRate))
            {
                var emission = ps.emission;
                emission.rateOverTimeMultiplier = baseRate * Mathf.Lerp(residualSmokeEmissionRatio, 1.0f, smoothedRatio);
            }

            if (initialSmokeSizes.TryGetValue(ps, out float baseSize))
            {
                var main = ps.main;
                main.startSizeMultiplier = baseSize * Mathf.Lerp(0.75f, 1.0f, smoothedRatio);
            }

            if (initialSmokeColors.TryGetValue(ps, out ParticleSystem.MinMaxGradient baseColorGrad))
            {
                var main = ps.main;
                float alphaMult = Mathf.Lerp(residualSmokeOpacityRatio, 1.0f, smoothedRatio);
                if (baseColorGrad.mode == ParticleSystemGradientMode.TwoColors)
                {
                    Color cMin = baseColorGrad.colorMin;
                    Color cMax = baseColorGrad.colorMax;
                    cMin.a *= alphaMult;
                    cMax.a *= alphaMult;
                    main.startColor = new ParticleSystem.MinMaxGradient(cMin, cMax);
                }
                else if (baseColorGrad.mode == ParticleSystemGradientMode.Color)
                {
                    Color c = baseColorGrad.color;
                    c.a *= alphaMult;
                    main.startColor = new ParticleSystem.MinMaxGradient(c);
                }
            }

            // Gently attenuate already-living particles when smoke intensity drops so the player sees immediate thinning
            if (prevSmoothed - smoothedRatio > 0.0005f)
            {
                int maxCount = ps.main.maxParticles;
                if (liveParticleBuffer == null || liveParticleBuffer.Length < maxCount)
                {
                    liveParticleBuffer = new ParticleSystem.Particle[Mathf.Max(600, maxCount)];
                }

                int numAlive = ps.GetParticles(liveParticleBuffer);
                if (numAlive > 0)
                {
                    float fadeFactor = Mathf.Clamp01(1f - (prevSmoothed - smoothedRatio) * 0.85f);
                    byte minAllowedAlpha = (byte)Mathf.RoundToInt(Mathf.Lerp(55f, 255f, smoothedRatio));
                    for (int i = 0; i < numAlive; i++)
                    {
                        Color32 c32 = liveParticleBuffer[i].startColor;
                        if (c32.a > minAllowedAlpha)
                        {
                            c32.a = (byte)Mathf.Max(minAllowedAlpha, Mathf.RoundToInt(c32.a * fadeFactor));
                            liveParticleBuffer[i].startColor = c32;
                        }
                    }
                    ps.SetParticles(liveParticleBuffer, numAlive);
                }
            }
        }
    }

    private bool CheckPlayerInsideOfficeSmoke()
    {
        if (officeSmokeBounds == null || playerCamera == null)
        {
            return true;
        }

        Vector3 camPos = playerCamera.transform.position;
        Vector3 checkPos = new Vector3(camPos.x, Mathf.Clamp(camPos.y, 0.5f, 2.5f), camPos.z);
        return officeSmokeBounds.bounds.Contains(checkPos);
    }

    /// <summary>
    /// Isolates the office interior on URP Rendering Layer 1 (dimmed emergency lighting + 3D smoke particles)
    /// and the exterior city on URP Rendering Layer 2 (permanent bright daytime sun and sky fill without global dark fog).
    /// </summary>
    public void UpdateIndoorDarknessAndSmokeFog(bool immediate)
    {
        float lerpFactor = immediate ? 1f : Mathf.Clamp01(Time.deltaTime * 3.5f);

        // Keep global distance fog disabled so distant outdoor city buildings and streets are never blackened.
        // Indoor smoke is rendered volumetrically inside OfficeSmokeZone by the 3D particle emitters.
        if (RenderSettings.fog)
        {
            RenderSettings.fog = false;
        }

        // Portal occlusion optimization: while inside the windowless enclosed office with the Emergency Exit Door closed,
        // skip rendering the 400+ outdoor city meshes and outdoor sun shadow cascades behind solid walls.
        // Instantly re-enables on the exact frame the Emergency Exit Door begins opening (IsOpen == true).
        bool shouldRenderExterior = !Application.isPlaying
            || !isPlayerInSmokeZone
            || isVictory
            || cachedEmergencyDoor == null
            || cachedEmergencyDoor.IsOpen;

        SetExteriorCityVisible(shouldRenderExterior, immediate);

        // Permanent bright daytime lighting on Rendering Layer 2 (Entorno_Ciudad_Exterior) when exterior is visible
        if (outdoorDaylightSun != null)
        {
            if (outdoorDaylightSun.enabled != shouldRenderExterior) outdoorDaylightSun.enabled = shouldRenderExterior;
            if (shouldRenderExterior) outdoorDaylightSun.intensity = exteriorSunIntensity;
        }

        if (outdoorDaylightSkyFill != null)
        {
            if (outdoorDaylightSkyFill.enabled != shouldRenderExterior) outdoorDaylightSkyFill.enabled = shouldRenderExterior;
            if (shouldRenderExterior) outdoorDaylightSkyFill.intensity = exteriorSkyFillIntensity;
        }

        if (isPlayerInSmokeZone)
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = immediate
                ? indoorDarkAmbientColor
                : Color.Lerp(RenderSettings.ambientLight, indoorDarkAmbientColor, lerpFactor);
            RenderSettings.reflectionIntensity = immediate
                ? indoorReflectionIntensity
                : Mathf.Lerp(RenderSettings.reflectionIntensity, indoorReflectionIntensity, lerpFactor);

            if (directionalLight != null)
            {
                directionalLight.intensity = immediate
                    ? indoorDirectionalLightIntensity
                    : Mathf.Lerp(directionalLight.intensity, indoorDirectionalLightIntensity, lerpFactor);
            }
        }
        else
        {
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
            RenderSettings.ambientIntensity = immediate
                ? 1.0f
                : Mathf.Lerp(RenderSettings.ambientIntensity, 1.0f, lerpFactor);
            RenderSettings.reflectionIntensity = immediate
                ? 1.0f
                : Mathf.Lerp(RenderSettings.reflectionIntensity, 1.0f, lerpFactor);

            if (directionalLight != null)
            {
                directionalLight.intensity = immediate
                    ? outdoorDirectionalLightIntensity
                    : Mathf.Lerp(directionalLight.intensity, outdoorDirectionalLightIntensity, lerpFactor);
            }
        }
    }

    private void SetExteriorCityVisible(bool visible, bool force)
    {
        if (!force && exteriorVisibilityInitialized && lastExteriorVisibleState == visible)
        {
            return;
        }

        if (cachedExteriorCityRenderers == null || cachedExteriorCityRenderers.Length == 0)
        {
            return;
        }

        exteriorVisibilityInitialized = true;
        lastExteriorVisibleState = visible;

        for (int i = 0; i < cachedExteriorCityRenderers.Length; i++)
        {
            Renderer r = cachedExteriorCityRenderers[i];
            if (r != null && r.enabled != visible)
            {
                r.enabled = visible;
            }
        }
    }

    /// <summary>
    /// Pins the World Space Canvases (top-left Life/Oxygen bar and top-right Evacuation Stopwatch)
    /// to the player's camera view.
    /// </summary>
    public void UpdateHudPlacement()
    {
        if (playerCamera == null)
        {
            return;
        }

        if (hudCanvas != null)
        {
            if (cachedHudCanvasRect == null) cachedHudCanvasRect = hudCanvas.GetComponent<RectTransform>();
            if (cachedHudCanvasRect != null)
            {
                cachedHudCanvasRect.pivot = new Vector2(0f, 1f);
            }

            Vector3 targetWorldPos = playerCamera.ViewportToWorldPoint(new Vector3(viewportX, viewportY, hudDistance));
            hudCanvas.transform.position = targetWorldPos;
            hudCanvas.transform.rotation = playerCamera.transform.rotation;
        }

        if (timerHudCanvas != null)
        {
            if (cachedTimerHudCanvasRect == null) cachedTimerHudCanvasRect = timerHudCanvas.GetComponent<RectTransform>();
            if (cachedTimerHudCanvasRect != null)
            {
                cachedTimerHudCanvasRect.pivot = new Vector2(1f, 1f);
            }

            Vector3 timerWorldPos = playerCamera.ViewportToWorldPoint(new Vector3(timerViewportX, timerViewportY, hudDistance));
            timerHudCanvas.transform.position = timerWorldPos;
            timerHudCanvas.transform.rotation = playerCamera.transform.rotation;
        }

        if (toastCanvas != null && toastCanvas.enabled)
        {
            Vector3 toastWorldPos = playerCamera.ViewportToWorldPoint(new Vector3(0.50f, 0.86f, hudDistance));
            toastCanvas.transform.position = toastWorldPos;
            toastCanvas.transform.rotation = playerCamera.transform.rotation;
        }
    }

    /// <summary>
    /// Displays a non-blocking World Space notification banner in the upper-center of the VR HUD
    /// (used for voice command confirmations, proximity hints, and goal requirements).
    /// </summary>
    public void ShowHudNotification(string message, bool isSuccess, float duration = 3.2f)
    {
        if (!Application.isPlaying || playerCamera == null || string.IsNullOrEmpty(message))
        {
            return;
        }

        EnsureToastCanvasCreated();
        if (toastCanvas == null || toastMessageText == null)
        {
            return;
        }

        toastMessageText.text = message;
        Color accent = isSuccess
            ? new Color(0.18f, 0.92f, 0.48f, 0.96f)
            : new Color(1.0f, 0.62f, 0.10f, 0.96f);

        if (toastBorderImage != null)
        {
            toastBorderImage.color = accent;
        }
        toastMessageText.color = isSuccess
            ? new Color(0.88f, 1.0f, 0.92f, 1.0f)
            : new Color(1.0f, 0.92f, 0.76f, 1.0f);

        toastTotalDuration = Mathf.Max(0.8f, duration);
        toastRemainingTime = toastTotalDuration;
        if (toastCanvasGroup != null)
        {
            toastCanvasGroup.alpha = 1f;
        }
        toastCanvas.enabled = true;
        UpdateHudPlacement();
    }

    public void HideHudNotificationImmediate()
    {
        toastRemainingTime = 0f;
        if (toastCanvas != null && toastCanvas.enabled)
        {
            toastCanvas.enabled = false;
        }
    }

    private void UpdateHudNotificationToast(float dt)
    {
        if (toastCanvas == null || !toastCanvas.enabled)
        {
            return;
        }

        toastRemainingTime -= dt;
        if (toastRemainingTime <= 0f)
        {
            toastCanvas.enabled = false;
            return;
        }

        if (toastCanvasGroup != null)
        {
            float fadeWindow = 0.55f;
            toastCanvasGroup.alpha = toastRemainingTime < fadeWindow
                ? Mathf.Clamp01(toastRemainingTime / fadeWindow)
                : 1f;
        }
    }

    private void EnsureToastCanvasCreated()
    {
        if (toastCanvas != null)
        {
            return;
        }

        if (playerCamera == null)
        {
            playerCamera = Camera.main;
            if (playerCamera == null) return;
        }

        Transform existing = playerCamera.transform.Find("VoiceStatusToastCanvas");
        if (existing != null)
        {
            toastCanvas = existing.GetComponent<Canvas>();
            toastCanvasGroup = existing.GetComponent<CanvasGroup>();
            Transform bTr = existing.Find("ToastBorder");
            if (bTr != null)
            {
                toastBorderImage = bTr.GetComponent<Image>();
                Transform bgTr = bTr.Find("ToastBg");
                if (bgTr != null) toastBgImage = bgTr.GetComponent<Image>();
            }
            toastMessageText = existing.GetComponentInChildren<TMP_Text>(true);
            return;
        }

        GameObject canvasGo = new GameObject("VoiceStatusToastCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        canvasGo.transform.SetParent(playerCamera.transform, false);
        toastCanvas = canvasGo.GetComponent<Canvas>();
        toastCanvas.renderMode = RenderMode.WorldSpace;
        toastCanvas.sortingOrder = 48;
        toastCanvasGroup = canvasGo.GetComponent<CanvasGroup>();
        toastCanvasGroup.interactable = false;
        toastCanvasGroup.blocksRaycasts = false;

        RectTransform crt = canvasGo.GetComponent<RectTransform>();
        crt.sizeDelta = new Vector2(540f, 64f);
        crt.pivot = new Vector2(0.5f, 0.5f);
        canvasGo.transform.localScale = new Vector3(0.00075f, 0.00075f, 0.00075f);

        GameObject borderGo = new GameObject("ToastBorder", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        borderGo.transform.SetParent(canvasGo.transform, false);
        RectTransform brt = borderGo.GetComponent<RectTransform>();
        brt.anchorMin = Vector2.zero;
        brt.anchorMax = Vector2.one;
        brt.offsetMin = Vector2.zero;
        brt.offsetMax = Vector2.zero;
        toastBorderImage = borderGo.GetComponent<Image>();
        toastBorderImage.raycastTarget = false;
        toastBorderImage.color = new Color(1.0f, 0.62f, 0.10f, 0.96f);

        GameObject bgGo = new GameObject("ToastBg", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        bgGo.transform.SetParent(borderGo.transform, false);
        RectTransform bgrt = bgGo.GetComponent<RectTransform>();
        bgrt.anchorMin = Vector2.zero;
        bgrt.anchorMax = Vector2.one;
        bgrt.offsetMin = new Vector2(3f, 3f);
        bgrt.offsetMax = new Vector2(-3f, -3f);
        toastBgImage = bgGo.GetComponent<Image>();
        toastBgImage.raycastTarget = false;
        toastBgImage.color = new Color(0.10f, 0.08f, 0.09f, 0.92f);

        GameObject txtGo = new GameObject("ToastText", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        txtGo.transform.SetParent(bgGo.transform, false);
        RectTransform trt = txtGo.GetComponent<RectTransform>();
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = new Vector2(12f, 4f);
        trt.offsetMax = new Vector2(-12f, -4f);
        toastMessageText = txtGo.GetComponent<TextMeshProUGUI>();
        toastMessageText.raycastTarget = false;
        if (oxygenStatusText != null && oxygenStatusText.font != null)
        {
            toastMessageText.font = oxygenStatusText.font;
        }
        toastMessageText.fontSize = 18f;
        toastMessageText.fontStyle = FontStyles.Bold;
        toastMessageText.alignment = TextAlignmentOptions.Center;
        toastMessageText.textWrappingMode = TextWrappingModes.Normal;

        toastCanvas.enabled = false;
    }

    /// <summary>
    /// Resets the evacuation stopwatch to 00:00.00 and starts counting immediately.
    /// </summary>
    [ContextMenu("Reset Evacuation Stopwatch (00:00.00)")]
    public void ResetEvacuationTimer()
    {
        elapsedEvacuationTime = 0f;
        hasEvacuatedOutside = false;
        isEvacuationTimerRunning = true;
        lastDisplayedCentiseconds = -1;
        UpdateEvacuationTimerVisuals(true);
    }

    /// <summary>
    /// Formats a duration in seconds as MM:SS.cc (e.g., 01:06.49).
    /// </summary>
    public static string FormatEvacuationTime(float timeSeconds)
    {
        float clamped = Mathf.Max(0f, timeSeconds);
        int totalCentiseconds = Mathf.FloorToInt(clamped * 100f);
        int centiseconds = totalCentiseconds % 100;
        int totalSeconds = totalCentiseconds / 100;
        int seconds = totalSeconds % 60;
        int minutes = Mathf.Min(99, totalSeconds / 60);
        return string.Format("{0:00}:{1:00}.{2:00}", minutes, seconds, centiseconds);
    }

    private void CacheSevenSegmentReferences()
    {
        if (timerHudCanvas == null)
        {
            return;
        }

        if (timerDigitSegments != null && timerDigitSegments.Length == 6 && timerDigitSegments[0] != null && timerDigitSegments[0][0] != null)
        {
            return;
        }

        Transform innerBg = timerHudCanvas.transform.Find("TimerBorderFrame/TimerInnerBackground");
        if (innerBg == null)
        {
            return;
        }

        string[] digitNames = new string[6] { "Digit_M1", "Digit_M0", "Digit_S1", "Digit_S0", "Digit_C1", "Digit_C0" };
        timerDigitSegments = new Image[6][];
        for (int d = 0; d < 6; d++)
        {
            timerDigitSegments[d] = new Image[7];
            Transform digitTr = innerBg.Find(digitNames[d]);
            if (digitTr != null)
            {
                for (int s = 0; s < 7; s++)
                {
                    Transform segTr = digitTr.Find("Seg_" + s);
                    if (segTr != null)
                    {
                        timerDigitSegments[d][s] = segTr.GetComponent<Image>();
                    }
                }
            }
        }

        string[] punctNames = new string[3] { "Colon_Top", "Colon_Bottom", "Decimal_Dot" };
        timerPunctuationImages = new Image[3];
        for (int p = 0; p < 3; p++)
        {
            Transform pTr = innerBg.Find(punctNames[p]);
            if (pTr != null)
            {
                timerPunctuationImages[p] = pTr.GetComponent<Image>();
            }
        }
    }

    /// <summary>
    /// Updates the 7-segment digital stopwatch display in the top-right corner (MM:SS.cc).
    /// </summary>
    public void UpdateEvacuationTimerVisuals(bool forceRefresh)
    {
        if (timerHudCanvas == null)
        {
            return;
        }

        CacheSevenSegmentReferences();

        float clamped = Mathf.Max(0f, elapsedEvacuationTime);
        int totalCentiseconds = Mathf.FloorToInt(clamped * 100f);
        if (!forceRefresh && totalCentiseconds == lastDisplayedCentiseconds)
        {
            return;
        }
        lastDisplayedCentiseconds = totalCentiseconds;

        int centiseconds = totalCentiseconds % 100;
        int totalSeconds = totalCentiseconds / 100;
        int seconds = totalSeconds % 60;
        int minutes = Mathf.Min(99, totalSeconds / 60);

        cachedTimerDigits[0] = minutes / 10;
        cachedTimerDigits[1] = minutes % 10;
        cachedTimerDigits[2] = seconds / 10;
        cachedTimerDigits[3] = seconds % 10;
        cachedTimerDigits[4] = centiseconds / 10;
        cachedTimerDigits[5] = centiseconds % 10;

        if (timerDigitSegments != null)
        {
            for (int d = 0; d < 6; d++)
            {
                Image[] segs = timerDigitSegments[d];
                if (segs == null) continue;
                byte mask = SevenSegmentDigitMasks[Mathf.Clamp(cachedTimerDigits[d], 0, 9)];
                for (int s = 0; s < 7; s++)
                {
                    if (segs[s] != null)
                    {
                        bool isLit = (mask & (1 << s)) != 0;
                        segs[s].color = isLit ? timerActiveSegmentColor : timerInactiveSegmentColor;
                    }
                }
            }
        }

        if (timerPunctuationImages != null)
        {
            for (int p = 0; p < timerPunctuationImages.Length; p++)
            {
                if (timerPunctuationImages[p] != null)
                {
                    timerPunctuationImages[p].color = timerActiveSegmentColor;
                }
            }
        }

        if (timerReadoutText != null)
        {
            timerReadoutText.text = string.Format("{0:00}:{1:00}.{2:00}", minutes, seconds, centiseconds);
        }
    }

    /// <summary>
    /// Updates the fill bar, color gradient, border color, and status text.
    /// </summary>
    public void UpdateHudVisuals()
    {
        float ratio = OxygenNormalized;

        Color activeColor;
        if (ratio > 0.5f)
        {
            float t = (ratio - 0.5f) / 0.5f;
            activeColor = Color.Lerp(cautionColor, healthyColor, t);
        }
        else
        {
            float t = Mathf.Clamp01(ratio / 0.5f);
            activeColor = Color.Lerp(criticalColor, cautionColor, t);
        }

        if (oxygenFillImage != null)
        {
            oxygenFillImage.fillAmount = ratio;
            oxygenFillImage.color = activeColor;
        }

        if (borderImage != null)
        {
            Color border = new Color(activeColor.r, activeColor.g, activeColor.b, 0.95f);
            if (Application.isPlaying && CurrentFireBurnIntensity > 0.05f)
            {
                // The life bar border glows / flickers orange-red while the fire is burning the player.
                float flicker = 0.65f + 0.35f * Mathf.PerlinNoise(Time.time * 9f, 0.37f);
                float k = Mathf.Clamp01(CurrentFireBurnIntensity * 1.4f) * flicker;
                border = Color.Lerp(border, new Color(1f, 0.35f, 0.05f, 0.98f), k);
            }
            borderImage.color = border;
        }

        if (oxygenStatusText != null)
        {
            int pct = Mathf.CeilToInt(ratio * 100f);
            int state = ratio <= 0f
                ? 0
                : (currentSmokeIntensity <= 0.001f
                    ? 1
                    : (!isPlayerInSmokeZone
                        ? 2
                        : (ratio <= 0.25f ? 3 : 4)));

            if (!Application.isPlaying || pct != lastDisplayedOxygenPct || state != lastDisplayedOxygenState)
            {
                lastDisplayedOxygenPct = pct;
                lastDisplayedOxygenState = state;

                switch (state)
                {
                    case 0:
                        oxygenStatusText.text = "¡SIN OXÍGENO! 0%";
                        break;
                    case 1:
                        oxygenStatusText.text = string.Format("HUMO DISIPADO · VIDA {0}%", pct);
                        break;
                    case 2:
                        oxygenStatusText.text = string.Format("FUERA DE OFICINA · VIDA {0}%", pct);
                        break;
                    case 3:
                        oxygenStatusText.text = string.Format("¡ASFIXIA POR HUMO! {0}%", pct);
                        break;
                    default:
                        oxygenStatusText.text = string.Format("VIDA / OXÍGENO {0}%", pct);
                        break;
                }
            }
        }
    }
}
