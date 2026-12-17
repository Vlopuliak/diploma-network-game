
using UnityEngine;

namespace TheCopy.Networking
{
    /// <summary>
    /// Математична модель якості радіозв'язку
    /// з урахуванням відстані та матеріальних перешкод.
    /// </summary>
    public static class RadioSignalModel
    {
        // Опорна відстань у метрах.
        public const float ReferenceDistance = 1f;

        // Показник загасання сигналу з відстанню.
        public const float PathLossExponent = 2f;

        // Допустимий бюджет додаткових втрат сигналу, дБ.
        public const float SignalBudgetDb = 50f;

        // Діапазон поступового погіршення сигналу, дБ.
        public const float QualityRangeDb = 30f;

        /// <summary>
        /// Обчислення втрат сигналу через відстань.
        /// </summary>
        public static float CalculateDistanceLoss(
            float distance)
        {
            float safeDistance = Mathf.Max(
                distance, ReferenceDistance);

            return 10f * PathLossExponent *
                Mathf.Log10(
                    safeDistance / ReferenceDistance);
        }

        /// <summary>
        /// Сумарні втрати від відстані та перешкод.
        /// </summary>
        public static float CalculateTotalLoss(
            float distance,
            float obstacleLossDb)
        {
            return CalculateDistanceLoss(distance)
                + Mathf.Max(0f, obstacleLossDb);
        }

        /// <summary>
        /// Нормалізована якість сигналу від 0 до 1.
        /// </summary>
        public static float CalculateSignalQuality(
            float distance,
            float obstacleLossDb)
        {
            float totalLoss = CalculateTotalLoss(
                distance, obstacleLossDb);

            float signalMargin =
                SignalBudgetDb - totalLoss;

            return Mathf.Clamp01(
                signalMargin / QualityRangeDb);
        }

        /// <summary>
        /// Коефіцієнт гучності голосу.
        /// </summary>
        public static float CalculateVoiceGain(
            float quality)
        {
            return Mathf.Clamp01(quality);
        }

        /// <summary>
        /// Амплітуда шуму радіоканалу.
        /// </summary>
        public static float CalculateNoiseGain(
            float quality)
        {
            return 0.12f *
                (1f - Mathf.Clamp01(quality));
        }

        /// <summary>
        /// Частота зрізу голосового фільтра, Гц.
        /// </summary>
        public static float CalculateCutoffFrequency(
            float quality)
        {
            return Mathf.Lerp(
                700f,
                2200f,
                Mathf.Clamp01(quality));
        }
    }
}
