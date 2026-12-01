using System.Reflection;
using UnityEngine;
using Unity.XR.CoreUtils;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;

/// <summary>
/// Comfortable keyboard locomotion for playing on PC with the XR Device Simulator (no headset).
/// WASD walks, holding Shift runs, and releasing the keys always stops the player.
///
/// Why this exists: by default the XR Device Simulator uses Left Shift to "manipulate the left controller",
/// and WASD then writes the left thumbstick. If Shift is released before the movement key, the simulator
/// never clears the thumbstick value, so the player keeps walking forever. This component
///  1) moves the rig with the CharacterController (walls/furniture block the player),
///  2) re-assigns the simulator's "left hand" key away from Shift so Shift can be used to run,
///  3) disables the simulator's own slow body translation while walking, and
///  4) clears any stuck simulated thumbstick when a hand is released or the window loses focus.
/// It does nothing when the simulator is not active (real headset).
/// </summary>
[DefaultExecutionOrder(-1000)]
[DisallowMultipleComponent]
public class PCPlayerLocomotion : MonoBehaviour
{
    [Header("Speeds (m/s)")]
    [Tooltip("Walking speed.")]
    [SerializeField]
    private float walkSpeed = 2.2f;

    [Tooltip("Running speed while holding Shift.")]
    [SerializeField]
    private float runSpeed = 4.2f;

    [Tooltip("Speed multiplier when walking straight backwards.")]
    [SerializeField, Range(0.2f, 1f)]
    private float backwardFactor = 0.6f;

    [Tooltip("How fast the player reaches the target speed (m/s^2).")]
    [SerializeField]
    private float acceleration = 16f;

    [Tooltip("How fast the player stops after releasing the keys (m/s^2).")]
    [SerializeField]
    private float deceleration = 32f;

    [Header("Keys")]
    [Tooltip("Hold to run while moving forward.")]
    [SerializeField]
    private Key runKey = Key.LeftShift;

    [Tooltip("Second key accepted for running.")]
    [SerializeField]
    private Key alternateRunKey = Key.RightShift;

    [Tooltip("Re-assign the simulator's 'manipulate left controller' key (default Left Shift) to another key so Shift can run.")]
    [SerializeField]
    private bool reassignLeftHandKey = true;

    [Tooltip("New key used to hold/manipulate the LEFT hand/controller in the simulator.")]
    [SerializeField]
    private Key leftHandKey = Key.F;

    [Tooltip("Ignore keyboard input while the game window is not focused (prevents stuck keys). Disable only for automated tests.")]
    [SerializeField]
    private bool requireWindowFocus = true;

    [Tooltip("Lock and hide the mouse cursor while playing (released in menus). Esc frees it, a click locks it again.")]
    [SerializeField]
    private bool lockCursorWhilePlaying = true;

    [Header("Crouch")]
    [Tooltip("Hold to crouch: lowers the view under the smoke and slows the player down.")]
    [SerializeField]
    private Key crouchKey = Key.C;

    [SerializeField]
    private float crouchDepth = 0.55f;

    [Tooltip("Multiplier on the smoke damage while fully crouched (smoke is thinner near the floor).")]
    [SerializeField, Range(0.1f, 1f)]
    private float crouchSmokeFactor = 0.5f;

    [Header("References (auto-found if empty)")]
    [SerializeField]
    private CharacterController characterController;

    [SerializeField]
    private XRDeviceSimulator simulator;

    /// <summary>True while the player is running (Shift held and moving forward).</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Multiplier applied to smoke damage (1 standing, lower when crouched). Read by the health HUD.</summary>
    public static float SmokeExposureFactor { get; private set; } = 1f;

    /// <summary>Current horizontal speed in m/s.</summary>
    public float CurrentSpeed => planarVelocity.magnitude;

    /// <summary>Key that now manipulates the left hand in the simulator (for on-screen hints).</summary>
    public Key LeftHandKey => reassignLeftHandKey ? leftHandKey : Key.LeftShift;

    public Key RunKey => runKey;

    private PlayerSmokeHealthHUD hud;
    private Camera cachedCamera;
    private Vector3 planarVelocity;

    private bool simSpeedsCached;
    private float origXSpeed, origYSpeed, origZSpeed;
    private bool bodyTranslationDisabled;

    private UnityEngine.InputSystem.InputAction reboundAction;
    private bool wasManipulatingHands;
    private bool cursorNeedsLock = true;
    private float crouchBlend;
    private float appliedCrouchOffset;
    private Transform floorOffset;
    private bool lookCached;
    private bool sensitivityLoaded;
    private bool lookDirty;
    private float lookScale = 1f;
    private bool lookEnabled = true;
    private float origLookX, origLookY;

    private FieldInfo leftStateField;
    private FieldInfo rightStateField;
    private bool reflectionFailed;

    private void Awake()
    {
        if (characterController == null)
        {
            characterController = GetComponent<CharacterController>();
        }

        if (GetComponent<PCMenuClicker>() == null)
        {
            gameObject.AddComponent<PCMenuClicker>();
        }

        if (GetComponent<PCExtinguisherAssist>() == null)
        {
            gameObject.AddComponent<PCExtinguisherAssist>();
        }

        if (GetComponent<PCPauseMenu>() == null)
        {
            gameObject.AddComponent<PCPauseMenu>();
        }

        if (GetComponent<PCVictorySummary>() == null)
        {
            gameObject.AddComponent<PCVictorySummary>();
        }

        if (GetComponent<PlayerFootsteps>() == null)
        {
            gameObject.AddComponent<PlayerFootsteps>();
        }

        if (GetComponent<PlayerDangerFeedback>() == null)
        {
            gameObject.AddComponent<PlayerDangerFeedback>();
        }

        if (GetComponent<PCObjectiveCompass>() == null)
        {
            gameObject.AddComponent<PCObjectiveCompass>();
        }

        if (GetComponent<PCObjectivesHUD>() == null)
        {
            gameObject.AddComponent<PCObjectivesHUD>();
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        leftStateField = typeof(XRDeviceSimulator).GetField("m_LeftControllerState", flags);
        rightStateField = typeof(XRDeviceSimulator).GetField("m_RightControllerState", flags);
    }

    private void OnEnable()
    {
        Application.focusChanged += OnFocusChanged;
        TryFindSimulator();
        ApplyLeftHandRebind();
    }

    private void OnDisable()
    {
        Application.focusChanged -= OnFocusChanged;
        RestoreSimulator();
        if (lockCursorWhilePlaying)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        cursorNeedsLock = true;
    }

    private void OnApplicationQuit()
    {
        RestoreSimulator();
    }

    private void OnFocusChanged(bool hasFocus)
    {
        if (!hasFocus)
        {
            planarVelocity = Vector3.zero;
            IsRunning = false;
            ClearSimulatedThumbsticks();
        }
    }

    private void TryFindSimulator()
    {
        if (simulator == null)
        {
            simulator = FindFirstObjectByType<XRDeviceSimulator>(FindObjectsInactive.Include);
        }
    }

    private void ApplyLeftHandRebind()
    {
        if (!reassignLeftHandKey || simulator == null || reboundAction != null)
        {
            return;
        }

        var reference = simulator.manipulateLeftAction;
        if (reference == null || reference.action == null)
        {
            return;
        }

        reference.action.ApplyBindingOverride("<Keyboard>/" + leftHandKey.ToString().ToLowerInvariant());
        reboundAction = reference.action;
    }

    private void RestoreSimulator()
    {
        if (reboundAction != null)
        {
            reboundAction.RemoveAllBindingOverrides();
            reboundAction = null;
        }

        SetSimulatorBodyTranslation(true);
        planarVelocity = Vector3.zero;
        UpdateCrouch(false);
        SmokeExposureFactor = 1f;

        if (lookCached && simulator != null)
        {
            simulator.mouseXRotateSensitivity = origLookX;
            simulator.mouseYRotateSensitivity = origLookY;
            lookEnabled = true;
        }
    }

    /// <summary>Turns the simulator's own keyboard body translation off (we move the rig) or back on.</summary>
    private void SetSimulatorBodyTranslation(bool simulatorOwnsKeys)
    {
        if (simulator == null)
        {
            return;
        }

        if (!simSpeedsCached)
        {
            origXSpeed = simulator.keyboardXTranslateSpeed;
            origYSpeed = simulator.keyboardYTranslateSpeed;
            origZSpeed = simulator.keyboardZTranslateSpeed;
            simSpeedsCached = true;
        }

        if (simulatorOwnsKeys == !bodyTranslationDisabled)
        {
            return;
        }

        bodyTranslationDisabled = !simulatorOwnsKeys;
        simulator.keyboardXTranslateSpeed = simulatorOwnsKeys ? origXSpeed : 0f;
        simulator.keyboardYTranslateSpeed = simulatorOwnsKeys ? origYSpeed : 0f;
        simulator.keyboardZTranslateSpeed = simulatorOwnsKeys ? origZSpeed : 0f;
    }

    private void Update()
    {
        if (simulator == null)
        {
            TryFindSimulator();
        }

        if (simulator == null || !simulator.isActiveAndEnabled)
        {
            // Real headset / no simulator: leave locomotion to the XR providers.
            planarVelocity = Vector3.zero;
            IsRunning = false;
            return;
        }

        ApplyLeftHandRebind();

        bool manipulatingHands = simulator.manipulatingLeftDevice || simulator.manipulatingRightDevice;

        // When a hand is released, the simulator keeps the last thumbstick value: clear it so the player stops.
        if (wasManipulatingHands && !manipulatingHands)
        {
            ClearSimulatedThumbsticks();
        }
        wasManipulatingHands = manipulatingHands;

        // While walking we own WASD/QE; while moving a hand with the mouse the simulator owns them.
        SetSimulatorBodyTranslation(manipulatingHands);

        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        bool menuOpen = PCPauseMenu.IsPaused || (hud != null && (hud.IsIntroActive || hud.IsGameOver || hud.IsVictory));
        UpdateCursorLock(menuOpen);
        UpdateMouseLook();
        bool blocked = menuOpen || manipulatingHands || (requireWindowFocus && !Application.isFocused);

        Keyboard kb = Keyboard.current;
        UpdateCrouch(kb != null && !blocked && kb[crouchKey].isPressed);
        Vector2 input = Vector2.zero;
        if (!blocked && kb != null)
        {
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed) input.y += 1f;
            if (kb.sKey.isPressed || kb.downArrowKey.isPressed) input.y -= 1f;
            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) input.x += 1f;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) input.x -= 1f;
            input = Vector2.ClampMagnitude(input, 1f);
        }

        bool runHeld = kb != null && (kb[runKey].isPressed || kb[alternateRunKey].isPressed);
        IsRunning = !blocked && runHeld && input.y > 0.1f;

        float dt = Time.deltaTime;
        bool hasInput = input.sqrMagnitude > 0.0001f;

        if (blocked)
        {
            planarVelocity = Vector3.zero;
        }
        else
        {
            Vector3 targetVelocity = Vector3.zero;
            if (hasInput)
            {
                Transform reference = GetReferenceTransform();
                Vector3 forward = Vector3.ProjectOnPlane(reference.forward, Vector3.up);
                if (forward.sqrMagnitude < 0.0001f)
                {
                    forward = Vector3.ProjectOnPlane(reference.up, Vector3.up);
                }
                forward.Normalize();
                Vector3 right = Vector3.Cross(Vector3.up, forward);

                float speed = IsRunning ? runSpeed : walkSpeed;
                speed *= Mathf.Lerp(1f, 0.55f, crouchBlend);
                if (input.y < -0.1f && Mathf.Abs(input.x) < 0.1f)
                {
                    speed *= backwardFactor;
                }

                targetVelocity = (forward * input.y + right * input.x) * speed;
            }

            float rate = hasInput ? acceleration : deceleration;
            planarVelocity = Vector3.MoveTowards(planarVelocity, targetVelocity, rate * dt);
        }

        if (planarVelocity.sqrMagnitude > 0.0001f && characterController != null && characterController.enabled)
        {
            characterController.Move(planarVelocity * dt);
        }
    }

    /// <summary>
    /// Keeps the mouse cursor inside the game while playing so the view can be turned freely without the
    /// pointer leaving the window. The cursor is released while menus (intro / game over / victory) are
    /// open. Esc (or the simulator's cursor-lock key) frees it; a click on the game locks it again.
    /// </summary>
    private void UpdateCursorLock(bool menuOpen)
    {
        if (!lockCursorWhilePlaying)
        {
            return;
        }

        bool focused = Application.isFocused;
        bool wantLocked = !menuOpen && focused;

        if (!wantLocked)
        {
            if (Cursor.lockState != CursorLockMode.None)
            {
                Cursor.lockState = CursorLockMode.None;
            }

            Cursor.visible = true;
            cursorNeedsLock = true;
            return;
        }

        Mouse mouse = Mouse.current;
        bool clicked = mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame);

        // Re-lock when entering gameplay / regaining focus, or when the player clicks the game after freeing the cursor.
        if (cursorNeedsLock || (clicked && Cursor.lockState != CursorLockMode.Locked))
        {
            Cursor.lockState = CursorLockMode.Locked;
            cursorNeedsLock = false;
        }

        Cursor.visible = Cursor.lockState != CursorLockMode.Locked;
    }

    /// <summary>
    /// The simulator turns the view with every mouse movement. While the cursor is free (menus, Esc) that would spin
    /// the camera away whenever the player moves the mouse to click a button, so look-around is paused then.
    /// </summary>
    private void UpdateMouseLook()
    {
        if (simulator == null || !lockCursorWhilePlaying)
        {
            return;
        }

        if (!lookCached)
        {
            origLookX = simulator.mouseXRotateSensitivity;
            origLookY = simulator.mouseYRotateSensitivity;
            lookCached = true;
        }

        if (!sensitivityLoaded)
        {
            sensitivityLoaded = true;
            lookScale = Mathf.Clamp(PlayerPrefs.GetFloat("PCLookScale", 1f), 0.3f, 3f);
        }

        Keyboard kb = Keyboard.current;
        if (kb != null && (kb.pageDownKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame
            || kb.pageUpKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame))
        {
            bool up = kb.pageUpKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame;
            lookScale = Mathf.Clamp(lookScale * (up ? 1.25f : 0.8f), 0.3f, 3f);
            PlayerPrefs.SetFloat("PCLookScale", lookScale);
            lookDirty = true;
            if (hud != null)
            {
                hud.ShowHudNotification("Sensibilidad del mouse: " + Mathf.RoundToInt(lookScale * 100f) + "%", true, 1.5f);
            }
        }

        bool allowLook = Cursor.lockState == CursorLockMode.Locked;
        if (allowLook == lookEnabled && !lookDirty)
        {
            return;
        }

        lookDirty = false;
        lookEnabled = allowLook;
        simulator.mouseXRotateSensitivity = allowLook ? origLookX * lookScale : 0f;
        simulator.mouseYRotateSensitivity = allowLook ? origLookY * lookScale : 0f;
    }

    private void UpdateCrouch(bool wantCrouch)
    {
        crouchBlend = Mathf.MoveTowards(crouchBlend, wantCrouch ? 1f : 0f, Time.unscaledDeltaTime * 4f);
        SmokeExposureFactor = Mathf.Lerp(1f, crouchSmokeFactor, crouchBlend);

        if (floorOffset == null)
        {
            var origin = GetComponent<XROrigin>();
            floorOffset = origin != null && origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : null;
            if (floorOffset == null)
            {
                return;
            }
        }

        float target = -crouchDepth * crouchBlend;
        float delta = target - appliedCrouchOffset;
        if (Mathf.Abs(delta) > 0.0001f)
        {
            Vector3 p = floorOffset.localPosition;
            p.y += delta;
            floorOffset.localPosition = p;
            appliedCrouchOffset = target;
        }
    }

    private Transform GetReferenceTransform()
    {
        if (cachedCamera == null)
        {
            cachedCamera = Camera.main;
        }

        return cachedCamera != null ? cachedCamera.transform : transform;
    }

    /// <summary>Sets both simulated controllers' thumbsticks to zero (stuck input protection).</summary>
    private void ClearSimulatedThumbsticks()
    {
        if (simulator == null || reflectionFailed)
        {
            return;
        }

        try
        {
            ClearThumbsticks(leftStateField);
            ClearThumbsticks(rightStateField);
        }
        catch (System.Exception e)
        {
            reflectionFailed = true;
            Debug.LogWarning("PCPlayerLocomotion: could not clear simulated thumbsticks: " + e.Message);
        }
    }

    private void ClearThumbsticks(FieldInfo stateField)
    {
        if (stateField == null)
        {
            return;
        }

        object state = stateField.GetValue(simulator);
        if (state == null)
        {
            return;
        }

        System.Type type = state.GetType();
        SetVector2Member(type, state, "primary2DAxis", Vector2.zero);
        SetVector2Member(type, state, "secondary2DAxis", Vector2.zero);
        stateField.SetValue(simulator, state);
    }

    private static void SetVector2Member(System.Type type, object boxedState, string name, Vector2 value)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        FieldInfo field = type.GetField(name, flags);
        if (field != null && field.FieldType == typeof(Vector2))
        {
            field.SetValue(boxedState, value);
            return;
        }

        PropertyInfo property = type.GetProperty(name, flags);
        if (property != null && property.CanWrite && property.PropertyType == typeof(Vector2))
        {
            property.SetValue(boxedState, value);
        }
    }
}
