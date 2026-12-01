using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SDSOrigin.Core
{
    public struct SkillInfo
    {
        public string Hero;      // "Lancelot", ou "Geral" para o que não é de herói
        public string Label;     // "Skill Q", "Tag", "Burst de Fogo"...
        public bool IsHero;      // nome segue o padrão herói_arma_slot
        public override string ToString() => Hero + ": " + Label;
    }

    /// <summary>Nomes legíveis a partir dos códigos internos do jogo.</summary>
    public static class Names
    {
        private static readonly Regex Grade = new Regex(@"^grade_\d+_", RegexOptions.Compiled);
        private static readonly Regex Slot = new Regex(@"_(normalatk|aerialatk|chargeatk|skill|passive|common)(?=_|$)", RegexOptions.Compiled);
        private static readonly TextInfo Ti = CultureInfo.InvariantCulture.TextInfo;

        private static readonly (string key, string pt)[] Elements =
        {
            ("fire", "Fogo"), ("ice", "Gelo"), ("thunder", "Raio"), ("wind", "Vento"), ("earth", "Terra"),
            ("light", "Luz"), ("dark", "Trevas"), ("water", "Água"), ("holy", "Sagrado"),
        };
        private static readonly (string key, string pt)[] Dots =
        {
            ("burn", "Queimadura"), ("bleed", "Sangramento"), ("poison", "Veneno"), ("shock", "Choque"),
            ("curse", "Maldição"), ("corrosion", "Corrosão"), ("freeze", "Congelamento"), ("frostbite", "Congelamento"),
        };
        private static readonly (string key, string pt)[] Gear =
        {
            ("epwp", "Arma"), ("epeq", "Equipamento"), ("eplb", "Limite"), ("epar", "Armadura"),
            ("epacc", "Acessório"), ("epset", "Conjunto"),
        };

        public static SkillInfo Skill(string raw)
        {
            var s = Grade.Replace((raw ?? "").ToLowerInvariant(), "");
            var m = Slot.Match(s);
            if (m.Success)
            {
                var prefix = s.Substring(0, m.Index);
                var hero = prefix.Split('_')[0];
                bool isHero = prefix.Contains("_") && hero.Length >= 3 && hero.All(char.IsLetter);
                var rest = s.Substring(m.Index + 1);
                var label = SlotLabel(rest);
                if (isHero) return new SkillInfo { Hero = Cap(hero), Label = label, IsHero = true };
                if (!hero.Any(char.IsDigit)) return new SkillInfo { Hero = Cap(prefix.Replace('_', ' ')), Label = label };
                return new SkillInfo { Hero = L.T("Monstro"), Label = label };
            }
            var p0 = s.Split('_');
            if (p0[0].All(char.IsDigit))                       // skill de monstro: '50303305_summon_h_02'
            {
                var words = p0.Skip(1).Where(x => !x.All(char.IsDigit) && !Regex.IsMatch(x, @"^(p\d+|h\d*)$"));
                return new SkillInfo { Hero = L.T("Monstro"), Label = Cap(string.Join(" ", words)) };
            }
            return new SkillInfo { Hero = L.T("Geral"), Label = Special(s) };
        }

        private static string SlotLabel(string rest)
        {
            var p = rest.Split('_');
            bool heal = p.Contains("heal");
            string l;
            switch (p[0])
            {
                case "normalatk": l = L.T("Ataque básico"); break;
                case "aerialatk": l = L.T("Ataque aéreo"); break;
                case "chargeatk": l = L.T("Ataque carregado"); break;
                case "passive": l = L.T("Passiva"); break;
                case "common":
                    l = L.T(rest.Contains("justavoidance") ? "Esquiva perfeita" : rest.Contains("avoidance") ? "Esquiva" : "Comum");
                    break;
                case "skill":
                    var k = p.Length > 1 ? p[1] : "";
                    l = k == "tag" ? "Tag" : k == "rmb" ? L.T("Especial (RMB)") : k == "just" ? L.T("Contra-ataque")
                        : k.Length == 1 ? "Skill " + k.ToUpperInvariant() : "Skill " + k;
                    if (p.Length > 2 && p[2] == "just") l += L.T(" (perfeita)");
                    break;
                default: l = Cap(rest.Replace('_', ' ')); break;
            }
            return heal && !l.Contains(L.T(" (cura)").Trim(' ', '(', ')')) ? l + L.T(" (cura)") : l;
        }

        private static string Special(string s)
        {
            var p = s.Split('_');
            if (s.Contains("burstactivation") || s.Contains("burst"))
                return L.F("Burst de {0}", Element(p));
            if (p[0] == "combine") return L.F("Combo {0}", Element(p));
            if (p.Contains("tickdam")) return L.F("Dano contínuo ({0})", Lookup(p, Dots) ?? Element(p));
            if (p[0] == "sadebuff") return L.F("Efeito: {0}", Lookup(p, Dots) ?? Cap(Regex.Replace(p.ElementAtOrDefault(1) ?? "", @"\d+$", "")));
            var gear = Gear.FirstOrDefault(g => g.key == p[0]);
            if (gear.key != null) return L.T(gear.pt) + ": " + Cap(string.Join(" ", p.Skip(1).Where(x => !Regex.IsMatch(x, @"^lv\d+$"))));
            if (p[0] == "pet") return L.F("Pet {0}", Cap(p.ElementAtOrDefault(1) ?? ""));
            return Cap(s.Replace('_', ' '));
        }

        private static string Element(string[] p) => Lookup(p, Elements) ?? L.T("elemento");

        private static string Lookup(string[] p, (string key, string pt)[] table)
        {
            foreach (var x in p)
                foreach (var (key, pt) in table)
                    if (x.StartsWith(key)) return L.T(pt);
            return null;
        }

        /// <summary>
        /// 'c05_23_common_mon_orlian_warrior_002' -> "Orlian Warrior";
        /// 'dungeon_gluttonyboss_galand_001' -> "Galand" (chefe).
        /// </summary>
        public static (string name, bool boss) Monster(string code)
        {
            var p = (code ?? "").ToLowerInvariant().Split('_').ToList();
            bool boss = p.Any(x => x.Contains("boss"));
            while (p.Count > 1 && p[p.Count - 1].All(char.IsDigit)) p.RemoveAt(p.Count - 1);

            int cut = p.LastIndexOf("mon");
            if (cut < 0) cut = p.FindLastIndex(x => x.EndsWith("boss"));
            if (cut < 0) cut = p.FindLastIndex(x => x == "common" || x == "obj");
            var words = p.Skip(cut + 1).Where(x => !x.All(char.IsDigit)).ToList();
            if (words.Count == 0) words = p.Where(x => !x.All(char.IsDigit)).ToList();

            var outp = words.Select(w => w.StartsWith("elite") && w.Length > 5 ? "elite " + w.Substring(5) : w);
            return (Cap(string.Join(" ", outp)), boss);
        }

        public static string Cap(string s) => string.IsNullOrWhiteSpace(s) ? s : Ti.ToTitleCase(s.Trim());
    }
}
