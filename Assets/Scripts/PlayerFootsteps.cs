using UnityEngine;

/// <summary>
/// Footstep sounds for PC walking. One soft step is played every stride while the player moves
/// (faster steps when running). The steps are short filtered-noise bursts generated at runtime.
/// </summary>
[RequireComponent(typeof(PCPlayerLocomotion))]
[DisallowMultipleComponent]
public class PlayerFootsteps : MonoBehaviour
{
    [Tooltip("Distance walked between two steps (m).")]
    [SerializeField]
    private float strideMeters = 0.8f;

    [SerializeField, Range(0f, 1f)]
    private float volume = 0.35f;

    private PCPlayerLocomotion locomotion;
    private AudioSource source;
    private AudioClip[] clips;
    private float distanceAccumulator;
    private int lastIndex = -1;

    private void Awake()
    {
        locomotion = GetComponent<PCPlayerLocomotion>();
        source = gameObject.AddComponent<AudioSource>();
        source.spatialBlend = 0f;
        source.playOnAwake = false;

        clips = new AudioClip[4];
        for (int i = 0; i < clips.Length; i++)
        {
            clips[i] = CreateStep(i);
        }
    }

    private void Update()
    {
        float speed = locomotion.CurrentSpeed;
        if (speed < 0.3f)
        {
            distanceAccumulator = strideMeters * 0.6f;
            return;
        }

        distanceAccumulator += speed * Time.deltaTime;
        float stride = locomotion.IsRunning ? strideMeters * 1.15f : strideMeters;
        if (distanceAccumulator < stride)
        {
            return;
        }

        distanceAccumulator = 0f;
        int index;
        do
        {
            index = Random.Range(0, clips.Length);
        }
        while (index == lastIndex);

        lastIndex = index;
        source.pitch = Random.Range(0.9f, 1.1f);
        source.PlayOneShot(clips[index], locomotion.IsRunning ? volume * 1.3f : volume);
    }

    private static AudioClip CreateStep(int seed)
    {
        const int rate = 22050;
        int samples = (int)(rate * 0.16f);
        var data = new float[samples];
        var rng = new System.Random(1234 + seed * 77);
        float low = 0f;
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)rate;
            float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
            low += (noise - low) * 0.18f; // low-pass: dull thud instead of hiss
            float envelope = Mathf.Exp(-t * 32f) * Mathf.Clamp01(t * 500f);
            float thump = Mathf.Sin(2f * Mathf.PI * (70f + seed * 8f) * t) * Mathf.Exp(-t * 40f);
            data[i] = (low * 1.6f + thump * 0.7f) * envelope;
        }

        AudioClip clip = AudioClip.Create("Step" + seed, samples, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
