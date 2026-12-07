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

    // Spread / growth state (runtime only). A fire spawned by FireSpreadManager starts small and grows to full size.
    private float growthFactor = 1f;
    private float growthDuration = 1f;
    private bool isSpawnedClone;

    [Header("Realistic Extinguishing (Regrow)")]
    [Tooltip("If true, a partly extinguished fire grows back when the spray stops (the player must keep spraying).")]
    [SerializeField]
    private bool enableRegrow = true;

    [Tooltip("Seconds without spray before a damaged fire starts to regrow.")]
    [SerializeField]
    private float regrowDelay = 2.5f;

    [Tooltip("Health points per second recovered while regrowing.")]
    [SerializeField]
    private float regrowPerSecond = 7f;

    [Header("Heat & Navigation")]
    [Tooltip("Carve the NavMesh around this fire so NPCs walk around it.")]
    [SerializeField]
    private bool carveNavMesh = true;

    [Tooltip("Radius (m) of the area NPCs avoid around the fire.")]
    [SerializeField]
    private float navAvoidRadius = 0.9f;

    private const float HeatRadius = 2.4f;

    [Header("Player Burn & Proximity Damage")]
    [Tooltip("Horizontal radius (m) of the flames at full size. Standing inside it = 'encima del fuego' (full burn).")]
    [SerializeField]
    private float directFlameRadius = 0.68f;

    [Tooltip("Horizontal radius (m) where the heat starts hurting the player ('demasiado cerca').")]
    [SerializeField]
    private float heatProximityRadius = 2.0f;

    [Tooltip("Height (m) the flames rise above the fire pivot (used to know if a desk fire reaches the player's body).")]
    [SerializeField]
    private float flameHeight = 1.3f;

    [Header("Pass-Through")]
    [Tooltip("If true the player (and held props) walk through the fire's solid particle-hit collider instead of bumping into it.")]
    [SerializeField]
    private bool playerCanPassThrough = true;

    private Collider[] solidColliders;

    private float lastSprayTime = -999f;
    private float emissionQuality = 1f;
    private float smokeQuality = 1f;
    private bool[] smokeFlags;
    private bool lightCulled;
    private bool audioCulled;
    private GameObject navObstacleObject;

    private static readonly List<ExtinguishableFire> AllFires = new List<ExtinguishableFire>();
    public static IReadOnlyList<ExtinguishableFire> RegisteredFires => AllFires;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void PruneNullFiresOnLoad()
    {
        AllFires.RemoveAll(f => f == null);
    }

    /// <summary>Raised after every fire has been reset (e.g. on Retry), so spread systems can restart their timers.</summary>
    public static event System.Action AllFiresReset;

    /// <summary>Normalized remaining fire intensity (1 = untouched, 0 = out).</summary>
    public float HealthRatio => maxHealth > 0f ? Mathf.Clamp01(currentHealth / maxHealth) : 0f;

    /// <summary>Growth progress of a freshly spawned fire (1 = fully grown).</summary>
    public float GrowthFactor => growthFactor;

    /// <summary>True when this fire was created at runtime by the fire spread system.</summary>
    public bool IsSpawnedClone => isSpawnedClone;

    /// <summary>
    /// Heat felt at <paramref name="worldPosition"/> from 0 (no burning fire within reach) to 1 (standing in the flames).
    /// </summary>
    public static float GetHeatIntensityAt(Vector3 worldPosition)
    {
        float heat = 0f;
        for (int i = 0; i < AllFires.Count; i++)
        {
            ExtinguishableFire fire = AllFires[i];
            if (fire == null || fire.isExtinguished || !fire.isActiveAndEnabled)
            {
                continue;
            }

            float distance = Vector3.Distance(worldPosition, fire.transform.position);
            if (distance >= HeatRadius)
            {
                continue;
            }

            float strength = (1f - distance / HeatRadius) * fire.HealthRatio * fire.growthFactor;
            if (strength > heat)
            {
                heat = strength;
            }
        }

        return heat;
    }

    /// <summary>Called by the VR performance manager: far fires drop their light, audio and part of their particles.</summary>
    public void SetPerformanceLevel(bool lightEnabled, bool audioEnabled, float emissionFactor, float smokeFactor = 1f)
    {
        lightCulled = !lightEnabled;
        audioCulled = !audioEnabled;
        emissionQuality = Mathf.Clamp(emissionFactor, 0.1f, 1f);
        smokeQuality = Mathf.Clamp(smokeFactor, 0.05f, 1f);

        if (isExtinguished)
        {
            return;
        }

        if (fireLight != null)
        {
            fireLight.enabled = lightEnabled;
        }

        if (fireAudioSources != null)
        {
            for (int i = 0; i < fireAudioSources.Length; i++)
            {
                if (fireAudioSources[i] != null)
                {
                    fireAudioSources[i].mute = audioCulled;
                }
            }
        }

        ApplyVisualIntensity(HealthRatio * growthFactor);
    }

    private void UpdateNavObstacle(bool burning)
    {
        if (!carveNavMesh || !Application.isPlaying)
        {
            return;
        }

        if (navObstacleObject == null)
        {
            if (!burning)
            {
                return;
            }

            navObstacleObject = new GameObject("FireNavObstacle");
            navObstacleObject.transform.position = transform.position;
            var obstacle = navObstacleObject.AddComponent<UnityEngine.AI.NavMeshObstacle>();
            obstacle.shape = UnityEngine.AI.NavMeshObstacleShape.Capsule;
            obstacle.radius = navAvoidRadius;
            obstacle.height = 2f;
            obstacle.center = new Vector3(0f, 1f, 0f);
            obstacle.carving = true;
            obstacle.carveOnlyStationary = true;
        }

        navObstacleObject.SetActive(burning);
    }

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

    private void Start()
    {
        UpdateNavObstacle(!isExtinguished);
        ApplyPassThroughCollisions();
    }

    /// <summary>
    /// Burn intensity felt by the player's body (0 = safe, 1 = standing inside full-size flames).
    /// Uses horizontal (XZ) distance from the player's body axis to each burning fire plus a vertical overlap test
    /// between the body segment [feet, head] and the flame column, so floor fires burn the legs and desk fires the torso.
    /// </summary>
    /// <param name="playerFeetPos">World position of the player's feet (XR Origin).</param>
    /// <param name="playerHeadPos">World position of the player's head (Main Camera). Its XZ is used as body axis.</param>
    /// <param name="isInsideFlames">True when the player is standing on / inside the flames of any fire.</param>
    public static float EvaluatePlayerFireBurn(Vector3 playerFeetPos, Vector3 playerHeadPos, out bool isInsideFlames)
    {
        isInsideFlames = false;
        float best = 0f;

        float bodyMin = Mathf.Min(playerFeetPos.y, playerHeadPos.y) - 0.15f;
        float bodyMax = Mathf.Max(playerFeetPos.y, playerHeadPos.y) + 0.15f;

        for (int i = 0; i < AllFires.Count; i++)
        {
            ExtinguishableFire fire = AllFires[i];
            if (fire == null || fire.isExtinguished || !fire.isActiveAndEnabled)
            {
                continue;
            }

            float power = fire.HealthRatio * fire.growthFactor;
            if (power <= 0.01f)
            {
                continue;
            }

            Vector3 pivot = fire.transform.position;
            Vector3 center = fire.fireCollider != null && fire.fireCollider.enabled ? fire.fireCollider.bounds.center : pivot;

            // Vertical overlap between the player's body and the flame column.
            float flameBottom = pivot.y - 0.35f;
            float flameTop = pivot.y + fire.flameHeight * Mathf.Lerp(0.45f, 1f, power);
            if (flameTop < bodyMin || flameBottom > bodyMax)
            {
                continue;
            }

            float dx = playerHeadPos.x - center.x;
            float dz = playerHeadPos.z - center.z;
            float horizDist = Mathf.Sqrt(dx * dx + dz * dz);

            // The flames shrink while being extinguished (scale follows power), so the burn area shrinks too.
            float directRadius = fire.directFlameRadius * Mathf.Lerp(0.55f, 1f, power);
            float proximityRadius = Mathf.Max(directRadius + 0.1f, fire.heatProximityRadius);

            float strength;
            if (horizDist <= directRadius)
            {
                isInsideFlames = true;
                strength = power;
            }
            else if (horizDist < proximityRadius)
            {
                float t = 1f - (horizDist - directRadius) / (proximityRadius - directRadius);
                strength = Mathf.SmoothStep(0f, 0.85f, t) * power;
            }
            else
            {
                continue;
            }

            if (strength > best)
            {
                best = strength;
            }
        }

        return Mathf.Clamp01(best);
    }

    /// <summary>
    /// Re-applies pass-through on every burning fire. Call after the player's CharacterController is re-enabled
    /// (PhysX forgets Physics.IgnoreCollision pairs whenever a collider is disabled/enabled).
    /// </summary>
    public static void RefreshAllPassThroughCollisions()
    {
        for (int i = 0; i < AllFires.Count; i++)
        {
            if (AllFires[i] != null)
            {
                AllFires[i].ApplyPassThroughCollisions();
            }
        }
    }

    /// <summary>
    /// The fire keeps a solid (non-trigger) child collider so the extinguisher's foam particles can hit it
    /// (ParticleSystem collisions ignore triggers). That solid box must not stop the player, so collisions between
    /// it and the player's CharacterController / held props are ignored. Foam particles still collide normally.
    /// </summary>
    public void ApplyPassThroughCollisions()
    {
        if (!playerCanPassThrough || !Application.isPlaying)
        {
            return;
        }

        if (solidColliders == null || solidColliders.Length == 0)
        {
            Collider[] all = GetComponentsInChildren<Collider>(true);
            var solids = new List<Collider>(all.Length);
            foreach (Collider c in all)
            {
                if (c != null && !c.isTrigger)
                {
                    solids.Add(c);
                }
            }
            solidColliders = solids.ToArray();
        }

        if (solidColliders.Length == 0)
        {
            return;
        }

        CharacterController[] controllers = FindObjectsByType<CharacterController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (CharacterController cc in controllers)
        {
            IgnoreWith(cc);
        }

        IgnoreWithAll(FindObjectsByType<ExtinguisherController>(FindObjectsInactive.Include, FindObjectsSortMode.None));
        IgnoreWithAll(FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Include, FindObjectsSortMode.None));
    }

    private void IgnoreWithAll<T>(T[] owners) where T : Component
    {
        foreach (T owner in owners)
        {
            if (owner == null)
            {
                continue;
            }

            foreach (Collider c in owner.GetComponentsInChildren<Collider>(true))
            {
                if (c != null && !c.isTrigger)
                {
                    IgnoreWith(c);
                }
            }
        }
    }

    private void IgnoreWith(Collider other)
    {
        if (other == null)
        {
            return;
        }

        foreach (Collider solid in solidColliders)
        {
            if (solid != null && solid != other)
            {
                Physics.IgnoreCollision(solid, other, true);
            }
        }
    }

    private void OnDestroy()
    {
        AllFires.Remove(this);

        if (navObstacleObject != null)
        {
            Destroy(navObstacleObject);
        }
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

        if (maxHealth <= 0f)
        {
            return;
        }

        // Realistic behavior: a partly extinguished fire grows back if the player stops spraying it.
        bool regrowing = enableRegrow
            && currentHealth < maxHealth
            && Time.time - lastSprayTime > regrowDelay;
        if (regrowing)
        {
            currentHealth = Mathf.Min(maxHealth, currentHealth + regrowPerSecond * Time.deltaTime);
        }

        float healthRatio = Mathf.Clamp01(currentHealth / maxHealth);

        if (growthFactor < 1f)
        {
            growthFactor = Mathf.MoveTowards(growthFactor, 1f, Time.deltaTime / growthDuration);
            regrowing = true;
        }

        if (regrowing)
        {
            ApplyVisualIntensity(healthRatio * growthFactor);
        }

        if (fireLight == null)
        {
            return;
        }

        float noise = Mathf.PerlinNoise(Time.time * 7.5f, transform.position.x * 3.1f + transform.position.z * 5.7f);
        float flickerMultiplier = Mathf.Lerp(0.82f, 1.18f, noise);
        fireLight.intensity = baseLightIntensity * healthRatio * growthFactor * flickerMultiplier;
    }

    /// <summary>
    /// Applies scale, light, particle emission and SFX volume proportional to <paramref name="factor"/> (0..1).
    /// </summary>
    private void ApplyVisualIntensity(float factor)
    {
        transform.localScale = initialScale * factor;

        if (fireLight != null)
        {
            fireLight.intensity = baseLightIntensity * factor;
        }

        if (childParticleSystems != null)
        {
            if (smokeFlags == null || smokeFlags.Length != childParticleSystems.Length)
            {
                // Cached once: Object.name allocates a string on every call.
                smokeFlags = new bool[childParticleSystems.Length];
                for (int k = 0; k < childParticleSystems.Length; k++)
                {
                    smokeFlags[k] = childParticleSystems[k] != null && childParticleSystems[k].name.StartsWith("Smoke");
                }
            }

            for (int i = 0; i < childParticleSystems.Length; i++)
            {
                ParticleSystem ps = childParticleSystems[i];
                if (ps != null && initialEmissionRates.TryGetValue(ps, out float baseRate))
                {
                    var emission = ps.emission;
                    // The big smoke columns of a fire are the most expensive particles (overdraw): thin them separately.
                    float quality = emissionQuality * (smokeFlags[i] ? smokeQuality : 1f);
                    emission.rateOverTimeMultiplier = baseRate * factor * quality;
                }
            }
        }

        if (fireAudioSources != null)
        {
            for (int i = 0; i < fireAudioSources.Length; i++)
            {
                AudioSource aud = fireAudioSources[i];
                if (aud != null)
                {
                    float baseVol = initialAudioVolumes.TryGetValue(aud, out float v) ? v : 1f;
                    aud.volume = baseVol * factor;
                }
            }
        }
    }

    /// <summary>
    /// Prepares a freshly instantiated copy of <paramref name="source"/> as a new, small fire that grows over
    /// <paramref name="growSeconds"/>. Copies the source's cached full-size baselines so the new fire
    /// grows to the same size even if the source was being extinguished when cloned.
    /// </summary>
    public void InitializeAsSpawnedCopy(ExtinguishableFire source, float startFactor, float growSeconds)
    {
        EnsureInitialized();

        if (source != null)
        {
            if (source.initialScale != Vector3.zero)
            {
                initialScale = source.initialScale;
            }

            CopyBaselines(source.childParticleSystems, childParticleSystems, source.initialEmissionRates, initialEmissionRates);
            CopyBaselines(source.fireAudioSources, fireAudioSources, source.initialAudioVolumes, initialAudioVolumes);
            baseLightIntensity = source.baseLightIntensity;
        }

        isSpawnedClone = true;
        ResetFire();

        growthDuration = Mathf.Max(0.01f, growSeconds);
        growthFactor = Mathf.Clamp(startFactor, 0.05f, 1f);
        ApplyVisualIntensity(growthFactor);
    }

    private static void CopyBaselines<T>(T[] sourceItems, T[] targetItems, Dictionary<T, float> sourceValues, Dictionary<T, float> targetValues)
        where T : Object
    {
        if (sourceItems == null || targetItems == null)
        {
            return;
        }

        int count = Mathf.Min(sourceItems.Length, targetItems.Length);
        for (int i = 0; i < count; i++)
        {
            if (targetItems[i] != null && sourceItems[i] != null && sourceValues.TryGetValue(sourceItems[i], out float value))
            {
                targetValues[targetItems[i]] = value;
            }
        }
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

        lastSprayTime = Time.time;
        currentHealth -= extinguishSpeed * deltaTime;
        currentHealth = Mathf.Max(0f, currentHealth);

        float healthPercent = Mathf.Clamp01(currentHealth / maxHealth);

        // 1-4. Proportional scale, light, particle emission and SFX volume (includes growth of freshly spawned fires)
        ApplyVisualIntensity(healthPercent * growthFactor);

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
        UpdateNavObstacle(false);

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
        growthFactor = 1f;
        transform.localScale = initialScale;

        lastSprayTime = -999f;

        if (fireLight != null)
        {
            fireLight.enabled = !lightCulled;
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
                        emission.rateOverTimeMultiplier = baseRate * emissionQuality * (ps.name.StartsWith("Smoke") ? smokeQuality : 1f);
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
                    aud.mute = audioCulled;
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

        UpdateNavObstacle(true);

        // Colliders were re-enabled: PhysX forgot the ignore pairs, so restore the pass-through.
        ApplyPassThroughCollisions();
    }

    /// <summary>
    /// Resets every registered ExtinguishableFire in the scene back to full intensity without FindObjectsByType allocations.
    /// </summary>
    public static void ResetAllFires()
    {
        // Iterate backwards: fires spawned by the spread system are removed and destroyed on reset.
        for (int i = AllFires.Count - 1; i >= 0; i--)
        {
            ExtinguishableFire fire = AllFires[i];
            if (fire == null)
            {
                AllFires.RemoveAt(i);
                continue;
            }

            if (fire.isSpawnedClone)
            {
                AllFires.RemoveAt(i);
                Destroy(fire.gameObject);
                continue;
            }

            if (!fire.gameObject.activeSelf)
            {
                fire.gameObject.SetActive(true);
            }
            fire.ResetFire();
        }

        AllFiresReset?.Invoke();
    }
}
