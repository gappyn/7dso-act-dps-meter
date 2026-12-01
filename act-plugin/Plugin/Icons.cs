using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace SDSOrigin.Act
{
    /// <summary>
    /// Ícones dos heróis lidos de uma pasta (ex.: Lancelot.png). Sem arquivo, o overlay
    /// usa as iniciais na cor do herói. A arte do jogo não vem junto com o plugin:
    /// cada um coloca seus próprios ícones na pasta.
    /// </summary>
    public static class Icons
    {
        public static string Dir;
        private static readonly Dictionary<string, Image> Cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private static readonly string[] Exts = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
        private static DateTime _scanned;

        public static int Count
        {
            get { Rescan(); lock (Cache) return Cache.Values.Count(v => v != null); }
        }

        public static Image Get(string hero)
        {
            if (string.IsNullOrEmpty(hero) || Dir == null) return null;
            Rescan();
            lock (Cache)
            {
                if (Cache.TryGetValue(hero, out var img)) return img;
                img = Load(hero);
                Cache[hero] = img;
                return img;
            }
        }

        /// <summary>Relê a pasta a cada 10 s (para pegar ícones adicionados com o ACT aberto).</summary>
        private static void Rescan()
        {
            if ((DateTime.Now - _scanned).TotalSeconds < 10) return;
            _scanned = DateTime.Now;
            lock (Cache)
            {
                foreach (var img in Cache.Values) img?.Dispose();
                Cache.Clear();
                if (Dir == null || !Directory.Exists(Dir)) return;
                foreach (var f in Directory.GetFiles(Dir).Where(f => Exts.Contains(Path.GetExtension(f).ToLowerInvariant())))
                {
                    var hero = Path.GetFileNameWithoutExtension(f);
                    if (!Cache.ContainsKey(hero)) Cache[hero] = Load(hero);
                }
            }
        }

        private static Image Load(string hero)
        {
            foreach (var ext in Exts)
            {
                var f = Path.Combine(Dir, hero + ext);
                if (!File.Exists(f)) continue;
                try
                {
                    // copia para a memória: não deixa o arquivo travado
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var tmp = Image.FromStream(fs)) return new Bitmap(tmp);
                }
                catch (Exception) { return null; }
            }
            return null;
        }

        public static void OpenFolder()
        {
            if (Dir == null) return;
            Directory.CreateDirectory(Dir);
            var readme = Path.Combine(Dir, "LEIA-ME README.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme,
                    "Coloque aqui uma imagem por herói, com o nome do herói: Lancelot.png, Elizabeth.png, Gowther.png...\r\n" +
                    "Put one image per hero here, named after the hero: Lancelot.png, Elizabeth.png, Gowther.png...\r\n" +
                    "PNG/JPG, quadrada (ex. 64x64). / PNG/JPG, square (e.g. 64x64).\r\n");
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Dir + "\""); } catch { }
            _scanned = DateTime.MinValue;
        }
    }
}
