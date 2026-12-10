# Rigwise Proteção — Fase 1: Scanner + Quarentena

Data: 2026-11-02

## Objetivo

Adicionar ao Rigwise um antivírus real, construído em fases. O motor acabará por correr como serviço Windows e o Rigwise será o painel. A fase 1 entrega a base: análise de ficheiros a pedido, quarentena reversível e um painel de controlo.

## Fora de âmbito (fase 1)

- Proteção em tempo real e serviço Windows (fase 2)
- Deteção por comportamento e anti-ransomware (fase 3)
- Firewall, proteção web, cloud própria, consulta ao VirusTotal

## Limite honesto

A deteção só é tão boa quanto os feeds abertos usados. Apanha malware conhecido e comum. Não apanha ameaças novas (zero-day) até à fase 3.

## Arquitetura

Projeto .NET 8. Tudo novo vive em `Rigwise.Core/Security/`, reutilizando `Updater`, `ChangeLog`/`Timeline` e `Admin` existentes.

| Unidade | Responsabilidade |
|---|---|
| `Scanner` | Percorre ficheiros em paralelo, passa cada um pelas camadas e devolve um `ScanResult` (veredicto, motivo, camada, pontuação). Nunca executa o ficheiro. |
| `HashLayer` | SHA-256 do ficheiro contra a base local SQLite de hashes maliciosos. Acerto = malicioso. |
| `PeHeuristicLayer` | Para ficheiros PE: entropia alta de secções, imports suspeitos, Authenticode inválido ou ausente em locais de risco. Devolve pontuação. |
| `YaraLayer` | Regras `.yar` via `libyara` nativa. Acerto = veredicto conforme a metadata da regra. |
| `Signatures` | Gere a base SQLite de hashes (MalwareBazaar, abuse.ch) e a pasta de regras YARA. Atualiza através do `Updater`. |
| `Quarantine` | Move a ameaça para pasta protegida (ACL só SYSTEM/Admin), cifrada e renomeada para não executar. Guarda metadados (caminho original, hash, data, motivo). Restaurar e eliminar ficam registados no `ChangeLog`/`Timeline`. |
| `App` página Proteção | Análise rápida / completa / personalizada, progresso, lista de ameaças, botões Quarentena / Restaurar / Eliminar. |
| `Cli` | `rigwise scan <caminho>` para testar sem UI. |

## Veredictos

`Limpo`, `Suspeito`, `Malicioso`. Hash ou regra YARA maliciosa dá `Malicioso`. Só heurística acima do limiar dá `Suspeito`; um suspeito nunca é posto em quarentena automaticamente, só por ação do utilizador.

## Fluxo de dados

1. Utilizador escolhe o tipo de análise. O `Scanner` enumera ficheiros, saltando exclusões e ficheiros acima do limite de tamanho.
2. Cada ficheiro passa por `HashLayer`, depois `YaraLayer` e `PeHeuristicLayer`. O pior veredicto prevalece.
3. Resultados vão para a UI em tempo real.
4. Utilizador confirma. `Quarantine` cifra e move; o original é removido apenas depois de o ficheiro em quarentena ser verificado por hash.

## Tratamento de erros

- Ficheiro bloqueado ou sem permissão: regista como "não analisado", nunca falha a análise inteira.
- Falha ao atualizar assinaturas: continua com a base anterior e avisa o utilizador.
- Falha a meio de uma quarentena: o original permanece intacto (copiar, verificar, só então apagar).
- Lista de exclusões protege ficheiros críticos do sistema e a própria pasta de quarentena.

## Testes

- Ficheiro EICAR (teste padrão inofensivo) é detetado como malicioso e posto em quarentena.
- Ficheiros limpos conhecidos não geram falsos positivos.
- Restaurar devolve um ficheiro com hash idêntico ao original, no caminho original.
- Quarentena interrompida deixa o original intacto.
- Ficheiro bloqueado não aborta a análise.
- Camadas testáveis em isolamento com ficheiros sintéticos.

## Critério de sucesso da fase 1

`rigwise scan` e a página Proteção detetam EICAR e uma amostra de assinatura de teste, põem em quarentena, restauram sem perda, e uma análise rápida a um PC normal não produz falsos positivos em ficheiros do Windows.
