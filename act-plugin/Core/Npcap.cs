using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SDSOrigin.Core
{
    /// <summary>Captura passiva via Npcap (wpcap.dll), sem dependências externas.</summary>
    public sealed class NpcapCapture : IPacketSource
    {
        public const string DefaultFilter = "tcp portrange 10000-10999";

        public event Action<DateTime, byte[]> Ip4Packet;   // pacote IPv4 completo (sem cabeçalho de enlace)
        public event Action<string> Log;

        private readonly List<IntPtr> _handles = new List<IntPtr>();
        private readonly List<Thread> _threads = new List<Thread>();
        private volatile bool _running;
        private long _gamePackets;
        public long GamePackets => System.Threading.Interlocked.Read(ref _gamePackets);
        public string Describe => L.F("Npcap ({0} placas)", _handles.Count);

        public static bool IsInstalled =>
            File.Exists(Path.Combine(Environment.SystemDirectory, "Npcap", "wpcap.dll"));

        public void Start() => Start(DefaultFilter);

        public void Start(string filter)
        {
            if (!IsInstalled) throw new InvalidOperationException(L.T("Npcap não está instalado (npcap.com)."));
            SetDllDirectory(Path.Combine(Environment.SystemDirectory, "Npcap"));

            var err = new StringBuilder(512);
            if (pcap_findalldevs(out var all, err) != 0)
                throw new InvalidOperationException("pcap_findalldevs: " + err);

            _running = true;
            try
            {
                for (var p = all; p != IntPtr.Zero;)
                {
                    var dev = Marshal.PtrToStructure<pcap_if>(p);
                    p = dev.next;
                    var name = Marshal.PtrToStringAnsi(dev.name);
                    var desc = dev.description == IntPtr.Zero ? name : Marshal.PtrToStringAnsi(dev.description);
                    if (dev.addresses == IntPtr.Zero) continue;          // adaptador sem IP

                    err.Clear();
                    var h = pcap_open_live(name, 65535, 0, 100, err);
                    if (h == IntPtr.Zero) { Log?.Invoke(L.F("ignorado {0}: {1}", desc, err)); continue; }

                    var prog = new bpf_program();
                    if (pcap_compile(h, ref prog, filter, 1, 0xFFFFFFFF) != 0 || pcap_setfilter(h, ref prog) != 0)
                    {
                        Log?.Invoke(L.F("filtro falhou em {0}: {1}", desc, Marshal.PtrToStringAnsi(pcap_geterr(h))));
                        pcap_close(h);
                        continue;
                    }
                    pcap_freecode(ref prog);

                    var link = pcap_datalink(h);
                    _handles.Add(h);
                    var th = new Thread(() => Loop(h, link)) { IsBackground = true, Name = "7DSO capture " + desc };
                    _threads.Add(th);
                    th.Start();
                    Log?.Invoke(L.F("escutando: {0}", desc));
                }
            }
            finally { pcap_freealldevs(all); }

            if (_handles.Count == 0) throw new InvalidOperationException(L.T("Nenhum adaptador de rede pôde ser aberto."));
        }

        private void Loop(IntPtr h, int link)
        {
            while (_running)
            {
                int r;
                try { r = pcap_next_ex(h, out var hdrPtr, out var dataPtr); if (r == 1) Handle(hdrPtr, dataPtr, link); }
                catch (Exception ex) { Log?.Invoke(L.F("erro na captura: {0}", ex.Message)); continue; }
                if (r < 0) break;
            }
        }

        private void Handle(IntPtr hdrPtr, IntPtr dataPtr, int link)
        {
            var hdr = Marshal.PtrToStructure<pcap_pkthdr>(hdrPtr);
            var raw = new byte[hdr.caplen];
            Marshal.Copy(dataPtr, raw, 0, raw.Length);
            var t = DateTimeOffset.FromUnixTimeSeconds(hdr.ts.tv_sec).AddTicks(hdr.ts.tv_usec * 10L).LocalDateTime;
            var ip = StripLink(raw, link);
            if (ip == null) return;
            int ihl = (ip[0] & 0x0F) * 4;
            if (ip.Length >= ihl + 2 && ip[9] == 6)
            {
                int sport = (ip[ihl] << 8) | ip[ihl + 1];
                if (sport >= 10000 && sport <= 10999) System.Threading.Interlocked.Increment(ref _gamePackets);
            }
            Ip4Packet?.Invoke(t, ip);
        }

        /// <summary>Remove o cabeçalho de enlace; devolve null se não for IPv4.</summary>
        public static byte[] StripLink(byte[] raw, int link)
        {
            int off;
            switch (link)
            {
                case 1:                                   // Ethernet
                    off = 14;
                    if (raw.Length < 14) return null;
                    var et = (raw[12] << 8) | raw[13];
                    while (et == 0x8100 && raw.Length >= off + 4) { et = (raw[off + 2] << 8) | raw[off + 3]; off += 4; }
                    if (et != 0x0800) return null;
                    break;
                case 0: off = 4; break;                   // loopback do Npcap
                case 12: case 101: off = 0; break;        // IP cru
                default: return null;
            }
            if (raw.Length <= off || (raw[off] >> 4) != 4) return null;
            var ip = new byte[raw.Length - off];
            Buffer.BlockCopy(raw, off, ip, 0, ip.Length);
            return ip;
        }

        public void Dispose()
        {
            _running = false;
            foreach (var h in _handles) pcap_breakloop(h);
            foreach (var t in _threads) t.Join(1000);
            foreach (var h in _handles) pcap_close(h);
            _handles.Clear();
            _threads.Clear();
        }

        // ------------------------------------------------------------- P/Invoke
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string path);

        [StructLayout(LayoutKind.Sequential)]
        private struct pcap_if { public IntPtr next, name, description, addresses; public uint flags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct timeval { public int tv_sec, tv_usec; }           // long do Windows = 32 bits

        [StructLayout(LayoutKind.Sequential)]
        private struct pcap_pkthdr { public timeval ts; public uint caplen, len; }

        [StructLayout(LayoutKind.Sequential)]
        private struct bpf_program { public uint bf_len; public IntPtr bf_insns; }

        private const string W = "wpcap.dll";
        [DllImport(W, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private static extern int pcap_findalldevs(out IntPtr alldevs, StringBuilder errbuf);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern void pcap_freealldevs(IntPtr alldevs);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private static extern IntPtr pcap_open_live(string device, int snaplen, int promisc, int toMs, StringBuilder errbuf);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private static extern int pcap_compile(IntPtr p, ref bpf_program fp, string str, int optimize, uint netmask);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern int pcap_setfilter(IntPtr p, ref bpf_program fp);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern void pcap_freecode(ref bpf_program fp);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern int pcap_next_ex(IntPtr p, out IntPtr hdr, out IntPtr data);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern int pcap_datalink(IntPtr p);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern void pcap_breakloop(IntPtr p);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern void pcap_close(IntPtr p);
        [DllImport(W, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr pcap_geterr(IntPtr p);
    }

    /// <summary>Lê um arquivo .pcap clássico (o que o recon_net.py grava), para testes.</summary>
    public static class PcapFile
    {
        public static IEnumerable<(DateTime time, byte[] ip)> Read(string path)
        {
            using (var br = new BinaryReader(File.OpenRead(path)))
            {
                var magic = br.ReadUInt32();
                bool nano = magic == 0xa1b23c4d;
                if (magic != 0xa1b2c3d4 && !nano) throw new InvalidDataException("Não é um .pcap clássico (pcapng não suportado).");
                br.ReadBytes(16);
                var link = (int)br.ReadUInt32();
                while (br.BaseStream.Position + 16 <= br.BaseStream.Length)
                {
                    var sec = br.ReadUInt32();
                    var frac = br.ReadUInt32();
                    var incl = br.ReadInt32();
                    br.ReadUInt32();
                    var raw = br.ReadBytes(incl);
                    var t = DateTimeOffset.FromUnixTimeSeconds(sec).AddTicks(nano ? frac / 100 : frac * 10L).LocalDateTime;
                    var ip = NpcapCapture.StripLink(raw, link);
                    if (ip != null) yield return (t, ip);
                }
            }
        }
    }
}
