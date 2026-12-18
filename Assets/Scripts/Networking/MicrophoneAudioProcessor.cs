using System;
using UnityEngine;

namespace TheCopy.Networking
{
    /// <summary>
    /// Попередня цифрова обробка сигналу мікрофона.
    /// Фільтрація гулу, адаптивний шумовий поріг,
    /// визначення мовлення та стабілізація гучності.
    /// </summary>
    public sealed class MicrophoneAudioProcessor
    {
        // Частота зрізу фільтра високих частот.
        private const float HighPassCutoffHz = 100f;

        // Мінімальний рівень фонового шуму.
        private const float MinimumNoiseFloor = 0.0001f;

        // Множник адаптивного порога активації.
        private const float NoiseThresholdMultiplier = 2.5f;

        // Бажаний середньоквадратичний рівень голосу.
        private const float TargetVoiceRms = 0.10f;

        // Мінімальне підсилення сигналу.
        private const float MinimumGain = 0.05f;

        // Верхня межа вихідної амплітуди.
        private const float OutputLimit = 0.90f;

        // Кількість ділянок для аналізу аудіоблока.
        private const int AnalysisWindows = 5;

        // Мінімальна кількість активних ділянок.
        private const int RequiredActiveWindows = 3;

        private readonly int _sampleRate;

        private readonly float _highPassAlpha;

        private readonly float _gateAttackStep;
        private readonly float _gateReleaseStep;

        private float _previousInput;
        private float _previousOutput;

        private float _noiseFloor = 0.0005f;
        private float _currentGain = 1f;
        private float _gateLevel;
        private float _voiceHoldTimer;

        // Діагностичні показники.
        public float InputRms { get; private set; }
        public float FilteredRms { get; private set; }
        public float OutputRms { get; private set; }

        public float NoiseFloor => _noiseFloor;
        public float CurrentGain => _currentGain;
        public float GateLevel => _gateLevel;

        public float AdaptiveThreshold { get; private set; }

        public bool VoiceDetected { get; private set; }
        public bool IsTransmitting { get; private set; }

        public MicrophoneAudioProcessor(int sampleRate = 11025)
        {
            _sampleRate = Mathf.Max(1000, sampleRate);

            float dt = 1f / _sampleRate;

            float rc = 1f /
                (2f * Mathf.PI * HighPassCutoffHz);

            _highPassAlpha = rc / (rc + dt);

            // Відкриття шумового затвора за 5 мс.
            _gateAttackStep = 1f /
                Mathf.Max(1f, _sampleRate * 0.005f);

            // Закриття шумового затвора за 20 мс.
            _gateReleaseStep = 1f /
                Mathf.Max(1f, _sampleRate * 0.020f);
        }

        /// <summary>
        /// Обробляє блок мікрофонних семплів.
        /// Повертає true, якщо блок потрібно передавати.
        /// </summary>
        public bool Process(
            float[] samples,
            float activationThreshold = 0.0015f,
            float maxGain = 6f,
            float holdDuration = 0.35f)
        {
            if (samples == null ||
                samples.Length < AnalysisWindows)
            {
                IsTransmitting = false;
                VoiceDetected = false;
                return false;
            }

            activationThreshold = Mathf.Max(
                0.0001f, activationThreshold);

            maxGain = Mathf.Clamp(
                maxGain, 1f, 15f);

            holdDuration = Mathf.Clamp(
                holdDuration, 0f, 1f);

            float blockDuration =
                samples.Length / (float)_sampleRate;

            InputRms = CalculateRms(samples);

            // ======================================
            // 1. ФІЛЬТРАЦІЯ НИЗЬКИХ ЧАСТОТ
            // ======================================

            for (int i = 0; i < samples.Length; i++)
            {
                float input = samples[i];

                float filtered =
                    _highPassAlpha *
                    (_previousOutput +
                     input -
                     _previousInput);

                _previousInput = input;
                _previousOutput = filtered;

                samples[i] = filtered;
            }

            FilteredRms = CalculateRms(samples);

            // ======================================
            // 2. АДАПТИВНИЙ ПОРІГ ШУМУ
            // ======================================

            AdaptiveThreshold = Mathf.Max(
                activationThreshold,
                _noiseFloor * NoiseThresholdMultiplier
            );

            // ======================================
            // 3. АНАЛІЗ АКТИВНОСТІ МОВЛЕННЯ
            // ======================================

            int activeWindows = 0;
            float minimumWindowRms = float.MaxValue;

            for (int window = 0;
                 window < AnalysisWindows;
                 window++)
            {
                int start =
                    window * samples.Length /
                    AnalysisWindows;

                int end =
                    (window + 1) * samples.Length /
                    AnalysisWindows;

                float energy = 0f;

                for (int i = start; i < end; i++)
                {
                    float sample = samples[i];
                    energy += sample * sample;
                }

                float windowRms = Mathf.Sqrt(
                    energy / Mathf.Max(1, end - start)
                );

                minimumWindowRms = Mathf.Min(
                    minimumWindowRms,
                    windowRms
                );

                if (windowRms >= AdaptiveThreshold)
                {
                    activeWindows++;
                }
            }

            // Короткий імпульс, наприклад клацання
            // клавіатури, може активувати лише одну
            // або дві ділянки аудіоблока.
            VoiceDetected =
                activeWindows >= RequiredActiveWindows &&
                FilteredRms >= AdaptiveThreshold;

            // ======================================
            // 4. ОЦІНЮВАННЯ ФОНОВОГО ШУМУ
            // ======================================

            if (!VoiceDetected)
            {
                float estimatedNoise = Mathf.Max(
                    MinimumNoiseFloor,
                    minimumWindowRms
                );

                float adaptationSpeed =
                    estimatedNoise > _noiseFloor
                        ? 0.8f
                        : 2f;

                float noiseBlend = 1f -
                    Mathf.Exp(
                        -adaptationSpeed * blockDuration
                    );

                _noiseFloor = Mathf.Lerp(
                    _noiseFloor,
                    estimatedNoise,
                    noiseBlend
                );

                _noiseFloor = Mathf.Clamp(
                    _noiseFloor,
                    MinimumNoiseFloor,
                    0.03f
                );
            }

            // ======================================
            // 5. УТРИМАННЯ МІКРОФОНА МІЖ СЛОВАМИ
            // ======================================

            if (VoiceDetected)
            {
                _voiceHoldTimer = holdDuration;
            }
            else
            {
                _voiceHoldTimer = Mathf.Max(
                    0f,
                    _voiceHoldTimer - blockDuration
                );
            }

            bool gateWasOpen = _gateLevel > 0f;

            bool shouldTransmit =
                VoiceDetected || _voiceHoldTimer > 0f;

            // ======================================
            // 6. АВТОМАТИЧНЕ РЕГУЛЮВАННЯ ГУЧНОСТІ
            // ======================================

            float targetGain = _currentGain;

            if (VoiceDetected)
            {
                targetGain = Mathf.Clamp(
                    TargetVoiceRms /
                    Mathf.Max(FilteredRms, 0.0001f),
                    MinimumGain,
                    maxGain
                );
            }

            // Гучний сигнал зменшуємо швидше,
            // ніж підсилюємо тихий.
            float gainSpeed =
                targetGain < _currentGain
                    ? 35f
                    : 5f;

            float gainBlend = 1f -
                Mathf.Exp(-gainSpeed * blockDuration);

            float previousGain = _currentGain;

            _currentGain = Mathf.Lerp(
                _currentGain,
                targetGain,
                gainBlend
            );

            // ======================================
            // 7. АДАПТИВНИЙ ШУМОВИЙ ЗАТВОР
            // ======================================

            float targetGate;

            if (VoiceDetected)
            {
                targetGate = 1f;
            }
            else if (shouldTransmit)
            {
                // Приглушення фону між словами.
                targetGate = 0.20f;
            }
            else
            {
                targetGate = 0f;
            }

            // ======================================
            // 8. ОБРОБКА ВИХІДНОГО СИГНАЛУ
            // ======================================

            for (int i = 0; i < samples.Length; i++)
            {
                float progress =
                    (i + 1f) / samples.Length;

                float gain = Mathf.Lerp(
                    previousGain,
                    _currentGain,
                    progress
                );

                float gateStep =
                    targetGate > _gateLevel
                        ? _gateAttackStep
                        : _gateReleaseStep;

                _gateLevel = Mathf.MoveTowards(
                    _gateLevel,
                    targetGate,
                    gateStep
                );

                float processedSample =
                    samples[i] * gain * _gateLevel;

                // М'яке обмеження амплітуди.
                processedSample = OutputLimit *
                    (float)Math.Tanh(
                        processedSample / OutputLimit
                    );

                samples[i] = processedSample;
            }

            OutputRms = CalculateRms(samples);

            // Передаємо також останній блок
            // плавного закриття шумового затвора.
            IsTransmitting =
                shouldTransmit || gateWasOpen;

            return IsTransmitting;
        }

        /// <summary>
        /// Обчислення середньоквадратичного рівня.
        /// </summary>
        private static float CalculateRms(float[] samples)
        {
            float sum = 0f;

            for (int i = 0; i < samples.Length; i++)
            {
                float sample = samples[i];
                sum += sample * sample;
            }

            return Mathf.Sqrt(sum / samples.Length);
        }

        /// <summary>
        /// Скидання стану аудіопроцесора.
        /// </summary>
        public void Reset()
        {
            _previousInput = 0f;
            _previousOutput = 0f;

            _noiseFloor = 0.0005f;
            _currentGain = 1f;
            _gateLevel = 0f;
            _voiceHoldTimer = 0f;

            InputRms = 0f;
            FilteredRms = 0f;
            OutputRms = 0f;

            AdaptiveThreshold = 0f;

            VoiceDetected = false;
            IsTransmitting = false;
        }
    }
}