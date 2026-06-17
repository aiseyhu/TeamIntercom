using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TeamIntercom.Services
{
    public class NetworkInterfaceInfo
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public IPAddress IPAddress { get; set; } = IPAddress.Any;
        public NetworkInterfaceType InterfaceType { get; set; }

        public override string ToString() => $"{Name} - {IPAddress} ({InterfaceType})";
    }

    public class NetworkService : IDisposable
    {
        public Guid ClientGuid { get; } = Guid.NewGuid();
        private readonly byte[] _clientGuidBytes;

        private UdpClient? _sender;
        private UdpClient? _receiver;
        private CancellationTokenSource? _cts;
        private Task? _receiveTask;

        private IPAddress _localIp = IPAddress.Any;
        private IPAddress _multicastIp = IPAddress.Parse("224.1.1.1");
        private int _port = 54321;
        private bool _isListening = false;

        public event Action<byte[]>? AudioReceived;
        public event Action<string>? OnNetworkError;

        public bool IsListening => _isListening;

        public NetworkService()
        {
            _clientGuidBytes = ClientGuid.ToByteArray();
        }

        public static List<NetworkInterfaceInfo> GetNetworkInterfaces()
        {
            var list = new List<NetworkInterfaceInfo>();
            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var ni in interfaces)
                {
                    if (ni.OperationalStatus == OperationalStatus.Up && 
                        ni.SupportsMulticast && 
                        ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    {
                        var ipProps = ni.GetIPProperties();
                        foreach (var unicast in ipProps.UnicastAddresses)
                        {
                            if (unicast.Address.AddressFamily == AddressFamily.InterNetwork) // IPv4
                            {
                                list.Add(new NetworkInterfaceInfo
                                {
                                    Name = ni.Name,
                                    Description = ni.Description,
                                    IPAddress = unicast.Address,
                                    InterfaceType = ni.NetworkInterfaceType
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore interface retrieval errors
            }

            // Sort prioritizing Ethernet (Type 6) first, then Wi-Fi (Type 71) second, then others
            return list.OrderBy(info =>
            {
                if (info.InterfaceType == NetworkInterfaceType.Ethernet) return 0;
                if (info.InterfaceType == NetworkInterfaceType.Wireless80211) return 1;
                return 2;
            }).ToList();
        }

        public void Start(IPAddress localIp, string multicastAddress, int port)
        {
            Stop();

            _localIp = localIp;
            _port = port;

            if (!IPAddress.TryParse(multicastAddress, out var parsedMulticastIp))
            {
                OnNetworkError?.Invoke("Invalid Multicast IP address.");
                return;
            }

            _multicastIp = parsedMulticastIp;

            try
            {
                // 1. Initialize Sender
                _sender = new UdpClient();
                _sender.ExclusiveAddressUse = false;
                _sender.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                
                // Bind sender to the local IP on an ephemeral port
                _sender.Client.Bind(new IPEndPoint(_localIp, 0));
                
                // Set multicast interface to direct outgoing traffic to correct adapter
                _sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, _localIp.GetAddressBytes());

                // 2. Initialize Receiver
                _receiver = new UdpClient();
                _receiver.ExclusiveAddressUse = false;
                _receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                
                // Bind receiver to Any interface on the specified port (needed to receive local network multicast packets)
                _receiver.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
                
                // Join the multicast group on the specific local IP adapter
                _receiver.JoinMulticastGroup(_multicastIp, _localIp);

                _cts = new CancellationTokenSource();
                _receiveTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
                _isListening = true;
            }
            catch (Exception ex)
            {
                Stop();
                OnNetworkError?.Invoke($"Failed to start network service: {ex.Message}");
            }
        }

        public void Stop()
        {
            _isListening = false;

            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }

            try
            {
                if (_receiver != null)
                {
                    if (_receiver.Client.Connected)
                    {
                        _receiver.DropMulticastGroup(_multicastIp);
                    }
                    _receiver.Close();
                    _receiver.Dispose();
                    _receiver = null;
                }
            }
            catch
            {
                // Ignore errors during socket close
            }

            try
            {
                _sender?.Close();
                _sender?.Dispose();
                _sender = null;
            }
            catch
            {
                // Ignore errors during socket close
            }

            _receiveTask = null;
        }

        public void SendAudio(byte[] pcmData)
        {
            if (_sender == null || !_isListening) return;

            try
            {
                // Packet structure: [16 bytes Client GUID] + [Raw Audio Bytes]
                byte[] packet = new byte[16 + pcmData.Length];
                Buffer.BlockCopy(_clientGuidBytes, 0, packet, 0, 16);
                Buffer.BlockCopy(pcmData, 0, packet, 16, pcmData.Length);

                var remoteEP = new IPEndPoint(_multicastIp, _port);
                _sender.Send(packet, packet.Length, remoteEP);
            }
            catch (Exception ex)
            {
                OnNetworkError?.Invoke($"Send error: {ex.Message}");
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var result = await _receiver!.ReceiveAsync(token);
                    byte[] buffer = result.Buffer;

                    if (buffer.Length > 16)
                    {
                        // Check if the packet came from ourselves
                        bool isSelf = true;
                        for (int i = 0; i < 16; i++)
                        {
                            if (buffer[i] != _clientGuidBytes[i])
                            {
                                isSelf = false;
                                break;
                            }
                        }

                        // Additional network-level check: Verify if source IP and ephemeral port match our sender
                        if (!isSelf && _sender?.Client?.LocalEndPoint is IPEndPoint senderEp)
                        {
                            if (result.RemoteEndPoint.Address.Equals(_localIp) && 
                                result.RemoteEndPoint.Port == senderEp.Port)
                            {
                                isSelf = true;
                            }
                        }

                        if (!isSelf)
                        {
                            // Extract audio payload
                            byte[] audioPayload = new byte[buffer.Length - 16];
                            Buffer.BlockCopy(buffer, 16, audioPayload, 0, audioPayload.Length);
                            AudioReceived?.Invoke(audioPayload);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    OnNetworkError?.Invoke($"Receive loop error: {ex.Message}");
                    // Brief delay to prevent tight error loops
                    await Task.Delay(100, token);
                }
            }
        }

        public void Dispose()
        {
            Stop();
            GC.SuppressFinalize(this);
        }
    }
}
