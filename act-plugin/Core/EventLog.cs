using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Exporta cada luta em JSONL (uma linha JSON por evento) para o 7DSOLogs (7DSOPlus) ler. Contrato v1:
    ///   meta     v, t, jog (id do jogador), eu (id da sua entidade)
    ///   use      skill                                   skill usada por você
    ///   hit      skill dano crit costas burst alvo hp    golpe SEU num inimigo (hp = HP do alvo depois)
    ///   taken    atacante skill dano hp                  golpe que VOCÊ levou (hp = o seu HP depois)
    ///   cd       heroi tecla dur skill                   recarga real iniciada (dur 0 = devolvida)
    ///   buff     heroi tecla buff tipo inst dono dur acum origem   buff seu (tipo "buff") ou debuff seu no inimigo ("debuff")
    ///            ATENÇÃO: tipo diz onde o efeito chegou (dono = você -> "buff"), não o que ele é. O servidor manda muitos debuffs
    ///            que você põe no chefe como buff na SUA entidade (Taranis, 08/12: Defesa -20% do Q do Gowther). Para saber se é
    ///            buff ou debuff, classifique pelo id (BuffTable / nomes_buffs.json), como o 7DSOLogs faz.
    ///            tecla: "q" "e" "r" (skill) ou, se durar 1 s ou mais, "passiva" "tag" "basico" "equip" (equipamento: heroi vazio)
    ///   buffend  heroi tecla buff tipo inst
    ///   end      hits duracao
    /// Contrato v2 (compatível com o v1; leitores v1 ignoram o que não conhecem):
    ///   team     jog id heroi skill dano crit alvo       golpe de OUTRO jogador do grupo num inimigo (jog = nome, id = entidade)
    /// "t" = segundos desde a época Unix. Eventos com "pre":true são dos PRE s antes da luta (buffs e recargas já rodando).
    /// A luta abre no 1º golpe dado/recebido e fecha IdleSeconds depois do último; com menos de MinHits golpes seus, é descartada.
    /// Só entra o que é da SUA conta (fonte do buff = seu jogador/entidade).
    /// </summary>
    public sealed class EventLog : IDisposable
    {
        private const double Pre = 30.0;
        private const int MinHits = 5;
        private static readonly Regex SkillRe = new Regex(@"^(?:(?:grade|garde)_\d+_)?([a-z0-9]+)_([a-z0-9]+)_skill_(q|e|r)(?:_.*)?$", RegexOptions.Compiled);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // buffs que não vêm de Q/E/R: passiva, Tag, ataque básico/carregado (do herói) e equipamento (sem herói)
        private static readonly Regex PassiveRe = new Regex(@"^(?:(?:grade|garde)_\d+_)?(?:apostle_)?([a-z0-9]+)_[a-z0-9]+_(skillpassive|skill_tag|normalatk|chargeatk)(?:_.*)?$", RegexOptions.Compiled);
        private static readonly Regex GearRe = new Regex(@"^ep(?:wp|eq|set|lb)_", RegexOptions.Compiled);
        private const long MinOtherMs = 1000;      // abaixo disso é gatilho interno (0,001 s), não um efeito que dura

        private readonly string _dir;
        private readonly object _lock = new object();
        private readonly LinkedList<(double t, string line)> _pre = new LinkedList<(double, string)>();
        private readonly Dictionary<(string, string), (double t, double dur, string line)> _lastCd = new Dictionary<(string, string), (double, double, string)>();
        private readonly Dictionary<long, (string hero, string key, uint buff, string kind)> _inst = new Dictionary<long, (string, string, uint, string)>();
        private StreamWriter _w;
        private string _path;
        private double _t0, _last;
        private int _hits;

        public int IdleSeconds = 10, Keep = 100;
        public long? Me;                  // sua entidade (atacante dos golpes das suas skills)
        public long? Player;              // seu jogador (campo 0 do uso de skill)
        public string Directory => _dir;
        public bool InFight { get { lock (_lock) return _w != null; } }
        public event Action<string> FightWritten;

        public EventLog(string dir) { _dir = dir; System.IO.Directory.CreateDirectory(dir); }

        // ------------------------------------------------------------------ entrada
        public void SkillUsed(DateTime time, long player, string skill)
        {
            lock (_lock)
            {
                Player = player;
                Add(T(time), "{\"e\":\"use\",\"t\":" + N(T(time)) + ",\"skill\":" + Q(skill) + "}", false);
            }
        }

        public void Hit(Hit h)
        {
            lock (_lock)
            {
                if (Me == null) return;
                double t = T(h.Time);
                if (h.Attacker == Me.Value && !h.Heal && !h.NoDamage && h.Damage > 0)
                    Add(t, "{\"e\":\"hit\",\"t\":" + N(t) + ",\"skill\":" + Q(h.Skill) + ",\"dano\":" + h.Damage + ",\"crit\":" + B(h.Critical) +
                           ",\"costas\":" + B(h.Back) + ",\"burst\":" + B(h.Burst) + ",\"alvo\":" + h.Target + ",\"hp\":" + h.HpAfter + "}", true);
                else if (h.Target == Me.Value && h.Attacker != Me.Value && !h.Heal && h.Damage > 0)
                    Add(t, "{\"e\":\"taken\",\"t\":" + N(t) + ",\"atacante\":" + h.Attacker + ",\"skill\":" + Q(h.Skill) + ",\"dano\":" + h.Damage + ",\"hp\":" + h.HpAfter + "}", true);
            }
        }

        /// <summary>Golpe de OUTRO jogador do grupo num inimigo (contrato v2). Chame depois de Combat.Apply.
        /// Só entra dentro de uma luta SUA já aberta e não a prolonga (aliado batendo longe de você não vira luta).</summary>
        public void Team(Classified c)
        {
            if (c == null || c.Kind != HitKind.Damage || c.Hit == null || c.Player == null) return;
            lock (_lock)
            {
                if (Me == null || c.AttackerId == Me.Value || _w == null) return;   // os seus já saem como "hit"
                var h = c.Hit;
                double t = T(h.Time);
                if (t - _last > IdleSeconds) return;                                // a luta já está para fechar
                Add(t, "{\"e\":\"team\",\"t\":" + N(t) + ",\"jog\":" + Q(c.Player) + ",\"id\":" + c.AttackerId + ",\"heroi\":" + Q(c.Hero) +
                       ",\"skill\":" + Q(h.Skill) + ",\"dano\":" + h.Damage + ",\"crit\":" + B(h.Critical) + ",\"alvo\":" + h.Target + "}", false);
            }
        }

        public void Cooldown(DateTime time, long actor, string skill, long startMs, long endMs)
        {
            var m = SkillRe.Match(skill);
            if (!m.Success) return;
            double t = T(time), dur = Math.Round((endMs - startMs) / 1000.0, 3);
            string hero = m.Groups[1].Value, key = m.Groups[3].Value;
            string line = "{\"e\":\"cd\",\"t\":" + N(t) + ",\"heroi\":" + Q(hero) + ",\"tecla\":" + Q(key) + ",\"dur\":" + N(dur) + ",\"skill\":" + Q(skill) + "}";
            lock (_lock)
            {
                _lastCd[(hero, key)] = (t, dur, line);
                Add(t, line, false);
            }
        }

        public void Buffs(DateTime time, long owner, List<BuffItem> items)
        {
            lock (_lock)
            {
                if (Me == null) return;
                bool mine = owner == Me.Value;
                double t = T(time);
                foreach (var b in items)
                {
                    bool own = (Player.HasValue && b.Source == Player.Value) || b.Source == Me.Value || (mine && b.Source == -1);
                    if (!own || b.End == -1) continue;                         // só da minha conta e só o que tem fim
                    string hero, key, origin = b.Origin ?? "";
                    var m = SkillRe.Match(origin);
                    if (m.Success) { hero = m.Groups[1].Value; key = m.Groups[3].Value; }
                    else if (b.End - b.Start < MinOtherMs) continue;
                    else if ((m = PassiveRe.Match(origin)).Success)
                    {
                        hero = m.Groups[1].Value;
                        var g = m.Groups[2].Value;
                        key = g == "skillpassive" ? "passiva" : g == "skill_tag" ? "tag" : "basico";
                    }
                    else if (GearRe.IsMatch(origin)) { hero = ""; key = "equip"; }
                    else continue;
                    string kind = mine ? "buff" : "debuff";
                    _inst[b.Instance] = (hero, key, b.Buff, kind);
                    if (_inst.Count > 20000) _inst.Clear();
                    Add(t, "{\"e\":\"buff\",\"t\":" + N(t) + ",\"heroi\":" + Q(hero) + ",\"tecla\":" + Q(key) + ",\"buff\":" + b.Buff + ",\"tipo\":" + Q(kind) +
                           ",\"inst\":" + b.Instance + ",\"dono\":" + owner + ",\"dur\":" + N(Math.Round((b.End - b.Start) / 1000.0, 3)) +
                           ",\"acum\":" + b.Stacks + ",\"origem\":" + Q(b.Origin) + "}", false);
                }
            }
        }

        public void BuffRemoved(DateTime time, long owner, long instance)
        {
            lock (_lock)
            {
                if (!_inst.TryGetValue(instance, out var i)) return;
                _inst.Remove(instance);
                double t = T(time);
                Add(t, "{\"e\":\"buffend\",\"t\":" + N(t) + ",\"heroi\":" + Q(i.hero) + ",\"tecla\":" + Q(i.key) + ",\"buff\":" + i.buff + ",\"tipo\":" + Q(i.kind) + ",\"inst\":" + instance + "}", false);
            }
        }

        /// <summary>Chame de vez em quando (1 s): fecha a luta que ficou parada.</summary>
        public void Tick(DateTime now)
        {
            lock (_lock) { if (_w != null && T(now) - _last > IdleSeconds + 1) Close(); }
        }

        public void Dispose() { lock (_lock) { if (_w != null) Close(); } }

        // ------------------------------------------------------------------ luta
        private void Add(double t, string line, bool combat)
        {
            if (_w != null && t - _last > IdleSeconds) Close();
            if (_w == null)
            {
                if (!combat)
                {
                    _pre.AddLast((t, line));
                    while (_pre.First != null && _pre.First.Value.t < t - Pre) _pre.RemoveFirst();
                    return;
                }
                Open(t);
            }
            _w.WriteLine(line);
            if (combat) { _last = t; if (line.Contains("\"e\":\"hit\"")) _hits++; }
        }

        private void Open(double t)
        {
            _t0 = _last = t; _hits = 0;
            _path = Path.Combine(_dir, DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).LocalDateTime.ToString("yyyyMMdd-HHmmss", Inv) + ".jsonl");
            _w = new StreamWriter(new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
            _w.WriteLine("{\"e\":\"meta\",\"v\":2,\"t\":" + N(t) + ",\"jog\":" + (Player.HasValue ? Player.Value.ToString(Inv) : "null") + ",\"eu\":" + (Me.HasValue ? Me.Value.ToString(Inv) : "null") + "}");
            var seen = new HashSet<(string, string)>();
            foreach (var (_, line) in _pre)
            {
                _w.WriteLine(Mark(line));
                var m = Regex.Match(line, "\"e\":\"cd\".*\"heroi\":\"([^\"]*)\",\"tecla\":\"([^\"]*)\"");
                if (m.Success) seen.Add((m.Groups[1].Value, m.Groups[2].Value));
            }
            foreach (var kv in _lastCd)                                         // recargas mais antigas que ainda correm
                if (!seen.Contains(kv.Key) && kv.Value.t + kv.Value.dur > t) _w.WriteLine(Mark(kv.Value.line));
            _pre.Clear();
        }

        private static string Mark(string line) => line.Substring(0, line.Length - 1) + ",\"pre\":true}";

        private void Close()
        {
            _w.WriteLine("{\"e\":\"end\",\"t\":" + N(_last) + ",\"hits\":" + _hits + ",\"duracao\":" + N(Math.Round(_last - _t0, 3)) + "}");
            _w.Dispose(); _w = null;
            string path = _path; _path = null;
            if (_hits < MinHits) { try { File.Delete(path); } catch { } return; }
            try
            {
                foreach (var old in System.IO.Directory.GetFiles(_dir, "*.jsonl").OrderByDescending(x => x).Skip(Keep)) File.Delete(old);
            }
            catch { }
            FightWritten?.Invoke(path);
        }

        // ------------------------------------------------------------------ formatação
        private static double T(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds() / 1000.0;
        private static string N(double v) => v.ToString("0.###", Inv);
        private static string B(bool v) => v ? "1" : "0";

        private static string Q(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}
