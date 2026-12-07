using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Controls the real office room door (separatorDoor_body (1)) keeping the survivors inside the meeting room.
/// Remains locked/blocked while the obstacle chair ((Prb)OfficeChair (2)) is in front of the door's outward swing zone.
/// Once the player grabs and moves the chair away, the player can open the door via XR controller ray or hand push,
/// clearing the NavMesh doorway and allowing the survivors to be called with voice commands.
/// Automatically resets to closed on Game Over / Victory retry.
/// </summary>
[DisallowMultipleComponent]
public class SurvivorRoomDoor : MonoBehaviour
{
    [Header("Obstacle & Door References")]
    [Tooltip("Movable chair/debris blocking the outward swing of this door.")]
    [SerializeField]
    private EvacuationDebrisItem blockingObstacle;

    [Tooltip("Solid BoxCollider on this door leaf.")]
    [SerializeField]
    private BoxCollider doorCollider;

    [Tooltip("XRSimpleInteractable on this door leaf for VR controller ray/hand opening.")]
    [SerializeField]
    private XRSimpleInteractable doorInteractable;

    [Tooltip("NavMeshObstacle enabled while closed so NPCs cannot walk through the shut door.")]
    [SerializeField]
    private NavMeshObstacle navObstacle;

    [Header("Swing Settings")]
    [Tooltip("Outward opening angle around world Y axis (negative swings outward toward the main office -X).")]
    [SerializeField]
    private float openAngle = -92f;

    [Tooltip("Angular speed in degrees per second when swinging open or closed.")]
    [SerializeField]
    private float swingSpeed = 190f;

    [Tooltip("Maximum horizontal distance (m) within which XR controller ray Select/Activate opens the door.")]
    [SerializeField]
    private float maxInteractionDistance = 3.2f;

    [Tooltip("Allow opening by physically pushing the door leaf with a VR hand once unblocked.")]
    [SerializeField]
    private bool allowHandPushWhenUnblocked = true;

    [Header("Survivor Knocking Audio")]
    [Tooltip("Interval in seconds between survivor knocks while trapped behind the closed door.")]
    [SerializeField]
    private float knockInterval = 4.8f;

    [SerializeField, Range(0f, 1f)]
    private float knockVolume = 0.8f;

    [Header("Runtime State")]
    [SerializeField]
    private bool isOpen = false;

    [SerializeField]
    private float currentAngle = 0f;

    private static readonly List<SurvivorRoomDoor> AllDoors = new List<SurvivorRoomDoor>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void PruneNullDoorsOnLoad()
    {
        AllDoors.RemoveAll(d => d == null);
    }

    public static SurvivorRoomDoor ActiveDoor
    {
        get
        {
            for (int i = 0; i < AllDoors.Count; i++)
            {
                if (AllDoors[i] != null && AllDoors[i].isActiveAndEnabled)
                {
                    return AllDoors[i];
                }
            }
            return null;
        }
    }

    /// <summary>True while any active survivor room door is still closed.</summary>
    public static bool IsBlocking
    {
        get
        {
            SurvivorRoomDoor door = ActiveDoor;
            return door != null && !door.isOpen;
        }
    }

    /// <summary>True while the active survivor room door is closed AND still blocked by the chair/obstacle.</summary>
    public static bool IsObstacleBlocking
    {
        get
        {
            SurvivorRoomDoor door = ActiveDoor;
            return door != null && !door.isOpen && door.IsBlockedByObstacle();
        }
    }

    public bool IsOpen => isOpen;
    public EvacuationDebrisItem BlockingObstacle => blockingObstacle;

    public Vector3 DoorWorldCenter
    {
        get
        {
            CacheInitialPose();
            if (doorCollider != null)
            {
                Vector3 scaledLocal = Vector3.Scale(doorCollider.center, transform.lossyScale);
                return initialWorldPos + initialWorldRot * scaledLocal;
            }
            return transform.position;
        }
    }

    private Vector3 initialWorldPos;
    private Quaternion initialWorldRot;
    private bool initialPoseCached;
    private float rattleTimer;
    private float nextKnockTime;
    private float lastResetUnscaledTime = -10f;
    private bool announcedOpen;

    private Camera playerCamera;
    private CharacterController playerCharacterController;
    private PlayerSmokeHealthHUD playerHud;
    private XRBaseInteractor[] sceneInteractors;

    private AudioSource audioSource;
    private AudioClip knockClip;
    private AudioClip latchClip;
    private AudioClip blockedRattleClip;

    private void Awake()
    {
        if (!AllDoors.Contains(this))
        {
            AllDoors.Add(this);
        }

        ClearStaticFlagsRecursive(transform);
        EnsureReferences();
        CacheInitialPose();
        SetupProceduralAudio();
        ApplyAngleImmediate(isOpen ? openAngle : 0f);
        UpdateNavObstacleState();
        nextKnockTime = Time.time + 2.2f;
    }

    private void OnEnable()
    {
        if (!AllDoors.Contains(this))
        {
            AllDoors.Add(this);
        }

        EnsureReferences();
        RegisterListeners(true);
    }

    private void OnDisable()
    {
        RegisterListeners(false);
    }

    private void OnDestroy()
    {
        AllDoors.Remove(this);
    }

    private static void ClearStaticFlagsRecursive(Transform root)
    {
        if (root == null) return;
        root.gameObject.isStatic = false;
        foreach (Transform child in root)
        {
            ClearStaticFlagsRecursive(child);
        }
    }

    private void CacheInitialPose()
    {
        if (!initialPoseCached)
        {
            initialWorldPos = transform.position;
            initialWorldRot = transform.rotation;
            initialPoseCached = true;
        }
    }

    private void RegisterListeners(bool subscribe)
    {
        if (doorInteractable == null)
        {
            return;
        }

        doorInteractable.selectEntered.RemoveListener(OnDoorSelectEntered);
        doorInteractable.activated.RemoveListener(OnDoorActivated);

        if (subscribe)
        {
            doorInteractable.selectEntered.AddListener(OnDoorSelectEntered);
            doorInteractable.activated.AddListener(OnDoorActivated);
        }
    }

    private void OnDoorSelectEntered(SelectEnterEventArgs args)
    {
        // Immediately release selection so the door behaves like a button/handle click rather than staying selected
        if (args != null && args.manager != null && args.interactorObject != null && args.interactableObject != null)
        {
            args.manager.SelectExit(args.interactorObject, args.interactableObject);
        }

        TryInteractWithDoor();
    }

    private void OnDoorActivated(ActivateEventArgs args)
    {
        TryInteractWithDoor();
    }

    public void TryInteractWithDoor()
    {
        if (!IsGameplayInteractionAllowed())
        {
            return;
        }

        if (playerCamera != null)
        {
            Vector3 camPos = playerCamera.transform.position;
            Vector3 center = DoorWorldCenter;
            float dist = Vector2.Distance(new Vector2(camPos.x, camPos.z), new Vector2(center.x, center.z));
            if (dist > maxInteractionDistance)
            {
                return;
            }
        }

        if (!isOpen)
        {
            if (IsBlockedByObstacle())
            {
                rattleTimer = 0.28f;
                if (audioSource != null && blockedRattleClip != null)
                {
                    audioSource.PlayOneShot(blockedRattleClip, 0.85f);
                }
                if (playerHud != null)
                {
                    playerHud.ShowHudNotification("¡LA PUERTA ESTÁ BLOQUEADA! MUEVE LA SILLA PRIMERO", false, 2.5f);
                }
                return;
            }

            OpenDoor();
        }
    }

    public void OpenDoor()
    {
        EnsureReferences();
        CacheInitialPose();

        if (isOpen)
        {
            return;
        }

        isOpen = true;
        rattleTimer = 0f;
        UpdateNavObstacleState();
        SetIgnorePlayerDoorCollision(true);

        if (audioSource != null && latchClip != null && Application.isPlaying)
        {
            audioSource.Stop();
            audioSource.PlayOneShot(latchClip, 0.75f);
        }

        if (!announcedOpen && playerHud != null && Application.isPlaying)
        {
            announcedOpen = true;
            EvacuationNPCGroupManager group = EvacuationNPCGroupManager.Instance;
            if (group == null || (!group.IsGroupFollowingPlayer && !group.HasGroupReachedSafeZone))
            {
                playerHud.ShowHudNotification("¡PUERTA ABIERTA! LLAMA A LOS SUPERVIVIENTES («VAMOS»)", true, 3.0f);
            }
        }
    }

    public void ResetDoor()
    {
        EnsureReferences();
        CacheInitialPose();

        lastResetUnscaledTime = Application.isPlaying ? Time.unscaledTime : -10f;
        isOpen = false;
        announcedOpen = false;
        currentAngle = 0f;
        rattleTimer = 0f;
        nextKnockTime = Time.time + 2.2f;

        if (doorInteractable != null && doorInteractable.interactionManager != null)
        {
            if (doorInteractable.isSelected)
            {
                doorInteractable.interactionManager.CancelInteractableSelection((IXRSelectInteractable)doorInteractable);
            }
            if (doorInteractable.isHovered)
            {
                doorInteractable.interactionManager.CancelInteractableHover((IXRHoverInteractable)doorInteractable);
            }
        }

        ApplyAngleImmediate(0f);
        UpdateNavObstacleState();
        SetIgnorePlayerDoorCollision(false);
        Physics.SyncTransforms();
    }

    public static void ResetAllDoors()
    {
        if (AllDoors.Count > 0)
        {
            for (int i = 0; i < AllDoors.Count; i++)
            {
                if (AllDoors[i] != null)
                {
                    AllDoors[i].ResetDoor();
                }
            }
            return;
        }

        SurvivorRoomDoor[] found = Object.FindObjectsByType<SurvivorRoomDoor>(FindObjectsInactive.Include);
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] != null)
            {
                found[i].ResetDoor();
            }
        }
    }

    /// <summary>
    /// Returns true if the blocking chair is still undisturbed in its initial pose OR its colliders
    /// still overlap the outward swing path right in front of the door.
    /// </summary>
    public bool IsBlockedByObstacle()
    {
        if (blockingObstacle == null)
        {
            return false;
        }

        if (blockingObstacle.IsLodgedInInitialPile)
        {
            return true;
        }

        Bounds sweepBounds = GetOutwardBlockBounds();
        Collider[] cols = blockingObstacle.GetComponentsInChildren<Collider>(false);
        for (int i = 0; i < cols.Length; i++)
        {
            if (cols[i] != null && !cols[i].isTrigger && cols[i].bounds.Intersects(sweepBounds))
            {
                return true;
            }
        }

        return false;
    }

    private Bounds GetOutwardBlockBounds()
    {
        CacheInitialPose();
        Vector3 closedCenter = DoorWorldCenter;
        // Outward direction is -forward of initial door rotation (pointing -X toward the main office where the chair sits)
        Vector3 outward = -(initialWorldRot * Vector3.forward);
        outward.y = 0f;
        if (outward.sqrMagnitude < 0.0001f)
        {
            outward = Vector3.left;
        }
        outward.Normalize();

        Vector3 boxCenter = closedCenter + outward * 0.50f;
        boxCenter.y = 0.65f;
        return new Bounds(boxCenter, new Vector3(0.92f, 1.15f, 1.65f));
    }

    private void Update()
    {
        EnsureReferences();
        CacheInitialPose();

        if (playerHud != null && playerHud.IsIntroActive)
        {
            if (isOpen || Mathf.Abs(currentAngle) > 0.01f)
            {
                isOpen = false;
                currentAngle = 0f;
                rattleTimer = 0f;
                ApplyAngleImmediate(0f);
                UpdateNavObstacleState();
                SetIgnorePlayerDoorCollision(false);
            }
            return;
        }

        if (!isOpen && allowHandPushWhenUnblocked && IsGameplayInteractionAllowed() && !IsBlockedByObstacle())
        {
            if (CheckHandPushingDoor())
            {
                OpenDoor();
            }
        }

        if (!isOpen && rattleTimer > 0f)
        {
            rattleTimer = Mathf.Max(0f, rattleTimer - Time.deltaTime);
            float t = 1f - (rattleTimer / 0.28f);
            float rattleAngle = Mathf.Sin(t * Mathf.PI * 3f) * Mathf.Sign(openAngle) * 3.2f * (1f - t);
            ApplyAngleImmediate(rattleAngle);
        }
        else
        {
            float targetAngle = isOpen ? openAngle : 0f;
            if (!Mathf.Approximately(currentAngle, targetAngle))
            {
                currentAngle = Mathf.MoveTowards(currentAngle, targetAngle, swingSpeed * Time.deltaTime);
                ApplyAngleImmediate(currentAngle);
                if (Mathf.Approximately(currentAngle, targetAngle))
                {
                    SetIgnorePlayerDoorCollision(false);
                }
            }
        }

        UpdateKnocking();
    }

    private bool CheckHandPushingDoor()
    {
        if (sceneInteractors == null || doorCollider == null)
        {
            return false;
        }

        Bounds touchBounds = doorCollider.bounds;
        touchBounds.Expand(0.24f);
        for (int i = 0; i < sceneInteractors.Length; i++)
        {
            XRBaseInteractor interactor = sceneInteractors[i];
            if (interactor == null || !interactor.isActiveAndEnabled)
            {
                continue;
            }

            // Only direct/near hand positions physically touching the door, not distant ray origins
            Vector3 handPos = interactor.transform.position;
            if (touchBounds.Contains(handPos))
            {
                return true;
            }
        }

        return false;
    }

    private void UpdateKnocking()
    {
        if (audioSource == null || knockClip == null)
        {
            return;
        }

        bool gameRunning = playerHud != null && !playerHud.IsIntroActive && !playerHud.IsGameOver && !playerHud.IsVictory;
        EvacuationNPCGroupManager group = EvacuationNPCGroupManager.Instance;
        bool survivorsWaiting = group == null || (!group.IsGroupFollowingPlayer && !group.HasGroupReachedSafeZone);
        bool shouldKnock = !isOpen && gameRunning && survivorsWaiting;

        if (!shouldKnock)
        {
            nextKnockTime = Time.time + 1.8f;
            return;
        }

        if (Time.time >= nextKnockTime)
        {
            nextKnockTime = Time.time + knockInterval + Random.Range(-0.6f, 0.6f);
            audioSource.PlayOneShot(knockClip, knockVolume);
        }
    }

    private bool IsGameplayInteractionAllowed()
    {
        if (Application.isPlaying && (Time.unscaledTime - lastResetUnscaledTime) < 0.35f)
        {
            return false;
        }

        if (playerHud != null && (playerHud.IsIntroActive || playerHud.IsGameOver || playerHud.IsVictory))
        {
            return false;
        }

        return true;
    }

    private void ApplyAngleImmediate(float angleDeg)
    {
        transform.position = initialWorldPos;
        transform.rotation = Quaternion.Euler(0f, angleDeg, 0f) * initialWorldRot;
    }

    private void UpdateNavObstacleState()
    {
        if (navObstacle != null)
        {
            navObstacle.enabled = !isOpen;
        }
    }

    private void SetIgnorePlayerDoorCollision(bool ignore)
    {
        if (playerCharacterController == null)
        {
            playerCharacterController = Object.FindAnyObjectByType<CharacterController>();
        }

        if (playerCharacterController != null && doorCollider != null)
        {
            Physics.IgnoreCollision(doorCollider, playerCharacterController, ignore);
        }
    }

    private void EnsureReferences()
    {
        if (playerCamera == null)
        {
            playerCamera = Camera.main;
        }

        if (playerCharacterController == null)
        {
            playerCharacterController = Object.FindAnyObjectByType<CharacterController>();
        }

        if (playerHud == null)
        {
            playerHud = Object.FindAnyObjectByType<PlayerSmokeHealthHUD>();
        }

        if (doorCollider == null)
        {
            doorCollider = GetComponent<BoxCollider>();
        }

        if (doorInteractable == null)
        {
            doorInteractable = GetComponent<XRSimpleInteractable>();
        }

        if (navObstacle == null)
        {
            navObstacle = GetComponent<NavMeshObstacle>();
        }

        if (sceneInteractors == null || sceneInteractors.Length == 0)
        {
            sceneInteractors = Object.FindObjectsByType<XRBaseInteractor>(FindObjectsInactive.Include);
        }
    }

    private void SetupProceduralAudio()
    {
        Transform audioTr = transform.Find("SurvivorDoor_Audio");
        if (audioTr == null)
        {
            GameObject audioGo = new GameObject("SurvivorDoor_Audio");
            audioGo.transform.SetParent(transform, false);
            if (doorCollider != null)
            {
                audioGo.transform.localPosition = doorCollider.center;
            }
            audioTr = audioGo.transform;
        }

        audioSource = audioTr.GetComponent<AudioSource>();
        if (audioSource == null)
        {
            audioSource = audioTr.gameObject.AddComponent<AudioSource>();
        }

        audioSource.spatialBlend = 1f;
        audioSource.minDistance = 1.8f;
        audioSource.maxDistance = 18f;
        audioSource.rolloffMode = AudioRolloffMode.Linear;
        audioSource.playOnAwake = false;

        const int rate = 22050;

        // 1. 3-knock clip while survivors are trapped inside
        int knockSamples = (int)(rate * 0.95f);
        float[] knockData = new float[knockSamples];
        float[] starts = { 0f, 0.24f, 0.48f };
        var rng = new System.Random(11);
        for (int k = 0; k < starts.Length; k++)
        {
            int s0 = (int)(starts[k] * rate);
            int len = (int)(0.15f * rate);
            float low = 0f;
            for (int i = 0; i < len && s0 + i < knockSamples; i++)
            {
                float t = i / (float)rate;
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                low += (noise - low) * 0.24f;
                float env = Mathf.Exp(-t * 30f) * Mathf.Clamp01(t * 800f);
                float body = Mathf.Sin(2f * Mathf.PI * 135f * t) + 0.5f * Mathf.Sin(2f * Mathf.PI * 220f * t);
                knockData[s0 + i] += (body * 0.55f + low * 0.85f) * env;
            }
        }
        knockClip = AudioClip.Create("SurvivorDoorKnocks", knockSamples, 1, rate, false);
        knockClip.SetData(knockData, 0);

        // 2. Door handle latch & open click
        int latchSamples = Mathf.RoundToInt(rate * 0.16f);
        float[] latchData = new float[latchSamples];
        for (int i = 0; i < latchSamples; i++)
        {
            float t = i / (float)rate;
            float env1 = Mathf.Exp(-t * 85f);
            float env2 = t > 0.035f ? Mathf.Exp(-(t - 0.035f) * 55f) : 0f;
            float tone = Mathf.Sin(2f * Mathf.PI * 340f * t) * 0.5f + Mathf.Sin(2f * Mathf.PI * 960f * t) * 0.3f;
            float noise = (Mathf.PerlinNoise(i * 0.35f, 0.5f) * 2f - 1f) * 0.45f;
            latchData[i] = Mathf.Clamp((tone + noise) * (env1 + env2 * 0.75f), -1f, 1f);
        }
        latchClip = AudioClip.Create("SurvivorDoorLatch", latchSamples, 1, rate, false);
        latchClip.SetData(latchData, 0);

        // 3. Blocked door rattle thud when chair still blocks the door
        int rattleSamples = Mathf.RoundToInt(rate * 0.22f);
        float[] rattleData = new float[rattleSamples];
        for (int i = 0; i < rattleSamples; i++)
        {
            float t = i / (float)rate;
            float env1 = Mathf.Exp(-t * 50f);
            float env2 = t > 0.07f ? Mathf.Exp(-(t - 0.07f) * 55f) * 0.7f : 0f;
            float thud = Mathf.Sin(2f * Mathf.PI * 115f * t) * 0.65f + Mathf.Sin(2f * Mathf.PI * 290f * t) * 0.35f;
            rattleData[i] = Mathf.Clamp(thud * (env1 + env2), -1f, 1f);
        }
        blockedRattleClip = AudioClip.Create("SurvivorDoorBlocked", rattleSamples, 1, rate, false);
        blockedRattleClip.SetData(rattleData, 0);
    }
}
