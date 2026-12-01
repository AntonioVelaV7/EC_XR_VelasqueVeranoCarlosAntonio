using UnityEngine;
using UnityEngine.InputSystem;
using XRInputDevice = UnityEngine.XR.InputDevice;
using XRInputDevices = UnityEngine.XR.InputDevices;
using XRCommonUsages = UnityEngine.XR.CommonUsages;
using XRNode = UnityEngine.XR.XRNode;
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
    [Tooltip("Spoken Spanish phrases that command the survivors to follow the player.")]
    [SerializeField]
    private string[] voiceKeywords = new string[]
    {
        "síganme",
        "vamos"
    };

    [Tooltip("Spoken Spanish phrases that tell the survivors to stop following and wait.")]
    [SerializeField]
    private string[] waitKeywords = new string[]
    {
        "esperen",
        "quieto"
    };

    [Tooltip("Optional extra follow phrases added to the recognizer (leave empty to restrict strictly to voiceKeywords + waitKeywords).")]
    [SerializeField]
    private string[] extraFollowKeywords = new string[0];

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    [Tooltip("Minimum recognizer confidence. Low works reliably across Spanish regional accents (e.g. es-PE on es-ES recognizer) with ambient alarm audio.")]
    [SerializeField]
    private ConfidenceLevel minimumConfidence = ConfidenceLevel.Low;
#endif

    [Tooltip("Minimum spoken phrase duration in seconds to ignore brief clicks or smoke-alarm beeps.")]
    [Range(0f, 0.8f)]
    [SerializeField]
    private float minPhraseDurationSeconds = 0.22f;

    [Tooltip("Keyboard backup key to tell the survivors to wait (PC testing).")]
    [SerializeField]
    private Key waitBackupKey = Key.P;

    [Tooltip("If true, allows pressing Key.V on keyboard in Editor/PC as a backup test trigger when testing without a microphone.")]
    [SerializeField]
    private bool enableKeyboardBackupKey = true;

    [Tooltip("Keyboard backup key to simulate saying '¡Síganme!' during PC testing.")]
    [SerializeField]
    private Key backupTestKey = Key.V;

    [Header("Meta Quest / VR Controller Support")]
    [Tooltip("If true, pressing A (Right Touch Controller) or X (Left Touch Controller) on Meta Quest triggers the '¡Vamos! / ¡Síganme!' call command, supporting both PCVR Link and standalone Quest APK builds.")]
    [SerializeField]
    private bool enableVRControllerButton = true;

    [Tooltip("If true, sends a subtle haptic vibration pulse to the Meta Quest controller when calling survivors.")]
    [SerializeField]
    private bool enableControllerHaptics = true;

    [Header("Runtime Status (Read Only)")]
    [SerializeField]
    private bool isMicrophoneListening = false;

    [SerializeField]
    private string lastRecognizedPhrase = "";

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    private KeywordRecognizer keywordRecognizer;
#endif

    private InputAction vrCallCommandAction;
    private bool wasRightPrimaryPressed = false;
    private bool wasLeftPrimaryPressed = false;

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
        EnsureVRControllerAction();
    }

    private void Start()
    {
        if (Application.isPlaying)
        {
            StartVoiceListener();
            EnableVRControllerAction();
        }
    }

    private void OnEnable()
    {
        EnsureReferences();
        if (Application.isPlaying)
        {
            StartVoiceListener();
            EnableVRControllerAction();
        }
    }

    private void OnDisable()
    {
        StopVoiceListener();
        DisableVRControllerAction();
    }

    private void OnDestroy()
    {
        DisposeVoiceListener();
        DisposeVRControllerAction();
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

        if (enableVRControllerButton)
        {
            PollVRControllerCallButton();
        }

        if (enableKeyboardBackupKey && Keyboard.current != null)
        {
            if (Keyboard.current[backupTestKey].wasPressedThisFrame)
            {
                ProcessVoiceCommand("síganme (tecla V)");
            }
            else if (Keyboard.current[waitBackupKey].wasPressedThisFrame)
            {
                ProcessVoiceCommand("esperen (tecla P)");
            }
        }
    }

    private void EnsureVRControllerAction()
    {
        if (vrCallCommandAction != null)
        {
            return;
        }

        vrCallCommandAction = new InputAction("CallSurvivorsQuestButton", InputActionType.Button);
        // Maps to 'A' button on Meta Quest Right Touch Controller and 'X' button on Left Touch Controller
        vrCallCommandAction.AddBinding("<XRController>{RightHand}/primaryButton");
        vrCallCommandAction.AddBinding("<XRController>{LeftHand}/primaryButton");
    }

    private void EnableVRControllerAction()
    {
        EnsureVRControllerAction();
        if (vrCallCommandAction != null && !vrCallCommandAction.enabled)
        {
            vrCallCommandAction.Enable();
        }
    }

    private void DisableVRControllerAction()
    {
        if (vrCallCommandAction != null && vrCallCommandAction.enabled)
        {
            vrCallCommandAction.Disable();
        }
        wasRightPrimaryPressed = false;
        wasLeftPrimaryPressed = false;
    }

    private void DisposeVRControllerAction()
    {
        if (vrCallCommandAction != null)
        {
            if (vrCallCommandAction.enabled)
            {
                vrCallCommandAction.Disable();
            }
            vrCallCommandAction.Dispose();
            vrCallCommandAction = null;
        }
    }

    private void PollVRControllerCallButton()
    {
        // 1. Check Unity XR InputDevices subsystem directly (works natively on Standalone Meta Quest Android APK & PCVR Link)
        XRInputDevice rightDevice = XRInputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        bool rightPressedNow = rightDevice.isValid &&
                              rightDevice.TryGetFeatureValue(XRCommonUsages.primaryButton, out bool rVal) &&
                              rVal;

        XRInputDevice leftDevice = XRInputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        bool leftPressedNow = leftDevice.isValid &&
                             leftDevice.TryGetFeatureValue(XRCommonUsages.primaryButton, out bool lVal) &&
                             lVal;

        bool rightJustPressed = rightPressedNow && !wasRightPrimaryPressed;
        bool leftJustPressed = leftPressedNow && !wasLeftPrimaryPressed;

        wasRightPrimaryPressed = rightPressedNow;
        wasLeftPrimaryPressed = leftPressedNow;

        if (rightJustPressed)
        {
            bool ok = ProcessVoiceCommand("síganme (Botón A - Meta Quest)");
            SendQuestControllerHaptics(ok, XRNode.RightHand);
            return;
        }

        if (leftJustPressed)
        {
            bool ok = ProcessVoiceCommand("síganme (Botón X - Meta Quest)");
            SendQuestControllerHaptics(ok, XRNode.LeftHand);
            return;
        }

        // 2. Fallback via Unity InputSystem XRController binding (covers OpenXR profiles & XR Device Simulator)
        if (vrCallCommandAction != null && vrCallCommandAction.WasPressedThisFrame())
        {
            bool ok = ProcessVoiceCommand("síganme (Botón A/X - VR)");
            SendQuestControllerHaptics(ok, null);
        }
    }

    private void SendQuestControllerHaptics(bool success, XRNode? targetHand)
    {
        if (!enableControllerHaptics || !Application.isPlaying)
        {
            return;
        }

        float amplitude = success ? 0.42f : 0.22f;
        float duration = success ? 0.14f : 0.08f;

        if (!targetHand.HasValue || targetHand.Value == XRNode.RightHand)
        {
            XRInputDevice rightDevice = XRInputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (rightDevice.isValid)
            {
                rightDevice.SendHapticImpulse(0u, amplitude, duration);
            }
        }

        if (!targetHand.HasValue || targetHand.Value == XRNode.LeftHand)
        {
            XRInputDevice leftDevice = XRInputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (leftDevice.isValid)
            {
                leftDevice.SendHapticImpulse(0u, amplitude, duration);
            }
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
            voiceKeywords = new string[] { "síganme", "vamos" };
        }

        string[] activeKeywords = BuildKeywordList();
        if (keywordRecognizer == null)
        {
            try
            {
                keywordRecognizer = new KeywordRecognizer(activeKeywords, minimumConfidence);
                keywordRecognizer.OnPhraseRecognized += OnPhraseRecognized;
                PhraseRecognitionSystem.OnError += OnSpeechSystemError;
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
                Debug.Log(string.Format("[NPCVoiceCommandListener] Sistema de voz activo ({0}). Escuchando: [{1}].", minimumConfidence, string.Join(", ", activeKeywords)));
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
        PhraseRecognitionSystem.OnError -= OnSpeechSystemError;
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
    private void OnSpeechSystemError(SpeechError errorCode)
    {
        Debug.LogWarning("[NPCVoiceCommandListener] Error del subsistema de voz Windows: " + errorCode);
    }

    private void OnPhraseRecognized(PhraseRecognizedEventArgs args)
    {
        double durationSec = args.phraseDuration.TotalSeconds;
        Debug.Log(string.Format("[NPCVoiceCommandListener] Micrófono detectó: \"{0}\" (confianza={1}, duración={2:F2}s)",
            args.text, args.confidence, durationSec));

        if (args.confidence == ConfidenceLevel.Rejected || durationSec < minPhraseDurationSeconds)
        {
            return;
        }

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

        string feedbackMessage;
        bool isSuccess;
        if (IsWaitPhrase(phrase))
        {
            npcGroupManager.TryCommandWaitByVoice(out feedbackMessage, out isSuccess);
        }
        else
        {
            Vector3 playerPos = playerCamera != null ? playerCamera.transform.position : transform.position;
            npcGroupManager.TryCommandFollowByVoice(playerPos, out feedbackMessage, out isSuccess);
        }

        if (playerHud != null && !string.IsNullOrEmpty(feedbackMessage))
        {
            playerHud.ShowHudNotification(feedbackMessage, isSuccess);
        }

        PlayFeedbackTone(isSuccess);
        Debug.Log(string.Format("[NPCVoiceCommandListener] Comando recibido: \"{0}\" -> {1}", phrase, feedbackMessage));
        return isSuccess;
    }

    /// <summary>True when the phrase is one of the "wait here" commands.</summary>
    private bool IsWaitPhrase(string phrase)
    {
        if (string.IsNullOrEmpty(phrase) || waitKeywords == null)
        {
            return false;
        }

        string lower = phrase.ToLowerInvariant();
        for (int i = 0; i < waitKeywords.Length; i++)
        {
            if (!string.IsNullOrEmpty(waitKeywords[i]) && lower.Contains(waitKeywords[i].ToLowerInvariant()))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Follow phrases + extra variants + wait phrases, without duplicates.</summary>
    private string[] BuildKeywordList()
    {
        var list = new System.Collections.Generic.List<string>(16);
        AddUnique(list, voiceKeywords);
        AddUnique(list, extraFollowKeywords);
        AddUnique(list, waitKeywords);
        return list.ToArray();
    }

    private static void AddUnique(System.Collections.Generic.List<string> list, string[] source)
    {
        if (source == null)
        {
            return;
        }

        for (int i = 0; i < source.Length; i++)
        {
            string word = source[i];
            if (!string.IsNullOrWhiteSpace(word) && !list.Contains(word))
            {
                list.Add(word);
            }
        }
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
