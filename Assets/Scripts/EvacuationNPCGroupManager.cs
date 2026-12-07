using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates the group of evacuation NPCs in the office meeting room.
/// Maintains a walked breadcrumb trail of the player so NPCs follow behind the player's back
/// in a natural single-file chain ("casi en fila india") without spinning when the VR player
/// rotates their head, validates fire/proximity conditions for voice commands ("Vamos" / "Síganme"),
/// and tracks safe arrival at the outdoor evacuation goal zone.
/// </summary>
[DisallowMultipleComponent]
public class EvacuationNPCGroupManager : MonoBehaviour
{
    [Header("NPC Group References")]
    [Tooltip("List of evacuation NPCs managed by this coordinator. Auto-populated from children if empty.")]
    [SerializeField]
    private List<EvacuationNPCController> npcControllers = new List<EvacuationNPCController>();

    [Header("Voice Call & Evacuation Conditions")]
    [Tooltip("If true, requires all fires in the office to be extinguished before NPCs obey 'Vamos' / 'Síganme'.")]
    [SerializeField]
    private bool requireFiresExtinguishedToFollow = true;

    [Tooltip("Maximum horizontal distance (meters) from the player to the nearest survivor (or meeting room) to hear the voice command.")]
    [Range(2.5f, 15.0f)]
    [SerializeField]
    private float maxVoiceCallDistance = 6.8f;

    [Header("Single-File Trail Settings (Fila India)")]
    [Tooltip("Minimum horizontal distance the player must walk before recording a new breadcrumb point.")]
    [SerializeField]
    private float breadcrumbSpacing = 0.28f;

    [Tooltip("Maximum number of walked breadcrumb points stored behind the player.")]
    [SerializeField]
    private int maxBreadcrumbs = 140;

    [Header("Runtime Status (Read Only)")]
    [SerializeField]
    private bool isGroupFollowingPlayer = false;

    [SerializeField]
    private bool hasGroupReachedSafeZone = false;

    private readonly List<Vector3> playerTrail = new List<Vector3>(144);
    private Camera playerCamera;
    private static readonly RaycastHit[] SharedSphereCastHits = new RaycastHit[32];
    private static readonly Dictionary<Collider, byte> ObstacleColliderCache = new Dictionary<Collider, byte>(256); // 1 = ignore, 2 = solid obstacle, 3 = emergency door

    public static EvacuationNPCGroupManager Instance { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticCachesOnLoad()
    {
        ObstacleColliderCache.Clear();
        if (Instance == null)
        {
            Instance = null;
        }
    }

    public IReadOnlyList<EvacuationNPCController> NPCs => npcControllers;

    public bool IsGroupFollowingPlayer => isGroupFollowingPlayer;

    public bool HasGroupReachedSafeZone => hasGroupReachedSafeZone;

    public float MaxVoiceCallDistance => maxVoiceCallDistance;

    public bool RequireFiresExtinguishedToFollow
    {
        get => requireFiresExtinguishedToFollow;
        set => requireFiresExtinguishedToFollow = value;
    }

    private void Awake()
    {
        Instance = this;
        AutoPopulateNPCs();
    }

    private void OnEnable()
    {
        Instance = this;
        AutoPopulateNPCs();
    }

    private void Update()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        UpdatePlayerBreadcrumbTrail();
    }

    public void AutoPopulateNPCs()
    {
        if (npcControllers == null)
        {
            npcControllers = new List<EvacuationNPCController>();
        }

        bool hasNull = false;
        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] == null)
            {
                hasNull = true;
                break;
            }
        }

        if (!hasNull && npcControllers.Count > 0 && Application.isPlaying)
        {
            return;
        }

        for (int i = npcControllers.Count - 1; i >= 0; i--)
        {
            if (npcControllers[i] == null)
            {
                npcControllers.RemoveAt(i);
            }
        }

        if (npcControllers.Count == 0)
        {
            var found = GetComponentsInChildren<EvacuationNPCController>(true);
            for (int i = 0; i < found.Length; i++)
            {
                npcControllers.Add(found[i]);
            }
        }

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].ApplyDefaultFormationOffsets(i);
                EvacuationNPCController leader = (i > 0) ? npcControllers[i - 1] : null;
                npcControllers[i].SetChainLeader(leader, this);
            }
        }
    }

    private void EnsurePlayerCamera()
    {
        if (playerCamera == null)
        {
            playerCamera = Camera.main;
        }
    }

    private void UpdatePlayerBreadcrumbTrail()
    {
        EnsurePlayerCamera();
        if (playerCamera == null)
        {
            return;
        }

        Vector3 flatPlayerPos = new Vector3(playerCamera.transform.position.x, 0f, playerCamera.transform.position.z);

        if (playerTrail.Count == 0)
        {
            playerTrail.Add(flatPlayerPos);
            return;
        }

        Vector3 lastPoint = playerTrail[playerTrail.Count - 1];
        float movedDist = Vector3.Distance(flatPlayerPos, lastPoint);
        if (movedDist >= breadcrumbSpacing)
        {
            playerTrail.Add(flatPlayerPos);
            while (playerTrail.Count > maxBreadcrumbs)
            {
                playerTrail.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Computes both the final single-file slot at <paramref name="distanceBehindPlayer"/> meters behind the player
    /// AND the next reachable breadcrumb along the player's walked path so NPCs never cut corners into desks/walls
    /// even if the player sprints far ahead.
    /// </summary>
    public bool TryGetBreadcrumbTargetForNPC(
        Vector3 npcWorldPos,
        float distanceBehindPlayer,
        float lateralOffset,
        out Vector3 nextSteerPos,
        out Vector3 finalSlotWorldPos)
    {
        if (!TryGetTrailSlotWithIndex(distanceBehindPlayer, lateralOffset, npcWorldPos.y, out finalSlotWorldPos, out int slotTrailIndex))
        {
            nextSteerPos = finalSlotWorldPos;
            return false;
        }

        Vector2 npcFlat = new Vector2(npcWorldPos.x, npcWorldPos.z);
        Vector2 slotFlat = new Vector2(finalSlotWorldPos.x, finalSlotWorldPos.z);

        // Direct path if close or unobstructed to final slot
        if (Vector2.Distance(npcFlat, slotFlat) <= 1.8f || !HasObstacleBetween(npcWorldPos, finalSlotWorldPos))
        {
            nextSteerPos = finalSlotWorldPos;
            return true;
        }

        if (playerTrail.Count == 0)
        {
            nextSteerPos = finalSlotWorldPos;
            return true;
        }

        int maxIdx = Mathf.Clamp(slotTrailIndex, 0, playerTrail.Count - 1);

        // Find the closest breadcrumb to the NPC first, then advance forward along unobstructed breadcrumbs
        int closestIdx = 0;
        float closestDist = float.MaxValue;
        for (int i = 0; i <= maxIdx; i++)
        {
            Vector3 pt = playerTrail[i];
            float d = Vector2.Distance(npcFlat, new Vector2(pt.x, pt.z));
            if (d < closestDist)
            {
                closestDist = d;
                closestIdx = i;
            }
        }

        // Advance from maxIdx down to closestIdx+1 looking for the furthest visible breadcrumb ahead on the trail
        int chosenIdx = Mathf.Min(maxIdx, closestIdx + 2);
        int span = maxIdx - closestIdx;
        int step = span > 12 ? 3 : (span > 5 ? 2 : 1);
        for (int i = maxIdx; i >= closestIdx; i -= step)
        {
            Vector3 candidate = new Vector3(playerTrail[i].x, npcWorldPos.y, playerTrail[i].z);
            if (!HasObstacleBetween(npcWorldPos, candidate))
            {
                chosenIdx = i;
                break;
            }
        }

        Vector3 chosen = playerTrail[Mathf.Clamp(chosenIdx, 0, maxIdx)];
        nextSteerPos = new Vector3(chosen.x, npcWorldPos.y, chosen.z);
        return true;
    }

    public static bool IsSolidNPCObstacle(Collider col)
    {
        if (col == null || col.isTrigger)
        {
            return false;
        }

        if (ObstacleColliderCache.TryGetValue(col, out byte cachedState))
        {
            if (cachedState == 1) return false;
            if (cachedState == 2) return true;
            if (cachedState == 3)
            {
                EmergencyExitDoor door = col.GetComponentInParent<EmergencyExitDoor>();
                return door == null || !door.IsOpen;
            }
        }

        if (col.gameObject.name.Contains("ParticleHitReceiver")
            || col.GetComponent<ParticleCollisionForwarder>() != null
            || col.GetComponentInParent<ExtinguishableFire>() != null
            || col.GetComponentInParent<CharacterController>() != null
            || col.GetComponentInParent<ExtinguisherController>() != null
            || col.GetComponentInParent<Canvas>() != null
            || col.GetComponentInParent<EvacuationNPCController>() != null)
        {
            ObstacleColliderCache[col] = 1;
            return false;
        }

        EmergencyExitDoor exitDoor = col.GetComponentInParent<EmergencyExitDoor>();
        if (exitDoor != null)
        {
            ObstacleColliderCache[col] = 3;
            return !exitDoor.IsOpen;
        }

        ObstacleColliderCache[col] = 2;
        return true;
    }

    private static bool HasObstacleBetween(Vector3 fromWorld, Vector3 toWorld)
    {
        Vector3 a = new Vector3(fromWorld.x, fromWorld.y + 0.85f, fromWorld.z);
        Vector3 b = new Vector3(toWorld.x, fromWorld.y + 0.85f, toWorld.z);
        Vector3 diff = b - a;
        float dist = diff.magnitude;
        if (dist < 0.15f)
        {
            return false;
        }

        int hitCount = Physics.SphereCastNonAlloc(
            a,
            0.18f,
            diff / dist,
            SharedSphereCastHits,
            dist - 0.10f,
            Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            if (SharedSphereCastHits[i].normal.y > 0.65f)
            {
                continue;
            }

            if (IsSolidNPCObstacle(SharedSphereCastHits[i].collider))
            {
                return true;
            }
        }

        return false;
    }

    public bool TryGetTrailSlotBehindPlayer(float distanceBehindPlayer, float lateralOffset, float referenceY, out Vector3 slotWorldPos)
    {
        return TryGetTrailSlotWithIndex(distanceBehindPlayer, lateralOffset, referenceY, out slotWorldPos, out _);
    }

    private bool TryGetTrailSlotWithIndex(float distanceBehindPlayer, float lateralOffset, float referenceY, out Vector3 slotWorldPos, out int trailIndex)
    {
        trailIndex = playerTrail.Count - 1;
        EnsurePlayerCamera();
        if (playerCamera == null)
        {
            slotWorldPos = Vector3.zero;
            return false;
        }

        Vector3 currentHeadFlat = new Vector3(playerCamera.transform.position.x, 0f, playerCamera.transform.position.z);
        float remaining = Mathf.Max(0.5f, distanceBehindPlayer);

        Vector3 segEnd = currentHeadFlat;
        Vector3 lastTangent = Vector3.zero;

        for (int i = playerTrail.Count - 1; i >= 0; i--)
        {
            Vector3 segStart = playerTrail[i];
            float segLen = Vector3.Distance(segEnd, segStart);
            if (segLen > 0.001f)
            {
                lastTangent = (segEnd - segStart) / segLen;
                if (remaining <= segLen)
                {
                    float t = remaining / segLen;
                    Vector3 basePos = Vector3.Lerp(segEnd, segStart, t);
                    trailIndex = i;
                    slotWorldPos = ApplySafeLateralOffset(basePos, lastTangent, lateralOffset, referenceY);
                    return true;
                }

                remaining -= segLen;
                segEnd = segStart;
            }
        }

        trailIndex = 0;
        if (lastTangent.sqrMagnitude < 0.01f)
        {
            Vector3 rawCamFwd = playerCamera.transform.forward;
            rawCamFwd.y = 0f;
            lastTangent = rawCamFwd.sqrMagnitude > 0.001f ? rawCamFwd.normalized : Vector3.back;
        }

        Vector3 extrapolated = segEnd - lastTangent * remaining;
        slotWorldPos = ApplySafeLateralOffset(extrapolated, lastTangent, lateralOffset, referenceY);
        return true;
    }

    private static Vector3 ApplySafeLateralOffset(Vector3 baseFlatPos, Vector3 walkForward, float lateralOffset, float y)
    {
        Vector3 result = new Vector3(baseFlatPos.x, y, baseFlatPos.z);
        if (Mathf.Abs(lateralOffset) < 0.01f || walkForward.sqrMagnitude < 0.001f)
        {
            return result;
        }

        Vector3 right = Vector3.Cross(Vector3.up, walkForward.normalized).normalized;
        Vector3 offsetDir = lateralOffset >= 0f ? right : -right;
        float absOffset = Mathf.Abs(lateralOffset);

        Vector3 rayOrigin = result + Vector3.up * 0.85f;
        if (Physics.Raycast(rayOrigin, offsetDir, out RaycastHit hit, absOffset + 0.35f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.normal.y < 0.65f)
            {
                absOffset = Mathf.Max(0f, hit.distance - 0.35f);
            }
        }

        return result + offsetDir * absOffset;
    }

    /// <summary>
    /// Returns true if all fire hazards in the scene are extinguished.
    /// </summary>
    public bool AreAllFiresExtinguished(out int remainingFires)
    {
        remainingFires = 0;
        var fires = FindObjectsByType<ExtinguishableFire>(FindObjectsInactive.Exclude);
        for (int i = 0; i < fires.Length; i++)
        {
            if (fires[i] != null && !fires[i].IsExtinguished)
            {
                remainingFires++;
            }
        }
        return remainingFires == 0;
    }

    /// <summary>
    /// Returns true if all fire hazards in the scene are extinguished and all debris items have been moved.
    /// </summary>
    public bool AreAllHazardsCleared(out int remainingFires, out int remainingDebris)
    {
        AreAllFiresExtinguished(out remainingFires);
        remainingDebris = 0;

        var debris = FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Exclude);
        for (int i = 0; i < debris.Length; i++)
        {
            if (debris[i] != null && debris[i].IsLodgedInInitialPile)
            {
                remainingDebris++;
            }
        }

        return remainingFires == 0 && remainingDebris == 0;
    }

    /// <summary>
    /// Horizontal distance in meters from <paramref name="worldPos"/> to the nearest NPC in the group.
    /// </summary>
    public float GetHorizontalDistanceToNearestNPC(Vector3 worldPos)
    {
        AutoPopulateNPCs();
        float minDist = float.MaxValue;
        Vector2 p = new Vector2(worldPos.x, worldPos.z);

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] == null) continue;
            Vector3 np = npcControllers[i].transform.position;
            float d = Vector2.Distance(p, new Vector2(np.x, np.z));
            if (d < minDist)
            {
                minDist = d;
            }
        }

        return minDist;
    }

    /// <summary>
    /// Validates fire and proximity conditions and commands all NPCs to follow the player in single-file formation.
    /// </summary>
    public bool TryCommandFollowByVoice(Vector3 playerWorldPos, out string feedbackMessage, out bool isSuccess)
    {
        AutoPopulateNPCs();

        if (hasGroupReachedSafeZone)
        {
            isSuccess = true;
            feedbackMessage = "¡SUPERVIVIENTES A SALVO EN LA META!";
            return true;
        }

        if (isGroupFollowingPlayer)
        {
            isSuccess = true;
            feedbackMessage = "¡LOS SUPERVIVIENTES YA TE ESTÁN SIGUIENDO!";
            return true;
        }

        if (requireFiresExtinguishedToFollow && !AreAllFiresExtinguished(out int remainingFires))
        {
            isSuccess = false;
            feedbackMessage = string.Format("¡APAGA TODAS LAS LLAMAS PRIMERO! (FALTAN {0})", remainingFires);
            Debug.Log("[EvacuationNPCGroupManager] Orden de voz rechazada: aún quedan llamas activas (" + remainingFires + ").");
            return false;
        }

        if (SurvivorRoomDoor.IsBlocking)
        {
            isSuccess = false;
            feedbackMessage = SurvivorRoomDoor.IsObstacleBlocking
                ? "¡PUERTA BLOQUEADA! QUITA LA SILLA Y ABRE LA PUERTA"
                : "¡ABRE LA PUERTA DE LA SALA PARA LIBERARLOS!";
            Debug.Log("[EvacuationNPCGroupManager] Orden de voz rechazada: la puerta de la sala sigue cerrada.");
            return false;
        }

        float distToSurvivors = GetHorizontalDistanceToNearestNPC(playerWorldPos);
        if (distToSurvivors > maxVoiceCallDistance)
        {
            isSuccess = false;
            feedbackMessage = "¡ACÉRCATE A LA SALA DE REUNIONES PARA LLAMARLOS!";
            Debug.Log(string.Format("[EvacuationNPCGroupManager] Orden de voz demasiado lejos ({0:F1} m > {1:F1} m). Acércate a la sala de reuniones.", distToSurvivors, maxVoiceCallDistance));
            return false;
        }

        CommandAllFollowPlayer();
        isSuccess = true;
        feedbackMessage = "¡VOZ DETECTADA! SUPERVIVIENTES SIGUIÉNDOTE EN FILA";
        return true;
    }

    /// <summary>
    /// Commands all NPCs in the group to start following the player's back in single-file formation.
    /// </summary>
    [ContextMenu("Voice Command Test: ¡Síganme!")]
    public bool CommandAllFollowPlayer()
    {
        AutoPopulateNPCs();

        EnsurePlayerCamera();
        if (playerCamera != null)
        {
            // Seed fresh breadcrumb trail starting from current player position
            playerTrail.Clear();
            Vector3 p = playerCamera.transform.position;
            playerTrail.Add(new Vector3(p.x, 0f, p.z));
        }

        isGroupFollowingPlayer = true;
        hasGroupReachedSafeZone = false;

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                EvacuationNPCController leader = (i > 0) ? npcControllers[i - 1] : null;
                npcControllers[i].SetChainLeader(leader, this);
                npcControllers[i].StartFollowingPlayer();
            }
        }

        Debug.Log(string.Format("[EvacuationNPCGroupManager] ¡Orden de voz activada! {0} supervivientes siguiendo al jugador en fila india.", npcControllers.Count));
        return true;
    }

    /// <summary>
    /// Checks whether all managed NPCs are currently following/rescued and within <paramref name="maxDistanceMeters"/>
    /// of the outdoor evacuation goal point.
    /// </summary>
    public bool AreAllNPCsReadyAtGoal(Vector3 goalWorldPos, float maxDistanceMeters, out int arrivedCount, out int totalCount)
    {
        AutoPopulateNPCs();
        arrivedCount = 0;
        totalCount = npcControllers.Count;

        if (totalCount == 0)
        {
            return true;
        }

        if (!isGroupFollowingPlayer && !hasGroupReachedSafeZone)
        {
            return false;
        }

        Vector2 goalFlat = new Vector2(goalWorldPos.x, goalWorldPos.z);
        for (int i = 0; i < npcControllers.Count; i++)
        {
            EvacuationNPCController npc = npcControllers[i];
            if (npc == null) continue;

            Vector3 np = npc.transform.position;
            float dist = Vector2.Distance(new Vector2(np.x, np.z), goalFlat);
            if (dist <= maxDistanceMeters)
            {
                arrivedCount++;
            }
        }

        return arrivedCount >= totalCount;
    }

    /// <summary>
    /// Transitions all NPCs to ReachedSafeZone around the outdoor goal point when evacuation succeeds.
    /// </summary>
    public void NotifyGroupReachedSafeZone(Vector3 goalCenter)
    {
        AutoPopulateNPCs();
        hasGroupReachedSafeZone = true;
        isGroupFollowingPlayer = false;

        Vector3[] safeOffsets = new Vector3[]
        {
            new Vector3(-0.85f, 0f, 0.75f),
            new Vector3(0.85f, 0f, 0.75f),
            new Vector3(0.0f, 0f, 1.45f)
        };

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].NotifyReachedSafeZone();
            }
        }
    }

    /// <summary>
    /// Commands all NPCs to walk to a specific world destination (with small formation offsets).
    /// </summary>
    public void CommandAllMoveTo(Vector3 centerDestination)
    {
        AutoPopulateNPCs();
        isGroupFollowingPlayer = false;

        Vector3[] offsets = new Vector3[]
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(-0.75f, 0f, -0.55f),
            new Vector3(0.75f, 0f, -0.55f)
        };

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                Vector3 off = offsets[i % offsets.Length];
                npcControllers[i].MoveToDestination(centerDestination + off);
            }
        }
    }

    /// <summary>
    /// Stops all NPCs in place.
    /// </summary>
    [ContextMenu("Command: Stop All NPCs")]
    public void CommandAllStop()
    {
        AutoPopulateNPCs();
        isGroupFollowingPlayer = false;

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].StopMovement();
            }
        }
    }

    /// <summary>
    /// Voice / keyboard command "Esperen" ("Alto"): the survivors stop following and wait where they are.
    /// </summary>
    public bool TryCommandWaitByVoice(out string feedbackMessage, out bool isSuccess)
    {
        AutoPopulateNPCs();

        if (hasGroupReachedSafeZone)
        {
            isSuccess = true;
            feedbackMessage = "¡SUPERVIVIENTES A SALVO EN LA META!";
            return true;
        }

        if (!isGroupFollowingPlayer)
        {
            isSuccess = false;
            feedbackMessage = "LOS SUPERVIVIENTES YA ESTÁN ESPERANDO";
            return false;
        }

        CommandAllStop();
        isSuccess = true;
        feedbackMessage = "¡SUPERVIVIENTES ESPERANDO AQUÍ! DI «VAMOS» PARA LLAMARLOS";
        return true;
    }

    /// <summary>
    /// Restores all NPCs to their exact original positions and rotations and clears the breadcrumb trail.
    /// </summary>
    [ContextMenu("Reset All NPCs To Initial Positions")]
    public void ResetAllNPCsToInitialPositions()
    {
        AutoPopulateNPCs();
        isGroupFollowingPlayer = false;
        hasGroupReachedSafeZone = false;
        playerTrail.Clear();

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].ResetToInitialPose();
            }
        }
    }
}
