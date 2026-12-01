using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Pause for PC play. Tab pauses / resumes (time and sounds stop, the cursor is released),
/// R restarts the evacuation while paused. Built at runtime; no scene setup needed.
/// </summary>
[DisallowMultipleComponent]
public class PCPauseMenu : MonoBehaviour
{
    /// <summary>True while the pause screen is open.</summary>
    public static bool IsPaused { get; private set; }

    [SerializeField]
    private Key pauseKey = Key.F2;

    [SerializeField]
    private Key restartKey = Key.R;

    private PlayerSmokeHealthHUD hud;
    private GameObject panel;
    private float previousTimeScale = 1f;
    private bool built;

    private void OnDisable()
    {
        if (IsPaused)
        {
            SetPaused(false);
        }
    }

    private void Update()
    {
        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (!built)
        {
            Build();
        }

        Keyboard kb = Keyboard.current;
        if (kb == null)
        {
            return;
        }

        bool canPause = hud != null && !hud.IsIntroActive && !hud.IsGameOver && !hud.IsVictory;

        if (IsPaused)
        {
            if (!canPause || kb[pauseKey].wasPressedThisFrame)
            {
                SetPaused(false);
            }
            else if (kb[restartKey].wasPressedThisFrame)
            {
                SetPaused(false);
                hud.RestartGame();
            }
        }
        else if (canPause && Application.isFocused && kb[pauseKey].wasPressedThisFrame)
        {
            SetPaused(true);
        }
    }

    private void SetPaused(bool paused)
    {
        if (paused == IsPaused)
        {
            return;
        }

        IsPaused = paused;
        if (paused)
        {
            previousTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
        }
        else
        {
            Time.timeScale = previousTimeScale;
        }

        AudioListener.pause = paused;
        if (panel != null)
        {
            panel.SetActive(paused);
        }
    }

    private void Build()
    {
        built = true;

        var canvasGo = new GameObject("PCPauseCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)panel.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var bg = panel.GetComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.7f);
        bg.raycastTarget = false;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(panel.transform, false);
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = tr.offsetMax = Vector2.zero;
        var label = textGo.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 40;
        label.alignment = TextAnchor.MiddleCenter;
        label.supportRichText = true;
        label.color = Color.white;
        label.raycastTarget = false;
        label.text = "<size=72><b>PAUSA</b></size>\n\n"
            + "<color=#FFD54A><b>F2</b></color>  Continuar\n"
            + "<color=#FFD54A><b>R</b></color>  Reiniciar la evacuación\n"
            + "<color=#FFD54A><b>F1</b></color>  Ver controles";

        panel.SetActive(false);
    }
}
