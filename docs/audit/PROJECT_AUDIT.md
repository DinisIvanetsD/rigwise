# Auditoria do projeto — Rigwise 0.12.1

Data: 2026-12-09 · Ramo: `feature/dashboard-redesign` (commit `a018872`, um commit de docs à frente de `rigwise/main` em `d1cafec`).
Tudo o que está aqui foi confirmado no código. Onde só as docs o afirmam, diz-se.

## Estrutura

| Projeto | Papel | Tamanho |
|---|---|---|
| `src/Rigwise.Core` (net10.0-windows) | Toda a lógica: diagnóstico, ajustes, rede, drivers, recuperação, FPS, instalador/atualizador | ~19 000 linhas C# + `Util/en.json` (2 127 traduções) |
| `src/Rigwise.App` (WPF) | Interface: `MainWindow.xaml` (2 661 linhas) + 20 ficheiros parciais `MainWindow.*.cs` | ~8 500 linhas |
| `src/Rigwise.Cli` | Consola de desenvolvimento/diagnóstico (`diag`, `tweaks`, `net`, `recover`, `timeline`, ...) | 447 linhas |
| `tests/Rigwise.Tests` (xUnit) | 384 testes, todos a passar (base medida em 2026-12-09, 6 s) | 28 ficheiros |
| `build/` | `publish.ps1`, `i18n.py` (wrap/extract/missing), `Test-All.ps1`, `Test-Recovery.ps1` | |
| `.github/workflows` | `ci.yml` (build+testes em push/PR; ZIP em `main`), `release.yml` (tag `v*` → Release com ZIP; SignPath opcional) | |

Dependências: LibreHardwareMonitorLib 0.9.6 (temperaturas AMD/Intel, CPU via PawnIO), System.Management (WMI), PresentMon (FPS, externo).

## Infraestrutura transversal (confirmada)

- **Processos**: `Util/Shell.RunAsync` tem tempo limite e `CancellationToken`, e mata a árvore do processo. `Shell.PowerShellAsync` **não** aceita `CancellationToken` (só tempo limite). Os scripts vão em `-EncodedCommand`; o texto do utilizador passa por `Shell.Quote` (trata também as aspas curvas).
- **WMI**: `Util/Wmi.Query` com tempo limite do WMI e cancelamento entre resultados. `Wmi.Each` sem tempo limite engole todos os erros.
- **Elevação**: `Util/Admin` (`IsElevated`, `RestartElevated`, `Require`). A app corre sem admin e reabre-se elevada quando é preciso.
- **Histórico/Undo**: `History/ChangeLog` (`history.json`, 2 000 entradas, escrita atómica `.tmp` + `Move`) com `UndoKind` por tipo. `Optimization/SnapshotStore` (`snapshots.json`) guarda o estado original de cada ajuste. `History/Timeline` junta o ChangeLog com os registos do Windows.
- **Definições**: `Settings/AppSettings` (`settings.json`).
- **Registo de erros**: só na App (`App.Log` → `%LOCALAPPDATA%\Rigwise\error.log`, roda a 1 MB). O Core não regista; muitos `catch { }` silenciosos.
- **Tradução**: `Loc.T` com o português como chave e `en.json`. `python build/i18n.py missing` → `0 sem tradução de 2127`.
- **Simulação**: `Simulation.Guard` antes de cada ação que muda o PC; só usada pelos testes (a app já não a expõe).

## Dados em disco (`%LOCALAPPDATA%\Rigwise`)

`history.json`, `snapshots.json`, `settings.json`, `fps.json`, `game-session.json`, `error.log`, gravações (`recordings/`, `replays/`), drops da ligação. Relatórios HTML em `Documentos\Rigwise`.
Só `history.json` e `fps.json` são escritos de forma atómica; só `fps.json` guarda um ficheiro estragado à parte (`.bad`).

## Instalador e atualizador

- `Updates/Installer`: instalação por utilizador em `%LOCALAPPDATA%\Programs\Rigwise`, atalhos, chave `Uninstall` em HKCU, cópia guiada por `files.txt` (recusa `..` e caminhos absolutos). Desinstalação por script `cmd` depois de a app fechar.
- `Updates/Updater`: GitHub Releases de `DinisIvanetsD/rigwise`; só HTTPS em `github.com`/`githubusercontent.com`; compara tamanho e SHA-256 (`digest` da API); confirma a versão do exe dentro do ZIP; aplica com `robocopy` num script que espera a app fechar.
- Sem *rollback*: se o `robocopy` falhar a meio, a pasta fica com ficheiros de duas versões e o script não verifica o código de saída.

## Build e testes (base)

- `dotnet test --artifacts-path <temp>`: 384/384, 1 aviso `WFAC010` (definições de DPI no `app.manifest`; é o sítio certo para WPF — aviso do analisador de WinForms).
- CI corre build + testes em `windows-latest`. A Release corre os testes antes de publicar e recusa tag ≠ versão do exe.

## Problemas encontrados (resumo; detalhes em SECURITY_REVIEW e ARCHITECTURE_REVIEW)

| # | Prioridade | Problema | Onde |
|---|---|---|---|
| P1 | Segurança | Reverter o plano de energia passa um valor de `snapshots.json` (editável sem admin) ao `powercfg` como admin sem validar | `Optimization/TweakTypes.cs` `PowerPlanTweak.RevertAsync` |
| P2 | Alterações erradas ao Windows | `snapshots.json` escrito sem atomicidade; se ficar estragado, a leitura devolve vazio e o próximo "aplicar" grava o estado **já alterado** como original, e o anterior perde-se | `Optimization/Tweak.cs` `SnapshotStore` |
| P3 | Integridade de dados | `history.json` estragado → lista vazia → o próximo registo sobrescreve o ficheiro e perde o histórico todo | `History/ChangeLog.cs` |
| P4 | Integridade de dados | `settings.json` escrito sem atomicidade; estragado → definições de fábrica em silêncio | `Settings/AppSettings.cs` |
| P5 | Cancelamento | `Shell.PowerShellAsync` não aceita `CancellationToken` | `Util/Shell.cs` |
| P6 | Instalação | Script de atualização não verifica o `robocopy` nem guarda a versão anterior | `Updates/Updater.cs` `PrepareFromZip` |
| P7 | Segurança (risco aceite) | Ajuste "Excluir as caches de vídeo do antivírus" põe exclusões do Defender em pastas de `%APPDATA%` (graváveis pelo utilizador) | `TweakCatalog` `video.defender_exclusions` |
| P8 | Política | O modo jogo pausa o Windows Update (pausa oficial, 4 h, reposta no fim; opção `PauseUpdatesWhilePlaying`, ligada por defeito) | `Gaming/GameSession.cs` |
| P9 | i18n | `DiagnosticsEngine` reporta `"A verificar: …"` sem `Loc.T` | `Diagnostics/DiagnosticsEngine.cs` |
| P10 | Arquitetura | `MainWindow` é uma classe parcial de ~6 000 linhas sem ViewModels por ecrã | `src/Rigwise.App` |
