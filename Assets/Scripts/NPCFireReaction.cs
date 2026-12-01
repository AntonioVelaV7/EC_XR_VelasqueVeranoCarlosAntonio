using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Makes an evacuation NPC react to danger: it gets scared and backs away when flames get close,
/// coughs when it is standing inside the smoke-filled office, and hurries when it is following the player
/// near the fire. Works on top of <see cref="EvacuationNPCController"/> (pose + speed) and the NavMesh.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EvacuationNPCController))]
public class NPCFireReaction : MonoBehaviour
{
    [Header("Fear")]
    [Tooltip("Distance (m) at which a waiting NPC becomes scared of a burning fire.")]
    [SerializeField]
    private float fearRadius = 5.5f;

    [Tooltip("Distance (m) at which a waiting NPC backs away from the fire.")]
    [SerializeField]
    private float fleeRadius = 3.2f;

    [Tooltip("How far (m) the NPC retreats from the fire.")]
    [SerializeField]
    private float fleeDistance = 3.5f;

    [Tooltip("Seconds between retreat attempts.")]
    [SerializeField]
    private float fleeCooldown = 3f;

    [Header("Smoke")]
    [Tooltip("Smoke intensity (0..1) above which an NPC inside the smoke zone coughs.")]
    [SerializeField, Range(0f, 1f)]
    private float coughSmokeThreshold = 0.15f;

    [Header("Moving Near Danger")]
    [Tooltip("Distance (m) to a fire at which a walking NPC hurries.")]
    [SerializeField]
    private float hurryRadius = 3f;

    [Tooltip("Walking speed multiplier while hurrying.")]
    [SerializeField]
    private float hurryMultiplier = 1.3f;

    [Header("Warnings")]
    [Tooltip("Show an on-screen warning when flames get close to the survivors.")]
    [SerializeField]
    private bool showWarning = true;

    private const float CheckInterval = 0.2f;

    private EvacuationNPCController controller;
    private PlayerSmokeHealthHUD hud;
    private BoxCollider smokeZone;
    private bool smokeZoneSearched;
    private float nextCheck;
    private float nextFleeTime;
    private float nextWarningTime;
    private AudioSource voiceSource;
    private float nextCoughSound;
    private float voicePitch;

    private void Awake()
    {
        controller = GetComponent<EvacuationNPCController>();
        if (GetComponent<NPCSpeechBubble>() == null)
        {
            gameObject.AddComponent<NPCSpeechBubble>();
        }

        nextCheck = Random.Range(0f, CheckInterval);
        voicePitch = Random.Range(1.1f, 1.4f);
    }

    private void OnDisable()
    {
        if (controller != null)
        {
            controller.SetReaction(EvacuationNPCController.ReactionPose.None);
            controller.ExternalSpeedMultiplier = 1f;
        }
    }

    private void Update()
    {
        if (Time.time < nextCheck || controller == null)
        {
            return;
        }

        nextCheck = Time.time + CheckInterval;
        Evaluate();
    }

    private void Evaluate()
    {
        if (controller.CurrentState == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
        {
            controller.SetReaction(EvacuationNPCController.ReactionPose.None);
            controller.ExternalSpeedMultiplier = 1f;
            return;
        }

        Vector3 position = transform.position;
        float nearestDistance = float.MaxValue;
        ExtinguishableFire nearestFire = null;

        var fires = ExtinguishableFire.RegisteredFires;
        for (int i = 0; i < fires.Count; i++)
        {
            ExtinguishableFire fire = fires[i];
            if (fire == null || fire.IsExtinguished || !fire.isActiveAndEnabled || fire.GrowthFactor < 0.35f)
            {
                continue;
            }

            float distance = Vector3.Distance(position, fire.transform.position);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestFire = fire;
            }
        }

        // Following the player or already walking somewhere: never override that order with a retreat.
        bool walking = controller.HasActiveGoal;
        bool firesNear = nearestFire != null;

        if (walking)
        {
            // Walking survivors keep their stride but hurry when flames are close.
            controller.SetReaction(EvacuationNPCController.ReactionPose.None);
            controller.ExternalSpeedMultiplier = firesNear && nearestDistance < hurryRadius ? hurryMultiplier : 1f;
            return;
        }

        controller.ExternalSpeedMultiplier = 1f;

        if (firesNear && nearestDistance < fearRadius)
        {
            controller.SetReaction(EvacuationNPCController.ReactionPose.Scared);
            WarnPlayer();

            if (nearestDistance < fleeRadius && Time.time >= nextFleeTime)
            {
                nextFleeTime = Time.time + fleeCooldown;
                RetreatFrom(nearestFire.transform.position);
            }

            return;
        }

        bool coughing = IsBreathingSmoke();
        controller.SetReaction(coughing ? EvacuationNPCController.ReactionPose.Cough : EvacuationNPCController.ReactionPose.None);
        if (coughing)
        {
            PlayCoughSound();
        }
    }

    private void PlayCoughSound()
    {
        if (Time.time < nextCoughSound || hud == null || hud.CoughClip == null)
        {
            return;
        }

        nextCoughSound = Time.time + Random.Range(5f, 9f);

        if (voiceSource == null)
        {
            voiceSource = gameObject.AddComponent<AudioSource>();
            voiceSource.spatialBlend = 1f;
            voiceSource.minDistance = 1.5f;
            voiceSource.maxDistance = 14f;
            voiceSource.rolloffMode = AudioRolloffMode.Linear;
            voiceSource.playOnAwake = false;
        }

        voiceSource.pitch = voicePitch;
        voiceSource.PlayOneShot(hud.CoughClip, 0.6f);
    }

    private bool IsBreathingSmoke()
    {
        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (hud == null || hud.CurrentSmokeIntensity < coughSmokeThreshold)
        {
            return false;
        }

        if (!smokeZoneSearched)
        {
            smokeZoneSearched = true;
            GameObject zone = GameObject.Find("OfficeSmokeZone");
            smokeZone = zone != null ? zone.GetComponent<BoxCollider>() : null;
        }

        return smokeZone != null && smokeZone.bounds.Contains(transform.position);
    }

    private void RetreatFrom(Vector3 firePosition)
    {
        Vector3 away = transform.position - firePosition;
        away.y = 0f;
        if (away.sqrMagnitude < 0.01f)
        {
            away = -transform.forward;
        }

        Vector3 desired = transform.position + away.normalized * fleeDistance;
        if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 2.5f, NavMesh.AllAreas))
        {
            desired = hit.position;
        }

        // Only retreat if the new spot is actually farther from the fire than where we stand.
        if (Vector3.Distance(desired, firePosition) > Vector3.Distance(transform.position, firePosition))
        {
            controller.MoveToDestination(desired);
        }
    }

    private void WarnPlayer()
    {
        if (!showWarning || Time.time < nextWarningTime)
        {
            return;
        }

        nextWarningTime = Time.time + 20f;

        if (hud == null)
        {
            hud = FindFirstObjectByType<PlayerSmokeHealthHUD>();
        }

        if (hud != null)
        {
            hud.ShowHudNotification("¡LAS LLAMAS SE ACERCAN A LOS SUPERVIVIENTES!", false, 2.6f);
        }
    }
}
