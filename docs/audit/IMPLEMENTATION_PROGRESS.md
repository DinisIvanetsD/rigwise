# Progresso — Plano mestre Rigwise

Retomável. Atualizado no fim de cada fase. Base: `feature/dashboard-redesign`, 384 testes a passar antes de começar.

Divisão de trabalho (pedida pelo utilizador, 2026-12-09):
1. **Opus 5.5** — Fases 1–3 (auditoria, arquitetura, correções).
2. **Opus 5.5** — Security Center + Restore Point Manager.
3. **Sonnet 5.5** — resto das funcionalidades da Fase 4 (sessão própria).
4. **Opus 5.5** — revisão de segurança/arquitetura/auditoria final (Fases 6–9).

## Fase 1 — Auditoria ✅
`docs/audit/PROJECT_AUDIT.md`, `FEATURE_INVENTORY.md`, `ARCHITECTURE_REVIEW.md`, `SECURITY_REVIEW.md`. 10 problemas (P1–P10), 6 de segurança (S1–S6).

## Fase 2 — Arquitetura ✅
`docs/architecture/ARCHITECTURE.md`, `DATA_STORAGE.md`, `SECURITY_MODEL.md`. Decisão: não criar tipo de resultado global (mapeamento documentado); modelo de sensores só quando houver 2.º consumidor; sem BD.

## Fase 3 — Correções ✅ (a validar testes)
| Problema | Correção | Teste |
|---|---|---|
| P2/P3/P4 integridade JSON | `Util/JsonFile` (escrita atómica; estragado→`.bad`; ilegível→não grava por cima). Aplicado a `SnapshotStore`, `ChangeLog`, `AppSettings` | `JsonFileTests` (4) |
| P1/S1 plano de energia | `PowerPlanTweak.RevertAsync` valida GUID antes do `powercfg` elevado | `SecurityTests.Power_plan_revert_refuses_a_non_guid` (3) |
| P5 cancelamento | `Shell.PowerShellAsync` aceita `CancellationToken` | — (parâmetro opcional) |
| P9 i18n | `DiagnosticsEngine` com `Loc.T`; 2 chaves novas em `en.json`; `i18n missing`=0 | `LocTests` cobre |

Não corrigidos nesta ronda (risco baixo, decisão do dono): S2 (badmemory), S3 (exclusões Defender — recomendado subir a `Risk.High`), S5 (scripts em %TEMP%), P6 (rollback do atualizador — documentado), P10 (monolito do MainWindow — regra para o futuro).

## Fase 4 — Funcionalidades novas
- [x] **Security Center** (Opus) — `Core/Security/SecurityCenter.cs` (só leitura: Defender, firewall por perfil, Secure Boot, TPM, BitLocker, UAC, Windows Update; score que ignora NotSupported; `ProtectionState` distingue incompatível/vulnerável/desconhecido). UI: aba `SecurityTab`, nav "security", `MainWindow.Security.cs`, VM `SecurityItemVm`. CLI `security`. Testes `SecurityCenterTests` (10).
- [x] **Restore Point Manager** (Opus) — `Core/Security/RestorePoints.cs` (listar com parse puro, criar com admin+confirmação, abrir rstrui; nunca restaura sozinho). UI no fundo da aba Segurança. CLI `restore`. Testes em `SecurityCenterTests`.
- [x] **3. Análise de desempenho a longo prazo** (Sonnet) — `Core/Monitoring/MetricsLog.cs` (JSONL por dia em `metrics/`, 30 dias, valores impossíveis → null, resumo 24 h/7 d/30 d, CSV). UI `AnalyticsTab`, `MainWindow.Analytics.cs` (amostra arranca em `StartupWorkAsync`). CLI `analytics`. Testes `MetricsLogTests`.
- [x] **4. Gestor de processos avançado** — `Core/Monitoring/ProcessManager.cs` (snapshot + `Diff` puro com verificação de PID reutilizado; terminar só com confirmação, recusa protegidos, verifica nome+hora de início, `ChangeLog` `ChangeKind.Process`; nunca chama malware por consumo). UI `ProcessesTab`, `MainWindow.Processes.cs` (3 s). CLI `processes`. Testes `ProcessManagerTests`.
- [x] **5. Centro do Windows Update** — `Core/Diagnostics/WindowsUpdateCenter.cs` (só leitura via COM: histórico, última procura/instalação, pausa, reinício pendente, suspeitos de crash via `Timeline`; só abre as Definições — nunca instala nem reinicia). `SystemCheck.RebootPending()` público. UI `UpdatesTab`, `MainWindow.WindowsUpdate.cs`. CLI `wu`. Testes `WindowsUpdateCenterTests`.
- [x] **6. Gestor de periféricos** — `Core/Hardware/Peripherals.cs` (WMI PnPSignedDriver/PnPEntity, `Classify`/`Build` puros, erros explicados por `DriverManager.Explain`, agora público). UI `PeripheralsTab`, `MainWindow.Peripherals.cs`. CLI `peripherals`. Testes `PeripheralsTests`.
- [x] **7. Analisador de Wi-Fi** — `Core/Network/WifiAnalyzer.cs` (`netsh` EN/PT, canais, melhor canal 2,4 GHz, ping ao router, conselhos). UI `WifiTab`, `MainWindow.Wifi.cs`. CLI `wifi`. Testes `WifiAnalyzerTests`.
- [x] **8. Gestor de serviços** — `Core/Services/ServiceManager.cs` (lista protegida: wuauserv, UsoSvc, WaaSMedicSvc, BITS, WinDefend, mpssvc, BFE…; críticos com aviso; nome validado por regex; `Guard → confirmação → Admin.Require → ChangeLog(UndoKind.Service)`; desfazer valida nome e modo). UI `ServicesTab`, `MainWindow.Services.cs`. CLI `services`. Testes `ServiceManagerTests` (+ `ServiceManagerSimulationTests` em `history`).
- [x] **9. Agendador de cópias** — `Core/Storage/BackupSchedule.cs` (tarefa `\Rigwise\Backup` com `schtasks`, arg `--backup`; `ChangeLog(UndoKind.ScheduledTask)`; desfazer só aceita essa tarefa; `IsOverdue`). `App.xaml.cs` trata `--backup` sem janela. UI no cartão de cópia das Definições (`MainWindow.Backup.cs`). Testes `BackupScheduleTests` (+ simulação).
- [x] **10. Inventário completo** — `Core/Reports/Inventory.cs` (HTML escapado + JSON; PDF pelo browser; `PcSummary.RedactSensitive` tira utilizador, nome do PC, e-mail, MAC, chave de produto; ID = hash de 12 car. do MachineGuid; `Parse` valida e limita a 5 MB). UI `InventoryTab`, `MainWindow.Inventory.cs`. CLI `inventory`. Testes `InventoryTests`.
- [x] **11. Centro de notificações** — `Core/Maintenance/NotificationCenter.cs` (`Decide` puro: desligadas, assunto silenciado, repetida por chave+cooldown, jogo aberto, horas de silêncio — as importantes furam só estas; registo `notifications.json` com 100 entradas). `Notify` em `MainWindow.Background.cs` passa sempre pelo centro (categorias crash/rede/manutenção/atualização); avisos novos no timer de 30 min: cópia atrasada e proteções em risco. `AppSettings`: `NotifiedAt`, `MutedNotifyCategories`, `QuietWhileGaming`, `QuietHours/From/To`, `LastBackupOnDisk()`. UI `NotificationsTab` (área Definições), `MainWindow.Notifications.cs`. CLI `notifications`. Testes `NotificationCenterTests`.
- [x] **12. Multi-PC** — `Core/Reports/MultiPc.cs` (só importa JSON de inventário para `pcs/`; ID validado; só substitui por um mais recente; `Compare` com avisos; sem controlo remoto). UI no fundo da `InventoryTab`. CLI `pcs`. Testes `MultiPcTests`.

Estado no fim dos itens 3–12: **554 testes a passar**, `i18n missing` = 0. Dados novos em `%LOCALAPPDATA%\Rigwise`: `metrics/`, `pcs/`, `notifications.json`.

### Verificação no PC real (CLI só leitura, sem administrador) — erros encontrados e corrigidos
| Problema | Efeito | Correção | Teste |
|---|---|---|---|
| `function Try` nos scripts PowerShell (`try` é palavra reservada → erro de parse) | Windows Update e **todo o Centro de Segurança** davam "Não deu para ler" | renomeado para `Safe` em `WindowsUpdateCenter` e `SecurityCenter` | verificado com `rigwise-cli wu` / `rigwise-cli security` |
| Firewall: `Enabled` chega como enum `GpoBoolean` (1/0) no JSON | **falso alarme** "Firewall desligada" (e aviso semanal nas notificações) | `SecurityCenter.Bool` aceita 1/0 | `Firewall_enabled_as_enum_number_is_protected` |
| `Get-Tpm` sem admin devolve nulls | dizia "Este PC não tem TPM" com TPM 2.0 presente | null → Desconhecido; recurso ao dispositivo PnP "Trusted Platform Module" | `Tpm_unreadable_without_admin_is_not_called_absent` |
| `Confirm-SecureBootUEFI` precisa de admin | Secure Boot "Desconhecido" | recurso a `SecureBoot\State\UEFISecureBootEnabled`; `PEFirmwareType=1` → não suportado | `rigwise-cli security` |
| `Get-BitLockerVolume` sem admin: erro não terminante → `$null -eq 'On'` = falso | "não cifrado" sem ter lido | `-ErrorAction Stop` + recurso a `System.Volume.BitLockerProtection` (1/2) | `rigwise-cli security` |
| Política `NoAutoUpdate` ausente → exceção → null | Windows Update "Desconhecido" | ausente = ligado | `rigwise-cli security` |
| Histórico do Windows Update repete a mesma instalação | linhas duplicadas | `DistinctBy(When, Title)` | `rigwise-cli wu` |
| Bluetooth: perfis de cada aparelho (`BTHENUM\{GUID}_…`, `BTHLEDEVICE\…`) e raiz das impressoras | ~15 linhas de ruído nos Periféricos | só `BTHENUM\DEV_`/`BTHLE\DEV_`; ignora `SWD\PRINTENUM\PRINTQUEUES` | `PeripheralsTests` (IDs reais) |
| Cópia agendada grava `LastBackup` noutro processo | a app aberta apagava a hora ao gravar | `AppSettings.Save` mantém a hora mais recente do disco | `Saving_keeps_a_newer_backup_time_written_by_the_scheduled_task` |

Confirmados certos: `services` (protegidos/críticos marcados), `processes`, `wifi` (rádio desligado por software = "Off").

Capturas das 8 abas novas feitas (`Rigwise.exe --screenshots <pasta> --only <Aba>Tab`). Corrigido o que se viu: horas de silêncio cortadas ("23:0"), caixas de pesquisa de Processos/Serviços sem texto de ajuda, suspeitos de ecrã azul soltos fora de cartão no Windows Update, Wi-Fi desligado sem indicação do que fazer, "0 threads" quando não dá para ler. Os Periféricos aparecem em "A procurar…" na captura (o WMI demora mais do que os 2,5 s da captura); a lista foi confirmada pela CLI.

### Ações reais testadas no PC (sem simulação, histórico à parte, programa descartável no scratchpad)
- Terminar processo: termina o certo; uma linha antiga (hora de arranque diferente = PID reutilizado) não mata nada; recusa `csrss`; fica no Histórico.
- Agendar cópia: `schtasks` cria `\Rigwise\Backup` semanal ao domingo com o caminho certo e `--backup`; `ReadAsync` lê a próxima execução; Desfazer do Histórico apaga-a. Corrigido: apagar uma tarefa que já não existe dava erro (agora é sucesso). Novo: a linha do agendamento mostra o resultado da última execução (`LastRunText`, teste `Last_run_text_uses_the_backup_exit_codes`).
- `Rigwise.exe --backup` sem janela: copia, grava `LastBackup`, sai 0; sem destino sai 2.
- Serviços sem administrador: recusa antes do `sc.exe`; nunca desativa `wuauserv`; desfazer com nome inválido recusado.

- Serviços como administrador (UAC aceite pelo utilizador, só no `AxInstSV`): arrancar, parar, desativar e Desfazer do Histórico funcionam; o serviço ficou como estava (parado, manual). Mesmo como admin recusa desativar `wuauserv`; um desfazer com `WinDefend`/`disabled` não corre nenhum `sc` (o Defender ficou a correr, automático).

- Desfazer que pararia/desativaria um serviço protegido já não diz "reposto": devolve "Nada a repor…" sem correr nada (`Undo_that_would_stop_or_disable_a_protected_service_does_nothing_and_says_so`).

Estado: **556 testes**, i18n = 0. Todas as ações da Fase 4 testadas a sério no PC. Itens 3–12 fechados; segue-se a revisão Opus (Fases 5–9).

### Padrão para um ecrã novo só-leitura (seguir para os itens 3–12)
1. Core: classe em `src/Rigwise.Core/<Área>/` com um `ReadAsync(CancellationToken)` e um método **puro** (`Build`/`Parse`) que os testes chamam sem o PC. Leituras por `Shell`/`Wmi`/`Reg` com timeout; `OperationCanceledException` propaga; nunca valores inventados (estado "Desconhecido"/`null`).
2. CLI: um `case` novo em `src/Rigwise.Cli/Program.cs` que imprime o resultado.
3. Testes: ficheiro em `tests/Rigwise.Tests` que exercita o método puro (ok, vazio, erro, lixo).
4. UI: nav `RadioButton Tag="x"` + entrada em `Areas` (`MainWindow.Areas.cs`) + `TabItem x:Name="XTab"` (copiar o layout de `SecurityTab`) + código em `MainWindow.X.cs` com `Load…Async` chamado no handler de mudança de aba (`MainWindow.xaml.cs`, junto a `SecurityTab`). VM com brushes por `Palette.For/Soft`.
5. i18n: `python build/i18n.py missing` tem de dar 0 (chaves em `src/Rigwise.Core/Util/en.json`, a ordem preservada; o `{n:fmt}` faz parte da chave).
6. Alterações ao sistema: `Simulation.Guard` → confirmação na UI → `Admin.Require` → `ChangeLog.Record(..., UndoKind)`. Nunca desligar Defender/Firewall/UAC/Windows Update. Terminar processos/serviços só com confirmação; aviso nos críticos; nunca chamar malware por consumo.

## Fases 5–9 — por fazer (Opus faz 6/9 de revisão; 5/7/8 docs+UX)

## Notas de retoma
- Compilar/testar com app aberta: `dotnet test ... --artifacts-path <temp>`.
- Nada foi commitado nem enviado (regra do utilizador).
- Docs do antivírus (`docs/superpowers/.../antivirus-*`) nunca entram em commits.
