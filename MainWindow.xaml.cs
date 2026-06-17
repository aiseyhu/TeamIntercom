using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.Wave;
using TeamIntercom.Services;

// Resolve WinForms vs WPF ambiguities
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;

namespace TeamIntercom
{
    public partial class MainWindow : Window
    {
        private AudioService? _audioService;
        private NetworkService? _networkService;
        private HotkeyService? _hotkeyService;
        private TrayService? _trayService;

        private bool _isTransmitting = false;
        private bool _isMuted = false;
        private bool _isLoopback = false;
        private bool _isExiting = false;

        private DispatcherTimer? _receiveActiveTimer;
        private HotkeyConfig _hotkeyConfig = new();

        public MainWindow()
        {
            InitializeComponent();
            
            _receiveActiveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _receiveActiveTimer.Tick += ReceiveActiveTimer_Tick;

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            PreviewKeyDown += MainWindow_PreviewKeyDown;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                var helper = new WindowInteropHelper(this);
                var source = HwndSource.FromHwnd(helper.Handle);
                source.AddHook(HwndHook);

                // Initialize hotkey handle
                _hotkeyService?.Initialize(helper.Handle);
            }
            catch (Exception ex)
            {
                HandleError($"Failed to hook window messages: {ex.Message}");
            }
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312) // WM_HOTKEY
            {
                int id = wParam.ToInt32();
                _hotkeyService?.HandleHotkeyMessage(id);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (_hotkeyService != null && _hotkeyService.IsRecording)
            {
                _hotkeyService.HandleKeyDownForRecording(e);
                e.Handled = true;
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // 1. Initialize Services
                _audioService = new AudioService();
                _networkService = new NetworkService();
                _hotkeyService = new HotkeyService();
                _trayService = new TrayService(this);

                // Setup Status GUID
                StatusSubText.Text = $"ID: {_networkService.ClientGuid.ToString()[..4].ToUpper()}";

                // 2. Wire up Audio Service Events
                _audioService.AudioDataAvailable += AudioService_AudioDataAvailable;
                _audioService.OnAudioError += HandleError;

                // 3. Wire up Network Service Events
                _networkService.AudioReceived += NetworkService_AudioReceived;
                _networkService.OnNetworkError += HandleError;

                // 4. Wire up Hotkey Service Events
                _hotkeyService.HotkeyDown += HotkeyService_HotkeyDown;
                _hotkeyService.HotkeyUp += HotkeyService_HotkeyUp;
                _hotkeyService.OnHotkeyRecorded += HotkeyService_OnHotkeyRecorded;

                // Setup default hotkey config (Left Alt)
                _hotkeyConfig = new HotkeyConfig { UseAlt = true, VirtualKey = 0xA4 };
                
                // Initialize the hook if handle already available
                var helper = new WindowInteropHelper(this);
                if (helper.Handle != IntPtr.Zero)
                {
                    _hotkeyService.Initialize(helper.Handle);
                }
                
                _hotkeyService.Config = _hotkeyConfig;
                HotkeyDisplay.Text = _hotkeyConfig.DisplayString;

                // 5. Wire up Tray Service Events
                _trayService.OnOpenRequested += () => { };
                _trayService.OnExitRequested += ShutdownApplication;
                _trayService.OnMuteToggled += (muted) => _isMuted = muted;

                // 6. Ensure WAV notification file is converted on development machine
                EnsureNotificationWav();

                // 7. Populate UI Dropdowns
                PopulateDevices();
                PopulateNetworkInterfaces();

                // 8. Start Network Listener
                ApplyNetworkSettings();

                UpdateStatusUI();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Initialization Error: {ex.Message}", "Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void EnsureNotificationWav()
        {
            try
            {
                string mp3Path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notification.mp3");
                if (!File.Exists(mp3Path)) mp3Path = "notification.mp3";

                string wavPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notification.wav");

                if (File.Exists(mp3Path) && !File.Exists(wavPath))
                {
                    // Convert Mp3 to Wav (16kHz, 16-bit Mono) using MediaFoundationresampler on host dev machine
                    using (var reader = new AudioFileReader(mp3Path))
                    {
                        var outFormat = new WaveFormat(16000, 16, 1);
                        using (var resampler = new MediaFoundationResampler(reader, outFormat))
                        {
                            WaveFileWriter.CreateWaveFile(wavPath, resampler);
                        }
                    }
                }
            }
            catch
            {
                // Silent catch: if this machine doesn't have MediaFoundation, it won't crash on startup.
                // It will just fail to convert (but the publish artifact folder will already have the WAV converted by the host).
            }
        }

        private void PopulateDevices()
        {
            if (_audioService == null) return;

            var inputs = _audioService.GetInputDevices();
            InputDeviceCombo.ItemsSource = inputs;
            InputDeviceCombo.SelectedIndex = 0;

            var outputs = _audioService.GetOutputDevices();
            OutputDeviceCombo.ItemsSource = outputs;
            OutputDeviceCombo.SelectedIndex = 0;
        }

        private void PopulateNetworkInterfaces()
        {
            var interfaces = NetworkService.GetNetworkInterfaces();
            NetworkInterfaceCombo.ItemsSource = interfaces;
            if (interfaces.Count > 0)
            {
                NetworkInterfaceCombo.SelectedIndex = 0;
            }
            else
            {
                StatusBarText.Text = "No active network adapters found!";
                StatusBarText.Foreground = Brushes.Tomato;
            }
        }

        private void ApplyNetworkSettings()
        {
            if (_networkService == null) return;

            if (NetworkInterfaceCombo.SelectedItem is NetworkInterfaceInfo selectedInterface)
            {
                string multicastIp = MulticastIpText.Text.Trim();
                if (!int.TryParse(PortText.Text.Trim(), out int port) || port < 1024 || port > 65535)
                {
                    HandleError("Port must be a number between 1024 and 65535.");
                    return;
                }

                _networkService.Start(selectedInterface.IPAddress, multicastIp, port);

                if (_networkService.IsListening)
                {
                    StatusBarText.Text = $"Bound to {selectedInterface.IPAddress}:{port}";
                    StatusBarText.Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x92, 0x9A));
                }
            }
            else
            {
                HandleError("No network interface selected.");
            }
        }

        private void StartTransmitting()
        {
            if (_isTransmitting || _audioService == null) return;

            _isTransmitting = true;
            UpdateStatusUI();

            _audioService.StartRecording();
        }

        private void StopTransmitting()
        {
            if (!_isTransmitting || _audioService == null) return;

            _isTransmitting = false;
            UpdateStatusUI();

            _audioService.StopRecording();
        }

        private void AudioService_AudioDataAvailable(byte[] audioData)
        {
            if (_isLoopback)
            {
                _audioService?.PlayAudio(audioData);
            }
            else
            {
                _networkService?.SendAudio(audioData);
            }
        }

        private void NetworkService_AudioReceived(byte[] audioData)
        {
            if (_isMuted || _isTransmitting) return;

            _audioService?.PlayAudio(audioData);

            Dispatcher.Invoke(() =>
            {
                _receiveActiveTimer?.Stop();
                _receiveActiveTimer?.Start();

                StatusText.Text = "● Voice Incoming";
                StatusBanner.Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x2A, 0x36));
                StatusBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0xAD, 0xB5));
                StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xAD, 0xB5));
                SpeakBtnSubtext.Text = "Line Active";
            });
        }

        private void ReceiveActiveTimer_Tick(object? sender, EventArgs e)
        {
            _receiveActiveTimer?.Stop();
            UpdateStatusUI();
        }

        private void UpdateStatusUI()
        {
            Dispatcher.Invoke(() =>
            {
                if (_isTransmitting)
                {
                    StatusText.Text = "● Transmitting...";
                    StatusBanner.Background = new SolidColorBrush(Color.FromRgb(0x32, 0x1A, 0x1E));
                    StatusBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE9, 0x45, 0x60));
                    StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xE9, 0x45, 0x60));

                    SpeakBtnSubtext.Text = "Release to Stop";
                    SpeakBtn.Background = new SolidColorBrush(Color.FromRgb(0xE9, 0x45, 0x60));
                    SpeakBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                    SpeakBtn.Foreground = Brushes.White;
                }
                else
                {
                    StatusText.Text = "● Service Listening";
                    StatusBanner.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x2E, 0x2A));
                    StatusBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x54, 0x4A));
                    StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x52, 0xE3, 0xC2));

                    SpeakBtnSubtext.Text = $"Hold or press {_hotkeyConfig.DisplayString}";
                    SpeakBtn.ClearValue(BackgroundProperty);
                    SpeakBtn.ClearValue(BorderBrushProperty);
                    SpeakBtn.ClearValue(ForegroundProperty);
                }
            });
        }

        private void HotkeyService_HotkeyDown()
        {
            Dispatcher.Invoke(StartTransmitting);
        }

        private void HotkeyService_HotkeyUp()
        {
            Dispatcher.Invoke(StopTransmitting);
        }

        private void HotkeyService_OnHotkeyRecorded(HotkeyConfig newConfig)
        {
            Dispatcher.Invoke(() =>
            {
                _hotkeyConfig = newConfig;
                _hotkeyService!.Config = _hotkeyConfig;
                HotkeyDisplay.Text = _hotkeyConfig.DisplayString;
                RecordHotkeyBtn.Content = "Record Hotkey";
                RecordHotkeyBtn.IsEnabled = true;
                UpdateStatusUI();
            });
        }

        private void InputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (InputDeviceCombo.SelectedItem is AudioDevice device)
            {
                _audioService?.SetInputDevice(device.Index);
            }
        }

        private void OutputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OutputDeviceCombo.SelectedItem is AudioDevice device)
            {
                _audioService?.SetOutputDevice(device.Index);
            }
        }

        private void NetworkInterfaceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyNetworkSettings();
        }

        private void ApplyNetworkBtn_Click(object sender, RoutedEventArgs e)
        {
            ApplyNetworkSettings();
        }

        private void RecordHotkeyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_hotkeyService == null) return;
            
            RecordHotkeyBtn.IsEnabled = false;
            RecordHotkeyBtn.Content = "Listening...";
            HotkeyDisplay.Text = "Press keys...";
            _hotkeyService.StartRecording();
        }

        private void SpeakBtn_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            StartTransmitting();
        }

        private void SpeakBtn_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            StopTransmitting();
        }

        private void LoopbackCheck_Changed(object sender, RoutedEventArgs e)
        {
            _isLoopback = LoopbackCheck.IsChecked ?? false;
            if (_isLoopback)
            {
                StatusBarText.Text = "Local loopback active (offline testing mode).";
                StatusBarText.Foreground = Brushes.Gold;
            }
            else
            {
                ApplyNetworkSettings();
            }
        }

        private void ToggleSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SettingsCard.Visibility == Visibility.Collapsed)
            {
                SettingsCard.Visibility = Visibility.Visible;
                WalkieTalkieWindow.Height = 660;
                ToggleSettingsBtn.Content = "⚙ Hide Settings";
            }
            else
            {
                SettingsCard.Visibility = Visibility.Collapsed;
                WalkieTalkieWindow.Height = 350;
                ToggleSettingsBtn.Content = "⚙ Settings";
            }
        }

        private void RingBtn_Click(object sender, RoutedEventArgs e)
        {
            PlayAlertSound();
        }

        private void PlayAlertSound()
        {
            Task.Run(() =>
            {
                try
                {
                    // Prefer notification.wav (which does not require MediaFoundation and plays natively on any Windows)
                    string filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notification.wav");
                    if (!File.Exists(filePath))
                    {
                        filePath = "notification.wav";
                    }

                    // Fallback to MP3 only if WAV is not created yet
                    bool isWav = true;
                    if (!File.Exists(filePath))
                    {
                        isWav = false;
                        filePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "notification.mp3");
                        if (!File.Exists(filePath))
                        {
                            filePath = "notification.mp3";
                        }
                    }

                    if (!File.Exists(filePath))
                    {
                        HandleError("Notification audio file not found.");
                        return;
                    }

                    Dispatcher.Invoke(() =>
                    {
                        StatusBarText.Text = "Transmitting Ring Alert...";
                        StatusBarText.Foreground = Brushes.Gold;
                        RingBtn.IsEnabled = false;
                        SpeakBtn.IsEnabled = false;
                    });

                    if (isWav)
                    {
                        // Play WAV (fully managed, no MediaFoundation DLLs required)
                        using (var reader = new WaveFileReader(filePath))
                        {
                            byte[] buffer = new byte[3200]; // 100ms chunk
                            int bytesRead;
                            while ((bytesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                byte[] chunk = new byte[bytesRead];
                                Buffer.BlockCopy(buffer, 0, chunk, 0, bytesRead);

                                if (!_isLoopback)
                                {
                                    _networkService?.SendAudio(chunk);
                                }
                                _audioService?.PlayAudio(chunk);

                                Thread.Sleep(100);
                            }
                        }
                    }
                    else
                    {
                        // Fallback MP3 decoder (uses Windows MediaFoundation, might fail on Windows N)
                        using (var reader = new AudioFileReader(filePath))
                        {
                            var outFormat = new WaveFormat(16000, 16, 1);
                            using (var resampler = new MediaFoundationResampler(reader, outFormat))
                            {
                                byte[] buffer = new byte[3200];
                                int bytesRead;
                                while ((bytesRead = resampler.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    byte[] chunk = new byte[bytesRead];
                                    Buffer.BlockCopy(buffer, 0, chunk, 0, bytesRead);

                                    if (!_isLoopback)
                                    {
                                        _networkService?.SendAudio(chunk);
                                    }
                                    _audioService?.PlayAudio(chunk);

                                    Thread.Sleep(100);
                                }
                            }
                        }
                    }

                    Dispatcher.Invoke(() =>
                    {
                        RingBtn.IsEnabled = true;
                        SpeakBtn.IsEnabled = true;
                        ApplyNetworkSettings();
                    });
                }
                catch (Exception ex)
                {
                    HandleError($"Failed to send ring: {ex.Message}");
                    Dispatcher.Invoke(() =>
                    {
                        RingBtn.IsEnabled = true;
                        SpeakBtn.IsEnabled = true;
                    });
                }
            });
        }

        private void HandleError(string errorMsg)
        {
            Dispatcher.Invoke(() =>
            {
                StatusBarText.Text = errorMsg;
                StatusBarText.Foreground = Brushes.Tomato;
                _trayService?.ShowNotification("Intercom Warning", errorMsg, System.Windows.Forms.ToolTipIcon.Warning);
            });
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExiting && (MinimizeToTrayCheck.IsChecked ?? true))
            {
                e.Cancel = true;
                Hide();
                _trayService?.ShowNotification("Walkie-Talkie Minimized", "App is running in the system tray. Double-click to restore.");
            }
            else
            {
                CleanupServices();
            }
        }

        private void ShutdownApplication()
        {
            _isExiting = true;
            Dispatcher.Invoke(() =>
            {
                Close();
                Application.Current.Shutdown();
            });
        }

        private void CleanupServices()
        {
            _receiveActiveTimer?.Stop();
            _receiveActiveTimer = null;

            _audioService?.Dispose();
            _audioService = null;

            _networkService?.Dispose();
            _networkService = null;

            _hotkeyService?.Dispose();
            _hotkeyService = null;

            _trayService?.Dispose();
            _trayService = null;
        }
    }
}