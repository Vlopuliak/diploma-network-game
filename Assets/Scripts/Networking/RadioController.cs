using UnityEngine;
using Unity.Netcode;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace TheCopy.Networking
{
    /// <summary>
    /// Керування станом портативної рації
    /// та вибором радіоканалів гравця.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkObject))]
    public class RadioController : NetworkBehaviour
    {
        [Header("1. Налаштування рації")]

        [Tooltip("Початковий радіоканал")]
        [Range(1, 8)]
        [SerializeField]
        private int startingChannel = 1;

        [Tooltip("Дозволити керування рацією")]
        [SerializeField]
        private bool controlsEnabled = true;

        [Header("2. Діагностика рації")]

        [SerializeField]
        private bool isRadioRaised;

        [SerializeField]
        private int currentChannel = 1;

        [SerializeField]
        private string currentFrequency = "446.00625 MHz";

        [SerializeField]
        private bool isPushToTalkHeld;

        // Кількість доступних каналів.
        public const int ChannelCount = 8;

        // Частоти є позначеннями ігрових каналів.
        private static readonly string[] Frequencies =
        {
            "446.00625 MHz",
            "446.01875 MHz",
            "446.03125 MHz",
            "446.04375 MHz",
            "446.05625 MHz",
            "446.06875 MHz",
            "446.08125 MHz",
            "446.09375 MHz"
        };

        // Мережева синхронізація каналу.
        private NetworkVariable<byte> _networkChannel =
            new NetworkVariable<byte>(
                1,
                NetworkVariableReadPermission.Everyone,
                NetworkVariableWritePermission.Owner
            );

        // Властивості для інших компонентів.
        public int CurrentChannel =>
            Mathf.Clamp((int)_networkChannel.Value, 1, ChannelCount);

        public string CurrentFrequency =>
            Frequencies[CurrentChannel - 1];

        public bool IsRadioRaised =>
            isRadioRaised;

        public bool IsPushToTalkHeld =>
            isPushToTalkHeld;


        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _networkChannel.OnValueChanged +=
                OnChannelChanged;

            if (IsOwner)
            {
                _networkChannel.Value = (byte)Mathf.Clamp(
                    startingChannel,
                    1,
                    ChannelCount
                );
            }

            UpdateDiagnostics();

            if (IsOwner)
            {
                Debug.Log(
                    $"[Radio] Рацію активовано. " +
                    $"Канал: {CurrentChannel:00}. " +
                    $"Частота: {CurrentFrequency}"
                );
            }
        }


        public override void OnNetworkDespawn()
        {
            _networkChannel.OnValueChanged -=
                OnChannelChanged;

            isRadioRaised = false;
            isPushToTalkHeld = false;

            base.OnNetworkDespawn();
        }


        private void Update()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }

            if (!controlsEnabled || Time.timeScale <= 0f)
            {
                isRadioRaised = false;
                isPushToTalkHeld = false;
                return;
            }

            isPushToTalkHeld = IsTransmitHeld();

            // Підняття або опускання рації.
            if (IsRadioTogglePressed())
            {
                ToggleRadio();
            }

            if (!isRadioRaised)
            {
                return;
            }

            // Закриття режиму налаштування.
            if (IsCancelPressed())
            {
                LowerRadio();
                return;
            }

            // Перемикання каналу під час передачі
            // тимчасово заборонене.
            if (isPushToTalkHeld)
            {
                return;
            }

            float scroll = GetScrollInput();

            if (scroll > 0f)
            {
                NextChannel();
            }
            else if (scroll < 0f)
            {
                PreviousChannel();
            }
        }


        /// <summary>
        /// Перемикання стану рації.
        /// </summary>
        public void ToggleRadio()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }

            isRadioRaised = !isRadioRaised;

            Debug.Log(
                isRadioRaised
                    ? "[Radio] Рацію піднято."
                    : "[Radio] Рацію опущено."
            );
        }


        public void RaiseRadio()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }

            isRadioRaised = true;
        }


        public void LowerRadio()
        {
            if (!IsSpawned || !IsOwner)
            {
                return;
            }

            isRadioRaised = false;
        }


        /// <summary>
        /// Перехід до наступного каналу.
        /// Після восьмого каналу повертаємося до першого.
        /// </summary>
        public void NextChannel()
        {
            int next = CurrentChannel + 1;

            if (next > ChannelCount)
            {
                next = 1;
            }

            SetChannel(next);
        }


        /// <summary>
        /// Перехід до попереднього каналу.
        /// </summary>
        public void PreviousChannel()
        {
            int previous = CurrentChannel - 1;

            if (previous < 1)
            {
                previous = ChannelCount;
            }

            SetChannel(previous);
        }


        /// <summary>
        /// Встановлення конкретного радіоканалу.
        /// </summary>
        public void SetChannel(int channel)
        {
            if (!IsSpawned || !IsOwner ||
                !controlsEnabled || isPushToTalkHeld)
            {
                return;
            }

            int validChannel = Mathf.Clamp(
                channel,
                1,
                ChannelCount
            );

            if (validChannel == CurrentChannel)
            {
                return;
            }

            _networkChannel.Value = (byte)validChannel;
        }


        /// <summary>
        /// Перевірка збігу каналів двох рацій.
        /// </summary>
        public bool IsSameChannel(
            RadioController otherRadio)
        {
            if (otherRadio == null ||
                !IsSpawned ||
                !otherRadio.IsSpawned)
            {
                return false;
            }

            return CurrentChannel ==
                   otherRadio.CurrentChannel;
        }


        /// <summary>
        /// Реакція на мережеву зміну каналу.
        /// </summary>
        private void OnChannelChanged(
            byte previousChannel,
            byte newChannel)
        {
            UpdateDiagnostics();

            if (IsOwner)
            {
                Debug.Log(
                    $"[Radio] Канал змінено: " +
                    $"CH {CurrentChannel:00} | " +
                    $"{CurrentFrequency}"
                );
            }
        }


        private void UpdateDiagnostics()
        {
            currentChannel = CurrentChannel;
            currentFrequency = CurrentFrequency;
        }


        // ========================================
        // КЕРУВАННЯ РАЦІЄЮ
        // ========================================

        private static bool IsRadioTogglePressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null &&
                   Keyboard.current.rKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.R);
#endif
        }


        private static bool IsTransmitHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null &&
                   Keyboard.current.tKey.isPressed;
#else
            return Input.GetKey(KeyCode.T);
#endif
        }


        private static bool IsCancelPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null &&
                   Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }


        private static float GetScrollInput()
        {
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current == null)
            {
                return 0f;
            }

            return Mouse.current.scroll.ReadValue().y;
#else
            return Input.mouseScrollDelta.y;
#endif
        }
    }
}