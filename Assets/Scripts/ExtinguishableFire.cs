using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Controls progressive fire hazard extinguishing behavior when sprayed by a fire extinguisher.
/// Integrated with Unity 6 (URP) and XR Interaction Toolkit 3.x.
/// </summary>
[DisallowMultipleComponent]
public class ExtinguishableFire : MonoBehaviour
{
    [Header("Extinguish Parameters")]
    [Tooltip("Maximum health/fire intensity.")]
    [SerializeField]
    private float maxHealth = 100f;

    [Tooltip("Extinguish damage dealt per second of continuous spray contact.")]
    [SerializeField]
    private float extinguishSpeed = 30f;

    [Tooltip("Indicates whether the fire has been completely extinguished.")]
    [SerializeField]
    private bool isExtinguished = false;

    [Header("Current State (Read Only)")]
    [SerializeField]
    private float currentHealth;

    [Header("Visual References")]
    [Tooltip("Point light illuminating the fire. Auto-detected if null.")]
    [SerializeField]
    private Light fireLight;

    [Tooltip("All child particle systems that compose the fire VFX. Auto-cached if empty.")]
    [SerializeField]
    private ParticleSystem[] childParticleSystems;

    [Tooltip("Primary collider for detection. Auto-cached if null.")]
    [SerializeField]
    private Collider fireCollider;

    [Tooltip("All AudioSources playing fire crackling/flame SFX on this fire VFX. Auto-cached if empty.")]
    [SerializeField]
    private AudioSource[] fireAudioSources;

    [Tooltip("Target full intensity of the fire light. Defaults to 2.6f.")]
    [SerializeField]
    private float baseLightIntensity = 2.6f;

    // Initial state cache
    private Vector3 initialScale;
    private readonly Dictionary<ParticleSystem, float> initialEmissionRates = new Dictionary<ParticleSystem, float>();
    private readonly Dictionary<AudioSource, float> initialAudioVolumes = new Dictionary<AudioSource, float>();
    private Collider[] cachedAllColliders;

    private static readonly List<ExtinguishableFire> AllFires = new List<ExtinguishableFire>();
    public static IReadOnlyList<ExtinguishableFire> RegisteredFires => AllFires;

    #region Properties
    public float MaxHealth
    {
        get => maxHealth;
        set => maxHealth = value;
    }

    public float CurrentHealth => currentHealth;

    public float ExtinguishSpeed
    {
        get => extinguishSpeed;
        set => extinguishSpeed = value;
    }

    public bool IsExtinguished => isExtinguished;

    public float BaseLightIntensity
    {
        get => baseLightIntensity;
        set => baseLightIntensity = value;
    }

    /// <summary>
    /// Gets or sets the target point light reference.
    /// </summary>
    public Light FireLight
    {
        get => fireLight;
        set => fireLight = value;
    }
    #endregion

    private void Awake()
    {
        if (!AllFires.Contains(this))
        {
            AllFires.Add(this);
        }
        EnsureInitialized();
    }

    private void OnEnable()
    {
        if (!AllFires.Contains(this))
        {
            AllFires.Add(this);
        }
    }

    private void OnDestroy()
    {
        AllFires.Remove(this);
    }

    private void Update()
    {
        if (isExtinguished)
        {
            // Watchdog: guarantee fire crackling SFX never continues or restarts while extinguished
            if (fireAudioSources != null)
            {
                for (int i = 0; i < fireAudioSources.Length; i++)
                {
                    AudioSource aud = fireAudioSources[i];
                    if (aud != null && aud.isPlaying)
                    {
                        aud.volume = 0f;
                        aud.Stop();
                    }
                }
            }
            return;
        }

        if (fireLight == null || maxHealth <= 0f)
        {
            return;
        }

        float healthRatio = Mathf.Clamp01(currentHealth / maxHealth);
        float noise = Mathf.PerlinNoise(Time.time * 7.5f, transform.position.x * 3.1f + transform.position.z * 5.7f);
        float flickerMultiplier = Mathf.Lerp(0.82f, 1.18f, noise);
        fireLight.intensity = baseLightIntensity * healthRatio * flickerMultiplier;
    }

    private void EnsureInitialized()
    {
        if (initialScale == Vector3.zero)
        {
            initialScale = transform.localScale == Vector3.zero ? Vector3.one : transform.localScale;
        }

        if (currentHealth <= 0f && !isExtinguished)
        {
            currentHealth = maxHealth;
        }

        // Auto-cache child Particle Systems
        if (childParticleSystems == null || childParticleSystems.Length == 0)
        {
            childParticleSystems = GetComponentsInChildren<ParticleSystem>(true);
        }

        // Cache initial emission rates
        foreach (var ps in childParticleSystems)
        {
            if (ps != null && !initialEmissionRates.ContainsKey(ps))
            {
                initialEmissionRates[ps] = ps.emission.rateOverTimeMultiplier;
            }
        }

        // Auto-cache fire AudioSources (e.g., SFX_FireSmall_L) and their baseline volumes
        if (fireAudioSources == null || fireAudioSources.Length == 0)
        {
            fireAudioSources = GetComponentsInChildren<AudioSource>(true);
        }

        if (fireAudioSources != null)
        {
            foreach (var aud in fireAudioSources)
            {
                if (aud != null && !initialAudioVolumes.ContainsKey(aud))
                {
                    initialAudioVolumes[aud] = aud.volume > 0f ? aud.volume : 1f;
                }
            }
        }

        // Auto-cache Light component
        if (fireLight == null)
        {
            fireLight = GetComponentInChildren<Light>(true);
        }

        if (fireLight != null && baseLightIntensity <= 0f)
        {
            baseLightIntensity = fireLight.intensity > 0f ? fireLight.intensity : 1.2f;
        }

        // Auto-cache Collider
        if (fireCollider == null)
        {
            fireCollider = GetComponent<Collider>();
        }
    }

    /// <summary>
    /// Reduces fire health and updates progressive visual and audio indicators.
    /// </summary>
    /// <param name="deltaTime">Time slice of impact.</param>
    public void Extinguish(float deltaTime)
    {
        EnsureInitialized();

        if (isExtinguished)
        {
            return;
        }

        currentHealth -= extinguishSpeed * deltaTime;
        currentHealth = Mathf.Max(0f, currentHealth);

        float healthPercent = Mathf.Clamp01(currentHealth / maxHealth);

        // 1. Proportional local scale reduction
        transform.localScale = initialScale * healthPercent;

        // 2. Proportional light dimming
        if (fireLight != null)
        {
            fireLight.intensity = baseLightIntensity * healthPercent;
        }

        // 3. Proportional particle emission modulation
        foreach (var ps in childParticleSystems)
        {
            if (ps != null && initialEmissionRates.TryGetValue(ps, out float baseRate))
            {
                var emission = ps.emission;
                emission.rateOverTimeMultiplier = baseRate * healthPercent;
            }
        }

        // 4. Proportional fire SFX volume attenuation
        if (fireAudioSources != null)
        {
            foreach (var aud in fireAudioSources)
            {
                if (aud != null)
                {
                    float baseVol = initialAudioVolumes.TryGetValue(aud, out float v) ? v : 1f;
                    aud.volume = baseVol * healthPercent;
                }
            }
        }

        // 5. Complete extinction trigger
        if (currentHealth <= 0f)
        {
            ExtinguishComplete();
        }
    }

    /// <summary>
    /// Handles final extinction state, stops particles, stops fire audio, and disables light and colliders.
    /// </summary>
    private void ExtinguishComplete()
    {
        if (isExtinguished)
        {
            return;
        }

        isExtinguished = true;
        currentHealth = 0f;
        transform.localScale = Vector3.zero;

        // Stop all fire particle systems
        if (childParticleSystems != null)
        {
            foreach (var ps in childParticleSystems)
            {
                if (ps != null)
                {
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }
        }

        // Stop and silence all fire SFX AudioSources completely
        if (fireAudioSources != null)
        {
            foreach (var aud in fireAudioSources)
            {
                if (aud != null)
                {
                    aud.volume = 0f;
                    aud.Stop();
                }
            }
        }

        // Turn off light
        if (fireLight != null)
        {
            fireLight.intensity = 0f;
            fireLight.enabled = false;
        }

        // Disable colliders so no further collision events occur
        if (fireCollider != null)
        {
            fireCollider.enabled = false;
        }

        var allColliders = GetComponentsInChildren<Collider>(true);
        foreach (var col in allColliders)
        {
            col.enabled = false;
        }

        Debug.Log("¡Fuego y sonido de llamas extinguidos exitosamente!");
    }

    /// <summary>
    /// Called when particles from a ParticleSystem collide with this object's collider.
    /// </summary>
    private void OnParticleCollision(GameObject other)
    {
        if (isExtinguished)
        {
            return;
        }

        if (IsExtinguisherSource(other, out float powerMultiplier))
        {
            Extinguish(Time.deltaTime * powerMultiplier);
        }
    }

    /// <summary>
    /// Called when a trigger collider (such as a spray trigger volume) stays within the fire trigger.
    /// </summary>
    private void OnTriggerStay(Collider other)
    {
        if (isExtinguished)
        {
            return;
        }

        if (IsExtinguisherSource(other.gameObject, out float powerMultiplier))
        {
            Extinguish(Time.deltaTime * powerMultiplier);
        }
    }

    /// <summary>
    /// Validates whether the colliding GameObject originates from an active, non-depleted extinguisher spray.
    /// </summary>
    private bool IsExtinguisherSource(GameObject obj, out float powerMultiplier)
    {
        powerMultiplier = 1f;
        if (obj == null) return false;

        ExtinguisherController controller = obj.GetComponentInParent<ExtinguisherController>();
        if (controller != null)
        {
            if (controller.IsDepleted || !controller.IsSpraying)
            {
                return false;
            }
            powerMultiplier = Mathf.Lerp(0.4f, 1f, controller.CurrentSprayForceMultiplier);
            return true;
        }

        if (obj.CompareTag("Player"))
        {
            return true;
        }

        string lowerName = obj.name.ToLowerInvariant();
        if (lowerName.Contains("smoke") || lowerName.Contains("nozzle") || lowerName.Contains("extinguisher"))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Resets the fire hazard back to full intensity (useful for testing or level reloads).
    /// </summary>
    [ContextMenu("Reset Fire")]
    public void ResetFire()
    {
        EnsureInitialized();
        if (initialScale == Vector3.zero)
        {
            initialScale = Vector3.one;
        }

        isExtinguished = false;
        currentHealth = maxHealth;
        transform.localScale = initialScale;

        if (fireLight != null)
        {
            fireLight.enabled = true;
            fireLight.intensity = baseLightIntensity;
        }

        if (childParticleSystems != null)
        {
            foreach (var ps in childParticleSystems)
            {
                if (ps != null)
                {
                    var emission = ps.emission;
                    emission.enabled = true;
                    if (initialEmissionRates.TryGetValue(ps, out float baseRate))
                    {
                        emission.rateOverTimeMultiplier = baseRate;
                    }
                    ps.Clear(true);
                    ps.Play(true);
                }
            }
        }

        if (fireAudioSources != null)
        {
            foreach (var aud in fireAudioSources)
            {
                if (aud != null)
                {
                    aud.enabled = true;
                    aud.mute = false;
                    aud.volume = initialAudioVolumes.TryGetValue(aud, out float baseVol) ? baseVol : 1f;
                    if (Application.isPlaying && aud.clip != null && !aud.isPlaying)
                    {
                        aud.Play();
                    }
                }
            }
        }

        if (cachedAllColliders == null || cachedAllColliders.Length == 0)
        {
            cachedAllColliders = GetComponentsInChildren<Collider>(true);
        }

        foreach (var col in cachedAllColliders)
        {
            if (col != null)
            {
                col.enabled = true;
            }
        }
    }

    /// <summary>
    /// Resets every registered ExtinguishableFire in the scene back to full intensity without FindObjectsByType allocations.
    /// </summary>
    public static void ResetAllFires()
    {
        for (int i = 0; i < AllFires.Count; i++)
        {
            ExtinguishableFire fire = AllFires[i];
            if (fire != null)
            {
                if (!fire.gameObject.activeSelf)
                {
                    fire.gameObject.SetActive(true);
                }
                fire.ResetFire();
            }
        }
    }
}
