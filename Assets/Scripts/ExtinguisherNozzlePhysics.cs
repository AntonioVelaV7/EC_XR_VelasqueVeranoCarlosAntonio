using UnityEngine;

/// <summary>
/// Simulates realistic angular rigid-body physics for the articulated fire extinguisher hose and nozzle.
/// When pressurized (spraying), internal chemical pressure lifts the hose up to its aiming pose with
/// subtle recoil vibration. When released, real world gravity, hand inertia, and damped elastic bounce
/// cause the hose to fall naturally back into its resting holder clip on the cylinder.
/// </summary>
[DisallowMultipleComponent]
public class ExtinguisherNozzlePhysics : MonoBehaviour
{
    [Header("Hinge Geometry")]
    [Tooltip("Local axis around which the hose pivots. (0, -1, 0) swings the hanging hose outward & upward.")]
    [SerializeField]
    private Vector3 localHingeAxis = new Vector3(0f, -1f, 0f);

    [Tooltip("Center of mass of the hose & nozzle in this pivot's local space (meters, unscaled).")]
    [SerializeField]
    private Vector3 localCenterOfMass = new Vector3(0.045f, 0f, -0.165f);

    [Tooltip("Resting angle in degrees when seated inside the cylinder holder clip.")]
    [SerializeField]
    private float restAngle = 0f;

    [Tooltip("Target aiming angle in degrees when spraying at full chemical pressure.")]
    [Range(60f, 110f)]
    [SerializeField]
    private float fullPressureLiftAngle = 96f;

    [Tooltip("Target aiming angle in degrees when chemical pressure is critically low.")]
    [Range(40f, 95f)]
    [SerializeField]
    private float lowPressureLiftAngle = 76f;

    [Tooltip("Hard upper angular stop in degrees.")]
    [Range(90f, 120f)]
    [SerializeField]
    private float maxAngle = 108f;

    [Tooltip("Minimum angle in degrees the nozzle must reach before chemical spray begins emitting.")]
    [Range(0f, 90f)]
    [SerializeField]
    private float sprayStartAngleThreshold = 52f;

    [Header("Physical Properties")]
    [Tooltip("Effective mass of the rubber hose and nozzle assembly in kilograms.")]
    [Range(0.05f, 1.5f)]
    [SerializeField]
    private float hoseMass = 0.35f;

    [Tooltip("Rotational moment of inertia around the valve hinge (kg*m^2).")]
    [Range(0.005f, 0.1f)]
    [SerializeField]
    private float momentOfInertia = 0.024f;

    [Tooltip("Multiplier for real world Physics.gravity acting on the hose.")]
    [Range(0.2f, 3.0f)]
    [SerializeField]
    private float gravityScale = 1.0f;

    [Tooltip("How strongly rapid VR hand movement imparts inertial sway to the hose.")]
    [Range(0f, 1.5f)]
    [SerializeField]
    private float handInertiaScale = 0.50f;

    [Header("Pressure Lift & Recoil (Active Spray)")]
    [Tooltip("Angular spring stiffness lifting the hose under pressurized spray.")]
    [SerializeField]
    private float liftSpringStiffness = 280f;

    [Tooltip("Angular damping while pressurized so the hose snaps smoothly to aim without wild overshoot.")]
    [SerializeField]
    private float liftDamping = 24f;

    [Tooltip("High-pressure recoil flutter amplitude in degrees while spraying.")]
    [Range(0f, 8f)]
    [SerializeField]
    private float pressureRecoilDegrees = 2.2f;

    [Tooltip("High-pressure recoil flutter frequency in Hz.")]
    [Range(4f, 30f)]
    [SerializeField]
    private float pressureRecoilFrequency = 15f;

    [Header("Passive Gravity Fall & Bounce (Released)")]
    [Tooltip("Gentle rubber elasticity helping the hose settle into its clip even if the cylinder is tilted.")]
    [SerializeField]
    private float passiveRubberReturnStiffness = 12f;

    [Tooltip("Low passive damping so gravity accelerates the nozzle down naturally when released.")]
    [SerializeField]
    private float passiveDamping = 3.2f;

    [Tooltip("Elastic bounce coefficient (0-0.6) when the falling nozzle strikes the cylinder holder clip.")]
    [Range(0f, 0.6f)]
    [SerializeField]
    private float clipBounceRestitution = 0.34f;

    [Tooltip("Minimum impact angular speed (deg/s) required to trigger a visible bounce against the clip.")]
    [SerializeField]
    private float minBounceImpactSpeed = 30f;

    [Header("Runtime State (Read Only)")]
    [SerializeField]
    private float currentAngle = 0f;

    [SerializeField]
    private float angularVelocity = 0f;

    [SerializeField]
    private bool isPressurized = false;

    [SerializeField]
    private float currentPressureFactor = 0f;

    private Quaternion baseLocalRotation;
    private Vector3 normalizedHingeAxis;
    private Vector3 prevWorldPosition;
    private Vector3 prevWorldVelocity;
    private bool motionHistoryInitialized;
    private float recoilNoiseSeed;

    /// <summary>Current hinge angle in degrees (0 = resting in clip, ~96 = lifted horizontally).</summary>
    public float CurrentAngle => currentAngle;

    /// <summary>Normalized lift progress (0 = resting, 1 = fully lifted).</summary>
    public float LiftNormalized => Mathf.InverseLerp(restAngle, fullPressureLiftAngle, currentAngle);

    /// <summary>True once the nozzle has lifted far enough clear of the tank to start emitting spray.</summary>
    public bool IsNozzleReadyToSpray => currentAngle >= sprayStartAngleThreshold;

    /// <summary>True while the hose is pressurized by active spraying.</summary>
    public bool IsPressurized => isPressurized;

    private void Awake()
    {
        baseLocalRotation = transform.localRotation;
        normalizedHingeAxis = localHingeAxis.sqrMagnitude > 0.0001f
            ? localHingeAxis.normalized
            : Vector3.down;
        recoilNoiseSeed = Random.Range(0f, 100f);

        currentAngle = restAngle;
        angularVelocity = 0f;
        ApplyRotation();
    }

    private void OnEnable()
    {
        motionHistoryInitialized = false;
    }

    /// <summary>
    /// Updates whether pressurized chemical is actively lifting the hose and at what relative force (0-1).
    /// </summary>
    public void SetPressurized(bool pressurized, float pressureNormalized = 1f)
    {
        bool wasPressurized = isPressurized;
        isPressurized = pressurized;
        currentPressureFactor = pressurized ? Mathf.Clamp01(pressureNormalized) : 0f;

        if (pressurized && !wasPressurized && currentAngle < sprayStartAngleThreshold)
        {
            angularVelocity = Mathf.Max(angularVelocity, 420f);
        }
    }

    /// <summary>
    /// Immediately resets the nozzle back to its resting position in the holder clip.
    /// </summary>
    [ContextMenu("Reset Nozzle To Rest")]
    public void ResetToRest()
    {
        isPressurized = false;
        currentPressureFactor = 0f;
        currentAngle = restAngle;
        angularVelocity = 0f;
        motionHistoryInitialized = false;
        prevWorldVelocity = Vector3.zero;
        prevWorldPosition = transform.position;
        ApplyRotation();
    }

    private void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        if (dt <= 0f)
        {
            return;
        }

        Transform parentTr = transform.parent;
        Vector3 worldAxis = parentTr != null
            ? parentTr.TransformDirection(normalizedHingeAxis).normalized
            : transform.TransformDirection(normalizedHingeAxis).normalized;

        // Compute world-space vector from pivot to hose center of mass at current angle
        Quaternion hingeRot = Quaternion.AngleAxis(currentAngle, normalizedHingeAxis);
        Vector3 localComRotated = baseLocalRotation * (hingeRot * localCenterOfMass);
        Vector3 worldComOffset = parentTr != null
            ? parentTr.TransformVector(localComRotated)
            : transform.TransformVector(localComRotated);

        // 1. Real world gravity torque around the hinge axis (N*m)
        Vector3 gravityAccel = Physics.gravity * gravityScale;
        float gravityTorque = hoseMass * Vector3.Dot(Vector3.Cross(worldComOffset, gravityAccel), worldAxis);

        // 2. Inertial sway torque from VR hand/cylinder linear acceleration
        float inertiaTorque = 0f;
        Vector3 worldPos = transform.position;
        if (motionHistoryInitialized)
        {
            Vector3 worldVel = (worldPos - prevWorldPosition) / dt;
            Vector3 linearAccel = Vector3.ClampMagnitude((worldVel - prevWorldVelocity) / dt, 22f);
            inertiaTorque = hoseMass * handInertiaScale *
                Vector3.Dot(Vector3.Cross(worldComOffset, -linearAccel), worldAxis);
            prevWorldVelocity = worldVel;
        }
        else
        {
            prevWorldVelocity = Vector3.zero;
            motionHistoryInitialized = true;
        }
        prevWorldPosition = worldPos;

        // Convert physical N*m torque to angular acceleration in deg/s^2
        float safeInertia = Mathf.Max(0.001f, momentOfInertia);
        float externalAngularAccelDeg = ((gravityTorque + inertiaTorque) / safeInertia) * Mathf.Rad2Deg;

        float totalAngularAccelDeg;
        if (isPressurized)
        {
            // Target aiming angle scales slightly with remaining tank pressure
            float targetAngle = Mathf.Lerp(lowPressureLiftAngle, fullPressureLiftAngle, currentPressureFactor);

            // High-pressure spray recoil flutter
            float n = (Mathf.PerlinNoise(Time.time * pressureRecoilFrequency, recoilNoiseSeed) - 0.5f) * 2f;
            targetAngle += n * pressureRecoilDegrees * Mathf.Lerp(0.35f, 1f, currentPressureFactor);

            float springAccel = (targetAngle - currentAngle) * liftSpringStiffness;
            float damperAccel = -angularVelocity * liftDamping;

            // Internal pressure always overcomes gravity regardless of cylinder tilt
            float clampedExternal = Mathf.Clamp(externalAngularAccelDeg * 0.20f, -120f, 120f);
            totalAngularAccelDeg = springAccel + damperAccel + clampedExternal;
        }
        else
        {
            // Passive physics fall: full real gravity + hand inertia + gentle rubber hose memory
            float rubberReturnAccel = (restAngle - currentAngle) * passiveRubberReturnStiffness;
            float damperAccel = -angularVelocity * passiveDamping;
            totalAngularAccelDeg = externalAngularAccelDeg + rubberReturnAccel + damperAccel;
        }

        // Semi-implicit Euler integration (stable & crisp for angular spring-pendulum)
        angularVelocity += totalAngularAccelDeg * dt;
        angularVelocity = Mathf.Clamp(angularVelocity, -1400f, 1400f);
        currentAngle += angularVelocity * dt;

        // Physical lower limit: cylinder holder clip with damped elastic bounce
        if (currentAngle <= restAngle)
        {
            currentAngle = restAngle;
            if (angularVelocity < -minBounceImpactSpeed)
            {
                angularVelocity = -angularVelocity * clipBounceRestitution;
            }
            else if (angularVelocity < 0f)
            {
                angularVelocity = 0f;
            }
        }
        // Physical upper limit: max hose bend stop
        else if (currentAngle >= maxAngle)
        {
            currentAngle = maxAngle;
            if (angularVelocity > minBounceImpactSpeed)
            {
                angularVelocity = -angularVelocity * (clipBounceRestitution * 0.5f);
            }
            else if (angularVelocity > 0f)
            {
                angularVelocity = 0f;
            }
        }

        ApplyRotation();
    }

    private void ApplyRotation()
    {
        transform.localRotation = baseLocalRotation * Quaternion.AngleAxis(currentAngle, normalizedHingeAxis);
    }
}
