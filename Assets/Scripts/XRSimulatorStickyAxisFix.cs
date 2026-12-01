#pragma warning disable CS0618
using System.Reflection;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;

/// <summary>
/// Prevents XRDeviceSimulator's simulated controller 2D axes (primary2DAxis / secondary2DAxis)
/// from getting stuck non-zero when the user stops manipulating a controller (releasing LeftShift/Space,
/// toggling T/Y/U/Tab/Esc, switching to Hand mode with H, or toggling 2D axis targets with 1/2/3)
/// before releasing WASD or IJKL/QE.
/// Runs immediately before XRDeviceSimulator.Update() so stale axes are cleared before
/// ApplyControllerState() pushes them to the simulated XR controllers.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(XRDeviceSimulator))]
[DefaultExecutionOrder(XRInteractionUpdateOrder.k_DeviceSimulator - 1)]
public class XRSimulatorStickyAxisFix : MonoBehaviour
{
    [Header("Simulator Key Conflict Protection")]
    [Tooltip("Disables XRDeviceSimulator's Reset pose action (default key V) so pressing V calls the NPCs without teleporting the player back to spawn.")]
    [SerializeField]
    private bool disableSimulatorResetAction = true;

#if ENABLE_VR || UNITY_GAMECORE
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private XRDeviceSimulator simulator;
    private FieldInfo lifecycleManagerField;
    private FieldInfo leftStateField;
    private FieldInfo rightStateField;
    private FieldInfo axis2DInputField;
    private FieldInfo restingHandAxis2DInputField;
    private FieldInfo manipulatedRestingHandField;
    private FieldInfo keyboardXField;
    private FieldInfo keyboardYField;
    private FieldInfo keyboardZField;
    private FieldInfo resetInputField;

    private bool fieldsInitialized;

    private void Awake()
    {
        EnsureInitialized();
    }

    private void OnEnable()
    {
        EnsureInitialized();
    }

    private void OnDisable()
    {
        ClearAllSimulatedAxesAndKeyboardTranslate();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
        {
            ClearAllSimulatedAxesAndKeyboardTranslate();
        }
    }

    private void EnsureInitialized()
    {
        if (simulator == null)
        {
            simulator = GetComponent<XRDeviceSimulator>();
        }

        if (fieldsInitialized || simulator == null)
        {
            return;
        }

        System.Type simType = typeof(XRDeviceSimulator);
        lifecycleManagerField = simType.GetField("m_DeviceLifecycleManager", PrivateInstance);
        leftStateField = simType.GetField("m_LeftControllerState", PrivateInstance);
        rightStateField = simType.GetField("m_RightControllerState", PrivateInstance);
        axis2DInputField = simType.GetField("m_Axis2DInput", PrivateInstance);
        restingHandAxis2DInputField = simType.GetField("m_RestingHandAxis2DInput", PrivateInstance);
        manipulatedRestingHandField = simType.GetField("m_ManipulatedRestingHandAxis2D", PrivateInstance);
        keyboardXField = simType.GetField("m_KeyboardXTranslateInput", PrivateInstance);
        keyboardYField = simType.GetField("m_KeyboardYTranslateInput", PrivateInstance);
        keyboardZField = simType.GetField("m_KeyboardZTranslateInput", PrivateInstance);
        resetInputField = simType.GetField("m_ResetInput", PrivateInstance);
        fieldsInitialized = true;
    }

    private void Update()
    {
        if (!fieldsInitialized || simulator == null || !simulator.isActiveAndEnabled)
        {
            return;
        }

        if (disableSimulatorResetAction)
        {
            if (simulator.resetAction != null && simulator.resetAction.action != null && simulator.resetAction.action.enabled)
            {
                simulator.resetAction.action.Disable();
            }

            if (resetInputField != null && (bool)resetInputField.GetValue(simulator))
            {
                resetInputField.SetValue(simulator, false);
            }
        }

        if (lifecycleManagerField != null && lifecycleManagerField.GetValue(simulator) == null)
        {
            return;
        }

        bool manipulatingLeft = simulator.manipulatingLeftController;
        bool manipulatingRight = simulator.manipulatingRightController;

        Vector2 restingInput = restingHandAxis2DInputField != null
            ? (Vector2)restingHandAxis2DInputField.GetValue(simulator)
            : Vector2.zero;

        bool restingActive = (manipulatingLeft ^ manipulatingRight) && restingInput != Vector2.zero;

        XRDeviceSimulator.Axis2DTargets targets = simulator.axis2DTargets;
        bool primaryTarget = (targets & XRDeviceSimulator.Axis2DTargets.Primary2DAxis) != 0;
        bool secondaryTarget = (targets & XRDeviceSimulator.Axis2DTargets.Secondary2DAxis) != 0;

        bool leftPrimaryDriven = primaryTarget && (manipulatingLeft || (manipulatingRight && restingActive));
        bool leftSecondaryDriven = secondaryTarget && (manipulatingLeft || (manipulatingRight && restingActive));

        bool rightPrimaryDriven = primaryTarget && (manipulatingRight || (manipulatingLeft && restingActive));
        bool rightSecondaryDriven = secondaryTarget && (manipulatingRight || (manipulatingLeft && restingActive));

        if (!leftPrimaryDriven || !leftSecondaryDriven)
        {
            ClearControllerAxesIfNeeded(leftStateField, !leftPrimaryDriven, !leftSecondaryDriven);
        }

        if (!rightPrimaryDriven || !rightSecondaryDriven)
        {
            ClearControllerAxesIfNeeded(rightStateField, !rightPrimaryDriven, !rightSecondaryDriven);
        }

        if (!restingActive && manipulatedRestingHandField != null && (bool)manipulatedRestingHandField.GetValue(simulator))
        {
            manipulatedRestingHandField.SetValue(simulator, false);
        }
    }

    private void ClearControllerAxesIfNeeded(FieldInfo stateField, bool clearPrimary, bool clearSecondary)
    {
        if (stateField == null || simulator == null)
        {
            return;
        }

        XRSimulatedControllerState state = (XRSimulatedControllerState)stateField.GetValue(simulator);
        bool dirty = false;

        if (clearPrimary && state.primary2DAxis != Vector2.zero)
        {
            state.primary2DAxis = Vector2.zero;
            dirty = true;
        }

        if (clearSecondary && state.secondary2DAxis != Vector2.zero)
        {
            state.secondary2DAxis = Vector2.zero;
            dirty = true;
        }

        if (dirty)
        {
            stateField.SetValue(simulator, state);
        }
    }

    private void ClearAllSimulatedAxesAndKeyboardTranslate()
    {
        if (!fieldsInitialized || simulator == null)
        {
            return;
        }

        ClearControllerAxesIfNeeded(leftStateField, true, true);
        ClearControllerAxesIfNeeded(rightStateField, true, true);

        if (axis2DInputField != null) axis2DInputField.SetValue(simulator, Vector2.zero);
        if (restingHandAxis2DInputField != null) restingHandAxis2DInputField.SetValue(simulator, Vector2.zero);
        if (manipulatedRestingHandField != null) manipulatedRestingHandField.SetValue(simulator, false);
        if (keyboardXField != null) keyboardXField.SetValue(simulator, 0f);
        if (keyboardYField != null) keyboardYField.SetValue(simulator, 0f);
        if (keyboardZField != null) keyboardZField.SetValue(simulator, 0f);
    }
#endif
}
#pragma warning restore CS0618
