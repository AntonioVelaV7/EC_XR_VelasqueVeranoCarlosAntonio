using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;

/// <summary>
/// On-screen control guide for playing on PC with the XR Device Simulator.
/// Shows a keyboard/mouse cheat-sheet (toggle with F1) and a context hint at the bottom of the screen
/// that tells the player what to do next (grab the extinguisher, spray the fire, call the survivors...).
/// The overlay is created at runtime and is only visible while the XR Device Simulator is active (PC mode),
/// so it never appears in a real headset.
/// </summary>
[DisallowMultipleComponent]
public class PCControlsHintOverlay : MonoBehaviour
{
    [Header("Behavior")]
    [Tooltip("Key that shows/hides the controls panel.")]
    [SerializeField]
    private Key toggleKey = Key.F1;

    [Tooltip("Seconds the controls panel stays open at start before collapsing to a small tag. 0 = start collapsed.")]
    [SerializeField]
    private float autoHideAfterSeconds = 25f;

    [Tooltip("Show the contextual 'what to do next' hint.")]
    [SerializeField]
    private bool showContextHint = true;

    [Header("Style")]
    [SerializeField]
    private Color panelColor = new Color(0f, 0f, 0f, 0.68f);

    [SerializeField]
    private Color keyColor = new Color(1f, 0.835f, 0.29f, 1f);

    private const string FontPath = "LegacyRuntime.ttf";

    private XRDeviceSimulator simulator;
    private PCPlayerLocomotion locomotion;
    private PlayerSmokeHealthHUD hud;
    private ExtinguisherController extinguisher;

    private GameObject canvasRoot;
    private GameObject helpPanel;
    private GameObject compactTag;
    private GameObject hintPanel;
    private Text helpText;
    private Text hintText;

    private bool helpOpen = true;
    private float openTimer;
    private float nextHintCheck;
    private string currentHint = string.Empty;
    private bool built;

    private void Start()
    {
        helpOpen = autoHideAfterSeconds > 0f;
        openTimer = autoHideAfterSeconds;
    }

    private void Update()
    {
        if (simulator == null)
        {
            simulator = FindFirstObjectByType<XRDeviceSimulator>(FindObjectsInactive.Include);
        }

        bool pcMode = simulator != null && simulator.isActiveAndEnabled;
        if (!pcMode)
        {
            if (canvasRoot != null)
            {
                canvasRoot.SetActive(false);
            }
            return;
        }

        if (!built)
        {
            Build();
        }

        if (canvasRoot != null && !canvasRoot.activeSelf)
        {
            canvasRoot.SetActive(true);
        }

        Keyboard kb = Keyboard.current;
        if (kb != null && kb[toggleKey].wasPressedThisFrame)
        {
            helpOpen = !helpOpen;
            openTimer = 0f;
        }

        if (helpOpen && openTimer > 0f)
        {
            openTimer -= Time.unscaledDeltaTime;
            if (openTimer <= 0f)
            {
                helpOpen = false;
            }
        }

        helpPanel.SetActive(helpOpen);
        compactTag.SetActive(!helpOpen);

        if (Time.unscaledTime >= nextHintCheck)
        {
            nextHintCheck = Time.unscaledTime + 0.25f;
            RefreshContextHint();
        }
    }

    private void RefreshContextHint()
    {
        string hint = showContextHint ? ComputeHint() : string.Empty;
        if (hint == currentHint)
        {
            return;
        }

        currentHint = hint;
        hintText.text = hint;
        hintPanel.SetActive(!string.IsNullOrEmpty(hint));
    }

    private string ComputeHint()
    {
        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (hud != null && (hud.IsIntroActive || hud.IsGameOver || hud.IsVictory))
        {
            if (hud.IsIntroActive)
            {
                return "Lee la guía y haz <b>CLIC IZQUIERDO</b> sobre la flecha del panel para continuar. El juego empieza al terminarla";
            }

            return "Haz <b>CLIC IZQUIERDO</b> sobre el botón del panel";
        }

        // While a simulated hand is being moved with the mouse the player cannot walk: tell how to get back.
        if (simulator != null && (simulator.manipulatingLeftDevice || simulator.manipulatingRightDevice))
        {
            bool right = simulator.manipulatingRightDevice;
            bool left = simulator.manipulatingLeftDevice;
            string hand = right && left ? "ambas manos" : right ? "la mano derecha" : "la mano izquierda";
            return "Moviendo " + hand + " con el mouse. Suelta la tecla o presiona <b>ESC</b> para volver a caminar";
        }

        if (extinguisher == null)
        {
            extinguisher = FindFirstObjectByType<ExtinguisherController>();
        }

        int activeFires = 0;
        var fires = ExtinguishableFire.RegisteredFires;
        for (int i = 0; i < fires.Count; i++)
        {
            if (fires[i] != null && !fires[i].IsExtinguished)
            {
                activeFires++;
            }
        }

        bool held = extinguisher != null && extinguisher.GrabInteractable != null && extinguisher.GrabInteractable.isSelected;

        if (activeFires > 0)
        {
            if (!held)
            {
                return "Acércate al extintor y pulsa <b>E</b> para cogerlo";
            }

            return "Apunta a la base del fuego y mantén <b>CLIC IZQUIERDO</b> para rociar (" + activeFires + (activeFires == 1 ? " fuego" : " fuegos") + ")";
        }

        EvacuationNPCGroupManager group = EvacuationNPCGroupManager.Instance;
        if (group != null)
        {
            if (!group.IsGroupFollowingPlayer && !group.HasGroupReachedSafeZone)
            {
                return "Acércate a los sobrevivientes y presiona <b>V</b> (o di «Vamos»)";
            }

            if (group.IsGroupFollowingPlayer && !group.HasGroupReachedSafeZone)
            {
                return "Lleva a los sobrevivientes a la <b>META</b>. Mueve los escombros y abre la salida de emergencia";
            }
        }

        return string.Empty;
    }

    private void Build()
    {
        built = true;
        locomotion = FindFirstObjectByType<PCPlayerLocomotion>();

        canvasRoot = new GameObject("PCControlsHintCanvas");
        canvasRoot.transform.SetParent(transform, false);

        var canvas = canvasRoot.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 400;

        var scaler = canvasRoot.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        Font font = Resources.GetBuiltinResource<Font>(FontPath);

        helpPanel = CreatePanel("HelpPanel", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(28f, 28f), new Vector2(560f, 570f));
        helpText = CreateText(helpPanel.transform, font, 22, TextAnchor.UpperLeft);
        helpText.text = BuildHelpText();

        compactTag = CreatePanel("CompactTag", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(28f, 28f), new Vector2(250f, 46f));
        Text tagText = CreateText(compactTag.transform, font, 22, TextAnchor.MiddleCenter);
        tagText.text = "<color=#" + ColorUtility.ToHtmlStringRGB(keyColor) + "><b>" + KeyLabel(toggleKey) + "</b></color>  Ver controles";

        hintPanel = CreatePanel("ContextHint", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 36f), new Vector2(1100f, 64f));
        hintText = CreateText(hintPanel.transform, font, 28, TextAnchor.MiddleCenter);
        hintPanel.SetActive(false);
    }

    private GameObject CreatePanel(string name, Vector2 anchor, Vector2 pivot, Vector2 anchoredPosition, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(canvasRoot.transform, false);

        var rect = (RectTransform)go.transform;
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;

        var image = go.GetComponent<Image>();
        image.color = panelColor;
        image.raycastTarget = false;
        return go;
    }

    private static Text CreateText(Transform parent, Font font, int fontSize, TextAnchor alignment)
    {
        var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);

        var rect = (RectTransform)go.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(18f, 12f);
        rect.offsetMax = new Vector2(-18f, -12f);

        var text = go.GetComponent<Text>();
        text.font = font;
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.supportRichText = true;
        text.color = Color.white;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        return text;
    }

    private string BuildHelpText()
    {
        string runKeyLabel = locomotion != null ? KeyLabel(locomotion.RunKey) : "Shift";
        string leftHandLabel = locomotion != null ? KeyLabel(locomotion.LeftHandKey) : "F";

        var sb = new StringBuilder(512);
        sb.AppendLine("<b>CONTROLES (PC)</b>");
        sb.AppendLine();
        AppendRow(sb, "W A S D", "Moverse");
        AppendRow(sb, runKeyLabel + " (mantener)", "Correr");
        AppendRow(sb, "C (mantener)", "Agacharse: menos humo, más lento");
        AppendRow(sb, "Mouse", "Mirar alrededor");
        AppendRow(sb, "Re Pág / Av Pág", "Sensibilidad del mouse");
        AppendRow(sb, "Espacio (mantener)", "Mano derecha: moverla con el mouse");
        AppendRow(sb, leftHandLabel + " (mantener)", "Mano izquierda");
        AppendRow(sb, "E", "Coger / soltar el extintor (cerca de él)");
        AppendRow(sb, "Clic izquierdo", "Agarrar, rociar el extintor, pulsar botones");
        AppendRow(sb, "V", "Llamar a los sobrevivientes («Vamos»)");
        AppendRow(sb, "Esc", "Soltar las manos y volver a caminar");
        AppendRow(sb, "F2", "Pausa");
        AppendRow(sb, "\\", "Bloquear / liberar el cursor");
        AppendRow(sb, KeyLabel(toggleKey), "Mostrar / ocultar esta ayuda");
        return sb.ToString();
    }

    private void AppendRow(StringBuilder sb, string keys, string action)
    {
        sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(keyColor)).Append("><b>")
          .Append(keys).Append("</b></color>   ").AppendLine(action);
    }

    private static string KeyLabel(Key key)
    {
        switch (key)
        {
            case Key.LeftShift:
            case Key.RightShift:
                return "Shift";
            case Key.Space:
                return "Espacio";
            case Key.Escape:
                return "Esc";
            default:
                return key.ToString().ToUpperInvariant();
        }
    }
}
