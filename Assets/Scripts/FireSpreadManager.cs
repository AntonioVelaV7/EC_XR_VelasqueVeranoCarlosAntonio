using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Makes the office fire spread over time. Every few seconds one burning fire may ignite a new, small fire
/// nearby (on the floor or on furniture). New fires grow to full size and must also be extinguished.
/// A fire that is being put out (low health) or is still growing does not spread, so reacting quickly
/// with the extinguisher stops the expansion. The number of simultaneous fires is capped for VR performance.
/// </summary>
[DisallowMultipleComponent]
public class FireSpreadManager : MonoBehaviour
{
    [Header("Timing")]
    [Tooltip("Enable or disable fire expansion.")]
    [SerializeField]
    private bool spreadEnabled = true;

    [Tooltip("Seconds after Play / Retry before the first spread attempt.")]
    [SerializeField]
    private float initialDelay = 20f;

    [Tooltip("Seconds between spread attempts.")]
    [SerializeField]
    private float spreadInterval = 12f;

    [Tooltip("Random variation applied to the interval (0.25 = +/-25%).")]
    [SerializeField, Range(0f, 0.9f)]
    private float intervalJitter = 0.25f;

    [Tooltip("Probability (0..1) that an attempt actually spawns a new fire.")]
    [SerializeField, Range(0f, 1f)]
    private float spreadChance = 0.85f;

    [Header("Limits")]
    [Tooltip("Maximum number of burning fires at the same time (lights + particles are costly in VR).")]
    [SerializeField]
    private int maxActiveFires = 8;

    [Header("Source Rules")]
    [Tooltip("A fire only spreads while its remaining intensity is above this ratio (being extinguished stops it).")]
    [SerializeField, Range(0f, 1f)]
    private float minSourceHealthRatio = 0.5f;

    [Tooltip("A fire only spreads once it has grown past this ratio.")]
    [SerializeField, Range(0f, 1f)]
    private float minSourceGrowth = 0.9f;

    [Header("Placement")]
    [Tooltip("Minimum distance (m) from the source fire where the new fire can appear.")]
    [SerializeField]
    private float minSpreadDistance = 1.0f;

    [Tooltip("Maximum distance (m) from the source fire where the new fire can appear.")]
    [SerializeField]
    private float maxSpreadDistance = 2.5f;

    [Tooltip("Minimum distance (m) between a new fire and any other burning fire.")]
    [SerializeField]
    private float minSeparationBetweenFires = 0.9f;

    [Tooltip("New fires never appear closer than this (m, horizontal) to the player.")]
    [SerializeField]
    private float minDistanceFromPlayer = 1.4f;

    [Tooltip("Random positions tried per spread attempt.")]
    [SerializeField]
    private int placementAttempts = 8;

    [Tooltip("Maximum height difference (m) between the source fire and the new fire.")]
    [SerializeField]
    private float maxHeightDifference = 1.6f;

    [Tooltip("Surfaces a fire can appear on (floor, furniture...).")]
    [SerializeField]
    private LayerMask surfaceMask = ~0;

    [Tooltip("Surfaces flatter than this (normal.y) are valid.")]
    [SerializeField, Range(0f, 1f)]
    private float minSurfaceNormalY = 0.7f;

    [Header("Growth")]
    [Tooltip("Initial size (0..1) of a new fire.")]
    [SerializeField, Range(0.05f, 1f)]
    private float startScaleFactor = 0.3f;

    [Tooltip("Seconds a new fire needs to reach full size.")]
    [SerializeField]
    private float growDuration = 18f;

    private const int RayBufferSize = 8;
    private static readonly RaycastHit[] RayHits = new RaycastHit[RayBufferSize];

    private readonly List<ExtinguishableFire> candidates = new List<ExtinguishableFire>(16);
    private float timer;
    private int spawnCounter;

    private void OnEnable()
    {
        ExtinguishableFire.AllFiresReset += OnAllFiresReset;
        timer = initialDelay;
    }

    private void OnDisable()
    {
        ExtinguishableFire.AllFiresReset -= OnAllFiresReset;
    }

    private void OnAllFiresReset()
    {
        timer = initialDelay;
        spawnCounter = 0;
    }

    private void Update()
    {
        if (!spreadEnabled)
        {
            return;
        }

        timer -= Time.deltaTime;
        if (timer > 0f)
        {
            return;
        }

        float jitter = 1f + Random.Range(-intervalJitter, intervalJitter);
        timer = Mathf.Max(1f, spreadInterval * jitter);

        TrySpread();
    }

    private void TrySpread()
    {
        IReadOnlyList<ExtinguishableFire> fires = ExtinguishableFire.RegisteredFires;

        int activeCount = 0;
        candidates.Clear();
        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire fire = fires[i];
            if (fire == null || fire.IsExtinguished || !fire.isActiveAndEnabled)
            {
                continue;
            }

            activeCount++;
            if (fire.HealthRatio >= minSourceHealthRatio && fire.GrowthFactor >= minSourceGrowth)
            {
                candidates.Add(fire);
            }
        }

        if (activeCount >= maxActiveFires || candidates.Count == 0)
        {
            return;
        }

        if (Random.value > spreadChance)
        {
            return;
        }

        ExtinguishableFire source = candidates[Random.Range(0, candidates.Count)];

        for (int attempt = 0; attempt < placementAttempts; attempt++)
        {
            if (TryFindSpot(source, out Vector3 spot))
            {
                Spawn(source, spot);
                return;
            }
        }
    }

    private bool TryFindSpot(ExtinguishableFire source, out Vector3 spot)
    {
        spot = default;

        Vector3 origin = source.transform.position;
        float angle = Random.Range(0f, Mathf.PI * 2f);
        float distance = Random.Range(minSpreadDistance, Mathf.Max(minSpreadDistance, maxSpreadDistance));
        Vector3 candidateXZ = origin + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;

        // Find the surface below the candidate position (ignores fires, NPCs and the player).
        Vector3 rayStart = new Vector3(candidateXZ.x, origin.y + 1.0f, candidateXZ.z);
        if (!TryGetSurface(rayStart, 4f, out RaycastHit surface))
        {
            return false;
        }

        if (surface.normal.y < minSurfaceNormalY)
        {
            return false;
        }

        if (Mathf.Abs(surface.point.y - origin.y) > maxHeightDifference)
        {
            return false;
        }

        // Keep the same pivot height above the surface that the source fire has.
        float pivotOffset = 0f;
        if (TryGetSurface(origin + Vector3.up * 0.1f, 3f, out RaycastHit sourceSurface))
        {
            pivotOffset = Mathf.Clamp(origin.y - sourceSurface.point.y, 0f, 0.6f);
        }

        Vector3 position = surface.point + Vector3.up * pivotOffset;

        // Not through walls: the straight line between source and new fire must be free.
        Vector3 lift = Vector3.up * 0.5f;
        if (Physics.Linecast(origin + lift, position + lift, out RaycastHit blocker, surfaceMask, QueryTriggerInteraction.Ignore)
            && !IsIgnoredCollider(blocker.collider))
        {
            return false;
        }

        // Not on top of another fire.
        float sepSqr = minSeparationBetweenFires * minSeparationBetweenFires;
        IReadOnlyList<ExtinguishableFire> fires = ExtinguishableFire.RegisteredFires;
        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire other = fires[i];
            if (other == null || other.IsExtinguished)
            {
                continue;
            }

            if ((other.transform.position - position).sqrMagnitude < sepSqr)
            {
                return false;
            }
        }

        // Not right on the player.
        Camera cam = Camera.main;
        if (cam != null)
        {
            Vector3 delta = cam.transform.position - position;
            delta.y = 0f;
            if (delta.sqrMagnitude < minDistanceFromPlayer * minDistanceFromPlayer)
            {
                return false;
            }
        }

        spot = position;
        return true;
    }

    /// <summary>Closest valid surface straight below <paramref name="start"/>, skipping fires, NPCs and the player.</summary>
    private bool TryGetSurface(Vector3 start, float length, out RaycastHit best)
    {
        best = default;
        int count = Physics.RaycastNonAlloc(start, Vector3.down, RayHits, length, surfaceMask, QueryTriggerInteraction.Ignore);
        float bestDistance = float.MaxValue;
        bool found = false;

        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = RayHits[i];
            if (IsIgnoredCollider(hit.collider))
            {
                continue;
            }

            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                best = hit;
                found = true;
            }
        }

        return found;
    }

    private static bool IsIgnoredCollider(Collider col)
    {
        if (col == null)
        {
            return true;
        }

        return col is CharacterController
            || col.GetComponentInParent<ExtinguishableFire>() != null
            || col.GetComponentInParent<EvacuationNPCController>() != null;
    }

    private void Spawn(ExtinguishableFire source, Vector3 position)
    {
        Transform sourceTransform = source.transform;
        ExtinguishableFire clone = Instantiate(source, position, sourceTransform.rotation, sourceTransform.parent);
        spawnCounter++;
        clone.name = "FireHazard_Spread_" + spawnCounter;
        clone.InitializeAsSpawnedCopy(source, startScaleFactor, growDuration);
    }
}
