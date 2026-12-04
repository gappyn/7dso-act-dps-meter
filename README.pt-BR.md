# Medidor de DPS — Seven Deadly Sins: Origin (plugin do ACT)

Plugin para o **Advanced Combat Tracker (ACT)** que mostra dano, cura e dano recebido do 7DS Origin num overlay estilo MMORPG.

🇺🇸 [Read in English](README.md) · O plugin vem em inglês; troque em **Menu › Language › Português**.

## ⚠️ Avisos
- **Projeto não oficial**, sem vínculo com a Netmarble ou com os donos de *The Seven Deadly Sins*.
- Ferramentas de terceiros podem violar os Termos de Uso do jogo. **Use por sua conta e risco**; nenhuma garantia contra banimento.
- Atualizações do jogo podem quebrar o plugin a qualquer momento.
- Nomes de outros jogadores fora de dungeon não são enviados pelo jogo e aparecem como "Jogador 1234".
- Não use o plugin para expor ou constranger outros jogadores.
- Ferramentas de IA foram usadas no desenvolvimento deste projeto.

## Como funciona
- Lê **passivamente** o tráfego de rede do jogo (não mexe no processo, memória ou arquivos do jogo).
- Captura pelo **pktmon**, o monitor de pacotes que já vem no Windows 10 (2004+) e 11: vê o tráfego **antes do firewall** e não instala nada (ACT de 64 bits).
- Decodifica os golpes, separa por jogador/herói/skill e envia ao ACT e ao overlay.
- Abas **DPS / HEAL / TANK**, encontros por tempo sem dano, histórico de lutas (mantido ao reiniciar o ACT) e temas **Jogo (escuro)**, **Jogo (claro)** e **Clássico**.
- Copiar o resultado para o chat/Discord, esconder nomes dos outros, escolher/ordenar colunas e ordenar clicando no cabeçalho, DPS dos últimos 10 s e gráfico da luta por segundo.
- Ícones dos heróis: coloque suas próprias imagens (ex. `Lancelot.png`) na pasta de ícones (Menu › Pasta de ícones); sem elas o overlay mostra as iniciais.

## Uso rápido
1. Instale o ACT e rode-o **como administrador** (necessário para a captura).
2. ACT › Plugins › adicione `SDSOriginPlugin.dll`.
   - Use o `Advanced Combat Tracker.exe` (64 bits), não o `ACTx86.exe`: o pktmon só existe em 64 bits.
   - Se não aparecer nada do jogo: aba **7DS Origin** › **Reiniciar captura**.
3. Jogue em modo janela/tela cheia sem bordas. **Segure ALT** para clicar no overlay; **Ctrl+Shift+M** mostra/esconde.

## Estrutura
- `act-plugin/Core` — captura, decodificação e modelo das lutas.
- `act-plugin/Plugin` — plugin do ACT, overlay e temas.
- `act-plugin/Replay` — testa uma captura `.pcap` sem o jogo.


