using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Survival feedback when the player is running out of oxygen in XR: a heartbeat that gets faster and louder
/// and a red pulsing World Space vignette around the player's camera view (compatible with VR headsets and XR Device Simulator).
/// </summary>
[DisallowMultipleComponent]
public class PlayerDangerFeedback : MonoBehaviour
{
    [Tooltip("Oxygen fraction below which the warning starts.")]
    [SerializeField, Range(0.1f, 0.9f)]
    private float startBelow = 0.45f;

    [SerializeField, Range(0f, 1f)]
    private float maxVolume = 0.8f;

    [SerializeField, Range(0f, 0.8f)]
    private float maxVignetteAlpha = 0.55f;

    [Tooltip("Max alpha of the orange edge glow while the fire is burning the player.")]
    [SerializeField, Range(0f, 0.9f)]
    private float maxBurnVignetteAlpha = 0.6f;

    private const float VignetteDistance = 0.36f;
    private static readonly Color LowOxygenColor = new Color(0.85f, 0f, 0f);
    private static readonly Color BurnColor = new Color(1.0f, 0.32f, 0.02f);
    private float burnSmoothed;

    private PlayerSmokeHealthHUD hud;
    private Camera cam;
    private AudioSource source;
    private GameObject canvasGo;
    private RectTransform canvasRect;
    private Image vignette;
    private Texture2D vignetteTex;
    private float nextBeat;
    private float pulse;

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.clip = CreateHeartbeatClip();
        source.spatialBlend = 0f;
        source.playOnAwake = false;
        source.loop = false;
    }

    private void OnDestroy()
    {
        if (canvasGo != null)
        {
            Destroy(canvasGo);
        }
        if (vignetteTex != null)
        {
            Destroy(vignetteTex);
        }
    }

    private void Update()
    {
        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
            if (hud == null)
            {
                return;
            }
        }

        if (cam == null)
        {
            cam = Camera.main;
        }

        if (vignette == null && cam != null)
        {
            BuildVignette(cam);
        }

        bool active = !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        float danger = active ? Mathf.Clamp01((startBelow - hud.OxygenNormalized) / startBelow) : 0f;

        // Heartbeat: 60 bpm at the start of the warning up to 150 bpm when almost out of air.
        if (danger > 0.01f && Time.time >= nextBeat)
        {
            float bpm = Mathf.Lerp(60f, 150f, danger);
            nextBeat = Time.time + 60f / bpm;
            source.pitch = Mathf.Lerp(0.9f, 1.15f, danger);
            source.volume = Mathf.Lerp(0.15f, maxVolume, danger);
            source.Play();
            pulse = 1f;
        }

        pulse = Mathf.MoveTowards(pulse, 0f, Time.deltaTime * 3.5f);

        // Fire burn: warm orange flickering glow at the edges while standing on / too close to the flames.
        float burnTarget = active ? hud.CurrentFireBurnIntensity : 0f;
        burnSmoothed = Mathf.MoveTowards(burnSmoothed, burnTarget, Time.deltaTime * (burnTarget > burnSmoothed ? 4f : 1.5f));

        if (vignette != null)
        {
            float oxygenAlpha = danger * maxVignetteAlpha * Mathf.Lerp(0.55f, 1f, pulse);
            float flicker = Mathf.Lerp(0.75f, 1.1f, Mathf.PerlinNoise(Time.time * 8f, 0.21f));
            float burnAlpha = burnSmoothed > 0.02f ? Mathf.Clamp01(burnSmoothed * maxBurnVignetteAlpha * flicker) : 0f;

            float alpha = Mathf.Max(oxygenAlpha, burnAlpha);
            bool visible = alpha > 0.005f;
            vignette.enabled = visible;
            if (visible)
            {
                UpdateVignetteSize();
                float burnWeight = burnAlpha / Mathf.Max(0.0001f, oxygenAlpha + burnAlpha);
                Color c = Color.Lerp(LowOxygenColor, BurnColor, burnWeight);
                c.a = alpha;
                vignette.color = c;
            }
        }
    }

    private void UpdateVignetteSize()
    {
        if (cam == null || canvasRect == null)
        {
            return;
        }

        float heightMeters = 2f * VignetteDistance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.25f;
        float widthMeters = heightMeters * Mathf.Max(1.2f, cam.aspect) * 1.2f;
        canvasRect.sizeDelta = new Vector2(widthMeters * 1000f, heightMeters * 1000f);
    }

    private static AudioClip CreateHeartbeatClip()
    {
        const int rate = 22050;
        int samples = (int)(rate * 0.9f);
        var data = new float[samples];
        AddThump(data, rate, 0.00f, 62f, 1.0f);
        AddThump(data, rate, 0.28f, 50f, 0.75f);

        AudioClip clip = AudioClip.Create("Heartbeat", samples, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    private static void AddThump(float[] data, int rate, float startSeconds, float frequency, float gain)
    {
        int start = (int)(startSeconds * rate);
        int length = (int)(0.22f * rate);
        for (int i = 0; i < length && start + i < data.Length; i++)
        {
            float t = i / (float)rate;
            float envelope = Mathf.Exp(-t * 18f) * Mathf.Clamp01(t * 400f);
            data[start + i] += Mathf.Sin(2f * Mathf.PI * frequency * t) * envelope * gain;
        }
    }

    private void BuildVignette(Camera targetCam)
    {
        canvasGo = new GameObject("DangerVignetteCanvas", typeof(RectTransform), typeof(Canvas));
        canvasGo.transform.SetParent(targetCam.transform, false);
        canvasGo.transform.localPosition = new Vector3(0f, 0f, VignetteDistance);
        canvasGo.transform.localRotation = Quaternion.identity;
        canvasGo.transform.localScale = new Vector3(0.001f, 0.001f, 0.001f);

        canvasRect = canvasGo.GetComponent<RectTransform>();
        canvasRect.pivot = new Vector2(0.5f, 0.5f);

        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 92;

        var go = new GameObject("Vignette", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;

        const int size = 128;
        vignetteTex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x / (size - 1f) - 0.5f) * 2f;
                float dy = (y / (size - 1f) - 0.5f) * 2f;
                float d = Mathf.Clamp01((Mathf.Sqrt(dx * dx + dy * dy) - 0.45f) / 0.75f);
                vignetteTex.SetPixel(x, y, new Color(1f, 1f, 1f, d * d));
            }
        }
        vignetteTex.Apply();

        vignette = go.GetComponent<Image>();
        vignette.sprite = Sprite.Create(vignetteTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        vignette.color = new Color(0.85f, 0f, 0f, 0f);
        vignette.raycastTarget = false;
        vignette.enabled = false;

        UpdateVignetteSize();
    }
}
