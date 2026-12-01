using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shows a result summary (time, oxygen left, survivors saved and a 1-3 star rating) on the screen when the player wins.
/// Built at runtime; uses a screen overlay so it is readable on the PC monitor next to the victory panel.
/// </summary>
[DisallowMultipleComponent]
public class PCVictorySummary : MonoBehaviour
{
    private PlayerSmokeHealthHUD hud;
    private GameObject panel;
    private Text label;
    private bool built;
    private bool shown;
    private float oxygenSample = 1f;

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

        if (!built)
        {
            Build();
        }

        // Remember the oxygen while playing: the HUD may refill or clear it once the game is won.
        if (!hud.IsVictory && !hud.IsGameOver)
        {
            oxygenSample = hud.OxygenNormalized;
        }

        if (hud.IsVictory && !shown)
        {
            shown = true;
            label.text = BuildSummary();
            panel.SetActive(true);
        }
        else if (!hud.IsVictory && shown)
        {
            shown = false;
            panel.SetActive(false);
        }
    }

    private string BuildSummary()
    {
        float seconds = hud.ElapsedEvacuationTime;
        int minutes = Mathf.FloorToInt(seconds / 60f);
        float rest = seconds - minutes * 60f;

        int total = 0;
        int safe = 0;
        var npcs = FindObjectsByType<EvacuationNPCController>(FindObjectsInactive.Exclude);
        for (int i = 0; i < npcs.Length; i++)
        {
            total++;
            if (npcs[i].CurrentState == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
            {
                safe++;
            }
        }

        // 1 star for finishing, +1 for being quick (< 3 min), +1 for staying healthy (> 50% oxygen).
        int stars = 1 + (seconds < 180f ? 1 : 0) + (oxygenSample > 0.5f ? 1 : 0);

        // Best time is only recorded when every survivor made it out, so forcing a quick win does not count.
        const string BestKey = "PCBestEvacuationTime";
        float best = PlayerPrefs.GetFloat(BestKey, 0f);
        bool allSafe = total > 0 && safe == total;
        bool record = allSafe && (best <= 0f || seconds < best);
        if (record)
        {
            best = seconds;
            PlayerPrefs.SetFloat(BestKey, best);
            PlayerPrefs.Save();
        }

        var sb = new StringBuilder(200);
        sb.Append("<b>RESUMEN</b>\n");
        sb.Append(new string('*', stars)).Append(new string('-', 3 - stars)).Append("\n");
        sb.Append("Tiempo: ").Append(minutes.ToString("00")).Append(":").Append(rest.ToString("00.0")).Append("\n");
        sb.Append("Oxigeno restante: ").Append(Mathf.RoundToInt(oxygenSample * 100f)).Append("%\n");
        sb.Append("Supervivientes a salvo: ").Append(safe).Append("/").Append(total);
        if (best > 0f)
        {
            sb.Append("\n").Append(record ? "¡NUEVO RÉCORD!  " : "Mejor tiempo: ");
            sb.Append(Mathf.FloorToInt(best / 60f).ToString("00")).Append(":").Append((best % 60f).ToString("00.0"));
        }

        return sb.ToString();
    }

    private void Build()
    {
        built = true;

        var canvasGo = new GameObject("PCVictorySummaryCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 410;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = new Vector2(-40f, 0f);
        rect.sizeDelta = new Vector2(560f, 240f);
        var bg = panel.GetComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.7f);
        bg.raycastTarget = false;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(panel.transform, false);
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = new Vector2(16f, 8f);
        tr.offsetMax = new Vector2(-16f, -8f);
        label = textGo.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 28;
        label.alignment = TextAnchor.MiddleCenter;
        label.supportRichText = true;
        label.color = new Color(1f, 0.9f, 0.45f, 1f);
        label.raycastTarget = false;

        panel.SetActive(false);
    }
}
