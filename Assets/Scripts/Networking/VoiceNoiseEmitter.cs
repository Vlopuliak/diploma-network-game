using System.Collections.Generic;
using TheCopy.AI;
using TheCopy.Shared;
using Unity.Netcode;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace TheCopy.Networking
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioSource))]
    [RequireComponent(typeof(AudioLowPassFilter))]
    public class VoiceNoiseEmitter : NetworkBehaviour
    {
        [Header("1. Мікрофон")]
        [Tooltip("Мінімальний RMS для відкриття мікрофона")]
        [Range(0.0005f, 0.03f)]
        [SerializeField] private float micActivationThreshold = 0.0015f;
        [Tooltip("Максимальне підсилення для автоматичного регулювання")]
        [Range(1f, 15f)]
        [SerializeField] private float micBoostGain = 6f;
        [Tooltip("Час утримання передачі між словами, с")]
        [Range(0.2f, 1f)]
        [SerializeField] private float voiceHoldDuration = 0.6f;
        [Tooltip("Рівень RMS до підсилення, який відповідає максимальній гучності для NPC")]
        [Range(0.02f, 0.3f)]
        [SerializeField] private float maxLoudnessRms = 0.06f;

        [Header("2. Просторовий голос і рація")]
        [SerializeField] private float maxProximityDistance = 20f;
        [SerializeField] private float cleanVoiceCutoffHz = 3800f;
        [SerializeField] private float radioVoiceCutoffHz = 2200f;
        [SerializeField] private float defaultOccludedCutoffHz = 850f;
        [Tooltip("Локальне прослуховування власного голосу для тесту в навушниках")]
        [SerializeField] private bool testHearYourself = false;

        [Header("3. Діагностика VoIP та акустики")]
        [SerializeField] private string activeMicrophoneName = "Не підключено";
        [SerializeField] private float rawMicRms;
        [SerializeField] private float currentNormalizedLoudness;
        [SerializeField] private bool isTransmittingVoice;
        [SerializeField] private bool isRadioActive;
        [SerializeField] private int obstaclesBetweenPlayers;
        [SerializeField] private string dominantObstacleMaterial = "Пряма видимість (Air)";
        [SerializeField] private float appliedLowPassCutoffHz = 3800f;
        [SerializeField] private float appliedVolumeTransmission = 1f;

        [Header("4. Діагностика радіозв'язку")]
        [SerializeField] private float radioSignalQuality = 1f;
        [SerializeField] private float radioDistanceMeters;
        [SerializeField] private float radioDistanceLossDb;
        [SerializeField] private float radioObstacleLossDb;
        [SerializeField] private float radioTotalLossDb;
        [Range(0f, 30f)]
        [SerializeField] private float defaultRadioObstacleLossDb = 6f;

        [Header("5. Діагностика радіоперешкод")]
        [SerializeField] private bool isReceivingRadio;
        [SerializeField] private float radioNoiseAmplitude;

        [Header("6. Обробка мікрофона локального гравця")]
        [SerializeField] private bool micVoiceDetected;
        [SerializeField] private float micNoiseFloor;
        [SerializeField] private float micAdaptiveThreshold;
        [SerializeField] private float micCurrentGain;
        [SerializeField] private float micGateLevel;
        [SerializeField] private float micFilteredRms;
        [SerializeField] private float micOutputRms;

        public NetworkVariable<float> SyncedVoiceLoudness = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private const int SampleRate = 11025;
        private const int ChunkSamples = 550;
        private const int TotalBufferSamples = SampleRate * 6;
        private const int PreBufferChunks = 3;

        private MicrophoneAudioProcessor _micProcessor;
        private AudioClip _micClip;
        private string _micDeviceName;
        private int _lastMicSamplePos;
        private float[] _captureBuffer;
        private float[] _multiChannelBuffer;
        private byte[] _pcmPacket;

        private readonly HashSet<Component> _countedRadioObstacles = new HashSet<Component>();
        private RadioAudioProcessor _radioAudioProcessor;
        private int _radioObstacleCount;
        private string _radioStrongestMaterial = "Air";
        private AudioSource _voiceAudioSource;
        private AudioLowPassFilter _lowPassFilter;
        private AudioClip _playbackClip;
        private float[] _decompressBuffer;
        private float[] _silenceChunk;
        private float[] _fullSilenceBuffer;
        private int _writePos;
        private int _bufferedChunksCount;
        private float _lastPacketReceivedTime;
        private bool _remoteRadioMode;
        private RadioController _radio;
        private byte _bufferedChannel;
#if UNITY_EDITOR
        private int _lastRoute = -1;
#endif

        // Прив'язка до власного персонажа також працює при ручному спавні гравців.
        private static readonly Dictionary<NetworkManager, RadioController> LocalRadios =
            new Dictionary<NetworkManager, RadioController>();

        [Header("7. Радіоканали приймача")]
        [SerializeField] private int lastSenderChannel;
        [SerializeField] private int lastReceiverChannel;
        [SerializeField] private bool lastRadioChannelMatched;

        private int ReadLocalChannel()
        {
            if (NetworkManager != null &&
                LocalRadios.TryGetValue(NetworkManager, out RadioController local) &&
                local != null && local.IsSpawned && local.IsOwner && local.isActiveAndEnabled)
                return local.CurrentChannel;
            return 0;
        }

        private void ResetVoiceStream()
        {
            _voiceAudioSource.Stop();
            _bufferedChunksCount = 0;
            _writePos = 0;
            _bufferedChannel = 0;
            _remoteRadioMode = false;
            isReceivingRadio = false;
            _radioAudioProcessor?.Reset();
            // Перед записом першого нового блока очищається весь кліп.
        }

        private bool AcceptRadioChannel(byte channel)
        {
            int local = ReadLocalChannel();
            bool matched = channel >= 1 && channel <= RadioController.ChannelCount && local == channel;
            lastSenderChannel = channel;
            lastReceiverChannel = local;
            lastRadioChannelMatched = matched;
#if UNITY_EDITOR
            // Один запис при зміні пари каналів. Пакети голосу не виводяться.
            int route = (local << 8) | channel;
            if (_lastRoute != route)
            {
                _lastRoute = route;
                string state = matched ? "MATCH" : "BLOCKED";
                Debug.Log($"[Radio RX] {state} | sender CH {channel:00} | listener CH {local:00}", this);
            }
#endif
            return matched;
        }

        private void Awake()
        {
            _voiceAudioSource = GetComponent<AudioSource>();
            _lowPassFilter = GetComponent<AudioLowPassFilter>();
            ConfigureSpatialAudio();
        }

        private void ConfigureSpatialAudio()
        {
            _voiceAudioSource.playOnAwake = false;
            _voiceAudioSource.loop = true;
            _voiceAudioSource.volume = 1f;
            _voiceAudioSource.spatialBlend = 1f;
            _voiceAudioSource.rolloffMode = AudioRolloffMode.Linear;
            _voiceAudioSource.minDistance = 2f;
            _voiceAudioSource.maxDistance = maxProximityDistance;
            _voiceAudioSource.dopplerLevel = 0f;
            _lowPassFilter.cutoffFrequency = cleanVoiceCutoffHz;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _bufferedChunksCount = 0;
            _writePos = 0;
            _remoteRadioMode = false;
            _decompressBuffer = new float[ChunkSamples];
            _silenceChunk = new float[ChunkSamples * 2];
            _fullSilenceBuffer = new float[TotalBufferSamples];
            _radioAudioProcessor = new RadioAudioProcessor(SampleRate);
            _playbackClip = AudioClip.Create("VoIP_Buffer", TotalBufferSamples, 1, SampleRate, false);
            _voiceAudioSource.clip = _playbackClip;

            _radio = GetComponent<RadioController>();
            _bufferedChannel = 0;
#if UNITY_EDITOR
            _lastRoute = -1;
#endif
            if (IsOwner)
            {
                if (_radio != null) LocalRadios[NetworkManager] = _radio;
                else Debug.LogWarning("[Radio] Додай RadioController на той самий об'єкт, що й VoiceNoiseEmitter. Рація недоступна.", this);
                InitializeMicrophone();
            }
        }

        public override void OnNetworkDespawn()
        {
            if (NetworkManager != null && LocalRadios.TryGetValue(NetworkManager, out var local) &&
                local == _radio)
                LocalRadios.Remove(NetworkManager);
            if (_micClip != null)
            {
                if (!string.IsNullOrEmpty(_micDeviceName) && Microphone.IsRecording(_micDeviceName))
                    Microphone.End(_micDeviceName);
                Destroy(_micClip);
                _micClip = null;
            }
            _micProcessor = null;
            _multiChannelBuffer = null;
            activeMicrophoneName = "Не підключено";
            isTransmittingVoice = micVoiceDetected = isRadioActive = false;
            currentNormalizedLoudness = 0f;

            if (_voiceAudioSource != null)
            {
                _voiceAudioSource.Stop();
                if (_voiceAudioSource.clip == _playbackClip) _voiceAudioSource.clip = null;
            }
            if (_playbackClip != null) Destroy(_playbackClip);
            _playbackClip = null;
            _bufferedChunksCount = 0;
            _radioAudioProcessor?.Reset();
            isReceivingRadio = false;
            base.OnNetworkDespawn();
        }

        private void InitializeMicrophone()
        {
            string[] devices = Microphone.devices;
            if (devices.Length == 0)
            {
                Debug.LogWarning("[VoIP] Мікрофон не знайдено. Клавіша V доступна.");
                return;
            }
            _micDeviceName = devices[0];
            _micClip = Microphone.Start(_micDeviceName, true, 2, SampleRate);
            if (_micClip == null)
            {
                Debug.LogWarning("[VoIP] Не вдалося запустити мікрофон. Перевір доступ до пристрою.");
                return;
            }
            if (_micClip.frequency != SampleRate)
            {
                Debug.LogError($"[VoIP] Мікрофон повернув {_micClip.frequency} Гц замість {SampleRate} Гц.");
                Microphone.End(_micDeviceName);
                Destroy(_micClip);
                _micClip = null;
                return;
            }
            _micProcessor = new MicrophoneAudioProcessor(SampleRate);
            _captureBuffer = new float[ChunkSamples];
            if (_micClip.channels > 1) _multiChannelBuffer = new float[ChunkSamples * _micClip.channels];
            _pcmPacket = new byte[ChunkSamples * 2];
            _lastMicSamplePos = 0;
            activeMicrophoneName = _micDeviceName;
            Debug.Log($"[VoIP] Мікрофон {_micDeviceName}. T — рація, V — свист.");
        }

        private void Update()
        {
            if (!IsSpawned) return;
            if (IsOwner) ProcessLocalMicrophone();
            UpdatePlaybackAndMaterialAcoustics();
        }

        private void ProcessLocalMicrophone()
        {
            bool radioRequested = IsRadioHeld();
            int channel = radioRequested ? ReadLocalChannel() : 0;
            isRadioActive = radioRequested && channel > 0;
            if (IsWhistlePressed())
            {
                currentNormalizedLoudness = 1f;
                EmitNoiseOnlyServerRpc(1f);
            }
            if (_micClip == null || _micProcessor == null) return;
            int currentMicPos = Microphone.GetPosition(_micDeviceName);
            if (currentMicPos < 0) return;
            int availableSamples = currentMicPos - _lastMicSamplePos;
            if (availableSamples < 0) availableSamples += _micClip.samples;

            while (availableSamples >= ChunkSamples)
            {
                bool read = _micClip.GetData(_multiChannelBuffer ?? _captureBuffer, _lastMicSamplePos);
                _lastMicSamplePos = (_lastMicSamplePos + ChunkSamples) % _micClip.samples;
                availableSamples -= ChunkSamples;
                if (!read) continue;

                if (_multiChannelBuffer != null)
                {
                    int channels = _micClip.channels;
                    for (int i = 0; i < ChunkSamples; i++)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++)
                            sum += _multiChannelBuffer[i * channels + c];
                        _captureBuffer[i] = sum / channels;
                    }
                }

                // Процесор змінює масив на місці. Поріг, утримання, AGC та обмеження виконує він.
                isTransmittingVoice = _micProcessor.Process(
                    _captureBuffer, micActivationThreshold, micBoostGain, voiceHoldDuration);

                rawMicRms = _micProcessor.InputRms;
                micVoiceDetected = _micProcessor.VoiceDetected;
                micNoiseFloor = _micProcessor.NoiseFloor;
                micAdaptiveThreshold = _micProcessor.AdaptiveThreshold;
                micCurrentGain = _micProcessor.CurrentGain;
                micGateLevel = _micProcessor.GateLevel;
                micFilteredRms = _micProcessor.FilteredRms;
                micOutputRms = _micProcessor.OutputRms;
                if (!isTransmittingVoice)
                {
                    currentNormalizedLoudness = 0f;
                    continue;
                }

                // Для NPC зберігаємо шкалу вхідного RMS до автопідсилення.
                currentNormalizedLoudness = Mathf.Clamp01(
                    (rawMicRms - micActivationThreshold) /
                    Mathf.Max(0.001f, maxLoudnessRms - micActivationThreshold));

                // 0 означає просторовий голос. Якщо рацію не підключено,
                // не перемикаємо натиснуту T на пряме мовлення.
                if (radioRequested && !isRadioActive) continue;
                EncodePcm16(_captureBuffer, _pcmPacket);
                SendVoicePacketServerRpc(_pcmPacket,
                    Mathf.Max(0.05f, currentNormalizedLoudness), (byte)channel);
            }
        }

        // Лише перетворення в PCM16 little-endian. Другого підсилення або tanh тут немає.
        private static void EncodePcm16(float[] input, byte[] output)
        {
            for (int i = 0; i < input.Length; i++)
            {
                int value = Mathf.RoundToInt(Mathf.Clamp(input[i], -1f, 1f) * 32767f);
                output[2 * i] = (byte)(value & 255);
                output[2 * i + 1] = (byte)((value >> 8) & 255);
            }
        }

        private static void DecompressPcm16ToFloat(byte[] input, float[] output)
        {
            for (int i = 0; i < output.Length; i++)
            {
                short value = unchecked((short)(input[i * 2] | (input[i * 2 + 1] << 8)));
                output[i] = value / 32767f;
            }
        }

        private void UpdatePlaybackAndMaterialAcoustics()
        {
            // Якщо слухач змінив канал, зупиняємо навіть попередньо буферизовану фразу.
            if (_remoteRadioMode && _bufferedChannel != ReadLocalChannel())
                ResetVoiceStream();
            if ((_voiceAudioSource.isPlaying || _bufferedChunksCount > 0) &&
                Time.time - _lastPacketReceivedTime > 0.35f)
                ResetVoiceStream();

            isReceivingRadio = _voiceAudioSource.isPlaying && _remoteRadioMode && !IsOwner;
            if (!_voiceAudioSource.isPlaying) return;

            if (_remoteRadioMode && !IsOwner)
            {
                UpdateRadioPlayback();
                return;
            }

            if (_remoteRadioMode || (IsOwner && testHearYourself))
            {
                _voiceAudioSource.spatialBlend = 0f;
                _voiceAudioSource.volume = 1f;
                _lowPassFilter.cutoffFrequency = _remoteRadioMode ? radioVoiceCutoffHz : cleanVoiceCutoffHz;
                dominantObstacleMaterial = _remoteRadioMode ? "Радіоканал [T]" : "Локальний моніторинг";
                appliedLowPassCutoffHz = _lowPassFilter.cutoffFrequency;
                appliedVolumeTransmission = 1f;
                obstaclesBetweenPlayers = 0;
                return;
            }

            _voiceAudioSource.spatialBlend = 1f;
            Camera localCam = Camera.main;
            if (localCam == null) return;
            Vector3 listenerPos = localCam.transform.position;
            Vector3 speakerPos = transform.position + Vector3.up * 0.6f;
            Vector3 toSpeaker = speakerPos - listenerPos;
            float dist = toSpeaker.magnitude;
            float targetCutoff = cleanVoiceCutoffHz;
            float targetTransmission = 1f;
            int wallCount = 0;
            string strongestMaterial = "Пряма видимість (Air)";

            if (dist > 0.1f)
            {
                RaycastHit[] hits = Physics.RaycastAll(listenerPos, toSpeaker / dist, dist,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                foreach (RaycastHit hit in hits)
                {
                    if (hit.transform == transform || hit.transform.root == transform.root) continue;
                    if (hit.transform.root == localCam.transform.root) continue;
                    wallCount++;
                    AcousticSurface surface = hit.collider.GetComponent<AcousticSurface>();
                    float cutoff = surface != null ? surface.lowPassCutoffHz : defaultOccludedCutoffHz;
                    if (cutoff < targetCutoff)
                    {
                        targetCutoff = cutoff;
                        strongestMaterial = surface != null ? surface.materialType.ToString() : "StandardObstacle";
                    }
                    targetTransmission *= surface != null ? surface.volumeTransmission : 0.45f;
                }
            }

            if (wallCount > 1) targetCutoff *= Mathf.Pow(0.85f, wallCount - 1);
            targetCutoff = Mathf.Clamp(targetCutoff, 260f, cleanVoiceCutoffHz);
            targetTransmission = Mathf.Clamp(targetTransmission, 0.08f, 1f);
            _lowPassFilter.cutoffFrequency = Mathf.Lerp(_lowPassFilter.cutoffFrequency, targetCutoff, 12f * Time.deltaTime);
            _voiceAudioSource.volume = Mathf.Lerp(_voiceAudioSource.volume, targetTransmission, 12f * Time.deltaTime);
            obstaclesBetweenPlayers = wallCount;
            dominantObstacleMaterial = strongestMaterial;
            appliedLowPassCutoffHz = _lowPassFilter.cutoffFrequency;
            appliedVolumeTransmission = _voiceAudioSource.volume;
        }

        private void CalculateRadioLink()
        {
            Camera localCam = Camera.main;
            if (localCam == null)
            {
                radioSignalQuality = radioNoiseAmplitude = 0f;
                radioDistanceMeters = radioDistanceLossDb = radioObstacleLossDb = radioTotalLossDb = 0f;
                _radioObstacleCount = 0;
                _radioStrongestMaterial = "NoReceiverCamera";
                return;
            }

            Vector3 receiver = localCam.transform.position;
            Vector3 direction = transform.position + Vector3.up * 0.6f - receiver;
            float distance = direction.magnitude;
            float obstacleLoss = 0f;
            float strongestLoss = -1f;
            _radioStrongestMaterial = "Air";
            _countedRadioObstacles.Clear();

            if (distance > 0.1f)
            {
                RaycastHit[] hits = Physics.RaycastAll(receiver, direction / distance, distance,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                foreach (RaycastHit hit in hits)
                {
                    if (hit.collider.GetComponentInParent<VoiceNoiseEmitter>() != null) continue;
                    Component key;
                    float loss;
                    string material;
                    RadioSurface radio = hit.collider.GetComponentInParent<RadioSurface>();
                    AcousticSurface surface = hit.collider.GetComponentInParent<AcousticSurface>();

                    if (radio != null)
                    {
                        key = radio;
                        loss = radio.GetLossDb();
                        material = radio.MaterialType.ToString();
                    }
                    else if (surface != null)
                    {
                        key = surface;
                        loss = RadioSurface.GetMaterialLossDb(surface.materialType);
                        material = surface.materialType.ToString();
                    }
                    else
                    {
                        key = hit.collider;
                        loss = defaultRadioObstacleLossDb;
                        material = "StandardObstacle";
                    }

                    if (!_countedRadioObstacles.Add(key)) continue;
                    obstacleLoss += loss;
                    if (loss > strongestLoss)
                    {
                        strongestLoss = loss;
                        _radioStrongestMaterial = material;
                    }
                }
            }

            _radioObstacleCount = _countedRadioObstacles.Count;
            radioDistanceMeters = distance;
            radioDistanceLossDb = RadioSignalModel.CalculateDistanceLoss(distance);
            radioObstacleLossDb = obstacleLoss;
            radioTotalLossDb = RadioSignalModel.CalculateTotalLoss(distance, obstacleLoss);
            radioSignalQuality = RadioSignalModel.CalculateSignalQuality(distance, obstacleLoss);
            radioNoiseAmplitude = radioSignalQuality <= 0f ? 0f :
                RadioSignalModel.CalculateNoiseGain(radioSignalQuality);
        }

        private void UpdateRadioPlayback(bool immediate = false)
        {
            _voiceAudioSource.spatialBlend = 0f;
            float targetVolume = RadioSignalModel.CalculateVoiceGain(radioSignalQuality);
            float targetCutoff = RadioSignalModel.CalculateCutoffFrequency(radioSignalQuality);
            _voiceAudioSource.volume = immediate || radioSignalQuality <= 0f
                ? targetVolume : Mathf.Lerp(_voiceAudioSource.volume, targetVolume, 12f * Time.deltaTime);
            _lowPassFilter.cutoffFrequency = immediate
                ? targetCutoff : Mathf.Lerp(_lowPassFilter.cutoffFrequency, targetCutoff, 12f * Time.deltaTime);
            obstaclesBetweenPlayers = _radioObstacleCount;
            dominantObstacleMaterial = "Radio: " + _radioStrongestMaterial;
            appliedVolumeTransmission = _voiceAudioSource.volume;
            appliedLowPassCutoffHz = _lowPassFilter.cutoffFrequency;
        }

        [ServerRpc]
        private void SendVoicePacketServerRpc(byte[] pcm16Data, float normalizedLoudness,
            byte channel, ServerRpcParams rpcParams = default)
        {
            if (pcm16Data == null || pcm16Data.Length != ChunkSamples * 2) return;
            if (channel > RadioController.ChannelCount) return;
            normalizedLoudness = Mathf.Clamp01(normalizedLoudness);
            SyncedVoiceLoudness.Value = normalizedLoudness;
            if (normalizedLoudness > 0.01f)
            {
                NoiseDispatcher.EmitOnServer(new NoiseEvent
                {
                    Position = transform.position,
                    Loudness = normalizedLoudness,
                    Source = NoiseSource.PlayerVoice
                });
                CopyPlayerNoise.TryPublish(NetworkManager, rpcParams.Receive.SenderClientId,
                    NoiseSource.PlayerVoice, normalizedLoudness);
            }
            ReceiveVoicePacketClientRpc(pcm16Data, channel);
        }

        [ServerRpc(RequireOwnership = false)]
        private void EmitNoiseOnlyServerRpc(float normalizedLoudness)
        {
            normalizedLoudness = Mathf.Clamp01(normalizedLoudness);
            SyncedVoiceLoudness.Value = normalizedLoudness;
            NoiseDispatcher.EmitOnServer(new NoiseEvent
            {
                Position = transform.position,
                Loudness = normalizedLoudness,
                Source = NoiseSource.PlayerVoice
            });
        }

        [ClientRpc]
        private void ReceiveVoicePacketClientRpc(byte[] pcm16Data, byte channel)
        {
            if (IsOwner && !testHearYourself) return;
            if (pcm16Data == null || pcm16Data.Length != ChunkSamples * 2) return;
            if (_playbackClip == null || _decompressBuffer == null) return;

            // Канал належить саме цьому пакету. Не залежимо від порядку
            // доставки NetworkVariable та голосового RPC.
            bool radioMode = channel != 0;
            if (radioMode && !AcceptRadioChannel(channel))
            {
                if (_bufferedChunksCount > 0 || _voiceAudioSource.isPlaying) ResetVoiceStream();
                return;
            }

            bool modeChanged = _bufferedChannel != channel;
            if (modeChanged) ResetVoiceStream();
            _bufferedChannel = channel;
            _remoteRadioMode = radioMode;
            _lastPacketReceivedTime = Time.time;
            DecompressPcm16ToFloat(pcm16Data, _decompressBuffer);

            if (radioMode && !IsOwner)
            {
                CalculateRadioLink();
                _radioAudioProcessor?.Process(_decompressBuffer, radioSignalQuality);
                if (modeChanged || !_voiceAudioSource.isPlaying) UpdateRadioPlayback(true);
            }

            if (!_voiceAudioSource.isPlaying)
            {
                if (_bufferedChunksCount == 0)
                {
                    _playbackClip.SetData(_fullSilenceBuffer, 0);
                    _writePos = 0;
                }

                _playbackClip.SetData(_decompressBuffer, _writePos);
                _writePos = (_writePos + ChunkSamples) % TotalBufferSamples;
                _bufferedChunksCount++;
                if (_bufferedChunksCount >= PreBufferChunks)
                {
                    _voiceAudioSource.timeSamples = 0;
                    _voiceAudioSource.Play();
                }
            }
            else
            {
                int playPos = _voiceAudioSource.timeSamples;
                int lead = (_writePos - playPos + TotalBufferSamples) % TotalBufferSamples;
                if (lead < ChunkSamples / 2 || lead > ChunkSamples * 10)
                    _writePos = (playPos + ChunkSamples * PreBufferChunks) % TotalBufferSamples;

                _playbackClip.SetData(_decompressBuffer, _writePos);
                _writePos = (_writePos + ChunkSamples) % TotalBufferSamples;
                _playbackClip.SetData(_silenceChunk, _writePos);
            }
        }

        private static bool IsWhistlePressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.vKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.V);
#endif
        }

        private static bool IsRadioHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.tKey.isPressed;
#else
            return Input.GetKey(KeyCode.T);
#endif
        }
    }
}
