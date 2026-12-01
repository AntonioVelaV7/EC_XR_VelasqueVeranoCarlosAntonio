using UnityEngine;

/// <summary>
/// Closed door of the room where the survivors are trapped. An obstacle (a heavy piece of furniture, an
/// <see cref="EvacuationDebrisItem"/>) blocks it, and while it is blocked the survivors bang on the door.
/// When the player moves the obstacle away the knocking stops, the door opens as the player gets close,
/// and the survivors can be called to follow. The door is built at runtime from the doorway values below.
/// </summary>
[DisallowMultipleComponent]
public class NPCRoomDoor : MonoBehaviour
{
    [Header("Doorway (world space)")]
    [Tooltip("Hinge position on the floor (one end of the doorway).")]
    [SerializeField]
    private Vector3 hingePosition = new Vector3(2.5f, 0f, -4.2f);

    [Tooltip("Door leaf width (m) measured from the hinge along the closed direction.")]
    [SerializeField]
    private float doorWidth = 2.1f;

    [SerializeField]
    private float doorHeight = 2.5f;

    [SerializeField]
    private float leafThickness = 0.08f;

    [Tooltip("Closed direction from the hinge (world, flattened). The leaf swings outward 90 degrees when it opens.")]
    [SerializeField]
    private Vector3 closedDirection = new Vector3(0f, 0f, -1f);

    [Tooltip("Extra fixed panel that seals the narrow gap next to the door (set width to 0 to disable).")]
    [SerializeField]
    private Vector3 sidePanelCenter = new Vector3(2.5f, 0f, -7.75f);

    [SerializeField]
    private float sidePanelWidth = 0.95f;

    [Header("Blocking obstacle")]
    [Tooltip("Furniture that blocks the door. The door stays locked while it is still lodged in front of it.")]
    [SerializeField]
    private EvacuationDebrisItem obstacle;

    [Header("Behaviour")]
    [SerializeField]
    private float openAngle = 90f;

    [SerializeField]
    private float swingSpeed = 140f;

    [Tooltip("Once unlocked, the door opens when the player is within this distance (m).")]
    [SerializeField]
    private float autoOpenDistance = 2.6f;

    [Header("Knocking")]
    [SerializeField]
    private float knockInterval = 4.5f;

    [SerializeField, Range(0f, 1f)]
    private float knockVolume = 0.9f;

    /// <summary>True while the obstacle still blocks the door (survivors cannot be called yet).</summary>
    public static bool IsBlocking { get; private set; }

    public bool IsUnlocked => obstacle == null || !obstacle.IsLodgedInInitialPile;

    private Transform hinge;
    private AudioSource knockSource;
    private AudioClip knockClip;
    private PlayerSmokeHealthHUD hud;
    private Camera cam;
    private float angle;
    private float nextKnock;
    private bool wasKnocking;
    private bool announcedUnlock;
    private EvacuationNPCController[] npcCache = new EvacuationNPCController[0];
    private float nextNpcRefresh;

    private void Awake()
    {
        BuildDoor();
        BuildKnockAudio();
        nextKnock = Time.time + 2f;
    }

    private void OnDisable()
    {
        IsBlocking = false;
    }

    private void Update()
    {
        if (obstacle == null)
        {
            GameObject found = GameObject.Find("Obstaculo_Puerta_NPC");
            obstacle = found != null ? found.GetComponent<EvacuationDebrisItem>() : null;
        }

        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        bool unlocked = IsUnlocked;
        IsBlocking = !unlocked;

        if (!unlocked)
        {
            announcedUnlock = false;
        }
        else if (!announcedUnlock)
        {
            announcedUnlock = true;
            if (wasKnocking && hud != null)
            {
                hud.ShowHudNotification("¡PUERTA DESBLOQUEADA! LOS SUPERVIVIENTES YA PUEDEN SALIR", true, 3f);
            }

            wasKnocking = false;
        }

        UpdateSwing(unlocked);
        UpdateKnocking(unlocked);
    }

    private void UpdateSwing(bool unlocked)
    {
        RefreshNpcCache();
        float target = 0f;
        if (unlocked)
        {
            if (cam == null)
            {
                cam = Camera.main;
            }

            if (cam != null)
            {
                Vector3 center = hingePosition + FlatDirection() * (doorWidth * 0.5f);
                Vector3 p = cam.transform.position;
                p.y = 0f;
                center.y = 0f;
                if (Vector3.Distance(p, center) <= autoOpenDistance || angle > 1f || AnySurvivorNearDoor(center))
                {
                    target = openAngle;
                }
            }
        }

        angle = Mathf.MoveTowards(angle, target, swingSpeed * Time.deltaTime);
        hinge.rotation = Quaternion.LookRotation(FlatDirection()) * Quaternion.Euler(0f, angle, 0f);
    }

    private void UpdateKnocking(bool unlocked)
    {
        bool gameRunning = hud != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        bool shouldKnock = !unlocked && gameRunning && !AnySurvivorFollowing();

        if (!shouldKnock)
        {
            if (knockSource.isPlaying)
            {
                knockSource.Stop();
            }

            nextKnock = Time.time + 1.5f;
            return;
        }

        wasKnocking = true;
        if (Time.time >= nextKnock)
        {
            nextKnock = Time.time + knockInterval + Random.Range(-0.6f, 0.6f);
            knockSource.PlayOneShot(knockClip, knockVolume);
        }
    }

    private void RefreshNpcCache()
    {
        if (Time.unscaledTime < nextNpcRefresh)
        {
            return;
        }

        nextNpcRefresh = Time.unscaledTime + 1f;
        npcCache = FindObjectsByType<EvacuationNPCController>(FindObjectsInactive.Exclude);
    }

    private bool AnySurvivorNearDoor(Vector3 doorCenter)
    {
        for (int i = 0; i < npcCache.Length; i++)
        {
            if (npcCache[i] == null)
            {
                continue;
            }

            Vector3 p = npcCache[i].transform.position;
            p.y = 0f;
            if (Vector3.Distance(p, doorCenter) < 2.2f)
            {
                return true;
            }
        }

        return false;
    }

    private bool AnySurvivorFollowing()
    {
        var npcs = npcCache;
        for (int i = 0; i < npcs.Length; i++)
        {
            if (npcs[i] == null)
            {
                continue;
            }

            var s = npcs[i].CurrentState;
            if (s == EvacuationNPCController.NPCMovementState.FollowingPlayer || s == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
            {
                return true;
            }
        }

        return false;
    }

    private Vector3 FlatDirection()
    {
        Vector3 d = closedDirection;
        d.y = 0f;
        return d.sqrMagnitude < 0.0001f ? Vector3.back : d.normalized;
    }

    private void BuildDoor()
    {
        Vector3 dir = FlatDirection();

        var hingeGo = new GameObject("NPCRoomDoor_Hinge");
        hinge = hingeGo.transform;
        hinge.SetParent(transform, false);
        hinge.position = hingePosition;
        hinge.rotation = Quaternion.LookRotation(dir);

        // The leaf is a flat box along the hinge's local Z axis, which points along the closed direction.
        Material mat = FindDoorMaterial();
        GameObject leaf = GameObject.CreatePrimitive(PrimitiveType.Cube);
        leaf.name = "NPCRoomDoor_Leaf";
        leaf.transform.SetParent(hinge, false);
        leaf.transform.localScale = new Vector3(leafThickness, doorHeight, doorWidth);
        leaf.transform.localPosition = new Vector3(0f, doorHeight * 0.5f, doorWidth * 0.5f);
        if (mat != null)
        {
            leaf.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        if (sidePanelWidth > 0.01f)
        {
            GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
            panel.name = "NPCRoomDoor_SidePanel";
            panel.transform.SetParent(transform, false);
            panel.transform.rotation = hinge.rotation;
            panel.transform.localScale = new Vector3(leafThickness, doorHeight, sidePanelWidth);
            panel.transform.position = new Vector3(sidePanelCenter.x, doorHeight * 0.5f, sidePanelCenter.z);
            if (mat != null)
            {
                panel.GetComponent<MeshRenderer>().sharedMaterial = mat;
            }
        }
    }

    private static Material FindDoorMaterial()
    {
        GameObject emergencyLeaf = GameObject.Find("Hoja_Puerta_Emergencia");
        if (emergencyLeaf != null)
        {
            var r = emergencyLeaf.GetComponent<Renderer>();
            if (r != null && r.sharedMaterial != null)
            {
                // Same (URP) shader as the existing door, but opaque wood so the survivors are not visible through it.
                var wood = new Material(r.sharedMaterial.shader);
                Color brown = new Color(0.38f, 0.24f, 0.13f, 1f);
                if (wood.HasProperty("_BaseColor"))
                {
                    wood.SetColor("_BaseColor", brown);
                }

                if (wood.HasProperty("_Color"))
                {
                    wood.SetColor("_Color", brown);
                }

                if (wood.HasProperty("_Smoothness"))
                {
                    wood.SetFloat("_Smoothness", 0.25f);
                }

                return wood;
            }
        }

        return null;
    }

    private void BuildKnockAudio()
    {
        var audioGo = new GameObject("NPCRoomDoor_Knocks");
        audioGo.transform.SetParent(transform, false);
        audioGo.transform.position = hingePosition + FlatDirection() * (doorWidth * 0.5f) + Vector3.up * 1.4f;
        knockSource = audioGo.AddComponent<AudioSource>();
        knockSource.spatialBlend = 1f;
        knockSource.minDistance = 2f;
        knockSource.maxDistance = 22f;
        knockSource.rolloffMode = AudioRolloffMode.Linear;
        knockSource.playOnAwake = false;

        const int rate = 22050;
        int samples = (int)(rate * 1.1f);
        var data = new float[samples];
        float[] starts = { 0f, 0.26f, 0.52f };
        var rng = new System.Random(7);
        for (int k = 0; k < starts.Length; k++)
        {
            int s0 = (int)(starts[k] * rate);
            int len = (int)(0.16f * rate);
            float low = 0f;
            for (int i = 0; i < len && s0 + i < samples; i++)
            {
                float t = i / (float)rate;
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                low += (noise - low) * 0.25f;
                float env = Mathf.Exp(-t * 28f) * Mathf.Clamp01(t * 800f);
                float body = Mathf.Sin(2f * Mathf.PI * 140f * t) + 0.5f * Mathf.Sin(2f * Mathf.PI * 230f * t);
                data[s0 + i] += (body * 0.6f + low * 0.9f) * env;
            }
        }

        knockClip = AudioClip.Create("DoorKnocks", samples, 1, rate, false);
        knockClip.SetData(data, 0);
    }
}
