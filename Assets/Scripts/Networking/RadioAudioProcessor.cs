
using System;
using UnityEngine;

namespace TheCopy.Networking
{
    /// <summary>
    /// Цифрова обробка голосу для імітації
    /// нестабільного радіозв'язку.
    /// </summary>
    public sealed class RadioAudioProcessor
    {
        // Частотна фільтрація голосу.
        private const float HighPassCutoffHz = 300f;

        // Параметри переривання радіосигналу.
        private const float DropoutThreshold = 0.50f;
        private const float MaxDropoutProbability = 0.25f;

        private const float MinDropoutDuration = 0.10f;
        private const float MaxDropoutDuration = 0.18f;
        private const float RecoveryDuration = 0.20f;

        private readonly System.Random _random =
            new System.Random();

        private readonly int _sampleRate;
        private readonly float _highPassAlpha;
        private readonly float _fadeStep;

        private float _previousInput;
        private float _previousOutput;

        private float _voiceGate = 1f;
        private float _flutterPhase;

        private int _dropoutSamplesRemaining;
        private int _cooldownSamplesRemaining;


        public RadioAudioProcessor(int sampleRate = 11025)
        {
            _sampleRate = Mathf.Max(1000, sampleRate);

            float dt = 1f / _sampleRate;

            float rc = 1f /
                (2f * Mathf.PI * HighPassCutoffHz);

            _highPassAlpha = rc / (rc + dt);

            // Плавне загасання протягом 5 мс.
            _fadeStep = 1f /
                Mathf.Max(1f, _sampleRate * 0.005f);
        }


        /// <summary>
        /// Обробка цифрового блока голосового сигналу.
        /// </summary>
        public void Process(float[] samples, float quality)
        {
            if (samples == null || samples.Length == 0)
            {
                return;
            }

            quality = Mathf.Clamp01(quality);

            // Повна втрата зв'язку.
            if (quality <= 0f)
            {
                Array.Clear(samples, 0, samples.Length);
                Reset();
                return;
            }

            float degradation = 1f - quality;


            // ========================================
            // 1. РАДІОШУМ
            // ========================================

            float noiseGain =
                RadioSignalModel.CalculateNoiseGain(quality);


            // ========================================
            // 2. НЕЛІНІЙНЕ СПОТВОРЕННЯ ГОЛОСУ
            // ========================================

            float distortionDrive =
                Mathf.Lerp(1.8f, 6f, degradation);

            float distortionMix =
                Mathf.Lerp(0.20f, 0.75f, degradation);

            float distortionNormalizer =
                (float)Math.Tanh(distortionDrive);


            // ========================================
            // 3. НЕСТАБІЛЬНІСТЬ АМПЛІТУДИ
            // ========================================

            float flutterStrength =
                degradation * degradation * 0.65f;

            float flutterFrequency =
                Mathf.Lerp(4f, 12f, degradation);

            float phaseStep =
                2f * Mathf.PI *
                flutterFrequency / _sampleRate;


            // ========================================
            // 4. ПЕРЕРИВАННЯ РАДІОСИГНАЛУ
            // ========================================

            float dropoutProbability =
                MaxDropoutProbability *
                Mathf.Clamp01(
                    (DropoutThreshold - quality) /
                    DropoutThreshold
                );

            // Стабільний сигнал не переривається.
            if (quality >= DropoutThreshold)
            {
                _dropoutSamplesRemaining = 0;
                _cooldownSamplesRemaining = 0;
            }
            else if (_dropoutSamplesRemaining <= 0 &&
                     _cooldownSamplesRemaining <= 0)
            {
                if (_random.NextDouble() <
                    dropoutProbability)
                {
                    int minSamples = Mathf.RoundToInt(
                        _sampleRate * MinDropoutDuration
                    );

                    int maxSamples = Mathf.RoundToInt(
                        _sampleRate * MaxDropoutDuration
                    );

                    _dropoutSamplesRemaining =
                        _random.Next(
                            minSamples,
                            maxSamples + 1
                        );

                    _cooldownSamplesRemaining =
                        _dropoutSamplesRemaining +
                        Mathf.RoundToInt(
                            _sampleRate * RecoveryDuration
                        );
                }
            }


            // ========================================
            // 5. ОБРОБКА АУДІОСЕМПЛІВ
            // ========================================

            for (int i = 0; i < samples.Length; i++)
            {
                float input = samples[i];


                // Фільтр високих частот.
                float filteredVoice =
                    _highPassAlpha *
                    (_previousOutput +
                     input -
                     _previousInput);

                _previousInput = input;
                _previousOutput = filteredVoice;


                // Нелінійне спотворення форми сигналу.
                float distortedVoice =
                    (float)Math.Tanh(
                        filteredVoice * distortionDrive
                    ) / distortionNormalizer;

                float voice = Mathf.Lerp(
                    filteredVoice,
                    distortedVoice,
                    distortionMix
                );


                // Динамічна модуляція амплітуди.
                _flutterPhase += phaseStep;

                if (_flutterPhase >= 2f * Mathf.PI)
                {
                    _flutterPhase -= 2f * Mathf.PI;
                }

                float flutter =
                    1f - flutterStrength *
                    (0.5f +
                     0.5f * Mathf.Sin(_flutterPhase));

                voice *= flutter;


                // Переривання частини мовлення.
                bool dropping =
                    _dropoutSamplesRemaining > 0;

                if (_dropoutSamplesRemaining > 0)
                {
                    _dropoutSamplesRemaining--;
                }

                if (_cooldownSamplesRemaining > 0)
                {
                    _cooldownSamplesRemaining--;
                }

                float targetGate =
                    dropping ? 0f : 1f;

                _voiceGate = Mathf.MoveTowards(
                    _voiceGate,
                    targetGate,
                    _fadeStep
                );

                voice *= _voiceGate;


                // Генерація білого радіошуму.
                float whiteNoise =
                    (float)(
                        _random.NextDouble() * 2.0 - 1.0
                    );

                float noise = whiteNoise * noiseGain;


                // Змішування голосу та радіошуму.
                float output =
                    voice * (1f - noiseGain) + noise;

                samples[i] =
                    Mathf.Clamp(output, -1f, 1f);
            }
        }


        /// <summary>
        /// Скидання внутрішнього стану аудіопроцесора.
        /// </summary>
        public void Reset()
        {
            _previousInput = 0f;
            _previousOutput = 0f;

            _voiceGate = 1f;
            _flutterPhase = 0f;

            _dropoutSamplesRemaining = 0;
            _cooldownSamplesRemaining = 0;
        }
    }
}
