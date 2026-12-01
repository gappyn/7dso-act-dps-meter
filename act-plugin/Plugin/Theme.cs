using System.Collections.Generic;
using System.Drawing;

namespace SDSOrigin.Act
{
    /// <summary>
    /// Paleta e fontes do overlay. "Jogo (escuro)" e "Jogo (claro)" seguem o menu do
    /// 7DS Origin: cabeçalho azul-marinho com títulos dourados em serifa, filete dourado,
    /// corpo creme (claro) ou marinho (escuro) e destaque em azul real.
    /// </summary>
    public sealed class Theme
    {
        public string Name;
        public bool Light;

        // janela e cabeçalho
        public Color Window, Border, HeaderTop, HeaderBottom, HeaderText, HeaderDim, Gold, GoldLine;
        // corpo
        public Color Body, Card, CardBorder, Text, Dim, ColHead, ColHeadText, RowSelf, RowHover, Total, TotalText;
        // controles
        public Color Button, ButtonText, ButtonHover, Selected, Accent, Danger, Live, Wait;
        // barras: opacidade da cor do herói no início / fim do degradê
        public int BarAlphaStart, BarAlphaEnd;
        public Color BarText;
        // abas
        public Dictionary<string, Color> Tab;
        // fontes: títulos em serifa como no jogo
        public string TitleFont, BodyFont, NameFont;   // NameFont: nomes, abas e itens de menu (serifa nos temas do jogo)
        public int BorderWidth = 1;                     // moldura (o painel claro do jogo tem moldura marinho grossa)

        public static readonly string[] Names = { "Jogo (escuro)", "Jogo (claro)", "Clássico" };

        public static Theme Get(string name)
        {
            switch (name)
            {
                case "Jogo (claro)": return GameLight();
                case "Clássico": return Classic();
                default: return GameDark();
            }
        }

        private static Color C(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));

        /// <summary>Marinho do cabeçalho do menu do jogo, corpo marinho, ouro e azul real.</summary>
        public static Theme GameDark() => new Theme
        {
            Name = "Jogo (escuro)", Light = false,
            Window = C(0x1B1F30), Border = C(0x3A4060),
            HeaderTop = C(0x343957), HeaderBottom = C(0x262A42), HeaderText = C(0xE6D3A0), HeaderDim = C(0xB8B3A0),
            Gold = C(0xD4B46A), GoldLine = C(0xB8954D),
            Body = C(0x1E2235), Card = C(0x272C44), CardBorder = C(0x363C5A),
            Text = C(0xEDEEF5), Dim = C(0x9AA0BC), ColHead = C(0x22263B), ColHeadText = C(0xC9B582),
            RowSelf = Color.FromArgb(60, 120, 140, 255), RowHover = Color.FromArgb(40, 255, 255, 255),
            Total = C(0x262A42), TotalText = C(0xE6D3A0),
            Button = C(0x31375A), ButtonText = C(0xE7E8F2), ButtonHover = C(0x414A78),
            Selected = Color.FromArgb(90, 92, 112, 230), Accent = C(0x6E83F2), Danger = C(0xD9534F),
            Live = C(0x6FD08C), Wait = C(0xE2B55C),
            BarAlphaStart = 200, BarAlphaEnd = 95, BarText = C(0xFFFFFF),
            Tab = new Dictionary<string, Color> { ["DPS"] = C(0xE0675A), ["HEAL"] = C(0x6CC487), ["TANK"] = C(0x6E83F2) },
            TitleFont = "Georgia", BodyFont = "Segoe UI", NameFont = "Georgia",
        };

        /// <summary>Como o painel do menu: creme, cartões brancos, texto marinho, azul real e ouro.</summary>
        public static Theme GameLight() => new Theme
        {
            Name = "Jogo (claro)", Light = true,
            Window = C(0xE9EBF0), Border = C(0x2B3048), BorderWidth = 3,
            HeaderTop = C(0x353A58), HeaderBottom = C(0x272B45), HeaderText = C(0xE6D3A0), HeaderDim = C(0xC7C2AE),
            Gold = C(0xB8954D), GoldLine = C(0xC9A85E),
            Body = C(0xECEEF2), Card = C(0xF7F8FA), CardBorder = C(0xD5D9E3),
            Text = C(0x2B3150), Dim = C(0x7A8099), ColHead = C(0xE1E4EC), ColHeadText = C(0x3F55C8),
            RowSelf = Color.FromArgb(70, 65, 87, 208), RowHover = Color.FromArgb(30, 43, 49, 80),
            Total = C(0xDDE1EA), TotalText = C(0x2B3150),
            Button = C(0xDDE1EA), ButtonText = C(0x2B3150), ButtonHover = C(0xCBD1E0),
            Selected = Color.FromArgb(70, 65, 87, 208), Accent = C(0x4157D0), Danger = C(0xD64545),
            Live = C(0x2E9E5B), Wait = C(0xC08A1E),
            BarAlphaStart = 150, BarAlphaEnd = 60, BarText = C(0x1F2440),
            Tab = new Dictionary<string, Color> { ["DPS"] = C(0xC9463A), ["HEAL"] = C(0x2E9E5B), ["TANK"] = C(0x4157D0) },
            TitleFont = "Georgia", BodyFont = "Segoe UI", NameFont = "Georgia",
        };

        /// <summary>O visual anterior (escuro neutro, sem serifa).</summary>
        public static Theme Classic() => new Theme
        {
            Name = "Clássico", Light = false,
            Window = C(0x14161C), Border = C(0x30333D),
            HeaderTop = C(0x20232C), HeaderBottom = C(0x20232C), HeaderText = C(0xFFFFFF), HeaderDim = C(0x969CAA),
            Gold = C(0x969CAA), GoldLine = C(0x30333D),
            Body = C(0x14161C), Card = C(0x1A1C24), CardBorder = C(0x2A2D38),
            Text = C(0xFFFFFF), Dim = C(0x969CAA), ColHead = C(0x1A1C24), ColHeadText = C(0x969CAA),
            RowSelf = Color.FromArgb(40, 255, 255, 255), RowHover = Color.FromArgb(30, 255, 255, 255),
            Total = C(0x20232C), TotalText = C(0xFFFFFF),
            Button = C(0x262932), ButtonText = C(0xFFFFFF), ButtonHover = C(0x363A46),
            Selected = Color.FromArgb(70, 214, 82, 66), Accent = C(0x4E88DC), Danger = C(0xD65242),
            Live = C(0x60C86E), Wait = C(0xDEAA46),
            BarAlphaStart = 190, BarAlphaEnd = 90, BarText = C(0xFFFFFF),
            Tab = new Dictionary<string, Color> { ["DPS"] = C(0xD65242), ["HEAL"] = C(0x5CBE62), ["TANK"] = C(0x4E88DC) },
            TitleFont = "Segoe UI", BodyFont = "Segoe UI", NameFont = "Segoe UI",
        };
    }
}
