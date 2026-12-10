# Revisão de segurança — Rigwise 0.12.1

Modelo de ameaça principal: **um processo sem admin, do mesmo utilizador, tenta usar o Rigwise elevado para fazer algo como admin** (confused deputy), e **um download da internet adulterado**. A app corre sem admin por defeito e reabre-se elevada a pedido; os seus ficheiros de estado (`%LOCALAPPDATA%\Rigwise`) são graváveis pelo utilizador.

## Proteções confirmadas no código

| Proteção | Onde | Teste |
|---|---|---|
| Scripts PowerShell em `-EncodedCommand`; texto externo por `Shell.Quote` (inclui aspas curvas) | `Util/Shell.cs` | indireto |
| Backup do DNS validado (índice inteiro, IPs válidos) antes de correr como admin | `DnsChanger.RevertScript` | `SecurityTests` |
| Backup da placa de rede: só valores numéricos e chaves do catálogo | `NicTuning.SetAsync` | — |
| Sessão de jogo: só reabre apps de sincronização conhecidas, pelo `explorer` quando elevada; pausa de updates limitada no tempo; serviços em lista fixa | `GameSession.IsSyncApp`, `IsSafePauseValue` | `SecurityTests` |
| Undo do arranque só em chaves `StartupApproved` | `StartupManager.IsApprovedKey` | `SecurityTests` |
| Instaladores de drivers: assinatura Authenticode do fabricante exato | `DriverDownloads.SignerMatches` | `SecurityTests` |
| Atualizador: só HTTPS GitHub, tamanho + SHA-256, versão do exe no ZIP = anunciada | `Updater` | `SecurityTests`, `InstallUpdateTests` |
| Instalador: `files.txt` sem `..` nem caminhos absolutos; recusa copiar pastas do utilizador | `Installer.ManifestFiles`, `IsUserFolder` | `InstallUpdateTests` |
| Relatórios e pedidos de erro sem nome de utilizador | `PcSummary.Redact` | `PrivacyTests` |
| Nada é enviado sozinho (o relatório de erro abre o browser; a pessoa decide) | `App.ReportError` | — |

## Problemas

| # | Gravidade | Problema | Correção |
|---|---|---|---|
| S1 | Média | `PowerPlanTweak.RevertAsync` passa `state["active"]` de `snapshots.json` ao `powercfg /setactive` como admin, sem validar. Um processo sem admin pode acrescentar argumentos ao `powercfg` elevado (ex.: `/output` de relatórios para escrever ficheiros em pastas protegidas). | Fase 3: aceitar só um GUID (como já faz `GameSession`). Teste em `SecurityTests`. |
| S2 | Baixa | `BadMemoryList.RevertAsync` repõe uma lista de páginas vinda de `snapshots.json`: um processo sem admin podia fazer o admin isolar páginas de RAM arbitrárias (perda de memória útil, não execução). | Documentado. Mitigação possível: limitar ao número máximo que a app isola (`MaxBadPagesToIsolate`). Não corrigido nesta ronda. |
| S3 | Baixa (risco aceite, opt-in) | Ajuste `video.defender_exclusions` exclui do Defender pastas em `%APPDATA%`, graváveis por qualquer processo do utilizador. Não desliga o Defender, mas cria um sítio onde malware não é analisado. | Recomendação: subir para `Risk.High` e dizê-lo na descrição. Decisão do dono do produto. |
| S4 | Informação | O modo jogo usa a pausa oficial do Windows Update (4 h, reposta ao fechar o jogo, desligável em Definições). Não desativa o serviço `wuauserv`; para `BITS`/`DoSvc` e volta a arrancá-los. | Compatível com a regra "nunca desativar o Windows Update"; documentado. |
| S5 | Baixa | O script de atualização (`aplicar.cmd`) e o de desinstalação ficam em `%TEMP%` com nome previsível; um processo do mesmo utilizador podia trocá-los entre a escrita e a execução. Corre sem admin, por isso não há elevação. | Documentado. |
| S6 | Informação | `SnapshotStore` não tinha gravação atómica: um ficheiro estragado fazia a app gravar o estado já alterado como "original". | Fase 3 (ver `PROJECT_AUDIT` P2). |

## Regras de produto confirmadas

- Nenhum ajuste desliga Defender, Firewall, UAC ou Windows Update (procura por `DisableAntiSpyware`, `EnableLUA`, `Set-NetFirewallProfile`, `NoAutoUpdate`: zero resultados).
- Todas as ações que mudam o PC passam por `Simulation.Guard` (testado em `SimulationTests`) e a UI pede confirmação (`SafetyConfirm`, `FixAction.ConfirmText`).
