# Revisão da arquitetura — Rigwise 0.12.1

## O que está bem

- **Core sem WPF.** Toda a lógica está em `Rigwise.Core` e é testável sem janela; a CLI usa o mesmo Core.
- **Um caminho por sistema.** Processos por `Shell`, WMI por `Wmi`, elevação por `Admin`, histórico por `ChangeLog`, GPU por `GpuMonitor`, textos por `Loc.T`. Não há duplicações.
- **Mudanças reversíveis por desenho.** `Tweak` obriga a `IsAppliedAsync`/`CaptureAsync`/`ApplyAsync`/`RevertAsync`; o `SnapshotStore` guarda o estado original uma vez só (`PutIfMissing`).
- **"Não verificado" ≠ "está bem".** `Finding.Unverified` impede que um erro de leitura conte como saudável.
- **Ficheiros editáveis sem admin tratados como não confiáveis** antes de chegarem a código elevado (DNS, NIC, arranque, sessão de jogo) — com testes em `SecurityTests`.

## Pontos fracos

1. **Interface monolítica.** `MainWindow` é uma única classe parcial (≈6 000 linhas em 21 ficheiros) e um XAML de 2 661 linhas. Há ViewModels só para listas. Não se propõe reescrever: cada ecrã novo deve vir num ficheiro parcial próprio e com a lógica no Core.
2. **Estado global estático.** `ChangeLog`, `SnapshotStore`, `AppSettings.Current` e `GpuMonitor.Shared` são estáticos; os testes isolam-nos por variáveis de ambiente (`RIGWISE_*`) e coleções xUnit. `SnapshotStore` não tem essa variável (o caminho é fixo).
3. **Persistência inconsistente.** Cada ficheiro JSON tem o seu código de gravar/ler; só dois são atómicos e só um guarda o ficheiro estragado. → proposta: um `JsonStore` comum (ver `docs/architecture/DATA_STORAGE.md`).
4. **Resultados heterogéneos.** As operações devolvem `string` (mensagem), `bool`, tuplos, exceções ou `Finding`. Ver a avaliação do modelo uniforme em `docs/architecture/ARCHITECTURE.md`.
5. **Sensores sem metadados uniformes.** `GpuSensor` usa `int?`; `GpuMonitor` tem hora da leitura; `CpuThermal` tem a sua própria forma; não há "idade" nem "origem" uniformes. `Hardware/Freshness` já cobre parte (idade).
6. **Erros silenciosos no Core.** Muitos `catch { }` sem registo: correto para não bloquear o utilizador, mas impossível de diagnosticar. O `error.log` só existe na App.
7. **Cancelamento incompleto.** `Shell.RunAsync` e `Wmi.Query` aceitam `CancellationToken`; `Shell.PowerShellAsync` e `Wmi.Each` não.

## Recomendações (por ordem; nenhuma exige reescrita)

1. Gravação atómica + quarentena do ficheiro estragado em todos os JSON críticos (feito na Fase 3 para `snapshots.json`, `history.json`, `settings.json`).
2. `CancellationToken` em `Shell.PowerShellAsync` (feito na Fase 3, parâmetro opcional).
3. Funcionalidades novas como `IDiagnosticCheck` ou classes do Core com a sua própria entrada na CLI, para ganharem testes e UI do Centro de saúde sem mexer no `MainWindow`.
4. Adotar o modelo de resultado só nas funcionalidades novas e em código tocado (não migrar o antigo de uma vez).
