using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SDSOrigin.Act
{
    /// <summary>Configurações simples em chave=valor, na pasta Config do ACT.</summary>
    public sealed class Settings
    {
        public string MyName = "";                 // vazio = "You"/"Você" conforme o idioma
        public string Language = "English";        // English | Português
        public string MyActorId = "";          // seu id de ator, lembrado entre sessões
        public bool OverlayVisible = true, Locked, AltOnly = true, PerHero, FeedAct = true, Collapsed;
        public int X = 200, Y = 200, W = 400, H = 260;
        public double Opacity = 0.9;
        public int IdleSeconds = 10;
        public string Tab = "DPS";
        public string Theme = "Jogo (escuro)";       // Jogo (escuro) | Jogo (claro) | Clássico
        public int FontScale = 100;
        public bool HideNames, Onboarded;          // esconder nomes dos outros; dicas de primeiro uso já vistas
        public string View = "table";              // table | graph
        public string ColsDPS = "", ColsHEAL = "", ColsTANK = "";   // colunas escolhidas por aba (vazio = padrão)
        public string CaptureMode = "Automático";      // Automático | Raw Socket | Npcap                   // tamanho do texto em %
        public Dictionary<string, string> Renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private string _path, _namesPath;

        public static Settings Load(string dir)
        {
            var s = new Settings { _path = Path.Combine(dir, "SDSOrigin.ini"), _namesPath = Path.Combine(dir, "SDSOrigin.nomes.txt") };
            try
            {
                if (File.Exists(s._path))
                    foreach (var line in File.ReadAllLines(s._path))
                    {
                        var i = line.IndexOf('=');
                        if (i <= 0) continue;
                        var k = line.Substring(0, i).Trim();
                        var v = line.Substring(i + 1).Trim();
                        var f = typeof(Settings).GetField(k);
                        if (f == null) continue;
                        if (f.FieldType == typeof(string)) f.SetValue(s, v);
                        else if (f.FieldType == typeof(bool)) f.SetValue(s, v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase));
                        else if (f.FieldType == typeof(int) && int.TryParse(v, out var n)) f.SetValue(s, n);
                        else if (f.FieldType == typeof(double) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) f.SetValue(s, d);
                    }
                if (File.Exists(s._namesPath))
                    foreach (var line in File.ReadAllLines(s._namesPath))
                    {
                        var i = line.IndexOf('=');
                        if (i > 0) s.Renames[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch (Exception) { }
            s.Opacity = Math.Max(0.3, Math.Min(1.0, s.Opacity));
            return s;
        }

        public void Save()
        {
            try
            {
                var lines = typeof(Settings).GetFields()
                    .Where(f => f.FieldType == typeof(string) || f.FieldType == typeof(bool) || f.FieldType == typeof(int) || f.FieldType == typeof(double))
                    .Select(f =>
                    {
                        var v = f.GetValue(this);
                        var txt = v is bool b ? (b ? "1" : "0") : v is double d ? d.ToString(CultureInfo.InvariantCulture) : v?.ToString();
                        return f.Name + "=" + txt;
                    });
                File.WriteAllLines(_path, lines);
                File.WriteAllLines(_namesPath, Renames.Select(kv => kv.Key + "=" + kv.Value));
            }
            catch (Exception) { }
        }
    }
}
