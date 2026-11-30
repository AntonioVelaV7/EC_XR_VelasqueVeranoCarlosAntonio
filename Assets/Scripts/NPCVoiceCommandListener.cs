using UnityEngine;
using UnityEngine.InputSystem;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using UnityEngine.Windows.Speech;
#endif

/// <summary>
/// Always-active offline Spanish voice command listener ("Vamos", "Síganme") that commands
/// the meeting room survivors to follow the player in single-file formation once all office
/// fires have been extinguished and the player approaches the meeting room.
/// </summary>
[DisallowMultipleComponent]
public class NPCVoiceCommandListener : MonoBehaviour
{
    [Header("References")]
    [Tooltip("Coordinator managing the group of evacuation NPCs. Auto-detected if empty.")]
    [SerializeField]
    private EvacuationNPCGroupManager npcGroupManager;

    [Tooltip("Player HUD controller used to check Intro/GameOver/Victory state and display voice feedback.")]
    [SerializeField]
    private PlayerSmokeHealthHUD playerHud;

    [Tooltip("Player VR camera used to measure proximity to the meeting room survivors.")]
    [SerializeField]
    private Camera playerCamera;

    [Header("Voice Recognition Settings")]
    [Tooltip("Spoken Spanish phrases recognized by the microphone.")]
    [SerializeField]
    private string[] voiceKeywords = new string[]
    {
        "vamos",
        "siganme",
        "síganme",
        "vamos todos",
        "siganme todos",
        "síganme todos",
        "vengan"
    };

    [Tooltip("If true, allows pressing Key.V on keyboard in Editor/PC as a backup test trigger when testing without a microphone.")]
    [SerializeField]
    private bool enableKeyboardBackupKey = true;

    [Tooltip("Keyboard backup key to simulate saying '¡Síganme!' during PC testing.")]
    [SerializeField]
    private Key backupTestKey = Key.V;

    [Header("Runtime Status (Read Only)")]
    [SerializeField]
    private bool isMicrophoneListening = false;

    [SerializeField]
    private string lastRecognizedPhrase = "";

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private KeywordRecognizer keywordRecognizer;
#endif

    private AudioSource feedbackAudioSource;
    private AudioClip successChimeClip;
    private AudioClip warningBeepClip;
    private float lastCommandTime = -10f;

    public bool IsMicrophoneListening => isMicrophoneListening;
    public string LastRecognizedPhrase => lastRecognizedPhrase;

    private void Awake()
    {
        EnsureReferences();
        SetupProceduralFeedbackAudio();
    }

    private void Start()
    {
        if (Application.isPlaying)
        {
            StartVoiceListener();
        }
    }

    private void OnEnable()
    {
        EnsureReferences();
        if (Application.isPlaying)
        {
            StartVoiceListener();
        }
    }

    private void OnDisable()
    {
        StopVoiceListener();
    }

    private void OnDestroy()
    {
        DisposeVoiceListener();
    }

    private void Update()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        EnsureReferences();

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        // Keep the voice recognizer continuously active even if Editor window focus briefly changed
        if (keywordRecognizer != null && !keywordRecognizer.IsRunning && PhraseRecognitionSystem.isSupported)
        {
            try
            {
                keywordRecognizer.Start();
            }
            catch
            {
                // Ignore transient speech subsystem busy state
            }
        }
        isMicrophoneListening = keywordRecognizer != null && keywordRecognizer.IsRunning;
#endif

        if (enableKeyboardBackupKey && Keyboard.current != null && Keyboard.current[backupTestKey].wasPressedThisFrame)
        {
            ProcessVoiceCommand("síganme (tecla V)");
        }
    }

    private void StartVoiceListener()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (!PhraseRecognitionSystem.isSupported)
        {
            Debug.LogWarning("[NPCVoiceCommandListener] El reconocimiento de voz de Windows no está soportado en este dispositivo.");
            isMicrophoneListening = false;
            return;
        }

        if (voiceKeywords == null || voiceKeywords.Length == 0)
        {
            voiceKeywords = new string[] { "vamos", "siganme", "síganme" };
        }

        if (keywordRecognizer == null)
        {
            try
            {
                keywordRecognizer = new KeywordRecognizer(voiceKeywords, ConfidenceLevel.Low);
                keywordRecognizer.OnPhraseRecognized += OnPhraseRecognized;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[NPCVoiceCommandListener] No se pudo inicializar KeywordRecognizer: " + ex.Message);
                isMicrophoneListening = false;
                return;
            }
        }

        if (!keywordRecognizer.IsRunning)
        {
            try
            {
                keywordRecognizer.Start();
                isMicrophoneListening = true;
                Debug.Log("[NPCVoiceCommandListener] Sistema de voz activo permanentemente. Escuchando: \"Vamos\" / \"Síganme\".");
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[NPCVoiceCommandListener] Error al iniciar escucha de voz: " + ex.Message);
                isMicrophoneListening = false;
            }
        }
#endif
    }

    private void StopVoiceListener()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (keywordRecognizer != null && keywordRecognizer.IsRunning)
        {
            keywordRecognizer.Stop();
        }
#endif
        isMicrophoneListening = false;
    }

    private void DisposeVoiceListener()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (keywordRecognizer != null)
        {
            keywordRecognizer.OnPhraseRecognized -= OnPhraseRecognized;
            if (keywordRecognizer.IsRunning)
            {
                keywordRecognizer.Stop();
            }
            keywordRecognizer.Dispose();
            keywordRecognizer = null;
        }
#endif
        isMicrophoneListening = false;
    }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private void OnPhraseRecognized(PhraseRecognizedEventArgs args)
    {
        ProcessVoiceCommand(args.text);
    }
#endif

    /// <summary>
    /// Processes a recognized voice command ("Vamos" or "Síganme") and evaluates fire + proximity rules.
    /// </summary>
    [ContextMenu("Simular Voz: ¡Síganme!")]
    public void SimulateVoiceCommandSiganme()
    {
        ProcessVoiceCommand("síganme");
    }

    public bool ProcessVoiceCommand(string phrase)
    {
        EnsureReferences();

        if (playerHud != null && (playerHud.IsIntroActive || playerHud.IsGameOver || playerHud.IsVictory))
        {
            return false;
        }

        if (Time.unscaledTime - lastCommandTime < 0.45f)
        {
            return false;
        }
        lastCommandTime = Time.unscaledTime;
        lastRecognizedPhrase = phrase;

        if (npcGroupManager == null)
        {
            return false;
        }

        Vector3 playerPos = playerCamera != null ? playerCamera.transform.position : transform.position;
        npcGroupManager.TryCommandFollowByVoice(playerPos, out string feedbackMessage, out bool isSuccess);

        if (playerHud != null && !string.IsNullOrEmpty(feedbackMessage))
        {
            playerHud.ShowHudNotification(feedbackMessage, isSuccess);
        }

        PlayFeedbackTone(isSuccess);
        Debug.Log(string.Format("[NPCVoiceCommandListener] Comando recibido: \"{0}\" -> {1}", phrase, feedbackMessage));
        return isSuccess;
    }

    private void SetupProceduralFeedbackAudio()
    {
        feedbackAudioSource = GetComponent<AudioSource>();
        if (feedbackAudioSource == null)
        {
            feedbackAudioSource = gameObject.AddComponent<AudioSource>();
        }

        feedbackAudioSource.playOnAwake = false;
        feedbackAudioSource.loop = false;
        feedbackAudioSource.spatialBlend = 0f;
        feedbackAudioSource.volume = 0.45f;

        int sampleRate = 22050;

        if (successChimeClip == null)
        {
            int count = Mathf.RoundToInt(sampleRate * 0.28f);
            float[] samples = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / sampleRate;
                float freq = t < 0.12f ? 587.33f : 880.0f; // D5 -> A5 ascending confirmation
                float localT = t < 0.12f ? t : (t - 0.12f);
                float env = Mathf.Exp(-localT * 16f);
                samples[i] = Mathf.Sin(2f * Mathf.PI * freq * t) * env * 0.6f;
            }
            successChimeClip = AudioClip.Create("VoiceConfirmChime", count, 1, sampleRate, false);
            successChimeClip.SetData(samples, 0);
        }

        if (warningBeepClip == null)
        {
            int count = Mathf.RoundToInt(sampleRate * 0.22f);
            float[] samples = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / sampleRate;
                float env = Mathf.Exp(-t * 14f);
                samples[i] = Mathf.Sin(2f * Mathf.PI * 310f * t) * env * 0.5f;
            }
            warningBeepClip = AudioClip.Create("VoiceWarningBeep", count, 1, sampleRate, false);
            warningBeepClip.SetData(samples, 0);
        }
    }

    private void PlayFeedbackTone(bool success)
    {
        if (!Application.isPlaying || feedbackAudioSource == null)
        {
            return;
        }

        AudioClip clip = success ? successChimeClip : warningBeepClip;
        if (clip != null)
        {
            feedbackAudioSource.PlayOneShot(clip, 0.50f);
        }
    }

    private void EnsureReferences()
    {
        if (npcGroupManager == null)
        {
            npcGroupManager = GetComponent<EvacuationNPCGroupManager>();
            if (npcGroupManager == null)
            {
                npcGroupManager = Object.FindAnyObjectByType<EvacuationNPCGroupManager>();
            }
        }

        if (playerHud == null)
        {
            playerHud = Object.FindAnyObjectByType<PlayerSmokeHealthHUD>();
        }

        if (playerCamera == null)
        {
            playerCamera = Camera.main;
        }
    }
}
