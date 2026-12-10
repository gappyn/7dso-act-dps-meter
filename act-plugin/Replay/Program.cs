using System;
using System.IO;
using System.Linq;
using SDSOrigin.Core;

// Testa o núcleo do plugin numa captura .pcap, sem o ACT e sem o jogo.
// Uso: Replay.exe [--por-heroi] <captura.pcap> [...]
internal static class Program
{
    private static int Main(string[] args)
    {
        bool perHero = args.Contains("--por-heroi");
        if (args.Contains("--pt")) L.Language = "Português";
        var liveAt = Array.IndexOf(args, "--ao-vivo");
        if (liveAt >= 0) return Live(liveAt + 1 < args.Length && int.TryParse(args[liveAt + 1], out var secs) ? secs : 30);
        var pkAt = Array.IndexOf(args, "--pktmon-teste");
        if (pkAt >= 0) return PktmonTest(pkAt + 1 < args.Length && int.TryParse(args[pkAt + 1], out var s2) ? s2 : 6);
        var pngAt = Array.IndexOf(args, "--png");
        var evAt = Array.IndexOf(args, "--eventos");
        var evDir = evAt >= 0 && evAt + 1 < args.Length ? args[evAt + 1] : null;
        var gAt = Array.IndexOf(args, "--golpes");          // fase 8 do PLANO_MODULOS: golpe a golpe, para comparar com o índice do Python
        var gArq = gAt >= 0 && gAt + 1 < args.Length ? args[gAt + 1] : null;
        var files = args.Where((a, i) => !a.StartsWith("--") && (pngAt < 0 || i != pngAt + 1) && (evAt < 0 || i != evAt + 1) && (gAt < 0 || i != gAt + 1)).ToList();
        if (files.Count == 0) { Console.WriteLine("uso: Replay [--por-heroi] <captura.pcap> ..."); return 1; }
        var keyFile = Path.Combine(Path.GetTempPath(), "7dso_replay_key.bin");
        if (File.Exists(keyFile)) File.Delete(keyFile);

        foreach (var pcap in files)
        {
            var eng = new Engine(keyFile);
            var combat = new Combat { PerHero = perHero };
            int ignored = 0;
            eng.Log += s => Console.WriteLine("  [motor] " + s);
            eng.Spawned += s => { combat.OnSpawn(s); };
            eng.PropertyChanged += combat.OnProperty;
            eng.RosterDecoded += r => { combat.OnRoster(r); Console.WriteLine("  [roster] " + string.Join(", ", r.Values)); };
            long? lateMe = null; int seen = 0; bool late = args.Contains("--me-atrasado");
            eng.MeIdentified += id => { if (late) lateMe = id; else combat.OnMe(id); };
            eng.HitDecoded += h => { if (lateMe.HasValue && ++seen == 40) { combat.OnMe(lateMe.Value); Console.WriteLine("  [teste] identificado depois de 40 golpes"); } };
            EventLog evlog = null;
            eng.HitDecoded += h => { var cl = combat.Apply(h);if (cl.Kind == HitKind.Ignore) ignored++; try { evlog?.Team(cl); } catch (Exception ex) { Console.WriteLine("  [erro team] " + ex); } };
            var gw = gArq != null ? new StreamWriter(files.Count > 1 ? Path.Combine(gArq, Path.GetFileNameWithoutExtension(pcap) + "_plugin.csv") : gArq) : null;
            gw?.WriteLine("hora,atacante,alvo,skill,dano,hp_depois,crit,bloqueio,cura,sem_dano");
            if (gw != null) eng.HitDecoded += h => gw.WriteLine($"{h.Time:HH:mm:ss.fff},{h.Attacker},{h.Target},{h.Skill},{h.Damage},{h.HpAfter},{(h.Critical ? 1 : 0)},{(h.Block ? 1 : 0)},{(h.Heal ? 1 : 0)},{(h.NoDamage ? 1 : 0)}");
            if (evDir != null)
            {
                evlog = new EventLog(evDir) { Keep = 100000 };
                evlog.FightWritten += f => Console.WriteLine("  [eventos] " + Path.GetFileName(f));
                eng.MeIdentified += id => evlog.Me = id;
                eng.SkillUsed += evlog.SkillUsed;
                eng.CooldownStarted += evlog.Cooldown;
                eng.BuffsApplied += evlog.Buffs;
                eng.BuffRemoved += evlog.BuffRemoved;
                eng.HitDecoded += evlog.Hit;
            }
            foreach (var (t, ip) in PcapFile.Read(pcap)) eng.Feed(t, ip);
            gw?.Dispose();
            evlog?.Dispose();
            var png = Array.IndexOf(args, "--png");
            if (png >= 0 && png + 1 < args.Length) RenderPngs(combat, args[png + 1], perHero);
            combat.EndFight();

            Console.WriteLine($"\n=== {Path.GetFileName(pcap)}: {eng.Messages} mensagens, {eng.Hits} hits ({ignored} ignorados), " +
                              $"{eng.ParseErrors} erros, chave {(eng.KeyConfirmed ? "OK" : "não")}, {combat.History.Count} lutas");

            foreach (var f in combat.History.AsEnumerable().Reverse())
            {
                Console.WriteLine($"\n  ## {f.Title}  {f.Start:HH:mm:ss}  {f.Seconds:F0}s de combate, {f.Segments.Count} encontros");
                foreach (var sg in f.Segments) Console.WriteLine($"     encontro {sg.Number}: {sg.Start:HH:mm:ss} {sg.Seconds,4:F0}s  {sg.Title,-22} dano {sg.Players.Values.Sum(a => a.Damage.Total),12:N0}");
                foreach (var e in f.Enemies.Values.Where(e => e.DamageTaken > 0))
                    Console.WriteLine($"     inimigo: {e.Name}{(e.Boss ? " [chefe]" : "")} HP máx {e.MaxHp:N0}, recebeu {e.DamageTaken:N0}");
                foreach (var (tab, sel, by) in new (string, Func<Actor, Stat>, Func<Actor, System.Collections.Generic.Dictionary<string, Stat>>)[]
                         { ("DPS", a => a.Damage, a => a.DamageBy), ("HEAL", a => a.Healing, a => a.HealBy), ("TANK", a => a.Taken, a => a.TakenFrom) })
                {
                    var rows = f.Rows(perHero).Where(a => sel(a).Total > 0).OrderByDescending(a => sel(a).Total).ToList();
                    if (rows.Count == 0) continue;
                    long total = rows.Sum(a => sel(a).Total);
                    Console.WriteLine($"     [{tab}]");
                    foreach (var a in rows)
                    {
                        var s = sel(a);
                        Console.WriteLine($"       {a.Name,-22} {s.Total / f.Seconds,10:N0}/s {s.Total,12:N0} {100.0 * s.Total / total,5:F1}%  " +
                                          $"crit {s.CritRate:P0}  maior {s.Max:N0}  {(tab == "TANK" ? $"bloq {s.Blocks} mortes {a.Deaths}" : $"herói {a.MainHero}")}");
                        foreach (var kv in by(a).OrderByDescending(kv => kv.Value.Total).Take(5))
                            Console.WriteLine($"           {kv.Key,-48} {kv.Value.Total,12:N0} {kv.Value.Hits,4}x");
                    }
                }
            }
        }
        return 0;
    }

    /// <summary>Testa a fonte pktmon com qualquer TCP (sem o jogo): conta pacotes, fluxos e bytes por alguns segundos.</summary>
    private static int PktmonTest(int secs)
    {
        long n = 0, bytes = 0, max = 0; var flows = new System.Collections.Generic.HashSet<string>();
        using (var p = new PktmonCapture((sp, dp) => true))
        {
            p.Log += s => Console.WriteLine("  [pktmon] " + s);
            p.Ip4Packet += (t, ip) =>
            {
                n++; bytes += ip.Length; if (ip.Length > max) max = ip.Length;
                int ihl = (ip[0] & 15) * 4;
                lock (flows) flows.Add($"{ip[12]}.{ip[13]}.{ip[14]}.{ip[15]}:{(ip[ihl] << 8) | ip[ihl + 1]}>{ip[16]}.{ip[17]}.{ip[18]}.{ip[19]}:{(ip[ihl + 2] << 8) | ip[ihl + 3]}");
            };
            p.Start();
            Console.WriteLine($"escutando {secs}s: {p.Describe} ({IntPtr.Size * 8} bits)");
            System.Threading.Thread.Sleep(secs * 1000);
            Console.WriteLine($"resultado: {n} pacotes TCP, {flows.Count} fluxos, {bytes:N0} bytes, maior {max}");
        }
        return n > 0 ? 0 : 3;
    }

    /// <summary>Teste ao vivo com o jogo pelo pktmon (precisa de administrador).</summary>
    private static int Live(int secs)
    {
        var eng = new Engine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                          "Advanced Combat Tracker", "Config", "SDSOrigin.key"));
        var combat = new Combat();
        var q = new System.Collections.Concurrent.BlockingCollection<(DateTime, byte[])>();
        eng.Log += s => Console.WriteLine("  [motor] " + s);
        eng.Spawned += combat.OnSpawn;
        eng.PropertyChanged += combat.OnProperty;
        eng.MeIdentified += combat.OnMe;
        int hits = 0;
        eng.HitDecoded += h => { hits++; combat.Apply(h); };
        using (var raw = new PktmonCapture())
        {
            raw.Log += s => Console.WriteLine("  [raw] " + s);
            raw.Ip4Packet += (t, ip) => q.Add((t, ip));
            raw.Start();
            Console.WriteLine($"escutando {secs}s: {raw.Describe}");
            var end = DateTime.Now.AddSeconds(secs);
            while (DateTime.Now < end)
                if (q.TryTake(out var item, 200)) eng.Feed(item.Item1, item.Item2);
            Console.WriteLine($"\nresultado: {raw.Describe}, pacotes do servidor {raw.GamePackets}, pacotes no motor {eng.Packets}, " +
                              $"mensagens {eng.Messages}, golpes {hits}, erros {eng.ParseErrors}, chave {(eng.KeyConfirmed ? "OK" : "não")}, servidor {eng.Server}");
            var f = combat.Current;
            if (f != null)
                foreach (var a in f.Players.Values)
                    Console.WriteLine($"  {a.Name}: dano {a.Damage.Total:N0} ({a.Damage.Hits} golpes), cura {a.Healing.Total:N0}, recebido {a.Taken.Total:N0}");
        }
        return 0;
    }

    /// <summary>Desenha o overlay da maior luta em PNG, uma imagem por aba.</summary>
    private static void RenderPngs(Combat combat, string dir, bool perHero)
    {
        Directory.CreateDirectory(dir);
        var cfg = SDSOrigin.Act.Settings.Load(dir);
        cfg.W = 460; cfg.H = 250; cfg.Opacity = 1; cfg.PerHero = perHero; cfg.Collapsed = false;
        cfg.Onboarded = true; cfg.View = "table"; cfg.HideNames = false;
        // ícone de teste (um círculo) para conferir o desenho de ícones reais
        SDSOrigin.Act.Icons.Dir = Path.Combine(dir, "icones");
        Directory.CreateDirectory(SDSOrigin.Act.Icons.Dir);
        using (var bmp = new System.Drawing.Bitmap(64, 64))
        using (var gg = System.Drawing.Graphics.FromImage(bmp))
        {
            gg.Clear(System.Drawing.Color.FromArgb(40, 60, 120));
            gg.FillEllipse(System.Drawing.Brushes.Gold, 12, 12, 40, 40);
            bmp.Save(Path.Combine(SDSOrigin.Act.Icons.Dir, "Lancelot.png"));
        }
        if (combat.Current == null) return;
        using (var ov = new SDSOrigin.Act.Overlay(combat, cfg, () => { }))
        {
            string themeTag = "";
            void Save(string name)
            {
                using (var bmp = new System.Drawing.Bitmap(ov.Width, ov.Height))
                {
                    ov.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, ov.Width, ov.Height));
                    var file = Path.Combine(dir, themeTag + name + (perHero ? "_heroi" : "") + ".png");
                    bmp.Save(file);
                    Console.WriteLine("  png: " + file);
                }
            }
            void UseTheme(string t)
            {
                cfg.Theme = t;
                themeTag = t == "Jogo (escuro)" ? "escuro_" : t == "Jogo (claro)" ? "claro_" : "classico_";
                ov.ApplyTheme();
            }
            var themes = SDSOrigin.Act.Theme.Names;
            ov.FightIndex = -1;                                            // luta atual (ainda aberta)
            var me = combat.Current.Rows(perHero).OrderByDescending(a => a.Damage.Total + a.Taken.Total).First().Name;
            foreach (var th in themes)
            {
                UseTheme(th);
                foreach (var tab in new[] { "DPS", "HEAL", "TANK" })
                {
                    cfg.Tab = tab;
                    ov.Expanded = null; Save($"luta_{tab}");
                    ov.Expanded = me; Save($"luta_{tab}_detalhe");
                }
                cfg.Tab = "DPS"; ov.Expanded = null;
                var segs = combat.Current.Segments;
                int best = Enumerable.Range(0, segs.Count).OrderByDescending(i => segs[i].Players.Values.Sum(a => a.Damage.Total)).First();
                ov.SegmentIndex = best; Save("encontro");
                ov.SegmentIndex = -1;
                ov.Width = 310; Save("estreito");
                ov.Width = 460;
                cfg.Collapsed = true; ov.ApplyTheme(); Save("recolhido");
                cfg.Collapsed = false; ov.Height = 250;
                ov.OpenPanel("picker"); Save("painel_lutas");
                ov.OpenPanel("menu"); Save("painel_menu");
                ov.OpenPanel("none");
            }
            // ---- v1.1: dicas, gráfico, ordenação, nomes escondidos, colunas, aviso, ícones, copiar
            UseTheme("Jogo (escuro)");
            cfg.Onboarded = false; Save("v11_dicas"); cfg.Onboarded = true;
            cfg.View = "graph"; ov.Expanded = null; ov.Refresh2(); Save("v11_grafico");
            cfg.PerHero = true; combat.PerHero = true; ov.Refresh2(); Save("v11_grafico_heroi");
            cfg.View = "table"; ov.Refresh2(); Save("v11_tabela_heroi");
            var realMe = combat.MyId; combat.MyId = null;                 // finge que todos são "outros" para ver o borrão
            cfg.HideNames = true; ov.Refresh2(); Save("v11_nomes_escondidos");
            combat.MyId = realMe;
            Console.WriteLine("  copiar: " + ov.ParseText());
            cfg.HideNames = false; cfg.PerHero = perHero; combat.PerHero = perHero;
            ov.OpenPanel("columns"); Save("v11_painel_colunas"); ov.OpenPanel("none");
            ov.Warning = "A captura não está recebendo nada do jogo."; ov.WarningButton = "Reiniciar captura"; ov.WarningAction = () => { };
            ov.Refresh2(); Save("v11_aviso"); ov.Warning = null;
            UseTheme("Jogo (claro)"); cfg.View = "graph"; ov.Refresh2(); Save("v11_grafico"); cfg.View = "table";

            combat.EndFight();
            // histórico: grava e lê de volta
            var store = new HistoryStore(Path.Combine(dir, "historico"));
            store.Save(combat.History[0]); store.Flush();
            var back = store.Load()[0];
            Console.WriteLine($"  histórico: original dano {combat.History[0].Players.Values.Sum(a => a.Damage.Total):N0} / {combat.History[0].Segments.Count} enc. " +
                              $"-> lido dano {back.Players.Values.Sum(a => a.Damage.Total):N0} / {back.Segments.Count} enc., título '{back.Title}', " +
                              $"linha do tempo {back.Players.Values.Sum(a => a.DamageTl.Count)} s");
            foreach (var th in themes)
            {
                UseTheme(th);
                ov.FightIndex = -1; Save("limpo");
                ov.FightIndex = 0; Save("historico");
            }
        }
    }
}
