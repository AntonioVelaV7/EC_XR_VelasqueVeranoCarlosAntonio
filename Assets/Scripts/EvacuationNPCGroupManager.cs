using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Coordinates the group of evacuation NPCs in the office meeting room.
/// Provides a single entry point for the upcoming Voice Command system ("Síganme")
/// to check if fires/debris are cleared and command all NPCs to follow the player
/// in formation to the evacuation safe zone.
/// </summary>
[DisallowMultipleComponent]
public class EvacuationNPCGroupManager : MonoBehaviour
{
    [Header("NPC Group References")]
    [Tooltip("List of evacuation NPCs managed by this coordinator. Auto-populated from children if empty.")]
    [SerializeField]
    private List<EvacuationNPCController> npcControllers = new List<EvacuationNPCController>();

    [Header("Evacuation Conditions")]
    [Tooltip("If true, requires all fires to be extinguished and debris moved before NPCs obey 'Síganme'.")]
    [SerializeField]
    private bool requireHazardsClearedToFollow = false;

    [Header("Runtime Status (Read Only)")]
    [SerializeField]
    private bool isGroupFollowingPlayer = false;

    public static EvacuationNPCGroupManager Instance { get; private set; }

    public IReadOnlyList<EvacuationNPCController> NPCs => npcControllers;

    public bool IsGroupFollowingPlayer => isGroupFollowingPlayer;

    public bool RequireHazardsClearedToFollow
    {
        get => requireHazardsClearedToFollow;
        set => requireHazardsClearedToFollow = value;
    }

    private void Awake()
    {
        Instance = this;
        AutoPopulateNPCs();
    }

    public void AutoPopulateNPCs()
    {
        if (npcControllers == null)
        {
            npcControllers = new List<EvacuationNPCController>();
        }

        npcControllers.RemoveAll(n => n == null);
        if (npcControllers.Count == 0)
        {
            var found = GetComponentsInChildren<EvacuationNPCController>(true);
            for (int i = 0; i < found.Length; i++)
            {
                found[i].ApplyDefaultFormationOffsets(i);
                npcControllers.Add(found[i]);
            }
        }
    }

    /// <summary>
    /// Returns true if all fire hazards in the scene are extinguished and all debris items have been moved.
    /// </summary>
    public bool AreAllHazardsCleared(out int remainingFires, out int remainingDebris)
    {
        remainingFires = 0;
        remainingDebris = 0;

        var fires = FindObjectsByType<ExtinguishableFire>(FindObjectsInactive.Exclude);
        for (int i = 0; i < fires.Length; i++)
        {
            if (fires[i] != null && !fires[i].IsExtinguished)
            {
                remainingFires++;
            }
        }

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
    /// Commands all NPCs in the group to start following the player's back (e.g., when the player says "Síganme").
    /// </summary>
    [ContextMenu("Voice Command Test: ¡Síganme!")]
    public bool CommandAllFollowPlayer()
    {
        AutoPopulateNPCs();

        if (requireHazardsClearedToFollow && !AreAllHazardsCleared(out int fires, out int debris))
        {
            Debug.Log($"[EvacuationNPCGroupManager] Los NPCs aún no pueden seguirte: faltan {fires} fuegos por apagar y {debris} escombros por retirar.");
            return false;
        }

        isGroupFollowingPlayer = true;
        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].StartFollowingPlayer();
            }
        }

        Debug.Log($"[EvacuationNPCGroupManager] ¡Orden 'Síganme' recibida! {npcControllers.Count} NPCs siguiendo al jugador.");
        return true;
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
    /// Restores all NPCs to their exact original positions and rotations.
    /// </summary>
    [ContextMenu("Reset All NPCs To Initial Positions")]
    public void ResetAllNPCsToInitialPositions()
    {
        AutoPopulateNPCs();
        isGroupFollowingPlayer = false;

        for (int i = 0; i < npcControllers.Count; i++)
        {
            if (npcControllers[i] != null)
            {
                npcControllers[i].ResetToInitialPose();
            }
        }
    }
}
