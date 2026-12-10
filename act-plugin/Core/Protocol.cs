using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Formato das mensagens (TCP, big-endian):
    ///   0 u16 tamanho (sem os 6 bytes finais) | 2 u16 contador | 4 u16 ? | 6 u16 id
    ///   8 u32 flags | 12 u32 tempo | 16 u8 chave | 17 u16 tamanho do corpo (= tamanho - 13)
    ///   19.. corpo + 6 bytes finais, cifrados com XOR por uma tabela de 256 bytes
    ///   indexada por (chave + posição) &amp; 0xFF.
    /// </summary>
    public static class Msg
    {
        public const int Header = 19;
        public const ushort Impact = 10040;            // golpe com lista de alvos
        public const ushort ObjImpact = 10130;         // dano de objeto de skill (1 alvo)
        public const ushort ObjImpactList = 11054;     // idem, vários alvos
        public const ushort UseSkill = 10032;          // cliente -> servidor: eu usei uma skill
        public const ushort Spawn = 10021;             // um ator (monstro, invocação...) apareceu
        public const ushort Roster = 10140;            // lista de jogadores da dungeon
        public const ushort Property = 10062;          // valor de um ator mudou (HP...)
        public const ushort Cooldown = 10044;          // P2C_SkillRemainedTime: recarga real de uma skill (início/fim em ms)
        public const ushort BuffList = 10049;          // P2C_ReportBuffInfoList: buffs aplicados/renovados num ator
        public const ushort BuffRemove = 10050;        // P2C_ReportRemoveBuffInfo: um buff saiu (ator, instância)

        public const ushort BattleState = 10046;       // P2C_ReportBattleState: ator, estado (1 = em combate; 0 e 4 = saiu)
        public static ushort Id(byte[] m) => (ushort)((m[6] << 8) | m[7]);

        public static bool ValidHeader(byte[] b, int i, int end)
        {
            if (i + Header > end) return false;
            int n = (b[i] << 8) | b[i + 1];
            int body = (b[i + 17] << 8) | b[i + 18];
            if (n >= 13 && body == n - 13) return true;
            // cabeçalho estendido (23 bytes: 4 zeros antes do tamanho do corpo), nas respostas Result* (10033, 10220...).
            // Sem isto o corte pulava a mensagem byte a byte e podia casar um tamanho falso, engolindo outras mensagens.
            return i + 23 <= end && n >= 17 && b[i + 17] == 0 && b[i + 18] == 0 && b[i + 19] == 0 && b[i + 20] == 0
                   && ((b[i + 21] << 8) | b[i + 22]) == n - 17;
        }

        /// <summary>Cabeçalho de 23 bytes: a cifra começa no byte 23 e conta a posição como se fossem 19 (−4).</summary>
        public static bool Extended(byte[] m) =>
            m.Length >= 23 && m[17] == 0 && m[18] == 0 && m[19] == 0 && m[20] == 0 && ((m[21] << 8) | m[22]) + 6 + 17 == m.Length;

        /// <summary>Tabela XOR do jogo: fixa e igual em todas as sessões (meter/protocolo/tabela_xor.bin).
        /// A aprendida do tráfego fica de reserva para depois de um patch.</summary>
        public static readonly byte[] DefaultTable = Convert.FromBase64String(
            "t6dwkvVn5aiLMyfDglX3lOk0t2LrstmhXxUskdrbsNjIOmCqKF3FuxWYx/xNah0SBlrJOftMVXQdYFvvSUYJCJLObqFbLZj8wuQ4sDgn6YxCfRlpx7+OnlpAtKtR6ALjLSrygnPrf//PoWSqMbzmgql4J9VbzGf0O8Hjo7ElZNtClsmru+K1NjMT19Xx7HbkVx+92ZXiIEjM6GdcZyRdVLGTGK2tAuy7RB3GismNfoDYTPXoTu8pWwhXdc1rsqteW8QUA63hcK/V5Z84NOtO++cmLLSFdH3iJUM1O7ICjVnyJVM8tK5mn54v+fvpE8Wp1BeDZ0lFe4qJm1Y7O7+YXQ==");
    }

    /// <summary>Remonta um sentido de uma conexão TCP e corta em mensagens.</summary>
    public sealed class TcpStream
    {
        private uint? _next;
        private readonly SortedDictionary<uint, byte[]> _ahead = new SortedDictionary<uint, byte[]>();
        private byte[] _buf = new byte[1 << 16];
        private int _start, _end;
        public long SkippedBytes { get; private set; }

        private DateTime? _holeSince;                   // quando apareceu o buraco que está sendo esperado

        /// <param name="when">hora do pacote: com ela, um buraco espera 3 s pela retransmissão antes de pular (igual ao
        /// Leitor do Python, sdso/protocolo/leitor.py); sem ela, pula depois de 256 segmentos adiantados.</param>
        public List<byte[]> Feed(uint seq, byte[] data, DateTime? when = null)
        {
            var outp = new List<byte[]>();
            if (data.Length == 0) return outp;
            if (_next == null) _next = seq;

            int rel = unchecked((int)(seq - _next.Value));
            if (rel > 0)
            {
                if (!_ahead.ContainsKey(seq)) _ahead[seq] = data;
                if (_holeSince == null) _holeSince = when;
                bool skip = when.HasValue && _holeSince.HasValue ? (when.Value - _holeSince.Value).TotalSeconds >= 3 || _ahead.Count > 4096 : _ahead.Count > 256;
                if (skip) Resync();                    // buraco que não fecha: pula
                else return outp;
            }
            else Append(data, -rel);

            // segmentos que chegaram adiantados
            while (_ahead.Count > 0)
            {
                bool progressed = false;
                foreach (var kv in _ahead)
                {
                    int r = unchecked((int)(kv.Key - _next.Value));
                    if (r > 0) break;
                    _ahead.Remove(kv.Key);
                    Append(kv.Value, -r);
                    progressed = true;
                    break;
                }
                if (!progressed) break;
            }
            if (_ahead.Count == 0) _holeSince = null;

            Cut(outp);
            return outp;
        }

        private void Resync()
        {
            using (var e = _ahead.GetEnumerator())
            {
                e.MoveNext();
                SkippedBytes += _end - _start;
                _start = _end = 0;
                _next = e.Current.Key;
            }
            _holeSince = null;
        }

        private void Append(byte[] data, int skip)
        {
            if (skip >= data.Length) return;              // retransmissão
            int n = data.Length - skip;
            if (_end + n > _buf.Length)
            {
                int live = _end - _start;
                var nb = live + n > _buf.Length ? new byte[Math.Max(_buf.Length * 2, live + n)] : _buf;
                Buffer.BlockCopy(_buf, _start, nb, 0, live);
                _buf = nb; _start = 0; _end = live;
            }
            Buffer.BlockCopy(data, skip, _buf, _end, n);
            _end += n;
            _next = unchecked(_next.Value + (uint)n);
        }

        private void Cut(List<byte[]> outp)
        {
            while (_end - _start >= Msg.Header)
            {
                if (!Msg.ValidHeader(_buf, _start, _end)) { _start++; SkippedBytes++; continue; }
                int total = ((_buf[_start] << 8) | _buf[_start + 1]) + 6;
                if (_end - _start < total) break;
                var m = new byte[total];
                Buffer.BlockCopy(_buf, _start, m, 0, total);
                outp.Add(m);
                _start += total;
            }
            if (_start == _end) _start = _end = 0;
        }
    }

    /// <summary>Aprende a tabela XOR a partir do próprio tráfego.</summary>
    public sealed class KeyLearner
    {
        private readonly int[,] _counts = new int[256, 256];
        public int Messages { get; private set; }

        public void Observe(byte[] m)
        {
            if (m.Length <= Msg.Header + 2) return;
            int k = m[16], start = Msg.Extended(m) ? 23 : Msg.Header, d = start - Msg.Header;
            for (int pos = start; pos < m.Length; pos++) _counts[(k + pos - d) & 0xFF, m[pos]]++;
            Messages++;
        }

        public byte[] Build()
        {
            var t = new byte[256];
            for (int c = 0; c < 256; c++)
            {
                int best = 0, bestN = -1;
                for (int v = 0; v < 256; v++) if (_counts[c, v] > bestN) { bestN = _counts[c, v]; best = v; }
                t[c] = (byte)best;
            }
            return t;
        }

        public static byte[] Decrypt(byte[] m, byte[] table)
        {
            var d = (byte[])m.Clone();
            int k = m[16], start = Msg.Extended(m) ? 23 : Msg.Header, sh = start - Msg.Header;
            for (int pos = start; pos < d.Length; pos++) d[pos] ^= table[(k + pos - sh) & 0xFF];
            return d;
        }
    }

    public sealed class Hit
    {
        public DateTime Time;
        public long Attacker, Target;
        public int CastId;                 // liga o golpe ao uso da skill (10032)
        public string Skill;
        public long Damage, HpAfter;
        public int DamageType, MultiHit;
        public bool Critical, Back, Block, Heal, NoDamage, Burst, Reflect, FromObject;
    }

    /// <summary>Um buff/debuff de uma mensagem 10049.</summary>
    public sealed class BuffItem
    {
        public long Instance, Source, Start, End;   // End = -1 (2^64-1): sem fim
        public uint Buff, Stacks;
        public string Origin;
    }

    public sealed class Spawn
    {
        public long Actor, Owner, MaxHp;
        public string Code;
        public uint TableId;
    }

    public sealed class Reader
    {
        private readonly byte[] _b; private int _i;
        public Reader(byte[] b, int offset) { _b = b; _i = offset; }
        public int Position => _i;
        private void Need(int n) { if (_i + n > _b.Length) throw new IndexOutOfRangeException(); }
        public byte U8() { Need(1); return _b[_i++]; }
        public short I16() { Need(2); var v = (short)((_b[_i] << 8) | _b[_i + 1]); _i += 2; return v; }
        public ushort U16() => unchecked((ushort)I16());
        public int I32() { Need(4); int v = (_b[_i] << 24) | (_b[_i + 1] << 16) | (_b[_i + 2] << 8) | _b[_i + 3]; _i += 4; return v; }
        public long I64() { long hi = (uint)I32(); long lo = (uint)I32(); return (hi << 32) | lo; }
        public string WStr()
        {
            int n = U16(); Need(n);
            var s = Encoding.Unicode.GetString(_b, _i, n).TrimEnd('\0');
            _i += n;
            return s;
        }
    }

    public static class Parser
    {
        public static List<Hit> Impact(byte[] m)
        {
            var r = new Reader(m, Msg.Header);
            long caster = r.I64(); r.I64();
            int cast = r.I32();
            string skill = r.WStr();
            r.I32(); r.I32(); r.I16();
            int count = r.U16();
            if (count > 256) throw new FormatException("contagem de alvos");
            var hits = new List<Hit>(count);
            for (int i = 0; i < count; i++)
            {
                var h = new Hit { Skill = skill, CastId = cast };
                h.Target = r.I64();
                long extra = r.I64();
                h.Attacker = extra > 0 ? extra : caster;
                h.DamageType = r.U16();
                h.Damage = r.I64();
                h.HpAfter = r.I64();
                r.I64(); r.I64(); r.I32();
                h.NoDamage = r.U8() != 0; r.U8();
                h.Critical = r.U8() != 0; h.Back = r.U8() != 0; h.Block = r.U8() != 0; r.U8();
                h.Reflect = r.U8() != 0; h.Heal = r.U8() != 0;
                r.I16(); r.U8(); r.I16();
                h.MultiHit = r.I32(); r.I32();
                h.Burst = r.U8() != 0;
                hits.Add(h);
            }
            return hits;
        }

        public static List<Hit> ObjectImpact(byte[] m, ushort id)
        {
            var r = new Reader(m, Msg.Header);
            long caster = r.I64();
            long fixedTarget = 0;
            int count = 1;
            if (id == Msg.ObjImpact) { fixedTarget = r.I64(); r.I64(); r.I32(); }
            else { r.I64(); r.I32(); count = r.U16(); }
            if (count > 256) throw new FormatException("contagem de alvos");
            var hits = new List<Hit>(count);
            for (int i = 0; i < count; i++)
            {
                var h = new Hit { FromObject = true, MultiHit = 1 };
                h.Target = id == Msg.ObjImpact ? fixedTarget : r.I64();
                r.I16();
                h.DamageType = r.I16();
                h.Damage = r.I64();
                h.HpAfter = r.I64();
                r.I32();
                h.NoDamage = r.U8() != 0; r.U8();
                h.Critical = r.U8() != 0; h.Heal = r.U8() != 0; h.Block = r.U8() != 0; r.U8();
                h.Skill = r.WStr();
                h.Burst = r.U8() != 0;
                long extra = r.I64();
                h.Attacker = extra > 0 ? extra : caster;
                hits.Add(h);
            }
            return hits;
        }

        /// <summary>10044: (ator, skill, início ms, fim ms). Duração 0 = recarga devolvida.</summary>
        public static (long actor, string skill, long start, long end) Cooldown(byte[] m)
        {
            var r = new Reader(m, Msg.Header);
            long actor = r.I64(); r.U16();
            string skill = r.WStr();
            return (actor, skill, r.I64(), r.I64());
        }

        /// <summary>10049: (dono, buffs). Cada item: instância, fonte, id, início, fim, acúmulos, skill de origem.</summary>
        public static (long owner, List<BuffItem> items) Buffs(byte[] m)
        {
            var r = new Reader(m, Msg.Header);
            long owner = r.I64(); r.I64(); r.U8(); r.U8();
            int n = r.U16();
            if (n > 512) throw new FormatException("contagem de buffs");
            var items = new List<BuffItem>(n);
            for (int i = 0; i < n; i++)
            {
                var b = new BuffItem { Instance = r.I64(), Source = r.I64(), Buff = (uint)r.I32(), Start = r.I64(), End = r.I64(), Stacks = (uint)r.I32(), Origin = r.WStr() };
                r.I32(); r.I32();
                items.Add(b);
            }
            return (owner, items);
        }

        /// <summary>10050: (dono, instância removida).</summary>
        public static (long owner, long instance) BuffRemove(byte[] m)
        {
            var r = new Reader(m, Msg.Header);
            return (r.I64(), r.I64());
        }

        /// <summary>10032 (cliente): (herói, id do uso, skill).</summary>
        public static (long hero, int cast, string skill) UseSkill(byte[] m)
        {
            var r = new Reader(m, Msg.Header);
            return (r.I64(), r.I32(), r.WStr());
        }

        /// <summary>
        /// 10021: ator, 25 bytes fixos, código do spawn (texto), u32 id da tabela de atores,
        /// 12 bytes, u16 n + n*u32, HP (i64). Invocação de jogador: código numérico e o
        /// id do dono 103 bytes depois do HP. Devolve null se não parecer um spawn.
        /// </summary>
        public static Spawn Spawn(byte[] m)
        {
            int b = Msg.Header;
            var r = new Reader(m, b);
            long actor = r.I64();
            r = new Reader(m, b + 33);
            string code = r.WStr();
            if (!Printable(code)) return null;
            uint table = unchecked((uint)r.I32());
            for (int i = 0; i < 3; i++) r.I32();
            int n = r.U16();
            if (n > 256) return null;
            for (int i = 0; i < n; i++) r.I32();
            long hp = r.I64();
            if (hp <= 0 || hp >= 10_000_000_000_000L) return null;
            long owner = 0;
            if (IsDigits(code) && r.Position + 111 <= m.Length)
            {
                var o = new Reader(m, r.Position + 103).I64();
                if (o > 0) owner = o;
            }
            return new Spawn { Actor = actor, Code = code, TableId = table, MaxHp = hp, Owner = owner };
        }

        /// <summary>
        /// 10140: cada jogador tem u64 conta, u32, u64 ator, u64 conta (de novo), nome (u16 + UTF-16).
        /// A conta repetida dos dois lados do ator é o que acha cada registro.
        /// </summary>
        public static Dictionary<long, string> Roster(byte[] m)
        {
            var outp = new Dictionary<long, string>();
            int b = Msg.Header, end = m.Length - 6;
            for (int i = b + 12; i + 18 < end; i++)
            {
                bool same = true, zero = true;
                for (int k = 0; k < 8; k++)
                {
                    byte x = m[i + 8 + k];
                    if (x != m[i - 12 + k]) { same = false; break; }
                    if (x != 0) zero = false;
                }
                if (!same || zero) continue;
                int n = (m[i + 16] << 8) | m[i + 17];
                if (n < 2 || n > 64 || n % 2 != 0 || i + 18 + n > end) continue;
                string name = Encoding.Unicode.GetString(m, i + 18, n).TrimEnd('\0');
                if (name.Length == 0 || name.Any(c => char.IsControl(c) || c == '�')) continue;
                outp[new Reader(m, i).I64()] = name;
            }
            return outp;
        }

        private static bool IsDigits(string s) { foreach (var c in s) if (c < '0' || c > '9') return false; return s.Length > 0; }

        public static bool Plausible(Hit h) =>
            h.Damage >= 0 && h.Damage < 1_000_000_000_000L && Printable(h.Skill);

        public static bool Printable(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 128) return false;
            foreach (var c in s) if (c <= 32 || c >= 127) return false;
            return true;
        }
    }
}
