using System;
using System.Collections.Generic;
using System.IO;

namespace SDSOrigin.Core
{
    /// <summary>Uma fonte de pacotes IPv4 (a captura é só pelo pktmon do Windows: PktmonCapture).</summary>
    public interface IPacketSource : IDisposable
    {
        event Action<DateTime, byte[]> Ip4Packet;
        event Action<string> Log;
        void Start();
        /// <summary>Descrição curta para a tela de status.</summary>
        string Describe { get; }
        /// <summary>Pacotes do servidor do jogo recebidos até agora.</summary>
        long GamePackets { get; }
    }

    public static class GamePorts
    {
        public const int Min = 10000, Max = 10999;      // servidor do jogo
        public static bool Is(int port) => port >= Min && port <= Max;
    }

    public static class LinkLayer
    {
        /// <summary>Remove o cabeçalho de enlace; devolve null se não for IPv4. link: 1 Ethernet, 0 loopback, 12/101 IP cru.</summary>
        public static byte[] StripLink(byte[] raw, int link)
        {
            int off;
            switch (link)
            {
                case 1:
                    off = 14;
                    if (raw.Length < 14) return null;
                    var et = (raw[12] << 8) | raw[13];
                    while (et == 0x8100 && raw.Length >= off + 4) { et = (raw[off + 2] << 8) | raw[off + 3]; off += 4; }
                    if (et != 0x0800) return null;
                    break;
                case 0: off = 4; break;
                case 12: case 101: off = 0; break;
                default: return null;
            }
            if (raw.Length <= off || (raw[off] >> 4) != 4) return null;
            var ip = new byte[raw.Length - off];
            Buffer.BlockCopy(raw, off, ip, 0, ip.Length);
            return ip;
        }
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
                    var ip = LinkLayer.StripLink(raw, link);
                    if (ip != null) yield return (t, ip);
                }
            }
        }
    }
}
