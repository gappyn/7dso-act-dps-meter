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
            ["Merlin"] = Color.FromArgb(130, 90, 200), ["Escanor"] = Color.FromArgb(225, 150, 30),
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
            if (_panel == PanelKind.None) return;
            _panelScroll = Math.Max(0, _panelScroll - Math.Sign(e.Delta) * 2);
            Invalidate();
        }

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
            using (var p = RoundRect(new Rectangle(0, 0, Width, Height), Radius))
                Region = new Region(p);
        }

        // ------------------------------------------------------------------ dados

        private sealed class Row
        {
            public string Key, Name, Hero;
            public long Total, Max;
            public double PerSec, Share, Crit, BlockRate;
            public int Hits, Deaths;
            public bool Me;
            public List<DetailRow> Detail;
        }

        private sealed class DetailRow
        {
            public string Name;
            public long Total, Max;
            public double Share, Crit, BlockRate;
            public int Hits;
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
            public List<Row> Rows = new List<Row>();
        }

        public void Refresh2()
        {
            Snapshot s;
            lock (_combat.Sync)
            {
                _combat.Tick();
                s = Build(SelectedFight());
            }
            _snap = s;
            if (_cfg.Collapsed) FitCollapsed();
            Invalidate();
        }

        private Fight SelectedFight() =>
            _fightIndex >= 0 && _fightIndex < _combat.History.Count ? _combat.History[_fightIndex] : _combat.Current;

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
            var actors = f.Rows(_cfg.PerHero).Where(a => sel(a).Total > 0).OrderByDescending(a => sel(a).Total).ToList();
            s.Total = actors.Sum(a => sel(a).Total);
            s.TotalPerSec = s.Total / secs;
            foreach (var a in actors)
            {
                var st = sel(a);
                var r = new Row
                {
                    Key = a.Name, Name = a.Name, Hero = a.MainHero, Total = st.Total, Max = st.Max, PerSec = st.Total / secs,
                    Share = s.Total == 0 ? 0 : (double)st.Total / s.Total, Crit = st.CritRate, Hits = st.Hits,
                    BlockRate = st.Hits == 0 ? 0 : (double)st.Blocks / st.Hits, Deaths = a.Deaths,
                    Me = _combat.MyId.HasValue && a.Id == _combat.MyId.Value,
                };
                if (a.Name == _expanded)
                    r.Detail = by(a).OrderByDescending(kv => kv.Value.Total).Take(12).Select(kv => new DetailRow
                    {
                        Name = kv.Key, Total = kv.Value.Total, Max = kv.Value.Max, Hits = kv.Value.Hits, Crit = kv.Value.CritRate,
                        Share = st.Total == 0 ? 0 : (double)kv.Value.Total / st.Total,
                        BlockRate = kv.Value.Hits == 0 ? 0 : (double)kv.Value.Blocks / kv.Value.Hits,
                    }).ToList();
                s.Rows.Add(r);
            }
            return s;
        }

        // ------------------------------------------------------------------ colunas

        /// <summary>Uma coluna da tabela. Prioridade baixa some primeiro quando o overlay é estreito.</summary>
        private sealed class Col
        {
            public string Head, Tip;
            public int Width, Priority;
            public Func<Row, string> Cell;
            public Func<DetailRow, string> DetailCell;
        }

        private List<Col> Columns()
        {
            float k = _cfg.FontScale / 100f;
            int W(int w) => (int)(w * k);
            string tab = _cfg.Tab;
            var rate = tab == "HEAL" ? "HPS" : tab == "TANK" ? "DTPS" : "DPS";
            var total = L.T(tab == "HEAL" ? "Cura" : tab == "TANK" ? "Recebido" : "Dano");
            var rateTip = L.T(tab == "HEAL" ? "HPS: cura por segundo de combate" : tab == "TANK" ? "DTPS: dano recebido por segundo de combate" : "DPS: dano por segundo de combate");
            var cols = new List<Col>
            {
                new Col { Head = rate, Tip = rateTip, Width = W(64), Priority = 10, Cell = r => Fmt(r.PerSec), DetailCell = d => "" },
                new Col { Head = "%", Tip = L.T("Parte do total da equipe (no detalhe: parte do total do jogador)"), Width = W(42), Priority = 8, Cell = r => Pct(r.Share), DetailCell = d => Pct(d.Share) },
                new Col { Head = total, Tip = L.F("{0} total na luta / encontro", total), Width = W(62), Priority = 6, Cell = r => Fmt(r.Total), DetailCell = d => Fmt(d.Total) },
            };
            if (tab == "TANK")
            {
                cols.Add(new Col { Head = L.T("Bloq"), Tip = L.T("Golpes recebidos que foram bloqueados"), Width = W(42), Priority = 4, Cell = r => Pct(r.BlockRate), DetailCell = d => Pct(d.BlockRate) });
                cols.Add(new Col { Head = L.T("Máx"), Tip = L.T("Maior golpe recebido"), Width = W(58), Priority = 3, Cell = r => Fmt(r.Max), DetailCell = d => Fmt(d.Max) });
                cols.Add(new Col { Head = L.T("Golpes"), Tip = L.T("Quantidade de golpes recebidos"), Width = W(48), Priority = 1, Cell = r => r.Hits.ToString(), DetailCell = d => d.Hits.ToString() });
                cols.Add(new Col { Head = L.T("Mortes"), Tip = L.T("Vezes que o HP chegou a zero"), Width = W(48), Priority = 2, Cell = r => r.Deaths.ToString(), DetailCell = d => "" });
            }
            else
            {
                cols.Add(new Col { Head = "Crit", Tip = L.T("Taxa de acerto crítico"), Width = W(42), Priority = 4, Cell = r => Pct(r.Crit), DetailCell = d => Pct(d.Crit) });
                cols.Add(new Col { Head = L.T("Máx"), Tip = L.T(tab == "HEAL" ? "Maior cura" : "Maior golpe"), Width = W(58), Priority = 3, Cell = r => Fmt(r.Max), DetailCell = d => Fmt(d.Max) });
                cols.Add(new Col { Head = L.T("Golpes"), Tip = L.T("Quantidade de golpes (golpes múltiplos contam separados)"), Width = W(48), Priority = 2, Cell = r => r.Hits.ToString(), DetailCell = d => d.Hits.ToString() });
            }
            int fixedLeft = NameX(), nameMin = W(96);
            while (cols.Count > 1 && fixedLeft + nameMin + cols.Sum(c => c.Width) + 8 > Width)
                cols.Remove(cols.OrderBy(c => c.Priority).First());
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

            if (_panel != PanelKind.None) { DrawPanel(g, y); DrawFrame(g, accent); Finish(false); return; }

            if (s.Empty)
            {
                DrawEmpty(g, s, y);
                DrawFrame(g, accent);
                Finish(false);
                return;
            }

            var cols = Columns();
            y = DrawColumnHeads(g, cols, y);
            if (s.Rows.Count == 0)
                DrawText(g, L.T("Sem dados nesta aba."), _font, _t.Dim, new Rectangle(12, y + 6, Width - 24, RowH), TextFormatFlags.Left);

            double top = s.Rows.Count > 0 ? s.Rows[0].Total : 1;
            int rank = 0;
            foreach (var r in s.Rows)
            {
                if (y + RowH > Height - RowH) break;                         // reserva a linha de total
                rank++;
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
            DrawText(g, s.Title, _title, _t.HeaderText, new Rectangle(x, 0, Math.Max(10, bx - x - 4), HeaderH - 2), TextFormatFlags.Left);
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
            int x = 6 + 3 * (tw + 3) + 6;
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
            DrawText(g, L.T("NOME"), _smallBold, _t.ColHeadText, new Rectangle(NameX(), y, 120, ColH), TextFormatFlags.Left);
            int x = Width - 8;
            foreach (var c in Enumerable.Reverse(cols))
            {
                x -= c.Width;
                var r = new Rectangle(x, y, c.Width, ColH);
                DrawText(g, c.Head.ToUpperInvariant(), _smallBold, Hover(r) ? _t.Accent : _t.ColHeadText, r, TextFormatFlags.Right);
                _tips.Add((r, c.Tip));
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
                // "ícone" do herói: selo na cor do herói com as iniciais (como o ícone de job)
                int isz = RowH - 6;
                var icon = new Rectangle(NameX() - isz - 4, y + 3, isz, isz);
                FillRound(g, icon, 4, col, Color.FromArgb(120, 0, 0, 0));
                TextRenderer.DrawText(g, Initials(r.Hero), _smallBold, new Rectangle(icon.X - 4, icon.Y, icon.Width + 8, icon.Height), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }

            int x = Width - 8;
            foreach (var c in Enumerable.Reverse(cols))
            {
                x -= c.Width;
                DrawText(g, c.Cell(r), c == cols[0] ? _num : _font, text, new Rectangle(x, y, c.Width, RowH), TextFormatFlags.Right);
            }
            var nameFont = r.Me ? _nameBold : _name;
            var nameR = new Rectangle(NameX(), y, Math.Max(20, x - NameX() - 4), RowH);
            DrawText(g, r.Name, nameFont, text, nameR, TextFormatFlags.Left);
            var key = r.Key;
            _hot.Add((rr, () => { _expanded = _expanded == key ? null : key; Refresh2(); }));
            _tips.Add((new Rectangle(0, y, NameX() + 140, RowH), L.T(r.Detail == null ? "Clique para ver o detalhe por skill" : "Clique para fechar o detalhe")));
            return animating;
        }

        private int DrawDetail(Graphics g, List<Col> cols, Row r, int y)
        {
            var col = RowColor(r);
            long dtop = r.Detail.Count > 0 ? r.Detail[0].Total : 1;
            int bottom = Height - RowH;
            int top = y;
            if (y + DetailH <= bottom)
            {
                using (var b = new SolidBrush(_t.Card)) g.FillRectangle(b, 0, y, Width, DetailH);
                var head = _cfg.Tab == "TANK" ? L.T("GOLPE RECEBIDO") : "SKILL";
                DrawText(g, head, _smallBold, _t.ColHeadText, new Rectangle(NameX(), y, 160, DetailH), TextFormatFlags.Left);
                int hx = Width - 8;
                foreach (var c in Enumerable.Reverse(cols))
                {
                    hx -= c.Width;
                    if (c != cols[0]) DrawText(g, c.Head.ToUpperInvariant(), _smallBold, _t.ColHeadText, new Rectangle(hx, y, c.Width, DetailH), TextFormatFlags.Right);
                }
                y += DetailH;
            }
            foreach (var d in r.Detail)
            {
                if (y + DetailH > bottom) break;
                using (var b = new SolidBrush(_t.Card)) g.FillRectangle(b, 0, y, Width, DetailH);
                int dw = (int)((Width - NameX()) * (d.Total / Math.Max(1.0, dtop)));
                using (var b = new SolidBrush(Color.FromArgb(_t.Light ? 55 : 70, col))) g.FillRectangle(b, NameX(), y + 2, dw, DetailH - 4);
                int x = Width - 8;
                foreach (var c in Enumerable.Reverse(cols))
                {
                    x -= c.Width;
                    DrawText(g, c.DetailCell(d), _small, _t.Text, new Rectangle(x, y, c.Width, DetailH), TextFormatFlags.Right);
                }
                // a coluna de taxa (DPS) fica vazia no detalhe: o nome da skill usa esse espaço
                int nameRight = x + cols[0].Width;
                DrawText(g, d.Name, _nameSmall, _t.Text, new Rectangle(NameX() + 4, y, Math.Max(20, nameRight - NameX() - 8), DetailH), TextFormatFlags.Left);
                y += DetailH;
            }
            using (var p = new Pen(col, 2)) g.DrawLine(p, NameX() - 6, top + 1, NameX() - 6, y - 1);   // guia do detalhe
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
            return DrawRow(g, Columns(), me, rank, Math.Max(1, s.Rows[0].Total), y);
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

        public void EndFight()
        {
            lock (_combat.Sync) _combat.EndFight();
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

        private enum PanelKind { None, Picker, Menu, Rename }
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
        public void OpenPanel(string name) { _panel = name == "picker" ? PanelKind.Picker : name == "menu" ? PanelKind.Menu : PanelKind.None; Refresh2(); }

        private sealed class PanelItem
        {
            public string Text, Right;
            public bool Header, Checked, Toggle, Selected, Disabled;
            public int Indent;
            public Action Click;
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
                    items.Add(new PanelItem { Text = L.T("■ Encerrar luta"), Disabled = _combat.Current == null, Click = () => { _panel = PanelKind.None; EndFight(); } });
                    items.Add(new PanelItem { Text = L.T("Lutas e encontros…"), Click = () => { _panel = PanelKind.Picker; _panelScroll = 0; Invalidate(); } });
                    items.Add(new PanelItem { Text = L.T("Renomear inimigo…"), Disabled = SelectedFight() == null, Click = () => { _panel = PanelKind.Rename; _panelScroll = 0; Invalidate(); } });
                    items.Add(new PanelItem { Header = true, Text = L.T("EXIBIÇÃO") });
                    items.Add(new PanelItem { Text = L.T("Uma linha por herói"), Toggle = true, Checked = _cfg.PerHero, Click = TogglePerHero });
                    items.Add(new PanelItem { Text = L.T("Recolher (só minha linha)"), Toggle = true, Checked = _cfg.Collapsed, Click = ToggleCollapsed });
                    items.Add(new PanelItem { Header = true, Text = L.T("JANELA") });
                    items.Add(new PanelItem { Text = L.T("Travar posição e tamanho"), Toggle = true, Checked = _cfg.Locked, Click = () => { _cfg.Locked = !_cfg.Locked; _saveCfg(); SettingsChanged?.Invoke(); } });
                    items.Add(new PanelItem { Text = L.T("Clicável só segurando ALT"), Right = "Ctrl+Shift+L", Toggle = true, Checked = _cfg.AltOnly, Click = () => { _cfg.AltOnly = !_cfg.AltOnly; ApplyClickThrough(); _saveCfg(); SettingsChanged?.Invoke(); } });
                    items.Add(new PanelItem { Text = L.T("Esconder overlay"), Right = "Ctrl+Shift+M", Click = () => { _panel = PanelKind.None; ToggleVisible(); } });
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
            var title = L.T(_panel == PanelKind.Picker ? "Lutas e encontros" : _panel == PanelKind.Rename ? "Renomear inimigo" : "Menu");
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
