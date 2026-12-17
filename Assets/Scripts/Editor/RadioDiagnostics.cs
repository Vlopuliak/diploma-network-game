
using System;
using System.Text;
using UnityEngine;
using UnityEditor;
using TheCopy.Networking;

public static class RadioDiagnostics
{
    // Параметри контрольного аудіосигналу.
    private const int SampleRate = 11025;
    private const int ChunkSamples = 550;
    private const int WindowSamples = 110;
    private const int TestBlocks = 600;
    private const double Frequency = 500.0;

    // Поріг RMS для виявлення приглушених
    // ділянок контрольного голосового сигналу.
    private const double SilenceThreshold = 0.12;

    private struct TestResult
    {
        public float Quality;
        public double SignalRms;
        public double NoiseRms;
        public double ThirdHarmonicPercent;
        public int Dropouts;
    }

    [MenuItem("Tools/The Copy/Radio Self Test")]
    public static void RunTests()
    {
        TestResult strong = TestProcessor(1.0f);
        TestResult medium = TestProcessor(0.6f);
        TestResult weak = TestProcessor(0.2f);
        TestResult lost = TestProcessor(0.0f);

        bool noisePassed =
            strong.NoiseRms < 0.00001 &&
            medium.NoiseRms > strong.NoiseRms &&
            weak.NoiseRms > medium.NoiseRms;

        bool distortionPassed =
            strong.ThirdHarmonicPercent > 0.1 &&
            weak.ThirdHarmonicPercent >
            strong.ThirdHarmonicPercent;

        bool dropoutPassed =
            strong.Dropouts == 0 &&
            medium.Dropouts == 0 &&
            weak.Dropouts > 0;

        bool lostSignalPassed =
            lost.SignalRms < 0.00001 &&
            lost.NoiseRms < 0.00001;

        bool allPassed =
            noisePassed &&
            distortionPassed &&
            dropoutPassed &&
            lostSignalPassed;

        StringBuilder report = new StringBuilder();

        report.AppendLine(
            "========== RADIO DIAGNOSTICS ==========");

        report.AppendLine(
            "Duration per signal test: " +
            (TestBlocks * ChunkSamples /
             (float)SampleRate).ToString("F2") + " s");

        AppendResult(report, strong);
        AppendResult(report, medium);
        AppendResult(report, weak);
        AppendResult(report, lost);

        report.AppendLine();
        report.AppendLine("========== RESULTS ==========");

        report.AppendLine(
            "Dynamic noise: " + Status(noisePassed));

        report.AppendLine(
            "Nonlinear distortion: " +
            Status(distortionPassed));

        report.AppendLine(
            "Signal dropouts: " + Status(dropoutPassed));

        report.AppendLine(
            "Complete signal loss: " +
            Status(lostSignalPassed));

        report.AppendLine();
        report.AppendLine(
            "FINAL RESULT: " + Status(allPassed));

        if (allPassed)
        {
            Debug.Log(report.ToString());
        }
        else
        {
            Debug.LogWarning(report.ToString());
        }
    }

    private static TestResult TestProcessor(float quality)
    {
        RadioAudioProcessor processor =
            new RadioAudioProcessor(SampleRate);

        float[] samples = new float[ChunkSamples];

        double signalEnergy = 0.0;
        double windowEnergy = 0.0;

        double fundamentalSin = 0.0;
        double fundamentalCos = 0.0;

        double harmonicSin = 0.0;
        double harmonicCos = 0.0;

        int sampleIndex = 0;
        int windowCount = 0;
        int quietWindows = 0;
        int dropoutCount = 0;

        // Генерація та обробка контрольного сигналу.
        for (int block = 0; block < TestBlocks; block++)
        {
            for (int i = 0; i < ChunkSamples; i++)
            {
                double phase =
                    2.0 * Math.PI * Frequency *
                    (sampleIndex + i) / SampleRate;

                samples[i] =
                    (float)(0.55 * Math.Sin(phase));
            }

            processor.Process(samples, quality);

            for (int i = 0; i < ChunkSamples; i++)
            {
                double value = samples[i];

                double phase =
                    2.0 * Math.PI * Frequency *
                    sampleIndex / SampleRate;

                signalEnergy += value * value;
                windowEnergy += value * value;

                // Вимірювання основної частоти
                // та третьої гармоніки.
                fundamentalSin +=
                    value * Math.Sin(phase);

                fundamentalCos +=
                    value * Math.Cos(phase);

                harmonicSin +=
                    value * Math.Sin(3.0 * phase);

                harmonicCos +=
                    value * Math.Cos(3.0 * phase);

                sampleIndex++;
                windowCount++;

                // Аналіз коротких ділянок сигналу.
                if (windowCount >= WindowSamples)
                {
                    double rms = Math.Sqrt(
                        windowEnergy / windowCount);

                    if (rms < SilenceThreshold)
                    {
                        quietWindows++;

                        // Реєструємо переривання,
                        // якщо воно триває близько 50 мс.
                        if (quietWindows == 5 &&
                            quality > 0f)
                        {
                            dropoutCount++;
                        }
                    }
                    else
                    {
                        quietWindows = 0;
                    }

                    windowEnergy = 0.0;
                    windowCount = 0;
                }
            }
        }

        double fundamental = Math.Sqrt(
            fundamentalSin * fundamentalSin +
            fundamentalCos * fundamentalCos);

        double thirdHarmonic = Math.Sqrt(
            harmonicSin * harmonicSin +
            harmonicCos * harmonicCos);

        // Окреме вимірювання шуму:
        // на вхід подається цифрова тиша.
        RadioAudioProcessor noiseProcessor =
            new RadioAudioProcessor(SampleRate);

        double noiseEnergy = 0.0;
        int noiseSamples = 0;

        for (int block = 0; block < 100; block++)
        {
            Array.Clear(samples, 0, samples.Length);

            noiseProcessor.Process(samples, quality);

            for (int i = 0; i < samples.Length; i++)
            {
                noiseEnergy += samples[i] * samples[i];
                noiseSamples++;
            }
        }

        return new TestResult
        {
            Quality = quality,

            SignalRms = Math.Sqrt(
                signalEnergy / sampleIndex),

            NoiseRms = Math.Sqrt(
                noiseEnergy / noiseSamples),

            ThirdHarmonicPercent =
                100.0 * thirdHarmonic /
                Math.Max(0.000000001, fundamental),

            Dropouts = dropoutCount
        };
    }

    private static void AppendResult(
        StringBuilder report,
        TestResult result)
    {
        report.AppendLine();

        report.AppendLine(
            "--- Quality: " +
            (result.Quality * 100f).ToString("F0") +
            "% ---");

        report.AppendLine(
            "Signal RMS: " +
            result.SignalRms.ToString("F6"));

        report.AppendLine(
            "Noise RMS: " +
            result.NoiseRms.ToString("F6"));

        report.AppendLine(
            "Third harmonic: " +
            result.ThirdHarmonicPercent.ToString("F3") +
            "%");

        report.AppendLine(
            "Detected dropouts: " +
            result.Dropouts);
    }

    private static string Status(bool passed)
    {
        return passed ? "PASS" : "FAIL";
    }
}
