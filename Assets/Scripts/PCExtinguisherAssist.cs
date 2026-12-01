using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// One-key extinguisher for PC play. Press E near the extinguisher to take it with the right hand
/// (no need to move the simulated hand with the mouse), press E again to drop it.
/// Once held, the left mouse button sprays (handled by <see cref="ExtinguisherController"/>).
/// </summary>
[DisallowMultipleComponent]
public class PCExtinguisherAssist : MonoBehaviour
{
    [SerializeField]
    private Key grabKey = Key.E;

    [SerializeField]
    private float reachMeters = 3f;

    private ExtinguisherController extinguisher;
    private XRGrabInteractable grab;
    private IXRSelectInteractor rightHand;
    private PlayerSmokeHealthHUD hud;
    private Camera cam;

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null || !kb[grabKey].wasPressedThisFrame || !Application.isFocused || PCPauseMenu.IsPaused)
        {
            return;
        }

        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (hud != null && (hud.IsIntroActive || hud.IsGameOver || hud.IsVictory))
        {
            return;
        }

        if (extinguisher == null)
        {
            extinguisher = FindFirstObjectByType<ExtinguisherController>();
            grab = extinguisher != null ? extinguisher.GetComponentInParent<XRGrabInteractable>() : null;
        }

        if (grab == null || grab.interactionManager == null)
        {
            return;
        }

        if (grab.isSelected)
        {
            var selecting = grab.interactorsSelecting;
            if (selecting.Count > 0)
            {
                grab.interactionManager.SelectExit(selecting[0], grab);
            }

            return;
        }

        if (cam == null)
        {
            cam = Camera.main;
        }

        if (cam == null || Vector3.Distance(cam.transform.position, grab.transform.position) > reachMeters)
        {
            Notify("ACÉRCATE AL EXTINTOR (menos de " + reachMeters.ToString("0") + " m) Y PULSA E");
            return;
        }

        if (rightHand == null)
        {
            rightHand = FindRightHand();
        }

        if (rightHand == null)
        {
            return;
        }

        grab.interactionManager.SelectEnter(rightHand, grab);
        Notify("EXTINTOR EN LA MANO. CLIC IZQUIERDO PARA ROCIAR, E PARA SOLTAR");
    }

    private IXRSelectInteractor FindRightHand()
    {
        var interactors = FindObjectsByType<XRBaseInteractor>(FindObjectsInactive.Exclude);
        IXRSelectInteractor fallback = null;
        for (int i = 0; i < interactors.Length; i++)
        {
            if (!(interactors[i] is IXRSelectInteractor select) || !(interactors[i] is XRBaseInputInteractor))
            {
                continue;
            }

            if (interactors[i] is XRPokeInteractor)
            {
                continue;
            }

            string path = GetPath(interactors[i].transform);
            if (path.IndexOf("Right", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return select;
            }

            fallback = select;
        }

        return fallback;
    }

    private static string GetPath(Transform t)
    {
        string path = t.name;
        while (t.parent != null)
        {
            t = t.parent;
            path = t.name + "/" + path;
        }

        return path;
    }

    private void Notify(string message)
    {
        if (hud != null)
        {
            hud.ShowHudNotification(message, true, 2.2f);
        }
    }
}
