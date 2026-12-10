using System;
using System.Collections.Generic;
using System.Linq;

namespace SDSOrigin.Core
{
    public sealed class Stat
    {
        public long Total;
        public int Hits, Crits, Blocks;
        public long Max;
        public string MaxName;

        public void Add(long v, bool crit, string name, bool block = false)
        {
            Total += v; Hits++;
            if (crit) Crits++;
            if (block) Blocks++;
            if (v > Max) { Max = v; MaxName = name; }
        }

        public double CritRate => Hits == 0 ? 0 : (double)Crits / Hits;
        public Stat Clone() => (Stat)MemberwiseClone();
    }

    public sealed class Actor
    {
        public long Id;
        public string Name;
        public Stat Damage = new Stat(), Healing = new Stat(), Taken = new Stat();
        public int Deaths;
        public readonly Dictionary<string, Stat> DamageBy = new Dictionary<string, Stat>();   // "Herói: skill"
        public readonly Dictionary<string, Stat> HealBy = new Dictionary<string, Stat>();
        public readonly Dictionary<string, Stat> TakenFrom = new Dictionary<string, Stat>();  // "Monstro: skill"
        public readonly Dictionary<string, long> HeroDamage = new Dictionary<string, long>();
        // linha do tempo: valor por segundo (chave = segundo absoluto, DateTime.Ticks / TicksPerSecond)
        public readonly Dictionary<long, long> DamageTl = new Dictionary<long, long>();
        public readonly Dictionary<long, long> HealTl = new Dictionary<long, long>();
        public readonly Dictionary<long, long> TakenTl = new Dictionary<long, long>();

        public static long Sec(DateTime t) => t.Ticks / TimeSpan.TicksPerSecond;

        internal static void Tick(Dictionary<long, long> tl, DateTime t, long v)
        {
            var k = Sec(t);
            tl[k] = (tl.TryGetValue(k, out var old) ? old : 0) + v;
        }

        /// <summary>Média por segundo nos últimos <paramref name="window"/> segundos até <paramref name="until"/>.</summary>
        public static double Recent(Dictionary<long, long> tl, DateTime until, int window)
        {
            long end = Sec(until), sum = 0;
            for (long k = end - window + 1; k <= end; k++) if (tl.TryGetValue(k, out var v)) sum += v;
            return (double)sum / window;
        }

        public string Hero;          // só nas linhas por herói
        public int Potential;        // só nas linhas por herói (0 = ainda não apareceu)
        public string MainHero => Hero ?? (HeroDamage.Count == 0 ? null : HeroDamage.OrderByDescending(kv => kv.Value).First().Key);

        internal static Stat Get(Dictionary<string, Stat> d, string k)
        {
            if (!d.TryGetValue(k, out var s)) d[k] = s = new Stat();
            return s;
        }
    }

    public sealed class Enemy
    {
        public long Id;
        public string Name;
        public bool Boss;
        public long MaxHp, LastHp = -1, DamageTaken;
    }

    public sealed class Fight
    {
        public DateTime Start, End;
        public bool Ended;
        public DateTime EndedAt;          // relógio do PC quando a luta foi encerrada
        public readonly Dictionary<string, Actor> Players = new Dictionary<string, Actor>();   // chave: nome exibido
        public readonly Dictionary<string, Actor> HeroRows = new Dictionary<string, Actor>();  // "nome (herói)"
        public IEnumerable<Actor> Rows(bool perHero) => perHero ? HeroRows.Values : Players.Values;
        public readonly Dictionary<long, Enemy> Enemies = new Dictionary<long, Enemy>();

        /// <summary>Encontros (trechos separados por tempo sem dar dano). Vazio dentro de um encontro.</summary>
        public readonly List<Fight> Segments = new List<Fight>();
        public int Number;                  // número do encontro dentro da luta

        /// <summary>Tempo de combate: na luta inteira, a soma dos encontros (pausas não contam).</summary>
        public double Seconds => Segments.Count > 0 ? Math.Max(1.0, Segments.Sum(s => s.Seconds)) : Math.Max(1.0, (End - Start).TotalSeconds);

        public string Title
        {
            get
            {
                var e = Enemies.Values.Where(x => x.DamageTaken > 0)
                    .OrderByDescending(x => x.Boss).ThenByDescending(x => x.DamageTaken).FirstOrDefault();
                if (e == null) return L.T("Luta");
                int others = Enemies.Values.Count(x => x.DamageTaken > 0) - 1;
                var hp = e.MaxHp > 0 && e.LastHp >= 0 ? $"  {Math.Min(1.0, (double)e.LastHp / e.MaxHp):P0}" : "";
                return (others > 0 ? $"{e.Name} +{others}" : e.Name) + hp;
            }
        }
    }

    public enum HitKind { Ignore, Damage, Heal, Taken }

    /// <summary>Um golpe já classificado, pronto para o ACT.</summary>
    public sealed class Classified
    {
        public HitKind Kind;
        public string Attacker, Victim, Ability, Hero;
        public string Player;          // nome do jogador sem o herói (só em Damage)
        public long AttackerId;        // id do jogador já resolvido (invocação -> dono) (só em Damage)
        public long[] Pieces;         // golpes múltiplos separados
        public Hit Hit;
    }

    /// <summary>
    /// Modelo de lutas: quem é jogador, quem é monstro, nomes, separação por luta e
    /// totais de dano / cura / dano recebido. Use sempre dentro de lock(Sync).
    /// </summary>
    public sealed class Combat
    {
        public readonly object Sync = new object();
        public TimeSpan Idle = TimeSpan.FromSeconds(10);
        public string MyName = L.T("Você");
        public bool PerHero;                       // uma linha por herói em vez de por jogador
        public long? MyId;
        public Fight Current;
        public readonly List<Fight> History = new List<Fight>();     // mais recente primeiro
        public int HistoryMax = 30;
        /// <summary>Chamado quando uma luta é encerrada (para gravar no disco).</summary>
        public event Action<Fight> FightEnded;
        public readonly Dictionary<string, string> Renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<long, string> _roster = new Dictionary<long, string>();
        private readonly Dictionary<long, Spawn> _spawns = new Dictionary<long, Spawn>();
        private readonly HashSet<long> _players = new HashSet<long>();

        public void OnSpawn(Spawn s) { _spawns[s.Actor] = s; }
        /// <summary>10062 propriedade 0 = HP atual: o HP do inimigo fica certo mesmo quando quem bate é outro jogador.</summary>
        public void OnProperty(long actor, int prop, long value)
        {
            if (prop != 0 || value < 0) return;
            foreach (var f in new[] { Current, CurrentSeg })
                if (f != null && !f.Ended && f.Enemies.TryGetValue(actor, out var e)) e.LastHp = value;
        }
        public void OnRoster(Dictionary<long, string> r)
        {
            foreach (var kv in r)
            {
                var old = PlayerName(kv.Key);
                bool unnamed = _players.Contains(kv.Key) && !_roster.ContainsKey(kv.Key) && !(MyId.HasValue && kv.Key == MyId.Value);
                _roster[kv.Key] = kv.Value; _players.Add(kv.Key);
                if (unnamed) Rename(old, kv.Value);     // já tinha linha "Jogador 1234": junta no nome
            }
        }
        /// <summary>Define quem é você e junta as linhas criadas antes disso ("Jogador 1234") na sua.</summary>
        public void OnMe(long id)
        {
            var old = PlayerName(id);
            MyId = id;
            _players.Add(id);
            Rename(old, MyName);
        }

        /// <summary>Troca o nome exibido de um jogador em todas as lutas, juntando linhas se preciso.</summary>
        public void Rename(string oldName, string newName)
        {
            if (oldName == newName) return;
            var fights = History.Concat(new[] { Current }).Where(x => x != null).Distinct().ToList();
            foreach (var f in fights.Concat(fights.SelectMany(x => x.Segments)).ToList())
            {
                Merge(f.Players, oldName, newName);
                foreach (var key in f.HeroRows.Keys.Where(k => k.StartsWith(oldName + " (")).ToList())
                    Merge(f.HeroRows, key, newName + key.Substring(oldName.Length));
            }
        }

        private static void Merge(Dictionary<string, Actor> d, string from, string to)
        {
            if (!d.TryGetValue(from, out var src)) return;
            d.Remove(from);
            if (!d.TryGetValue(to, out var dst)) { src.Name = to; d[to] = src; return; }
            Add(dst.Damage, src.Damage); Add(dst.Healing, src.Healing); Add(dst.Taken, src.Taken);
            dst.Deaths += src.Deaths;
            dst.Potential = Math.Max(dst.Potential, src.Potential);
            foreach (var (a, b) in new[] { (dst.DamageBy, src.DamageBy), (dst.HealBy, src.HealBy), (dst.TakenFrom, src.TakenFrom) })
                foreach (var kv in b) Add(Actor.Get(a, kv.Key), kv.Value);
            foreach (var kv in src.HeroDamage) dst.HeroDamage[kv.Key] = (dst.HeroDamage.TryGetValue(kv.Key, out var v) ? v : 0) + kv.Value;
            foreach (var (tlTo, tlFrom) in new[] { (dst.DamageTl, src.DamageTl), (dst.HealTl, src.HealTl), (dst.TakenTl, src.TakenTl) })
                foreach (var kv in tlFrom) tlTo[kv.Key] = (tlTo.TryGetValue(kv.Key, out var t0) ? t0 : 0) + kv.Value;
        }

        private static void Add(Stat a, Stat b)
        {
            a.Total += b.Total; a.Hits += b.Hits; a.Crits += b.Crits; a.Blocks += b.Blocks;
            if (b.Max > a.Max) { a.Max = b.Max; a.MaxName = b.MaxName; }
        }

        public string PlayerName(long id)
        {
            if (MyId.HasValue && id == MyId.Value) return MyName;
            if (_roster.TryGetValue(id, out var n)) return n;
            return L.F("Jogador {0}", (Math.Abs(id) % 10000).ToString("0000"));
        }

        public (string name, bool boss) EnemyName(long id)
        {
            if (_spawns.TryGetValue(id, out var s))
            {
                if (OwnerOf(s) is long owner && owner != id)
                {
                    if (_players.Contains(owner)) return (L.F("Invocação de {0}", PlayerName(owner)), false);
                    if (_spawns.ContainsKey(owner)) return (L.F("Invocação de {0}", EnemyName(owner).name), false);
                    return (L.T("Invocação"), false);
                }
                var (name, boss) = Names.Monster(s.Code);
                if (Renames.TryGetValue(s.Code, out var custom) || Renames.TryGetValue(name, out custom)) name = custom;
                return (name, boss);
            }
            return (L.F("Alvo {0}", (Math.Abs(id) % 10000).ToString("0000")), false);
        }

        public string SpawnCode(long id) => _spawns.TryGetValue(id, out var s) ? s.Code : null;

        private static long? OwnerOf(Spawn s)
        {
            if (s.Owner > 0) return s.Owner;
            if (s.Code.Length > 8 && s.Code.All(char.IsDigit) && long.TryParse(s.Code, out var o)) return o;
            return null;
        }

        /// <summary>Resolve invocações de jogador para o dono.</summary>
        private long Resolve(long id)
        {
            for (int i = 0; i < 4 && _spawns.TryGetValue(id, out var s) && OwnerOf(s) is long o && _players.Contains(o); i++) id = o;
            return id;
        }

        public readonly Potentials Potentials = new Potentials();

        private int PotentialOf(long id, string name, string hero, string skill)
        {
            if (hero == null) return 0;
            bool me = MyId.HasValue && id == MyId.Value;
            return Potentials.See(me ? "*" : name, hero, skill, me || _roster.ContainsKey(id));
        }

        public Classified Apply(Hit h)
        {
            var sk = Names.Skill(h.Skill);
            long atk = Resolve(h.Attacker);
            if (atk > 0 && (sk.IsHero || (MyId.HasValue && atk == MyId.Value))) _players.Add(atk);   // -1 = autor desconhecido
            if (h.Heal && _players.Contains(atk)) _players.Add(h.Target);

            bool atkPlayer = _players.Contains(atk);
            bool tgtPlayer = _players.Contains(h.Target);
            var c = new Classified { Hit = h, Hero = sk.IsHero ? sk.Hero : null };

            if (h.Heal && atkPlayer) c.Kind = HitKind.Heal;
            else if (!h.Heal && atkPlayer && !tgtPlayer) c.Kind = HitKind.Damage;
            else if (!h.Heal && !atkPlayer && tgtPlayer) c.Kind = HitKind.Taken;
            else return c;                                                  // PvP, monstro x monstro...
            if (h.Damage <= 0 && !(c.Kind == HitKind.Taken && h.Block)) { c.Kind = HitKind.Ignore; return c; }

            // golpes múltiplos chegam somados: separa em partes iguais
            int n = Math.Max(1, Math.Min(h.MultiHit, 100));
            c.Pieces = new long[n];
            for (int i = 0; i < n; i++) c.Pieces[i] = h.Damage / n;
            c.Pieces[n - 1] += h.Damage % n;

            // a luta termina em EndFight (botão Encerrar ou Tick, quando o combate acaba); o tempo sem dar dano só abre um novo encontro
            if (Current == null || Current.Ended)
            {
                if (c.Kind == HitKind.Heal) { c.Kind = HitKind.Ignore; return c; }   // cura sozinha não abre luta
                Current = new Fight { Start = h.Time, End = h.Time };
            }
            if (c.Kind != HitKind.Heal && (CurrentSeg == null || CurrentSeg.Ended || (c.Kind == HitKind.Damage && h.Time - _lastDealt > Idle)))
            {
                if (CurrentSeg != null && !CurrentSeg.Ended) CloseSegment();
                CurrentSeg = new Fight { Start = h.Time, End = h.Time, Number = Current.Segments.Count + 1 };
                Current.Segments.Add(CurrentSeg);
            }
            if (h.Time > Current.End) Current.End = h.Time;
            if (CurrentSeg != null && !CurrentSeg.Ended && h.Time > CurrentSeg.End) CurrentSeg.End = h.Time;
            if (c.Kind == HitKind.Damage) { _lastDealt = h.Time; _lastDealtWall = Now(); }
            if (c.Kind != HitKind.Heal) _lastActionWall = Now();

            if (c.Hero != null && c.Kind != HitKind.Taken) _lastHero[atk] = c.Hero;
            switch (c.Kind)
            {
                case HitKind.Damage:
                {
                    var name = PlayerName(atk);
                    c.Attacker = WithHero(name, c.Hero);
                    c.Player = name; c.AttackerId = atk;
                    var (en, boss) = EnemyName(h.Target);
                    c.Victim = en;
                    c.Ability = sk.ToString();
                    var pot = PotentialOf(atk, name, c.Hero, h.Skill);
                    foreach (var a in Both(name, atk, c.Hero ?? L.T("Geral")))
                    {
                        if (a.Hero != null) a.Potential = Math.Max(a.Potential, pot);
                        foreach (var v in c.Pieces) { a.Damage.Add(v, h.Critical, c.Ability); Actor.Get(a.DamageBy, c.Ability).Add(v, h.Critical, c.Ability); }
                        if (c.Hero != null) a.HeroDamage[c.Hero] = (a.HeroDamage.TryGetValue(c.Hero, out var hd) ? hd : 0) + h.Damage;
                        Actor.Tick(a.DamageTl, h.Time, h.Damage);
                    }
                    foreach (var f in Targets())
                    {
                        var e = EnemyOf(f, h.Target, en, boss);
                        e.DamageTaken += h.Damage;
                        e.LastHp = h.HpAfter;
                    }
                    break;
                }
                case HitKind.Heal:
                {
                    var name = PlayerName(atk);
                    c.Attacker = WithHero(name, c.Hero);
                    c.Victim = PlayerName(h.Target);
                    c.Ability = sk.ToString();
                    var pot = PotentialOf(atk, name, c.Hero, h.Skill);
                    foreach (var a in Both(name, atk, c.Hero ?? L.T("Geral")))
                    {
                        if (a.Hero != null) a.Potential = Math.Max(a.Potential, pot);
                        foreach (var v in c.Pieces) { a.Healing.Add(v, h.Critical, c.Ability); Actor.Get(a.HealBy, c.Ability).Add(v, h.Critical, c.Ability); }
                        Actor.Tick(a.HealTl, h.Time, h.Damage);
                    }
                    break;
                }
                case HitKind.Taken:
                {
                    var (en, _) = EnemyName(atk);
                    var name = PlayerName(h.Target);
                    var hero = _lastHero.TryGetValue(h.Target, out var lh) ? lh : null;
                    c.Attacker = en;
                    c.Victim = WithHero(name, hero);
                    var msk = Names.Skill(h.Skill);
                    c.Ability = en + ": " + (msk.IsHero ? msk.ToString() : msk.Label);
                    var pot = PotentialOf(h.Target, name, hero, null);
                    foreach (var a in Both(name, h.Target, hero ?? L.T("Geral")))
                    {
                        if (a.Hero != null) a.Potential = Math.Max(a.Potential, pot);
                        foreach (var v in c.Pieces) { a.Taken.Add(v, h.Critical, c.Ability, h.Block); Actor.Get(a.TakenFrom, c.Ability).Add(v, h.Critical, c.Ability, h.Block); }
                        if (h.HpAfter == 0 && h.Damage > 0) a.Deaths++;
                        Actor.Tick(a.TakenTl, h.Time, h.Damage);
                    }
                    break;
                }
            }
            return c;
        }

        private readonly Dictionary<long, string> _lastHero = new Dictionary<long, string>();

        private string WithHero(string name, string hero) => PerHero && hero != null ? $"{name} ({hero})" : name;

        /// <summary>A linha do jogador e, se houver herói, a linha "jogador (herói)".</summary>
        private IEnumerable<Actor> Both(string name, long id, string hero)
        {
            foreach (var f in Targets())
            {
                yield return Get(f.Players, name, id, null);
                if (hero != null) yield return Get(f.HeroRows, $"{name} ({hero})", id, hero);
            }
        }

        /// <summary>Onde um golpe é somado: a luta inteira e o encontro atual.</summary>
        private IEnumerable<Fight> Targets()
        {
            yield return Current;
            if (CurrentSeg != null && !CurrentSeg.Ended) yield return CurrentSeg;
        }

        private static Actor Get(Dictionary<string, Actor> d, string key, long id, string hero)
        {
            if (!d.TryGetValue(key, out var a)) d[key] = a = new Actor { Id = id, Name = key, Hero = hero };
            return a;
        }

        private Enemy EnemyOf(Fight f, long id, string name, bool boss)
        {
            if (!f.Enemies.TryGetValue(id, out var e))
            {
                f.Enemies[id] = e = new Enemy { Id = id, Name = name, Boss = boss };
                if (_spawns.TryGetValue(id, out var s)) e.MaxHp = s.MaxHp;
            }
            return e;
        }

        public Fight CurrentSeg;
        private DateTime _lastDealt, _lastDealtWall;

        private void CloseSegment()
        {
            if (CurrentSeg == null || CurrentSeg.Ended) return;
            CurrentSeg.Ended = true;
            CurrentSeg.EndedAt = DateTime.Now;
        }

        /// <summary>Encerra a luta (botão Encerrar): vai para o histórico e o overlay fica limpo.</summary>
        public void EndFight()
        {
            CloseSegment();
            if (Current != null && !Current.Ended)
            {
                Current.Ended = true;
                Current.EndedAt = DateTime.Now;
                if (Current.Players.Count > 0)
                {
                    History.Insert(0, Current);
                    if (History.Count > HistoryMax) History.RemoveAt(History.Count - 1);
                    FightEnded?.Invoke(Current);
                }
            }
            Current = null;
            CurrentSeg = null;
        }

        public void Reset() => EndFight();

        public Func<DateTime> Now = () => DateTime.Now;          // trocado só em teste
        private DateTime _lastActionWall;                        // último golpe dado ou levado por qualquer um do grupo
        private readonly Dictionary<long, DateTime> _outSince = new Dictionary<long, DateTime>();   // ator fora de combate desde
        private static readonly TimeSpan OutGrace = TimeSpan.FromSeconds(6);    // o jogo às vezes tira e devolve na hora
        private static readonly TimeSpan MaxQuiet = TimeSpan.FromSeconds(60);   // reserva, se o aviso do jogo não vier

        public void OnBattleState(long actor, int state)
        {
            if (state == 1) _outSince.Remove(actor);
            else if (!_outSince.ContainsKey(actor))
            {
                if (_outSince.Count > 5000) _outSince.Clear();
                _outSince[actor] = Now();
            }
        }

        /// <summary>Chamado pelo relógio da interface: encerra a luta quando o combate acaba (o jogo tirou você de combate e
        /// ninguém bateu nem apanhou por OutGrace) e fecha o encontro depois de Idle sem dar dano. Devolve a luta encerrada.</summary>
        public Fight Tick()
        {
            if (Current != null && !Current.Ended)
            {
                var now = Now();
                var quiet = now - _lastActionWall;
                bool left = MyId.HasValue && _outSince.TryGetValue(MyId.Value, out var since) && now - since >= OutGrace;
                if ((left && quiet >= OutGrace) || quiet >= MaxQuiet)
                {
                    var f = Current;
                    if (f.Players.Values.All(a => a.Damage.Total == 0)) { Current = null; CurrentSeg = null; }   // só apanhou: não suja o histórico
                    else EndFight();
                    return f;
                }
            }
            if (CurrentSeg != null && !CurrentSeg.Ended && Now() - _lastDealtWall > Idle) CloseSegment();
            return null;
        }
    }
}
