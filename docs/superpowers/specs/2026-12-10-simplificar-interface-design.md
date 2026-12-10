# Simplificar a interface do Rigwise

## Porquê
O utilizador acha o design bonito mas confuso: páginas cheias, muito texto, nomes que não se percebem.
Quer a app o mais simples possível e a abrir mais depressa. As pessoas não leem.

## Objetivos
- Menu com 5 entradas: **Início · Jogos · Limpar e acelerar · Problemas · Mais**.
- Cada ecrã com uma ação principal e frases curtas (uma linha).
- Nada é apagado: as páginas avançadas passam para "Mais" (uma grelha de atalhos).
- Arranque mais rápido (medido antes/depois) e animação de abertura curta (~400 ms) que não atrasa.

## Não-objetivos
- Não se reescreve a lógica das funcionalidades (Core fica igual).
- Não muda o tema: escuro + azul #2878FF, sem roxo, WPF.

## Abordagens
1. **Menu de 5 + "Mais" (escolhida pelo utilizador).** Esconde o avançado sem o perder.
2. Um só ecrã com "Otimizar o PC" e o resto em Ferramentas: simples demais, esconde muito.
3. Manter o menu e só limpar páginas: o menu continuaria grande.

## Desenho
- **Cabeçalho:** sai "Bem-vindo de volta" e a linha CPU/RAM; fica o nome da página.
- **Início:** os 4 medidores (CPU, GPU, RAM, disco) + saúde + um botão principal. Saem os atalhos repetidos.
- **Jogos:** FPS + Rede (lag). O cartão "Modo jogo" passa a uma frase clara; textos longos encurtados.
- **Limpar e acelerar:** Otimização (escolher para quê → Aplicar), Espaço em disco, Arranque.
  A lista de ajustes fica atrás de "Ver ajustes".
- **Problemas** (era "Centro de saúde"/"Saúde"/"Analisar"): Diagnóstico, Estado (era Centro de saúde), Drivers, Teste de RAM.
  A página do Diagnóstico desliza toda (antes o topo ficava preso); "Gravar um problema" (o gráfico) vai para "Mais".
- **Mais:** grelha de atalhos para O meu PC (Componentes), Monitor, Processos, Desempenho, Periféricos, Inventário,
  Serviços, Apps, Segurança, Windows Update, Wi-Fi, Gravar um problema, Histórico, Avisos, Definições.
- **"Modo no Rio":** interpretado como o cartão **Modo jogo** da página Rede (escolha do construtor; o Monitor vai para "Mais").
- **Arranque:** adiar para depois de a janela aparecer o monitor, o dashboard (sensores), o vigia da ligação e a bandeja;
  ligar ReadyToRun na publicação. Medir até a janela ficar visível.
- **Animação:** a janela entra com fade + subida curta (~400 ms) ao aparecer.

## Fica para o construtor
Textos exatos, ícones dos atalhos, e o que cortar de cada página desde que a ação principal fique.
Manter PT/EN (`python build/i18n.py missing` = 0, `LocTests`) e os 559 testes.
