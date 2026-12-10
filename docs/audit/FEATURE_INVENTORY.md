# Inventário de funcionalidades — Rigwise 0.12.1

Estados: IMPLEMENTED_AND_VERIFIED (código + testes + uso real documentado) · IMPLEMENTED_BUT_NEEDS_VALIDATION (código e testes, falta hardware/uso real) · PARTIALLY_IMPLEMENTED · NOT_IMPLEMENTED · BROKEN · DUPLICATED.
"Validado em hardware" só quando `docs/hardware-matrix-0.12.0.md` regista o teste real.

## Existentes

| Funcionalidade | Localização | Classes principais | Testes | Estado |
|---|---|---|---|---|
| Início / dashboard ao vivo | App `MainWindow.Home.cs`, `MainWindow.Dashboard.cs` | `Hardware/Dashboard`, `HardwareNames` | `DashboardTests` | IMPLEMENTED_AND_VERIFIED |
| Centro de saúde + pontuação | App `MainWindow.Health.cs` | `DiagnosticsEngine`, `Dashboard.HealthScore`, `Finding.Unverified` | `DashboardTests`, `MaintenanceTests` | IMPLEMENTED_AND_VERIFIED |
| Diagnóstico (recursos, disco, eventos, drivers, sistema, jogos) | `Core/Diagnostics/*Check.cs` | `IDiagnosticCheck` | `CrashDumpTests`, `StabilitySinceTests` | IMPLEMENTED_AND_VERIFIED |
| Ecrãs azuis / crash dumps | `Diagnostics/CrashDumps.cs` | `CrashDumps` | `CrashDumpTests` | IMPLEMENTED_AND_VERIFIED |
| Temperatura GPU NVIDIA | `Hardware/Sensors.cs`, `GpuMonitor.cs` | `GpuMonitor.Shared` | `DashboardTests` | IMPLEMENTED_AND_VERIFIED |
| Temperatura GPU AMD/Intel | `Hardware/LibreGpu.cs` | `LibreGpu` | — | IMPLEMENTED_BUT_NEEDS_VALIDATION (sem hardware AMD/Intel testado) |
| Temperatura/limitação CPU | `Hardware/CpuThermal.cs` | `CpuThermal` | — | IMPLEMENTED_BUT_NEEDS_VALIDATION (Intel com PawnIO verificado; AMD por validar) |
| Componentes / bateria | `Hardware/Components.cs`, `Battery.cs` | | `ComponentsTests` | IMPLEMENTED_AND_VERIFIED |
| Ajustes com snapshot e Undo | `Optimization/*` | `TweakEngine`, `SnapshotStore`, `TweakCatalog` | `SafetyRulesTests`, `SimulationTests` | IMPLEMENTED_AND_VERIFIED (ver P1/P2) |
| Programas de arranque | `Optimization/StartupManager.cs` | `StartupManager` | `SecurityTests` | IMPLEMENTED_AND_VERIFIED |
| Histórico + Undo | `History/ChangeLog.cs`, App `MainWindow.History.cs` | `ChangeLog`, `UndoKind` | `HistoryTests` | IMPLEMENTED_AND_VERIFIED (ver P3) |
| "O que mudou?" (linha do tempo) | `History/Timeline.cs`, App `MainWindow.Timeline.cs` | `Timeline.Suspects` | `TimelineTests` | IMPLEMENTED_AND_VERIFIED |
| Recuperar da Reciclagem (Undo) | `History/RecycleBin.cs` | | `RecoveryTests` | IMPLEMENTED_AND_VERIFIED |
| Ponto de restauro antes de ajustes | `Optimization/Tweak.cs` `CreateRestorePointAsync` | | — | PARTIALLY_IMPLEMENTED (só criar; não lista nem gere) |
| Rede: ping, DNS, rota, bufferbloat, QoS, NIC, portas, vigia de quebras | `Core/Network/*` | `PingTester`, `DnsChanger`, `RouteAnalyzer`, `NicTuning`, `ConnectionWatcher`, `PortUsage` | `GamingTests`, `SecurityTests` | IMPLEMENTED_AND_VERIFIED |
| Bloqueio de anúncios (hosts) | `Network/HostsBlocker.cs` | | `HostsTests` | IMPLEMENTED_AND_VERIFIED |
| Drivers (problemas, ofertas, instalação assinada) | `Core/Drivers/*` | `DriverManager`, `DriverDownloads.SignerMatches` | `DriverTests`, `SecurityTests` | IMPLEMENTED_AND_VERIFIED |
| Modo jogo (sessão, QoS, pausa de updates, suspensão de torrents) | `Gaming/GameSession.cs`, `GameMonitor.cs` | | `GamingTests`, `SecurityTests` | IMPLEMENTED_AND_VERIFIED |
| Crashes de jogos / verificação de ficheiros | `Gaming/GameCrashes.cs` | | `GameCrashTests` | IMPLEMENTED_AND_VERIFIED |
| FPS (PresentMon), antes/depois, veredito | `Core/Benchmark/*`, App `MainWindow.Fps.cs` | `FrameCapture`, `FpsHistory`, `FpsVerdict` | `FpsTests`, `FpsHistoryTests`, `FpsCardTests` | IMPLEMENTED_AND_VERIFIED |
| Gravador de problemas / Replay | `Monitoring/ProblemRecorder.cs`, `SessionReplay.cs` | `RecordingAnalyzer` | `RecorderTests`, `ReplayTests`, `MonitoringTests` | IMPLEMENTED_AND_VERIFIED |
| Monitor de recursos (fugas de memória) | `Monitoring/ResourceMonitor.cs` | | `MonitoringTests` | IMPLEMENTED_AND_VERIFIED |
| RAM: teste, teste físico, estabilizador, lista badmemory | `Core/Memory/*` | `RamTester`, `PhysicalRamTester`, `BadMemoryList` | `MonitoringTests` (parcial) | IMPLEMENTED_BUT_NEEDS_VALIDATION (lista badmemory não testada com RAM avariada real) |
| Armazenamento: limpeza, pastas, duplicados, apps, saúde dos discos | `Core/Storage/*` | `QuickCleanup`, `FolderAdvisor`, `DuplicateFinder`, `AppInventory`, `DiskHealth` | `StorageToolsTests`, `SafetyRulesTests`, `DiskTests` | IMPLEMENTED_AND_VERIFIED |
| Cópia de segurança (manual) | `Storage/Backup.cs`, App `MainWindow.Backup.cs` | `Backup.Run` | — | PARTIALLY_IMPLEMENTED (sem agendamento; sem testes) |
| Recuperação de ficheiros (NTFS/FAT/exFAT/carving) | `Core/Recovery/*` | `NtfsScanner`, `FatScanner`, `ExFatScanner`, `Carver` | `RecoveryFsTests`, `RecoveryTests` | IMPLEMENTED_AND_VERIFIED |
| Apps: winget (instalar/atualizar), bloat do Windows | `Core/Apps/*` | `Winget`, `WindowsBloat` | `AppsTests` | IMPLEMENTED_AND_VERIFIED |
| Manutenção automática + notificações | `Maintenance/MaintenanceRunner.cs`, App `MainWindow.Background.cs` | | `MaintenanceTests` | IMPLEMENTED_AND_VERIFIED |
| Relatório HTML (imprimir/PDF pelo browser) | `Reports/ReportBuilder.cs` | | `PrivacyTests` (redação) | IMPLEMENTED_AND_VERIFIED |
| Instalador por utilizador | `Updates/Installer.cs` | | `InstallUpdateTests` | IMPLEMENTED_AND_VERIFIED |
| Atualizador ZIP + SHA-256 | `Updates/Updater.cs` | | `InstallUpdateTests`, `SecurityTests` | IMPLEMENTED_AND_VERIFIED (sem rollback, P6) |
| PT/EN | `Util/Loc.cs`, `en.json` | | `LocTests` | IMPLEMENTED_AND_VERIFIED |
| Escala 200 % | App | | — | IMPLEMENTED_BUT_NEEDS_VALIDATION (100–175 % verificados) |
| CLI | `src/Rigwise.Cli` | | `CliTests`: não existe | PARTIALLY_IMPLEMENTED (ferramenta de desenvolvimento, sem testes) |

Duplicações: nenhuma encontrada entre sistemas (GPU passa sempre por `GpuMonitor`; histórico só por `ChangeLog`; elevação só por `Admin`).

## Pedidas no plano mestre (estado à data da auditoria)

| Funcionalidade | Base existente a expandir | Estado |
|---|---|---|
| Security Center | `DiagnosticsEngine` (como verificação nova) | NOT_IMPLEMENTED |
| Restore Point Manager | `TweakEngine.CreateRestorePointAsync`, `UndoKind.RestorePoint` | PARTIALLY_IMPLEMENTED |
| Long-Term Performance Analytics | `PcMetrics` (antes/depois), `ProblemRecorder` | NOT_IMPLEMENTED |
| Advanced Process Manager | `ResourceMonitor` | NOT_IMPLEMENTED |
| Windows Update Center | `SystemCheck` (reinício pendente), `Timeline` (updates instalados) | NOT_IMPLEMENTED |
| Peripheral Manager | `Components`, `DriverManager` | NOT_IMPLEMENTED |
| Wi-Fi Analyzer | `Network/*` | NOT_IMPLEMENTED |
| Services Manager | — | NOT_IMPLEMENTED |
| Backup Scheduler | `Storage/Backup` | NOT_IMPLEMENTED |
| Complete PC Inventory | `ReportBuilder`, `PcSummary.Redact`, `Components` | PARTIALLY_IMPLEMENTED (HTML sem inventário completo; sem JSON) |
| Smart Notification Center | `MainWindow.Background.Notify`, `AppSettings.NotifiedKeys` | PARTIALLY_IMPLEMENTED |
| Multi-PC Manager | — | NOT_IMPLEMENTED |

O estado final, depois das fases 3–4, está em `FINAL_FEATURE_STATUS.md`.
