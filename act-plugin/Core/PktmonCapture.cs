using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Captura com o pktmon, o monitor de pacotes que vem no Windows 10 (2004+) e 11 (o mesmo que o Irminsul usa).
    /// Vê o pacote antes do Firewall do Windows e não precisa instalar nada; precisa de administrador.
    ///
    /// Duas partes, como no crate Rust "pktmon" (modo legado):
    ///   1) o driver, pela PktMonApi.dll: filtro "só TCP" e início da captura;
    ///   2) uma sessão ETW em tempo real no provedor Microsoft-Windows-PktMon (evento 160 = pacote), lida com TdhGetProperty.
    /// Cada pacote aparece uma vez por camada da rede (placa, filtros, pilha): cada fluxo fica com a primeira camada que o entregou.
    /// Se outro programa (o Origin Exporter, o pktmon.exe) parar o driver, um vigia religa a captura em até 5 s.
    /// </summary>
    public sealed class PktmonCapture : IPacketSource
    {
        public event Action<DateTime, byte[]> Ip4Packet;
        public event Action<string> Log;

        private static readonly Guid Provider = new Guid("4d4f80d9-c8bd-4d73-bb5b-19c90402c5ac");
        private const string SessionName = "SDSOrigin-PktMon";
        private const ulong KeywordPayload = 0x10;

        private readonly Func<int, int, bool> _wanted;     // (porta origem, porta destino) → interessa?
        private readonly Dictionary<ulong, ushort> _layer = new Dictionary<ulong, ushort>();
        private long _gamePackets, _packets;
        private ulong _session, _trace = ulong.MaxValue;
        private IntPtr _props;
        private Thread _thread;
        private Timer _watchdog;
        private volatile bool _running;
        private EventRecordCallback _callback;               // mantém o delegate vivo
        private IntPtr _nPacketType, _nPayloadSize, _nPayload, _nComponent;

        public PktmonCapture() : this((s, d) => GamePorts.Is(s) || GamePorts.Is(d)) { }
        public PktmonCapture(Func<int, int, bool> wanted) { _wanted = wanted; }

        public long GamePackets => Interlocked.Read(ref _gamePackets);
        public long Packets => Interlocked.Read(ref _packets);
        public string Describe => L.T("pktmon (monitor de pacotes do Windows)");

        /// <summary>Windows com o pktmon (10 versão 2004 em diante).</summary>
        /// <summary>A PktMonApi.dll só existe em 64 bits: no ACTx86 (32 bits) não há pktmon.</summary>
        public static bool IsAvailable => Environment.Is64BitProcess && System.IO.File.Exists(System.IO.Path.Combine(Environment.SystemDirectory, "PktMonApi.dll"));

        public void Start()
        {
            if (!IsAvailable) throw new InvalidOperationException(L.T(Environment.Is64BitProcess ? "este Windows não tem o pktmon (precisa do Windows 10 versão 2004 ou mais novo)." : "o pktmon só funciona no ACT de 64 bits (Advanced Combat Tracker.exe, não o ACTx86)."));
            _nPacketType = Marshal.StringToHGlobalUni("PacketType");
            _nPayloadSize = Marshal.StringToHGlobalUni("LoggedPayloadSize");
            _nPayload = Marshal.StringToHGlobalUni("Payload");
            _nComponent = Marshal.StringToHGlobalUni("ComponentId");
            try
            {
                OpenSession();
                StartDriver();
                OpenConsumer();
            }
            catch
            {
                Dispose();
                throw;
            }
            _running = true;
            _watchdog = new Timer(_ => Watch(), null, 5000, 5000);
        }

        // ------------------------------------------------------------------ driver (PktMonApi.dll)
        private void StartDriver()
        {
            var status = new byte[0x103C];
            Check(PktmonGetStatus(status), "PktmonGetStatus");
            if (status[0] != 0) PktmonStop(new byte[0x103C]);       // como o pktmon.exe e o crate: recomeça limpo
            Check(PktmonRemoveAllFilters(), "PktmonRemoveAllFilters");
            Check(PktmonAddFilter(TcpFilter()), "PktmonAddFilter");
            Check(PktmonStart(StartBlock(), IntPtr.Zero), "PktmonStart");
        }

        /// <summary>Religa o driver se alguém o parou (outro programa com pktmon fechou).</summary>
        private void Watch()
        {
            if (!_running) return;
            try
            {
                var status = new byte[0x103C];
                if (PktmonGetStatus(status) == 0 && status[0] == 0)
                {
                    Log?.Invoke(L.T("pktmon parado por outro programa; religando"));
                    PktmonRemoveAllFilters();
                    PktmonAddFilter(TcpFilter());
                    PktmonStart(StartBlock(), IntPtr.Zero);
                }
            }
            catch (Exception ex) { Log?.Invoke("pktmon: " + ex.Message); }
        }

        /// <summary>PKTMON_FILTER legado (200 bytes): nome em UTF-16 no byte 2, protocolo de transporte no byte 146.</summary>
        private static byte[] TcpFilter()
        {
            var f = new byte[200];
            BitConverter.GetBytes((ushort)200).CopyTo(f, 0);
            var name = Encoding.Unicode.GetBytes("SDSOrigin TCP");
            Buffer.BlockCopy(name, 0, f, 2, name.Length);
            f[146] = 6;                                         // TCP
            return f;
        }

        /// <summary>Início: capture_type 1 (todos os pacotes), modo 1 (todos os componentes), sem lista.</summary>
        private static byte[] StartBlock()
        {
            var b = new byte[IntPtr.Size == 8 ? 32 : 24];
            BitConverter.GetBytes(1u).CopyTo(b, 0);
            BitConverter.GetBytes(1u).CopyTo(b, 8);
            return b;
        }

        // ------------------------------------------------------------------ sessão ETW
        private void OpenSession()
        {
            int size = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(), total = size + 1024;
            CloseOrphan(size, total);
            _props = NewProps(size, total);
            Check(StartTraceW(out _session, SessionName, _props), "StartTrace");
            Check(EnableTraceEx2(_session, Provider, 1, 4, KeywordPayload, 0, 0, IntPtr.Zero), "EnableTraceEx2");
        }

        private static IntPtr NewProps(int size, int total)
        {
            var p = Marshal.AllocHGlobal(total);
            for (int i = 0; i < total; i++) Marshal.WriteByte(p, i, 0);
            var props = new EVENT_TRACE_PROPERTIES
            {
                Wnode = new WNODE_HEADER { BufferSize = (uint)total, Flags = 0x00020000 /* TRACED_GUID */, ClientContext = 1 /* QPC */ },
                BufferSize = 1024, MinimumBuffers = 16, MaximumBuffers = 64,
                LogFileMode = 0x00000100 /* REAL_TIME */,
                FlushTimer = 1,
                LoggerNameOffset = (uint)size,
            };
            Marshal.StructureToPtr(props, p, false);
            return p;
        }

        /// <summary>Uma sessão com o mesmo nome que ficou de uma execução que caiu: fecha.</summary>
        private static void CloseOrphan(int size, int total)
        {
            var p = NewProps(size, total);
            try { ControlTraceW(0, SessionName, p, 1 /* STOP */); } finally { Marshal.FreeHGlobal(p); }
        }

        private void OpenConsumer()
        {
            _callback = OnEvent;
            var log = new EVENT_TRACE_LOGFILEW
            {
                LoggerName = SessionName,
                ProcessTraceMode = 0x00000100 /* REAL_TIME */ | 0x10000000 /* EVENT_RECORD */,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback),
                LogfileHeader = new TRACE_LOGFILE_HEADER { TimeZone = new byte[172] },
            };
            _trace = OpenTraceW(ref log);
            if (_trace == InvalidTrace) throw new InvalidOperationException("OpenTrace: " + Marshal.GetLastWin32Error());
            var h = _trace;
            _thread = new Thread(() => ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "7DSO pktmon" };
            _thread.Start();
            Log?.Invoke(L.T("pktmon escutando (antes do firewall)"));
        }

        private static ulong InvalidTrace => IntPtr.Size == 8 ? ulong.MaxValue : 0xFFFFFFFFUL;

        // ------------------------------------------------------------------ eventos
        private void OnEvent(IntPtr rec)
        {
            if (!_running || Marshal.ReadInt16(rec, 40) != 160) return;     // EVENT_HEADER.EventDescriptor.Id
            try
            {
                if (U32(rec, _nPacketType) != 1) return;                     // 1 = Ethernet
                int n = (int)U32(rec, _nPayloadSize);
                if (n <= 14 || n > 65535) return;
                var raw = new byte[n];
                var d = new[] { new PROPERTY_DATA_DESCRIPTOR { PropertyName = (ulong)_nPayload.ToInt64() } };
                if (TdhGetProperty(rec, 0, IntPtr.Zero, 1, d, (uint)n, raw) != 0) return;
                var ip = LinkLayer.StripLink(raw, 1);
                if (ip == null || ip.Length < 20 || ip[9] != 6) return;
                int ihl = (ip[0] & 0x0F) * 4;
                if (ip.Length < ihl + 4) return;
                int sport = (ip[ihl] << 8) | ip[ihl + 1], dport = (ip[ihl + 2] << 8) | ip[ihl + 3];
                if (!_wanted(sport, dport)) return;

                // a mesma coisa em outra camada: fica a primeira camada de cada fluxo
                ushort comp = (ushort)U32(rec, _nComponent, 2);
                ulong key = ((ulong)(uint)((ip[12] << 24) | (ip[13] << 16) | (ip[14] << 8) | ip[15]) << 32) ^ (uint)((ip[16] << 24) | (ip[17] << 16) | (ip[18] << 8) | ip[19]) ^ ((ulong)sport << 48) ^ (ulong)dport << 16;
                lock (_layer)
                {
                    if (!_layer.TryGetValue(key, out var first)) _layer[key] = first = comp;
                    if (first != comp) return;
                }
                Interlocked.Increment(ref _packets);
                if (GamePorts.Is(sport)) Interlocked.Increment(ref _gamePackets);
                Ip4Packet?.Invoke(DateTime.Now, ip);
            }
            catch (Exception ex) { Log?.Invoke("pktmon: " + ex.Message); }
        }

        private static uint U32(IntPtr rec, IntPtr name, int size = 4)
        {
            var b = new byte[4];
            var d = new[] { new PROPERTY_DATA_DESCRIPTOR { PropertyName = (ulong)name.ToInt64() } };
            if (TdhGetProperty(rec, 0, IntPtr.Zero, 1, d, (uint)size, b) != 0) throw new InvalidOperationException("TdhGetProperty " + Marshal.PtrToStringUni(name));
            return BitConverter.ToUInt32(b, 0);
        }

        public void Dispose()
        {
            _running = false;
            _watchdog?.Dispose(); _watchdog = null;
            try { PktmonStop(new byte[0x103C]); } catch { }
            if (_session != 0) { try { EnableTraceEx2(_session, Provider, 0, 4, KeywordPayload, 0, 0, IntPtr.Zero); } catch { } }
            if (_props != IntPtr.Zero) { try { ControlTraceW(_session, null, _props, 1); } catch { } Marshal.FreeHGlobal(_props); _props = IntPtr.Zero; }
            _session = 0;
            if (_trace != ulong.MaxValue && _trace != InvalidTrace) { try { CloseTrace(_trace); } catch { } _trace = ulong.MaxValue; }
            _thread?.Join(2000); _thread = null;
            try { PktmonUnload(); } catch { }
            foreach (var p in new[] { _nPacketType, _nPayloadSize, _nPayload, _nComponent }) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
            _nPacketType = _nPayloadSize = _nPayload = _nComponent = IntPtr.Zero;
        }

        private static void Check(int err, string what) { if (err != 0) throw new InvalidOperationException($"{what}: erro {err} ({new System.ComponentModel.Win32Exception(err).Message})"); }

        // ------------------------------------------------------------------ P/Invoke
        private const string Api = "PktMonApi.dll";
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonAddFilter(byte[] filter);
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonRemoveAllFilters();
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonStart(byte[] start, IntPtr reserved);
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonStop(byte[] status);
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonGetStatus(byte[] status);
        [DllImport(Api, CallingConvention = CallingConvention.Cdecl)] private static extern int PktmonUnload();

        [StructLayout(LayoutKind.Sequential)]
        private struct WNODE_HEADER
        {
            public uint BufferSize, ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_PROPERTIES
        {
            public WNODE_HEADER Wnode;
            public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset, LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE_HEADER
        {
            public ushort Size, FieldTypeFlags;
            public uint Version, ThreadId, ProcessId;
            public long TimeStamp;
            public Guid Guid;
            public ulong ProcessorTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EVENT_TRACE
        {
            public EVENT_TRACE_HEADER Header;
            public uint InstanceId, ParentInstanceId;
            public Guid ParentGuid;
            public IntPtr MofData;
            public uint MofLength, ClientContext;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACE_LOGFILE_HEADER
        {
            public uint BufferSize, Version, ProviderVersion, NumberOfProcessors;
            public long EndTime;
            public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
            public Guid LogInstanceGuid;
            public IntPtr LoggerName, LogFileName;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 172)] public byte[] TimeZone;
            public long BootTime, PerfFreq, StartTime;
            public uint ReservedFlags, BuffersLost;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct EVENT_TRACE_LOGFILEW
        {
            public string LogFileName, LoggerName;
            public long CurrentTime;
            public uint BuffersRead, ProcessTraceMode;
            public EVENT_TRACE CurrentEvent;
            public TRACE_LOGFILE_HEADER LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize, Filled, EventsLost;
            public IntPtr EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTY_DATA_DESCRIPTOR { public ulong PropertyName; public uint ArrayIndex, Reserved; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void EventRecordCallback(IntPtr eventRecord);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int ControlTraceW(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] private static extern int EnableTraceEx2(ulong handle, in Guid provider, uint control, byte level, ulong anyKeyword, ulong allKeyword, uint timeout, IntPtr parameters);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW log);
        [DllImport("advapi32.dll")] private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] private static extern int CloseTrace(ulong handle);
        [DllImport("tdh.dll")] private static extern int TdhGetProperty(IntPtr ev, uint ctxCount, IntPtr ctx, uint descCount, [In] PROPERTY_DATA_DESCRIPTOR[] desc, uint size, [Out] byte[] buffer);
    }
}
