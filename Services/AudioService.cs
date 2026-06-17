using System;
using System.Collections.Generic;
using NAudio.Wave;

namespace TeamIntercom.Services
{
    public class AudioDevice
    {
        public int Index { get; set; }
        public string Name { get; set; } = string.Empty;

        public override string ToString() => Name;
    }

    public class AudioService : IDisposable
    {
        private WaveInEvent? _waveIn;
        private WaveOutEvent? _waveOut;
        private BufferedWaveProvider? _waveProvider;
        private readonly WaveFormat _waveFormat;

        public event Action<byte[]>? AudioDataAvailable;
        public event Action<string>? OnAudioError;

        private int _selectedInputDeviceIndex = -1; // -1 represents Default
        private int _selectedOutputDeviceIndex = -1; // -1 represents Default

        public AudioService()
        {
            // Raw PCM 16-bit, 16000Hz, Mono (1 channel)
            _waveFormat = new WaveFormat(16000, 16, 1);
            InitializePlayback();
        }

        public List<AudioDevice> GetInputDevices()
        {
            var devices = new List<AudioDevice>
            {
                new AudioDevice { Index = -1, Name = "Default System Microphone" }
            };

            int count = WaveIn.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveIn.GetCapabilities(i);
                    devices.Add(new AudioDevice { Index = i, Name = caps.ProductName });
                }
                catch
                {
                    // Ignore device enumeration errors
                }
            }
            return devices;
        }

        public List<AudioDevice> GetOutputDevices()
        {
            var devices = new List<AudioDevice>
            {
                new AudioDevice { Index = -1, Name = "Default System Speaker" }
            };

            int count = WaveOut.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveOut.GetCapabilities(i);
                    devices.Add(new AudioDevice { Index = i, Name = caps.ProductName });
                }
                catch
                {
                    // Ignore device enumeration errors
                }
            }
            return devices;
        }

        public void SetInputDevice(int index)
        {
            _selectedInputDeviceIndex = index;
        }

        public void SetOutputDevice(int index)
        {
            if (_selectedOutputDeviceIndex != index)
            {
                _selectedOutputDeviceIndex = index;
                // Re-initialize playback for the new device
                InitializePlayback();
            }
        }

        public void StartRecording()
        {
            if (_waveIn != null) return;

            try
            {
                _waveIn = new WaveInEvent
                {
                    DeviceNumber = _selectedInputDeviceIndex,
                    WaveFormat = _waveFormat,
                    BufferMilliseconds = 100 // low latency chunks
                };

                _waveIn.DataAvailable += (s, e) =>
                {
                    if (e.BytesRecorded > 0)
                    {
                        byte[] audioData = new byte[e.BytesRecorded];
                        Buffer.BlockCopy(e.Buffer, 0, audioData, 0, e.BytesRecorded);
                        AudioDataAvailable?.Invoke(audioData);
                    }
                };

                _waveIn.RecordingStopped += (s, e) =>
                {
                    if (e.Exception != null)
                    {
                        OnAudioError?.Invoke($"Recording stopped unexpectedly: {e.Exception.Message}");
                    }
                    CleanupRecording();
                };

                _waveIn.StartRecording();
            }
            catch (Exception ex)
            {
                CleanupRecording();
                OnAudioError?.Invoke($"Failed to start recording: {ex.Message}");
            }
        }

        public void StopRecording()
        {
            if (_waveIn != null)
            {
                try
                {
                    _waveIn.StopRecording();
                }
                catch
                {
                    // Ignore stop error
                }
                CleanupRecording();
            }
        }

        public void PlayAudio(byte[] pcmData)
        {
            if (_waveProvider == null || _waveOut == null)
            {
                InitializePlayback();
            }

            try
            {
                _waveProvider?.AddSamples(pcmData, 0, pcmData.Length);
            }
            catch (Exception ex)
            {
                OnAudioError?.Invoke($"Audio playback error: {ex.Message}");
            }
        }

        private void InitializePlayback()
        {
            try
            {
                // Stop existing output first
                if (_waveOut != null)
                {
                    _waveOut.Stop();
                    _waveOut.Dispose();
                    _waveOut = null;
                }

                _waveProvider = new BufferedWaveProvider(_waveFormat)
                {
                    DiscardOnBufferOverflow = true
                };

                _waveOut = new WaveOutEvent
                {
                    DeviceNumber = _selectedOutputDeviceIndex
                };
                
                _waveOut.Init(_waveProvider);
                _waveOut.Play();
            }
            catch (Exception ex)
            {
                OnAudioError?.Invoke($"Failed to initialize playback device: {ex.Message}");
            }
        }

        private void CleanupRecording()
        {
            if (_waveIn != null)
            {
                _waveIn.Dispose();
                _waveIn = null;
            }
        }

        public void Dispose()
        {
            StopRecording();

            if (_waveOut != null)
            {
                _waveOut.Stop();
                _waveOut.Dispose();
                _waveOut = null;
            }

            GC.SuppressFinalize(this);
        }
    }
}
