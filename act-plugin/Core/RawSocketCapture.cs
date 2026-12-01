using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace SDSOrigin.Core
{
    /// <summary>Uma fonte de pacotes IPv4 (Npcap ou raw socket do Windows).</summary>
    public interface IPacketSource : IDisposable
    {
        event Action<DateTime, byte[]> Ip4Packet;
        event Action<string> Log;
        void Start();
        /// <summary>Descrição curta para a tela de status ("Raw Socket em 192.168.0.10").</summary>
        string Describe { get; }
        /// <summary>Pacotes do servidor do jogo recebidos até agora.</summary>
        long GamePackets { get; }
    }

    /// <summary>
    /// Captura nativa do Windows, sem driver: raw socket com SIO_RCVALL em cada IPv4 local.
    /// Precisa de administrador; o Firewall do Windows pode bloquear a recepção.
    /// Escuta em todas as placas até o primeiro pacote do servidor do jogo e então
    /// fica só com a placa que o recebeu (evita duplicatas e trabalho à toa).
    /// </summary>
    public sealed class RawSocketCapture : IPacketSource
    {
        private const int SIO_RCVALL = unchecked((int)0x98000001);
        public const int PortMin = 10000, PortMax = 10999;      // servidor do jogo

        public event Action<DateTime, byte[]> Ip4Packet;
        public event Action<string> Log;

        private readonly List<(Socket sock, IPAddress ip)> _socks = new List<(Socket, IPAddress)>();
        private readonly object _lock = new object();
        private volatile bool _running;
        private IPAddress _chosen;
        private long _gamePackets;

        public long GamePackets => Interlocked.Read(ref _gamePackets);
        public string Describe => _chosen != null ? L.F("Raw Socket em {0}", _chosen) : L.F("Raw Socket ({0} placas, aguardando o jogo)", _socks.Count);

        /// <summary>IPv4 locais das placas ligadas (sem loopback).</summary>
        public static List<IPAddress> LocalAddresses() =>
            NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Distinct()
                .ToList();

        public void Start()
        {
            _running = true;
            var errors = new List<string>();
            foreach (var ip in LocalAddresses())
            {
                Socket s = null;
                try
                {
                    s = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
                    s.Bind(new IPEndPoint(ip, 0));
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
                    s.ReceiveBufferSize = 4 * 1024 * 1024;
                    s.IOControl(SIO_RCVALL, BitConverter.GetBytes(1), new byte[4]);
                    lock (_lock) _socks.Add((s, ip));
                    var th = new Thread(() => Loop(s, ip)) { IsBackground = true, Name = "7DSO raw " + ip };
                    th.Start();
                    Log?.Invoke(L.F("raw socket escutando em {0}", ip));
                }
                catch (Exception ex)
                {
                    s?.Dispose();
                    errors.Add($"{ip}: {ex.Message}");
                }
            }
            if (_socks.Count == 0)
                throw new InvalidOperationException(L.F("raw socket não abriu em nenhuma placa ({0}). O ACT está como administrador?", string.Join("; ", errors)));
        }

        private void Loop(Socket s, IPAddress ip)
        {
            var buf = new byte[65535];
            while (_running)
            {
                int n;
                try { n = s.Receive(buf); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (!_running) return; continue; }
                if (n < 40 || (buf[0] >> 4) != 4 || buf[9] != 6) continue;        // só IPv4 + TCP
                int ihl = (buf[0] & 0x0F) * 4;
                if (n < ihl + 20) continue;
                int sport = (buf[ihl] << 8) | buf[ihl + 1];
                int dport = (buf[ihl + 2] << 8) | buf[ihl + 3];
                bool fromServer = sport >= PortMin && sport <= PortMax;
                if (!fromServer && !(dport >= PortMin && dport <= PortMax)) continue;

                if (_chosen == null && fromServer) Choose(ip);
                if (_chosen != null && !_chosen.Equals(ip)) continue;
                if (fromServer) Interlocked.Increment(ref _gamePackets);

                var pkt = new byte[n];
                Buffer.BlockCopy(buf, 0, pkt, 0, n);
                Ip4Packet?.Invoke(DateTime.Now, pkt);
            }
        }

        /// <summary>Fica só com a placa que recebeu o servidor do jogo e fecha as outras.</summary>
        private void Choose(IPAddress ip)
        {
            List<Socket> close;
            lock (_lock)
            {
                if (_chosen != null) return;
                _chosen = ip;
                close = _socks.Where(x => !x.ip.Equals(ip)).Select(x => x.sock).ToList();
                _socks.RemoveAll(x => !x.ip.Equals(ip));
            }
            Log?.Invoke(L.F("jogo encontrado na placa {0}; demais placas fechadas", ip));
            foreach (var s in close) { try { s.Close(); } catch { } }
        }

        public void Dispose()
        {
            _running = false;
            lock (_lock)
            {
                foreach (var (s, _) in _socks) { try { s.Close(); } catch { } }
                _socks.Clear();
            }
        }
    }
}
