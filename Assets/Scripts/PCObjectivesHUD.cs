using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// On-screen mission checklist for PC play: extinguish fires, clear debris, rescue the survivors, reach the exit.
/// It shows live counts so the player always knows what is left. Built at runtime (no scene setup needed).
/// </summary>
[DisallowMultipleComponent]
public class PCObjectivesHUD : MonoBehaviour
{
    private const float RefreshSeconds = 0.5f;

    private PlayerSmokeHealthHUD hud;
    private GameObject panel;
    private Text label;
    private float nextRefresh;
    private bool built;
    private readonly StringBuilder sb = new StringBuilder(256);
    private EvacuationDebrisItem[] debrisCache = new EvacuationDebrisItem[0];
    private EvacuationNPCController[] npcCache = new EvacuationNPCController[0];
    private float nextCacheRefresh;

    private void Update()
    {
        if (Time.unscaledTime < nextRefresh)
        {
            return;
        }

        nextRefresh = Time.unscaledTime + RefreshSeconds;

        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (!built)
        {
            Build();
        }

        bool visible = hud != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        panel.SetActive(visible);
        if (visible)
        {
            label.text = BuildText();
        }
    }

    private string BuildText()
    {
        int fires = 0;
        var allFires = ExtinguishableFire.RegisteredFires;
        for (int i = 0; i < allFires.Count; i++)
        {
            if (allFires[i] != null && !allFires[i].IsExtinguished)
            {
                fires++;
            }
        }

        if (Time.unscaledTime >= nextCacheRefresh)
        {
            nextCacheRefresh = Time.unscaledTime + 3f;
            debrisCache = FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Exclude);
            npcCache = FindObjectsByType<EvacuationNPCController>(FindObjectsInactive.Exclude);
        }

        int debris = 0;
        var items = debrisCache;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] != null && items[i].isActiveAndEnabled && items[i].IsLodgedInInitialPile)
            {
                debris++;
            }
        }

        int total = 0;
        int safe = 0;
        var npcs = npcCache;
        for (int i = 0; i < npcs.Length; i++)
        {
            if (npcs[i] == null)
            {
                continue;
            }

            total++;
            if (npcs[i].CurrentState == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
            {
                safe++;
            }
        }

        sb.Clear();
        sb.Append("<b>OBJETIVOS</b>\n");
        Row(fires == 0, "Apaga las llamas", fires == 0 ? "" : " (" + fires + ")");
        Row(debris == 0, "Despeja los escombros", debris == 0 ? "" : " (" + debris + ")");
        Row(total > 0 && safe == total, "Lleva a los supervivientes a la salida", " (" + safe + "/" + total + ")");
        return sb.ToString();
    }

    private void Row(bool done, string text, string detail)
    {
        sb.Append(done ? "<color=#6CE08A>[x] " : "<color=#FFD54A>[ ] ").Append(text).Append(detail).Append("</color>\n");
    }

    private void Build()
    {
        built = true;

        var canvasGo = new GameObject("PCObjectivesCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 390;

        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(28f, -170f);
        rect.sizeDelta = new Vector2(520f, 130f);
        var image = panel.GetComponent<Image>();
        image.color = new Color(0f, 0f, 0f, 0.55f);
        image.raycastTarget = false;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(panel.transform, false);
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = new Vector2(16f, 8f);
        tr.offsetMax = new Vector2(-16f, -8f);
        label = textGo.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 22;
        label.supportRichText = true;
        label.color = Color.white;
        label.raycastTarget = false;
    }
}
