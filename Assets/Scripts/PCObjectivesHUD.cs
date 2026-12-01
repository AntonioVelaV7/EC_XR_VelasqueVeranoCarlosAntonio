using System.Text;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// World Space XR mission checklist pinned to the player's camera below the Oxygen HUD:
/// extinguish fires, clear debris, and rescue the survivors to the exit.
/// Compatible with both VR headsets and XR Device Simulator without blocking XR rays.
/// </summary>
[DisallowMultipleComponent]
public class PCObjectivesHUD : MonoBehaviour
{
    private const float RefreshSeconds = 0.5f;
    private const float HudDistance = 0.85f;
    private const float ViewportX = 0.03f;
    private const float ViewportY = 0.855f;

    private PlayerSmokeHealthHUD hud;
    private Camera cam;
    private GameObject canvasGo;
    private GameObject panel;
    private Text label;
    private float nextRefresh;
    private bool built;
    private bool isVisible;
    private readonly StringBuilder sb = new StringBuilder(256);

    private void OnDestroy()
    {
        if (canvasGo != null)
        {
            Destroy(canvasGo);
        }
    }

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

        if (cam == null)
        {
            cam = Camera.main;
            if (cam == null)
            {
                return;
            }
        }

        if (!built)
        {
            Build(cam);
        }

        isVisible = hud != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        panel.SetActive(isVisible);
        if (isVisible)
        {
            label.text = BuildText();
        }
    }

    private void LateUpdate()
    {
        if (!built || !isVisible || cam == null || canvasGo == null)
        {
            return;
        }

        canvasGo.transform.position = cam.ViewportToWorldPoint(new Vector3(ViewportX, ViewportY, HudDistance));
        canvasGo.transform.rotation = cam.transform.rotation;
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

        int debris = 0;
        var items = FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Exclude);
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] != null && items[i].IsLodgedInInitialPile)
            {
                debris++;
            }
        }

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

    private void Build(Camera targetCam)
    {
        built = true;

        canvasGo = new GameObject("XRObjectivesCanvas", typeof(RectTransform), typeof(Canvas));
        canvasGo.transform.SetParent(targetCam.transform, false);
        canvasGo.transform.localScale = new Vector3(0.0005f, 0.0005f, 0.0005f);

        var canvasRect = canvasGo.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(760f, 190f);
        canvasRect.pivot = new Vector2(0f, 1f);

        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 95;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var image = panel.GetComponent<Image>();
        image.color = new Color(0f, 0f, 0f, 0.58f);
        image.raycastTarget = false;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(panel.transform, false);
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = new Vector2(22f, 12f);
        tr.offsetMax = new Vector2(-22f, -12f);
        label = textGo.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 28;
        label.supportRichText = true;
        label.color = Color.white;
        label.raycastTarget = false;
    }
}
