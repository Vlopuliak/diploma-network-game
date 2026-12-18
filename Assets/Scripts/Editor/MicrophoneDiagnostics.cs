#if UNITY_EDITOR
using System;
using System.Text;
using TheCopy.Networking;
using UnityEditor;
using UnityEngine;

// Зберегти в Assets/Editor. Тести доступні поза Play Mode.
public sealed class MicrophoneDiagnostics : EditorWindow
{
    private const int Rate = 11025;
    private const int Block = 550;
    private const string Menu = "Tools/The Copy/";
    private const float Threshold = 0.0015f;
    private const float Gain = 6f;
    private const float Hold = 0.6f;

    [MenuItem(Menu + "Microphone Self Test")]
    public static void RunTests()
    {
        var log = new StringBuilder("MICROPHONE SELF TEST\n");
        int passed = 0;
        int total = 0;
        void Check(bool success, string title)
        {
            total++;
            if (success) passed++;
            log.AppendLine((success ? "PASS  " : "FAIL  ") + title);
        }

        var p = new MicrophoneAudioProcessor(Rate);
        var x = new float[Block];
        bool silent = !p.Process(x, Threshold, Gain, Hold);
        Check(silent && p.OutputRms == 0f, "Silence");

        var random = new System.Random(17);
        bool background = true;
        for (int b = 0; b < 30; b++)
        {
            for (int i = 0; i < Block; i++)
                x[i] = (float)(random.NextDouble() * 2 - 1) * 0.0007f;
            background &= !p.Process(x, Threshold, Gain, Hold) && p.OutputRms < 0.00001f;
        }
        Check(background, "Low background noise");

        p.Reset();
        Array.Clear(x, 0, Block);
        x[45] = 0.8f;
        bool click = p.Process(x, Threshold, Gain, Hold);
        Check(!click && !p.VoiceDetected && p.OutputRms == 0f, "Single impulse during silence");

        p.Reset();
        bool active = true;
        float peak = 0f;
        float quiet = 0f;
        float loud = 0f;
        for (int b = 0; b < 80; b++)
        {
            float amplitude = b < 40 ? 0.035f : 0.95f;
            for (int i = 0; i < Block; i++)
                x[i] = amplitude * (float)Math.Sin(2 * Math.PI * 500 * (b * Block + i) / Rate);
            active &= p.Process(x, Threshold, Gain, Hold) && p.VoiceDetected;
            foreach (float sample in x)
            {
                if (float.IsNaN(sample) || float.IsInfinity(sample)) active = false;
                peak = Mathf.Max(peak, Mathf.Abs(sample));
            }
            if (b == 39) quiet = p.OutputRms;
            if (b == 79) loud = p.OutputRms;
        }
        Check(active, "Continuous 500 Hz tone");
        Check(quiet > 0.08f && quiet < 0.12f && loud > 0.08f && loud < 0.12f &&
              Mathf.Abs(quiet - loud) < 0.015f, $"AGC settled RMS {quiet:F4} / {loud:F4}");
        Check(peak > 0.5f && peak <= 0.90001f, $"Limiter peak {peak:F4}");

        int held = 0;
        for (int b = 0; b < 24; b++)
        {
            Array.Clear(x, 0, Block);
            if (p.Process(x, Threshold, Gain, Hold)) held++;
        }
        Check(held >= 11 && held <= 15 && !p.IsTransmitting && p.GateLevel == 0f,
            $"Hold and release, {held} transmitted blocks after tone");

        p.Reset();
        Check(!p.IsTransmitting && p.GateLevel == 0f && p.CurrentGain == 1f &&
              p.OutputRms == 0f && !p.VoiceDetected, "Reset");

        log.AppendLine($"FINAL RESULT: {(passed == total ? "PASS" : "FAIL")} ({passed}/{total})");
        if (passed == total) Debug.Log(log.ToString());
        else Debug.LogWarning(log.ToString());
    }

    [MenuItem(Menu + "Microphone Live Check")]
    private static void Open()
    {
        var window = GetWindow<MicrophoneDiagnostics>("Тест мікрофона");
        window.minSize = new Vector2(470, 360);
        window.Show();
    }

    private AudioClip clip;
    private string device;
    private double started;
    private string result = "";
    private bool focusTyping;
    private string typing = "";
    private int capturePosition;
    private float threshold = Threshold;
    private float gain = Gain;
    private float hold = Hold;

    private void OnGUI()
    {
        EditorGUILayout.LabelField("Мікрофон • перевірка без мережі", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Три етапи по 4 секунди. Спершу тиша, далі набір на клавіатурі, потім мовлення. " +
            "Запис обробляється в пам’яті. На диск і в мережу звук не передається.", MessageType.Info);
        using (new EditorGUI.DisabledScope(clip != null))
        {
            threshold = EditorGUILayout.Slider("Mic Activation Threshold", threshold, 0.0005f, 0.03f);
            gain = EditorGUILayout.Slider("Mic Boost Gain", gain, 1f, 15f);
            hold = EditorGUILayout.Slider("Voice Hold Duration", hold, 0.2f, 1f);
        }
        if (clip == null)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                EditorGUILayout.HelpBox("Зупини Play Mode перед тестом.", MessageType.Warning);
            else if (GUILayout.Button("Почати локальний тест • 12 секунд", GUILayout.Height(32)))
            {
                GUI.FocusControl(null);
                StartCapture();
            }
            if (!string.IsNullOrEmpty(result))
                EditorGUILayout.HelpBox(result, MessageType.Info);
        }
        else
        {
            EditorGUILayout.LabelField(device);
            int stage = Mathf.Clamp(capturePosition / (Rate * 4), 0, 2);
            string prompt = stage == 0 ? "1. Зберігай тишу" :
                stage == 1 ? "2. Друкуй текст, не говори" : "3. Говори звичайним голосом";
            EditorGUILayout.LabelField(prompt, EditorStyles.boldLabel);
            EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 24),
                capturePosition / (12f * Rate), $"{capturePosition / (float)Rate:F1} / 12 c");
            GUI.SetNextControlName("TryTyping");
            typing = EditorGUILayout.TextField("Поле для набору", typing);
            if (focusTyping && Event.current.type == EventType.Repaint)
            {
                EditorGUI.FocusTextInControl("TryTyping");
                focusTyping = false;
            }
            if (GUILayout.Button("Скасувати")) StopCapture();
        }
    }

    private void StartCapture()
    {
        result = "";
        string[] devices = Microphone.devices;
        if (devices.Length == 0) { result = "Мікрофон недоступний."; return; }
        device = devices[0];
        if (Microphone.IsRecording(device)) { result = "Мікрофон уже записує в Unity."; return; }
        capturePosition = 0;
        focusTyping = true;
        started = EditorApplication.timeSinceStartup;
        clip = Microphone.Start(device, false, 15, Rate);
        if (clip == null) result = "Unity не вдалося почати запис.";
        else if (clip.frequency != Rate)
        {
            result = $"Потрібно {Rate} Гц. Отримано {clip.frequency} Гц.";
            StopCapture();
        }
    }

    private void Update()
    {
        if (clip == null) return;
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            StopCapture();
            return;
        }
        capturePosition = Microphone.GetPosition(device);
        if (capturePosition >= Rate * 12)
        {
            try
            {
                int channels = clip.channels;
                var input = new float[Rate * 12 * channels];
                result = clip.GetData(input, 0) ? Analyze(input, channels) : "Не вдалося прочитати запис.";
            }
            finally { StopCapture(); }
        }
        else if (EditorApplication.timeSinceStartup - started > 16)
        {
            result = "Не отримано 12 секунд звуку. Перевір доступ до мікрофона.";
            StopCapture();
        }
        Repaint();
    }

    private string Analyze(float[] input, int channels)
    {
        var p = new MicrophoneAudioProcessor(Rate);
        var x = new float[Block];
        int[] detected = new int[3], sent = new int[3], count = new int[3];
        double[] raw = new double[3], processed = new double[3];
        for (int offset = 0; offset + Block <= Rate * 12; offset += Block)
        {
            for (int i = 0; i < Block; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += input[(offset + i) * channels + c];
                x[i] = sum / channels;
            }
            bool send = p.Process(x, threshold, gain, hold);
            int stage = offset / (Rate * 4);
            int within = offset % (Rate * 4);
            // Залишаємо час на реакцію людини при зміні підказки.
            if (within < Rate || within + Block > Rate * 3.8f) continue;
            count[stage]++;
            if (p.VoiceDetected) detected[stage]++;
            if (send) sent[stage]++;
            raw[stage] += p.InputRms * p.InputRms;
            processed[stage] += p.OutputRms * p.OutputRms;
        }
        var report = new StringBuilder(device + "\n");
        string[] names = { "Тиша", "Клавіатура", "Голос" };
        for (int j = 0; j < 3; j++)
        {
            double before = Math.Sqrt(raw[j] / count[j]);
            double after = Math.Sqrt(processed[j] / count[j]);
            report.AppendLine($"{names[j]} • активація {100f * detected[j] / count[j]:F0}%," +
                $" передача {100f * sent[j] / count[j]:F0}%, RMS {before:F5} → {after:F5}");
        }
        report.Append("Активація — частка блоків, розпізнаних як голос. Передача включає паузи між словами.");
        if (raw[2] <= 1e-10) report.Append("\nУ третьому етапі немає вхідного звуку.");
        Debug.Log(report.ToString());
        return report.ToString();
    }

    private void StopCapture()
    {
        typing = "";
        if (clip == null) return;
        if (Microphone.IsRecording(device)) Microphone.End(device);
        DestroyImmediate(clip);
        clip = null;
    }

    private void OnDisable() => StopCapture();
}
#endif
