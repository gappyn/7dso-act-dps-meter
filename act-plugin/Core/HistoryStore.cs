using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Guarda as lutas encerradas em disco (um JSON por luta) para que o histórico
    /// sobreviva ao reinício do ACT. Mantém só as mais recentes.
    /// </summary>
    public sealed class HistoryStore
    {
        private readonly string _dir;
        public int Keep = 30;

        public HistoryStore(string dir) { _dir = dir; Directory.CreateDirectory(dir); }

        private readonly object _writeLock = new object();
        private System.Threading.Tasks.Task _last = System.Threading.Tasks.Task.CompletedTask;

        /// <summary>Espera a última gravação terminar (ao fechar o ACT).</summary>
        public void Flush() { try { _last.Wait(3000); } catch (Exception) { } }

        /// <summary>Copia a luta agora (quem chama segura a trava do combate) e grava o JSON numa thread de fundo: a gravação
        /// (centenas de KB) rodava na thread da interface com a trava presa, travando overlay e parser no fim de cada luta.</summary>
        public void Save(Fight f)
        {
            FightDto dto;
            string file;
            try
            {
                dto = FightDto.From(f);
                file = Path.Combine(_dir, f.Start.ToString("yyyyMMdd-HHmmss") + ".json");
            }
            catch (Exception) { return; }
            _last = System.Threading.Tasks.Task.Run(() =>
            {
                lock (_writeLock)
                {
                    try
                    {
                        using (var fs = File.Create(file)) new DataContractJsonSerializer(typeof(FightDto)).WriteObject(fs, dto);
                        foreach (var old in Directory.GetFiles(_dir, "*.json").OrderByDescending(x => x).Skip(Keep))
                            File.Delete(old);
                    }
                    catch (Exception) { }
                }
            });
        }

        /// <summary>Lutas salvas, da mais recente para a mais antiga.</summary>
        public List<Fight> Load()
        {
            var list = new List<Fight>();
            var ser = new DataContractJsonSerializer(typeof(FightDto));
            foreach (var file in Directory.GetFiles(_dir, "*.json").OrderByDescending(x => x).Take(Keep))
            {
                try
                {
                    using (var fs = File.OpenRead(file)) list.Add(((FightDto)ser.ReadObject(fs)).ToFight());
                }
                catch (Exception) { }                     // arquivo corrompido / versão antiga: ignora
            }
            return list;
        }

        // ------------------------------------------------------------------ formato do arquivo

        [DataContract] private sealed class StatDto
        {
            [DataMember] public long T, M; [DataMember] public int H, C, B; [DataMember] public string N;
            public static StatDto From(Stat s) => new StatDto { T = s.Total, M = s.Max, H = s.Hits, C = s.Crits, B = s.Blocks, N = s.MaxName };
            public Stat To() => new Stat { Total = T, Max = M, Hits = H, Crits = C, Blocks = B, MaxName = N };
        }

        [DataContract] private sealed class KeyStat { [DataMember] public string K; [DataMember] public StatDto S; }
        [DataContract] private sealed class KeyLong { [DataMember] public string K; [DataMember] public long V; }
        [DataContract] private sealed class Sample { [DataMember] public long S; [DataMember] public long V; }

        [DataContract] private sealed class ActorDto
        {
            [DataMember] public long Id; [DataMember] public string Name, Hero; [DataMember] public int Deaths, Pot;
            [DataMember] public StatDto Dmg, Heal, Taken;
            [DataMember] public List<KeyStat> DmgBy, HealBy, TakenFrom;
            [DataMember] public List<KeyLong> HeroDmg;
            [DataMember] public List<Sample> DmgTl, HealTl, TakenTl;

            public static ActorDto From(Actor a) => new ActorDto
            {
                Id = a.Id, Name = a.Name, Hero = a.Hero, Deaths = a.Deaths, Pot = a.Potential,
                Dmg = StatDto.From(a.Damage), Heal = StatDto.From(a.Healing), Taken = StatDto.From(a.Taken),
                DmgBy = Ks(a.DamageBy), HealBy = Ks(a.HealBy), TakenFrom = Ks(a.TakenFrom),
                HeroDmg = a.HeroDamage.Select(kv => new KeyLong { K = kv.Key, V = kv.Value }).ToList(),
                DmgTl = Tl(a.DamageTl), HealTl = Tl(a.HealTl), TakenTl = Tl(a.TakenTl),
            };

            public Actor To()
            {
                var a = new Actor { Id = Id, Name = Name, Hero = Hero, Deaths = Deaths, Potential = Pot, Damage = Dmg?.To() ?? new Stat(), Healing = Heal?.To() ?? new Stat(), Taken = Taken?.To() ?? new Stat() };
                foreach (var (d, l) in new[] { (a.DamageBy, DmgBy), (a.HealBy, HealBy), (a.TakenFrom, TakenFrom) })
                    foreach (var ks in l ?? new List<KeyStat>()) d[ks.K] = ks.S.To();
                foreach (var kl in HeroDmg ?? new List<KeyLong>()) a.HeroDamage[kl.K] = kl.V;
                foreach (var (d, l) in new[] { (a.DamageTl, DmgTl), (a.HealTl, HealTl), (a.TakenTl, TakenTl) })
                    foreach (var sm in l ?? new List<Sample>()) d[sm.S] = sm.V;
                return a;
            }

            private static List<KeyStat> Ks(Dictionary<string, Stat> d) => d.Select(kv => new KeyStat { K = kv.Key, S = StatDto.From(kv.Value) }).ToList();
            private static List<Sample> Tl(Dictionary<long, long> d) => d.OrderBy(kv => kv.Key).Select(kv => new Sample { S = kv.Key, V = kv.Value }).ToList();
        }

        [DataContract] private sealed class EnemyDto
        {
            [DataMember] public long Id, MaxHp, LastHp, Dmg; [DataMember] public string Name; [DataMember] public bool Boss;
        }

        [DataContract] private sealed class FightDto
        {
            [DataMember] public int Version = 1, Number;
            [DataMember] public long Start, End, EndedAt;
            [DataMember] public List<ActorDto> Players, HeroRows;
            [DataMember] public List<EnemyDto> Enemies;
            [DataMember] public List<FightDto> Segments;

            public static FightDto From(Fight f) => new FightDto
            {
                Number = f.Number, Start = f.Start.Ticks, End = f.End.Ticks, EndedAt = f.EndedAt.Ticks,
                Players = f.Players.Values.Select(ActorDto.From).ToList(),
                HeroRows = f.HeroRows.Values.Select(ActorDto.From).ToList(),
                Enemies = f.Enemies.Values.Select(e => new EnemyDto { Id = e.Id, Name = e.Name, Boss = e.Boss, MaxHp = e.MaxHp, LastHp = e.LastHp, Dmg = e.DamageTaken }).ToList(),
                Segments = f.Segments.Select(From).ToList(),
            };

            public Fight ToFight()
            {
                var f = new Fight { Number = Number, Start = new DateTime(Start), End = new DateTime(End), EndedAt = new DateTime(EndedAt), Ended = true };
                foreach (var a in Players ?? new List<ActorDto>()) f.Players[a.Name] = a.To();
                foreach (var a in HeroRows ?? new List<ActorDto>()) f.HeroRows[a.Name] = a.To();
                foreach (var e in Enemies ?? new List<EnemyDto>())
                    f.Enemies[e.Id] = new Enemy { Id = e.Id, Name = e.Name, Boss = e.Boss, MaxHp = e.MaxHp, LastHp = e.LastHp, DamageTaken = e.Dmg };
                foreach (var s in Segments ?? new List<FightDto>()) f.Segments.Add(s.ToFight());
                return f;
            }
        }
    }
}
