using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SDSOrigin.Core;

namespace SDSOrigin.Act
{
    /// <summary>
    /// Overlay no estilo dos medidores modernos de MMORPG: abas DPS / HEAL / TANK,
    /// tabela com cabeçalho de colunas e dicas, linha de total, seletor de luta/encontro, detalhe
    /// por skill, painéis internos (nada de menus do Windows) e temas que combinam com o menu do jogo.
    /// </summary>
    public sealed class Overlay : Form
    {
        private static readonly string[] Tabs = { "DPS", "HEAL", "TANK" };
        // cor por herói (como a cor de classe nos MMORPGs); o resto sai de uma paleta fixa
        private static readonly Dictionary<string, Color> HeroColor = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["Meliodas"] = Color.FromArgb(200, 70, 60), ["Elizabeth"] = Color.FromArgb(214, 172, 70),
            ["Ban"] = Color.FromArgb(170, 40, 60), ["King"] = Color.FromArgb(100, 170, 80),
            ["Diane"] = Color.FromArgb(214, 130, 60), ["Gowther"] = Color.FromArgb(206, 100, 160),
            ["Merlin"] = Color.FromArgb(130, 90, 200), ["Seranox"] = Color.FromArgb(210, 80, 95), ["Escanor"] = Color.FromArgb(225, 150, 30),
            ["Lancelot"] = Color.FromArgb(70, 120, 215), ["Tristan"] = Color.FromArgb(50, 170, 185),
            ["Percival"] = Color.FromArgb(100, 185, 95), ["Gawain"] = Color.FromArgb(220, 180, 60),
            ["Melascula"] = Color.FromArgb(140, 70, 180), ["Hawk"] = Color.FromArgb(220, 140, 150),
        };
        private static readonly Color[] Palette =
        {
            Color.FromArgb(80, 150, 195), Color.FromArgb(195, 115, 75), Color.FromArgb(110, 170, 110),
            Color.FromArgb(170, 110, 190), Color.FromArgb(190, 170, 80), Color.FromArgb(80, 180, 160),
        };

        private const int Grip = 12, Radius = 8;
        private int HeaderH, BarH, ColH, RowH, DetailH, ItemH;

        private readonly Combat _combat;
        private readonly Settings _cfg;
        private readonly Action _saveCfg;
        private readonly Timer _timer = new Timer { Interval = 500 };
        private readonly Timer _anim = new Timer { Interval = 33 };
        private Theme _t;
        private Font _font, _bold, _small, _smallBold, _title, _num, _name, _nameBold, _nameSmall, _tabFont;
        private Snapshot _snap = new Snapshot();
        private int _fightIndex = -1;            // -1 = luta atual; senão índice no histórico
        private int _segIndex = -1;              // -1 = luta inteira; senão índice do encontro
        private string _expanded;                // linha aberta no detalhe
        private int _detailScroll;               // primeira linha mostrada do detalhe
        private string _scrollFor;               // de qual linha é essa rolagem
        private readonly List<(Rectangle r, Action click)> _hot = new List<(Rectangle, Action)>();
        private readonly List<(Rectangle r, string tip)> _tips = new List<(Rectangle, string)>();
        private readonly Dictionary<string, double> _barShown = new Dictionary<string, double>();   // barras animadas
        private Point _mouse = new Point(-1, -1);

        public event Action SettingsChanged;

        public Overlay(Combat combat, Settings cfg, Action saveCfg)
        {
            _combat = combat; _cfg = cfg; _saveCfg = saveCfg;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Text = "7DS Origin";
            ApplyTheme();
            Bounds = new Rectangle(cfg.X, cfg.Y, cfg.W, cfg.H);
            Opacity = Math.Min(cfg.Opacity, 0.99);       // < 1 mantém a janela "layered" (necessário p/ deixar clique passar)
            _timer.Tick += (s, e) => Refresh2();
            _timer.Start();
            _anim.Tick += (s, e) => Invalidate();
            _altTimer.Tick += (s, e) => UpdateInteractive();
            _altTimer.Start();
        }

        public int FightIndex { get => _fightIndex; set { _fightIndex = value; _segIndex = -1; Refresh2(); } }
        public int SegmentIndex { get => _segIndex; set { _segIndex = value; Refresh2(); } }
        public string Expanded { get => _expanded; set { _expanded = value; Refresh2(); } }

        /// <summary>Recria fontes, medidas e cores a partir do tema e do tamanho de texto.</summary>
        public void ApplyTheme()
        {
            _t = Theme.Get(_cfg.Theme);
            float k = Math.Max(80, Math.Min(140, _cfg.FontScale)) / 100f;
            foreach (var f in new[] { _font, _bold, _small, _smallBold, _title, _num, _name, _nameBold, _nameSmall, _tabFont }) f?.Dispose();
            _font = new Font(_t.BodyFont, 9f * k);
            _bold = new Font(_t.BodyFont, 9f * k, FontStyle.Bold);
            _small = new Font(_t.BodyFont, 7.5f * k);
            _smallBold = new Font(_t.BodyFont, 7.5f * k, FontStyle.Bold);
            _title = new Font(_t.TitleFont, 10f * k, FontStyle.Bold);
            _num = new Font(_t.BodyFont, 9.5f * k, FontStyle.Bold);
            // nomes, abas e itens de menu em serifa nos temas do jogo (como "Hero Info", "Book of Stars")
            _name = new Font(_t.NameFont, 9.5f * k);
            _nameBold = new Font(_t.NameFont, 9.5f * k, FontStyle.Bold);
            _nameSmall = new Font(_t.NameFont, 7.5f * k);
            _tabFont = new Font(_t.NameFont, 8.5f * k, FontStyle.Bold);
            HeaderH = (int)(28 * k); BarH = (int)(24 * k); ColH = (int)(17 * k); RowH = (int)(22 * k);
            DetailH = (int)(17 * k); ItemH = (int)(20 * k);
            BackColor = _t.Window;
            MinimumSize = new Size(300, HeaderH + RowH);
            if (_cfg.Collapsed) FitCollapsed();
            UpdateRegion();
            Invalidate();
        }

        // ------------------------------------------------------------------ janela, ALT, atalhos

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8;          // TOOLWINDOW | NOACTIVATE | TOPMOST
                if (_cfg != null && _cfg.AltOnly) cp.ExStyle |= 0x80000 | 0x20;   // começa deixando o clique passar
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotKey(Handle, 1, 0x2 | 0x4, (int)Keys.M);   // Ctrl+Shift+M: mostra / esconde
            RegisterHotKey(Handle, 2, 0x2 | 0x4, (int)Keys.L);   // Ctrl+Shift+L: modo ALT
            ApplyClickThrough();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotKey(Handle, 1);
            UnregisterHotKey(Handle, 2);
            base.OnHandleDestroyed(e);
        }

        public void ToggleVisible()
        {
            _cfg.OverlayVisible = !Visible;
            if (_cfg.OverlayVisible) Show(); else Hide();
            _saveCfg();
        }

        private readonly Timer _altTimer = new Timer { Interval = 40 };
        private bool _interactive = true, _force;

        /// <summary>Modo "só com ALT": cliques passam para o jogo, exceto com ALT pressionado.</summary>
        public void ApplyClickThrough()
        {
            _force = true;
            UpdateInteractive();
        }

        private void UpdateInteractive()
        {
            if (!IsHandleCreated) return;
            bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
            bool want = !_cfg.AltOnly || alt || (MouseButtons != MouseButtons.None && _interactive);
            // confere o estilo real: o WinForms reescreve o ExStyle ao mostrar a janela / mudar opacidade
            int cur = GetWindowLong(Handle, -20);
            bool isInteractive = (cur & 0x20) == 0;
            bool changed = want != _interactive;
            _interactive = want;
            if (isInteractive != want || _force)
            {
                int ex = cur | 0x80000;                                     // LAYERED
                ex = want ? ex & ~0x20 : ex | 0x20;                         // TRANSPARENT = clique passa
                SetWindowLong(Handle, -20, ex);
            }
            _force = false;
            if (changed) { if (!want) _mouse = new Point(-1, -1); Invalidate(); }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_HOTKEY = 0x312, WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21;
            if (m.Msg == WM_HOTKEY)
            {
                if ((int)m.WParam == 1) ToggleVisible();
                else { _cfg.AltOnly = !_cfg.AltOnly; ApplyClickThrough(); _saveCfg(); SettingsChanged?.Invoke(); }
                return;
            }
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)3; return; }   // MA_NOACTIVATE
            base.WndProc(ref m);
            if (m.Msg == WM_NCHITTEST && !_cfg.Locked && !_cfg.Collapsed)
            {
                var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
                if (p.X >= Width - Grip && p.Y >= Height - Grip) m.Result = (IntPtr)17;    // HTBOTTOMRIGHT
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { TogglePanel(PanelKind.Menu); return; }
            if (e.Button != MouseButtons.Left) return;
            foreach (var (r, click) in _hot)
                if (r.Contains(e.Location)) { click(); Invalidate(); return; }
            if (e.Y < HeaderH && !_cfg.Locked)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);        // arrasta pela barra de título
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _mouse = e.Location; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_panel == PanelKind.None)
            {
                if (_expanded != null) { _detailScroll = Math.Max(0, _detailScroll - Math.Sign(e.Delta) * 3); Invalidate(); }
                return;
            }
            _panelScroll = Math.Max(0, _panelScroll - Math.Sign(e.Delta) * 2);
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible && _cfg != null) Refresh2(); }   // reaparece já atualizado

        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); RememberBounds(); }
        protected override void OnMove(EventArgs e) { base.OnMove(e); if (Visible) RememberBounds(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (Visible) RememberBounds(); UpdateRegion(); Invalidate(); }

        private void RememberBounds()
        {
            _cfg.X = Left; _cfg.Y = Top;
            if (!_cfg.Collapsed) { _cfg.W = Width; _cfg.H = Height; }
        }

        /// <summary>Cantos arredondados (a janela inteira, não só o desenho).</summary>
        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            var old = Region;
            using (var p = RoundRect(new Rectangle(0, 0, Width, Height), Radius))
                Region = new Region(p);
            old?.Dispose();
        }

        // ------------------------------------------------------------------ dados

        private sealed class Row
        {
            public string Key, Name, Hero;
            public int Pot;                                    // potencial do herói (só linhas por herói: ao lado do nome do herói)
            public string Pots;                                // por jogador: todos os heróis com potencial, para a dica
            public long Total, Max;
            public double PerSec, Share, Crit, BlockRate;
            public int Hits, Deaths;
            public bool Me;
            public double Recent;                              // média dos últimos 10 s
            public KeyValuePair<long, long>[] Series;          // linha do tempo (só no modo gráfico)
            public List<DetailRow> Detail;
        }

        private sealed class DetailRow
        {
            public string Name;
            public long Total, Max;
            public double Share, Crit, BlockRate;
            public int Hits, Pot;
            public double PerSec;
            public string Hero;                                // herói do grupo (cor e ícone)
            public bool Header;                                // linha do herói, acima das skills dele
        }

        private enum Status { Idle, Live, Waiting, Ended, History }

        private sealed class Snapshot
        {
            public string Title = L.T("Aguardando combate"), Clock = "00:00", Segment = L.T("Luta toda"), Last;
            public Status Status = Status.Idle;
            public double TotalPerSec;
            public long Total;
            public int Segments;
            public bool Empty = true;
            public long TopTotal = 1;                           // escala das barras (maior total)
            public DateTime From, To;                           // intervalo do gráfico
            public List<(long from, long to)> Ranges = new List<(long, long)>();   // trechos de combate (encontros), em segundos
            public List<Row> Rows = new List<Row>();
        }

        public void Refresh2()
        {
            Snapshot s;
            lock (_combat.Sync)
            {
                var ended = _combat.Tick();                       // encerra a luta que acabou: roda mesmo com o overlay escondido
                if (ended != null) OnAutoEnd(ended);
                if (!_cfg.OverlayVisible) return;                 // overlay desligado (Ctrl+Shift+M): não monta tabela, gráfico e detalhe à toa
                s = Build(SelectedFight());
            }
            _snap = s;
            if (_cfg.Collapsed) FitCollapsed();
            Invalidate();
        }

        private Fight _hold;                     // luta encerrada sozinha: fica na tela até a próxima dar dano

        private Fight SelectedFight()
        {
            if (_fightIndex >= 0 && _fightIndex < _combat.History.Count) return _combat.History[_fightIndex];
            var cur = _combat.Current;
            if (_hold == null) return cur;
            bool next = cur != null && cur.Players.Values.Any(a => a.Damage.Total > 0);
            if (!next && _combat.History.Contains(_hold)) return _hold;
            _hold = null; _segIndex = -1; _expanded = null; _barShown.Clear();
            _toastUntil = DateTime.MinValue;
            return cur;
        }

        private Snapshot Build(Fight fight)
        {
            var s = new Snapshot();
            var last = _combat.History.FirstOrDefault();
            if (last != null) s.Last = L.F("Última: {0} · {1}", last.Title, Clock(last.Seconds));
            if (fight == null) return s;                                    // depois de Encerrar: overlay limpo

            s.Segments = fight.Segments.Count;
            if (_segIndex >= fight.Segments.Count) _segIndex = -1;
            var f = _segIndex >= 0 ? fight.Segments[_segIndex] : fight;
            s.Segment = _segIndex >= 0 ? L.F("Encontro {0} de {1}", _segIndex + 1, s.Segments) : (s.Segments > 1 ? L.F("Luta toda · {0} encontros", s.Segments) : L.T("Luta toda"));
            s.Empty = false;
            s.Title = f.Title;
            s.Status = _fightIndex >= 0 ? Status.History
                     : fight.Ended ? Status.Ended
                     : _combat.CurrentSeg != null && !_combat.CurrentSeg.Ended ? Status.Live : Status.Waiting;
            var secs = f.Seconds;
            s.Clock = Clock(secs);

            Func<Actor, Stat> sel = _cfg.Tab == "HEAL" ? (Func<Actor, Stat>)(a => a.Healing) : _cfg.Tab == "TANK" ? a => a.Taken : a => a.Damage;
            Func<Actor, Dictionary<string, Stat>> by = _cfg.Tab == "HEAL" ? (Func<Actor, Dictionary<string, Stat>>)(a => a.HealBy) : _cfg.Tab == "TANK" ? a => a.TakenFrom : a => a.DamageBy;
            Func<Actor, Dictionary<long, long>> tl = _cfg.Tab == "HEAL" ? (Func<Actor, Dictionary<long, long>>)(a => a.HealTl) : _cfg.Tab == "TANK" ? a => a.TakenTl : a => a.DamageTl;
            var until = s.Status == Status.Live ? DateTime.Now : f.End;
            s.From = f.Start; s.To = until;
            if (f.Segments.Count > 0)
                foreach (var sg in f.Segments) s.Ranges.Add((Actor.Sec(sg.Start), Actor.Sec(sg.End)));
            else s.Ranges.Add((Actor.Sec(f.Start), Actor.Sec(f.End)));
            var actors = f.Rows(_cfg.PerHero).Where(a => sel(a).Total > 0).OrderByDescending(a => sel(a).Total).ToList();
            s.Total = actors.Sum(a => sel(a).Total);
            s.TotalPerSec = s.Total / secs;
            // quem passou batendo (< 0,1% do total, como um jogador de fora com 5 de dano) não ganha linha; você sempre aparece
            actors = actors.Where(a => sel(a).Total * 1000 >= s.Total || (_combat.MyId.HasValue && a.Id == _combat.MyId.Value)).ToList();
            foreach (var a in actors)
            {
                var st = sel(a);
                var r = new Row
                {
                    Key = a.Name, Hero = a.MainHero,
                    Name = a.Name, Pot = a.Potential, Total = st.Total, Max = st.Max, PerSec = st.Total / secs,
                    Share = s.Total == 0 ? 0 : (double)st.Total / s.Total, Crit = st.CritRate, Hits = st.Hits,
                    BlockRate = st.Hits == 0 ? 0 : (double)st.Blocks / st.Hits, Deaths = a.Deaths,
                    Me = _combat.MyId.HasValue && a.Id == _combat.MyId.Value,
                    Recent = Actor.Recent(tl(a), until, 10),
                    Series = _cfg.View == "graph" ? tl(a).ToArray() : null,
                };
                // linha por jogador: o potencial fica nas linhas "jogador (herói)" da mesma luta
                var heroes = new List<Actor>();
                if (!_cfg.PerHero)
                {
                    var prefix = a.Name + " (";
                    heroes = f.HeroRows.Values.Where(h => h.Name.StartsWith(prefix, StringComparison.Ordinal)).OrderByDescending(h => sel(h).Total).ToList();
                    var list = string.Join("  ·  ", heroes.Where(h => h.Potential > 0).Select(h => h.Hero + " P" + h.Potential));
                    if (list != "") r.Pots = list;
                }
                if (a.Name == _expanded)
                    r.Detail = BuildDetail(a, heroes, by, st.Total, secs);
                s.Rows.Add(r);
            }
            s.TopTotal = Math.Max(1, s.Rows.Count > 0 ? s.Rows.Max(r => r.Total) : 1);
            SortRows(s.Rows);
            return s;
        }

        /// <summary>
        /// Detalhe de uma linha: as skills com o DPS de cada uma. Na linha por jogador, separadas por herói (uma linha do herói
        /// e embaixo as skills dele). No tanque o grupo é o herói que apanhou; o que não tem herói vai para "Geral".
        /// </summary>
        private List<DetailRow> BuildDetail(Actor a, List<Actor> heroes, Func<Actor, Dictionary<string, Stat>> by, long total, double secs)
        {
            bool tank = _cfg.Tab == "TANK";
            string geral = L.T("Geral");
            DetailRow Line(string name, string hero, Stat st) => new DetailRow
            {
                Name = name, Hero = hero, Total = st.Total, Max = st.Max, Hits = st.Hits, Crit = st.CritRate, PerSec = st.Total / secs,
                Share = total == 0 ? 0 : (double)st.Total / total, BlockRate = st.Hits == 0 ? 0 : (double)st.Blocks / st.Hits,
            };
            // (herói, nome mostrado, números)
            var skills = new List<(string hero, string name, Stat st)>();
            if (!tank)
                foreach (var kv in by(a))                      // o herói está no nome da skill: "Gowther: Skill Q"
                {
                    int cut = kv.Key.IndexOf(": ", StringComparison.Ordinal);
                    skills.Add(cut < 0 ? (geral, kv.Key, kv.Value) : (kv.Key.Substring(0, cut), kv.Key.Substring(cut + 2), kv.Value));
                }
            else if (_cfg.PerHero) skills.AddRange(by(a).Select(kv => (a.Hero, kv.Key, kv.Value)));
            else
            {
                foreach (var h in heroes) skills.AddRange(by(h).Select(kv => (h.Hero, kv.Key, kv.Value)));
                foreach (var kv in by(a))                      // sobra: golpe levado antes de o herói aparecer
                {
                    var rest = kv.Value.Clone();
                    foreach (var h in heroes)
                        if (by(h).TryGetValue(kv.Key, out var part)) { rest.Total -= part.Total; rest.Hits -= part.Hits; rest.Crits -= part.Crits; rest.Blocks -= part.Blocks; }
                    if (rest.Total > 0) skills.Add((geral, kv.Key, rest));
                }
            }

            // o inimigo principal (chefe) não precisa se repetir em toda linha; os outros continuam com o nome (a dica mostra tudo)
            if (tank && skills.Count > 0)
            {
                string Prefix(string n) { int cut = n.IndexOf(": ", StringComparison.Ordinal); return cut < 0 ? "" : n.Substring(0, cut + 2); }
                var main = skills.GroupBy(x => Prefix(x.name)).OrderByDescending(g => g.Sum(x => x.st.Total)).First().Key;
                if (main != "") skills = skills.Select(x => (x.hero, Prefix(x.name) == main ? x.name.Substring(main.Length) : x.name, x.st)).ToList();
            }

            var rows = new List<DetailRow>();
            if (_cfg.PerHero)                                  // a linha já é de um herói só
            {
                rows.AddRange(skills.OrderByDescending(x => x.st.Total).Select(x => Line(x.name, a.Hero, x.st)));
                return rows;
            }
            foreach (var g in skills.GroupBy(x => x.hero).OrderByDescending(g => g.Sum(x => x.st.Total)))
            {
                var sum = new Stat();
                foreach (var x in g)
                {
                    sum.Total += x.st.Total; sum.Hits += x.st.Hits; sum.Crits += x.st.Crits; sum.Blocks += x.st.Blocks;
                    if (x.st.Max > sum.Max) sum.Max = x.st.Max;
                }
                var head = Line(g.Key, g.Key, sum);
                head.Header = true;
                head.Pot = heroes.FirstOrDefault(h => h.Hero == g.Key)?.Potential ?? 0;
                rows.Add(head);
                rows.AddRange(g.OrderByDescending(x => x.st.Total).Select(x => Line(x.name, g.Key, x.st)));
            }
            return rows;
        }

        // ------------------------------------------------------------------ ordenação (clique no cabeçalho)

        private string _sortId;          // null = padrão (total, maior primeiro)
        private bool _sortAsc;

        private void SortRows(List<Row> rows)
        {
            if (_sortId == null) return;
            Func<Row, IComparable> key = _sortId == "name" ? (Func<Row, IComparable>)(r => r.Name) : r => SortValue(r, _sortId);
            var sorted = _sortAsc ? rows.OrderBy(key).ToList() : rows.OrderByDescending(key).ToList();
            rows.Clear(); rows.AddRange(sorted);
        }

        private static double SortValue(Row r, string id)
        {
            switch (id)
            {
                case "rate": return r.PerSec;
                case "recent": return r.Recent;
                case "pct": case "total": return r.Total;
                case "crit": return r.Crit;
                case "block": return r.BlockRate;
                case "max": return r.Max;
                case "hits": return r.Hits;
                case "deaths": return r.Deaths;
                default: return r.Total;
            }
        }

        private void ClickSort(string id)
        {
            if (_sortId == id) { if (_sortAsc) { _sortId = null; _sortAsc = false; } else _sortAsc = true; }   // desc -> asc -> padrão
            else { _sortId = id; _sortAsc = id == "name"; }
            Refresh2();
        }

        // ------------------------------------------------------------------ colunas

        /// <summary>Uma coluna da tabela. Prioridade baixa some primeiro quando o overlay é estreito.</summary>
        private sealed class Col
        {
            public string Id, Head, Tip;
            public int Width, Priority;
            public Func<Row, string> Cell;
            public Func<DetailRow, string> DetailCell;
        }

        /// <summary>Todas as colunas possíveis da aba, na ordem padrão.</summary>
        private List<Col> Catalog(string tab)
        {
            float k = _cfg.FontScale / 100f;
            int W(int w) => (int)(w * k);
            var rate = tab == "HEAL" ? "HPS" : tab == "TANK" ? "DTPS" : "DPS";
            var total = L.T(tab == "HEAL" ? "Cura" : tab == "TANK" ? "Recebido" : "Dano");
            var rateTip = L.T(tab == "HEAL" ? "HPS: cura por segundo de combate" : tab == "TANK" ? "DTPS: dano recebido por segundo de combate" : "DPS: dano por segundo de combate");
            var cols = new List<Col>
            {
                new Col { Id = "rate", Head = rate, Tip = rateTip, Width = W(64), Priority = 10, Cell = r => Fmt(r.PerSec), DetailCell = d => Fmt(d.PerSec) },
                new Col { Id = "recent", Head = "10s", Tip = L.F("{0} dos últimos 10 segundos (agora)", rate), Width = W(54), Priority = 5, Cell = r => Fmt(r.Recent), DetailCell = d => "" },
                new Col { Id = "pct", Head = "%", Tip = L.T("Parte do total da equipe (no detalhe: parte do total do jogador)"), Width = W(42), Priority = 8, Cell = r => Pct(r.Share), DetailCell = d => Pct(d.Share) },
                new Col { Id = "total", Head = total, Tip = L.F("{0} total na luta / encontro", total), Width = W(62), Priority = 6, Cell = r => Fmt(r.Total), DetailCell = d => Fmt(d.Total) },
            };
            if (tab == "TANK")
                cols.Add(new Col { Id = "block", Head = L.T("Bloq"), Tip = L.T("Golpes recebidos que foram bloqueados"), Width = W(42), Priority = 4, Cell = r => Pct(r.BlockRate), DetailCell = d => Pct(d.BlockRate) });
            else
                cols.Add(new Col { Id = "crit", Head = "Crit", Tip = L.T("Taxa de acerto crítico"), Width = W(42), Priority = 4, Cell = r => Pct(r.Crit), DetailCell = d => Pct(d.Crit) });
            cols.Add(new Col { Id = "max", Head = L.T("Máx"), Tip = L.T(tab == "HEAL" ? "Maior cura" : tab == "TANK" ? "Maior golpe recebido" : "Maior golpe"), Width = W(58), Priority = 3, Cell = r => Fmt(r.Max), DetailCell = d => Fmt(d.Max) });
            cols.Add(new Col { Id = "hits", Head = L.T("Golpes"), Tip = L.T(tab == "TANK" ? "Quantidade de golpes recebidos" : "Quantidade de golpes (golpes múltiplos contam separados)"), Width = W(48), Priority = 2, Cell = r => r.Hits.ToString(), DetailCell = d => d.Hits.ToString() });
            cols.Add(new Col { Id = "deaths", Head = L.T("Mortes"), Tip = L.T("Vezes que o HP chegou a zero"), Width = W(48), Priority = 1, Cell = r => r.Deaths.ToString(), DetailCell = d => "" });
            return cols;
        }

        private static string DefaultCols(string tab) =>
            tab == "TANK" ? "rate,pct,total,block,max,hits,deaths" : tab == "HEAL" ? "rate,pct,total,crit,max,hits" : "rate,recent,pct,total,crit,max,hits";

        /// <summary>Colunas escolhidas (e na ordem escolhida) para a aba; "rate" sempre fica.</summary>
        private List<string> ChosenIds(string tab)
        {
            var raw = tab == "HEAL" ? _cfg.ColsHEAL : tab == "TANK" ? _cfg.ColsTANK : _cfg.ColsDPS;
            if (string.IsNullOrWhiteSpace(raw)) raw = DefaultCols(tab);
            var ids = raw.Split(',').Select(x => x.Trim()).Where(x => x != "").Distinct().ToList();
            if (!ids.Contains("rate")) ids.Insert(0, "rate");
            return ids;
        }

        private void SetChosenIds(string tab, List<string> ids)
        {
            var v = string.Join(",", ids);
            if (tab == "HEAL") _cfg.ColsHEAL = v; else if (tab == "TANK") _cfg.ColsTANK = v; else _cfg.ColsDPS = v;
            _saveCfg();
        }

        private List<Col> Columns()
        {
            var cat = Catalog(_cfg.Tab);
            var cols = ChosenIds(_cfg.Tab).Select(id => cat.FirstOrDefault(c => c.Id == id)).Where(c => c != null).ToList();
            int fixedLeft = NameX(), nameMin = (int)(96 * _cfg.FontScale / 100f);
            while (cols.Count > 1 && fixedLeft + nameMin + cols.Sum(c => c.Width) + 8 > Width)
                cols.Remove(cols.Where(c => c.Id != "rate").OrderBy(c => c.Priority).First());
            return cols;
        }

        // por herói: há o selo do herói antes do nome; por jogador: só o nome
        private int NameX() => (int)((_cfg.PerHero ? 46 : 30) * _cfg.FontScale / 100f);

        /// <summary>Cor da linha: a do herói no modo por herói; no modo por jogador, neutra (você = destaque do tema).</summary>
        private Color RowColor(Row r) =>
            _cfg.PerHero ? ColorOf(r.Hero, r.Name)
            : r.Me ? _t.Accent
            : Palette[Math.Abs((r.Name ?? "").GetHashCode()) % Palette.Length];

        // ------------------------------------------------------------------ desenho

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            _hot.Clear();
            _tips.Clear();
            bool animating = false;
            var s = _snap;
            var accent = _t.Tab[_cfg.Tab];
            using (var b = new SolidBrush(_t.Body)) g.FillRectangle(b, ClientRectangle);

            int y = DrawHeader(g, s);
            if (_cfg.Collapsed) { animating = DrawCollapsed(g, s, y); DrawFrame(g, accent); Finish(animating); return; }
            y = DrawTabBar(g, s, y);
            y = DrawWarning(g, y);

            if (_panel != PanelKind.None) { DrawPanel(g, y); DrawFrame(g, accent); Finish(false); return; }

            if (!_cfg.Onboarded) { DrawOnboarding(g, y); DrawFrame(g, accent); Finish(false); return; }

            if (s.Empty)
            {
                DrawEmpty(g, s, y);
                DrawFrame(g, accent);
                Finish(false);
                return;
            }

            if (_cfg.View == "graph") { DrawGraph(g, s, y); DrawFrame(g, accent); DrawTooltip(g); Finish(false); return; }

            var cols = Columns();
            var open = s.Rows.FirstOrDefault(r => r.Detail != null);       // linha aberta: mostra só ela, com o detalhe
            if (open != null) cols.RemoveAll(c => c.Id == "recent");       // "10s" não existe por skill: o espaço vai para os nomes
            y = DrawColumnHeads(g, cols, y);
            if (s.Rows.Count == 0)
                DrawText(g, L.T("Sem dados nesta aba."), _font, _t.Dim, new Rectangle(12, y + 6, Width - 24, RowH), TextFormatFlags.Left);

            double top = s.TopTotal;
            int rank = 0;
            foreach (var r in s.Rows)
            {
                rank++;
                if (open != null && r != open) continue;
                if (y + RowH > Height - RowH) break;                         // reserva a linha de total
                animating |= DrawRow(g, cols, r, rank, top, y);
                y += RowH;
                if (r.Detail != null) y = DrawDetail(g, cols, r, y);
            }
            DrawTotal(g, cols, s);
            DrawFrame(g, accent);
            DrawTooltip(g);
            Finish(animating);
        }

        private void Finish(bool animating)
        {
            if (animating && !_anim.Enabled) _anim.Start();
            else if (!animating && _anim.Enabled) _anim.Stop();
        }

        private bool Hover(Rectangle r) => _interactive && r.Contains(_mouse);

        private int DrawHeader(Graphics g, Snapshot s)
        {
            var hr = new Rectangle(0, 0, Width, HeaderH);
            using (var b = new LinearGradientBrush(hr, _t.HeaderTop, _t.HeaderBottom, 90f)) g.FillRectangle(b, hr);
            DrawGoldRule(g, HeaderH - 2);

            // etiqueta de estado
            string chip; Color chipColor;
            switch (s.Status)
            {
                case Status.Live: chip = L.T("● AO VIVO"); chipColor = _t.Live; break;
                case Status.Waiting: chip = L.T("EM ESPERA"); chipColor = _t.Wait; break;
                case Status.Ended: chip = L.T("ENCERRADA"); chipColor = _t.HeaderDim; break;
                case Status.History: chip = L.T("HISTÓRICO"); chipColor = _t.HeaderDim; break;
                default: chip = null; chipColor = _t.HeaderDim; break;
            }
            int x = 8;
            if (chip != null)
            {
                var w = TextRenderer.MeasureText(chip, _smallBold).Width + 10;
                var r = new Rectangle(x, (HeaderH - 2 - (int)(16 * _cfg.FontScale / 100f)) / 2, w, (int)(16 * _cfg.FontScale / 100f));
                FillRound(g, r, 4, Color.FromArgb(55, chipColor), Color.FromArgb(150, chipColor));
                DrawText(g, chip, _smallBold, chipColor, r, TextFormatFlags.HorizontalCenter);
                x += w + 8;
            }

            // botões à direita: Encerrar, recolher, menu
            int bh = HeaderH - 10, by = 4;
            int bx = Width - 8 - bh;
            var menuR = new Rectangle(bx, by, bh, bh);
            HeaderButton(g, menuR, "≡", () => TogglePanel(PanelKind.Menu), _panel == PanelKind.Menu, L.T("Menu (ou botão direito)"));
            bx -= bh + 4;
            var colR = new Rectangle(bx, by, bh, bh);
            HeaderButton(g, colR, _cfg.Collapsed ? "▸" : "▾", ToggleCollapsed, false, L.T(_cfg.Collapsed ? "Expandir" : "Recolher: mostra só a sua linha"));
            if (!s.Empty)
            {
                bx -= bh + 4;
                var copyR = new Rectangle(bx, by, bh, bh);
                HeaderButton(g, copyR, "", CopyParse, false, L.T("Copiar o resultado (para colar no chat / Discord)"));
                DrawCopyIcon(g, copyR, _t.HeaderText);
            }
            if (_fightIndex < 0 && _combat.Current != null)
            {
                var label = Width < 400 ? "■" : L.T("■ Encerrar");
                var w = TextRenderer.MeasureText(label, _smallBold).Width + 14;
                bx -= w + 6;
                var endR = new Rectangle(bx, by, w, bh);
                bool hov = Hover(endR);
                FillRound(g, endR, 5, Color.FromArgb(hov ? 230 : 190, _t.Danger), Color.FromArgb(255, _t.Danger));
                DrawText(g, label, _smallBold, Color.White, endR, TextFormatFlags.HorizontalCenter);
                _hot.Add((endR, EndFight));
                _tips.Add((endR, L.T("Encerrar a luta: guarda no histórico e limpa o overlay")));
            }

            // título (serifa, dourado, como no menu do jogo) e tempo
            const int titleMin = 110;
            var right = s.Empty ? "" : $"{s.Clock}  ·  {Fmt(s.TotalPerSec)} {RateName()}";
            if (bx - x - TextRenderer.MeasureText(right, _font).Width - 12 < titleMin) right = s.Empty ? "" : s.Clock;
            if (bx - x - TextRenderer.MeasureText(right, _font).Width - 12 < titleMin) right = "";
            var rw = right == "" ? 0 : TextRenderer.MeasureText(right, _font).Width + 4;
            bx -= rw + 8;
            DrawText(g, right, _font, _t.HeaderText, new Rectangle(bx, 0, rw, HeaderH - 2), TextFormatFlags.Right);
            var title = DateTime.Now < _toastUntil ? _toast : s.Title;
            DrawText(g, title, _title, DateTime.Now < _toastUntil ? _t.Live : _t.HeaderText, new Rectangle(x, 0, Math.Max(10, bx - x - 4), HeaderH - 2), TextFormatFlags.Left);
            return HeaderH;
        }

        private void HeaderButton(Graphics g, Rectangle r, string label, Action click, bool on, string tip)
        {
            bool hov = Hover(r);
            if (hov || on) FillRound(g, r, 5, Color.FromArgb(70, 255, 255, 255), Color.Empty);
            DrawText(g, label, _bold, _t.HeaderText, r, TextFormatFlags.HorizontalCenter);
            _hot.Add((r, click));
            _tips.Add((r, tip));
        }

        /// <summary>Filete dourado com losango no centro, como os separadores do menu do jogo.</summary>
        private void DrawGoldRule(Graphics g, int y)
        {
            using (var p = new Pen(_t.GoldLine, 1)) g.DrawLine(p, 0, y, Width, y);
            using (var p = new Pen(Color.FromArgb(70, _t.GoldLine), 1)) g.DrawLine(p, 0, y + 1, Width, y + 1);
            if (_t.Name == "Clássico") return;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = 14;
            var diamond = new[] { new Point(cx, y - 3), new Point(cx + 3, y), new Point(cx, y + 3), new Point(cx - 3, y) };
            using (var b = new SolidBrush(_t.Gold)) g.FillPolygon(b, diamond);
            g.SmoothingMode = old;
        }

        private int DrawTabBar(Graphics g, Snapshot s, int y)
        {
            using (var b = new SolidBrush(_t.Body)) g.FillRectangle(b, 0, y, Width, BarH);
            int tw = (int)(54 * _cfg.FontScale / 100f), th = BarH - 7;
            for (int i = 0; i < Tabs.Length; i++)
            {
                var t = Tabs[i];
                var r = new Rectangle(6 + i * (tw + 3), y + 4, tw, th);
                bool on = t == _cfg.Tab, hov = Hover(r);
                var fill = on ? Color.FromArgb(_t.Light ? 40 : 60, _t.Tab[t]) : hov ? _t.ButtonHover : _t.Button;
                FillRound(g, r, 5, fill, on ? _t.Tab[t] : _t.CardBorder);
                DrawText(g, t, _tabFont, on ? (_t.Light ? _t.Tab[t] : Color.White) : _t.Dim, r, TextFormatFlags.HorizontalCenter);
                var tab = t;
                _hot.Add((r, () => { _cfg.Tab = tab; _saveCfg(); Refresh2(); }));
                _tips.Add((r, L.T(t == "DPS" ? "Dano causado" : t == "HEAL" ? "Cura feita" : "Dano recebido (tanque)")));
            }
            int x = 6 + 3 * (tw + 3) + 4;
            // alternar tabela / gráfico
            if (!s.Empty)
            {
                var vr = new Rectangle(x, y + 4, th + 4, th);
                bool graph = _cfg.View == "graph";
                FillRound(g, vr, 5, graph ? _t.Selected : Hover(vr) ? _t.ButtonHover : _t.Button, _t.CardBorder);
                if (graph) DrawTableIcon(g, vr, _t.ButtonText); else DrawGraphIcon(g, vr, _t.ButtonText);
                _hot.Add((vr, () => { _cfg.View = graph ? "table" : "graph"; _saveCfg(); Refresh2(); }));
                _tips.Add((vr, L.T(graph ? "Voltar para a tabela" : "Gráfico da luta (por segundo)")));
                x += vr.Width + 6;
            }
            // seletor de luta / encontro (abre o painel)
            if (!s.Empty || _combat.History.Count > 0)
            {
                var segText = (s.Empty ? L.T("Lutas anteriores") : s.Segment) + (_panel == PanelKind.Picker ? "  ▴" : "  ▾");
                var sw = TextRenderer.MeasureText(segText, _small).Width + 14;
                var segR = new Rectangle(x, y + 4, sw, th);
                bool on = _panel == PanelKind.Picker;
                FillRound(g, segR, 5, on ? _t.Selected : Hover(segR) ? _t.ButtonHover : _t.Button, _t.CardBorder);
                DrawText(g, segText, _small, _t.ButtonText, segR, TextFormatFlags.HorizontalCenter);
                _hot.Add((segR, () => TogglePanel(PanelKind.Picker)));
                _tips.Add((segR, L.T("Escolher a luta e o encontro")));
                x += sw + 6;
            }
            var modeText = L.T(_cfg.PerHero ? "por herói" : "por jogador");
            var mw = TextRenderer.MeasureText(modeText, _small).Width + 8;
            if (x + mw < Width - 4)
            {
                var modeR = new Rectangle(x, y + 4, mw, th);
                DrawText(g, modeText, _small, Hover(modeR) ? _t.Accent : _t.Dim, modeR, TextFormatFlags.Left);
                _hot.Add((modeR, TogglePerHero));
                _tips.Add((modeR, L.T("Trocar: uma linha por jogador ou por herói")));
            }
            return y + BarH;
        }

        private int DrawColumnHeads(Graphics g, List<Col> cols, int y)
        {
            using (var b = new SolidBrush(_t.ColHead)) g.FillRectangle(b, 0, y, Width, ColH);
            using (var p = new Pen(_t.CardBorder)) g.DrawLine(p, 0, y + ColH - 1, Width, y + ColH - 1);
            DrawText(g, "#", _smallBold, _t.ColHeadText, new Rectangle(2, y, 22, ColH), TextFormatFlags.HorizontalCenter);
            var nameR = new Rectangle(NameX(), y, 120, ColH);
            DrawText(g, L.T("NOME") + Arrow("name"), _smallBold, Hover(nameR) ? _t.Accent : _t.ColHeadText, nameR, TextFormatFlags.Left);
            _hot.Add((nameR, () => ClickSort("name")));
            _tips.Add((nameR, L.T("Clique para ordenar por nome")));
            int x = Width - 8;
            foreach (var c in Enumerable.Reverse(cols))
            {
                x -= c.Width;
                var r = new Rectangle(x, y, c.Width, ColH);
                DrawText(g, Arrow(c.Id) + c.Head.ToUpperInvariant(), _smallBold, Hover(r) || _sortId == c.Id ? _t.Accent : _t.ColHeadText, r, TextFormatFlags.Right);
                var id = c.Id;
                _hot.Add((r, () => ClickSort(id)));
                _tips.Add((r, c.Tip + "  ·  " + L.T("clique para ordenar")));
            }
            return y + ColH;
        }

        /// <summary>Desenha uma linha; devolve true se a barra ainda está animando.</summary>
        private bool DrawRow(Graphics g, List<Col> cols, Row r, int rank, double top, int y)
        {
            var col = RowColor(r);
            var rr = new Rectangle(0, y, Width, RowH - 1);
            if (rank % 2 == 0) using (var b = new SolidBrush(Color.FromArgb(_t.Light ? 120 : 40, _t.Card))) g.FillRectangle(b, rr);

            // barra animada (desliza até o valor novo)
            double target = r.Total / Math.Max(1.0, top);
            _barShown.TryGetValue(r.Key, out var shown);
            shown += (target - shown) * 0.3;
            bool animating = Math.Abs(target - shown) > 0.002;
            if (!animating) shown = target;
            _barShown[r.Key] = shown;
            int bw = (int)(Width * shown);
            if (bw > 0)
                using (var b = new LinearGradientBrush(new Rectangle(0, y, Math.Max(bw, 2), RowH), Color.FromArgb(_t.BarAlphaStart, col), Color.FromArgb(_t.BarAlphaEnd, col), 0f))
                    g.FillRectangle(b, 0, y, bw, RowH - 1);
            if (r.Me)
            {
                using (var b = new SolidBrush(_t.RowSelf)) g.FillRectangle(b, rr);
                using (var b = new SolidBrush(_t.Gold)) g.FillRectangle(b, 0, y, 3, RowH - 1);
            }
            if (Hover(rr)) using (var b = new SolidBrush(_t.RowHover)) g.FillRectangle(b, rr);

            var text = _t.BarText;
            DrawText(g, rank.ToString(), _bold, text, new Rectangle(4, y, 20, RowH), TextFormatFlags.HorizontalCenter);
            if (_cfg.PerHero)
            {
                int isz = RowH - 4;
                DrawHeroIcon(g, r.Hero, col, new Rectangle(NameX() - isz - 4, y + 2, isz, isz));
            }

            int x = Width - 8;
            foreach (var c in Enumerable.Reverse(cols))
            {
                x -= c.Width;
                DrawText(g, c.Cell(r), c == cols[0] ? _num : _font, text, new Rectangle(x, y, c.Width, RowH), TextFormatFlags.Right);
            }
            var nameFont = r.Me ? _nameBold : _name;
            var nameR = new Rectangle(NameX(), y, Math.Max(20, x - NameX() - 4), RowH);
            if (r.Pot > 0)
            {
                // o "P7" vai num espaço próprio, logo depois do nome: nome comprido é cortado, o potencial não
                var pot = "P" + r.Pot;
                int pw = TextRenderer.MeasureText(pot, _bold).Width;
                nameR.Width = Math.Max(20, Math.Min(nameR.Width - pw, TextRenderer.MeasureText(r.Name, nameFont).Width));
                DrawText(g, pot, _bold, text, new Rectangle(nameR.Right, y, pw, RowH), TextFormatFlags.Left);
            }
            if (_cfg.HideNames && !r.Me) DrawBlurred(g, r.Name, nameFont, text, nameR);
            else DrawText(g, r.Name, nameFont, text, nameR, TextFormatFlags.Left);
            var key = r.Key;
            _hot.Add((rr, () => { _expanded = _expanded == key ? null : key; Refresh2(); }));
            var hint = L.T(r.Detail == null ? "Clique para ver o detalhe por skill" : "Clique para fechar o detalhe");
            _tips.Add((new Rectangle(0, y, NameX() + 140, RowH), r.Pots == null ? hint : r.Pots + "  —  " + hint));
            return animating;
        }

        private int DrawDetail(Graphics g, List<Col> cols, Row r, int y)
        {
            var rowColor = RowColor(r);
            long dtop = Math.Max(1, r.Detail.Where(d => !d.Header).Select(d => d.Total).DefaultIfEmpty(1).Max());
            int bottom = Height - RowH;
            if (y + DetailH <= bottom)
            {
                using (var b = new SolidBrush(_t.Card)) g.FillRectangle(b, 0, y, Width, DetailH);
                var head = _cfg.Tab == "TANK" ? L.T("GOLPE RECEBIDO") : _cfg.PerHero ? "SKILL" : L.T("HERÓI / SKILL");
                DrawText(g, head, _smallBold, _t.ColHeadText, new Rectangle(NameX(), y, 160, DetailH), TextFormatFlags.Left);
                int hx = Width - 8;
                foreach (var c in Enumerable.Reverse(cols))
                {
                    hx -= c.Width;
                    DrawText(g, c.Head.ToUpperInvariant(), _smallBold, _t.ColHeadText, new Rectangle(hx, y, c.Width, DetailH), TextFormatFlags.Right);
                }
                y += DetailH;
            }

            // rolagem (roda do mouse ou a linha de baixo), quando não cabe tudo
            if (_scrollFor != r.Key + _cfg.Tab) { _scrollFor = r.Key + _cfg.Tab; _detailScroll = 0; }
            int fit = Math.Max(0, (bottom - y) / DetailH);
            bool more = r.Detail.Count > fit;
            if (more) fit = Math.Max(1, fit - 1);
            _detailScroll = Math.Max(0, Math.Min(_detailScroll, r.Detail.Count - fit));

            int top = y;
            foreach (var d in r.Detail.Skip(_detailScroll).Take(fit))
            {
                if (y + DetailH > bottom) break;
                var col = _cfg.PerHero ? rowColor : ColorOf(d.Hero, d.Hero);
                var line = new Rectangle(0, y, Width, DetailH);
                using (var b = new SolidBrush(d.Header ? _t.ColHead : _t.Card)) g.FillRectangle(b, line);
                int x = Width - 8;
                foreach (var c in Enumerable.Reverse(cols))
                {
                    x -= c.Width;
                    if (!d.Header)
                    {
                        // a barra fica atrás dos números: desenhada antes do texto, na primeira volta
                        if (c == cols[cols.Count - 1])
                            using (var b = new SolidBrush(Color.FromArgb(_t.Light ? 55 : 70, col)))
                                g.FillRectangle(b, NameX(), y + 2, (int)((Width - NameX()) * (d.Total / (double)dtop)), DetailH - 4);
                    }
                    DrawText(g, c.DetailCell(d), d.Header ? _smallBold : _small, _t.Text, new Rectangle(x, y, c.Width, DetailH), TextFormatFlags.Right);
                }
                int dx = NameX() + (d.Header || _cfg.PerHero ? 4 : DetailH + 4);
                if (d.Header)
                {
                    using (var b = new SolidBrush(col)) g.FillRectangle(b, 0, y, 3, DetailH);
                    DrawHeroIcon(g, d.Hero, col, new Rectangle(NameX() - 2, y + 1, DetailH - 2, DetailH - 2));
                    dx = NameX() + DetailH + 2;
                }
                var nameFont = d.Header ? _nameBold : _nameSmall;
                var nameR = new Rectangle(dx, y, Math.Max(20, x - dx - 4), DetailH);
                if (d.Header && d.Pot > 0)                  // "P7" logo depois do herói, em espaço próprio: o corte do nome não o come
                {
                    var pot = "P" + d.Pot;
                    int pw = TextRenderer.MeasureText(pot, _smallBold).Width;
                    nameR.Width = Math.Max(20, Math.Min(nameR.Width - pw, TextRenderer.MeasureText(d.Name, nameFont).Width));
                    DrawText(g, pot, _smallBold, _t.Text, new Rectangle(nameR.Right, y, pw, DetailH), TextFormatFlags.Left);
                }
                DrawText(g, d.Name, nameFont, _t.Text, nameR, TextFormatFlags.Left);
                _tips.Add((new Rectangle(0, y, Math.Max(0, x), DetailH), (d.Header || _cfg.Tab == "TANK" ? "" : d.Hero + ": ") + d.Name + (d.Header && d.Pot > 0 ? "  P" + d.Pot : "") + "  ·  " + Fmt(d.Total) + "  ·  " + d.Hits + " " + L.T("Golpes").ToLowerInvariant()));
                y += DetailH;
            }
            if (more && y + DetailH <= bottom)
            {
                int below = r.Detail.Count - _detailScroll - fit;
                var bar = new Rectangle(0, y, Width, DetailH);
                using (var b = new SolidBrush(Hover(bar) ? _t.ButtonHover : _t.Button)) g.FillRectangle(b, bar);
                DrawText(g, L.F("▲ {0}    ▼ {1}  ·  role o mouse ou clique", _detailScroll, below), _small, _t.ButtonText, bar, TextFormatFlags.HorizontalCenter);
                int page = fit;
                _hot.Add((new Rectangle(0, y, Width / 2, DetailH), () => _detailScroll = Math.Max(0, _detailScroll - page)));
                _hot.Add((new Rectangle(Width / 2, y, Width / 2, DetailH), () => _detailScroll += page));
                y += DetailH;
            }
            using (var p = new Pen(rowColor, 2)) g.DrawLine(p, 4, top + 1, 4, y - 1);   // guia do detalhe
            return y + 2;
        }

        private void DrawTotal(Graphics g, List<Col> cols, Snapshot s)
        {
            int y = Height - RowH;
            using (var b = new SolidBrush(_t.Total)) g.FillRectangle(b, 0, y, Width, RowH);
            using (var p = new Pen(_t.GoldLine)) g.DrawLine(p, 0, y, Width, y);
            var unit = L.T(_cfg.PerHero ? (s.Rows.Count == 1 ? "herói" : "heróis") : (s.Rows.Count == 1 ? "jogador" : "jogadores"));
            DrawText(g, $"TOTAL  ·  {s.Rows.Count} {unit}", _smallBold, _t.TotalText, new Rectangle(10, y, 180, RowH), TextFormatFlags.Left);
            int x = Width - 8;
            foreach (var c in Enumerable.Reverse(cols))
            {
                x -= c.Width;
                string v = c == cols[0] ? Fmt(s.TotalPerSec) : c.Head == "%" ? (s.Rows.Count > 0 ? "100%" : "")
                         : c.Head == L.T("Dano") || c.Head == L.T("Cura") || c.Head == L.T("Recebido") ? Fmt(s.Total)
                         : c.Head == L.T("Golpes") ? s.Rows.Sum(r => r.Hits).ToString()
                         : c.Head == L.T("Mortes") ? s.Rows.Sum(r => r.Deaths).ToString() : "";
                DrawText(g, v, c == cols[0] ? _num : _small, _t.TotalText, new Rectangle(x, y, c.Width, RowH), TextFormatFlags.Right);
            }
        }

        private void DrawEmpty(Graphics g, Snapshot s, int y)
        {
            var card = new Rectangle(10, y + 10, Width - 20, Math.Min(Height - y - 20, (int)(66 * _cfg.FontScale / 100f)));
            if (card.Height < 30) return;
            FillRound(g, card, 6, _t.Card, _t.CardBorder);
            DrawText(g, L.T("Pronto para a próxima luta"), _title, _t.Light ? _t.Text : _t.HeaderText, new Rectangle(card.X + 12, card.Y + 6, card.Width - 24, card.Height / 2), TextFormatFlags.Left);
            var sub = s.Last != null ? s.Last + L.T("  ·  ALT + clique em \"Lutas anteriores\"") : L.T("Ataque algo para começar. Segure ALT para clicar no overlay.");
            DrawText(g, sub, _small, _t.Dim, new Rectangle(card.X + 12, card.Y + card.Height / 2, card.Width - 24, card.Height / 2 - 6), TextFormatFlags.Left);
        }

        /// <summary>Modo recolhido: só o cabeçalho e a sua linha.</summary>
        private bool DrawCollapsed(Graphics g, Snapshot s, int y)
        {
            var me = s.Rows.FirstOrDefault(r => r.Me) ?? s.Rows.FirstOrDefault();
            if (me == null)
            {
                DrawText(g, L.T(s.Empty ? "Pronto para a próxima luta." : L.T("Sem dados nesta aba.")), _font, _t.Dim, new Rectangle(12, y, Width - 24, RowH), TextFormatFlags.Left);
                return false;
            }
            int rank = s.Rows.IndexOf(me) + 1;
            return DrawRow(g, Columns(), me, rank, s.TopTotal, y);
        }

        private void DrawFrame(Graphics g, Color accent)
        {
            if (!_cfg.Locked && !_cfg.Collapsed && _panel == PanelKind.None)
                using (var p = new Pen(Color.FromArgb(110, _t.Dim)))
                    for (int i = 4; i <= Grip; i += 4) g.DrawLine(p, Width - i, Height - 2, Width - 2, Height - i);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), Radius))
            {
                if (_cfg.AltOnly && _interactive)          // ALT pressionado: mostra que dá para clicar
                    using (var p = new Pen(accent, 2)) g.DrawPath(p, path);
                else
                    using (var p = new Pen(_t.Border, _t.BorderWidth)) g.DrawPath(p, path);
            }
            g.SmoothingMode = old;
        }

        /// <summary>Dica do item sob o mouse (só com ALT, porque sem ALT o mouse passa para o jogo).</summary>
        private void DrawTooltip(Graphics g)
        {
            if (!_interactive || _mouse.X < 0) return;
            var tip = _tips.LastOrDefault(t => t.r.Contains(_mouse)).tip;
            if (string.IsNullOrEmpty(tip)) return;
            var sz = TextRenderer.MeasureText(tip, _small);
            var r = new Rectangle(_mouse.X + 12, _mouse.Y + 16, sz.Width + 12, sz.Height + 6);
            if (r.Right > Width - 4) r.X = Math.Max(4, Width - 4 - r.Width);
            if (r.Bottom > Height - 4) r.Y = Math.Max(4, _mouse.Y - r.Height - 6);
            FillRound(g, r, 4, _t.Light ? Color.FromArgb(250, 43, 49, 80) : Color.FromArgb(245, 12, 14, 22), _t.GoldLine);
            DrawText(g, tip, _small, Color.White, r, TextFormatFlags.HorizontalCenter);
        }

        // ------------------------------------------------------------------ desenho: utilidades

        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            if (r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void FillRound(Graphics g, Rectangle r, int radius, Color fill, Color border)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = RoundRect(r, radius))
            {
                if (fill != Color.Empty && fill.A > 0) using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (border != Color.Empty && border.A > 0) using (var p = new Pen(border)) g.DrawPath(p, path);
            }
            g.SmoothingMode = old;
        }

        private Color ColorOf(string hero, string name) =>
            hero != null && HeroColor.TryGetValue(hero.Split(' ')[0], out var hc) ? hc
            : Palette[Math.Abs((hero ?? name ?? "").GetHashCode()) % Palette.Length];

        private static string Initials(string hero) =>
            string.IsNullOrEmpty(hero) ? "?" : hero.Length >= 2 ? hero.Substring(0, 2) : hero;

        private string RateName() => _cfg.Tab == "HEAL" ? "HPS" : _cfg.Tab == "TANK" ? "DTPS" : "DPS";

        private static void DrawText(Graphics g, string t, Font f, Color c, Rectangle r, TextFormatFlags flags) =>
            TextRenderer.DrawText(g, t, f, r, c, flags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        private static string Clock(double secs) => TimeSpan.FromSeconds(secs).ToString(secs >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");

        private static string Pct(double v) => (v * 100).ToString(v >= 0.995 ? "0" : "0.#") + "%";

        public static string Fmt(double v)
        {
            var a = Math.Abs(v);
            if (a >= 1e9) return (v / 1e9).ToString("0.00") + "B";
            if (a >= 1e6) return (v / 1e6).ToString("0.00") + "M";
            if (a >= 1e4) return (v / 1e3).ToString("0.0") + "K";
            return v.ToString("N0");
        }

        // ------------------------------------------------------------------ ações

        /// <summary>O combate acabou sozinho: guarda no histórico, deixa o resultado na tela e avisa.</summary>
        private void OnAutoEnd(Fight f)
        {
            bool saved = _combat.History.Count > 0 && _combat.History[0] == f;
            if (_fightIndex >= 0) { if (saved) _fightIndex++; }   // olhando o histórico: continua na mesma luta
            if (!saved) return;                                   // só levou golpe: sem aviso, não troca o que está na tela
            _hold = f;
            Toast(L.T("✓ Combate encerrado"), 6);
        }

        public void EndFight()
        {
            lock (_combat.Sync) _combat.EndFight();
            _hold = null;
            _fightIndex = -1; _segIndex = -1; _expanded = null;
            _barShown.Clear();
            Refresh2();
        }

        private void ToggleCollapsed()
        {
            _cfg.Collapsed = !_cfg.Collapsed;
            if (_cfg.Collapsed) { _panel = PanelKind.None; FitCollapsed(); }
            else Size = new Size(_cfg.W, _cfg.H);
            _saveCfg();
            Invalidate();
        }

        private void FitCollapsed()
        {
            var h = HeaderH + RowH + 2;
            if (Height != h) Height = h;
        }

        private void TogglePerHero()
        {
            _cfg.PerHero = !_cfg.PerHero;
            lock (_combat.Sync) _combat.PerHero = _cfg.PerHero;
            _expanded = null;
            _barShown.Clear();
            _saveCfg();
            SettingsChanged?.Invoke();
            Refresh2();
        }

        public void SetOpacity(double v)
        {
            _cfg.Opacity = v;
            Opacity = Math.Min(v, 0.99);
            _saveCfg();
        }

        public void SetTheme(string name)
        {
            _cfg.Theme = name;
            ApplyTheme();
            _saveCfg();
            SettingsChanged?.Invoke();
        }

        public void SetLanguage(string lang)
        {
            _cfg.Language = lang;
            L.Language = lang;
            _saveCfg();
            SettingsChanged?.Invoke();
            Refresh2();
        }

        public void SetFontScale(int pct)
        {
            _cfg.FontScale = pct;
            ApplyTheme();
            _saveCfg();
            SettingsChanged?.Invoke();
        }

        // ------------------------------------------------------------------ painéis (menus internos)
        // Menus suspensos do Windows fecham sozinhos no clique quando o app ativo é o jogo
        // (o overlay nunca rouba o foco), então todo menu é desenhado dentro do overlay.

        private enum PanelKind { None, Picker, Menu, Rename, Columns }
        private PanelKind _panel;
        private int _panelScroll;

        private void TogglePanel(PanelKind p)
        {
            _panel = _panel == p ? PanelKind.None : p;
            _panelScroll = 0;
            if (_panel != PanelKind.None && _cfg.Collapsed) ToggleCollapsed();   // painel precisa de espaço
            Invalidate();
        }

        /// <summary>Para testes: abre um painel ("picker", "menu").</summary>
        public void OpenPanel(string name) { _panel = name == "picker" ? PanelKind.Picker : name == "menu" ? PanelKind.Menu : name == "columns" ? PanelKind.Columns : PanelKind.None; Refresh2(); }

        private sealed class PanelItem
        {
            public string Text, Right;
            public bool Header, Checked, Toggle, Selected, Disabled;
            public int Indent;
            public Action Click;
            public List<(string label, Action act)> Actions;   // botões pequenos à direita (▲ ▼ nas colunas)
            public string[] Choices;          // opções em "pílulas" (tema, tamanho do texto, opacidade)
            public int Chosen;
            public Action<int> Choose;
        }

        private List<PanelItem> PanelItems()
        {
            var items = new List<PanelItem>();
            void Close() { _panel = PanelKind.None; Refresh2(); }
            lock (_combat.Sync)
            {
                if (_panel == PanelKind.Picker)
                {
                    void AddFight(Fight f, int fightIdx, string label)
                    {
                        bool selFight = _fightIndex == fightIdx;
                        items.Add(new PanelItem
                        {
                            Text = label, Right = $"{Clock(f.Seconds)} · {f.Segments.Count} enc.", Selected = selFight && _segIndex < 0,
                            Click = () => { _fightIndex = fightIdx; _segIndex = -1; _barShown.Clear(); Close(); },
                        });
                        if (!selFight && fightIdx >= 0) return;                 // encontros só da luta escolhida (e da atual)
                        for (int i = f.Segments.Count - 1; i >= 0; i--)
                        {
                            var seg = f.Segments[i];
                            int si = i;
                            items.Add(new PanelItem
                            {
                                Indent = 1, Text = L.F("Encontro {0}  ·  {1}  ·  {2}", i + 1, seg.Start.ToString("HH:mm:ss"), seg.Title) + (seg.Ended ? "" : L.T("  ● ao vivo")),
                                Right = Clock(seg.Seconds), Selected = selFight && _segIndex == si,
                                Click = () => { _fightIndex = fightIdx; _segIndex = si; _barShown.Clear(); Close(); },
                            });
                        }
                    }
                    items.Add(new PanelItem { Header = true, Text = L.T("LUTA ATUAL") });
                    if (_combat.Current != null) AddFight(_combat.Current, -1, L.F("Luta toda  ·  {0}", _combat.Current.Title));
                    else items.Add(new PanelItem { Text = L.T("Nenhuma luta aberta"), Disabled = true });
                    items.Add(new PanelItem { Header = true, Text = L.F("LUTAS ANTERIORES ({0})", _combat.History.Count) });
                    for (int i = 0; i < _combat.History.Count; i++)
                    {
                        var f = _combat.History[i];
                        AddFight(f, i, $"{f.Start:HH:mm:ss}  ·  {f.Title}");
                    }
                    if (_combat.History.Count == 0) items.Add(new PanelItem { Text = L.T("Nenhuma ainda"), Disabled = true });
                }
                else if (_panel == PanelKind.Menu)
                {
                    items.Add(new PanelItem { Header = true, Text = L.T("APARÊNCIA") });
                    items.Add(new PanelItem { Text = L.T("Idioma"), Choices = L.Languages, Chosen = Math.Max(0, Array.IndexOf(L.Languages, L.Language)), Choose = i => SetLanguage(L.Languages[i]) });
                    items.Add(new PanelItem { Text = L.T("Tema"), Choices = Theme.Names.Select(L.T).ToArray(), Chosen = Array.IndexOf(Theme.Names, _t.Name), Choose = i => SetTheme(Theme.Names[i]) });
                    var sizes = new[] { 90, 100, 115, 130 };
                    items.Add(new PanelItem { Text = L.T("Texto"), Choices = new[] { "P", "M", "G", "GG" }.Select(L.T).ToArray(), Chosen = Math.Max(0, Array.IndexOf(sizes, _cfg.FontScale)), Choose = i => SetFontScale(sizes[i]) });
                    var ops = new[] { 1.0, 0.9, 0.8, 0.7, 0.6 };
                    items.Add(new PanelItem { Text = L.T("Opacidade"), Choices = ops.Select(v => $"{v * 100:0}%").ToArray(), Chosen = Array.FindIndex(ops, v => Math.Abs(v - _cfg.Opacity) < 0.01), Choose = i => { SetOpacity(ops[i]); SettingsChanged?.Invoke(); } });
                    items.Add(new PanelItem { Header = true, Text = L.T("LUTA") });
                    items.Add(new PanelItem { Text = L.T("Copiar resultado"), Disabled = SelectedFight() == null, Click = () => { _panel = PanelKind.None; CopyParse(); } });
                    items.Add(new PanelItem { Text = L.T("■ Encerrar luta"), Disabled = _combat.Current == null, Click = () => { _panel = PanelKind.None; EndFight(); } });
                    items.Add(new PanelItem { Text = L.T("Lutas e encontros…"), Click = () => { _panel = PanelKind.Picker; _panelScroll = 0; Invalidate(); } });
                    items.Add(new PanelItem { Text = L.T("Renomear inimigo…"), Disabled = SelectedFight() == null, Click = () => { _panel = PanelKind.Rename; _panelScroll = 0; Invalidate(); } });
                    items.Add(new PanelItem { Header = true, Text = L.T("EXIBIÇÃO") });
                    items.Add(new PanelItem { Text = L.T("Uma linha por herói"), Toggle = true, Checked = _cfg.PerHero, Click = TogglePerHero });
                    items.Add(new PanelItem { Text = L.T("Recolher (só minha linha)"), Toggle = true, Checked = _cfg.Collapsed, Click = ToggleCollapsed });
                    items.Add(new PanelItem { Text = L.T("Esconder nomes dos outros jogadores"), Toggle = true, Checked = _cfg.HideNames, Click = () => { _cfg.HideNames = !_cfg.HideNames; _saveCfg(); } });
                    items.Add(new PanelItem { Text = L.T("Gráfico em vez da tabela"), Toggle = true, Checked = _cfg.View == "graph", Click = () => { _cfg.View = _cfg.View == "graph" ? "table" : "graph"; _saveCfg(); Refresh2(); } });
                    items.Add(new PanelItem { Text = L.F("Colunas da aba {0}…", _cfg.Tab), Click = () => { _panel = PanelKind.Columns; _panelScroll = 0; Invalidate(); } });
                    items.Add(new PanelItem { Text = L.T("Pasta de ícones dos heróis…"), Right = L.F("{0} ícones", Icons.Count), Click = () => { _panel = PanelKind.None; Icons.OpenFolder(); } });
                    items.Add(new PanelItem { Text = L.T("Mostrar as dicas de novo"), Click = () => { _cfg.Onboarded = false; _panel = PanelKind.None; _saveCfg(); Invalidate(); } });
                    items.Add(new PanelItem { Header = true, Text = L.T("JANELA") });
                    items.Add(new PanelItem { Text = L.T("Travar posição e tamanho"), Toggle = true, Checked = _cfg.Locked, Click = () => { _cfg.Locked = !_cfg.Locked; _saveCfg(); SettingsChanged?.Invoke(); } });
                    items.Add(new PanelItem { Text = L.T("Clicável só segurando ALT"), Right = "Ctrl+Shift+L", Toggle = true, Checked = _cfg.AltOnly, Click = () => { _cfg.AltOnly = !_cfg.AltOnly; ApplyClickThrough(); _saveCfg(); SettingsChanged?.Invoke(); } });
                    items.Add(new PanelItem { Text = L.T("Esconder overlay"), Right = "Ctrl+Shift+M", Click = () => { _panel = PanelKind.None; ToggleVisible(); } });
                }
                else if (_panel == PanelKind.Columns)
                {
                    var tab = _cfg.Tab;
                    var chosen = ChosenIds(tab);
                    var cat = Catalog(tab);
                    items.Add(new PanelItem { Header = true, Text = L.F("COLUNAS DA ABA {0} (liga/desliga e ordem)", tab) });
                    // escolhidas na ordem atual, depois as desligadas
                    foreach (var c in chosen.Select(id => cat.FirstOrDefault(x => x.Id == id)).Where(x => x != null).Concat(cat.Where(x => !chosen.Contains(x.Id))))
                    {
                        var id = c.Id;
                        bool on = chosen.Contains(id);
                        var it = new PanelItem
                        {
                            Text = c.Head + "  —  " + c.Tip, Toggle = true, Checked = on,
                            Click = id == "rate" ? (Action)(() => { }) : () =>
                            {
                                var ids = ChosenIds(tab);
                                if (ids.Contains(id)) ids.Remove(id); else ids.Add(id);
                                SetChosenIds(tab, ids);
                            },
                        };
                        if (on)
                            it.Actions = new List<(string, Action)>
                            {
                                ("▲", () => { var ids = ChosenIds(tab); int i = ids.IndexOf(id); if (i > 0) { ids.RemoveAt(i); ids.Insert(i - 1, id); SetChosenIds(tab, ids); } }),
                                ("▼", () => { var ids = ChosenIds(tab); int i = ids.IndexOf(id); if (i >= 0 && i < ids.Count - 1) { ids.RemoveAt(i); ids.Insert(i + 1, id); SetChosenIds(tab, ids); } }),
                            };
                        items.Add(it);
                    }
                    items.Add(new PanelItem { Text = L.T("Restaurar colunas padrão"), Click = () => { SetChosenIds(tab, DefaultCols(tab).Split(',').ToList()); } });
                }
                else if (_panel == PanelKind.Rename)
                {
                    items.Add(new PanelItem { Header = true, Text = L.T("ESCOLHA O INIMIGO (abre uma caixa de texto)") });
                    var f = SelectedFight();
                    if (f != null)
                        foreach (var en in f.Enemies.Values.Where(x => x.DamageTaken > 0).OrderByDescending(x => x.DamageTaken).Take(30))
                        {
                            var code = _combat.SpawnCode(en.Id);
                            var shown = en.Name;
                            items.Add(new PanelItem { Text = shown, Right = code ?? "", Click = () => { _panel = PanelKind.None; Rename(code ?? shown, shown); } });
                        }
                }
            }
            return items;
        }

        private void DrawPanel(Graphics g, int y)
        {
            using (var b = new SolidBrush(_t.Body)) g.FillRectangle(b, 0, y, Width, Height - y);
            var title = L.T(_panel == PanelKind.Picker ? "Lutas e encontros" : _panel == PanelKind.Rename ? "Renomear inimigo" : _panel == PanelKind.Columns ? "Colunas" : "Menu");
            DrawText(g, title, _title, _t.Light ? _t.Text : _t.HeaderText, new Rectangle(10, y, Width - 100, ItemH + 4), TextFormatFlags.Left);
            var closeR = new Rectangle(Width - 82, y + 3, 72, ItemH - 2);
            FillRound(g, closeR, 5, Hover(closeR) ? _t.ButtonHover : _t.Button, _t.CardBorder);
            DrawText(g, L.T("✕ fechar"), _small, _t.ButtonText, closeR, TextFormatFlags.HorizontalCenter);
            _hot.Add((closeR, () => { _panel = PanelKind.None; Invalidate(); }));
            y += ItemH + 6;

            var items = PanelItems();
            int fit = Math.Max(1, (Height - y - 4) / ItemH);
            bool more = items.Count > fit;
            if (more) fit = Math.Max(1, fit - 1);                                // reserva uma linha para ▲ / ▼
            _panelScroll = Math.Min(_panelScroll, Math.Max(0, items.Count - fit));
            foreach (var it in items.Skip(_panelScroll).Take(fit))
            {
                var r = new Rectangle(4, y, Width - 8, ItemH - 1);
                if (it.Header)
                {
                    DrawText(g, it.Text, _smallBold, _t.ColHeadText, new Rectangle(10, y + 3, Width - 20, ItemH - 3), TextFormatFlags.Left);
                    using (var p = new Pen(Color.FromArgb(90, _t.GoldLine))) g.DrawLine(p, 10, y + ItemH - 1, Width - 10, y + ItemH - 1);
                    y += ItemH;
                    continue;
                }
                int x = 14 + it.Indent * 16;
                var color = it.Disabled ? Color.FromArgb(120, _t.Dim) : _t.Text;
                if (it.Choices != null)
                {
                    DrawText(g, it.Text, _name, color, new Rectangle(x, y, 80, ItemH), TextFormatFlags.Left);
                    int px = x + 78;
                    for (int i = 0; i < it.Choices.Length; i++)
                    {
                        var w = TextRenderer.MeasureText(it.Choices[i], _small).Width + 14;
                        var pr = new Rectangle(px, y + 2, w, ItemH - 5);
                        bool on = i == it.Chosen;
                        FillRound(g, pr, 8, on ? _t.Accent : Hover(pr) ? _t.ButtonHover : _t.Button, on ? _t.Accent : _t.CardBorder);
                        DrawText(g, it.Choices[i], _small, on ? Color.White : _t.ButtonText, pr, TextFormatFlags.HorizontalCenter);
                        int idx = i;
                        var choose = it.Choose;
                        _hot.Add((pr, () => choose(idx)));
                        px += w + 4;
                    }
                    y += ItemH;
                    continue;
                }
                if (it.Selected) FillRound(g, r, 5, _t.Selected, Color.Empty);
                else if (it.Click != null && !it.Disabled && Hover(r)) FillRound(g, r, 5, _t.RowHover, Color.Empty);
                if (it.Click != null && !it.Disabled)
                {
                    if (it.Toggle)
                    {
                        // interruptor (como nos overlays modernos)
                        int sw = (int)(ItemH * 1.5), sh = ItemH - 8;
                        var track = new Rectangle(x, y + 4, sw, sh);
                        FillRound(g, track, sh / 2, it.Checked ? _t.Accent : _t.Button, it.Checked ? _t.Accent : _t.CardBorder);
                        int kx = it.Checked ? track.Right - sh + 1 : track.X + 1;
                        FillRound(g, new Rectangle(kx, track.Y + 1, sh - 2, sh - 2), (sh - 2) / 2, Color.White, Color.Empty);
                        x += sw + 8;
                    }
                    _hot.Add((r, it.Click));
                }
                var rw = string.IsNullOrEmpty(it.Right) ? 0 : TextRenderer.MeasureText(it.Right, _small).Width + 8;
                if (it.Actions != null)
                {
                    int ax = Width - 10;
                    foreach (var (label, act) in Enumerable.Reverse(it.Actions))
                    {
                        var ar = new Rectangle(ax - ItemH + 2, y + 2, ItemH - 4, ItemH - 5);
                        FillRound(g, ar, 4, Hover(ar) ? _t.ButtonHover : _t.Button, _t.CardBorder);
                        DrawText(g, label, _small, _t.ButtonText, ar, TextFormatFlags.HorizontalCenter);
                        var a2 = act;
                        _hot.Insert(0, (ar, () => { a2(); Invalidate(); }));   // antes do clique da linha
                        ax -= ItemH;
                    }
                    rw = Width - 10 - ax;
                }
                DrawText(g, it.Text, it.Selected ? _nameBold : _name, color, new Rectangle(x, y, Width - x - rw - 10, ItemH), TextFormatFlags.Left);
                if (rw > 0) DrawText(g, it.Right, _small, _t.Dim, new Rectangle(Width - rw - 10, y, rw, ItemH), TextFormatFlags.Right);
                y += ItemH;
            }
            if (more)
            {
                var upR = new Rectangle(Width / 2 - 66, Height - ItemH - 2, 62, ItemH - 4);
                var downR = new Rectangle(Width / 2 + 4, Height - ItemH - 2, 62, ItemH - 4);
                foreach (var (r, label, enabled, delta) in new[] { (upR, L.T("▲ subir"), _panelScroll > 0, -3), (downR, L.T("▼ descer"), _panelScroll + fit < items.Count, 3) })
                {
                    FillRound(g, r, 5, enabled ? (Hover(r) ? _t.ButtonHover : _t.Button) : Color.FromArgb(60, _t.Button), _t.CardBorder);
                    DrawText(g, label, _small, enabled ? _t.ButtonText : _t.Dim, r, TextFormatFlags.HorizontalCenter);
                    var d = delta;
                    if (enabled) _hot.Add((r, () => { _panelScroll = Math.Max(0, _panelScroll + d); Invalidate(); }));
                }
            }
        }

        // ------------------------------------------------------------------ copiar resultado

        private string _toast;
        private DateTime _toastUntil;

        private void Toast(string text, double seconds = 2.5) { _toast = text; _toastUntil = DateTime.Now.AddSeconds(seconds); Invalidate(); }

        /// <summary>Texto curto da luta/aba atual para colar no chat ou Discord (uma linha).</summary>
        public string ParseText()
        {
            var s = _snap;
            if (s.Empty) return null;
            var parts = new List<string> { $"[7DSO {_cfg.Tab}] {s.Title} · {s.Clock} · {Fmt(s.TotalPerSec)} {RateName()}" };
            int rank = 0, hidden = 0;
            foreach (var r in s.Rows.Take(8))
            {
                rank++;
                var name = (_cfg.HideNames && !r.Me ? L.F("Jogador {0}", "#" + (++hidden)) : r.Name) + (r.Pot > 0 ? " P" + r.Pot : "");
                parts.Add($"{rank}. {name} {Fmt(r.PerSec)} ({Pct(r.Share)}" + (_cfg.Tab == "TANK" ? ")" : $", crit {Pct(r.Crit)})"));
            }
            return string.Join("  |  ", parts);
        }

        private void CopyParse()
        {
            var text = ParseText();
            if (text == null) return;
            try { Clipboard.SetText(text); Toast(L.T("✓ Copiado! Cole no chat com Ctrl+V")); }
            catch (Exception) { Toast(L.T("Não foi possível copiar")); }
        }

        // ------------------------------------------------------------------ nomes escondidos

        /// <summary>Desenha o texto borrado (reduz e amplia de novo), como o "blur names" dos overlays de MMORPG.</summary>
        private void DrawBlurred(Graphics g, string text, Font font, Color color, Rectangle r)
        {
            int w = Math.Max(8, Math.Min(r.Width, TextRenderer.MeasureText(text, font).Width + 4)), h = r.Height;
            using (var small = new Bitmap(Math.Max(2, w / 5), Math.Max(2, h / 5)))
            {
                using (var big = new Bitmap(w, h))
                {
                    using (var bg = Graphics.FromImage(big))
                    {
                        bg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        TextRenderer.DrawText(bg, text, font, new Rectangle(0, 0, w, h), color, Color.Transparent, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    }
                    using (var sg = Graphics.FromImage(small))
                    {
                        sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        sg.DrawImage(big, 0, 0, small.Width, small.Height);
                    }
                }
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(small, new Rectangle(r.X, r.Y, w, h));
                g.InterpolationMode = old;
            }
        }

        // ------------------------------------------------------------------ ícones dos heróis

        /// <summary>Selo do herói: a imagem da pasta de ícones, ou as iniciais na cor do herói.</summary>
        private void DrawHeroIcon(Graphics g, string hero, Color col, Rectangle r)
        {
            var img = Icons.Get(hero);
            if (img != null)
            {
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var path = RoundRect(r, 4))
                {
                    var clip = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    g.DrawImage(img, r);
                    g.Clip = clip;
                }
                g.InterpolationMode = old;
                FillRound(g, r, 4, Color.Empty, Color.FromArgb(160, _t.Gold));
                return;
            }
            FillRound(g, r, 4, col, Color.FromArgb(120, 0, 0, 0));
            TextRenderer.DrawText(g, Initials(hero), _smallBold, new Rectangle(r.X - 4, r.Y, r.Width + 8, r.Height), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        // ------------------------------------------------------------------ gráfico da luta

        /// <summary>Linhas por segundo (média móvel de 5 s) das 6 primeiras linhas da aba.</summary>
        private void DrawGraph(Graphics g, Snapshot s, int y)
        {
            var all = s.Rows.Where(r => r.Series != null && r.Series.Length > 0).ToList();
            var rows = all.Take(6).ToList();
            var area = new Rectangle(52, y + 22, Width - 64, Height - y - 22 - 22);
            if (rows.Count == 0 || area.Width < 60 || area.Height < 40)
            {
                DrawText(g, L.T("Sem dados nesta aba."), _font, _t.Dim, new Rectangle(12, y + 6, Width - 24, RowH), TextFormatFlags.Left);
                return;
            }
            // eixo X = só os segundos dentro dos encontros, um depois do outro (as pausas somem)
            var index = new Dictionary<long, int>();
            var breaks = new List<int>();
            foreach (var (a, b) in s.Ranges.OrderBy(x => x.from))
            {
                if (index.Count > 0) breaks.Add(index.Count);
                for (long k = a; k <= Math.Max(a, b) && index.Count < 3600 * 3; k++) if (!index.ContainsKey(k)) index[k] = index.Count;
            }
            int n = Math.Max(2, index.Count);
            const int smooth = 5;
            var series = new List<(Row r, double[] v)>();
            double maxV = 1;
            foreach (var r in rows)
            {
                var raw = new double[n];
                foreach (var kv in r.Series) if (index.TryGetValue(kv.Key, out var i)) raw[i] += kv.Value;
                var v = new double[n];
                double acc = 0;
                for (int i = 0; i < n; i++) { acc += raw[i]; if (i >= smooth) acc -= raw[i - smooth]; v[i] = acc / Math.Min(smooth, i + 1); }
                maxV = Math.Max(maxV, v.Max());
                series.Add((r, v));
            }
            // linha TOTAL: soma de todos os que estão sendo medidos (não só os 6 desenhados), mesma suavização
            double[] total = null;
            if (all.Count > 1)
            {
                var raw = new double[n];
                foreach (var r in all) foreach (var kv in r.Series) if (index.TryGetValue(kv.Key, out var i)) raw[i] += kv.Value;
                total = new double[n];
                double acc = 0;
                for (int i = 0; i < n; i++) { acc += raw[i]; if (i >= smooth) acc -= raw[i - smooth]; total[i] = acc / Math.Min(smooth, i + 1); }
                maxV = Math.Max(maxV, total.Max());
            }

            // legenda
            int lx = 10;
            if (total != null)
            {
                var label = L.F("TOTAL · pico {0}/s · média {1}/s", Fmt(total.Max()), Fmt(s.TotalPerSec));
                var w = TextRenderer.MeasureText(label, _smallBold).Width + 16;
                using (var b = new SolidBrush(_t.GoldLine)) g.FillRectangle(b, lx, y + 9, 10, 4);
                DrawText(g, label, _smallBold, _t.TotalText, new Rectangle(lx + 12, y + 2, w, 18), TextFormatFlags.Left);
                lx += w + 6;
            }
            foreach (var (r, _) in series)
            {
                var col = RowColor(r);
                var name = _cfg.HideNames && !r.Me ? "•••" : r.Name;
                var w = TextRenderer.MeasureText(name, _small).Width + 16;
                if (lx + w > Width - 8) break;
                using (var b = new SolidBrush(col)) g.FillRectangle(b, lx, y + 9, 10, 4);
                DrawText(g, name, _small, _t.Text, new Rectangle(lx + 12, y + 2, w, 18), TextFormatFlags.Left);
                lx += w + 6;
            }

            // grade e eixos
            using (var p = new Pen(Color.FromArgb(_t.Light ? 50 : 40, _t.Dim)))
                for (int i = 0; i <= 3; i++)
                {
                    int gy = area.Bottom - area.Height * i / 3;
                    g.DrawLine(p, area.Left, gy, area.Right, gy);
                    DrawText(g, Fmt(maxV * i / 3), _small, _t.Dim, new Rectangle(2, gy - 8, 48, 16), TextFormatFlags.Right);
                }
            foreach (var (frac, align) in new[] { (0.0, TextFormatFlags.Left), (0.5, TextFormatFlags.HorizontalCenter), (1.0, TextFormatFlags.Right) })
            {
                int gx = area.Left + (int)(area.Width * frac);
                var label = Clock((n - 1) * frac);
                DrawText(g, label, _small, _t.Dim, new Rectangle(gx - 40, area.Bottom + 2, 80, 16), frac == 0 ? TextFormatFlags.HorizontalCenter : frac == 1 ? TextFormatFlags.HorizontalCenter : align);
            }

            // separadores entre encontros
            using (var p = new Pen(Color.FromArgb(120, _t.GoldLine)) { DashStyle = DashStyle.Dot })
                foreach (var bk in breaks)
                {
                    float bx = area.Left + (float)area.Width * bk / Math.Max(1, n - 1);
                    g.DrawLine(p, bx, area.Top, bx, area.Bottom);
                }
            // linhas
            var oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (var (r, v) in Enumerable.Reverse(series))
            {
                var pts = new PointF[n];
                for (int i = 0; i < n; i++)
                    pts[i] = new PointF(area.Left + (float)area.Width * i / Math.Max(1, n - 1), area.Bottom - (float)(area.Height * v[i] / maxV));
                using (var p = new Pen(RowColor(r), r.Me ? 2.5f : 1.6f)) if (pts.Length > 1) g.DrawLines(p, pts);
            }
            if (total != null)
            {
                var pts = new PointF[n];
                for (int i = 0; i < n; i++)
                    pts[i] = new PointF(area.Left + (float)area.Width * i / Math.Max(1, n - 1), area.Bottom - (float)(area.Height * total[i] / maxV));
                using (var p = new Pen(_t.GoldLine, 3f) { DashStyle = DashStyle.Dash }) if (pts.Length > 1) g.DrawLines(p, pts);
            }
            g.SmoothingMode = oldSm;
            _tips.Add((area, L.F("{0} por segundo (média de 5 s) ao longo da luta", RateName())));
        }

        // ------------------------------------------------------------------ primeira execução e avisos

        /// <summary>Aviso vindo do plugin (ex.: captura sem tráfego do jogo), com um botão de ação.</summary>
        public string Warning { get; set; }
        public string WarningButton { get; set; }
        public Action WarningAction { get; set; }

        private int DrawWarning(Graphics g, int y)
        {
            if (string.IsNullOrEmpty(Warning)) return y;
            int h = ItemH + 6;
            var r = new Rectangle(6, y + 2, Width - 12, h);
            FillRound(g, r, 5, Color.FromArgb(_t.Light ? 40 : 70, _t.Danger), _t.Danger);
            int bw = 0;
            if (WarningAction != null && !string.IsNullOrEmpty(WarningButton))
            {
                bw = TextRenderer.MeasureText(WarningButton, _smallBold).Width + 14;
                var br = new Rectangle(r.Right - bw - 4, r.Y + 3, bw, h - 6);
                FillRound(g, br, 4, Hover(br) ? _t.Danger : Color.FromArgb(200, _t.Danger), Color.Empty);
                DrawText(g, WarningButton, _smallBold, Color.White, br, TextFormatFlags.HorizontalCenter);
                var act = WarningAction;
                _hot.Add((br, act));
            }
            DrawText(g, "⚠ " + Warning, _small, _t.Text, new Rectangle(r.X + 8, r.Y, r.Width - bw - 16, h), TextFormatFlags.Left);
            _tips.Add((r, Warning));
            return y + h + 4;
        }

        /// <summary>Cartão de boas-vindas na primeira execução (some ao clicar em "Entendi").</summary>
        private void DrawOnboarding(Graphics g, int y)
        {
            var card = new Rectangle(8, y + 6, Width - 16, Height - y - 14);
            FillRound(g, card, 6, _t.Card, _t.CardBorder);
            int cy = card.Y + 6;
            DrawText(g, L.T("Bem-vindo! Dicas rápidas"), _title, _t.Light ? _t.Text : _t.HeaderText, new Rectangle(card.X + 12, cy, card.Width - 24, ItemH + 4), TextFormatFlags.Left);
            cy += ItemH + 6;
            var tips = new[]
            {
                L.T("Segure ALT para clicar no overlay; sem ALT os cliques vão para o jogo."),
                L.T("Clique numa linha para ver o detalhe por skill; clique no cabeçalho de uma coluna para ordenar."),
                L.T("≡ abre o menu: idioma, tema, colunas, esconder nomes e mais."),
                L.T("Botões: copiar o resultado para o chat, ver o gráfico da luta e ■ Encerrar (guarda no histórico)."),
            };
            foreach (var tip in tips)
            {
                if (cy + DetailH > card.Bottom - ItemH - 8) break;
                using (var b = new SolidBrush(_t.Gold)) g.FillEllipse(b, card.X + 14, cy + DetailH / 2 - 2, 5, 5);
                DrawText(g, tip, _small, _t.Text, new Rectangle(card.X + 26, cy, card.Width - 38, DetailH), TextFormatFlags.Left);
                cy += DetailH + 3;
            }
            var okText = L.T("Entendi");
            var ok = new Rectangle(card.Right - TextRenderer.MeasureText(okText, _bold).Width - 30, card.Bottom - ItemH - 6, TextRenderer.MeasureText(okText, _bold).Width + 22, ItemH);
            FillRound(g, ok, 6, Hover(ok) ? _t.ButtonHover : _t.Accent, _t.Accent);
            DrawText(g, okText, _bold, Color.White, ok, TextFormatFlags.HorizontalCenter);
            _hot.Add((ok, () => { _cfg.Onboarded = true; _saveCfg(); Invalidate(); }));
        }

        /// <summary>Dois retângulos sobrepostos (copiar).</summary>
        private static void DrawCopyIcon(Graphics g, Rectangle r, Color c)
        {
            int u = Math.Max(3, r.Width / 5);
            using (var p = new Pen(c, 1.4f))
            {
                g.DrawRectangle(p, r.X + u + 2, r.Y + u - 1, u * 2, u * 2 + 1);
                g.DrawRectangle(p, r.X + u - 1, r.Y + u + 2, u * 2, u * 2 + 1);
            }
        }

        /// <summary>Linha subindo (gráfico).</summary>
        private static void DrawGraphIcon(Graphics g, Rectangle r, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x0 = r.X + 4, y0 = r.Bottom - 4, w = r.Width - 8, h = r.Height - 8;
            using (var p = new Pen(c, 1.6f))
            {
                g.DrawLines(p, new[] { new PointF(x0, y0 - h * 0.2f), new PointF(x0 + w * 0.35f, y0 - h * 0.55f), new PointF(x0 + w * 0.6f, y0 - h * 0.35f), new PointF(x0 + w, y0 - h) });
                g.DrawLine(p, x0, y0, x0 + w, y0);
            }
            g.SmoothingMode = old;
        }

        /// <summary>Três linhas (tabela).</summary>
        private static void DrawTableIcon(Graphics g, Rectangle r, Color c)
        {
            using (var p = new Pen(c, 1.6f))
                for (int i = 0; i < 3; i++)
                {
                    int yy = r.Y + 5 + i * (r.Height - 10) / 2;
                    g.DrawLine(p, r.X + 4, yy, r.Right - 4, yy);
                }
        }

        private string Arrow(string id) => _sortId == id ? (_sortAsc ? "▲ " : "▼ ") : "";

        private void Rename(string key, string current)
        {
            using (var dlg = new Form
            {
                Text = L.T("Renomear inimigo"), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(320, 80), MinimizeBox = false, MaximizeBox = false, TopMost = true,
            })
            {
                var tb = new TextBox { Text = current, Left = 10, Top = 10, Width = 300 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 154, Top = 44, Width = 75 };
                var cancel = new Button { Text = L.T("Cancelar"), DialogResult = DialogResult.Cancel, Left = 235, Top = 44, Width = 75 };
                dlg.Controls.AddRange(new Control[] { tb, ok, cancel });
                dlg.AcceptButton = ok; dlg.CancelButton = cancel;
                if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(tb.Text)) return;
                var name = tb.Text.Trim();
                lock (_combat.Sync)
                {
                    _combat.Renames[key] = name;
                    var all = _combat.History.Concat(new[] { _combat.Current }).Where(x => x != null).ToList();
                    foreach (var f in all.Concat(all.SelectMany(x => x.Segments)))
                        foreach (var en in f.Enemies.Values.Where(x => x.Name == current)) en.Name = name;
                }
                _cfg.Renames[key] = name;
                _saveCfg();
                Refresh2();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose(); _anim.Dispose(); _altTimer.Dispose();
                foreach (var f in new[] { _font, _bold, _small, _smallBold, _title, _num, _name, _nameBold, _nameSmall, _tabFont }) f?.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, int mods, int vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    }
}
