using UnityEngine;

/// <summary>
/// Keeps many simultaneous fires affordable on standalone VR (Meta Quest).
/// Only the fires closest to the player keep a realtime light and their crackling audio;
/// distant fires reduce their particle emission. Runs a few times per second without allocations.
/// </summary>
[DisallowMultipleComponent]
public class FirePerformanceManager : MonoBehaviour
{
    [Header("Budget")]
    [Tooltip("How many burning fires (closest to the player) keep their realtime light.")]
    [SerializeField]
    private int maxRealtimeLights = 4;

    [Tooltip("How many burning fires (closest to the player) keep their audio playing.")]
    [SerializeField]
    private int maxAudibleFires = 4;

    [Header("Smoke Columns")]
    [Tooltip("How many fires (closest to the player) keep their full smoke columns.")]
    [SerializeField]
    private int maxFullSmokeFires = 2;

    [Tooltip("Smoke column density for the remaining fires (0.05..1).")]
    [SerializeField, Range(0.05f, 1f)]
    private float reducedSmoke = 0.3f;

    [Header("Particle Level Of Detail")]
    [Tooltip("Beyond this distance (m) a fire emits only 'farEmission' of its particles.")]
    [SerializeField]
    private float farDistance = 14f;

    [SerializeField, Range(0.1f, 1f)]
    private float farEmission = 0.5f;

    [Tooltip("Beyond this distance (m) a fire emits only 'veryFarEmission' of its particles.")]
    [SerializeField]
    private float veryFarDistance = 26f;

    [SerializeField, Range(0.1f, 1f)]
    private float veryFarEmission = 0.25f;

    [Header("Update")]
    [Tooltip("Seconds between evaluations.")]
    [SerializeField]
    private float updateInterval = 0.4f;

    private float timer;
    private Camera cachedCamera;

    private void Update()
    {
        timer -= Time.unscaledDeltaTime;
        if (timer > 0f)
        {
            return;
        }

        timer = updateInterval;
        Evaluate();
    }

    private void Evaluate()
    {
        if (cachedCamera == null)
        {
            cachedCamera = Camera.main;
            if (cachedCamera == null)
            {
                return;
            }
        }

        Vector3 viewer = cachedCamera.transform.position;
        var fires = ExtinguishableFire.RegisteredFires;

        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire fire = fires[i];
            if (fire == null || fire.IsExtinguished)
            {
                continue;
            }

            float distance = Vector3.Distance(viewer, fire.transform.position);

            // Rank = how many other burning fires are closer to the player.
            int rank = 0;
            for (int j = 0; j < fires.Count; j++)
            {
                ExtinguishableFire other = fires[j];
                if (j == i || other == null || other.IsExtinguished)
                {
                    continue;
                }

                if (Vector3.Distance(viewer, other.transform.position) < distance)
                {
                    rank++;
                }
            }

            float emission = distance > veryFarDistance ? veryFarEmission : distance > farDistance ? farEmission : 1f;

            // Also follow the global particle budget chosen by AdaptiveParticleQuality (slow frames -> fewer flames).
            emission *= Mathf.Lerp(0.5f, 1f, AdaptiveParticleQuality.Quality);
            // The big smoke columns are the costliest particles: only the closest fires keep them at full density.
            float smoke = rank < maxFullSmokeFires ? 1f : reducedSmoke;
            fire.SetPerformanceLevel(rank < maxRealtimeLights, rank < maxAudibleFires, emission, smoke);
        }
    }
}
