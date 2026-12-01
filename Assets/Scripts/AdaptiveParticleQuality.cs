using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Keeps the frame rate stable by scaling the amount of ambient smoke and fire particles.
/// Profiling showed that the large transparent smoke and fire particles (overdraw) dominate the GPU time,
/// especially on integrated GPUs and standalone VR headsets. The manager measures the GPU frame time and
/// lowers the particle budget when the frame is too slow, then raises it slowly when there is headroom.
/// It only caps the number of live particles (maxParticles), so it never fights the smoke scripts that
/// drive emission rate, size and color.
/// </summary>
[DisallowMultipleComponent]
public class AdaptiveParticleQuality : MonoBehaviour
{
    [Header("Target")]
    [Tooltip("Desired frame time in milliseconds. 0 = automatic (display refresh rate, at most 60 Hz on PC).")]
    [SerializeField]
    private float targetFrameTimeMs = 0f;

    [Header("Quality Range")]
    [Tooltip("Lowest particle budget (1 = full quality).")]
    [SerializeField, Range(0.1f, 1f)]
    private float minQuality = 0.3f;

    [Tooltip("Seconds between quality adjustments.")]
    [SerializeField]
    private float evaluateInterval = 1f;

    [Tooltip("Seconds to wait after lowering quality before trying to raise it again.")]
    [SerializeField]
    private float raiseCooldown = 8f;

    [Header("Affected Particles")]
    [Tooltip("Ambient particle systems whose name contains one of these words are scaled.")]
    [SerializeField]
    private string[] ambientNameFilters = new string[] { "Smoke", "Ashes" };

    [Tooltip("Seconds after start-up during which the quality is not changed.")]
    [SerializeField]
    private float warmUpSeconds = 8f;

    [Tooltip("Debug: keep the quality at 1 and never adapt (used to compare against the adaptive mode).")]
    [SerializeField]
    private bool adaptationDisabled = false;

    /// <summary>Current particle budget multiplier (0.1..1). Read by other systems such as the fire manager.</summary>
    public static float Quality { get; private set; } = 1f;

    /// <summary>Average frame time (ms) of the last 3 second window.</summary>
    public static float AverageFrameMs { get; private set; }

    /// <summary>Average GPU frame time (ms, falls back to frame time) of the last 3 second window.</summary>
    public static float AverageGpuMs { get; private set; }

    private float windowTime;
    private int windowFrames;
    private float windowFrameMsSum;
    private float windowCostMsSum;
    private float enabledTime;

    private struct Baseline
    {
        public ParticleSystem system;
        public int maxParticles;
    }

    private readonly List<Baseline> ambient = new List<Baseline>(24);
    private readonly FrameTiming[] timings = new FrameTiming[1];

    private float timer;
    private float lastLoweredTime = -999f;
    private float appliedQuality = -1f;
    private float smoothedCost;

    private void OnEnable()
    {
        Quality = 1f;
        appliedQuality = -1f;
        smoothedCost = 0f;
        timer = evaluateInterval;
        enabledTime = Time.unscaledTime;
        CacheAmbientSystems();
    }

    private void OnDisable()
    {
        Quality = 1f;
        ApplyQuality(1f);
    }

    private void CacheAmbientSystems()
    {
        ambient.Clear();
        var all = FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include);
        for (int i = 0; i < all.Length; i++)
        {
            ParticleSystem ps = all[i];
            if (ps == null || ps.GetComponentInParent<ExtinguishableFire>() != null || !MatchesFilter(ps.name))
            {
                continue;
            }

            ambient.Add(new Baseline { system = ps, maxParticles = ps.main.maxParticles });
        }
    }

    private bool MatchesFilter(string systemName)
    {
        for (int i = 0; i < ambientNameFilters.Length; i++)
        {
            if (!string.IsNullOrEmpty(ambientNameFilters[i]) && systemName.Contains(ambientNameFilters[i]))
            {
                return true;
            }
        }

        return false;
    }

    private void Update()
    {
        float frameMs = Time.unscaledDeltaTime * 1000f;
        float target = GetTargetMs();

        // Measure the GPU cost, clamping single spikes (shader compiles, hitches) so they do not drive the quality.
        float cost = Mathf.Min(MeasureFrameCostMs(), target * 3f);
        smoothedCost = smoothedCost <= 0f ? cost : Mathf.Lerp(smoothedCost, cost, 0.08f);

        // Statistics window for diagnostics (average over ~3 seconds).
        windowTime += Time.unscaledDeltaTime;
        windowFrames++;
        windowFrameMsSum += frameMs;
        windowCostMsSum += cost;
        if (windowTime >= 3f)
        {
            AverageFrameMs = windowFrameMsSum / windowFrames;
            AverageGpuMs = windowCostMsSum / windowFrames;
            windowTime = 0f;
            windowFrames = 0;
            windowFrameMsSum = 0f;
            windowCostMsSum = 0f;
        }

        // Do not react during the first seconds: scene start-up always has hitches.
        if (Time.unscaledTime - enabledTime < warmUpSeconds)
        {
            return;
        }

        timer -= Time.unscaledDeltaTime;
        if (timer > 0f)
        {
            return;
        }

        timer = evaluateInterval;

        if (adaptationDisabled)
        {
            return;
        }

        if (smoothedCost > target * 1.08f)
        {
            // Lower quality in proportion to how far over budget we are.
            float over = Mathf.Clamp(smoothedCost / target - 1f, 0.08f, 0.6f);
            Quality = Mathf.Max(minQuality, Quality - over * 0.5f);
            lastLoweredTime = Time.unscaledTime;
        }
        else if (smoothedCost < target * 0.8f && Quality < 1f && Time.unscaledTime - lastLoweredTime > raiseCooldown)
        {
            Quality = Mathf.Min(1f, Quality + 0.05f);
        }

        if (!Mathf.Approximately(Quality, appliedQuality))
        {
            ApplyQuality(Quality);
        }
    }

    private float GetTargetMs()
    {
        if (targetFrameTimeMs > 1f)
        {
            return targetFrameTimeMs;
        }

        float refresh = (float)Screen.currentResolution.refreshRateRatio.value;
        if (refresh < 30f)
        {
            refresh = 60f;
        }

        // Standalone VR runs at 72-90 Hz; on a PC monitor aim for 60 Hz at most.
        if (!UnityEngine.XR.XRSettings.isDeviceActive)
        {
            refresh = Mathf.Min(refresh, 60f);
        }

        return 1000f / refresh;
    }

    /// <summary>GPU frame time when the frame timing counters are available, otherwise the CPU frame delta.</summary>
    private float MeasureFrameCostMs()
    {
        FrameTimingManager.CaptureFrameTimings();
        uint count = FrameTimingManager.GetLatestTimings(1, timings);
        if (count > 0 && timings[0].gpuFrameTime > 0.1)
        {
            return (float)timings[0].gpuFrameTime;
        }

        return Time.unscaledDeltaTime * 1000f;
    }

    private void ApplyQuality(float quality)
    {
        appliedQuality = quality;
        for (int i = 0; i < ambient.Count; i++)
        {
            Baseline b = ambient[i];
            if (b.system == null)
            {
                continue;
            }

            var main = b.system.main;
            main.maxParticles = Mathf.Max(16, Mathf.RoundToInt(b.maxParticles * quality));
        }
    }
}
