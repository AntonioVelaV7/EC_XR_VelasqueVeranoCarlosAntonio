using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// World Space XR compass pinned to the player's camera below the Objectives HUD:
/// points towards the current target (extinguisher, nearest fire, debris, survivors, then the exit) with distance in meters.
/// Compatible with both VR headsets and XR Device Simulator without blocking XR rays.
/// </summary>
[DisallowMultipleComponent]
public class PCObjectiveCompass : MonoBehaviour
{
    private const float RefreshSeconds = 0.2f;
    private const float HudDistance = 0.85f;
    private const float ViewportX = 0.03f;
    private const float ViewportY = 0.735f;

    private PlayerSmokeHealthHUD hud;
    private Camera cam;
    private GameObject canvasGo;
    private GameObject panel;
    private RectTransform arrow;
    private Text label;
    private float nextRefresh;
    private bool built;
    private bool hasActiveTarget;
    private Vector3 currentTargetPos;
    private string currentTargetName = string.Empty;

    private ExtinguisherController extinguisher;
    private XRGrabInteractable extinguisherGrab;
    private EvacuationGoalZone goal;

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

        bool hudAllows = hud != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;
        if (hudAllows && TryGetTarget(out Vector3 target, out string targetName))
        {
            hasActiveTarget = true;
            currentTargetPos = target;
            currentTargetName = targetName;
            panel.SetActive(true);
        }
        else
        {
            hasActiveTarget = false;
            panel.SetActive(false);
        }
    }

    private void LateUpdate()
    {
        if (!built || !hasActiveTarget || cam == null || canvasGo == null)
        {
            return;
        }

        canvasGo.transform.position = cam.ViewportToWorldPoint(new Vector3(ViewportX, ViewportY, HudDistance));
        canvasGo.transform.rotation = cam.transform.rotation;

        Vector3 toTarget = currentTargetPos - cam.transform.position;
        Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
        Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
        float angle = flat.sqrMagnitude > 0.01f && fwd.sqrMagnitude > 0.01f ? Vector3.SignedAngle(fwd, flat, Vector3.up) : 0f;
        arrow.localRotation = Quaternion.Euler(0f, 0f, -angle);
        label.text = currentTargetName + "\n" + flat.magnitude.ToString("0.0") + " m";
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

        float best = float.MaxValue;
        var fires = ExtinguishableFire.RegisteredFires;
        bool anyActiveFire = false;
        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire f = fires[i];
            if (f == null || f.IsExtinguished || !f.isActiveAndEnabled)
            {
                continue;
            }

            anyActiveFire = true;
            float d = (f.transform.position - from).sqrMagnitude;
            if (d < best)
            {
                best = d;
                target = f.transform.position;
                name = "Fuego";
            }
        }

        if (anyActiveFire)
        {
            if (extinguisher != null && (extinguisherGrab == null || !extinguisherGrab.isSelected))
            {
                target = extinguisher.transform.position;
                name = "Extintor";
            }
            return true;
        }

        SurvivorRoomDoor roomDoor = SurvivorRoomDoor.ActiveDoor;
        if (roomDoor != null && !roomDoor.IsOpen)
        {
            if (roomDoor.IsBlockedByObstacle() && roomDoor.BlockingObstacle != null)
            {
                target = roomDoor.BlockingObstacle.transform.position;
                name = "Silla (Sala)";
            }
            else
            {
                target = roomDoor.DoorWorldCenter;
                name = "Puerta (Sala)";
            }
            return true;
        }

        var debris = FindObjectsByType<EvacuationDebrisItem>(FindObjectsInactive.Exclude);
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

        EvacuationNPCGroupManager group = EvacuationNPCGroupManager.Instance;
        if (group != null && !group.IsGroupFollowingPlayer && !group.HasGroupReachedSafeZone)
        {
            var npcs = FindObjectsByType<EvacuationNPCController>(FindObjectsInactive.Exclude);
            for (int i = 0; i < npcs.Length; i++)
            {
                if (npcs[i] == null || npcs[i].CurrentState == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
                {
                    continue;
                }

                float d = (npcs[i].transform.position - from).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    target = npcs[i].transform.position;
                    name = "Supervivientes";
                }
            }

            if (name.Length > 0)
            {
                return true;
            }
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

    private void Build(Camera targetCam)
    {
        built = true;

        canvasGo = new GameObject("XRCompassCanvas", typeof(RectTransform), typeof(Canvas));
        canvasGo.transform.SetParent(targetCam.transform, false);
        canvasGo.transform.localScale = new Vector3(0.0005f, 0.0005f, 0.0005f);

        var canvasRect = canvasGo.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(380f, 185f);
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
        var bg = panel.GetComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.48f);
        bg.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        var arrowGo = new GameObject("Arrow", typeof(RectTransform), typeof(Text));
        arrowGo.transform.SetParent(panel.transform, false);
        arrow = (RectTransform)arrowGo.transform;
        arrow.anchorMin = arrow.anchorMax = new Vector2(0.5f, 0.63f);
        arrow.sizeDelta = new Vector2(120f, 120f);
        var arrowText = arrowGo.GetComponent<Text>();
        arrowText.font = font;
        arrowText.fontSize = 96;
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
        lr.anchorMax = new Vector2(1f, 0.36f);
        lr.offsetMin = lr.offsetMax = Vector2.zero;
        label = labelGo.GetComponent<Text>();
        label.font = font;
        label.fontSize = 28;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = Color.white;
        label.raycastTarget = false;
    }
}
