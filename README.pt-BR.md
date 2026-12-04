# Medidor de DPS para Seven Deadly Sins: Origin (plugin do ACT, beta)

Plugin para o **Advanced Combat Tracker (ACT)** que mostra dano, cura e dano recebido num overlay estilo MMO.

🇺🇸 [Read in English](README.md) · O plugin vem em inglês; troque em **Menu › Language › Português**.

## ⚠️ Leia antes
É um **beta** e um projeto de fã não oficial, sem vínculo com a Netmarble. Ferramentas de terceiros podem violar os Termos de Uso do jogo, então **use por sua conta e risco**. Atualizações do jogo podem quebrar o plugin. Ferramentas de IA foram usadas no desenvolvimento. Não use o plugin para constranger outros jogadores.

## O que faz
Lê passivamente o tráfego de rede do jogo, sem mexer na memória nem nos arquivos dele, e mostra DPS, cura e dano recebido por jogador ou herói, com detalhes por habilidade, histórico de lutas e gráfico. A captura usa o **pktmon**, que já vem no Windows 10 (2004+) e 11, então não precisa instalar mais nada. Fora das masmorras o jogo não envia o nome dos outros jogadores, que aparecem como "Jogador 1234".

## Como instalar
1. Baixe o zip em [Releases](https://github.com/gappyn/7dso-act-dps-meter/releases).
2. Abra o `Advanced Combat Tracker.exe` (64 bits, não o `ACTx86.exe`) **como administrador**.
3. Em ACT › Plugins, adicione o `SDSOriginPlugin.dll`.
4. Jogue em janela ou tela cheia sem borda. Segure **ALT** para clicar no overlay e use **Ctrl+Shift+M** para mostrar ou esconder.

Se nada aparecer, abra a aba **7DS Origin** no ACT e clique em **Reiniciar captura**.
