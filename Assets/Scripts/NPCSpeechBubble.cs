using UnityEngine;

/// <summary>
/// Short floating text above a survivor that tells the player how it feels
/// ("¡Fuego!", "*cof cof*", "¡Voy con usted!", "¡Gracias!"). Built at runtime from the NPC state.
/// Only visible when the player is close enough to read it.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EvacuationNPCController))]
public class NPCSpeechBubble : MonoBehaviour
{
    [SerializeField]
    private float heightAboveHead = 2.15f;

    [SerializeField]
    private float visibleSeconds = 3.2f;

    [SerializeField]
    private float maxViewDistance = 12f;

    private EvacuationNPCController controller;
    private TextMesh text;
    private Transform bubble;
    private Camera cam;
    private float hideAt;
    private string lastKey = string.Empty;
    private float nextLineTime;

    private void Awake()
    {
        controller = GetComponent<EvacuationNPCController>();

        var go = new GameObject("SpeechBubble");
        bubble = go.transform;
        bubble.SetParent(transform, false);
        bubble.localPosition = new Vector3(0f, heightAboveHead, 0f);

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text = go.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 64;
        text.characterSize = 0.04f;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = new Color(1f, 0.95f, 0.7f, 1f);
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        go.SetActive(false);
    }

    private void OnDestroy()
    {
        if (bubble != null)
        {
            Destroy(bubble.gameObject);
        }
    }

    private void Update()
    {
        if (cam == null)
        {
            cam = Camera.main;
            if (cam == null)
            {
                return;
            }
        }

        string key;
        string line = Choose(out key);
        if (key != lastKey)
        {
            lastKey = key;
            if (line.Length > 0 && Time.time >= nextLineTime)
            {
                text.text = line;
                bubble.gameObject.SetActive(true);
                hideAt = Time.time + visibleSeconds;
                nextLineTime = Time.time + 2f;
            }
        }

        if (!bubble.gameObject.activeSelf)
        {
            return;
        }

        float distance = Vector3.Distance(cam.transform.position, transform.position);
        if (Time.time > hideAt || distance > maxViewDistance)
        {
            bubble.gameObject.SetActive(false);
            return;
        }

        // Face the player, keep upright.
        Vector3 away = bubble.position - cam.transform.position;
        away.y = 0f;
        if (away.sqrMagnitude > 0.001f)
        {
            bubble.rotation = Quaternion.LookRotation(away);
        }
    }

    private string Choose(out string key)
    {
        if (controller.CurrentState == EvacuationNPCController.NPCMovementState.ReachedSafeZone)
        {
            key = "safe";
            return "¡Gracias!";
        }

        switch (controller.CurrentReaction)
        {
            case EvacuationNPCController.ReactionPose.Scared:
                key = "scared";
                return "¡Fuego!";
            case EvacuationNPCController.ReactionPose.Cough:
                key = "cough";
                return "*cof cof*";
        }

        if (controller.CurrentState == EvacuationNPCController.NPCMovementState.FollowingPlayer)
        {
            key = "follow";
            return "¡Voy con usted!";
        }

        key = "idle";
        return string.Empty;
    }
}
