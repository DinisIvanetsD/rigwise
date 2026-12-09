# Gaming Center: plano técnico

Estado: **plano**. Nada disto está implementado.

## Objetivo

Uma área "Jogos" que junta o que a Rigwise já faz espalhado por várias abas e acrescenta o que falta. Durante e
depois de cada jogo deve mostrar FPS, tempos de frame, picos e a causa provável, sem nunca tocar no processo do jogo.

## O que já existe e se reaproveita

| Peça | Ficheiro | Faz |
|---|---|---|
| Captura de frames | `Core/Benchmark/FrameCapture.cs` | Corre o PresentMon 2.6 (ETW) só para o PID do jogo |
| Estatísticas | `Core/Benchmark/FrameStats.cs`, `FpsVerdict.cs` | Média, 1% low, comparação antes/depois |
| Deteção de jogos | `Core/Gaming/GameCatalog.cs`, `GameMonitor.cs` | Reconhece o jogo e a sessão |
| Rede no jogo | `Core/Gaming/GameTraffic.cs`, `LiveLatency.cs` | Ping e jitter ao servidor do jogo |
| Crashes | `Core/Gaming/GameCrashes.cs` | Crashes do jogo nos registos do Windows |
| Replay | `MainWindow.Replay.cs`, `MainWindow.Recorder.cs` | Gráfico da sessão, quedas e o que gastava na altura |
| Overlay | `GameOverlay.xaml` | Janela por cima, sem injeção |

## Regras para não ser apanhado pelo anti-cheat

1. **Nunca injetar nem ler a memória do jogo**: sem DLL, sem hooks de DirectX/Vulkan, sem `OpenProcess` com
   acesso de leitura ou escrita à memória. O FPS vem só do ETW (PresentMon), que é o que o Windows já regista.
2. **O overlay é uma janela à parte** (WPF, `Topmost`, transparente a cliques). Não desenha dentro do jogo, por
   isso não funciona em ecrã inteiro exclusivo. Diz-se isso ao utilizador em vez de o contornar.
3. **Não se mexe em prioridades nem afinidade do processo do jogo** enquanto ele corre. Alguns anti-cheats
   (Vanguard, EasyAntiCheat, BattlEye) desconfiam disso. Os ajustes ficam antes de abrir o jogo e são reversíveis
   pelo histórico de alterações, como hoje.
4. **Os drivers do sistema ficam fora do caminho do jogo.** O PawnIO e o LibreHardwareMonitor só se usam fora de
   sessões de jogos protegidos. Lista de exclusão por executável (ex.: `VALORANT-Win64-Shipping.exe`).
5. **Tudo local.** Nada é enviado para fora do PC.

## Fases

### Fase 1: juntar o que existe (sem código novo de captura)
- Página "Jogos" com a lista de jogos detetados, a última sessão de cada um (FPS médio, 1% low, ping) e a ligação
  para o replay.
- Mover para lá a "Análise de jogos" e o teste de FPS antes/depois.
- Testes: agregação por jogo a partir das sessões já gravadas.

### Fase 2: tempos de frame a sério
- Gráfico de tempos de frame (ms) e não só de FPS, com as quedas marcadas.
- Mais campos do PresentMon: `MsBetweenDisplayChange`, `MsGPUBusy` e `MsGPULatency` (2.x). Com eles distingue-se
  "falta de CPU" de "falta de GPU" e dá-se a causa mais provável.
- Testes: dados de CSV gravados de sessões reais (sem inventar números).

### Fase 3: perfis por jogo
- Por jogo: plano de energia, Modo de Jogo do Windows e apps a fechar, aplicados antes de abrir e desfeitos no fim.
- Tudo passa pelo `ChangeLog` (Desfazer), como os ajustes atuais.

### Fase 4: comparação entre sessões
- "Depois de atualizar o driver, o 1% low caiu 18%": cruza as sessões com a cronologia (`Timeline`) de drivers e
  atualizações, como já se faz para os crashes.

## Riscos e perguntas em aberto

- **O PresentMon precisa de administrador ou do grupo "Performance Log Users"** (`PerfLogAccess.cs` já trata
  disto). Sem isso, não há FPS. A app deve dizer isso, nunca mostrar 0.
- **Os jogos em ecrã inteiro exclusivo não mostram o overlay.** A alternativa honesta é ver o resumo no fim da
  sessão.
- **O PresentMon vai com a app** (`tools/`, licença MIT da Intel). É preciso acompanhar as versões novas.
