using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Small on-screen compass for PC play: an arrow that rotates towards the current target
/// (extinguisher, nearest fire, debris, survivors, then the exit) with the distance in meters.
/// Built at runtime, so no scene setup is needed.
/// </summary>
[DisallowMultipleComponent]
public class PCObjectiveCompass : MonoBehaviour
{
    private const float RefreshSeconds = 0.15f;

    private PlayerSmokeHealthHUD hud;
    private Camera cam;
    private GameObject panel;
    private RectTransform arrow;
    private Text label;
    private float nextRefresh;
    private bool built;

    private ExtinguisherController extinguisher;
    private XRGrabInteractable extinguisherGrab;
    private EvacuationGoalZone goal;
    private EvacuationDebrisItem[] debrisCache = new EvacuationDebrisItem[0];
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

        if (cam == null)
        {
            cam = Camera.main;
        }

        if (!built)
        {
            Build();
        }

        bool visible = hud != null && cam != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        if (visible && TryGetTarget(out Vector3 target, out string name))
        {
            panel.SetActive(true);
            Vector3 toTarget = target - cam.transform.position;
            Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            float angle = flat.sqrMagnitude > 0.01f && fwd.sqrMagnitude > 0.01f ? Vector3.SignedAngle(fwd, flat, Vector3.up) : 0f;
            arrow.localRotation = Quaternion.Euler(0f, 0f, -angle);
            label.text = name + "\n" + flat.magnitude.ToString("0.0") + " m";
        }
        else
        {
            panel.SetActive(false);
        }
    }

    private bool TryGetTarget(out Vector3 target, out string name)
    {
        target = Vector3.zero;
        name = string.Empty;
        Vector3 from = cam.transform.position;

        if (extinguisher == null)
        {
            extinguisher = FindFirstObjectByType<ExtinguisherController>();
            if (extinguisher != null)
            {
                extinguisherGrab = extinguisher.GetComponentInParent<XRGrabInteractable>();
            }
        }

        if (extinguisher != null && (extinguisherGrab == null || !extinguisherGrab.isSelected))
        {
            target = extinguisher.transform.position;
            name = "Extintor";
            return true;
        }

        float best = float.MaxValue;
        var fires = ExtinguishableFire.RegisteredFires;
        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire f = fires[i];
            if (f == null || f.IsExtinguished || !f.isActiveAndEnabled)
            {
                continue;
            }

            float d = (f.transform.position - from).sqrMagnitude;
            if (d < best)
            {
                best = d;
                target = f.transform.position;
                name = "Fuego";
            }
        }

        if (name.Length > 0)
        {
            return true;
        }

        if (Time.unscaledTime >= nextCacheRefresh)
        {
            nextCacheRefresh = Time.unscaledTime + 3f;
            debrisCache = FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Exclude);
        }

        var debris = debrisCache;
        for (int i = 0; i < debris.Length; i++)
        {
            if (debris[i] == null || !debris[i].IsLodgedInInitialPile)
            {
                continue;
            }

            float d = (debris[i].transform.position - from).sqrMagnitude;
            if (d < best)
            {
                best = d;
                target = debris[i].transform.position;
                name = "Escombros";
            }
        }

        if (name.Length > 0)
        {
            return true;
        }

        if (goal == null)
        {
            goal = FindFirstObjectByType<EvacuationGoalZone>();
        }

        if (goal != null)
        {
            target = goal.transform.position;
            name = "Salida";
            return true;
        }

        return false;
    }

    private void Build()
    {
        built = true;

        var canvasGo = new GameObject("PCCompassCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 385;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(28f, -310f);
        rect.sizeDelta = new Vector2(260f, 130f);
        var bg = panel.GetComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.45f);
        bg.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        var arrowGo = new GameObject("Arrow", typeof(RectTransform), typeof(Text));
        arrowGo.transform.SetParent(panel.transform, false);
        arrow = (RectTransform)arrowGo.transform;
        arrow.anchorMin = arrow.anchorMax = new Vector2(0.5f, 0.6f);
        arrow.sizeDelta = new Vector2(100f, 100f);
        var arrowText = arrowGo.GetComponent<Text>();
        arrowText.font = font;
        arrowText.fontSize = 90;
        arrowText.horizontalOverflow = HorizontalWrapMode.Overflow;
        arrowText.verticalOverflow = VerticalWrapMode.Overflow;
        arrowText.fontStyle = FontStyle.Bold;
        arrowText.alignment = TextAnchor.MiddleCenter;
        arrowText.color = new Color(1f, 0.835f, 0.29f, 1f);
        arrowText.text = "^";
        arrowText.raycastTarget = false;

        var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
        labelGo.transform.SetParent(panel.transform, false);
        var lr = (RectTransform)labelGo.transform;
        lr.anchorMin = new Vector2(0f, 0f);
        lr.anchorMax = new Vector2(1f, 0.3f);
        lr.offsetMin = lr.offsetMax = Vector2.zero;
        label = labelGo.GetComponent<Text>();
        label.font = font;
        label.fontSize = 24;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = Color.white;
        label.raycastTarget = false;
    }
}
