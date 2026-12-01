using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Survival feedback when the player is running out of oxygen: a heartbeat that gets faster and louder
/// and a red pulsing vignette on the screen edges. Both are generated at runtime (no assets needed).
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

    private PlayerSmokeHealthHUD hud;
    private AudioSource source;
    private Image vignette;
    private Image heatVignette;
    private Camera cam;
    private float smoothedHeat;
    private float nextBeat;
    private float pulse;

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.clip = CreateHeartbeatClip();
        source.spatialBlend = 0f;
        source.playOnAwake = false;
        source.loop = false;

        BuildVignette();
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
        float alpha = danger * maxVignetteAlpha * Mathf.Lerp(0.55f, 1f, pulse);
        Color c = vignette.color;
        c.a = alpha;
        vignette.color = c;
        vignette.enabled = alpha > 0.005f;

        UpdateHeat(active);
    }

    private void UpdateHeat(bool active)
    {
        if (cam == null)
        {
            cam = Camera.main;
        }

        float heat = active && cam != null ? ExtinguishableFire.GetHeatIntensityAt(cam.transform.position) : 0f;
        smoothedHeat = Mathf.MoveTowards(smoothedHeat, Mathf.Clamp01(heat), Time.deltaTime * 1.5f);

        Color c = heatVignette.color;
        c.a = Mathf.Clamp01(smoothedHeat * 1.1f) * 0.75f;
        heatVignette.color = c;
        heatVignette.enabled = c.a > 0.005f;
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

    private void BuildVignette()
    {
        var canvasGo = new GameObject("DangerVignetteCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;

        var go = new GameObject("Vignette", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;

        const int size = 128;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x / (size - 1f) - 0.5f) * 2f;
                float dy = (y / (size - 1f) - 0.5f) * 2f;
                float d = Mathf.Clamp01((Mathf.Sqrt(dx * dx + dy * dy) - 0.45f) / 0.75f);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, d * d));
            }
        }
        tex.Apply();

        Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        vignette = go.GetComponent<Image>();
        vignette.sprite = sprite;
        vignette.color = new Color(0.85f, 0f, 0f, 0f);
        vignette.raycastTarget = false;
        vignette.enabled = false;

        // Second layer: warm orange glow when standing close to flames.
        var heatGo = new GameObject("HeatVignette", typeof(RectTransform), typeof(Image));
        heatGo.transform.SetParent(canvasGo.transform, false);
        var heatRect = (RectTransform)heatGo.transform;
        heatRect.anchorMin = Vector2.zero;
        heatRect.anchorMax = Vector2.one;
        heatRect.offsetMin = heatRect.offsetMax = Vector2.zero;
        heatVignette = heatGo.GetComponent<Image>();
        heatVignette.sprite = sprite;
        heatVignette.color = new Color(1f, 0.45f, 0.05f, 0f);
        heatVignette.raycastTarget = false;
        heatVignette.enabled = false;
    }
}
