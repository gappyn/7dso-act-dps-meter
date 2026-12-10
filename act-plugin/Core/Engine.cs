using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Junta tudo: pacotes IPv4 -> fluxos TCP -> mensagens -> chave -> eventos.
    /// Não é thread-safe: chame Feed sempre da mesma thread.
    /// </summary>
    public sealed class Engine
    {
        public event Action<Hit> HitDecoded;
        public event Action<Spawn> Spawned;
        public event Action<Dictionary<long, string>> RosterDecoded;
        public event Action<long> MeIdentified;
        /// <summary>10062: (ator, propriedade, valor). Propriedade 0 = HP atual.</summary>
        public event Action<long, int, long> PropertyChanged;
        /// <summary>Eventos para o exportador de logs (7DSOLogs): uso de skill seu, recarga, buffs.</summary>
        public event Action<DateTime, long, string> SkillUsed;                       // hora, jogador, skill
        public event Action<DateTime, long, string, long, long> CooldownStarted;     // hora, ator, skill, início ms, fim ms
        public event Action<DateTime, long, List<BuffItem>> BuffsApplied;            // hora, dono, buffs
        public event Action<DateTime, long, long> BuffRemoved;                       // hora, dono, instância
        public event Action<long, int> BattleStateChanged;                           // ator, estado (1 = em combate)
        public event Action<string> Log;

        public string KeyFile { get; set; }
        public byte[] Table { get; private set; }
        public bool KeyConfirmed { get; private set; }
        public long Packets, Messages, Hits, ParseErrors;
        public long? MyId { get; private set; }
        public string Server { get; private set; }

        private const int MinLearn = 300;
        private readonly Dictionary<(uint, ushort, uint, ushort), TcpStream> _streams = new Dictionary<(uint, ushort, uint, ushort), TcpStream>();
        private readonly KeyLearner _learner = new KeyLearner();
        // mensagens que interessam e chegaram antes da chave: processadas em ordem depois
        private readonly List<(DateTime t, byte[] m, bool s2c)> _pending = new List<(DateTime, byte[], bool)>();
        // id do uso -> skill. O id é um contador pequeno (48, 49...) que se repete nos golpes de monstros e do boneco:
        // só vale quando a skill também bate (sessao-20261205-055830: o boneco era tomado por você)
        private long _cand; private int _candN;                 // candidato a novo ator (ver Process)
        private readonly Dictionary<int, string> _myCasts = new Dictionary<int, string>();
        private int _failsWithTable;
        private bool _savedTable;
        private byte[] _saved;          // chave gravada em disco: reserva se a tabela fixa do jogo falhar (patch)

        public Engine(string keyFile = null)
        {
            KeyFile = keyFile;
            if (keyFile != null && File.Exists(keyFile))
            {
                var t = File.ReadAllBytes(keyFile);
                if (t.Length == 256 && !t.SequenceEqual(Msg.DefaultTable)) _saved = t;
            }
            Table = Msg.DefaultTable;       // tabela fixa do jogo: decodifica desde o primeiro pacote
            _savedTable = true;
        }

        public void Feed(DateTime time, byte[] ip)
        {
            Packets++;
            int ihl = (ip[0] & 0x0F) * 4;
            if (ip.Length < ihl + 20 || ip[9] != 6) return;                  // só TCP
            int totalLen = (ip[2] << 8) | ip[3];
            int ipEnd = Math.Min(ip.Length, totalLen > 0 ? totalLen : ip.Length);
            uint src = BE32(ip, 12), dst = BE32(ip, 16);
            int t = ihl;
            ushort sport = (ushort)((ip[t] << 8) | ip[t + 1]);
            ushort dport = (ushort)((ip[t + 2] << 8) | ip[t + 3]);
            uint seq = BE32(ip, t + 4);
            int doff = (ip[t + 12] >> 4) * 4;
            int payloadLen = ipEnd - t - doff;
            if (payloadLen <= 0) return;                                        // ACK sem dados
            var payload = new byte[payloadLen];
            Buffer.BlockCopy(ip, t + doff, payload, 0, payloadLen);

            bool s2c = sport >= 10000 && sport <= 10999;                       // servidor do jogo
            if (!s2c && !(dport >= 10000 && dport <= 10999)) return;
            if (s2c) Server = $"{IpStr(src)}:{sport}";

            var key = (src, sport, dst, dport);
            if (!_streams.TryGetValue(key, out var st)) _streams[key] = st = new TcpStream();
            foreach (var m in st.Feed(seq, payload, time)) OnMessage(time, m, s2c);
        }

        private static bool IsImpact(ushort id) => id == Msg.Impact || id == Msg.ObjImpact || id == Msg.ObjImpactList;

        private static bool Interesting(ushort id, bool s2c) =>
            s2c ? IsImpact(id) || id == Msg.Spawn || id == Msg.Roster || id == Msg.Property || id == Msg.Cooldown || id == Msg.BuffList || id == Msg.BuffRemove || id == Msg.BattleState : id == Msg.UseSkill;

        private void OnMessage(DateTime time, byte[] m, bool s2c)
        {
            Messages++;
            if (!KeyConfirmed) _learner.Observe(m);
            var id = Msg.Id(m);
            if (Interesting(id, s2c))
            {
                if (Table == null) { if (_pending.Count < 20000) _pending.Add((time, m, s2c)); }
                else if (!Process(time, m, s2c) && !KeyConfirmed && IsImpact(id) && s2c)
                {
                    if (_pending.Count < 20000) _pending.Add((time, m, s2c));
                    if (++_failsWithTable >= 5 && _saved != null)
                    {
                        Log?.Invoke(L.T("a cifra do jogo mudou (atualização?), tentando a chave salva"));
                        Table = _saved;             // tabela fixa falhou (patch): tenta a última chave que funcionou
                        _saved = null;
                        _failsWithTable = 0;
                        var retry = _pending.ToList(); _pending.Clear();
                        foreach (var (t2, m2, s2) in retry) Process(t2, m2, s2);
                    }
                    else if (_failsWithTable >= 5)
                    {
                        Log?.Invoke(L.T(Table == Msg.DefaultTable ? "a cifra do jogo mudou (atualização?), reaprendendo"
                                      : _savedTable ? "chave salva não serve mais (atualização do jogo?), reaprendendo"
                                                : "chave errada, reaprendendo"));
                        Table = null;
                        _savedTable = false;
                        _failsWithTable = 0;
                    }
                }
            }
            if (Table == null && _learner.Messages >= MinLearn && _learner.Messages % 50 == 0) TryLearn();
        }

        /// <summary>Processa uma mensagem com a tabela atual. Devolve false se for dano que não decodifica.</summary>
        private bool Process(DateTime time, byte[] m, bool s2c)
        {
            var id = Msg.Id(m);
            if (!s2c) { HandleCast(time, m); return true; }
            if (IsImpact(id))
            {
                var hits = Decode(m, id, Table);
                if (hits == null) { ParseErrors++; return false; }
                if (!KeyConfirmed)
                {
                    KeyConfirmed = true;
                    Save();
                    Log?.Invoke(L.T(Table == Msg.DefaultTable ? "cifra do jogo confirmada" : _savedTable ? "chave salva confirmada" : "chave confirmada"));
                }
                foreach (var h in hits)
                {
                    h.Time = time;
                    if (!h.FromObject && (MyId == null || h.Attacker != MyId.Value) && _myCasts.TryGetValue(h.CastId, out var sk) && sk == h.Skill)
                    {
                        if (MyId == null) _candN = 0;
                        else
                        {
                            // o ator muda ao trocar de servidor/instância (entrar numa raid): exige 3 usos seguidos (id + skill batendo) do mesmo
                            // ator novo antes de trocar; um golpe de outro jogador com o mesmo contador não derruba a identificação
                            if (_cand == h.Attacker) _candN++; else { _cand = h.Attacker; _candN = 1; }
                            if (_candN < 3) { Hits++; HitDecoded?.Invoke(h); continue; }
                            _candN = 0;
                        }
                        MyId = h.Attacker;
                        Log?.Invoke(L.F("você é o ator {0}", MyId));
                        MeIdentified?.Invoke(MyId.Value);
                    }
                    if (MyId.HasValue && h.Attacker == MyId.Value) _candN = 0;
                    Hits++;
                    HitDecoded?.Invoke(h);
                }
                return true;
            }
            try
            {
                var d = KeyLearner.Decrypt(m, Table);
                if (id == Msg.Spawn) { var s = Parser.Spawn(d); if (s != null) Spawned?.Invoke(s); }
                else if (id == Msg.Roster) { var r = Parser.Roster(d); if (r.Count > 0) RosterDecoded?.Invoke(r); }
                else if (id == Msg.Cooldown) { var c = Parser.Cooldown(d); CooldownStarted?.Invoke(time, c.actor, c.skill, c.start, c.end); }
                else if (id == Msg.BuffList) { var b = Parser.Buffs(d); BuffsApplied?.Invoke(time, b.owner, b.items); }
                else if (id == Msg.BuffRemove) { var b = Parser.BuffRemove(d); BuffRemoved?.Invoke(time, b.owner, b.instance); }
                else if (id == Msg.BattleState) { var r = new Reader(d, Msg.Header); long actor = r.I64(); BattleStateChanged?.Invoke(actor, r.U16()); }
                else if (id == Msg.Property)
                {
                    var r = new Reader(d, Msg.Header);
                    long actor = r.I64(); int prop = r.U16(); long v = r.I64();
                    PropertyChanged?.Invoke(actor, prop, v);
                }
            }
            catch (Exception) { }
            return true;
        }

        private void TryLearn()
        {
            var cand = _learner.Build();
            var impacts = _pending.Where(p => p.s2c && IsImpact(Msg.Id(p.m))).ToList();
            int ok = impacts.Count(p => Decode(p.m, Msg.Id(p.m), cand) != null);
            if (impacts.Count < 3 || ok < impacts.Count * 0.8) return;

            Table = cand;
            Log?.Invoke(L.F("chave aprendida com {0} mensagens", _learner.Messages));
            var replay = _pending.ToList();
            _pending.Clear();
            foreach (var (t, m, s2c) in replay) Process(t, m, s2c);
        }

        private void HandleCast(DateTime time, byte[] m)
        {
            try
            {
                var (player, cast, skill) = Parser.UseSkill(KeyLearner.Decrypt(m, Table));
                if (!Parser.Printable(skill)) return;
                SkillUsed?.Invoke(time, player, skill);
                if (_myCasts.Count > 5000) _myCasts.Clear();
                _myCasts[cast] = skill;
            }
            catch (Exception) { }
        }

        private static List<Hit> Decode(byte[] m, ushort id, byte[] table)
        {
            try
            {
                var d = KeyLearner.Decrypt(m, table);
                var hits = id == Msg.Impact ? Parser.Impact(d) : Parser.ObjectImpact(d, id);
                return hits.All(Parser.Plausible) ? hits : null;
            }
            catch (Exception) { return null; }
        }

        private void Save()
        {
            try { if (KeyFile != null) File.WriteAllBytes(KeyFile, Table); } catch (Exception) { }
        }

        private static uint BE32(byte[] b, int i) => (uint)((b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3]);
        private static string IpStr(uint a) => $"{a >> 24}.{(a >> 16) & 255}.{(a >> 8) & 255}.{a & 255}";
    }
}
