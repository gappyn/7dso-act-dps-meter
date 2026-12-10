using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Advanced_Combat_Tracker;
using SDSOrigin.Core;

namespace SDSOrigin.Act
{
    /// <summary>
    /// Plugin do ACT para Seven Deadly Sins: Origin.
    /// Captura passiva (pktmon do Windows) -> decodifica -> modelo de lutas -> ACT + overlay.
    /// </summary>
    public sealed class SDSOriginPlugin : UserControl, IActPluginV1
    {
        private const string Zone = "Seven Deadly Sins: Origin";
        private static readonly System.Text.RegularExpressions.Regex BasicAttack = new System.Text.RegularExpressions.Regex("_(normalatk|aerialatk|jumpatk|chargeatk)(_|$)");

        private Label _pluginLabel, _status;
        private TextBox _log, _name;
        private CheckBox _showOverlay, _perHero, _locked, _clickThrough, _feedAct;
        private NumericUpDown _idle;
        private TrackBar _opacity;
        private ComboBox _theme, _language;

        private Settings _cfg;
        private Combat _combat;
        private Overlay _overlay;
        private IPacketSource _capture;
        private HistoryStore _history;
        private EventLog _events;                       // exportação dos eventos de cada luta (7DSOLogs)
        private int _loadedFights;
        private DateTime _captureStarted;
        private bool _warnedNoGame;
        private Engine _engine;
        private Thread _worker;
        private volatile bool _running;
        private readonly BlockingCollection<(DateTime, byte[])> _queue = new BlockingCollection<(DateTime, byte[])>(50000);
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private bool _loadingUi;
        private string _logPath;
        private readonly object _logLock = new object();
        private long _dropped;                          // pacotes descartados com a fila cheia (o parser não deu conta)
        private string _lastRoster;                     // último "jogadores: ..." escrito (só escreve quando o grupo muda)
        private const int LogMaxChars = 200_000;        // o log da aba guarda só o fim (antes crescia sem limite na sessão)

        public void InitPlugin(TabPage pluginScreenSpace, Label pluginStatusText)
        {
            _pluginLabel = pluginStatusText;
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Advanced Combat Tracker", "Config");
            Directory.CreateDirectory(dir);
            _cfg = Settings.Load(dir);
            _logPath = Path.Combine(dir, "SDSOrigin.log");
            try { if (File.Exists(_logPath) && new FileInfo(_logPath).Length > 2_000_000) File.Delete(_logPath); } catch { }

            L.Language = L.Languages.Contains(_cfg.Language) ? _cfg.Language : "English";
            _combat = new Combat { MyName = MyShownName(), PerHero = _cfg.PerHero, Idle = TimeSpan.FromSeconds(_cfg.IdleSeconds) };
            foreach (var kv in _cfg.Renames) _combat.Renames[kv.Key] = kv.Value;
            _combat.Potentials.Load(Path.Combine(dir, "SDSOrigin.potencial.txt"));
            if (long.TryParse(_cfg.MyActorId, out var savedMe)) _combat.OnMe(savedMe);

            Icons.Dir = Path.Combine(dir, "SDSOrigin.icons");
            _history = new HistoryStore(Path.Combine(dir, "SDSOrigin.history"));
            try
            {
                var saved = _history.Load();
                lock (_combat.Sync) _combat.History.AddRange(saved);
                _loadedFights = saved.Count;
            }
            catch (Exception) { }
            _combat.FightEnded += f => _history.Save(f);

            pluginScreenSpace.Text = "7DS Origin";
            BuildUi();
            Dock = DockStyle.Fill;
            pluginScreenSpace.Controls.Add(this);

            _overlay = new Overlay(_combat, _cfg, () => _cfg.Save());
            _overlay.SettingsChanged += () => { if (_language != null && _language.SelectedIndex != Array.IndexOf(L.Languages, L.Language)) ChangeLanguage(L.Language); else SyncUi(); };
            if (_cfg.OverlayVisible) _overlay.Show();
            _overlay.VisibleChanged += (s, e) => SyncUi();

            _engine = new Engine(Path.Combine(dir, "SDSOrigin.key"));
            _engine.Log += Write;
            try
            {
                _events = new EventLog(Path.Combine(dir, "SDSOrigin.events"));
                if (long.TryParse(_cfg.MyActorId, out var meSaved)) _events.Me = meSaved;
                _events.FightWritten += f => Write(L.F("Luta exportada para o 7DSOLogs: {0}", Path.GetFileName(f)));
                _engine.SkillUsed += (t, p, s) => { if (_cfg.ExportEvents) _events.SkillUsed(t, p, s); };
                _engine.CooldownStarted += (t, a, s, i, f) => { if (_cfg.ExportEvents) _events.Cooldown(t, a, s, i, f); };
                _engine.BuffsApplied += (t, o, items) => { if (_cfg.ExportEvents) _events.Buffs(t, o, items); };
                _engine.BuffRemoved += (t, o, i) => { if (_cfg.ExportEvents) _events.BuffRemoved(t, o, i); };
            }
            catch (Exception ex) { Write("eventos: " + ex.Message); }
            _engine.HitDecoded += OnHit;
            _engine.BattleStateChanged += (a, st) => { lock (_combat.Sync) _combat.OnBattleState(a, st); };
            _engine.Spawned += s => { lock (_combat.Sync) _combat.OnSpawn(s); };
            _engine.PropertyChanged += (a, p, v) => { lock (_combat.Sync) _combat.OnProperty(a, p, v); };
            _engine.RosterDecoded += r =>
            {
                lock (_combat.Sync) _combat.OnRoster(r);
                var txt = string.Join(", ", r.Values);
                if (txt != _lastRoster) { _lastRoster = txt; Write(L.F("jogadores: {0}", txt)); }
            };
            _engine.MeIdentified += id =>
            {
                if (_events != null) _events.Me = id;
                lock (_combat.Sync) _combat.OnMe(id);
                if (_cfg.MyActorId == id.ToString()) return;      // mesmo ator: não regrava a configuração
                _cfg.MyActorId = id.ToString();
                _cfg.Save();
            };

            _running = true;
            _worker = new Thread(Work) { IsBackground = true, Name = "7DSO parser" };
            _worker.Start();
            try
            {
                StartCapture();
                ActGlobals.oFormActMain.ChangeZone(Zone);
                ActGlobals.oFormActMain.BeforeLogLineRead += OnLogLine;
                _pluginLabel.Text = L.T("7DS Origin: escutando");
                if (_loadedFights > 0) Write(L.F("Histórico: {0} lutas carregadas do disco.", _loadedFights));
                Write(L.T("pronto. Ctrl+Shift+M mostra/esconde o overlay; segure ALT para clicar no overlay (Ctrl+Shift+L troca o modo)."));
            }
            catch (Exception ex)
            {
                _pluginLabel.Text = L.T("7DS Origin: erro");
                Write(L.F("ERRO: {0}", ex.Message));
                _overlay.Warning = ex.Message;
            }

            _uiTimer.Tick += (s, e) => RefreshStatus();
            _uiTimer.Start();
        }

        private static void OnLogLine(bool isImport, LogLineEventArgs info) { }   // lemos a rede, não o log

        /// <summary>Seu nome no overlay: o digitado, ou "You"/"Você" conforme o idioma.</summary>
        private string MyShownName() =>
            string.IsNullOrWhiteSpace(_cfg.MyName) || _cfg.MyName == "Você" || _cfg.MyName == "You" ? L.T("Você") : _cfg.MyName;

        private void ChangeLanguage(string lang)
        {
            _cfg.Language = lang;
            L.Language = lang;
            lock (_combat.Sync) { var shown = MyShownName(); _combat.Rename(_combat.MyName, shown); _combat.MyName = shown; }
            _cfg.Save();
            Write(L.T("O idioma vale para os próximos golpes; lutas já gravadas mantêm os nomes antigos."));
            RebuildUi();
            _overlay.Refresh2();
        }

        // ---------------------------------------------------------------- captura

        /// <summary>Captura pelo pktmon do Windows (vê antes do firewall, não instala nada; ACT de 64 bits).</summary>
        private void StartCapture()
        {
            StopCapture();
            _warnedNoGame = false;
            var p = new PktmonCapture();
            Hook(p);
            try { p.Start(); }
            catch (Exception ex)
            {
                p.Dispose();
                throw new InvalidOperationException(L.F("captura não iniciou: {0} Rode o ACT de 64 bits como administrador.", ex.Message));
            }
            _capture = p;
            _captureStarted = DateTime.Now;
            Write(L.T("captura: pktmon do Windows (antes do firewall, não instala nada)"));
        }

        private void Hook(IPacketSource src)
        {
            src.Log += Write;
            src.Ip4Packet += (t, ip) => { if (!_queue.TryAdd((t, ip))) Interlocked.Increment(ref _dropped); };
        }

        private void StopCapture()
        {
            try { _capture?.Dispose(); } catch { }
            _capture = null;
        }

        /// <summary>Jogo aberto e nada dele em 30 s: avisa no overlay e oferece reiniciar a captura.</summary>
        private void CheckCaptureHealth()
        {
            if (_capture != null && _capture.GamePackets > 0 && _overlay.Warning != null) _overlay.Warning = null;   // voltou a receber
            if (_capture == null || _capture.GamePackets > 0 || _warnedNoGame) return;
            if ((DateTime.Now - _captureStarted).TotalSeconds < 30 || !GameRunning()) return;
            _warnedNoGame = true;
            _overlay.Warning = L.T("A captura não está recebendo nada do jogo.");
            _overlay.WarningButton = L.T("Reiniciar captura");
            _overlay.WarningAction = () => { _overlay.Warning = null; try { StartCapture(); } catch (Exception ex) { Write(L.F("ERRO: {0}", ex.Message)); } };
            Write(L.T("o pktmon não recebeu nada do jogo em 30 s."));
        }

        private static bool GameRunning()
        {
            try { return System.Diagnostics.Process.GetProcessesByName("SevenDeadlySins_Origin-Win64-Shipping").Length > 0; }
            catch { return false; }
        }

        public void DeInitPlugin()
        {
            try { ActGlobals.oFormActMain.BeforeLogLineRead -= OnLogLine; } catch { }
            _uiTimer.Stop();
            _running = false;
            StopCapture();
            _queue.CompleteAdding();
            _worker?.Join(1000);
            if (_combat != null) lock (_combat.Sync) { if (_combat.Current != null && _combat.Current.Players.Values.Any(a => a.Damage.Total > 0)) _combat.EndFight(); }   // a luta aberta também vai para o histórico
            _history?.Flush();
            _events?.Dispose();
            if (_overlay != null) { _cfg.OverlayVisible = _overlay.Visible; _overlay.Close(); _overlay.Dispose(); }
            _cfg.Save();
            _pluginLabel.Text = L.T("7DS Origin: parado");
        }

        // ---------------------------------------------------------------- parsing

        private void Work()
        {
            foreach (var (t, ip) in _queue.GetConsumingEnumerable())
            {
                if (!_running) break;
                try { _engine.Feed(t, ip); }
                catch (Exception ex) { Write(L.F("erro: {0}", ex.Message)); }
            }
        }

        private void OnHit(Hit h)
        {
            if (_cfg.ExportEvents) _events?.Hit(h);
            Classified c;
            lock (_combat.Sync) c = _combat.Apply(h);
            if (_cfg.ExportEvents && _cfg.ExportTeam) _events?.Team(c);
            if (c.Kind == HitKind.Ignore || !_cfg.FeedAct) return;

            try
            {
                var act = ActGlobals.oFormActMain;
                int swing;
                string dmgType, special = "None";
                switch (c.Kind)
                {
                    case HitKind.Heal:
                        swing = (int)SwingTypeEnum.Healing;
                        dmgType = "Cura";
                        if (!act.InCombat) return;                         // cura sozinha não abre encontro
                        break;
                    case HitKind.Taken:
                        swing = (int)SwingTypeEnum.NonMelee;
                        dmgType = "Recebido";
                        if (h.Block) special = "Bloqueado";
                        if (!act.SetEncounter(h.Time, c.Attacker, c.Victim)) return;
                        break;
                    default:
                        swing = BasicAttack.IsMatch(h.Skill) ? (int)SwingTypeEnum.Melee : (int)SwingTypeEnum.NonMelee;
                        dmgType = h.Burst ? "Burst" : "Dano";
                        if (h.Back) special = "Costas";
                        if (!act.SetEncounter(h.Time, c.Attacker, c.Victim)) return;
                        break;
                }
                foreach (var v in c.Pieces)
                    act.AddCombatAction(swing, h.Critical, special, c.Attacker, c.Ability, new Dnum(v), h.Time,
                                        act.GlobalTimeSorter++, c.Victim, dmgType);
            }
            catch (Exception ex) { Write("ACT: " + ex.Message); }
        }

        // ---------------------------------------------------------------- UI da aba

        private void BuildUi()
        {
            _loadingUi = true;
            Font = new Font("Segoe UI", 9f);
            var panel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 240, FlowDirection = FlowDirection.TopDown, WrapContents = true, Padding = new Padding(6) };

            var nameRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            nameRow.Controls.Add(new Label { Text = L.T("Seu nome:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _name = new TextBox { Width = 160, Text = _cfg.MyName };
            _name.TextChanged += (s, e) => { if (_loadingUi) return; var oldName = _cfg.MyName; _cfg.MyName = _name.Text.Trim(); lock (_combat.Sync) { var shown = MyShownName(); _combat.Rename(_combat.MyName, shown); _combat.MyName = shown; } _cfg.Save(); };
            nameRow.Controls.Add(_name);
            panel.Controls.Add(nameRow);

            _showOverlay = Check(L.T("Mostrar overlay (Ctrl+Shift+M)"), _cfg.OverlayVisible, v => { _cfg.OverlayVisible = v; if (v) _overlay.Show(); else _overlay.Hide(); });
            _perHero = Check(L.T("Uma linha por herói"), _cfg.PerHero, v => { _cfg.PerHero = v; lock (_combat.Sync) _combat.PerHero = v; _overlay.Refresh2(); });
            _locked = Check(L.T("Travar posição do overlay"), _cfg.Locked, v => { _cfg.Locked = v; _overlay.Invalidate(); });
            _clickThrough = Check(L.T("Overlay clicável só segurando ALT (Ctrl+Shift+L)"), _cfg.AltOnly, v => { _cfg.AltOnly = v; _overlay.ApplyClickThrough(); });
            panel.Controls.Add(Check(L.T("Exportar eventos das lutas para o 7DSOLogs (pasta SDSOrigin.events)"), _cfg.ExportEvents, v => _cfg.ExportEvents = v));
            panel.Controls.Add(Check(L.T("Exportar também o dano do grupo (7DSOLogs, visão do time)"), _cfg.ExportTeam, v => _cfg.ExportTeam = v));
            _feedAct = Check(L.T("Enviar golpes para o ACT (tabelas e encontros)"), _cfg.FeedAct, v => _cfg.FeedAct = v);
            foreach (var c in new Control[] { _showOverlay, _perHero, _locked, _clickThrough, _feedAct }) panel.Controls.Add(c);

            var idleRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            idleRow.Controls.Add(new Label { Text = L.T("Novo encontro após (s) sem dar dano:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _idle = new NumericUpDown { Minimum = 3, Maximum = 120, Value = Math.Max(3, Math.Min(120, _cfg.IdleSeconds)), Width = 50 };
            _idle.ValueChanged += (s, e) => { if (_loadingUi) return; _cfg.IdleSeconds = (int)_idle.Value; lock (_combat.Sync) _combat.Idle = TimeSpan.FromSeconds(_cfg.IdleSeconds); _cfg.Save(); };
            idleRow.Controls.Add(_idle);
            panel.Controls.Add(idleRow);

            var opRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            opRow.Controls.Add(new Label { Text = L.T("Opacidade:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _opacity = new TrackBar { Minimum = 30, Maximum = 100, TickFrequency = 10, Width = 140, Value = (int)Math.Round(_cfg.Opacity * 100) };
            _opacity.ValueChanged += (s, e) => { if (_loadingUi) return; _overlay.SetOpacity(_opacity.Value / 100.0); };
            opRow.Controls.Add(_opacity);
            panel.Controls.Add(opRow);

            var langRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            langRow.Controls.Add(new Label { Text = L.T("Idioma:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            _language.Items.AddRange(L.Languages);
            _language.SelectedIndex = Math.Max(0, Array.IndexOf(L.Languages, L.Language));
            _language.SelectedIndexChanged += (s, e) => { if (_loadingUi || _language.SelectedIndex < 0) return; ChangeLanguage(L.Languages[_language.SelectedIndex]); };
            langRow.Controls.Add(_language);
            panel.Controls.Add(langRow);

            var themeRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            themeRow.Controls.Add(new Label { Text = L.T("Tema do overlay:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            _theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
            _theme.Items.AddRange(Theme.Names.Select(L.T).ToArray());
            _theme.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Names, Theme.Get(_cfg.Theme).Name));
            _theme.SelectedIndexChanged += (s, e) => { if (_loadingUi || _theme.SelectedIndex < 0) return; _overlay.SetTheme(Theme.Names[_theme.SelectedIndex]); };
            themeRow.Controls.Add(_theme);
            panel.Controls.Add(themeRow);

            var capRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            capRow.Controls.Add(new Label { Text = L.T("Captura:"), AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            capRow.Controls.Add(new Label { Text = L.T("pktmon do Windows"), AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            var restart = new Button { Text = L.T("Reiniciar captura"), AutoSize = true };
            restart.Click += (s, e) => { try { StartCapture(); } catch (Exception ex) { Write(L.F("ERRO: {0}", ex.Message)); } };
            capRow.Controls.Add(restart);
            panel.Controls.Add(capRow);

            var btnRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            var newFight = new Button { Text = L.T("Encerrar luta"), AutoSize = true };
            newFight.Click += (s, e) => _overlay.EndFight();
            var resetPos = new Button { Text = L.T("Recentralizar overlay"), AutoSize = true };
            resetPos.Click += (s, e) => { _overlay.Bounds = new Rectangle(200, 200, 400, 260); _overlay.Show(); _cfg.Save(); };
            var forget = new Button { Text = L.T("Esquecer chave"), AutoSize = true };
            forget.Click += (s, e) => { try { File.Delete(_engine.KeyFile); } catch { } Write(L.T("chave apagada; será reaprendida ao reiniciar o plugin.")); };
            var openEvents = new Button { Text = L.T("Abrir pasta das lutas (7DSOLogs)"), AutoSize = true };
            openEvents.Click += (s, e) => OpenEventsFolder();
            btnRow.Controls.AddRange(new Control[] { newFight, resetPos, forget, openEvents });
            panel.Controls.Add(btnRow);

            _status = new Label { Dock = DockStyle.Top, Height = 54, Font = new Font("Consolas", 9f), Padding = new Padding(6) };
            _log = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f) };
            Controls.Add(_log);
            Controls.Add(_status);
            Controls.Add(panel);
            _loadingUi = false;
        }

        /// <summary>Recria a aba (troca de idioma), mantendo o log.</summary>
        private void RebuildUi()
        {
            var logText = _log?.Text ?? "";
            SuspendLayout();
            var old = Controls.Cast<Control>().ToList();
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            BuildUi();
            _log.Text = logText;
            ResumeLayout();
        }

        private void OpenEventsFolder()
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Advanced Combat Tracker", "Config", "SDSOrigin.events");
            try { Directory.CreateDirectory(dir); System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); }
            catch (Exception ex) { Write(L.F("ERRO: {0}", ex.Message)); }
        }

        private CheckBox Check(string text, bool value, Action<bool> changed)
        {
            var c = new CheckBox { Text = text, Checked = value, AutoSize = true };
            c.CheckedChanged += (s, e) => { if (_loadingUi) return; changed(c.Checked); _cfg.Save(); };
            return c;
        }

        private void SyncUi()
        {
            if (_showOverlay == null) return;
            _loadingUi = true;
            _showOverlay.Checked = _overlay.Visible;
            _perHero.Checked = _cfg.PerHero;
            _locked.Checked = _cfg.Locked;
            _clickThrough.Checked = _cfg.AltOnly;
            _opacity.Value = Math.Max(30, Math.Min(100, (int)Math.Round(_cfg.Opacity * 100)));
            _theme.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Names, Theme.Get(_cfg.Theme).Name));
            _language.SelectedIndex = Math.Max(0, Array.IndexOf(L.Languages, L.Language));
            _loadingUi = false;
        }

        private void RefreshStatus()
        {
            if (_engine == null) return;
            if (_clickThrough.Checked != _cfg.AltOnly) SyncUi();
            _events?.Tick(DateTime.Now);
            CheckCaptureHealth();
            string me;
            int fights;
            lock (_combat.Sync) { me = _combat.MyId.HasValue ? _combat.MyName : "?"; fights = _combat.History.Count; }
            _status.Text =
                L.F("Captura: {0}   Servidor: {1}   Chave: {2}   Você: {3}", _capture?.Describe ?? L.T("parada"), _engine.Server ?? L.T("aguardando tráfego do jogo"),
                    _engine.KeyConfirmed ? "OK" : L.T("aprendendo..."), me) + "\r\n" +
                L.F("Pacotes: {0:N0}   Mensagens: {1:N0}   Golpes: {2:N0}   Erros: {3:N0}   Lutas: {4}", _engine.Packets, _engine.Messages, _engine.Hits, _engine.ParseErrors, fights) +
                (Interlocked.Read(ref _dropped) > 0 ? "   " + L.F("Descartados (fila cheia): {0:N0}", Interlocked.Read(ref _dropped)) : "");
        }

        private void Write(string s)
        {
            var line = $"{DateTime.Now:HH:mm:ss} {s}\r\n";
            if (_logPath != null) lock (_logLock) { try { File.AppendAllText(_logPath, line); } catch { } }
            if (_log == null) return;
            if (_log.InvokeRequired) { try { _log.BeginInvoke(new Action(() => AppendLog(line))); } catch { } }
            else AppendLog(line);
        }

        /// <summary>Acrescenta ao log da aba guardando só os últimos LogMaxChars caracteres.</summary>
        private void AppendLog(string line)
        {
            if (_log.TextLength + line.Length > LogMaxChars)
            {
                var keep = _log.Text.Substring(Math.Max(0, _log.TextLength - LogMaxChars / 2));
                var nl = keep.IndexOf('\n');
                _log.Text = nl >= 0 ? keep.Substring(nl + 1) : keep;
                _log.SelectionStart = _log.TextLength;
            }
            _log.AppendText(line);
        }
    }
}
