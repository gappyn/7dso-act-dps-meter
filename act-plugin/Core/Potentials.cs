using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SDSOrigin.Core
{
    /// <summary>
    /// Potencial de cada herói de cada jogador: o maior "grade_N_" já visto no nome das skills dele. A tabela do jogo
    /// (DefaultSkillWeaponTypeTable, Potential_Level) troca a skill por essa versão no potencial N. Sem skill assim, fica 0.
    /// </summary>
    public sealed class Potentials
    {
        private static readonly Regex Grade = new Regex(@"^(?:grade|garde)_(\d+)_", RegexOptions.Compiled);
        private readonly Dictionary<string, int> _best = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // as que vão para o arquivo
        private string _path;

        /// <summary>Lê o arquivo (jogador TAB herói TAB potencial) e passa a gravar nele.</summary>
        public void Load(string path)
        {
            _path = path;
            try
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path))
                {
                    var i = line.LastIndexOf('\t');
                    if (i <= 0 || !int.TryParse(line.Substring(i + 1), out var n)) continue;
                    var key = line.Substring(0, i);
                    _best[key] = n; _keep.Add(key);
                }
            }
            catch (Exception) { }
        }

        /// <param name="who">nome do jogador ("*" = você)</param>
        /// <param name="keep">grava em disco (só você e quem tem nome: "Jogador 1234" muda de dono entre sessões)</param>
        /// <returns>o maior potencial visto desse herói (0 = nenhum)</returns>
        public int See(string who, string hero, string skill, bool keep)
        {
            var key = who + "\t" + hero;
            _best.TryGetValue(key, out var best);
            bool changed = false;
            if (skill != null && skill.StartsWith("g", StringComparison.Ordinal))      // só "grade_"/"garde_": poupa o regex a cada golpe
            {
                var m = Grade.Match(skill);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > best) { _best[key] = best = n; changed = true; }
            }
            // também grava quando o jogador só ganhou nome depois de o potencial já ter sido visto
            if (keep && best > 0 && (_keep.Add(key) || changed)) Save();
            return best;
        }

        private void Save()
        {
            if (_path == null) return;
            try { File.WriteAllLines(_path, _keep.Select(k => k + "\t" + _best[k])); }
            catch (Exception) { }
        }
    }
}
