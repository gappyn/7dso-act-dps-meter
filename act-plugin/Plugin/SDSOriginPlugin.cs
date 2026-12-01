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
    /// Captura passiva (raw socket do Windows ou Npcap) -> decodifica -> modelo de lutas -> ACT + overlay.
    /// </summary>
    public sealed class SDSOriginPlugin : UserControl, IActPluginV1
    {
        private const string Zone = "Seven Deadly Sins: Origin";

        private Label _pluginLabel, _status;
        private TextBox _log, _name;
        private CheckBox _showOverlay, _perHero, _locked, _clickThrough, _feedAct;
        private NumericUpDown _idle;
        private TrackBar _opacity;
        private ComboBox _theme, _captureMode, _language;

        private Settings _cfg;
        private Combat _combat;
        private Overlay _overlay;
        private IPacketSource _capture;
        private HistoryStore _history;
        private int _loadedFights;
        private DateTime _captureStarted;
        private bool _fellBack, _warnedFirewall;
        private static readonly string[] CaptureModes = { "Automático", "Raw Socket", "Npcap" };
        private Engine _engine;
        private Thread _worker;
        private volatile bool _running;
        private readonly BlockingCollection<(DateTime, byte[])> _queue = new BlockingCollection<(DateTime, byte[])>(50000);
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private bool _loadingUi;
        private string _logPath;
        private readonly object _logLock = new object();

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
            _engine.HitDecoded += OnHit;
            _engine.Spawned += s => { lock (_combat.Sync) _combat.OnSpawn(s); };
            _engine.RosterDecoded += r =>
            {
                lock (_combat.Sync) _combat.OnRoster(r);
                Write(L.F("jogadores: {0}", string.Join(", ", r.Values)));
            };
            _engine.MeIdentified += id => { lock (_combat.Sync) _combat.OnMe(id); _cfg.MyActorId = id.ToString(); _cfg.Save(); };

            _running = true;
            _worker = new Thread(Work) { IsBackground = true, Name = "7DSO parser" };
            _worker.Start();
            try
            {
                StartCapture(_cfg.CaptureMode);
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

        /// <summary>
        /// Automático: raw socket do Windows (sem instalar nada); se ele falhar ou não receber
        /// nada do jogo em 30 s, troca para o Npcap (se instalado). Raw Socket / Npcap: só o modo escolhido.
        /// </summary>
        private void StartCapture(string mode)
        {
            StopCapture();
            _fellBack = false; _warnedFirewall = false;
            if (mode == "Npcap") { StartNpcap(); return; }
            try
            {
                var raw = new RawSocketCapture();
                Hook(raw);
                raw.Start();
                _capture = raw;
                _captureStarted = DateTime.Now;
                Write(L.T("captura: Raw Socket do Windows (não precisa do Npcap)"));
            }
            catch (Exception ex)
            {
                Write(L.F("raw socket falhou: {0}", ex.Message));
                if (mode == "Automático" && NpcapCapture.IsInstalled) { _fellBack = true; StartNpcap(); }
                else throw new InvalidOperationException(L.T("captura não iniciou. Rode o ACT como administrador") +
                                                         L.T(NpcapCapture.IsInstalled ? " ou use o modo Npcap." : " ou instale o Npcap (npcap.com)."));
            }
        }

        private void StartNpcap()
        {
            var n = new NpcapCapture();
            Hook(n);
            n.Start();
            _capture = n;
            _captureStarted = DateTime.Now;
            Write(L.T("captura: Npcap"));
        }

        private void Hook(IPacketSource src)
        {
            src.Log += Write;
            src.Ip4Packet += (t, ip) => _queue.TryAdd((t, ip));
        }

        private void StopCapture()
        {
            try { _capture?.Dispose(); } catch { }
            _capture = null;
        }

        /// <summary>Raw socket aberto mas sem nada do jogo: quase sempre é o Firewall do Windows.</summary>
        private void CheckCaptureHealth()
        {
            if (_capture != null && _capture.GamePackets > 0 && _overlay.Warning != null) _overlay.Warning = null;   // voltou a receber
            if (!(_capture is RawSocketCapture raw) || raw.GamePackets > 0) return;
            if ((DateTime.Now - _captureStarted).TotalSeconds < 30 || !GameRunning()) return;
            if (_cfg.CaptureMode == "Automático" && !_fellBack && NpcapCapture.IsInstalled)
            {
                Write(L.T("raw socket não recebeu nada do jogo em 30 s (provável firewall); trocando para Npcap."));
                _fellBack = true;
                StopCapture();
                try { StartNpcap(); } catch (Exception ex) { Write("Npcap: " + ex.Message); }
            }
            else if (!_warnedFirewall)
            {
                _warnedFirewall = true;
                _overlay.Warning = L.T("A captura não está recebendo nada do jogo (provável firewall).");
                _overlay.WarningButton = L.T("Liberar firewall");
                _overlay.WarningAction = AllowFirewall;
                Write(L.T("raw socket não recebeu nada do jogo em 30 s. Clique em 'Liberar ACT no firewall' ou instale o Npcap."));
            }
        }

        private static bool GameRunning()
        {
            try { return System.Diagnostics.Process.GetProcessesByName("SevenDeadlySins_Origin-Win64-Shipping").Length > 0; }
            catch { return false; }
        }

        /// <summary>Cria (ou recria) a regra de entrada do ACT no Firewall do Windows.</summary>
        private void AllowFirewall()
        {
            try
            {
                var exe = Application.ExecutablePath;
                const string rule = "ACT 7DS Origin";
                var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
                    $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & " +
                    $"netsh advfirewall firewall add rule name=\"{rule}\" dir=in action=allow program=\"{exe}\" enable=yes")
                { Verb = "runas", UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
                using (var p = System.Diagnostics.Process.Start(psi)) p?.WaitForExit(15000);
                Write(L.F("regra do firewall criada para {0}. Reiniciando a captura.", exe));
                _overlay.Warning = null;
                StartCapture(_cfg.CaptureMode);
            }
            catch (Exception ex) { Write("firewall: " + ex.Message); }
        }

        public void DeInitPlugin()
        {
            try { ActGlobals.oFormActMain.BeforeLogLineRead -= OnLogLine; } catch { }
            _uiTimer.Stop();
            _running = false;
            StopCapture();
            _queue.CompleteAdding();
            _worker?.Join(1000);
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
            Classified c;
            lock (_combat.Sync) c = _combat.Apply(h);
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
                        swing = c.Ability.Contains("Ataque") ? (int)SwingTypeEnum.Melee : (int)SwingTypeEnum.NonMelee;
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

            _showOverlay = Check(L.T("Mostrar overlay (Ctrl+Shift+M)"), _cfg.OverlayVisible, v => { if (v) _overlay.Show(); else _overlay.Hide(); _cfg.OverlayVisible = v; });
            _perHero = Check(L.T("Uma linha por herói"), _cfg.PerHero, v => { _cfg.PerHero = v; lock (_combat.Sync) _combat.PerHero = v; _overlay.Refresh2(); });
            _locked = Check(L.T("Travar posição do overlay"), _cfg.Locked, v => { _cfg.Locked = v; _overlay.Invalidate(); });
            _clickThrough = Check(L.T("Overlay clicável só segurando ALT (Ctrl+Shift+L)"), _cfg.AltOnly, v => { _cfg.AltOnly = v; _overlay.ApplyClickThrough(); });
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
            _captureMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            _captureMode.Items.AddRange(CaptureModes.Select(L.T).ToArray());
            _captureMode.SelectedIndex = Math.Max(0, Array.IndexOf(CaptureModes, _cfg.CaptureMode));
            _captureMode.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingUi || _captureMode.SelectedIndex < 0) return;
                _cfg.CaptureMode = CaptureModes[_captureMode.SelectedIndex];
                _cfg.Save();
                try { StartCapture(_cfg.CaptureMode); } catch (Exception ex) { Write(L.F("ERRO: {0}", ex.Message)); }
            };
            capRow.Controls.Add(_captureMode);
            var fw = new Button { Text = L.T("Liberar ACT no firewall"), AutoSize = true };
            fw.Click += (s, e) => AllowFirewall();
            capRow.Controls.Add(fw);
            panel.Controls.Add(capRow);

            var btnRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            var newFight = new Button { Text = L.T("Encerrar luta"), AutoSize = true };
            newFight.Click += (s, e) => _overlay.EndFight();
            var resetPos = new Button { Text = L.T("Recentralizar overlay"), AutoSize = true };
            resetPos.Click += (s, e) => { _overlay.Bounds = new Rectangle(200, 200, 400, 260); _overlay.Show(); _cfg.Save(); };
            var forget = new Button { Text = L.T("Esquecer chave"), AutoSize = true };
            forget.Click += (s, e) => { try { File.Delete(_engine.KeyFile); } catch { } Write(L.T("chave apagada; será reaprendida ao reiniciar o plugin.")); };
            btnRow.Controls.AddRange(new Control[] { newFight, resetPos, forget });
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
            CheckCaptureHealth();
            string me;
            int fights;
            lock (_combat.Sync) { me = _combat.MyId.HasValue ? _combat.MyName : "?"; fights = _combat.History.Count; }
            _status.Text =
                L.F("Captura: {0}   Servidor: {1}   Chave: {2}   Você: {3}", _capture?.Describe ?? L.T("parada"), _engine.Server ?? L.T("aguardando tráfego do jogo"),
                    _engine.KeyConfirmed ? "OK" : L.T("aprendendo..."), me) + "\r\n" +
                L.F("Pacotes: {0:N0}   Mensagens: {1:N0}   Golpes: {2:N0}   Erros: {3:N0}   Lutas: {4}", _engine.Packets, _engine.Messages, _engine.Hits, _engine.ParseErrors, fights);
        }

        private void Write(string s)
        {
            var line = $"{DateTime.Now:HH:mm:ss} {s}\r\n";
            if (_logPath != null) lock (_logLock) { try { File.AppendAllText(_logPath, line); } catch { } }
            if (_log == null) return;
            if (_log.InvokeRequired) { try { _log.BeginInvoke(new Action(() => _log.AppendText(line))); } catch { } }
            else _log.AppendText(line);
        }
    }
}
