using System;
using Quadradinho.Economy;
using UnityEngine;

namespace Quadradinho.Vehicles
{
    /// <summary>
    /// Synthesizes and drives continuous Toyota Hiace H200 driving audio (engine RPM/throttle/grade loop,
    /// dual-tone candongueiro horn, sliding door open/close SFX, and 300 Kz fare chime) with zero external
    /// audio asset dependencies, full Mute/Unmute support, and safe isolation for AI rivals and garage showcase.
    /// </summary>
    public sealed class HiaceAudioController : MonoBehaviour
    {
        public const string MutePlayerPrefsKey = "quadradinho_audio_muted";
        private const int SampleRate = 22050;

        [Header("Dependencies")]
        [SerializeField]
        private HiaceWheelController wheelController;

        [SerializeField]
        private HiaceInputReader inputReader;

        [SerializeField]
        private HiaceFuelSystem fuelSystem;

        [SerializeField]
        private AIConductorBehavior conductorBehavior;

        [SerializeField]
        private AIDriverController aiDriver;

        [Header("Optional Custom Audio Clips")]
        [SerializeField]
        private AudioClip customEngineClip;

        [SerializeField]
        private AudioClip customHornClip;

        [SerializeField]
        private AudioClip customDoorSlideClip;

        [SerializeField]
        private AudioClip customFareChimeClip;

        [Header("Mix Levels")]
        [SerializeField, Range(0f, 1f)]
        private float engineIdleVolume = 0.20f;

        [SerializeField, Range(0f, 1f)]
        private float engineMaxVolume = 0.58f;

        [SerializeField, Range(0f, 1f)]
        private float hornVolume = 0.48f;

        [SerializeField, Range(0f, 1f)]
        private float doorSfxVolume = 0.45f;

        [SerializeField, Range(0f, 1f)]
        private float fareChimeVolume = 0.32f;

        [SerializeField]
        private bool playEngineLoop = true;

        private Rigidbody _rigidbody;
        private AudioSource _engineSource;
        private AudioSource _hornSource;
        private AudioSource _sfxSource;

        private AudioClip _engineClip;
        private AudioClip _hornClip;
        private AudioClip _doorSlideClip;
        private AudioClip _fareChimeClip;

        private bool _ownsEngineClip;
        private bool _ownsHornClip;
        private bool _ownsDoorClip;
        private bool _ownsFareClip;

        private bool _hornHeldInput;
        private float _hornTapRemaining;
        private float _smoothedPitch = 0.8f;
        private float _smoothedVolume;
        private float _lastDoorSfxTime = -10f;
        private float _lastFareSfxTime = -10f;
        private float _nextListenerCheckTime = -1f;
        private AudioListener _cachedListener;

        public bool IsInitialized { get; private set; }
        public bool IsMuted { get; private set; }
        public bool IsEnginePlaying => _engineSource != null && _engineSource.isPlaying;
        public bool IsHornActive => _hornHeldInput || _hornTapRemaining > 0f;
        public float CurrentEnginePitch => _smoothedPitch;
        public float CurrentEngineVolume => _smoothedVolume;
        public AudioClip EngineClip => _engineClip;
        public AudioClip HornClip => _hornClip;
        public AudioClip DoorSlideClip => _doorSlideClip;
        public AudioClip FareChimeClip => _fareChimeClip;

        public event Action<bool> OnMuteChanged;

        private void Awake()
        {
            ResolveDependencies();
            InitializeAudioSystem();
        }

        private void Start()
        {
            SyncEnginePlaybackState();
        }

        private void OnEnable()
        {
            SubscribeEvents(true);
            if (IsInitialized)
            {
                SyncEnginePlaybackState();
            }
        }

        private void OnDisable()
        {
            SubscribeEvents(false);
            StopContinuousSources();
        }

        private void OnDestroy()
        {
            SubscribeEvents(false);
            StopContinuousSources();

            if (_ownsEngineClip && _engineClip != null) Destroy(_engineClip);
            if (_ownsHornClip && _hornClip != null) Destroy(_hornClip);
            if (_ownsDoorClip && _doorSlideClip != null) Destroy(_doorSlideClip);
            if (_ownsFareClip && _fareChimeClip != null) Destroy(_fareChimeClip);

            _engineClip = null;
            _hornClip = null;
            _doorSlideClip = null;
            _fareChimeClip = null;
        }

        private void Update()
        {
            if (!IsInitialized)
            {
                return;
            }

            if (IsShowcaseKinematic() || !playEngineLoop)
            {
                StopContinuousSources();
                return;
            }

            bool isAi = IsAiVehicle();
            UpdateEngineMix(Time.deltaTime, isAi);

            if (!isAi)
            {
                UpdateHornPlayback(Time.deltaTime);
            }
        }

        public void Configure(
            HiaceWheelController wheel,
            HiaceInputReader reader,
            HiaceFuelSystem fuel,
            AIConductorBehavior conductor,
            AIDriverController ai = null)
        {
            SubscribeEvents(false);
            wheelController = wheel;
            inputReader = reader;
            fuelSystem = fuel;
            conductorBehavior = conductor;
            aiDriver = ai;

            if (!IsInitialized)
            {
                InitializeAudioSystem();
            }
            if (isActiveAndEnabled)
            {
                SubscribeEvents(true);
                SyncEnginePlaybackState();
            }
        }

        public void SetMuted(bool muted, bool persistPreference = true)
        {
            IsMuted = muted;
            if (persistPreference)
            {
                PlayerPrefs.SetInt(MutePlayerPrefsKey, muted ? 1 : 0);
                PlayerPrefs.Save();
            }

            ApplyMuteToSources();
            OnMuteChanged?.Invoke(IsMuted);
        }

        public bool ToggleMute()
        {
            SetMuted(!IsMuted);
            return IsMuted;
        }

        public void SetHornActive(bool active)
        {
            if (active && !_hornHeldInput)
            {
                _hornTapRemaining = Mathf.Max(_hornTapRemaining, 0.18f);
            }
            _hornHeldInput = active;
        }

        public void TriggerHornTap(float durationSeconds = 0.25f)
        {
            _hornTapRemaining = Mathf.Max(_hornTapRemaining, Mathf.Clamp(durationSeconds, 0.08f, 1.5f));
        }

        public void PlayDoorSlideSfx()
        {
            if (IsMuted || _sfxSource == null || _doorSlideClip == null || !HasActiveAudioListener())
            {
                return;
            }

            if (Time.unscaledTime - _lastDoorSfxTime < 0.12f)
            {
                return;
            }
            _lastDoorSfxTime = Time.unscaledTime;
            _sfxSource.PlayOneShot(_doorSlideClip, doorSfxVolume);
        }

        public void PlayFareChimeSfx()
        {
            if (IsMuted || _sfxSource == null || _fareChimeClip == null || !HasActiveAudioListener())
            {
                return;
            }

            if (Time.unscaledTime - _lastFareSfxTime < 0.08f)
            {
                return;
            }
            _lastFareSfxTime = Time.unscaledTime;
            _sfxSource.PlayOneShot(_fareChimeClip, fareChimeVolume);
        }

        private void ResolveDependencies()
        {
            _rigidbody = GetComponent<Rigidbody>();
            if (wheelController == null) wheelController = GetComponent<HiaceWheelController>();
            if (inputReader == null) inputReader = GetComponent<HiaceInputReader>();
            if (fuelSystem == null) fuelSystem = GetComponent<HiaceFuelSystem>();
            if (conductorBehavior == null) conductorBehavior = GetComponent<AIConductorBehavior>();
            if (aiDriver == null) aiDriver = GetComponent<AIDriverController>();
        }

        private void InitializeAudioSystem()
        {
            if (IsInitialized)
            {
                return;
            }

            IsMuted = PlayerPrefs.GetInt(MutePlayerPrefsKey, 0) == 1;

            _engineClip = customEngineClip != null ? customEngineClip : GenerateProceduralEngineClip();
            _ownsEngineClip = customEngineClip == null;

            _hornClip = customHornClip != null ? customHornClip : GenerateProceduralHornClip();
            _ownsHornClip = customHornClip == null;

            _doorSlideClip = customDoorSlideClip != null ? customDoorSlideClip : GenerateProceduralDoorSlideClip();
            _ownsDoorClip = customDoorSlideClip == null;

            _fareChimeClip = customFareChimeClip != null ? customFareChimeClip : GenerateProceduralFareChimeClip();
            _ownsFareClip = customFareChimeClip == null;

            _engineSource = CreateInternalAudioSource("HiaceAudio_Engine", loop: true, _engineClip);
            _hornSource = CreateInternalAudioSource("HiaceAudio_Horn", loop: true, _hornClip);
            _sfxSource = CreateInternalAudioSource("HiaceAudio_SFX", loop: false, null);

            ApplySpatialProfile();
            ApplyMuteToSources();
            IsInitialized = true;
        }

        private AudioSource CreateInternalAudioSource(string childName, bool loop, AudioClip clip)
        {
            Transform existing = transform.Find(childName);
            GameObject go = existing != null ? existing.gameObject : new GameObject(childName);
            if (existing == null)
            {
                go.transform.SetParent(transform, false);
            }

            AudioSource src = go.GetComponent<AudioSource>();
            if (src == null)
            {
                src = go.AddComponent<AudioSource>();
            }

            src.playOnAwake = false;
            src.loop = loop;
            src.clip = clip;
            src.volume = 0f;
            src.dopplerLevel = 0.2f;
            return src;
        }

        private void ApplySpatialProfile()
        {
            bool isAi = IsAiVehicle();
            float spatial = isAi ? 1f : 0.15f;
            ConfigureSpatial(_engineSource, spatial, 32f);
            ConfigureSpatial(_hornSource, spatial, 40f);
            ConfigureSpatial(_sfxSource, isAi ? 1f : 0f, 25f);
        }

        private static void ConfigureSpatial(AudioSource src, float spatialBlend, float maxDist)
        {
            if (src == null) return;
            src.spatialBlend = spatialBlend;
            src.minDistance = 4f;
            src.maxDistance = maxDist;
            src.rolloffMode = AudioRolloffMode.Linear;
        }

        private void SubscribeEvents(bool subscribe)
        {
            if (inputReader != null)
            {
                inputReader.OnHornStateChanged -= HandleHornInputChanged;
                if (subscribe) inputReader.OnHornStateChanged += HandleHornInputChanged;
            }

            if (conductorBehavior != null)
            {
                conductorBehavior.OnSlidingDoorStateChanged -= HandleSlidingDoorChanged;
                conductorBehavior.OnFareCollected -= HandleFareCollected;
                if (subscribe)
                {
                    conductorBehavior.OnSlidingDoorStateChanged += HandleSlidingDoorChanged;
                    conductorBehavior.OnFareCollected += HandleFareCollected;
                }
            }
        }

        private void HandleHornInputChanged(bool pressed)
        {
            if (IsAiVehicle() || IsShowcaseKinematic())
            {
                return;
            }
            SetHornActive(pressed);
        }

        private void HandleSlidingDoorChanged(bool _)
        {
            if (!IsAiVehicle() && !IsShowcaseKinematic())
            {
                PlayDoorSlideSfx();
            }
        }

        private void HandleFareCollected(int boardedCount, decimal collectedKz)
        {
            if (boardedCount > 0 && collectedKz > 0m && !IsAiVehicle() && !IsShowcaseKinematic())
            {
                PlayFareChimeSfx();
            }
        }

        private void SyncEnginePlaybackState()
        {
            if (!IsInitialized || _engineSource == null)
            {
                return;
            }

            ApplySpatialProfile();

            if (!playEngineLoop || IsShowcaseKinematic())
            {
                StopContinuousSources();
                return;
            }

            if (_engineClip != null && !_engineSource.isPlaying && isActiveAndEnabled && HasActiveAudioListener())
            {
                _engineSource.Play();
            }
        }

        private void StopContinuousSources()
        {
            _hornHeldInput = false;
            _hornTapRemaining = 0f;
            if (_engineSource != null && _engineSource.isPlaying)
            {
                _engineSource.Stop();
            }
            if (_hornSource != null && _hornSource.isPlaying)
            {
                _hornSource.Stop();
            }
        }

        private void UpdateEngineMix(float deltaTime, bool isAi)
        {
            if (_engineSource == null)
            {
                return;
            }

            bool outOfFuel = fuelSystem != null && fuelSystem.IsOutOfFuel;
            bool isPetrol = fuelSystem != null && fuelSystem.ActiveSpec != null && fuelSystem.ActiveSpec.fuelType == FuelType.Petrol;

            float rpm01 = wheelController != null ? Mathf.Clamp01(wheelController.NormalizedRpm) : 0f;
            float speedKmh = wheelController != null ? wheelController.SpeedKmh : 0f;
            float speed01 = Mathf.Clamp01(speedKmh / 100f);
            float throttle = inputReader != null ? Mathf.Clamp01(inputReader.ThrottleInput) : 0f;
            float roadGrade = wheelController != null ? wheelController.CurrentRoadGrade : 0f;
            float uphillEffort = Mathf.Clamp01(Mathf.Max(0f, roadGrade - 0.01f) * 8f) * Mathf.Max(0.25f, throttle);

            float baseIdlePitch = isPetrol ? 0.88f : 0.76f;
            float topPitch = isPetrol ? 1.92f : 1.66f;
            float drivePitch = Mathf.Lerp(baseIdlePitch, topPitch, Mathf.Clamp01((rpm01 * 0.68f) + (speed01 * 0.24f) + (throttle * 0.08f)));
            float targetPitch = drivePitch + (uphillEffort * 0.14f);

            float targetVolume = outOfFuel
                ? 0f
                : Mathf.Clamp01(engineIdleVolume + (throttle * 0.24f) + (speed01 * 0.12f) + (uphillEffort * 0.16f));
            targetVolume = Mathf.Min(engineMaxVolume, targetVolume);
            if (isAi)
            {
                targetVolume *= 0.28f;
            }

            float blend = deltaTime > 0f ? Mathf.Clamp01(deltaTime * 8f) : 1f;
            _smoothedPitch = Mathf.Lerp(_smoothedPitch, targetPitch, blend);
            _smoothedVolume = Mathf.Lerp(_smoothedVolume, targetVolume, blend);

            _engineSource.pitch = _smoothedPitch;
            _engineSource.volume = IsMuted ? 0f : _smoothedVolume;

            if (!outOfFuel && !_engineSource.isPlaying && isActiveAndEnabled && HasActiveAudioListener())
            {
                _engineSource.Play();
            }
        }

        private void UpdateHornPlayback(float deltaTime)
        {
            if (_hornSource == null)
            {
                return;
            }

            if (_hornTapRemaining > 0f)
            {
                _hornTapRemaining = Mathf.Max(0f, _hornTapRemaining - deltaTime);
            }

            bool shouldSound = !IsMuted && (_hornHeldInput || _hornTapRemaining > 0f);
            if (shouldSound && HasActiveAudioListener())
            {
                _hornSource.volume = hornVolume;
                if (!_hornSource.isPlaying)
                {
                    _hornSource.Play();
                }
            }
            else if (_hornSource.isPlaying)
            {
                _hornSource.Stop();
            }
        }

        private void ApplyMuteToSources()
        {
            if (_engineSource != null) _engineSource.mute = IsMuted;
            if (_hornSource != null) _hornSource.mute = IsMuted;
            if (_sfxSource != null) _sfxSource.mute = IsMuted;
        }

        private bool IsAiVehicle()
        {
            return aiDriver != null && aiDriver.IsAiEnabled;
        }

        private bool IsShowcaseKinematic()
        {
            return _rigidbody != null && _rigidbody.isKinematic && (aiDriver == null || !aiDriver.IsAiEnabled);
        }

        private bool HasActiveAudioListener()
        {
            if (_cachedListener != null && _cachedListener.isActiveAndEnabled)
            {
                return true;
            }

            float now = Time.unscaledTime;
            if (now >= _nextListenerCheckTime)
            {
                _nextListenerCheckTime = now + 0.5f;
                _cachedListener = FindAnyObjectByType<AudioListener>();
            }
            return _cachedListener != null && _cachedListener.isActiveAndEnabled;
        }

        private static AudioClip GenerateProceduralEngineClip()
        {
            const float duration = 1.0f;
            int samples = Mathf.RoundToInt(SampleRate * duration);
            var data = new float[samples];

            // Integer cycle counts over 1.0s guarantee seamless loop with zero boundary clicks.
            const float f1 = 38f;
            const float f2 = 76f;
            const float f3 = 114f;
            const float f4 = 152f;
            const float pulseFreq = 19f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float twoPiT = Mathf.PI * 2f * t;

                float fundamental = Mathf.Sin(twoPiT * f1) * 0.50f;
                float h2 = Mathf.Sin(twoPiT * f2 + 0.4f) * 0.28f;
                float h3 = Mathf.Sin(twoPiT * f3 + 0.9f) * 0.14f;
                float h4 = Mathf.Sin(twoPiT * f4) * 0.08f;
                float chugEnv = 0.80f + 0.20f * Mathf.Sin(twoPiT * pulseFreq);

                float raw = (fundamental + h2 + h3 + h4) * chugEnv;
                data[i] = (float)Math.Tanh(raw * 1.35) * 0.52f;
            }

            var clip = AudioClip.Create("Hiace_Engine_Procedural", samples, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateProceduralHornClip()
        {
            const float duration = 0.40f;
            int samples = Mathf.RoundToInt(SampleRate * duration);
            var data = new float[samples];

            // Exact integer cycles over 0.40s (140 and 176 cycles -> 350 Hz & 440 Hz dual-tone F4/A4).
            const float freqA = 350f;
            const float freqB = 440f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float twoPiT = Mathf.PI * 2f * t;

                float toneA = Mathf.Sin(twoPiT * freqA) * 0.48f + Mathf.Sin(twoPiT * freqA * 2f) * 0.18f + Mathf.Sin(twoPiT * freqA * 3f) * 0.08f;
                float toneB = Mathf.Sin(twoPiT * freqB) * 0.45f + Mathf.Sin(twoPiT * freqB * 2f) * 0.15f;
                float mixed = (float)Math.Tanh((toneA + toneB) * 1.15) * 0.42f;
                data[i] = mixed;
            }

            var clip = AudioClip.Create("Hiace_Horn_Procedural", samples, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateProceduralDoorSlideClip()
        {
            const float duration = 0.30f;
            int samples = Mathf.RoundToInt(SampleRate * duration);
            var data = new float[samples];

            uint rngState = 0x51A7BEEFu;
            float lpFilter = 0f;

            for (int i = 0; i < samples; i++)
            {
                float u = i / (float)samples;
                float t = i / (float)SampleRate;

                rngState = rngState * 1664525u + 1013904223u;
                float white = ((rngState >> 8) / (float)0x01000000) * 2f - 1f;
                lpFilter = Mathf.Lerp(lpFilter, white, 0.12f);

                // Mechanical roller track slide + final latch thud near u=0.82
                float slideEnv = Mathf.Sin(Mathf.PI * Mathf.Clamp01(u / 0.85f));
                float railTone = Mathf.Sin(Mathf.PI * 2f * (165f - (55f * u)) * t) * 0.22f * slideEnv;

                float latchLocal = Mathf.Max(0f, u - 0.78f);
                float latchEnv = u >= 0.78f ? Mathf.Exp(-latchLocal * 42f) : 0f;
                float latchThud = Mathf.Sin(Mathf.PI * 2f * 92f * latchLocal * duration) * 0.65f * latchEnv;

                data[i] = Mathf.Clamp((lpFilter * 0.45f * slideEnv) + railTone + latchThud, -0.95f, 0.95f);
            }

            var clip = AudioClip.Create("Hiace_DoorSlide_Procedural", samples, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip GenerateProceduralFareChimeClip()
        {
            const float duration = 0.24f;
            int samples = Mathf.RoundToInt(SampleRate * duration);
            var data = new float[samples];

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float u = i / (float)samples;

                // Subtle two-step coin/tarifa chime: 880 Hz (A5) -> 1174.66 Hz (D6)
                float note1Env = Mathf.Exp(-t * 22f) * Mathf.Clamp01(t / 0.008f);
                float note1 = Mathf.Sin(Mathf.PI * 2f * 880f * t) * note1Env;

                float t2 = Mathf.Max(0f, t - 0.075f);
                float note2Env = t >= 0.075f ? Mathf.Exp(-t2 * 18f) * Mathf.Clamp01(t2 / 0.008f) : 0f;
                float note2 = Mathf.Sin(Mathf.PI * 2f * 1174.66f * t2) * note2Env;

                float tailFade = u > 0.88f ? (1f - (u - 0.88f) / 0.12f) : 1f;
                data[i] = (note1 * 0.42f + note2 * 0.48f) * tailFade;
            }

            var clip = AudioClip.Create("Hiace_FareChime_Procedural", samples, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
