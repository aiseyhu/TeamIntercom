using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace TeamIntercom.Services
{
    public class HotkeyConfig
    {
        public bool UseControl { get; set; } = false;
        public bool UseShift { get; set; } = false;
        public bool UseAlt { get; set; } = true; // Default Alt
        public bool UseWindows { get; set; } = false;
        public int VirtualKey { get; set; } = 0xA4; // VK_LMENU (Left Alt)

        public string DisplayString
        {
            get
            {
                var parts = new List<string>();
                if (UseControl) parts.Add("Ctrl");
                if (UseShift) parts.Add("Shift");
                if (UseAlt) parts.Add("Alt");
                if (UseWindows) parts.Add("Win");

                parts.Add(GetKeyName(VirtualKey));
                return string.Join(" + ", parts);
            }
        }

        public static string GetKeyName(int vkCode)
        {
            try
            {
                Key key = KeyInterop.KeyFromVirtualKey(vkCode);
                return key.ToString();
            }
            catch
            {
                return $"Key(0x{vkCode:X})";
            }
        }
    }

    public class HotkeyService : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_ID = 9000;

        // Modifiers
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;

        private const int VK_SHIFT = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        public event Action? HotkeyDown;
        public event Action? HotkeyUp;
        public event Action<HotkeyConfig>? OnHotkeyRecorded;

        private IntPtr _hWnd = IntPtr.Zero;
        private HotkeyConfig _config = new();
        private bool _isPressed = false;
        private bool _isRecordingConfig = false;
        private readonly DispatcherTimer _pollTimer;

        public bool IsRecording => _isRecordingConfig;

        public HotkeyConfig Config
        {
            get => _config;
            set
            {
                _config = value;
                RegisterGlobalHotkey();
            }
        }

        public HotkeyService()
        {
            _pollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _pollTimer.Tick += PollTimer_Tick;
        }

        public void Initialize(IntPtr hWnd)
        {
            _hWnd = hWnd;
            RegisterGlobalHotkey();
        }

        public void StartRecording()
        {
            _isRecordingConfig = true;
            UnregisterGlobalHotkey();
            ResetState();
        }

        public void HandleKeyDownForRecording(System.Windows.Input.KeyEventArgs e)
        {
            if (!_isRecordingConfig) return;

            // Extract virtual key code
            int vkKey = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);

            // Exclude modifier-only presses as the primary key
            bool isModifier = vkKey == 0x10 || vkKey == 0x11 || vkKey == 0x12 || 
                              vkKey == 0x5B || vkKey == 0x5C || 
                              vkKey == 0xA0 || vkKey == 0xA1 || 
                              vkKey == 0xA2 || vkKey == 0xA3 || 
                              vkKey == 0xA4 || vkKey == 0xA5;

            if (!isModifier && vkKey > 0)
            {
                var newConfig = new HotkeyConfig
                {
                    UseControl = (Keyboard.Modifiers & ModifierKeys.Control) != 0,
                    UseShift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0,
                    UseAlt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0,
                    UseWindows = (Keyboard.Modifiers & ModifierKeys.Windows) != 0,
                    VirtualKey = vkKey
                };

                _isRecordingConfig = false;
                OnHotkeyRecorded?.Invoke(newConfig);
            }
        }

        public void HandleHotkeyMessage(int id)
        {
            if (id == HOTKEY_ID && !_isPressed && !_isRecordingConfig)
            {
                _isPressed = true;
                HotkeyDown?.Invoke();
                _pollTimer.Start();
            }
        }

        private void PollTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isPressed) return;

            // Check if key or modifiers are released
            bool isPrimaryPressed = (GetAsyncKeyState(_config.VirtualKey) & 0x8000) != 0;
            bool isCtrlPressed = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool isShiftPressed = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool isAltPressed = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool isWinPressed = ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) || ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0);

            bool modifiersMatch = 
                (!_config.UseControl || isCtrlPressed) &&
                (!_config.UseShift || isShiftPressed) &&
                (!_config.UseAlt || isAltPressed) &&
                (!_config.UseWindows || isWinPressed);

            if (!isPrimaryPressed || !modifiersMatch)
            {
                ResetState();
            }
        }

        public void ResetState()
        {
            if (_isPressed)
            {
                _isPressed = false;
                _pollTimer.Stop();
                HotkeyUp?.Invoke();
            }
        }

        private void RegisterGlobalHotkey()
        {
            if (_hWnd == IntPtr.Zero || _isRecordingConfig) return;

            UnregisterGlobalHotkey();

            uint modifiers = MOD_NOREPEAT;
            if (_config.UseControl) modifiers |= MOD_CONTROL;
            if (_config.UseShift) modifiers |= MOD_SHIFT;
            if (_config.UseAlt) modifiers |= MOD_ALT;
            if (_config.UseWindows) modifiers |= MOD_WIN;

            try
            {
                RegisterHotKey(_hWnd, HOTKEY_ID, modifiers, (uint)_config.VirtualKey);
            }
            catch
            {
                // Ignore registration failures (e.g. key already in use)
            }
        }

        private void UnregisterGlobalHotkey()
        {
            if (_hWnd != IntPtr.Zero)
            {
                try
                {
                    UnregisterHotKey(_hWnd, HOTKEY_ID);
                }
                catch { }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public void Dispose()
        {
            _pollTimer.Stop();
            UnregisterGlobalHotkey();
            GC.SuppressFinalize(this);
        }

        ~HotkeyService()
        {
            UnregisterGlobalHotkey();
        }
    }
}
