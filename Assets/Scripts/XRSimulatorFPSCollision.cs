#pragma warning disable CS0618
using System.Reflection;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;

/// <summary>
/// Routes horizontal FPS-mode WASD movement from XRDeviceSimulator through XR Origin's CharacterController
/// instead of letting m_HMDState.centerEyePosition drift freely through walls, glass separators, and closed doors.
/// Also keeps CharacterController.center synchronized horizontally with the HMD in origin space.
/// Runs immediately after XRDeviceSimulator.Update() so TrackedPoseDriver and gameplay systems see the
/// collision-resolved position on the very same frame.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(XRDeviceSimulator))]
[DefaultExecutionOrder(XRInteractionUpdateOrder.k_DeviceSimulator + 1)]
public class XRSimulatorFPSCollision : MonoBehaviour
{
#if ENABLE_VR || UNITY_GAMECORE
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [Tooltip("Maximum single-frame horizontal delta (meters) treated as walking rather than a teleport/reset.")]
    [SerializeField]
    private float maxWalkStepMeters = 1.5f;

    [Tooltip("If true, keeps the CharacterController center horizontally aligned with the HMD for room-scale VR.")]
    [SerializeField]
    private bool syncCharacterControllerCenterToHMD = true;

    private XRDeviceSimulator simulator;
    private SimulatedDeviceLifecycleManager lifecycleManager;
    private XROrigin xrOrigin;
    private CharacterController characterController;

    private FieldInfo hmdStateField;
    private FieldInfo leftCtrlStateField;
    private FieldInfo rightCtrlStateField;
    private FieldInfo leftHandStateField;
    private FieldInfo rightHandStateField;

    private MethodInfo applyHmdMethod;
    private MethodInfo applyCtrlMethod;
    private MethodInfo applyHandMethod;

    private Vector3 lastHmdLocalPos;
    private bool hasLastHmdPos;
    private bool reflectionInitialized;

    private void Awake()
    {
        EnsureInitialized();
    }

    private void OnEnable()
    {
        EnsureInitialized();
        hasLastHmdPos = false;
    }

    private void EnsureInitialized()
    {
        if (simulator == null)
        {
            simulator = GetComponent<XRDeviceSimulator>();
        }

        if (lifecycleManager == null)
        {
            lifecycleManager = GetComponent<SimulatedDeviceLifecycleManager>();
        }

        if (xrOrigin == null)
        {
            xrOrigin = Object.FindAnyObjectByType<XROrigin>();
        }

        if (characterController == null && xrOrigin != null)
        {
            characterController = xrOrigin.GetComponent<CharacterController>();
        }

        if (reflectionInitialized || simulator == null)
        {
            return;
        }

        System.Type simType = typeof(XRDeviceSimulator);
        hmdStateField = simType.GetField("m_HMDState", AnyInstance);
        leftCtrlStateField = simType.GetField("m_LeftControllerState", AnyInstance);
        rightCtrlStateField = simType.GetField("m_RightControllerState", AnyInstance);
        leftHandStateField = simType.GetField("m_LeftHandState", AnyInstance);
        rightHandStateField = simType.GetField("m_RightHandState", AnyInstance);

        if (lifecycleManager != null)
        {
            System.Type lifeType = lifecycleManager.GetType();
            applyHmdMethod = lifeType.GetMethod("ApplyHMDState", AnyInstance);
            applyCtrlMethod = lifeType.GetMethod("ApplyControllerState", AnyInstance);
            applyHandMethod = lifeType.GetMethod("ApplyHandState", AnyInstance);
        }

        reflectionInitialized = hmdStateField != null;
    }

    private void Update()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        EnsureInitialized();
        if (!reflectionInitialized || simulator == null || !simulator.isActiveAndEnabled)
        {
            return;
        }

        XRSimulatedHMDState hmdState = (XRSimulatedHMDState)hmdStateField.GetValue(simulator);
        Vector3 currentHmdPos = hmdState.centerEyePosition;

        if (!hasLastHmdPos)
        {
            lastHmdLocalPos = currentHmdPos;
            hasLastHmdPos = true;
            SyncCharacterControllerCenter();
            return;
        }

        Vector3 horizontalDeltaLocal = new Vector3(
            currentHmdPos.x - lastHmdLocalPos.x,
            0f,
            currentHmdPos.z - lastHmdLocalPos.z
        );

        float maxStepSq = maxWalkStepMeters * maxWalkStepMeters;
        if (horizontalDeltaLocal.sqrMagnitude > maxStepSq)
        {
            // Large jump = explicit reset or teleport; accept without fighting it.
            lastHmdLocalPos = currentHmdPos;
            SyncCharacterControllerCenter();
            return;
        }

        if (simulator.manipulatingFPS &&
            characterController != null &&
            characterController.enabled &&
            xrOrigin != null &&
            horizontalDeltaLocal.sqrMagnitude > 1e-8f)
        {
            Transform spaceRef = xrOrigin.CameraFloorOffsetObject != null
                ? xrOrigin.CameraFloorOffsetObject.transform
                : xrOrigin.transform;

            Vector3 worldDelta = spaceRef.TransformVector(horizontalDeltaLocal);
            worldDelta.y = 0f;

            // Remove horizontal HMD/controller/hand drift from simulator state so the CharacterController owns horizontal locomotion.
            hmdState.centerEyePosition -= horizontalDeltaLocal;
            hmdState.devicePosition = hmdState.centerEyePosition;
            hmdStateField.SetValue(simulator, hmdState);

            if (leftCtrlStateField != null && rightCtrlStateField != null)
            {
                XRSimulatedControllerState leftCtrl = (XRSimulatedControllerState)leftCtrlStateField.GetValue(simulator);
                XRSimulatedControllerState rightCtrl = (XRSimulatedControllerState)rightCtrlStateField.GetValue(simulator);
                leftCtrl.devicePosition -= horizontalDeltaLocal;
                rightCtrl.devicePosition -= horizontalDeltaLocal;
                leftCtrlStateField.SetValue(simulator, leftCtrl);
                rightCtrlStateField.SetValue(simulator, rightCtrl);

                if (lifecycleManager != null && applyCtrlMethod != null)
                {
                    applyCtrlMethod.Invoke(lifecycleManager, new object[] { leftCtrl, rightCtrl });
                }
            }

            if (leftHandStateField != null && rightHandStateField != null)
            {
                object leftHandObj = leftHandStateField.GetValue(simulator);
                object rightHandObj = rightHandStateField.GetValue(simulator);
                if (leftHandObj != null && rightHandObj != null)
                {
                    OffsetHandPosition(ref leftHandObj, -horizontalDeltaLocal);
                    OffsetHandPosition(ref rightHandObj, -horizontalDeltaLocal);
                    leftHandStateField.SetValue(simulator, leftHandObj);
                    rightHandStateField.SetValue(simulator, rightHandObj);

                    if (lifecycleManager != null && applyHandMethod != null)
                    {
                        applyHandMethod.Invoke(lifecycleManager, new object[] { leftHandObj, rightHandObj });
                    }
                }
            }

            if (lifecycleManager != null && applyHmdMethod != null)
            {
                applyHmdMethod.Invoke(lifecycleManager, new object[] { hmdState });
            }

            SyncCharacterControllerCenter();
            characterController.Move(worldDelta);
            lastHmdLocalPos = hmdState.centerEyePosition;
            return;
        }

        lastHmdLocalPos = currentHmdPos;
        SyncCharacterControllerCenter();
    }

    private void SyncCharacterControllerCenter()
    {
        if (!syncCharacterControllerCenterToHMD || characterController == null || xrOrigin == null)
        {
            return;
        }

        Vector3 headInOrigin = xrOrigin.CameraInOriginSpacePos;
        Vector3 center = characterController.center;
        center.x = headInOrigin.x;
        center.z = headInOrigin.z;
        characterController.center = center;
    }

    private static void OffsetHandPosition(ref object handStateObj, Vector3 offset)
    {
        System.Type handType = handStateObj.GetType();
        PropertyInfo posProp = handType.GetProperty("position", AnyInstance);
        if (posProp != null && posProp.CanRead && posProp.CanWrite)
        {
            Vector3 p = (Vector3)posProp.GetValue(handStateObj);
            posProp.SetValue(handStateObj, p + offset);
            return;
        }

        FieldInfo posField = handType.GetField("position", AnyInstance);
        if (posField != null)
        {
            Vector3 p = (Vector3)posField.GetValue(handStateObj);
            posField.SetValue(handStateObj, p + offset);
        }
    }
#endif
}
#pragma warning restore CS0618
