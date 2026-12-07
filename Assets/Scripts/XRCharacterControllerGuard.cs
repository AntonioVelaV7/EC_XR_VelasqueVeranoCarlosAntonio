using System.Reflection;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity;

/// <summary>
/// Eliminates XR movement jitter, controller trembling, BoxCollider rubber-band snap-back, and
/// "CharacterController.Move called on inactive controller" errors:
///  1) Runs immediately after XRDeviceSimulator (-29991 -> -29990) to route horizontal FPS WASD translation
///     directly through CharacterController.Move on XR Origin instead of drifting Main Camera through BoxColliders.
///  2) Clears stuck simulated thumbstick axes when Left Shift / Space hand manipulation is released.
///  3) Applies current-frame simulated HMD & controller poses at the start of Update so rays, locomotion,
///     and World-Space HUDs never lag 1 frame behind TrackedPoseDriver.OnBeforeRender().
///  4) Clamps dynamic CharacterController capsule height safely above PhysX stepOffset on every Move and Respawn.
/// </summary>
[DefaultExecutionOrder(-29990)]
[DisallowMultipleComponent]
public class XRCharacterControllerGuard : MonoBehaviour
{
    [Tooltip("Minimum allowed CharacterController capsule height (m). Always kept safely above stepOffset.")]
    [SerializeField, Range(0.4f, 1.4f)]
    private float minCapsuleHeight = 0.65f;

    [Tooltip("Maximum allowed CharacterController capsule height (m).")]
    [SerializeField, Range(1.5f, 3.0f)]
    private float maxCapsuleHeight = 2.20f;

    [Tooltip("Default standing height (m) restored whenever the player respawns.")]
    [SerializeField]
    private float defaultStandingHeight = 1.36144f;

    [Tooltip("Slim CharacterController radius (m) for smooth doorway and furniture sliding.")]
    [SerializeField, Range(0.08f, 0.25f)]
    private float targetCapsuleRadius = 0.12f;

    private const float AnchorEpsilon = 1e-5f;

    private XROrigin xrOrigin;
    private CharacterController characterController;
    private XRBodyTransformer bodyTransformer;
    private GravityProvider gravityProvider;
    private PlayerSmokeHealthHUD playerHud;
    private SafeCharacterControllerBodyManipulator safeManipulator;

    private Transform cameraOffsetTransform;
    private Transform mainCameraTransform;
    private Transform leftControllerTransform;
    private Transform rightControllerTransform;

    private XRDeviceSimulator simulator;
    private SimulatedDeviceLifecycleManager lifecycleManager;
    private float verticalFallSpeed;

    private static readonly FieldInfo TransformationsQueueField =
        typeof(XRBodyTransformer).GetField("m_TransformationsQueue", BindingFlags.Instance | BindingFlags.NonPublic);
    private static MethodInfo queueClearMethod;

    private static readonly BindingFlags SimFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly FieldInfo HmdStateField = typeof(XRDeviceSimulator).GetField("m_HMDState", SimFlags);
    private static readonly FieldInfo LeftCtrlStateField = typeof(XRDeviceSimulator).GetField("m_LeftControllerState", SimFlags);
    private static readonly FieldInfo RightCtrlStateField = typeof(XRDeviceSimulator).GetField("m_RightControllerState", SimFlags);
    private static readonly FieldInfo LeftHandStateField = typeof(XRDeviceSimulator).GetField("m_LeftHandState", SimFlags);
    private static readonly FieldInfo RightHandStateField = typeof(XRDeviceSimulator).GetField("m_RightHandState", SimFlags);
    private static readonly FieldInfo RestingAxisField = typeof(XRDeviceSimulator).GetField("m_RestingHandAxis2DInput", SimFlags);
    private static readonly FieldInfo ManipulatedRestingField = typeof(XRDeviceSimulator).GetField("m_ManipulatedRestingHandAxis2D", SimFlags);

    private static readonly MethodInfo ApplyHmdMethod = typeof(SimulatedDeviceLifecycleManager).GetMethod("ApplyHMDState", SimFlags);
    private static readonly MethodInfo ApplyCtrlMethod = typeof(SimulatedDeviceLifecycleManager).GetMethod("ApplyControllerState", SimFlags);
    private static readonly MethodInfo ApplyHandMethod = typeof(SimulatedDeviceLifecycleManager).GetMethod("ApplyHandState", SimFlags);
    private static FieldInfo handPositionField;

    private void Awake()
    {
        ResolveReferences();
        EnsureSafeCharacterControllerParameters();
    }

    private void OnEnable()
    {
        ResolveReferences();
        EnsureSafeCharacterControllerParameters();
        if (bodyTransformer != null)
        {
            bodyTransformer.beforeApplyTransformations -= OnBeforeApplyTransformations;
            bodyTransformer.beforeApplyTransformations += OnBeforeApplyTransformations;
        }
        InstallSafeManipulator();
    }

    private void Start()
    {
        ResolveReferences();
        EnsureSafeCharacterControllerParameters();
        InstallSafeManipulator();
    }

    private void OnDisable()
    {
        if (bodyTransformer != null)
        {
            bodyTransformer.beforeApplyTransformations -= OnBeforeApplyTransformations;
        }
    }

    private void OnDestroy()
    {
        if (safeManipulator != null)
        {
            if (bodyTransformer != null && ReferenceEquals(bodyTransformer.constrainedBodyManipulator, safeManipulator))
            {
                bodyTransformer.constrainedBodyManipulator = null;
            }
            Destroy(safeManipulator);
            safeManipulator = null;
        }
    }

    private void Update()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        ResolveReferences();

        // Prevent GravityProvider from fighting XRBodyTransformer over characterController.center each frame
        if (gravityProvider != null && gravityProvider.updateCharacterControllerCenterEachFrame)
        {
            gravityProvider.updateCharacterControllerCenterEachFrame = false;
        }

        if (simulator != null && simulator.isActiveAndEnabled && HmdStateField != null && LeftCtrlStateField != null && RightCtrlStateField != null)
        {
            SynchronizeSimulatorMovementAndPoses();
        }
    }

    private void SynchronizeSimulatorMovementAndPoses()
    {
        XRSimulatedHMDState hmdState = (XRSimulatedHMDState)HmdStateField.GetValue(simulator);
        XRSimulatedControllerState leftState = (XRSimulatedControllerState)LeftCtrlStateField.GetValue(simulator);
        XRSimulatedControllerState rightState = (XRSimulatedControllerState)RightCtrlStateField.GetValue(simulator);

        bool hmdDirty = false;
        bool ctrlDirty = false;

        // 1. Auto-clear stuck thumbstick axes when neither hand is actively manipulated
        bool manipulatingAnyHand = simulator.manipulatingLeftDevice || simulator.manipulatingRightDevice;
        if (!manipulatingAnyHand)
        {
            Vector2 restingAxis = RestingAxisField != null ? (Vector2)RestingAxisField.GetValue(simulator) : Vector2.zero;
            if (restingAxis.sqrMagnitude < 1e-6f)
            {
                if (leftState.primary2DAxis.sqrMagnitude > 0f || leftState.secondary2DAxis.sqrMagnitude > 0f)
                {
                    leftState.primary2DAxis = Vector2.zero;
                    leftState.secondary2DAxis = Vector2.zero;
                    ctrlDirty = true;
                }
                if (rightState.primary2DAxis.sqrMagnitude > 0f || rightState.secondary2DAxis.sqrMagnitude > 0f)
                {
                    rightState.primary2DAxis = Vector2.zero;
                    rightState.secondary2DAxis = Vector2.zero;
                    ctrlDirty = true;
                }
                if (ManipulatedRestingField != null)
                {
                    ManipulatedRestingField.SetValue(simulator, false);
                }
            }
        }

        // 2. Transfer horizontal (XZ) simulator HMD translation directly into CharacterController.Move on XR Origin.
        // This stops Main Camera from drifting away from XR Origin and walking inside BoxColliders without collision,
        // completely eliminating the violent PhysX depenetration snap-back when colliding with furniture/walls.
        Vector3 deltaDeviceXZ = new Vector3(
            hmdState.centerEyePosition.x - AnchorEpsilon,
            0f,
            hmdState.centerEyePosition.z - AnchorEpsilon);

        bool menuBlocked = playerHud != null && (playerHud.IsIntroActive || playerHud.IsGameOver || playerHud.IsVictory);

        if (deltaDeviceXZ.sqrMagnitude > 1e-11f)
        {
            Transform refParent = cameraOffsetTransform != null ? cameraOffsetTransform : transform;
            Vector3 worldDeltaXZ = refParent.TransformVector(deltaDeviceXZ);
            worldDeltaXZ.y = 0f;

            hmdState.centerEyePosition.x = AnchorEpsilon;
            hmdState.centerEyePosition.z = AnchorEpsilon;
            hmdState.devicePosition = hmdState.centerEyePosition;

            leftState.devicePosition -= deltaDeviceXZ;
            rightState.devicePosition -= deltaDeviceXZ;

            OffsetSimulatedHandXZ(LeftHandStateField, RightHandStateField, -deltaDeviceXZ);

            hmdDirty = true;
            ctrlDirty = true;

            if (!menuBlocked && characterController != null && characterController.enabled && characterController.gameObject.activeInHierarchy)
            {
                UpdateCapsuleForCurrentHeadHeight();

                if (characterController.isGrounded)
                {
                    verticalFallSpeed = -0.5f;
                }
                else
                {
                    verticalFallSpeed = Mathf.Max(-9.81f, verticalFallSpeed - 9.81f * Time.deltaTime);
                }

                Vector3 moveVec = worldDeltaXZ;
                if (transform.position.y > 0.002f || !characterController.isGrounded)
                {
                    moveVec.y = verticalFallSpeed * Time.deltaTime;
                }

                characterController.Move(moveVec);
            }
        }
        else if (!menuBlocked && characterController != null && characterController.enabled && characterController.gameObject.activeInHierarchy && transform.position.y > 0.005f)
        {
            // Smoothly settle back onto floor y=0 if stepped onto a low chair leg or obstacle edge
            UpdateCapsuleForCurrentHeadHeight();
            verticalFallSpeed = Mathf.Max(-9.81f, verticalFallSpeed - 9.81f * Time.deltaTime);
            characterController.Move(new Vector3(0f, verticalFallSpeed * Time.deltaTime, 0f));
            if (characterController.isGrounded)
            {
                verticalFallSpeed = -0.5f;
            }
        }

        if (hmdDirty)
        {
            HmdStateField.SetValue(simulator, hmdState);
            if (lifecycleManager != null && ApplyHmdMethod != null)
            {
                ApplyHmdMethod.Invoke(lifecycleManager, new object[] { hmdState });
            }
        }

        if (ctrlDirty)
        {
            LeftCtrlStateField.SetValue(simulator, leftState);
            RightCtrlStateField.SetValue(simulator, rightState);
            if (lifecycleManager != null && ApplyCtrlMethod != null)
            {
                ApplyCtrlMethod.Invoke(lifecycleManager, new object[] { leftState, rightState });
            }
        }

        // 3. Apply current-frame HMD & Controller transforms immediately at -29990 so locomotion (-210/-205),
        // ray visuals (LateUpdate), and World-Space HUDs (LateUpdate) use Frame N's exact poses instead of
        // lagging 1 frame behind TrackedPoseDriver.OnBeforeRender().
        if (mainCameraTransform != null)
        {
            mainCameraTransform.SetLocalPositionAndRotation(hmdState.centerEyePosition, hmdState.centerEyeRotation);
        }

        if (lifecycleManager == null || lifecycleManager.deviceMode == SimulatedDeviceLifecycleManager.DeviceMode.Controller)
        {
            if (leftControllerTransform != null)
            {
                leftControllerTransform.SetLocalPositionAndRotation(leftState.devicePosition, leftState.deviceRotation);
            }
            if (rightControllerTransform != null)
            {
                rightControllerTransform.SetLocalPositionAndRotation(rightState.devicePosition, rightState.deviceRotation);
            }
        }
    }

    private void OffsetSimulatedHandXZ(FieldInfo leftField, FieldInfo rightField, Vector3 offset)
    {
        if (leftField == null || rightField == null || simulator == null)
        {
            return;
        }

        object leftHand = leftField.GetValue(simulator);
        object rightHand = rightField.GetValue(simulator);
        if (leftHand == null || rightHand == null)
        {
            return;
        }

        if (handPositionField == null)
        {
            handPositionField = leftHand.GetType().GetField("position", SimFlags);
        }

        if (handPositionField != null)
        {
            Vector3 lp = (Vector3)handPositionField.GetValue(leftHand);
            Vector3 rp = (Vector3)handPositionField.GetValue(rightHand);
            handPositionField.SetValue(leftHand, lp + offset);
            handPositionField.SetValue(rightHand, rp + offset);
            leftField.SetValue(simulator, leftHand);
            rightField.SetValue(simulator, rightHand);

            if (lifecycleManager != null && ApplyHandMethod != null)
            {
                ApplyHandMethod.Invoke(lifecycleManager, new object[] { leftHand, rightHand });
            }
        }
    }

    private void UpdateCapsuleForCurrentHeadHeight()
    {
        if (characterController == null)
        {
            return;
        }

        float rawHeight = xrOrigin != null ? xrOrigin.CameraInOriginSpaceHeight : defaultStandingHeight;
        if (float.IsNaN(rawHeight))
        {
            rawHeight = defaultStandingHeight;
        }

        float physxMin = Mathf.Max(minCapsuleHeight, characterController.stepOffset + characterController.radius * 2f + 0.05f);
        float clampedHeight = Mathf.Clamp(rawHeight, physxMin, maxCapsuleHeight);
        characterController.height = clampedHeight;
        characterController.center = new Vector3(0f, clampedHeight * 0.5f + characterController.skinWidth, 0f);
    }

    private void OnBeforeApplyTransformations(XRBodyTransformer transformer)
    {
        if (!ReferenceEquals(transformer.constrainedBodyManipulator, safeManipulator))
        {
            InstallSafeManipulator();
        }
    }

    private void ResolveReferences()
    {
        if (xrOrigin == null)
        {
            xrOrigin = GetComponent<XROrigin>();
        }

        if (characterController == null)
        {
            characterController = GetComponent<CharacterController>();
            if (characterController == null && xrOrigin != null && xrOrigin.Origin != null)
            {
                characterController = xrOrigin.Origin.GetComponent<CharacterController>();
            }
        }

        if (bodyTransformer == null)
        {
            bodyTransformer = GetComponentInChildren<XRBodyTransformer>(true);
            if (bodyTransformer == null)
            {
                bodyTransformer = FindFirstObjectByType<XRBodyTransformer>(FindObjectsInactive.Include);
            }
        }

        if (gravityProvider == null)
        {
            gravityProvider = GetComponentInChildren<GravityProvider>(true);
        }

        if (playerHud == null)
        {
            playerHud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (cameraOffsetTransform == null)
        {
            cameraOffsetTransform = transform.Find("Camera Offset");
        }

        if (mainCameraTransform == null)
        {
            if (xrOrigin != null && xrOrigin.Camera != null)
            {
                mainCameraTransform = xrOrigin.Camera.transform;
            }
            else if (Camera.main != null)
            {
                mainCameraTransform = Camera.main.transform;
            }
        }

        if (cameraOffsetTransform != null)
        {
            if (leftControllerTransform == null)
            {
                leftControllerTransform = cameraOffsetTransform.Find("Left Controller");
            }
            if (rightControllerTransform == null)
            {
                rightControllerTransform = cameraOffsetTransform.Find("Right Controller");
            }
        }

        if (simulator == null)
        {
            simulator = FindFirstObjectByType<XRDeviceSimulator>(FindObjectsInactive.Include);
            if (simulator != null)
            {
                lifecycleManager = simulator.GetComponent<SimulatedDeviceLifecycleManager>();
            }
        }
    }

    /// <summary>
    /// Ensures stepOffset never exceeds height + 2*radius so Unity PhysX never fails to create the native PxController.
    /// </summary>
    public void EnsureSafeCharacterControllerParameters()
    {
        if (characterController == null)
        {
            return;
        }

        characterController.radius = targetCapsuleRadius;
        if (characterController.skinWidth > 0.05f)
        {
            characterController.skinWidth = 0.04f;
        }

        if (characterController.stepOffset > 0.30f)
        {
            characterController.stepOffset = 0.25f;
        }

        float physxMinHeight = Mathf.Max(minCapsuleHeight, characterController.stepOffset + characterController.radius * 2f + 0.05f);
        if (float.IsNaN(characterController.height) || characterController.height < physxMinHeight)
        {
            float restored = Mathf.Max(physxMinHeight, defaultStandingHeight);
            characterController.height = restored;
            characterController.center = new Vector3(0f, restored * 0.5f + characterController.skinWidth, 0f);
        }
    }

    /// <summary>
    /// Clears any queued IXRBodyTransformation entries in XRBodyTransformer so in-flight movement/teleports
    /// from the death or victory frame cannot execute after teleporting back to spawn.
    /// </summary>
    public void ClearPendingBodyTransformations()
    {
        ResolveReferences();
        verticalFallSpeed = 0f;
        if (bodyTransformer == null || TransformationsQueueField == null)
        {
            return;
        }

        object queue = TransformationsQueueField.GetValue(bodyTransformer);
        if (queue == null)
        {
            return;
        }

        if (queueClearMethod == null)
        {
            queueClearMethod = queue.GetType().GetMethod("Clear", BindingFlags.Instance | BindingFlags.Public);
        }

        queueClearMethod?.Invoke(queue, null);
    }

    /// <summary>
    /// Safely teleports the XR Origin to the target pose while restoring a valid PhysX CharacterController capsule.
    /// </summary>
    public void SafeTeleportToPose(Vector3 worldPos, Quaternion worldRot)
    {
        ResolveReferences();
        ClearPendingBodyTransformations();

        float restoredHeight = defaultStandingHeight;
        if (characterController != null)
        {
            characterController.radius = targetCapsuleRadius;
            if (characterController.skinWidth > 0.05f) characterController.skinWidth = 0.04f;
            if (characterController.stepOffset > 0.30f) characterController.stepOffset = 0.25f;

            float physxMinHeight = Mathf.Max(minCapsuleHeight, characterController.stepOffset + characterController.radius * 2f + 0.05f);
            restoredHeight = Mathf.Max(physxMinHeight, defaultStandingHeight);

            characterController.enabled = false;
        }

        Transform targetTr = xrOrigin != null && xrOrigin.Origin != null ? xrOrigin.Origin.transform : transform;
        targetTr.SetPositionAndRotation(worldPos, worldRot);

        if (characterController != null)
        {
            characterController.height = restoredHeight;
            characterController.center = new Vector3(0f, restoredHeight * 0.5f + characterController.skinWidth, 0f);
            characterController.enabled = true;
        }

        InstallSafeManipulator();
        Physics.SyncTransforms();

        // Re-enabling the CharacterController clears Physics.IgnoreCollision pairs: keep fires walk-through.
        ExtinguishableFire.RefreshAllPassThroughCollisions();
    }

    private void InstallSafeManipulator()
    {
        if (bodyTransformer == null)
        {
            return;
        }

        if (safeManipulator == null)
        {
            safeManipulator = ScriptableObject.CreateInstance<SafeCharacterControllerBodyManipulator>();
            safeManipulator.hideFlags = HideFlags.HideAndDontSave;
        }

        safeManipulator.Configure(minCapsuleHeight, maxCapsuleHeight);

        if (!ReferenceEquals(bodyTransformer.constrainedBodyManipulator, safeManipulator))
        {
            bodyTransformer.constrainedBodyManipulator = safeManipulator;
        }
    }

    /// <summary>
    /// Drop-in replacement for XRI's CharacterControllerBodyManipulator that clamps capsuleHeight to a valid PhysX range,
    /// sweeps any horizontal room-scale center delta instead of teleporting into BoxColliders,
    /// and verifies both activeInHierarchy and enabled before calling CharacterController.Move.
    /// </summary>
    private sealed class SafeCharacterControllerBodyManipulator : CharacterControllerBodyManipulator
    {
        private float minHeight = 0.65f;
        private float maxHeight = 2.20f;

        public void Configure(float minH, float maxH)
        {
            minHeight = Mathf.Max(0.4f, minH);
            maxHeight = Mathf.Max(minHeight + 0.2f, maxH);
        }

        public override CollisionFlags MoveBody(Vector3 motion)
        {
            if (linkedBody == null || characterController == null)
            {
                return CollisionFlags.None;
            }

            if (float.IsNaN(motion.x) || float.IsNaN(motion.y) || float.IsNaN(motion.z))
            {
                return CollisionFlags.None;
            }

            Vector3 bodyGroundPosition = linkedBody.GetBodyGroundLocalPosition();
            if (float.IsNaN(bodyGroundPosition.x) || float.IsNaN(bodyGroundPosition.y) || float.IsNaN(bodyGroundPosition.z))
            {
                bodyGroundPosition = Vector3.zero;
            }

            float rawHeight = linkedBody.xrOrigin.CameraInOriginSpaceHeight - bodyGroundPosition.y;
            if (float.IsNaN(rawHeight))
            {
                rawHeight = 1.36144f;
            }

            float physxMin = Mathf.Max(minHeight, characterController.stepOffset + characterController.radius * 2f + 0.05f);
            float clampedHeight = Mathf.Clamp(rawHeight, physxMin, maxHeight);

            characterController.height = clampedHeight;

            // Only shift XZ center directly if the horizontal delta is small (prevents teleporting capsule center inside a BoxCollider)
            Vector3 oldCenter = characterController.center;
            Vector2 deltaCenterXZ = new Vector2(bodyGroundPosition.x - oldCenter.x, bodyGroundPosition.z - oldCenter.z);
            if (deltaCenterXZ.sqrMagnitude <= 0.04f)
            {
                characterController.center = new Vector3(
                    bodyGroundPosition.x,
                    bodyGroundPosition.y + clampedHeight * 0.5f + characterController.skinWidth,
                    bodyGroundPosition.z);
            }
            else
            {
                characterController.center = new Vector3(
                    oldCenter.x,
                    bodyGroundPosition.y + clampedHeight * 0.5f + characterController.skinWidth,
                    oldCenter.z);
            }

            if (characterController.enabled && characterController.gameObject.activeInHierarchy)
            {
                return characterController.Move(motion);
            }

            linkedBody.originTransform.position += motion;
            return CollisionFlags.None;
        }
    }
}
