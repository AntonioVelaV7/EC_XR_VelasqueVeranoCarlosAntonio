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
    private float npcSeparationRadius = 0.85f;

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

    // Meeting room doorway waypoints (separator wall is at X = 2.28, open doorway is at Z = -4.95)
    private static readonly Vector3 MeetingRoomDoorInsideWaypoint = new Vector3(3.15f, 0.056f, -4.95f);
    private static readonly Vector3 MeetingRoomDoorOutsideWaypoint = new Vector3(1.45f, 0.056f, -4.95f);

    private Animator animator;
    private CapsuleCollider capsuleCol;
    private Transform playerHeadTransform;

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

    public void ApplyDefaultFormationOffsets(int slotIndex)
    {
        formationSlotIndex = slotIndex;
        switch (slotIndex)
        {
            case 0:
                followBackDistance = 1.45f;
                followLateralOffset = 0.0f;
                break;
            case 1:
                followBackDistance = 2.00f;
                followLateralOffset = -0.65f;
                break;
            case 2:
                followBackDistance = 2.00f;
                followLateralOffset = 0.65f;
                break;
            default:
                followBackDistance = 1.5f + (slotIndex / 2) * 0.75f;
                followLateralOffset = (slotIndex % 2 == 1 ? -0.7f : 0.7f);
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

        RestoreAllBonesToRest();
    }

    /// <summary>
    /// Resets all EvacuationNPCController instances in the scene to their initial positions.
    /// </summary>
    public static void ResetAllNPCs()
    {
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
        bool shouldMove = false;
        float desiredTopSpeed = walkSpeed;

        if (currentState == NPCMovementState.FollowingPlayer)
        {
            EnsurePlayerReference();
            if (playerHeadTransform != null)
            {
                desiredGoal = ComputePlayerBackFormationPoint(out Vector3 playerFlatFwd);
                float distToSlot = Vector2.Distance(
                    new Vector2(transform.position.x, transform.position.z),
                    new Vector2(desiredGoal.x, desiredGoal.z)
                );

                if (distToSlot > stoppingDistance)
                {
                    shouldMove = true;
                    float speedT = Mathf.InverseLerp(stoppingDistance, 3.2f, distToSlot);
                    desiredTopSpeed = Mathf.Lerp(walkSpeed * 0.75f, catchUpSpeed, speedT);
                }
            }
        }
        else if (currentState == NPCMovementState.MovingToDestination)
        {
            desiredGoal = currentTargetPosition;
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

        // Route automatically through the Meeting Room doorway if crossing separator wall X = 2.28
        Vector3 steerTarget = ResolveDoorwayWaypoint(transform.position, desiredGoal);
        currentTargetPosition = steerTarget;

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
            Vector3 moveVec = smoothedMoveDir * stepDist;
            Vector3 waistOrigin = transform.position + Vector3.up * 0.85f;
            if (IsDirectionBlocked(waistOrigin, smoothedMoveDir, stepDist + 0.32f))
            {
                moveVec = Vector3.zero;
            }

            Vector3 nextPos = transform.position + moveVec;
            if (TrySampleFloorY(nextPos, out float floorY))
            {
                nextPos.y = floorY + initialFloorOffsetY;
            }
            transform.position = nextPos;
        }
        else if (currentState == NPCMovementState.FollowingPlayer && playerHeadTransform != null)
        {
            // Face toward the player when standing behind them waiting
            Vector3 toPlayer = playerHeadTransform.position - transform.position;
            toPlayer.y = 0f;
            if (toPlayer.sqrMagnitude > 0.04f)
            {
                Quaternion lookRot = Quaternion.LookRotation(toPlayer.normalized, Vector3.up);
                transform.rotation = Quaternion.RotateTowards(transform.rotation, lookRot, (turnSpeedDegrees * 0.6f) * dt);
            }
        }
    }

    private Vector3 ComputePlayerBackFormationPoint(out Vector3 playerFlatFwd)
    {
        Vector3 rawFwd = playerHeadTransform.forward;
        rawFwd.y = 0f;
        if (rawFwd.sqrMagnitude < 0.001f)
        {
            rawFwd = Vector3.forward;
        }
        playerFlatFwd = rawFwd.normalized;
        Vector3 playerFlatRight = Vector3.Cross(Vector3.up, playerFlatFwd).normalized;

        Vector3 playerGroundPos = playerHeadTransform.position;
        playerGroundPos.y = transform.position.y;

        Vector3 desiredSlot = playerGroundPos
            - playerFlatFwd * followBackDistance
            + playerFlatRight * followLateralOffset;

        // Clamp formation slot so it never lands behind a wall relative to the player
        Vector3 castOrigin = playerGroundPos + Vector3.up * 0.85f;
        Vector3 toSlot = (desiredSlot + Vector3.up * 0.85f) - castOrigin;
        float slotDist = toSlot.magnitude;
        if (slotDist > 0.05f)
        {
            Vector3 slotDir = toSlot / slotDist;
            RaycastHit[] hits = Physics.RaycastAll(castOrigin, slotDir, slotDist + 0.35f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float closestWall = slotDist;
            bool hitWall = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c == capsuleCol || c.transform.IsChildOf(transform) || hits[i].normal.y > 0.65f)
                {
                    continue;
                }
                if (c.GetComponentInParent<EvacuationNPCController>() != null)
                {
                    continue;
                }
                if (hits[i].distance < closestWall)
                {
                    closestWall = hits[i].distance;
                    hitWall = true;
                }
            }

            if (hitWall)
            {
                float safeDist = Mathf.Max(0.55f, closestWall - 0.42f);
                desiredSlot = playerGroundPos + new Vector3(slotDir.x, 0f, slotDir.z) * safeDist;
            }
        }

        return desiredSlot;
    }

    private Vector3 ResolveDoorwayWaypoint(Vector3 currentPos, Vector3 finalGoal)
    {
        // Meeting room glass separator runs along X = 2.28 (for Z < 2.7). Open doorway is at Z = -4.95.
        bool npcInsideMeetingRoom = currentPos.x > 2.35f && currentPos.z < -3.5f;
        bool goalOutsideMeetingRoom = finalGoal.x < 2.15f;

        if (npcInsideMeetingRoom && goalOutsideMeetingRoom)
        {
            // First align with the doorway on the inside (3.15, -4.95), then step through to (1.45, -4.95)
            if (Mathf.Abs(currentPos.z - MeetingRoomDoorInsideWaypoint.z) > 0.55f && currentPos.x > 2.75f)
            {
                return new Vector3(MeetingRoomDoorInsideWaypoint.x, currentPos.y, MeetingRoomDoorInsideWaypoint.z);
            }
            return new Vector3(MeetingRoomDoorOutsideWaypoint.x, currentPos.y, MeetingRoomDoorOutsideWaypoint.z);
        }

        bool npcOutsideMeetingRoom = currentPos.x < 2.20f;
        bool goalInsideMeetingRoom = finalGoal.x > 2.40f && finalGoal.z < -3.5f;
        if (npcOutsideMeetingRoom && goalInsideMeetingRoom)
        {
            if (Mathf.Abs(currentPos.z - MeetingRoomDoorOutsideWaypoint.z) > 0.55f && currentPos.x < 1.85f)
            {
                return new Vector3(MeetingRoomDoorOutsideWaypoint.x, currentPos.y, MeetingRoomDoorOutsideWaypoint.z);
            }
            return new Vector3(MeetingRoomDoorInsideWaypoint.x, currentPos.y, MeetingRoomDoorInsideWaypoint.z);
        }

        return finalGoal;
    }

    private Vector3 ApplyLocalObstacleAndNPCAvoidance(Vector3 desiredDir)
    {
        Vector3 steer = desiredDir;

        // 1. Personal-space separation from other NPCs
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
                float pushStrength = (1f - (dist / npcSeparationRadius)) * 1.35f;
                steer += (diff / dist) * pushStrength;
            }
        }

        // 2. Multi-ray obstacle avoidance at waist height
        Vector3 rayOrigin = transform.position + Vector3.up * 0.85f;
        if (IsDirectionBlocked(rayOrigin, desiredDir, obstacleAvoidDistance))
        {
            float[] candidateAngles = new float[] { 30f, -30f, 60f, -60f, 90f, -90f };
            for (int i = 0; i < candidateAngles.Length; i++)
            {
                Vector3 testDir = Quaternion.Euler(0f, candidateAngles[i], 0f) * desiredDir;
                if (!IsDirectionBlocked(rayOrigin, testDir, obstacleAvoidDistance * 0.9f))
                {
                    steer = Vector3.Lerp(steer, testDir, 0.75f);
                    break;
                }
            }
        }

        steer.y = 0f;
        return steer.sqrMagnitude > 0.0001f ? steer.normalized : desiredDir;
    }

    private bool IsDirectionBlocked(Vector3 origin, Vector3 dir, float distance)
    {
        RaycastHit[] hits = Physics.SphereCastAll(origin, 0.22f, dir, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits.Length; i++)
        {
            Collider col = hits[i].collider;
            if (col == null || col == capsuleCol || col.transform.IsChildOf(transform))
            {
                continue;
            }
            // Ignore floors
            if (hits[i].normal.y > 0.65f)
            {
                continue;
            }
            return true;
        }
        return false;
    }

    private bool TrySampleFloorY(Vector3 worldPos, out float floorY)
    {
        Vector3 origin = new Vector3(worldPos.x, worldPos.y + 1.1f, worldPos.z);
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 2.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float bestY = float.NegativeInfinity;
        bool found = false;

        for (int i = 0; i < hits.Length; i++)
        {
            Collider c = hits[i].collider;
            if (c == null || c == capsuleCol || c.transform.IsChildOf(transform))
            {
                continue;
            }
            if (hits[i].normal.y > 0.7f && hits[i].point.y > bestY)
            {
                bestY = hits[i].point.y;
                found = true;
            }
        }

        floorY = found ? bestY : 0f;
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
            float spinePitch = 2.5f * walkWeight + breathPitch * 0.5f;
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
