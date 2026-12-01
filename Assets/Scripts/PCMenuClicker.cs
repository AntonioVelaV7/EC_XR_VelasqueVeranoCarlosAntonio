using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Lets the player press the in-world menu buttons (intro guide, game over, victory) with the plain mouse
/// when playing on PC. The XR Device Simulator only clicks UI through its simulated controller rays, which
/// needs a hand to be grabbed first; here a normal left click on the screen is forwarded to the UI under the cursor.
/// Only active while the cursor is free (menus open) and no simulated hand is being manipulated.
/// </summary>
[DisallowMultipleComponent]
public class PCMenuClicker : MonoBehaviour
{
    private readonly List<RaycastResult> results = new List<RaycastResult>(16);
    private Camera cam;

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || !mouse.leftButton.wasPressedThisFrame || Cursor.lockState == CursorLockMode.Locked)
        {
            return;
        }

        EventSystem es = EventSystem.current;
        if (es == null)
        {
            return;
        }

        if (cam == null)
        {
            cam = Camera.main;
            if (cam == null)
            {
                return;
            }
        }

        Vector2 screenPos = mouse.position.ReadValue();
        var data = new PointerEventData(es) { position = screenPos, button = PointerEventData.InputButton.Left };

        results.Clear();
        Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Exclude);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas.renderMode != RenderMode.WorldSpace || !canvas.isActiveAndEnabled)
            {
                continue;
            }

            GraphicRaycaster raycaster = canvas.GetComponent<GraphicRaycaster>();
            if (raycaster == null || !raycaster.enabled)
            {
                continue;
            }

            if (canvas.worldCamera == null)
            {
                canvas.worldCamera = cam;
            }

            raycaster.Raycast(data, results);
        }

        if (results.Count == 0)
        {
            return;
        }

        results.Sort((a, b) => a.distance.CompareTo(b.distance));
        for (int i = 0; i < results.Count; i++)
        {
            GameObject target = ExecuteEvents.GetEventHandler<IPointerClickHandler>(results[i].gameObject);
            if (target == null)
            {
                continue;
            }

            data.pointerPress = target;
            data.pointerCurrentRaycast = results[i];
            ExecuteEvents.Execute(target, data, ExecuteEvents.pointerClickHandler);
            return;
        }
    }
}
