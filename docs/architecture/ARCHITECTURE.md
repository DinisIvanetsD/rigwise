# Arquitetura do Rigwise

## Camadas

```
Rigwise.App (WPF)  ──►  Rigwise.Core  ◄──  Rigwise.Cli (consola de desenvolvimento)
   MainWindow.*.cs              Diagnostics, Optimization, History, Network, Hardware, Storage,
   ViewModels                   Security, Recovery, Gaming, Benchmark, Updates, Util
                                     │
                                     ▼
                     Windows: Shell (processos), Wmi, Reg, EventLog, LibreHardwareMonitor
```

Regras:

- **Toda a lógica no Core.** A App só mostra e pede confirmação. Uma funcionalidade nova entra primeiro no Core, com testes, e com uma entrada na CLI quando ajuda a testá-la à mão.
- **Um caminho por sistema** (não duplicar): processos → `Util/Shell`; WMI → `Util/Wmi` (com tempo limite); registo → `Util/Reg`; elevação → `Util/Admin`; histórico → `History/ChangeLog`; o que mudou no PC → `History/Timeline`; GPU → `Hardware/GpuMonitor`; textos → `Loc.T` + `Util/en.json`; ficheiros JSON → `Util/JsonFile`.
- **Mudar o PC** = `Simulation.Guard` → (se preciso) `Admin.Require` → guardar o estado anterior → aplicar → `ChangeLog.Record` com o `UndoKind` certo. A UI pede confirmação antes (`SafetyConfirm`/`FixAction.ConfirmText`).
- **Só leitura** (diagnóstico, Centro de segurança): implementar `IDiagnosticCheck` e devolver `Finding`. Uma leitura que falhou devolve `Unverified = true`, nunca "está bem".

## Modelo uniforme de resultado — avaliação e decisão

Hoje coexistem: `Finding` (diagnóstico), `string` (mensagem de `FixAction.Run` e `ChangeLog.UndoAsync`), `bool` (reverter), exceções (`InvalidOperationException` com mensagem para o utilizador, `UnauthorizedAccessException` de `Admin.Require`, `OperationCanceledException`, `TimeoutException` do `Wmi`), e `ShellResult` (código −1 = tempo limite).

O plano pede `Success / PartialSuccess / Failed / Unsupported / Unavailable / Cancelled / Timeout / RequiresElevation`. Decisão:

- **Não se cria um tipo global agora.** Migrar ~200 pontos de chamada era uma reescrita disfarçada, e a App já trata as exceções num só sítio (`RunActionAsync`/`DispatcherUnhandledException`). O mapeamento é este e fica como contrato:

| Estado | Como se exprime hoje |
|---|---|
| Success | retorno normal (mensagem `✓ …`) |
| PartialSuccess | retorno normal com contagens (ex.: `BackupResult.Failed > 0`, `RevertAllAsync().Errors`) |
| Failed | `InvalidOperationException` com mensagem traduzida |
| Unsupported | `Finding` `Severity.Info` + texto "não se aplica a este PC"; `Tweak.IsAppliedAsync() == null` |
| Unavailable | `Finding.Unverified = true`; sensores `null` |
| Cancelled | `OperationCanceledException` (propaga sempre; nunca é engolida) |
| Timeout | `TimeoutException` (`Wmi.Query`) ou `ShellResult.ExitCode == -1` |
| RequiresElevation | `UnauthorizedAccessException` de `Admin.Require`; `FixAction.RequiresAdmin` |

- **Nas funcionalidades novas de só leitura** usa-se um enum local quando um `Finding` não chega. Exemplo: `Security/SecurityCenter` usa `ProtectionState { Protected, AtRisk, NotSupported, Unknown, NeedsAdmin }`, que distingue "incompatível" (NotSupported) de "vulnerável" (AtRisk) e de "não deu para ler" (Unknown / NeedsAdmin).

## Modelo uniforme de sensores — avaliação e decisão

Já existem: `GpuSnapshot(When, …)` com `null` = leitura falhou e lista vazia = não há placa; `Dashboard.Freshness` (Fresh ≤ 12 s, Stale ≤ 30 s, Expired) para a idade; `CpuThermal` com a sua origem.

Proposta (não implementada nesta ronda; só quando houver um segundo consumidor que precise dela, ex.: análise de desempenho a longo prazo):

```csharp
public sealed record SensorReading(string Id, double? Value, string Unit, string Source, DateTime When, SensorState State);
public enum SensorState { Ok, Unavailable, Unsupported, NeedsAdmin, Error }
// idade = Dashboard.Age(When, now)
```

Regra que vale já: **nunca mostrar um valor inventado ou por defeito**; sem leitura mostra-se "—" e a razão.

## Concorrência e cancelamento

- Operações longas recebem `CancellationToken` e chamam `ct.ThrowIfCancellationRequested()` entre passos.
- `Shell.RunAsync` e (desde a Fase 3) `Shell.PowerShellAsync` matam o processo ao cancelar.
- `Wmi.Query` só interrompe entre resultados (limitação do WMI); usar sempre um tempo limite.
- Estado estático partilhado (`ChangeLog`, `SnapshotStore`, `AppSettings`) protegido por `lock`.
