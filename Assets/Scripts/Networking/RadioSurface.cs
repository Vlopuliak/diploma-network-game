
using UnityEngine;
using TheCopy.Shared;

namespace TheCopy.Networking
{
    /// <summary>
    /// Визначає втрати радіосигналу при
    /// проходженні через матеріальну перешкоду.
    /// </summary>
    [DisallowMultipleComponent]
    public class RadioSurface : MonoBehaviour
    {
        [Header("Матеріал радіоперешкоди")]
        [SerializeField]
        private AcousticMaterialType materialType =
            AcousticMaterialType.Concrete;

        [Header("Індивідуальні параметри")]
        [Tooltip("Використовувати власне значення втрат")]
        [SerializeField]
        private bool useCustomLoss = false;

        [Tooltip("Втрати радіосигналу в децибелах")]
        [Range(0f, 50f)]
        [SerializeField]
        private float customLossDb = 12f;

        /// <summary>
        /// Тип матеріалу поточної перешкоди.
        /// </summary>
        public AcousticMaterialType MaterialType
            => materialType;

        /// <summary>
        /// Повертає втрати для конкретного об'єкта.
        /// </summary>
        public float GetLossDb()
        {
            if (useCustomLoss)
            {
                return Mathf.Clamp(customLossDb, 0f, 50f);
            }

            return GetMaterialLossDb(materialType);
        }

        /// <summary>
        /// Початкові коефіцієнти втрат радіосигналу
        /// для різних матеріалів ігрового середовища.
        /// </summary>
        public static float GetMaterialLossDb(
            AcousticMaterialType material)
        {
            switch (material)
            {
                case AcousticMaterialType.Concrete:
                    return 12f;

                case AcousticMaterialType.Wood:
                    return 3f;

                case AcousticMaterialType.Glass:
                    return 4f;

                case AcousticMaterialType.Metal:
                    return 18f;

                case AcousticMaterialType.AcousticFoam:
                    return 1f;

                case AcousticMaterialType.Tile:
                    return 4f;

                case AcousticMaterialType.Brick:
                    return 8f;

                default:
                    return 6f;
            }
        }
    }
}
