using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Attachment;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Controls the pressurized smoke/chemical spray emission, 3D spatial spray audio,
/// chemical tank depletion, low-pressure spray force/audio reduction, and World Space HUD
/// for a fire extinguisher integrated with Unity 6 (URP) and XR Interaction Toolkit 3.x.
/// </summary>
[DisallowMultipleComponent]
public class ExtinguisherController : MonoBehaviour
{
    [Header("Particle System")]
    [Tooltip("Reference to the StylizedSmokeVFX ParticleSystem component.")]
    [SerializeField]
    private ParticleSystem smokeParticles;

    [Header("Grab Feedback VFX (Yellow Sparkles)")]
    [Tooltip("ParticleSystem of small yellow particles surrounding the extinguisher when grabbed.")]
    [SerializeField]
    private ParticleSystem grabFeedbackParticles;

    [Tooltip("Immediate burst of yellow sparkles emitted right when the extinguisher is grabbed.")]
    [Range(0, 120)]
    [SerializeField]
    private int grabInitialBurstCount = 55;

    [Tooltip("Maximum duration in seconds that the grab sparkle particles remain visible.")]
    [Range(0.2f, 3f)]
    [SerializeField]
    private float grabParticlesMaxDuration = 1.0f;

    [Tooltip("If true, keeps emitting soft yellow sparkles around the extinguisher while it is held.")]
    [SerializeField]
    private bool keepGrabParticlesWhileHeld = false;

    [Header("Articulated Hose / Nozzle Physics")]
    [Tooltip("Physics controller that lifts the hose/nozzle while spraying and drops it under gravity when stopped.")]
    [SerializeField]
    private ExtinguisherNozzlePhysics nozzlePhysics;

    [Header("Spray Detection Trigger (Optional)")]
    [Tooltip("Optional trigger collider along the nozzle spray cone. Activated while spraying.")]
    [SerializeField]
    private Collider sprayTrigger;

    [Header("XR Interaction Toolkit (Optional)")]
    [Tooltip("Reference to the XRGrabInteractable on this object. Auto-cached if left unassigned.")]
    [SerializeField]
    private XRGrabInteractable grabInteractable;

    [Header("Spray Audio (3D Sound)")]
    [Tooltip("AudioSource playing the pressurized spray sound while the extinguisher is active.")]
    [SerializeField]
    private AudioSource sprayAudioSource;

    [Tooltip("AudioClip for the extinguisher spray (Assets/Audio/ExtintorAudio.wav).")]
    [SerializeField]
    private AudioClip sprayAudioClip;

    [Tooltip("Base audio volume at normal extinguisher pressure.")]
    [Range(0.1f, 1f)]
    [SerializeField]
    private float baseAudioVolume = 0.90f;

    [Tooltip("Minimum audio volume when chemical pressure is critically low.")]
    [Range(0.05f, 1f)]
    [SerializeField]
    private float minLowPressureVolume = 0.35f;

    [Tooltip("Minimum audio pitch when chemical pressure is critically low.")]
    [Range(0.5f, 1f)]
    [SerializeField]
    private float minLowPressurePitch = 0.78f;

    [Tooltip("Offset in seconds to skip initial silence at the very beginning of the audio clip.")]
    [SerializeField]
    private float audioStartOffset = 0.14f;

    [Tooltip("Loop sustain offset in seconds so continuous spraying loops seamlessly without silent gaps.")]
    [SerializeField]
    private float audioLoopSustainOffset = 0.30f;

    [Header("Chemical Tank & Depletion")]
    [Tooltip("Maximum chemical charge of the extinguisher.")]
    [SerializeField]
    private float maxChemical = 250f;

    [Tooltip("Current remaining chemical charge.")]
    [SerializeField]
    private float currentChemical = 250f;

    [Tooltip("Chemical units consumed per second of continuous spraying.")]
    [SerializeField]
    private float consumptionRate = 6.5f;

    [Tooltip("True while the extinguisher is actively spraying chemical.")]
    [SerializeField]
    private bool isSpraying = false;

    [Header("Low-Chemical Force Reduction")]
    [Tooltip("Normalized threshold (0-1) below which the spray progressively loses force and reach.")]
    [Range(0.05f, 0.5f)]
    [SerializeField]
    private float lowChemicalThreshold = 0.30f;

    [Tooltip("Minimum particle speed multiplier when chemical is critically low.")]
    [Range(0.1f, 1f)]
    [SerializeField]
    private float minSpeedMultiplier = 0.25f;

    [Tooltip("Minimum particle emission rate multiplier when chemical is critically low.")]
    [Range(0.05f, 1f)]
    [SerializeField]
    private float minEmissionMultiplier = 0.18f;

    [Tooltip("Minimum particle size multiplier when chemical is critically low.")]
    [Range(0.2f, 1f)]
    [SerializeField]
    private float minSizeMultiplier = 0.55f;

    [Tooltip("Minimum spray trigger distance/reach multiplier when chemical is critically low.")]
    [Range(0.2f, 1f)]
    [SerializeField]
    private float minRangeMultiplier = 0.35f;

    [Header("World Space HUD")]
    [Tooltip("World Space Canvas displaying the remaining chemical bar above the extinguisher.")]
    [SerializeField]
    private Canvas hudCanvas;

    [Tooltip("Filled UI Image representing the orange chemical bar.")]
    [SerializeField]
    private Image chemicalFillImage;

    [Tooltip("Optional TextMeshPro label displaying percentage or low/empty status.")]
    [SerializeField]
    private TMP_Text chemicalStatusText;

    [Tooltip("If true, the HUD only shows while the extinguisher is grabbed or actively spraying.")]
    [SerializeField]
    private bool showHudOnlyWhenGrabbed = true;

    [Tooltip("If true, the HUD rotates smoothly to face the player's Main Camera.")]
    [SerializeField]
    private bool billboardHudToCamera = true;

    [Tooltip("Local anchor point on the extinguisher where the HUD floats.")]
    [SerializeField]
    private Vector3 hudLocalAnchor = new Vector3(0f, 0f, 0.42f);

    [Tooltip("Small offset in meters toward the camera to prevent clipping into nearby walls or the handle.")]
    [SerializeField]
    private float hudCameraPullOffset = 0.03f;

    [Tooltip("Bar color when chemical charge is normal (> lowChemicalThreshold).")]
    [SerializeField]
    private Color fullChemicalColor = new Color(1.0f, 0.53f, 0.05f, 1.0f);

    [Tooltip("Bar color when chemical charge is critically low.")]
    [SerializeField]
    private Color lowChemicalColor = new Color(0.95f, 0.18f, 0.05f, 1.0f);

    // Cached initial particle and trigger baselines for force modulation
    private bool baselinesCached;
    private float baseSpeedMin = 4f;
    private float baseSpeedMax = 6f;
    private ParticleSystemCurveMode baseSpeedMode = ParticleSystemCurveMode.TwoConstants;
    private float baseSizeMin = 1.4f;
    private float baseSizeMax = 1.8f;
    private ParticleSystemCurveMode baseSizeMode = ParticleSystemCurveMode.TwoConstants;
    private float baseEmissionRate = 110f;
    private Vector3 baseTriggerLocalPos = new Vector3(0f, 0f, 1.2f);
    private Vector3 baseTriggerLocalScale = Vector3.one;
    private static Sprite fallbackWhiteSprite;
    private bool sprayOutputActive = false;
    private float sprayActiveElapsed = 0f;
    private bool isHeldTriggerSpraying = false;
    private Rigidbody cachedRigidbody;
    private BoxCollider floorGrabAssistCollider;
    private GameObject cachedXrSimulatorObj;
    private PlayerSmokeHealthHUD cachedPlayerHud;
    private Camera cachedMainCamera;
    private bool environmentCollisionsIgnored = false;
    private Collider[] solidBodyColliders;
    private CharacterController playerCharacterController;
    private bool ignoringPlayerCharacterCollision = false;
    private int lastDisplayedChemicalPct = -1;
    private int lastDisplayedChemicalState = -1;
    private const float MaxNozzleLiftWaitSeconds = 0.12f;

    // Initial wall-bracket resting pose cache & PhysX synchronization
    private bool initialPoseCached = false;
    private Vector3 initialWorldPosition;
    private Quaternion initialWorldRotation;
    private Vector3 initialLocalScale;
    private Transform initialParent;
    private bool isSeatedOnWallBracket = true;
    private static readonly FieldInfo DetachInLateUpdateField = typeof(XRGrabInteractable).GetField("m_DetachInLateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);

    #region Properties
    public ParticleSystem SmokeParticles
    {
        get => smokeParticles;
        set => smokeParticles = value;
    }

    public ParticleSystem FoamParticles
    {
        get => smokeParticles;
        set => smokeParticles = value;
    }

    public ParticleSystem GrabFeedbackParticles
    {
        get => grabFeedbackParticles;
        set => grabFeedbackParticles = value;
    }

    public ExtinguisherNozzlePhysics NozzlePhysics
    {
        get => nozzlePhysics;
        set => nozzlePhysics = value;
    }

    public XRGrabInteractable GrabInteractable
    {
        get => grabInteractable;
        set => grabInteractable = value;
    }

    public Collider SprayTrigger
    {
        get => sprayTrigger;
        set => sprayTrigger = value;
    }

    public AudioSource SprayAudioSource
    {
        get => sprayAudioSource;
        set => sprayAudioSource = value;
    }

    public float MaxChemical
    {
        get => maxChemical;
        set => maxChemical = Mathf.Max(0.01f, value);
    }

    public float CurrentChemical => currentChemical;

    public float ChemicalNormalized => maxChemical > 0f ? Mathf.Clamp01(currentChemical / maxChemical) : 0f;

    public bool IsDepleted => currentChemical <= 0f;

    public bool IsSpraying => isSpraying;

    public float CurrentSprayForceMultiplier { get; private set; } = 1f;
    #endregion

    private void Awake()
    {
        cachedRigidbody = GetComponent<Rigidbody>();
        CacheInitialBracketPose();
        isSeatedOnWallBracket = true;

        if (grabInteractable == null)
        {
            grabInteractable = GetComponent<XRGrabInteractable>();
        }

        if (nozzlePhysics == null)
        {
            nozzlePhysics = GetComponentInChildren<ExtinguisherNozzlePhysics>(true);
        }

        if (nozzlePhysics != null)
        {
            nozzlePhysics.SetPressurized(false, 0f);
        }

        ConfigureReliableGrabAndPhysics();

        if (grabFeedbackParticles == null)
        {
            Transform sparklesTr = transform.Find("GrabSparklesVFX");
            if (sparklesTr != null)
            {
                grabFeedbackParticles = sparklesTr.GetComponent<ParticleSystem>();
            }
        }

        if (grabFeedbackParticles != null)
        {
            var grabMain = grabFeedbackParticles.main;
            grabMain.playOnAwake = false;
            grabFeedbackParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (smokeParticles == null)
        {
            var particleSystems = GetComponentsInChildren<ParticleSystem>(true);
            foreach (var ps in particleSystems)
            {
                if (ps != grabFeedbackParticles)
                {
                    smokeParticles = ps;
                    break;
                }
            }
        }

        if (sprayTrigger == null)
        {
            var triggers = GetComponentsInChildren<Collider>(true);
            foreach (var col in triggers)
            {
                if (col.isTrigger && col.gameObject != gameObject)
                {
                    sprayTrigger = col;
                    break;
                }
            }
        }

        if (sprayTrigger != null)
        {
            sprayTrigger.enabled = false;
        }

        if (smokeParticles != null && smokeParticles.isPlaying)
        {
            smokeParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (sprayAudioSource == null)
        {
            sprayAudioSource = GetComponentInChildren<AudioSource>(true);
        }

        if (sprayAudioSource != null)
        {
            sprayAudioSource.playOnAwake = false;
            sprayAudioSource.loop = true;
            if (sprayAudioClip != null && sprayAudioSource.clip == null)
            {
                sprayAudioSource.clip = sprayAudioClip;
            }
            if (sprayAudioSource.isPlaying)
            {
                sprayAudioSource.Stop();
            }
        }

        if (maxChemical <= 0f)
        {
            maxChemical = 250f;
        }
        currentChemical = Mathf.Clamp(currentChemical <= 0f ? maxChemical : currentChemical, 0f, maxChemical);

        CacheBaselines();
        AutoBindHudReferences();
        EnsureFillImageSprite();
        UpdateSprayForce();
        UpdateHudVisuals();
        UpdateHudVisibility();
    }

    private void Start()
    {
        if (Application.isPlaying)
        {
            IgnoreFloorGrabAssistEnvironmentCollisions();
            SetFloorGrabAssistActive(grabInteractable == null || !grabInteractable.isSelected);
        }
    }

    private void ConfigureReliableGrabAndPhysics()
    {
        if (cachedRigidbody != null)
        {
            cachedRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            cachedRigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            cachedRigidbody.linearDamping = Mathf.Max(0.25f, cachedRigidbody.linearDamping);
            cachedRigidbody.angularDamping = Mathf.Max(1.85f, cachedRigidbody.angularDamping);
        }

        Transform assistTr = transform.Find("FloorGrabAssistCollider");
        if (assistTr != null)
        {
            floorGrabAssistCollider = assistTr.GetComponent<BoxCollider>();
        }

        if (grabInteractable != null)
        {
            grabInteractable.farAttachMode = InteractableFarAttachMode.Near;
            grabInteractable.useDynamicAttach = false;
            grabInteractable.matchAttachPosition = true;
            grabInteractable.matchAttachRotation = true;

            for (int i = grabInteractable.colliders.Count - 1; i >= 0; i--)
            {
                if (grabInteractable.colliders[i] == null)
                {
                    grabInteractable.colliders.RemoveAt(i);
                }
            }

            if (floorGrabAssistCollider != null && !grabInteractable.colliders.Contains(floorGrabAssistCollider))
            {
                grabInteractable.colliders.Add(floorGrabAssistCollider);
            }
        }
    }

    private void IgnoreFloorGrabAssistEnvironmentCollisions()
    {
        if (environmentCollisionsIgnored || floorGrabAssistCollider == null)
        {
            return;
        }

        Collider[] allSceneColliders = Object.FindObjectsByType<Collider>(FindObjectsInactive.Include);
        for (int i = 0; i < allSceneColliders.Length; i++)
        {
            Collider other = allSceneColliders[i];
            if (other == null || other == floorGrabAssistCollider || other.isTrigger)
            {
                continue;
            }
            Physics.IgnoreCollision(floorGrabAssistCollider, other, true);
        }
        environmentCollisionsIgnored = true;
    }

    private void SetFloorGrabAssistActive(bool active)
    {
        if (floorGrabAssistCollider != null && floorGrabAssistCollider.enabled != active)
        {
            floorGrabAssistCollider.enabled = active;
        }
    }

    private void EnsureSolidBodyCollidersCached()
    {
        if (solidBodyColliders != null && solidBodyColliders.Length > 0)
        {
            return;
        }

        List<Collider> list = new List<Collider>();
        foreach (var col in GetComponentsInChildren<Collider>(true))
        {
            if (col != null && !col.isTrigger && col != floorGrabAssistCollider)
            {
                list.Add(col);
            }
        }
        solidBodyColliders = list.ToArray();
    }

    private void SetIgnorePlayerCharacterCollision(bool ignore)
    {
        EnsureSolidBodyCollidersCached();
        if (playerCharacterController == null)
        {
            playerCharacterController = Object.FindAnyObjectByType<CharacterController>();
        }

        if (playerCharacterController == null || solidBodyColliders == null)
        {
            return;
        }

        for (int i = 0; i < solidBodyColliders.Length; i++)
        {
            if (solidBodyColliders[i] != null)
            {
                Physics.IgnoreCollision(solidBodyColliders[i], playerCharacterController, ignore);
            }
        }
        ignoringPlayerCharacterCollision = ignore;
    }

    private void TryRestorePlayerCharacterCollisionWhenClear()
    {
        if (playerCharacterController == null || solidBodyColliders == null)
        {
            ignoringPlayerCharacterCollision = false;
            return;
        }

        Bounds playerBounds = playerCharacterController.bounds;
        playerBounds.Expand(0.15f);

        for (int i = 0; i < solidBodyColliders.Length; i++)
        {
            Collider col = solidBodyColliders[i];
            if (col != null && col.enabled && col.bounds.Intersects(playerBounds))
            {
                return;
            }
        }

        SetIgnorePlayerCharacterCollision(false);
    }

    private void OnEnable()
    {
        if (Application.isPlaying)
        {
            ConfigureReliableGrabAndPhysics();
            IgnoreFloorGrabAssistEnvironmentCollisions();
        }

        if (grabInteractable != null)
        {
            grabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            grabInteractable.selectEntered.AddListener(OnSelectEntered);
            grabInteractable.selectExited.RemoveListener(OnSelectExited);
            grabInteractable.selectExited.AddListener(OnSelectExited);

            grabInteractable.activated.RemoveListener(OnActivated);
            if (grabInteractable.activated.GetPersistentEventCount() == 0)
            {
                grabInteractable.activated.AddListener(OnActivated);
            }

            grabInteractable.deactivated.RemoveListener(OnDeactivated);
            if (grabInteractable.deactivated.GetPersistentEventCount() == 0)
            {
                grabInteractable.deactivated.AddListener(OnDeactivated);
            }
        }

        SetFloorGrabAssistActive(grabInteractable == null || !grabInteractable.isSelected);
        UpdateHudVisibility();
    }

    private void OnDisable()
    {
        if (grabInteractable != null)
        {
            grabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            grabInteractable.selectExited.RemoveListener(OnSelectExited);
            grabInteractable.activated.RemoveListener(OnActivated);
            grabInteractable.deactivated.RemoveListener(OnDeactivated);
        }

        isHeldTriggerSpraying = false;

        if (sprayAudioSource != null && sprayAudioSource.isPlaying)
        {
            sprayAudioSource.Stop();
        }

        StopGrabFeedbackParticles();

        if (nozzlePhysics != null)
        {
            nozzlePhysics.SetPressurized(false, 0f);
        }
    }

    private void FixedUpdate()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        bool isHeld = grabInteractable != null && grabInteractable.isSelected;
        if (isHeld)
        {
            isSeatedOnWallBracket = false;
            if (!ignoringPlayerCharacterCollision)
            {
                SetIgnorePlayerCharacterCollision(true);
            }
            return;
        }

        if (ignoringPlayerCharacterCollision)
        {
            TryRestorePlayerCharacterCollisionWhenClear();
        }

        // Keep the extinguisher stably seated on its initial wall bracket until the player grabs it
        if (isSeatedOnWallBracket && initialPoseCached)
        {
            if (cachedRigidbody != null)
            {
                if (!cachedRigidbody.isKinematic)
                {
                    cachedRigidbody.linearVelocity = Vector3.zero;
                    cachedRigidbody.angularVelocity = Vector3.zero;
                }
                cachedRigidbody.position = initialWorldPosition;
                cachedRigidbody.rotation = initialWorldRotation;
            }
            transform.SetPositionAndRotation(initialWorldPosition, initialWorldRotation);
            return;
        }

        // Safety recovery: prevent extinguisher from ever tunneling below the floor
        if (transform.position.y < -0.05f)
        {
            Vector3 safePos = transform.position;
            safePos.y = 0.14f;
            transform.position = safePos;
            if (cachedRigidbody != null)
            {
                if (!cachedRigidbody.isKinematic)
                {
                    cachedRigidbody.linearVelocity = Vector3.zero;
                    cachedRigidbody.angularVelocity = Vector3.zero;
                }
                cachedRigidbody.position = safePos;
            }
        }
    }

    private void SyncHeldTriggerSprayState()
    {
        if (grabInteractable == null || !grabInteractable.isSelected)
        {
            if (isHeldTriggerSpraying)
            {
                isHeldTriggerSpraying = false;
                if (isSpraying)
                {
                    StopSpraying();
                }
            }
            return;
        }

        bool foundInputInteractor = false;
        bool triggerPressed = false;
        var selecting = grabInteractable.interactorsSelecting;
        for (int i = 0; i < selecting.Count; i++)
        {
            if (selecting[i] is XRBaseInputInteractor inputInteractor && inputInteractor.activateInput != null)
            {
                foundInputInteractor = true;
                if (inputInteractor.activateInput.ReadIsPerformed() || inputInteractor.activateInput.ReadValue() > 0.25f)
                {
                    triggerPressed = true;
                    break;
                }
            }
        }

        // In XR Device Simulator on PC, if the player grabbed the extinguisher and released LeftShift/Space,
        // XRDeviceSimulator stops forwarding Mouse Left Click to the controller's TriggerButton.
        // Allow direct Mouse Left Click to spray while holding the extinguisher (unless an overlay panel is open).
        if (!triggerPressed)
        {
            if (cachedXrSimulatorObj == null)
            {
                cachedXrSimulatorObj = GameObject.Find("XR Device Simulator");
            }
            if (cachedPlayerHud == null)
            {
                cachedPlayerHud = Object.FindAnyObjectByType<PlayerSmokeHealthHUD>();
            }

            bool simulatorActive = cachedXrSimulatorObj != null && cachedXrSimulatorObj.activeInHierarchy;
            bool menuPanelOpen = cachedPlayerHud != null && (cachedPlayerHud.IsIntroActive || cachedPlayerHud.IsGameOver || cachedPlayerHud.IsVictory);
            if (simulatorActive && !menuPanelOpen && Mouse.current != null && Mouse.current.leftButton.isPressed)
            {
                foundInputInteractor = true;
                triggerPressed = true;
            }
        }

        if (!foundInputInteractor)
        {
            return;
        }

        if (triggerPressed)
        {
            isHeldTriggerSpraying = true;
            if (!isSpraying && !IsDepleted)
            {
                StartSpraying();
            }
        }
        else if (isHeldTriggerSpraying)
        {
            isHeldTriggerSpraying = false;
            if (isSpraying)
            {
                StopSpraying();
            }
        }
    }

    private void Update()
    {
        SyncHeldTriggerSprayState();

        if (isSpraying)
        {
            if (currentChemical > 0f)
            {
                sprayActiveElapsed += Time.deltaTime;

                if (nozzlePhysics != null)
                {
                    nozzlePhysics.SetPressurized(true, CurrentSprayForceMultiplier);
                }

                if (!sprayOutputActive && (nozzlePhysics == null || nozzlePhysics.IsNozzleReadyToSpray || sprayActiveElapsed >= MaxNozzleLiftWaitSeconds))
                {
                    ActivateSprayOutput();
                }

                if (sprayOutputActive)
                {
                    // Continuous emission watchdog so foam never silently stops while spraying
                    if (smokeParticles != null)
                    {
                        var emission = smokeParticles.emission;
                        if (!emission.enabled) emission.enabled = true;
                        if (!smokeParticles.isPlaying) smokeParticles.Play(true);
                    }
                    if (sprayTrigger != null && !sprayTrigger.enabled)
                    {
                        sprayTrigger.enabled = true;
                    }

                    currentChemical -= consumptionRate * Time.deltaTime;
                    if (currentChemical <= 0f)
                    {
                        currentChemical = 0f;
                        UpdateSprayForce();
                        UpdateHudVisuals();
                        StopSpraying();
                        Debug.Log("[ExtinguisherController] ¡El químico del extintor se ha agotado por completo! Sonido y partículas detenidos.");
                    }
                    else
                    {
                        UpdateSprayForce();
                        UpdateHudVisuals();
                        MaintainSeamlessSprayAudioLoop();
                    }
                }
            }
            else
            {
                StopSpraying();
            }
        }
        else
        {
            if (nozzlePhysics != null && nozzlePhysics.IsPressurized)
            {
                nozzlePhysics.SetPressurized(false, 0f);
            }

            if (sprayAudioSource != null && sprayAudioSource.isPlaying)
            {
                sprayAudioSource.Stop();
            }
        }

        UpdateHudVisibility();
    }

    private void LateUpdate()
    {
        if (!billboardHudToCamera || hudCanvas == null || !hudCanvas.enabled)
        {
            return;
        }

        if (cachedMainCamera == null)
        {
            cachedMainCamera = Camera.main;
            if (cachedMainCamera == null)
            {
                return;
            }
        }

        Camera cam = cachedMainCamera;

        Vector3 anchorWorld = transform.TransformPoint(hudLocalAnchor);
        Vector3 dirFromCamera = anchorWorld - cam.transform.position;
        float dist = dirFromCamera.magnitude;
        if (dist > 0.001f)
        {
            Vector3 forwardDir = dirFromCamera / dist;
            hudCanvas.transform.position = anchorWorld - forwardDir * Mathf.Min(hudCameraPullOffset, dist * 0.4f);

            Vector3 flatForward = new Vector3(forwardDir.x, 0f, forwardDir.z);
            if (flatForward.sqrMagnitude > 0.0001f)
            {
                hudCanvas.transform.rotation = Quaternion.LookRotation(flatForward.normalized, Vector3.up);
            }
            else
            {
                hudCanvas.transform.rotation = Quaternion.LookRotation(forwardDir, Vector3.up);
            }
        }
    }

    private void MaintainSeamlessSprayAudioLoop()
    {
        if (sprayAudioSource == null)
        {
            return;
        }

        if (sprayAudioClip != null && sprayAudioSource.clip != sprayAudioClip)
        {
            sprayAudioSource.clip = sprayAudioClip;
        }

        AudioClip clip = sprayAudioSource.clip;
        if (clip == null)
        {
            return;
        }

        float sustainStart = Mathf.Clamp(audioLoopSustainOffset, 0f, Mathf.Max(0f, clip.length - 0.1f));
        if (!sprayAudioSource.isPlaying)
        {
            sprayAudioSource.time = sustainStart;
            sprayAudioSource.Play();
        }
        else if (sprayAudioSource.time >= clip.length - 0.06f)
        {
            // Jump back into the active spray body to avoid the 0.14s initial silent lead-in on loop
            sprayAudioSource.time = sustainStart;
        }
    }

    private void CacheBaselines()
    {
        if (baselinesCached)
        {
            return;
        }

        if (smokeParticles != null)
        {
            var main = smokeParticles.main;
            baseSpeedMode = main.startSpeed.mode;
            if (baseSpeedMode == ParticleSystemCurveMode.TwoConstants)
            {
                baseSpeedMin = main.startSpeed.constantMin;
                baseSpeedMax = main.startSpeed.constantMax;
            }
            else
            {
                baseSpeedMin = main.startSpeed.constant;
                baseSpeedMax = main.startSpeed.constant;
            }

            baseSizeMode = main.startSize.mode;
            if (baseSizeMode == ParticleSystemCurveMode.TwoConstants)
            {
                baseSizeMin = main.startSize.constantMin;
                baseSizeMax = main.startSize.constantMax;
            }
            else
            {
                baseSizeMin = main.startSize.constant;
                baseSizeMax = main.startSize.constant;
            }

            var emission = smokeParticles.emission;
            baseEmissionRate = emission.rateOverTimeMultiplier > 0f ? emission.rateOverTimeMultiplier : 110f;
        }

        if (sprayTrigger != null)
        {
            baseTriggerLocalPos = sprayTrigger.transform.localPosition;
            baseTriggerLocalScale = sprayTrigger.transform.localScale;
        }

        baselinesCached = true;
    }

    private void AutoBindHudReferences()
    {
        if (hudCanvas == null)
        {
            Transform hudTr = transform.Find("ExtinguisherHUDCanvas");
            if (hudTr != null)
            {
                hudCanvas = hudTr.GetComponent<Canvas>();
            }
            if (hudCanvas == null)
            {
                hudCanvas = GetComponentInChildren<Canvas>(true);
            }
        }

        if (hudCanvas != null)
        {
            if (chemicalFillImage == null)
            {
                Transform fillTr = hudCanvas.transform.Find("BorderFrame/InnerBackground/ChemicalFillBar");
                if (fillTr != null)
                {
                    chemicalFillImage = fillTr.GetComponent<Image>();
                }
            }

            if (chemicalStatusText == null)
            {
                chemicalStatusText = hudCanvas.GetComponentInChildren<TMP_Text>(true);
            }
        }
    }

    private void EnsureFillImageSprite()
    {
        if (chemicalFillImage == null)
        {
            return;
        }

        if (chemicalFillImage.sprite == null)
        {
            if (fallbackWhiteSprite == null)
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                Color[] cols = new Color[] { Color.white, Color.white, Color.white, Color.white };
                tex.SetPixels(cols);
                tex.Apply();
                fallbackWhiteSprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f));
                fallbackWhiteSprite.name = "ProceduralWhiteFillSprite";
            }
            chemicalFillImage.sprite = fallbackWhiteSprite;
        }

        chemicalFillImage.type = Image.Type.Filled;
        chemicalFillImage.fillMethod = Image.FillMethod.Horizontal;
        chemicalFillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
    }

    /// <summary>
    /// Modulates particle speed, size, emission density, spray reach, and audio volume/pitch when chemical is low.
    /// </summary>
    private void UpdateSprayForce()
    {
        CacheBaselines();

        float ratio = ChemicalNormalized;
        float lowFactor = 1f;

        if (ratio <= 0f)
        {
            lowFactor = 0f;
            CurrentSprayForceMultiplier = 0f;
        }
        else if (ratio < lowChemicalThreshold && lowChemicalThreshold > 0.0001f)
        {
            lowFactor = Mathf.Clamp01(ratio / lowChemicalThreshold);
            CurrentSprayForceMultiplier = Mathf.Lerp(minSpeedMultiplier, 1f, lowFactor);
        }
        else
        {
            lowFactor = 1f;
            CurrentSprayForceMultiplier = 1f;
        }

        if (smokeParticles != null)
        {
            float speedMult = Mathf.Lerp(minSpeedMultiplier, 1f, lowFactor);
            float sizeMult = Mathf.Lerp(minSizeMultiplier, 1f, lowFactor);
            float emissionMult = Mathf.Lerp(minEmissionMultiplier, 1f, lowFactor);

            var main = smokeParticles.main;
            if (baseSpeedMode == ParticleSystemCurveMode.TwoConstants)
            {
                main.startSpeed = new ParticleSystem.MinMaxCurve(baseSpeedMin * speedMult, baseSpeedMax * speedMult);
            }
            else
            {
                main.startSpeed = new ParticleSystem.MinMaxCurve(baseSpeedMax * speedMult);
            }

            if (baseSizeMode == ParticleSystemCurveMode.TwoConstants)
            {
                main.startSize = new ParticleSystem.MinMaxCurve(baseSizeMin * sizeMult, baseSizeMax * sizeMult);
            }
            else
            {
                main.startSize = new ParticleSystem.MinMaxCurve(baseSizeMax * sizeMult);
            }

            var emission = smokeParticles.emission;
            emission.rateOverTimeMultiplier = baseEmissionRate * emissionMult;
        }

        if (sprayTrigger != null)
        {
            float rangeMult = Mathf.Lerp(minRangeMultiplier, 1f, lowFactor);
            sprayTrigger.transform.localPosition = new Vector3(
                baseTriggerLocalPos.x,
                baseTriggerLocalPos.y,
                baseTriggerLocalPos.z * rangeMult
            );
            sprayTrigger.transform.localScale = new Vector3(
                baseTriggerLocalScale.x,
                baseTriggerLocalScale.y,
                baseTriggerLocalScale.z * rangeMult
            );
        }

        if (sprayAudioSource != null)
        {
            if (ratio <= 0f)
            {
                sprayAudioSource.volume = 0f;
            }
            else
            {
                sprayAudioSource.volume = Mathf.Lerp(minLowPressureVolume, baseAudioVolume, lowFactor);
                sprayAudioSource.pitch = Mathf.Lerp(minLowPressurePitch, 1f, lowFactor);
            }
        }
    }

    /// <summary>
    /// Updates the orange fill bar amount, color transition, and percentage/status text.
    /// </summary>
    public void UpdateHudVisuals()
    {
        float ratio = ChemicalNormalized;

        if (chemicalFillImage != null)
        {
            chemicalFillImage.fillAmount = ratio;

            if (ratio <= lowChemicalThreshold && lowChemicalThreshold > 0.0001f)
            {
                float t = Mathf.Clamp01(ratio / lowChemicalThreshold);
                chemicalFillImage.color = Color.Lerp(lowChemicalColor, fullChemicalColor, t);
            }
            else
            {
                chemicalFillImage.color = fullChemicalColor;
            }
        }

        if (chemicalStatusText != null)
        {
            int pct = Mathf.CeilToInt(ratio * 100f);
            int state = ratio <= 0f ? 0 : (ratio <= lowChemicalThreshold ? 1 : 2);
            if (!Application.isPlaying || pct != lastDisplayedChemicalPct || state != lastDisplayedChemicalState)
            {
                lastDisplayedChemicalPct = pct;
                lastDisplayedChemicalState = state;

                if (state == 0)
                {
                    chemicalStatusText.text = "VACÍO (0%)";
                }
                else if (state == 1)
                {
                    chemicalStatusText.text = string.Format("BAJA PRESIÓN {0}%", pct);
                }
                else
                {
                    chemicalStatusText.text = string.Format("QUÍMICO {0}%", pct);
                }
            }
        }
    }

    private void UpdateHudVisibility()
    {
        if (hudCanvas == null)
        {
            return;
        }

        if (!Application.isPlaying)
        {
            hudCanvas.enabled = true;
            return;
        }

        bool isGrabbed = grabInteractable != null && grabInteractable.isSelected;
        bool shouldShow = !showHudOnlyWhenGrabbed || isGrabbed || isSpraying;

        if (hudCanvas.enabled != shouldShow)
        {
            hudCanvas.enabled = shouldShow;
        }
    }

    /// <summary>
    /// Starts spraying pressurized smoke particles and plays the 3D spray sound if chemical remains.
    /// When chemical is 0%, it refuses to start and ensures sound is stopped.
    /// </summary>
    [ContextMenu("Start Spraying")]
    public void StartSpraying()
    {
        if (IsDepleted)
        {
            StopSpraying();
            UpdateHudVisuals();
            return;
        }

        if (smokeParticles == null)
        {
            Debug.LogWarning($"[{nameof(ExtinguisherController)}] Cannot start spraying: ParticleSystem is not assigned on '{gameObject.name}'.", this);
            return;
        }

        if (!isSpraying)
        {
            sprayActiveElapsed = 0f;
        }

        isSpraying = true;
        SetFloorGrabAssistActive(false);
        UpdateSprayForce();

        if (nozzlePhysics != null)
        {
            nozzlePhysics.SetPressurized(true, CurrentSprayForceMultiplier);
        }

        if (nozzlePhysics == null || nozzlePhysics.IsNozzleReadyToSpray || sprayActiveElapsed >= MaxNozzleLiftWaitSeconds)
        {
            ActivateSprayOutput();
        }

        UpdateHudVisibility();
    }

    private void ActivateSprayOutput()
    {
        if (!isSpraying || IsDepleted || smokeParticles == null)
        {
            return;
        }

        sprayOutputActive = true;
        UpdateSprayForce();

        var emission = smokeParticles.emission;
        if (!emission.enabled)
        {
            emission.enabled = true;
        }

        if (!smokeParticles.isPlaying)
        {
            smokeParticles.Play(true);
        }

        if (sprayTrigger != null)
        {
            sprayTrigger.enabled = true;
        }

        if (sprayAudioSource != null)
        {
            if (sprayAudioClip != null && sprayAudioSource.clip != sprayAudioClip)
            {
                sprayAudioSource.clip = sprayAudioClip;
            }

            if (sprayAudioSource.clip != null && !sprayAudioSource.isPlaying)
            {
                float startT = Mathf.Clamp(audioStartOffset, 0f, Mathf.Max(0f, sprayAudioSource.clip.length - 0.1f));
                sprayAudioSource.time = startT;
                sprayAudioSource.Play();
            }
        }
    }

    /// <summary>
    /// Stops spraying pressurized smoke particles, stops the spray sound, and lets the nozzle fall back with physics.
    /// </summary>
    [ContextMenu("Stop Spraying")]
    public void StopSpraying()
    {
        isSpraying = false;
        sprayOutputActive = false;
        sprayActiveElapsed = 0f;

        if (nozzlePhysics != null)
        {
            nozzlePhysics.SetPressurized(false, 0f);
        }

        if (smokeParticles != null && smokeParticles.isPlaying)
        {
            smokeParticles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        if (sprayTrigger != null)
        {
            sprayTrigger.enabled = false;
        }

        if (sprayAudioSource != null && sprayAudioSource.isPlaying)
        {
            sprayAudioSource.Stop();
        }

        bool isHeld = grabInteractable != null && grabInteractable.isSelected;
        SetFloorGrabAssistActive(!isHeld);
        UpdateHudVisibility();
    }

    /// <summary>
    /// Refills the extinguisher back to 100% chemical capacity.
    /// </summary>
    [ContextMenu("Refill Extinguisher")]
    public void RefillExtinguisher()
    {
        currentChemical = maxChemical;
        UpdateSprayForce();
        UpdateHudVisuals();
    }

    /// <summary>
    /// Plays the yellow confirmation sparkle particles surrounding the extinguisher on grab.
    /// </summary>
    [ContextMenu("Test Grab Sparkles (Start)")]
    public void StartGrabFeedbackParticles()
    {
        if (grabFeedbackParticles == null)
        {
            return;
        }

        var main = grabFeedbackParticles.main;
        float maxLife = Mathf.Max(0.1f, grabParticlesMaxDuration);
        main.startLifetime = new ParticleSystem.MinMaxCurve(maxLife * 0.55f, maxLife);

        if (keepGrabParticlesWhileHeld)
        {
            main.loop = true;
            if (!grabFeedbackParticles.isPlaying)
            {
                grabFeedbackParticles.Play(true);
            }
        }
        else
        {
            grabFeedbackParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            main.loop = false;
            main.duration = maxLife;
        }

        if (grabInitialBurstCount > 0)
        {
            grabFeedbackParticles.Emit(grabInitialBurstCount);
        }
    }

    /// <summary>
    /// Stops emitting the yellow confirmation sparkle particles when the extinguisher is released.
    /// </summary>
    [ContextMenu("Test Grab Sparkles (Stop)")]
    public void StopGrabFeedbackParticles()
    {
        if (grabFeedbackParticles != null && grabFeedbackParticles.isPlaying)
        {
            grabFeedbackParticles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }
    }

    private void CacheInitialBracketPose()
    {
        if (initialPoseCached)
        {
            return;
        }

        initialWorldPosition = transform.position;
        initialWorldRotation = transform.rotation;
        initialLocalScale = transform.localScale;
        initialParent = transform.parent;
        initialPoseCached = true;
    }

    /// <summary>
    /// Forces release if held, refills chemical to 100%, stops particles/audio, and atomically teleports
    /// both Transform and PhysX Rigidbody back onto the wall bracket so interpolation never snaps it back to the floor.
    /// </summary>
    [ContextMenu("Reset Extinguisher To Wall Bracket")]
    public void ResetToInitialPose()
    {
        CacheInitialBracketPose();
        ResetToPose(initialWorldPosition, initialWorldRotation);
    }

    /// <summary>
    /// Forces release if held, refills chemical to 100%, and atomically resets the extinguisher to the given pose.
    /// </summary>
    public void ResetToPose(Vector3 targetPosition, Quaternion targetRotation)
    {
        CacheInitialBracketPose();
        initialWorldPosition = targetPosition;
        initialWorldRotation = targetRotation;

        isHeldTriggerSpraying = false;
        StopSpraying();
        RefillExtinguisher();
        StopGrabFeedbackParticles();

        if (smokeParticles != null)
        {
            smokeParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        if (grabInteractable != null)
        {
            if (grabInteractable.isSelected && grabInteractable.interactionManager != null)
            {
                var selecting = new List<IXRSelectInteractor>(grabInteractable.interactorsSelecting);
                for (int i = 0; i < selecting.Count; i++)
                {
                    if (selecting[i] != null)
                    {
                        grabInteractable.interactionManager.SelectExit(selecting[i], grabInteractable);
                    }
                }

                if (grabInteractable.isSelected)
                {
                    grabInteractable.interactionManager.CancelInteractableSelection((IXRSelectInteractable)grabInteractable);
                }
            }

            if (DetachInLateUpdateField != null)
            {
                DetachInLateUpdateField.SetValue(grabInteractable, false);
            }
        }

        if (transform.parent != initialParent)
        {
            transform.SetParent(initialParent, true);
        }

        transform.localScale = initialLocalScale;
        isSeatedOnWallBracket = true;

        // Re-apply IgnoreCollision on floorGrabAssistCollider in case the player's CharacterController
        // was disabled and re-enabled during Retry (which resets PhysX collision ignore pairs).
        environmentCollisionsIgnored = false;
        IgnoreFloorGrabAssistEnvironmentCollisions();
        SetIgnorePlayerCharacterCollision(false);

        if (cachedRigidbody == null)
        {
            cachedRigidbody = GetComponent<Rigidbody>();
        }

        if (cachedRigidbody != null)
        {
            RigidbodyInterpolation prevInterp = cachedRigidbody.interpolation;
            cachedRigidbody.interpolation = RigidbodyInterpolation.None;
            cachedRigidbody.isKinematic = true;

            transform.SetPositionAndRotation(targetPosition, targetRotation);
            cachedRigidbody.position = targetPosition;
            cachedRigidbody.rotation = targetRotation;
            Physics.SyncTransforms();

            cachedRigidbody.isKinematic = false;
            cachedRigidbody.useGravity = true;
            cachedRigidbody.linearVelocity = Vector3.zero;
            cachedRigidbody.angularVelocity = Vector3.zero;
            cachedRigidbody.interpolation = prevInterp;
            cachedRigidbody.Sleep();
        }
        else
        {
            transform.SetPositionAndRotation(targetPosition, targetRotation);
            Physics.SyncTransforms();
        }

        if (nozzlePhysics != null)
        {
            nozzlePhysics.ResetToRest();
        }

        SetFloorGrabAssistActive(true);
        UpdateHudVisuals();
        UpdateHudVisibility();
    }

    #region XR Interaction Toolkit Event Overloads
    /// <summary>
    /// Invoked when the interactable is grabbed by an XR interactor.
    /// </summary>
    public void OnSelectEntered(SelectEnterEventArgs args)
    {
        if (cachedPlayerHud == null)
        {
            cachedPlayerHud = Object.FindAnyObjectByType<PlayerSmokeHealthHUD>();
        }

        // Prevent accidental ray-grabbing through overlay panels (Intro Briefing, Game Over, Victory)
        if (cachedPlayerHud != null && (cachedPlayerHud.IsIntroActive || cachedPlayerHud.IsGameOver || cachedPlayerHud.IsVictory))
        {
            if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
            {
                args.manager.SelectExit(args.interactorObject, args.interactableObject);
            }
            if (grabInteractable != null && DetachInLateUpdateField != null)
            {
                DetachInLateUpdateField.SetValue(grabInteractable, false);
            }
            return;
        }

        isSeatedOnWallBracket = false;
        SetFloorGrabAssistActive(false);
        SetIgnorePlayerCharacterCollision(true);
        StartGrabFeedbackParticles();
        UpdateHudVisuals();
        UpdateHudVisibility();
        SyncHeldTriggerSprayState();
    }

    /// <summary>
    /// Invoked when the XR activate interaction occurs (trigger pressed while grabbed).
    /// </summary>
    public void OnActivated(ActivateEventArgs args)
    {
        StartSpraying();
    }

    /// <summary>
    /// Invoked when the XR deactivate interaction occurs (trigger released).
    /// </summary>
    public void OnDeactivated(DeactivateEventArgs args)
    {
        isHeldTriggerSpraying = false;
        StopSpraying();
    }

    /// <summary>
    /// Invoked when the interactable is dropped or thrown.
    /// </summary>
    public void OnSelectExited(SelectExitEventArgs args)
    {
        isHeldTriggerSpraying = false;
        StopSpraying();
        if (grabInteractable == null || !grabInteractable.isSelected)
        {
            if (!isSeatedOnWallBracket && cachedRigidbody != null)
            {
                cachedRigidbody.isKinematic = false;
                cachedRigidbody.useGravity = true;
            }
            StopGrabFeedbackParticles();
            SetFloorGrabAssistActive(true);
        }
        UpdateHudVisibility();
    }
    #endregion
}
