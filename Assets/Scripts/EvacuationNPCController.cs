using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;

/// <summary>
/// Controls movement, obstacle-aware navigation, player back-formation following,
/// and procedural humanoid skeletal animation (Idle breathing + biomechanical Walk cycle)
/// for evacuation NPCs. Ready to be triggered by the voice command system ("Síganme").
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Animator))]
[RequireComponent(typeof(CapsuleCollider))]
public class EvacuationNPCController : MonoBehaviour
{
    public enum NPCMovementState
    {
        IdleWaiting = 0,
        MovingToDestination = 1,
        FollowingPlayer = 2,
        ReachedSafeZone = 3
    }

    [Header("NPC Identity & Formation")]
    [Tooltip("Formation slot index (0 = center-back, 1 = back-left, 2 = back-right behind player).")]
    [Range(0, 5)]
    [SerializeField]
    private int formationSlotIndex = 0;

    [Tooltip("Distance in meters behind the player's back when following.")]
    [Range(0.8f, 4.0f)]
    [SerializeField]
    private float followBackDistance = 1.55f;

    [Tooltip("Lateral offset in meters (left < 0, right > 0) behind the player's back.")]
    [Range(-2.0f, 2.0f)]
    [SerializeField]
    private float followLateralOffset = 0f;

    [Header("Locomotion & Navigation")]
    [Tooltip("Normal walking speed in meters per second.")]
    [Range(0.5f, 4.0f)]
    [SerializeField]
    private float walkSpeed = 1.65f;

    [Tooltip("Catch-up speed in meters per second when far behind the player.")]
    [Range(1.0f, 5.0f)]
    [SerializeField]
    private float catchUpSpeed = 2.35f;

    [Tooltip("Acceleration/deceleration smoothing rate.")]
    [SerializeField]
    private float speedSmoothRate = 6.5f;

    [Tooltip("Angular turn speed in degrees per second.")]
    [SerializeField]
    private float turnSpeedDegrees = 320f;

    [Tooltip("Distance threshold to consider a target point reached.")]
    [SerializeField]
    private float stoppingDistance = 0.35f;

    [Tooltip("Minimum personal space distance maintained between NPCs.")]
    [SerializeField]
    private float npcSeparationRadius = 0.68f;

    [Tooltip("Obstacle detection distance for local steering avoidance.")]
    [SerializeField]
    private float obstacleAvoidDistance = 0.95f;

    [Header("Humanoid Procedural Animation")]
    [Tooltip("Stride cycle frequency multiplier relative to movement speed.")]
    [SerializeField]
    private float walkCycleFrequency = 3.6f;

    [Tooltip("Maximum thigh swing angle in degrees during full walk.")]
    [Range(15f, 45f)]
    [SerializeField]
    private float maxThighSwingDegrees = 28f;

    [Tooltip("Maximum knee bend angle in degrees during swing-through.")]
    [Range(15f, 65f)]
    [SerializeField]
    private float maxKneeBendDegrees = 40f;

    [Tooltip("Maximum arm counter-swing angle in degrees during walk.")]
    [Range(5f, 35f)]
    [SerializeField]
    private float maxArmSwingDegrees = 18f;

    [Tooltip("Vertical hip bob amplitude in meters during walk.")]
    [Range(0f, 0.05f)]
    [SerializeField]
    private float walkHipBobAmplitude = 0.018f;

    [Tooltip("If true, the NPC subtly turns its head toward the player when waiting nearby.")]
    [SerializeField]
    private bool lookAtPlayerWhenIdleNearby = true;

    [Header("Runtime State (Read Only)")]
    [SerializeField]
    private NPCMovementState currentState = NPCMovementState.IdleWaiting;

    [SerializeField]
    private float currentMoveSpeed = 0f;

    [SerializeField]
    private Vector3 currentTargetPosition;

    private struct BonePoseBinding
    {
        public Transform bone;
        public Quaternion restLocalRotation;
        public Vector3 restLocalPosition;
        public Vector3 localPitchAxis; // Character right axis in bone rest local space
        public Vector3 localYawAxis;   // Character up axis in bone rest local space
        public Vector3 localRollAxis;  // Character forward axis in bone rest local space
        public bool isValid;
    }

    private static readonly List<EvacuationNPCController> AllNPCs = new List<EvacuationNPCController>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void PruneNullNPCsOnLoad()
    {
        AllNPCs.RemoveAll(n => n == null);
    }
    private static readonly RaycastHit[] SharedRayHits = new RaycastHit[32];
    private static readonly float[] SlideFallbackAngles = new float[] { 28f, -28f, 55f, -55f, 82f, -82f, 110f, -110f };
    private static readonly float[] SteerCandidateAngles = new float[] { 28f, -28f, 55f, -55f, 85f, -85f };

    private Vector2 lastFloorSampleXZ = new Vector2(float.MinValue, float.MinValue);
    private float cachedFloorY = 0f;
    private bool hasCachedFloorY = false;

    // --- NavMesh pathfinding (falls back to the original steering when no NavMesh is baked) ---
    [Header("NavMesh Pathfinding")]
    [Tooltip("Walk around desks, walls and burning fires using the baked NavMesh. Falls back to the old steering if no NavMesh exists.")]
    [SerializeField]
    private bool useNavMesh = true;

    private UnityEngine.AI.NavMeshPath navPath;
    private readonly Vector3[] navCorners = new Vector3[32];
    private int navCornerCount;
    private int navCornerIndex;
    private bool navHasPath;
    private float nextNavRepathTime;
    private Vector3 lastNavGoal = new Vector3(float.MaxValue, 0f, 0f);

    // --- Emotional reactions (set by NPCFireReaction) ---
    public enum ReactionPose
    {
        None = 0,
        Scared = 1,
        Cough = 2
    }

    private ReactionPose reactionPose = ReactionPose.None;
    private float reactionWeight;

    /// <summary>Multiplier applied to the NPC's walking speed (e.g. 1.25 when panicking).</summary>
    public float ExternalSpeedMultiplier { get; set; } = 1f;

    /// <summary>Current emotional pose shown by the procedural animation.</summary>
    public ReactionPose CurrentReaction => reactionPose;

    /// <summary>Sets the emotional pose (scared / coughing). Blends in and out smoothly.</summary>
    public void SetReaction(ReactionPose pose)
    {
        reactionPose = pose;
    }

    /// <summary>True when the NPC is currently walking toward a goal.</summary>
    public bool HasActiveGoal => currentState == NPCMovementState.MovingToDestination || currentState == NPCMovementState.FollowingPlayer;

    // Meeting room doorway waypoints (separator wall is at X = 2.28, clear open doorway is at Z = -4.98)
    private static readonly Vector3 MeetingRoomDoorInsideWaypoint = new Vector3(3.35f, 0.056f, -4.98f);
    private static readonly Vector3 MeetingRoomDoorOutsideWaypoint = new Vector3(1.35f, 0.056f, -4.98f);

    // Emergency Exit Door waypoints (south wall is at Z = -11.85, clear open passage center is at X = -4.25)
    private static readonly Vector3 EmergencyDoorInsideWaypoint = new Vector3(-4.25f, 0.056f, -10.95f);
    private static readonly Vector3 EmergencyDoorOutsideWaypoint = new Vector3(-4.25f, 0.056f, -13.10f);

    private Animator animator;
    private CapsuleCollider capsuleCol;
    private Transform playerHeadTransform;
    private EvacuationNPCController chainLeader;
    private EvacuationNPCGroupManager groupManager;
    private EmergencyExitDoor cachedEmergencyDoor;

    private Vector3 initialWorldPosition;
    private Quaternion initialWorldRotation;
    private float initialFloorOffsetY = 0.056f;
    private bool initialPoseCached;

    private BonePoseBinding hipsBone;
    private BonePoseBinding spineBone;
    private BonePoseBinding chestBone;
    private BonePoseBinding neckBone;
    private BonePoseBinding headBone;
    private BonePoseBinding leftUpperLeg;
    private BonePoseBinding leftLowerLeg;
    private BonePoseBinding leftFoot;
    private BonePoseBinding rightUpperLeg;
    private BonePoseBinding rightLowerLeg;
    private BonePoseBinding rightFoot;
    private BonePoseBinding leftUpperArm;
    private BonePoseBinding leftLowerArm;
    private BonePoseBinding rightUpperArm;
    private BonePoseBinding rightLowerArm;

    private float walkPhase;
    private float walkWeight;
    private float idlePhaseOffset;
    private Vector3 smoothedMoveDir;

    public static IReadOnlyList<EvacuationNPCController> ActiveNPCs => AllNPCs;

    public NPCMovementState CurrentState => currentState;

    public float CurrentMoveSpeed => currentMoveSpeed;

    public bool IsMoving => currentMoveSpeed > 0.05f;

    public bool IsFollowingPlayer => currentState == NPCMovementState.FollowingPlayer;

    public Vector3 InitialWorldPosition => initialWorldPosition;

    public Quaternion InitialWorldRotation => initialWorldRotation;

    public int FormationSlotIndex
    {
        get => formationSlotIndex;
        set
        {
            formationSlotIndex = Mathf.Max(0, value);
            ApplyDefaultFormationOffsets(formationSlotIndex);
        }
    }

    private void Awake()
    {
        if (!AllNPCs.Contains(this))
        {
            AllNPCs.Add(this);
        }

        CacheInitialStateAndBones();
    }

    private void OnEnable()
    {
        if (!AllNPCs.Contains(this))
        {
            AllNPCs.Add(this);
        }
    }

    private void OnDestroy()
    {
        AllNPCs.Remove(this);
    }

    private void CacheInitialStateAndBones()
    {
        if (initialPoseCached)
        {
            return;
        }

        animator = GetComponent<Animator>();
        capsuleCol = GetComponent<CapsuleCollider>();

        initialWorldPosition = transform.position;
        initialWorldRotation = transform.rotation;
        currentTargetPosition = initialWorldPosition;
        smoothedMoveDir = transform.forward;
        idlePhaseOffset = Random.Range(0f, Mathf.PI * 2f);

        // Measure initial height offset above floor collider
        if (TrySampleFloorY(initialWorldPosition, out float floorY))
        {
            initialFloorOffsetY = Mathf.Clamp(initialWorldPosition.y - floorY, 0f, 0.15f);
        }
        else
        {
            initialFloorOffsetY = Mathf.Clamp(initialWorldPosition.y, 0f, 0.15f);
        }

        if (animator != null && animator.isHuman)
        {
            // Keep Animator without controller override so LateUpdate procedural animation has 100% clean bone control
            hipsBone = BindBone(HumanBodyBones.Hips);
            spineBone = BindBone(HumanBodyBones.Spine);
            chestBone = BindBone(HumanBodyBones.Chest);
            neckBone = BindBone(HumanBodyBones.Neck);
            headBone = BindBone(HumanBodyBones.Head);

            leftUpperLeg = BindBone(HumanBodyBones.LeftUpperLeg);
            leftLowerLeg = BindBone(HumanBodyBones.LeftLowerLeg);
            leftFoot = BindBone(HumanBodyBones.LeftFoot);

            rightUpperLeg = BindBone(HumanBodyBones.RightUpperLeg);
            rightLowerLeg = BindBone(HumanBodyBones.RightLowerLeg);
            rightFoot = BindBone(HumanBodyBones.RightFoot);

            leftUpperArm = BindBone(HumanBodyBones.LeftUpperArm);
            leftLowerArm = BindBone(HumanBodyBones.LeftLowerArm);
            rightUpperArm = BindBone(HumanBodyBones.RightUpperArm);
            rightLowerArm = BindBone(HumanBodyBones.RightLowerArm);
        }

        initialPoseCached = true;
    }

    private BonePoseBinding BindBone(HumanBodyBones humanBone)
    {
        BonePoseBinding binding = new BonePoseBinding();
        if (animator == null)
        {
            return binding;
        }

        Transform bt = animator.GetBoneTransform(humanBone);
        if (bt == null)
        {
            return binding;
        }

        binding.bone = bt;
        binding.restLocalRotation = bt.localRotation;
        binding.restLocalPosition = bt.localPosition;
        binding.localPitchAxis = bt.InverseTransformDirection(transform.right).normalized;
        binding.localYawAxis = bt.InverseTransformDirection(transform.up).normalized;
        binding.localRollAxis = bt.InverseTransformDirection(transform.forward).normalized;
        binding.isValid = true;
        return binding;
    }

    public void SetChainLeader(EvacuationNPCController leader, EvacuationNPCGroupManager manager)
    {
        chainLeader = (leader != this) ? leader : null;
        groupManager = manager;
    }

    public void ApplyDefaultFormationOffsets(int slotIndex)
    {
        formationSlotIndex = slotIndex;
        // Single-file ("casi en fila india") staggered offsets behind the player's walked breadcrumb trail
        switch (slotIndex)
        {
            case 0:
                followBackDistance = 1.35f;
                followLateralOffset = 0.08f;
                break;
            case 1:
                followBackDistance = 2.45f;
                followLateralOffset = -0.16f;
                break;
            case 2:
                followBackDistance = 3.55f;
                followLateralOffset = 0.14f;
                break;
            default:
                followBackDistance = 1.35f + slotIndex * 1.10f;
                followLateralOffset = (slotIndex % 2 == 1 ? -0.16f : 0.14f);
                break;
        }
    }

    /// <summary>
    /// Commands this NPC to begin following the player's back (invoked when the player says "Síganme").
    /// </summary>
    [ContextMenu("Command: Follow Player (Síganme)")]
    public void StartFollowingPlayer()
    {
        EnsurePlayerReference();
        currentState = NPCMovementState.FollowingPlayer;
    }

    /// <summary>
    /// Commands this NPC to walk smoothly to a specific world-space destination.
    /// </summary>
    public void MoveToDestination(Vector3 worldDestination)
    {
        currentTargetPosition = worldDestination;
        currentState = NPCMovementState.MovingToDestination;
    }

    /// <summary>
    /// Stops the NPC at its current position and transitions smoothly to Idle.
    /// </summary>
    [ContextMenu("Command: Stop Movement")]
    public void StopMovement()
    {
        currentState = NPCMovementState.IdleWaiting;
        currentMoveSpeed = 0f;
    }

    /// <summary>
    /// Marks the NPC as having arrived inside the final evacuation safe zone.
    /// </summary>
    public void NotifyReachedSafeZone()
    {
        currentState = NPCMovementState.ReachedSafeZone;
        currentMoveSpeed = 0f;
    }

    /// <summary>
    /// Restores the NPC to its exact original scene position, rotation, and resting bone pose.
    /// </summary>
    [ContextMenu("Reset To Initial Position")]
    public void ResetToInitialPose()
    {
        CacheInitialStateAndBones();
        currentState = NPCMovementState.IdleWaiting;
        currentMoveSpeed = 0f;
        walkWeight = 0f;
        walkPhase = 0f;

        transform.position = initialWorldPosition;
        transform.rotation = initialWorldRotation;
        currentTargetPosition = initialWorldPosition;
        smoothedMoveDir = transform.forward;
        hasCachedFloorY = false;

        RestoreAllBonesToRest();
    }

    /// <summary>
    /// Resets all EvacuationNPCController instances in the scene to their initial positions.
    /// </summary>
    public static void ResetAllNPCs()
    {
        if (AllNPCs.Count > 0)
        {
            for (int i = 0; i < AllNPCs.Count; i++)
            {
                if (AllNPCs[i] != null)
                {
                    AllNPCs[i].ResetToInitialPose();
                }
            }
            return;
        }

        var npcs = FindObjectsByType<EvacuationNPCController>(FindObjectsInactive.Include);
        foreach (var npc in npcs)
        {
            if (npc != null)
            {
                npc.ResetToInitialPose();
            }
        }
    }

    private void Update()
    {
        CacheInitialStateAndBones();
        UpdateMovement(Time.deltaTime);
    }

    private void LateUpdate()
    {
        CacheInitialStateAndBones();
        UpdateHumanoidAnimation(Time.deltaTime);
    }

    private void UpdateMovement(float dt)
    {
        if (dt <= 0f)
        {
            return;
        }

        Vector3 desiredGoal = transform.position;
        Vector3 ultimateGoal = transform.position;
        bool shouldMove = false;
        float desiredTopSpeed = walkSpeed;

        if (currentState == NPCMovementState.FollowingPlayer)
        {
            EnsurePlayerReference();
            if (playerHeadTransform != null)
            {
                desiredGoal = ComputePlayerBackFormationPoint(out Vector3 finalSlotPos);
                ultimateGoal = finalSlotPos;
                float distToSlot = Vector2.Distance(
                    new Vector2(transform.position.x, transform.position.z),
                    new Vector2(finalSlotPos.x, finalSlotPos.z)
                );

                if (distToSlot > stoppingDistance)
                {
                    shouldMove = true;
                    float speedT = Mathf.InverseLerp(stoppingDistance, 3.2f, distToSlot);
                    desiredTopSpeed = Mathf.Lerp(walkSpeed * 0.78f, catchUpSpeed, speedT);

                    // Single-file chain pacing: smoothly regulate speed if getting too close to the NPC ahead in line
                    if (chainLeader != null)
                    {
                        float distToLeader = Vector2.Distance(
                            new Vector2(transform.position.x, transform.position.z),
                            new Vector2(chainLeader.transform.position.x, chainLeader.transform.position.z)
                        );
                        if (distToLeader < 1.15f)
                        {
                            float paceFactor = Mathf.InverseLerp(0.68f, 1.15f, distToLeader);
                            desiredTopSpeed *= paceFactor;
                            if (paceFactor < 0.05f)
                            {
                                shouldMove = false;
                            }
                        }
                    }
                }
            }
        }
        else if (currentState == NPCMovementState.MovingToDestination)
        {
            desiredGoal = currentTargetPosition;
            ultimateGoal = currentTargetPosition;
            float dist = Vector2.Distance(
                new Vector2(transform.position.x, transform.position.z),
                new Vector2(desiredGoal.x, desiredGoal.z)
            );

            if (dist > stoppingDistance)
            {
                shouldMove = true;
                float slowDown = Mathf.Clamp01(dist / 0.85f);
                desiredTopSpeed = Mathf.Lerp(walkSpeed * 0.45f, walkSpeed, slowDown);
            }
            else
            {
                currentState = NPCMovementState.IdleWaiting;
                shouldMove = false;
            }
        }

        // Route automatically through doorways and office corridors (Meeting Room -> Office Aisles -> Emergency Exit -> Street)
        Vector3 steerTarget = ResolveDoorwayWaypoint(transform.position, desiredGoal, ultimateGoal);
        currentTargetPosition = steerTarget;

        // Walk around desks, walls and fires along the NavMesh path (does not change the stored destination).
        if (shouldMove && useNavMesh)
        {
            steerTarget = ResolveNavMeshSteer(transform.position, steerTarget);
        }

        desiredTopSpeed *= ExternalSpeedMultiplier;
        float targetSpeed = shouldMove ? desiredTopSpeed : 0f;
        currentMoveSpeed = Mathf.MoveTowards(currentMoveSpeed, targetSpeed, speedSmoothRate * dt);

        if (currentMoveSpeed > 0.01f)
        {
            Vector3 toTarget = steerTarget - transform.position;
            toTarget.y = 0f;

            Vector3 desiredDir = toTarget.sqrMagnitude > 0.0004f ? toTarget.normalized : transform.forward;
            desiredDir = ApplyLocalObstacleAndNPCAvoidance(desiredDir);

            smoothedMoveDir = Vector3.Slerp(smoothedMoveDir, desiredDir, Mathf.Clamp01(dt * 10f));
            smoothedMoveDir.y = 0f;
            if (smoothedMoveDir.sqrMagnitude > 0.0001f)
            {
                smoothedMoveDir.Normalize();
                Quaternion targetRot = Quaternion.LookRotation(smoothedMoveDir, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRot, turnSpeedDegrees * dt);
            }

            float stepDist = currentMoveSpeed * dt;
            Vector3 moveDir = smoothedMoveDir;
            Vector3 waistOrigin = transform.position + Vector3.up * 0.85f;
            if (IsDirectionBlocked(waistOrigin, moveDir, stepDist + 0.30f))
            {
                // Try sliding around the obstacle rather than freezing in place
                bool foundSlide = false;
                for (int i = 0; i < SlideFallbackAngles.Length; i++)
                {
                    Vector3 altDir = Quaternion.Euler(0f, SlideFallbackAngles[i], 0f) * desiredDir;
                    if (!IsDirectionBlocked(waistOrigin, altDir, stepDist + 0.30f))
                    {
                        moveDir = altDir.normalized;
                        smoothedMoveDir = Vector3.Slerp(smoothedMoveDir, moveDir, 0.5f);
                        foundSlide = true;
                        break;
                    }
                }

                if (!foundSlide)
                {
                    stepDist = 0f;
                }
            }

            Vector3 nextPos = transform.position + moveDir * stepDist;
            if (TrySampleFloorY(nextPos, out float floorY))
            {
                nextPos.y = floorY + initialFloorOffsetY;
            }
            transform.position = nextPos;
        }
        else if ((currentState == NPCMovementState.FollowingPlayer || currentState == NPCMovementState.ReachedSafeZone) && playerHeadTransform != null)
        {
            // Face toward the player (or leader) naturally when waiting in line or at the safe zone
            Transform lookTarget = (chainLeader != null && currentState == NPCMovementState.FollowingPlayer)
                ? chainLeader.transform
                : playerHeadTransform;
            Vector3 toTarget = lookTarget.position - transform.position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude > 0.04f)
            {
                Quaternion lookRot = Quaternion.LookRotation(toTarget.normalized, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, lookRot, (turnSpeedDegrees * 0.6f) * dt);
            }
        }
    }

    /// <summary>
    /// Returns the next point to walk to along the NavMesh path toward <paramref name="target"/>.
    /// Returns <paramref name="target"/> unchanged when no complete path exists, so the old steering still applies.
    /// </summary>
    private Vector3 ResolveNavMeshSteer(Vector3 from, Vector3 target)
    {
        if (navPath == null)
        {
            navPath = new UnityEngine.AI.NavMeshPath();
        }

        float now = Time.time;
        if (now >= nextNavRepathTime || (target - lastNavGoal).sqrMagnitude > 0.36f)
        {
            nextNavRepathTime = now + 0.3f;
            lastNavGoal = target;
            navHasPath = false;

            if (UnityEngine.AI.NavMesh.SamplePosition(from, out UnityEngine.AI.NavMeshHit fromHit, 1.6f, UnityEngine.AI.NavMesh.AllAreas)
                && UnityEngine.AI.NavMesh.SamplePosition(target, out UnityEngine.AI.NavMeshHit toHit, 1.6f, UnityEngine.AI.NavMesh.AllAreas)
                && UnityEngine.AI.NavMesh.CalculatePath(fromHit.position, toHit.position, UnityEngine.AI.NavMesh.AllAreas, navPath)
                && navPath.status == UnityEngine.AI.NavMeshPathStatus.PathComplete)
            {
                navCornerCount = navPath.GetCornersNonAlloc(navCorners);
                navCornerIndex = 1;
                navHasPath = navCornerCount >= 2;
            }
        }

        if (!navHasPath)
        {
            return target;
        }

        while (navCornerIndex < navCornerCount - 1)
        {
            Vector3 flat = navCorners[navCornerIndex] - from;
            flat.y = 0f;
            if (flat.sqrMagnitude > 0.25f)
            {
                break;
            }
            navCornerIndex++;
        }

        Vector3 corner = navCorners[navCornerIndex];
        corner.y = from.y;
        return corner;
    }

    private Vector3 ComputePlayerBackFormationPoint(out Vector3 finalSlotPos)
    {
        Vector3 rawFwd = playerHeadTransform.forward;
        rawFwd.y = 0f;
        if (rawFwd.sqrMagnitude < 0.001f)
        {
            rawFwd = Vector3.forward;
        }
        Vector3 playerFlatFwd = rawFwd.normalized;

        if (groupManager == null)
        {
            groupManager = EvacuationNPCGroupManager.Instance;
        }

        // Primary: follow the player's walked breadcrumb trail step-by-step in single-file ("casi en fila india"),
        // immune to VR head rotation and never cutting corners into desks/walls.
        if (groupManager != null && groupManager.TryGetBreadcrumbTargetForNPC(
            transform.position,
            followBackDistance,
            followLateralOffset,
            out Vector3 nextSteerPos,
            out finalSlotPos))
        {
            // While still inside the meeting room and chain leader is ahead, follow cleanly behind leader
            bool insideMeetingRoom = transform.position.x > 2.32f && transform.position.z < -3.6f;
            if (insideMeetingRoom && chainLeader != null)
            {
                float distToLeader = Vector2.Distance(
                    new Vector2(transform.position.x, transform.position.z),
                    new Vector2(chainLeader.transform.position.x, chainLeader.transform.position.z)
                );
                if (distToLeader > 1.25f)
                {
                    Vector3 behindLeader = chainLeader.transform.position - chainLeader.transform.forward * 0.95f;
                    behindLeader.y = transform.position.y;
                    return behindLeader;
                }
            }

            return nextSteerPos;
        }

        // Fallback if no group manager is present
        Vector3 playerFlatRight = Vector3.Cross(Vector3.up, playerFlatFwd).normalized;
        Vector3 playerGroundPos = playerHeadTransform.position;
        playerGroundPos.y = transform.position.y;

        finalSlotPos = playerGroundPos
            - playerFlatFwd * followBackDistance
            + playerFlatRight * followLateralOffset;

        return finalSlotPos;
    }

    private Vector3 ResolveDoorwayWaypoint(Vector3 currentPos, Vector3 finalGoal, Vector3 ultimateGoal)
    {
        // 1. Meeting Room glass separator runs along X = 2.28 (for Z < 2.7). Clear open doorway is at Z = -4.98.
        bool npcInsideMeetingRoom = currentPos.x > 2.32f && currentPos.z < -3.6f;
        bool goalOutsideMeetingRoom = finalGoal.x < 2.18f || ultimateGoal.x < 2.18f || ultimateGoal.z < -11.9f;

        if (npcInsideMeetingRoom && goalOutsideMeetingRoom)
        {
            // Clear the interior chair at (2.76, -8.75) and swung door leaf at (2.45, -6.63) first
            if (currentPos.z < -6.10f && currentPos.x < 3.45f)
            {
                return new Vector3(3.65f, currentPos.y, -6.00f);
            }
            if (Mathf.Abs(currentPos.z - MeetingRoomDoorInsideWaypoint.z) > 0.50f && currentPos.x > 2.65f)
            {
                return new Vector3(MeetingRoomDoorInsideWaypoint.x, currentPos.y, MeetingRoomDoorInsideWaypoint.z);
            }
            return new Vector3(MeetingRoomDoorOutsideWaypoint.x, currentPos.y, MeetingRoomDoorOutsideWaypoint.z);
        }

        bool npcOutsideMeetingRoom = currentPos.x < 2.20f;
        bool goalInsideMeetingRoom = finalGoal.x > 2.40f && finalGoal.z < -3.6f && finalGoal.z > -11.7f;
        if (npcOutsideMeetingRoom && goalInsideMeetingRoom)
        {
            if (Mathf.Abs(currentPos.z - MeetingRoomDoorOutsideWaypoint.z) > 0.50f && currentPos.x < 1.85f)
            {
                return new Vector3(MeetingRoomDoorOutsideWaypoint.x, currentPos.y, MeetingRoomDoorOutsideWaypoint.z);
            }
            return new Vector3(MeetingRoomDoorInsideWaypoint.x, currentPos.y, MeetingRoomDoorInsideWaypoint.z);
        }

        // 2. Central Office Desk Islands (X in [-2.6, +0.2], Z in [-10.20, -3.7] and [-1.8, +1.1]):
        // Route cleanly via the East/South corridor (Z = -10.95) or central cross-aisle (Z = -2.75) when crossing East -> West.
        bool npcInsideMainOffice = currentPos.z > -11.80f;
        Vector3 effectiveWestGoal = ultimateGoal.x < -2.10f ? ultimateGoal : finalGoal;
        if (npcInsideMainOffice && currentPos.x > -0.45f && effectiveWestGoal.x < -2.10f)
        {
            if (effectiveWestGoal.z < -6.0f)
            {
                // Walk south down East corridor (X = 1.25) past Desk2(1) bottom edge (Z = -10.20) to Z = -10.95, then head West
                if (currentPos.z > -10.60f && currentPos.x > 0.25f)
                {
                    return new Vector3(1.25f, currentPos.y, -10.95f);
                }
                return new Vector3(EmergencyDoorInsideWaypoint.x, currentPos.y, -10.95f);
            }
            else
            {
                // Heading toward North-West office area: use the wide central cross-aisle at Z = -2.75
                if (Mathf.Abs(currentPos.z - (-2.75f)) > 0.65f && currentPos.x > 0.25f)
                {
                    return new Vector3(1.25f, currentPos.y, -2.75f);
                }
                return new Vector3(-3.35f, currentPos.y, -2.75f);
            }
        }

        // 3. Emergency Exit Door in South Wall (Z = -11.85, clear open passage center X = -4.25):
        bool goalOutsideBuilding = finalGoal.z < -11.95f || ultimateGoal.z < -11.95f;
        if (currentPos.z > -12.40f && goalOutsideBuilding)
        {
            if (cachedEmergencyDoor == null)
            {
                cachedEmergencyDoor = FindAnyObjectByType<EmergencyExitDoor>();
            }

            // Wait right inside the exit doorway if the emergency door is still closed
            if (cachedEmergencyDoor != null && !cachedEmergencyDoor.IsOpen)
            {
                return new Vector3(EmergencyDoorInsideWaypoint.x, currentPos.y, EmergencyDoorInsideWaypoint.z);
            }

            // Align with the doorway center (-4.25, -10.95) before stepping straight out to (-4.25, -13.10)
            if (Mathf.Abs(currentPos.x - EmergencyDoorInsideWaypoint.x) > 0.35f && currentPos.z > -11.50f)
            {
                return new Vector3(EmergencyDoorInsideWaypoint.x, currentPos.y, EmergencyDoorInsideWaypoint.z);
            }

            return new Vector3(EmergencyDoorOutsideWaypoint.x, currentPos.y, EmergencyDoorOutsideWaypoint.z);
        }

        return finalGoal;
    }

    private Vector3 ApplyLocalObstacleAndNPCAvoidance(Vector3 desiredDir)
    {
        Vector3 steer = desiredDir;

        // 1. Gentle lateral personal-space separation from other NPCs (reduced so single-file doorways never jam)
        for (int i = 0; i < AllNPCs.Count; i++)
        {
            EvacuationNPCController other = AllNPCs[i];
            if (other == null || other == this)
            {
                continue;
            }

            Vector3 diff = transform.position - other.transform.position;
            diff.y = 0f;
            float dist = diff.magnitude;
            if (dist > 0.001f && dist < npcSeparationRadius)
            {
                float pushStrength = (1f - (dist / npcSeparationRadius)) * 0.65f;
                steer += (diff / dist) * pushStrength;
            }
        }

        // 2. Multi-ray obstacle avoidance at waist height
        Vector3 rayOrigin = transform.position + Vector3.up * 0.85f;
        if (IsDirectionBlocked(rayOrigin, desiredDir, obstacleAvoidDistance))
        {
            for (int i = 0; i < SteerCandidateAngles.Length; i++)
            {
                Vector3 testDir = Quaternion.Euler(0f, SteerCandidateAngles[i], 0f) * desiredDir;
                if (!IsDirectionBlocked(rayOrigin, testDir, obstacleAvoidDistance * 0.88f))
                {
                    steer = Vector3.Lerp(steer, testDir, 0.78f);
                    break;
                }
            }
        }

        steer.y = 0f;
        return steer.sqrMagnitude > 0.0001f ? steer.normalized : desiredDir;
    }

    private bool IsDirectionBlocked(Vector3 origin, Vector3 dir, float distance)
    {
        int hitCount = Physics.SphereCastNonAlloc(
            origin,
            0.20f,
            dir,
            SharedRayHits,
            distance,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            Collider col = SharedRayHits[i].collider;
            if (col == null || col.isTrigger || col == capsuleCol || col.transform.IsChildOf(transform))
            {
                continue;
            }

            // Ignore floors
            if (SharedRayHits[i].normal.y > 0.65f)
            {
                continue;
            }

            if (EvacuationNPCGroupManager.IsSolidNPCObstacle(col))
            {
                return true;
            }
        }
        return false;
    }

    private bool TrySampleFloorY(Vector3 worldPos, out float floorY)
    {
        float dx = Mathf.Abs(worldPos.x - lastFloorSampleXZ.x);
        float dz = Mathf.Abs(worldPos.z - lastFloorSampleXZ.y);
        if (hasCachedFloorY && (dx + dz) < 0.22f)
        {
            floorY = cachedFloorY;
            return true;
        }

        float maxAllowedFloorY = Mathf.Min(0.45f, worldPos.y + 0.25f);
        Vector3 origin = new Vector3(worldPos.x, maxAllowedFloorY + 0.35f, worldPos.z);
        int hitCount = Physics.RaycastNonAlloc(
            origin,
            Vector3.down,
            SharedRayHits,
            2.0f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        float bestY = float.NegativeInfinity;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            Collider c = SharedRayHits[i].collider;
            if (c == null || c.isTrigger || c == capsuleCol || c.transform.IsChildOf(transform))
            {
                continue;
            }
            if (SharedRayHits[i].normal.y > 0.7f && SharedRayHits[i].point.y <= maxAllowedFloorY && SharedRayHits[i].point.y > bestY)
            {
                bestY = SharedRayHits[i].point.y;
                found = true;
            }
        }

        floorY = found ? bestY : 0f;
        if (found)
        {
            lastFloorSampleXZ = new Vector2(worldPos.x, worldPos.z);
            cachedFloorY = bestY;
            hasCachedFloorY = true;
        }
        return found;
    }

    private void UpdateHumanoidAnimation(float dt)
    {
        float normSpeed = Mathf.Clamp01(currentMoveSpeed / Mathf.Max(0.1f, walkSpeed));
        walkWeight = Mathf.MoveTowards(walkWeight, normSpeed, dt * 6.0f);

        if (walkWeight > 0.001f)
        {
            walkPhase += dt * Mathf.Lerp(2.2f, walkCycleFrequency, normSpeed) * Mathf.PI * 2f;
            if (walkPhase > Mathf.PI * 200f)
            {
                walkPhase -= Mathf.PI * 200f;
            }
        }

        float s = Mathf.Sin(walkPhase);
        float c = Mathf.Cos(walkPhase);

        // Emotional reaction pose (scared: hands up near the face and crouched; cough: hand to mouth and doubled over).
        reactionWeight = Mathf.MoveTowards(reactionWeight, reactionPose == ReactionPose.None ? 0f : 1f, dt * 4f);
        float reactSpine = 0f;
        float reactLeftUpper = 0f, reactLeftElbow = 0f, reactRightUpper = 0f, reactRightElbow = 0f;
        float reactHeadYaw = 0f;
        if (reactionWeight > 0.001f)
        {
            float t = Time.time + idlePhaseOffset;
            if (reactionPose == ReactionPose.Scared)
            {
                float tremble = Mathf.Sin(t * 16f) * 3.5f;
                reactSpine = 9f;
                reactLeftUpper = -62f + tremble;
                reactRightUpper = -62f - tremble;
                reactLeftElbow = -105f;
                reactRightElbow = -105f;
                reactHeadYaw = Mathf.Sin(t * 5.5f) * 22f;
            }
            else
            {
                // Short cough bursts roughly every 3 seconds
                float burst = Mathf.Repeat(t, 3.2f) < 1.2f ? Mathf.Pow(Mathf.Max(0f, Mathf.Sin(t * 9f)), 2f) : 0f;
                reactSpine = 10f + 16f * burst;
                reactRightUpper = -55f;
                reactRightElbow = -118f;
                reactLeftUpper = -12f;
                reactLeftElbow = -20f;
                reactHeadYaw = 0f;
            }
        }

        // Idle subtle breathing
        float breathTime = Time.time * 1.85f + idlePhaseOffset;
        float breathPitch = Mathf.Sin(breathTime) * 1.3f * (1f - walkWeight * 0.5f);

        // 1. Hips vertical walk bob & subtle sway
        if (hipsBone.isValid)
        {
            float bobY = Mathf.Abs(Mathf.Sin(walkPhase)) * walkHipBobAmplitude * walkWeight;
            hipsBone.bone.localPosition = hipsBone.restLocalPosition + Vector3.up * bobY;

            float hipYaw = s * 3.5f * walkWeight;
            hipsBone.bone.localRotation = hipsBone.restLocalRotation
                * Quaternion.AngleAxis(hipYaw, hipsBone.localYawAxis);
        }

        // 2. Spine & Chest forward walk lean + counter-twist + breathing
        if (spineBone.isValid)
        {
            float spinePitch = 2.5f * walkWeight + breathPitch * 0.5f + reactSpine * reactionWeight;
            float spineYaw = -s * 3.2f * walkWeight;
            spineBone.bone.localRotation = spineBone.restLocalRotation
                * Quaternion.AngleAxis(spinePitch, spineBone.localPitchAxis)
                * Quaternion.AngleAxis(spineYaw, spineBone.localYawAxis);
        }

        if (chestBone.isValid)
        {
            float chestPitch = 1.8f * walkWeight + breathPitch;
            float chestYaw = -s * 3.5f * walkWeight;
            chestBone.bone.localRotation = chestBone.restLocalRotation
                * Quaternion.AngleAxis(chestPitch, chestBone.localPitchAxis)
                * Quaternion.AngleAxis(chestYaw, chestBone.localYawAxis);
        }

        // 3. Legs & Knees (around transform.right: negative pitch = swing FORWARD, positive pitch = swing BACKWARD / knee bend)
        // Left leg phase = +s (forward when s > 0), Right leg phase = -s (forward when s < 0)
        float leftThighPitch = -s * maxThighSwingDegrees * walkWeight;
        float rightThighPitch = s * maxThighSwingDegrees * walkWeight;

        // Knee bends backward (+pitch > 0) during lift/swing-through phase
        float leftKneeFlex = (Mathf.Max(0f, -c) * 0.85f + 0.15f * Mathf.Abs(s)) * maxKneeBendDegrees * walkWeight;
        float rightKneeFlex = (Mathf.Max(0f, c) * 0.85f + 0.15f * Mathf.Abs(s)) * maxKneeBendDegrees * walkWeight;

        float leftAnklePitch = (c * 12f) * walkWeight;
        float rightAnklePitch = (-c * 12f) * walkWeight;

        ApplyPitch(leftUpperLeg, leftThighPitch);
        ApplyPitch(leftLowerLeg, leftKneeFlex);
        ApplyPitch(leftFoot, leftAnklePitch);

        ApplyPitch(rightUpperLeg, rightThighPitch);
        ApplyPitch(rightLowerLeg, rightKneeFlex);
        ApplyPitch(rightFoot, rightAnklePitch);

        // 4. Arms & Forearms (opposite to legs: when left leg swings forward, right arm swings forward)
        float leftArmPitch = s * maxArmSwingDegrees * walkWeight;
        float rightArmPitch = -s * maxArmSwingDegrees * walkWeight;

        // Forearm bends forward (-pitch < 0) with natural walking elbow bend
        float leftElbowBend = -(8f + Mathf.Max(0f, -s) * 14f) * walkWeight;
        float rightElbowBend = -(8f + Mathf.Max(0f, s) * 14f) * walkWeight;

        if (reactionWeight > 0.001f)
        {
            leftArmPitch = Mathf.Lerp(leftArmPitch, reactLeftUpper, reactionWeight);
            leftElbowBend = Mathf.Lerp(leftElbowBend, reactLeftElbow, reactionWeight);
            rightArmPitch = Mathf.Lerp(rightArmPitch, reactRightUpper, reactionWeight);
            rightElbowBend = Mathf.Lerp(rightElbowBend, reactRightElbow, reactionWeight);
        }

        ApplyPitch(leftUpperArm, leftArmPitch);
        ApplyPitch(leftLowerArm, leftElbowBend);

        ApplyPitch(rightUpperArm, rightArmPitch);
        ApplyPitch(rightLowerArm, rightElbowBend);

        // 5. Head & Neck stabilization / idle look toward nearby player
        if (headBone.isValid)
        {
            float headYaw = Mathf.Sin(breathTime * 0.55f) * 4.0f * (1f - walkWeight);
            if (lookAtPlayerWhenIdleNearby && walkWeight < 0.25f)
            {
                EnsurePlayerReference();
                if (playerHeadTransform != null)
                {
                    Vector3 toPlayer = playerHeadTransform.position - headBone.bone.position;
                    float dist = toPlayer.magnitude;
                    if (dist < 4.5f && dist > 0.3f)
                    {
                        Vector3 localDir = transform.InverseTransformDirection(toPlayer.normalized);
                        float angleToPlayer = Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg;
                        if (Mathf.Abs(angleToPlayer) < 70f)
                        {
                            headYaw = Mathf.Clamp(angleToPlayer * 0.55f, -35f, 35f);
                        }
                    }
                }
            }

            headYaw = Mathf.Lerp(headYaw, reactHeadYaw, reactionWeight);

            headBone.bone.localRotation = headBone.restLocalRotation
                * Quaternion.AngleAxis(headYaw, headBone.localYawAxis);
        }
    }

    private static void ApplyPitch(BonePoseBinding binding, float pitchDegrees)
    {
        if (!binding.isValid || binding.bone == null)
        {
            return;
        }
        binding.bone.localRotation = binding.restLocalRotation
            * Quaternion.AngleAxis(pitchDegrees, binding.localPitchAxis);
    }

    private void RestoreAllBonesToRest()
    {
        RestoreBone(hipsBone, true);
        RestoreBone(spineBone, false);
        RestoreBone(chestBone, false);
        RestoreBone(neckBone, false);
        RestoreBone(headBone, false);
        RestoreBone(leftUpperLeg, false);
        RestoreBone(leftLowerLeg, false);
        RestoreBone(leftFoot, false);
        RestoreBone(rightUpperLeg, false);
        RestoreBone(rightLowerLeg, false);
        RestoreBone(rightFoot, false);
        RestoreBone(leftUpperArm, false);
        RestoreBone(leftLowerArm, false);
        RestoreBone(rightUpperArm, false);
        RestoreBone(rightLowerArm, false);
    }

    private static void RestoreBone(BonePoseBinding binding, bool restorePos)
    {
        if (!binding.isValid || binding.bone == null)
        {
            return;
        }
        binding.bone.localRotation = binding.restLocalRotation;
        if (restorePos)
        {
            binding.bone.localPosition = binding.restLocalPosition;
        }
    }

    private void EnsurePlayerReference()
    {
        if (playerHeadTransform != null)
        {
            return;
        }

        Camera mainCam = Camera.main;
        if (mainCam != null)
        {
            playerHeadTransform = mainCam.transform;
            return;
        }

        XROrigin xrOrigin = FindAnyObjectByType<XROrigin>();
        if (xrOrigin != null)
        {
            playerHeadTransform = xrOrigin.Camera != null ? xrOrigin.Camera.transform : xrOrigin.transform;
        }
    }
}
