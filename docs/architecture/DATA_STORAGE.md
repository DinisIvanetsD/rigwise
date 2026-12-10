# Armazenamento de dados

Tudo em `%LOCALAPPDATA%\Rigwise` (por utilizador, gravável sem admin — por isso **não confiável** para código elevado; ver `SECURITY_MODEL.md`). Sem base de dados: os volumes são pequenos (milhares de registos), e JSON legível ajuda o suporte. Uma BD (SQLite) só se justifica quando houver séries temporais longas (ver "Análise a longo prazo").

| Ficheiro | Dono | Retenção | Escrita | Estragado |
|---|---|---|---|---|
| `history.json` | `ChangeLog` | últimos 2 000 registos | atómica (`JsonFile`) | vai para `.bad`; histórico novo |
| `snapshots.json` | `SnapshotStore` | até o ajuste ser revertido | atómica (`JsonFile`) | vai para `.bad`; **a app deixa de gravar até reiniciar** para não tomar o estado alterado como original |
| `settings.json` | `AppSettings` | — | atómica (`JsonFile`) | vai para `.bad`; definições de fábrica |
| `fps.json` | `FpsHistory` | limite próprio | atómica | vai para `.bad` |
| `game-session.json` | `GameSession` | apagado ao repor | direta | ignorado |
| `recordings/*.json`, `replays/*.json` | `ProblemRecorder`, `SessionReplay` | limites próprios | direta (1 ficheiro por gravação) | ficheiro ignorado |
| `error.log` | App | roda a 1 MB (`.old.log`) | append | — |
| `Documentos\Rigwise\*.html` | `ReportBuilder` | do utilizador | direta | — |
| `metrics/AAAA-MM-DD.jsonl` | `MetricsLog` | 30 dias | append (1 linha por amostra) | linha estragada ignorada |
| `notifications.json` | `NotificationCenter` | últimas 100 | atómica (`JsonFile`) | vai para `.bad`; registo novo |
| `pcs/<id>.json` | `MultiPc` | até o utilizador tirar | atómica | ficheiro ignorado |
| `Documentos\Rigwise\Inventário*.html/.json` | `Inventory` | do utilizador | direta | — |

## Regras

- **Gravar**: `Util/JsonFile.Write` escreve `<ficheiro>.tmp` e faz `File.Move(..., overwrite: true)` — no NTFS é uma substituição atómica; um corte de luz deixa o ficheiro antigo ou o novo, nunca meio.
- **Ler**: `Util/JsonFile.Read` distingue três casos: não existe (valor novo), estragado (`JsonException` → renomeia para `.bad` e devolve `Corrupt`), ilegível (bloqueado/sem permissão → `Unreadable`, e quem chama **não grava por cima**).
- **Migrações**: os modelos só acrescentam propriedades com valor por defeito (o `System.Text.Json` ignora as que faltam). Mudanças de significado fazem-se no `Load` (exemplo: `AppSettings.Language ??= FirstRunDone ? "pt" : "auto"`). Não há número de versão de esquema; acrescentar um `SchemaVersion` só quando a primeira migração destrutiva for precisa.
- **Exportação**: o relatório HTML (`ReportBuilder`) e, desde a Fase 4, o inventário JSON (`Reports/Inventory`) passam por `PcSummary.Redact` (sem nome de utilizador).
- **Remoção**: desinstalar com "apagar dados" remove a pasta inteira.

## Análise a longo prazo (proposta)

Amostras de 1 por minuto × 30 dias ≈ 43 000 linhas: ainda cabe num ficheiro por dia em JSON Lines (`metrics/2026-12-09.jsonl`, apagando os mais antigos que 30 dias). SQLite só se for preciso consultar por intervalos arbitrários.
