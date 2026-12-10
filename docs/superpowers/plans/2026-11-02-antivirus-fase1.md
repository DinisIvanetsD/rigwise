# Rigwise Proteção Fase 1 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Scanner de ficheiros a pedido (hash, EICAR, heurística PE, YARA) com quarentena reversível, CLI e página "Proteção" no Rigwise.

**Architecture:** Pasta nova `Rigwise.Core/Security/`. Cada camada implementa `IScanLayer` e devolve um `LayerHit?`; o `Scanner` corre as camadas por ficheiro e fica com o pior veredicto. `Quarantine` guarda o ficheiro ofuscado e regista no `ChangeLog` existente, com `UndoKind.Quarantine`.

**Tech Stack:** C# / .NET 8 (`net8.0-windows`), xUnit, `dnYara` (binding de `libyara`), WPF para a UI.

**Spec:** `docs/superpowers/specs/2026-11-02-antivirus-fase1-design.md`

## Global Constraints

- Nunca executar nem carregar o ficheiro analisado como código; só ler bytes.
- Um suspeito (só heurística) nunca é posto em quarentena sem ação do utilizador.
- Quarentena: copiar, verificar hash, só então apagar o original. Falha a meio deixa o original intacto.
- Ficheiro bloqueado ou sem permissão = "não analisado"; nunca aborta a análise.
- Texto visível ao utilizador em português, via `Loc.T(...)` como o resto do Core.
- Operações que alteram o PC chamam `Simulation.Guard(...)` primeiro, como `ChangeLog.UndoAsync`.
- Testes nunca escrevem a string EICAR em disco (o Defender apagaria o ficheiro): usam `ScanTarget` em memória.
- Comando CLI novo chama-se `av-scan` (o `scan` já existe e analisa pastas por tamanho).

## Desvios da spec

- `Signatures` não usa o `Updater` (que só trata de versões da app no GitHub). Tem o seu próprio `HttpClient`.
- Base de hashes é um ficheiro de texto (um SHA-256 hex por linha) carregado num `HashSet<string>`, em vez de SQLite. Evita uma dependência. Limite conhecido: a memória cresce com o número de hashes; migrar para SQLite se passar de ~2 milhões.
- Download do MalwareBazaar exige a chave gratuita do abuse.ch (`Auth-Key`). Lê-se de `ABUSECH_AUTH_KEY`. Confirmar o endpoint de exportação ao implementar a Task 4.

## Review Focus

- Ficheiro de 0 bytes: devolve `Limpo`, não lança exceção.
- Ficheiro apagado ou bloqueado a meio da análise: contado como "não analisado".
- Ficheiro acima do limite de tamanho (256 MB): saltado e contado, não lido.
- Restaurar quando já existe um ficheiro no caminho original: não sobrescreve; restaura com sufixo `.restored`.
- Junctions/symlinks em ciclo e a própria pasta de quarentena: a enumeração não entra em ciclo nem analisa a quarentena.

---

## File Structure

| Ficheiro | Responsabilidade |
|---|---|
| `Core/Security/Models.cs` | `Verdict`, `LayerHit`, `ScanResult`, `ScanTarget`, `IScanLayer` |
| `Core/Security/Scanner.cs` | Enumera, corre camadas, agrega, relata progresso |
| `Core/Security/HashLayer.cs` | SHA-256 contra `SignatureStore` |
| `Core/Security/EicarLayer.cs` | Deteta a string de teste EICAR em memória |
| `Core/Security/PeHeuristicLayer.cs` | Entropia, imports e assinatura de PE |
| `Core/Security/YaraLayer.cs` | Regras `.yar` via dnYara |
| `Core/Security/SignatureStore.cs` | Pastas, carga de hashes, atualização dos feeds |
| `Core/Security/Quarantine.cs` | Pôr, listar, restaurar, eliminar |
| `Core/History/ChangeLog.cs` | Modificar: `ChangeKind.Quarantine`, `UndoKind.Quarantine` e caso em `UndoAsync` |
| `Cli/Program.cs` | Modificar: `av-scan`, `av-quarantine`, `av-restore`, `av-update` |
| `App/MainWindow.Protection.cs` + XAML | Página Proteção |
| `tests/Rigwise.Tests/SecurityTests.cs` | Testes das tasks 1–3, 5 |

---

### Task 1: Modelos, Scanner, HashLayer, EicarLayer

**Files:**
- Create: `src/Rigwise.Core/Security/Models.cs`, `Scanner.cs`, `HashLayer.cs`, `EicarLayer.cs`, `SignatureStore.cs`
- Test: `tests/Rigwise.Tests/SecurityTests.cs`

**Interfaces:**
- Produces:
  - `enum Verdict { Clean, Suspicious, Malicious }`
  - `record LayerHit(Verdict Verdict, string Layer, string Reason)`
  - `record ScanResult(string Path, Verdict Verdict, string Layer, string Reason)`
  - `sealed class ScanTarget(string path, Func<Stream> open)` com `Path` e `Open()`; `static ScanTarget FromFile(string path)`
  - `interface IScanLayer { LayerHit? Scan(ScanTarget t); }`
  - `sealed class SignatureStore(string dir)` com `HashSet<string> Hashes` (carregado de `dir\hashes.txt`, minúsculas), `string RulesDir`, `static string DefaultDir` (`%LOCALAPPDATA%\Rigwise\signatures`)
  - `sealed class Scanner(IEnumerable<IScanLayer> layers)` com `Task<ScanReport> ScanAsync(IEnumerable<string> roots, IProgress<ScanResult>? progress, CancellationToken ct)` e `ScanResult ScanFile(string path)`
  - `record ScanReport(int Scanned, int Skipped, IReadOnlyList<ScanResult> Threats)` (Threats = tudo que não é Clean)
  - `const long Scanner.MaxBytes = 256L * 1024 * 1024`

- [ ] **Step 1: Write the failing tests** em `SecurityTests.cs`
  - `Eicar_in_memory_is_malicious`: `ScanTarget` com bytes da string EICAR (montada em duas partes concatenadas) → `new EicarLayer().Scan(t)` devolve `Verdict.Malicious`.
  - `Hash_layer_flags_known_hash`: ficheiro temporário com bytes aleatórios; `SignatureStore` num dir temporário com o SHA-256 desses bytes em `hashes.txt` → `Malicious`, `Layer == "hash"`.
  - `Clean_file_is_clean`: ficheiro de texto → `Scanner.ScanFile` devolve `Verdict.Clean`.
  - `Empty_file_is_clean`: ficheiro de 0 bytes → `Clean`.
  - `Locked_file_counts_as_skipped`: abrir ficheiro com `FileShare.None`, `ScanAsync` sobre a pasta → `Skipped == 1`, sem exceção.
  - `Oversize_file_is_skipped`: `Scanner` com limite injetável (`maxBytes` opcional no construtor, por omissão `MaxBytes`) = 10; ficheiro de 20 bytes → `Skipped == 1`.
  - `Enumeration_ignores_quarantine_dir`: pasta com subpasta igual a `Quarantine.Dir` contendo um ficheiro malicioso → não é analisado.

- [ ] **Step 2: Run** `dotnet test tests/Rigwise.Tests --filter SecurityTests` — Expected: FAIL (tipos não definidos).

- [ ] **Step 3: Implement** os tipos acima. `Scanner.ScanAsync` enumera com `EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = ReparsePoint | System? }` (saltar `ReparsePoint` evita ciclos), `Parallel.ForEachAsync` com `MaxDegreeOfParallelism = Environment.ProcessorCount`. Ficheiro com `IOException`/`UnauthorizedAccessException` incrementa `Skipped`. Cada camada que lança exceção é tratada como sem acerto. Para saber o caminho da quarentena sem depender da Task 3, `Scanner` recebe `string? excludeDir` no construtor.

- [ ] **Step 4: Run** os mesmos testes — Expected: PASS.

- [ ] **Step 5: Commit** (se houver git; a pasta de trabalho atual não é repositório: saltar este passo e dizê-lo).

---

### Task 2: PeHeuristicLayer

**Files:**
- Create: `src/Rigwise.Core/Security/PeHeuristicLayer.cs`
- Test: `tests/Rigwise.Tests/SecurityTests.cs`

**Interfaces:**
- Consumes: `IScanLayer`, `ScanTarget`, `LayerHit`, `Verdict` (Task 1)
- Produces: `sealed class PeHeuristicLayer : IScanLayer`; `static double PeHeuristicLayer.Entropy(ReadOnlySpan<byte> data)` (0–8); `const int Threshold = 3`

- [ ] **Step 1: Write the failing tests**
  - `Entropy_of_zeros_is_zero` e `Entropy_of_random_bytes_is_above_7_5`.
  - `Non_pe_file_returns_null`: texto → `Scan` devolve `null`.
  - `Real_system_pe_is_not_suspicious`: `Environment.SystemDirectory\notepad.exe`... usar `kernel32.dll` → `Scan` devolve `null`.
  - `Packed_pe_is_suspicious`: copiar `notepad.exe` para temp e substituir os bytes da secção `.text` por bytes aleatórios de alta entropia (ler cabeçalho com `System.Reflection.PortableExecutable.PEReader`); sem assinatura Authenticode válida e em pasta temp → `Verdict.Suspicious`.

- [ ] **Step 2: Run** `--filter SecurityTests` — Expected: FAIL.

- [ ] **Step 3: Implement.** Pontuação: +2 por secção executável com entropia > 7.2; +1 se o ficheiro está em `%TEMP%`, `%APPDATA%` ou `Downloads` sem assinatura Authenticode válida (`System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile` com `try/catch` = sem assinatura); +1 se importa `VirtualAllocEx` e `WriteProcessMemory` e `CreateRemoteThread`. Pontuação >= `Threshold` → `Suspicious`, nunca `Malicious`. Ler só cabeçalhos e secções executáveis com `PEReader`; ficheiro que não é PE devolve `null`. Os pesos são valores iniciais; documentar no código `// shortcut: pesos fixos, ajustar com dados reais na fase 2`.

- [ ] **Step 4: Run** — Expected: PASS.

- [ ] **Step 5: Commit** (ver nota da Task 1).

---

### Task 3: Quarantine + undo no ChangeLog

**Files:**
- Create: `src/Rigwise.Core/Security/Quarantine.cs`
- Modify: `src/Rigwise.Core/History/ChangeLog.cs` (enum `ChangeKind` +`Quarantine`; enum `UndoKind` +`Quarantine`; novo `case UndoKind.Quarantine` em `UndoAsync`)
- Test: `tests/Rigwise.Tests/SecurityTests.cs`

**Interfaces:**
- Consumes: `ScanResult` (Task 1), `ChangeLog.Record`
- Produces: `static class Quarantine`:
  - `static string Dir` (`RIGWISE_QUARANTINE_DIR` ou `%ProgramData%\Rigwise\Quarantine`)
  - `record QuarantineItem(Guid Id, string OriginalPath, string Sha256, DateTime When, string Reason)`
  - `static QuarantineItem Add(string path, string reason)`
  - `static IReadOnlyList<QuarantineItem> List()`
  - `static string Restore(Guid id)` devolve o caminho onde ficou
  - `static void Delete(Guid id)`

- [ ] **Step 1: Write the failing tests** (definir `RIGWISE_QUARANTINE_DIR` e `RIGWISE_HISTORY_FILE` para temp, como `HistoryTests`)
  - `Add_then_restore_is_byte_identical`: hash antes == hash depois; o original desaparece após `Add`; ficheiro em `Dir` não tem os mesmos bytes (ofuscado).
  - `Restore_does_not_overwrite_existing_file`: criar ficheiro novo no caminho original, `Restore` devolve caminho terminado em `.restored` e o ficheiro novo fica intacto.
  - `Add_locked_file_leaves_original_intact`: ficheiro com `FileShare.None` → `Add` lança `IOException` e `File.Exists(original)` continua verdadeiro e `List()` vazio.
  - `Add_records_in_changelog`: `ChangeLog.All` contém entrada `Kind == Quarantine` com `Undo == Quarantine`.
  - `Changelog_undo_restores_file`: `ChangeLog.UndoAsync(entrada)` devolve o ficheiro ao caminho original.

- [ ] **Step 2: Run** `--filter SecurityTests` — Expected: FAIL.

- [ ] **Step 3: Implement.** `Add`: `Simulation.Guard`, copiar para `Dir\<guid>.rwq` aplicando XOR com chave fixa de 32 bytes (`// shortcut: ofuscação, não cifra; chega para impedir execução e deteção em cadeia`), reabrir e verificar o SHA-256 contra o original, gravar `<guid>.json` com o `QuarantineItem`, só então `File.Delete(original)`. Em qualquer falha apagar o `.rwq` parcial e deixar o original. Criar `Dir` com ACL só para SYSTEM e Administradores. `Restore`: inverter o XOR, verificar hash, escrever no caminho original (ou com `.restored`), apagar `.rwq` e `.json`. `ChangeLog.Record(ChangeKind.Quarantine, ..., UndoKind.Quarantine, data: { ["id"] = id.ToString() })`. O `case` de `UndoAsync` chama `Quarantine.Restore(Guid.Parse(e.Data["id"]))` e devolve mensagem em português.

- [ ] **Step 4: Run** — Expected: PASS.

- [ ] **Step 5: Commit** (ver nota da Task 1).

---

### Task 4: Atualização de assinaturas

**Files:**
- Modify: `src/Rigwise.Core/Security/SignatureStore.cs`
- Test: `tests/Rigwise.Tests/SecurityTests.cs`

**Interfaces:**
- Consumes: `SignatureStore` (Task 1)
- Produces: `Task<SignatureUpdate> SignatureStore.UpdateAsync(HttpClient http, CancellationToken ct)`; `record SignatureUpdate(int Hashes, int Rules, string? Error)`; `static int SignatureStore.ParseHashes(string text, HashSet<string> into)`

- [ ] **Step 1: Write the failing tests**
  - `ParseHashes_keeps_only_valid_sha256_lowercased`: texto com comentários `#`, linhas vazias, um hash válido em maiúsculas e lixo → só o hash válido, em minúsculas, contagem 1.
  - `Update_failure_keeps_old_hashes`: `HttpClient` com handler falso que devolve 500; `hashes.txt` anterior intacto; `SignatureUpdate.Error` preenchido.
  - `Update_writes_hashes_atomically`: handler falso devolve 2 hashes → `hashes.txt` com 2 linhas.

- [ ] **Step 2: Run** `--filter SecurityTests` — Expected: FAIL.

- [ ] **Step 3: Implement** `UpdateAsync`. Hashes: pedir a exportação recente de SHA-256 do MalwareBazaar com cabeçalho `Auth-Key` lido de `ABUSECH_AUTH_KEY` (sem chave = erro claro, em português, a dizer onde obtê-la). Escrever para `hashes.txt.tmp` e `File.Move(..., overwrite: true)`. Regras: descarregar um pacote de regras YARA da comunidade para `RulesDir` (URL do repositório `Yara-Rules/rules` em zip; confirmar ao implementar que o URL responde). Falha de rede → devolver `Error`, nunca apagar ficheiros anteriores.

- [ ] **Step 4: Run** — Expected: PASS (os testes usam handler falso; nenhum acede à rede).

- [ ] **Step 5: Commit** (ver nota da Task 1).

---

### Task 5: YaraLayer

**Files:**
- Create: `src/Rigwise.Core/Security/YaraLayer.cs`
- Modify: `src/Rigwise.Core/Rigwise.Core.csproj` (+`dnYara`; confirmar a versão estável atual e os pacotes de binários nativos x64 no NuGet ao implementar)
- Test: `tests/Rigwise.Tests/SecurityTests.cs`

**Interfaces:**
- Consumes: `IScanLayer`, `SignatureStore.RulesDir` (Task 1)
- Produces: `sealed class YaraLayer : IScanLayer, IDisposable`, construtor `YaraLayer(string rulesDir)`; regra com `meta: severity = "malicious"` → `Malicious`, qualquer outra → `Suspicious`

- [ ] **Step 1: Write the failing tests**
  - `Rule_with_malicious_meta_flags_match`: pasta temp com regra `rule T { meta: severity = "malicious" strings: $a = "RIGWISE-TEST-MARKER" condition: $a }`; `ScanTarget` em memória com esse texto → `Malicious`, `Layer == "yara"`.
  - `No_match_returns_null`.
  - `Empty_or_missing_rules_dir_returns_null`: sem exceção.
  - `Broken_rule_file_is_skipped`: um `.yar` inválido ao lado de um válido → o válido continua a funcionar.

- [ ] **Step 2: Run** — Expected: FAIL.

- [ ] **Step 3: Implement.** Compilar cada `.yar` separadamente (`try/catch` por ficheiro) e juntar; analisar o buffer em memória (limite do `Scanner`). Se o pacote nativo não carregar, `YaraLayer` desativa-se (`Available == false`) e o `Scanner` continua sem ela; a UI mostra um aviso.

- [ ] **Step 4: Run** — Expected: PASS.

- [ ] **Step 5: Commit** (ver nota da Task 1).

---

### Task 6: Comandos CLI

**Files:**
- Modify: `src/Rigwise.Cli/Program.cs` (novos `case` junto a `scan`, e linhas na ajuda)
- Test: manual, comandos abaixo

**Interfaces:**
- Consumes: `Scanner`, `Quarantine`, `SignatureStore`, as quatro camadas

- [ ] **Step 1: Implement** `av-scan <caminho> [--quarantine]` (imprime uma linha por ameaça e o total; `--quarantine` só põe `Malicious` em quarentena), `av-quarantine` (lista), `av-restore <id>`, `av-update`.

- [ ] **Step 2: Run** `dotnet build Rigwise.sln` — Expected: sem erros.

- [ ] **Step 3: Verify** num diretório temporário com ficheiros limpos: `dotnet run --project src/Rigwise.Cli -- av-scan <dir>` — Expected: `0 ameaças`. Depois com um ficheiro cujo hash está em `hashes.txt`: `--quarantine` — Expected: ficheiro desaparece; `av-quarantine` lista-o; `av-restore <id>` devolve-o.

- [ ] **Step 4: Verify falsos positivos:** `av-scan C:\Windows\System32` — Expected: 0 `Malicious`. Anotar quantos `Suspicious`; se forem muitos, subir `Threshold` ou afinar pesos na Task 2.

---

### Task 7: Página Proteção

**Files:**
- Create: `src/Rigwise.App/MainWindow.Protection.cs`
- Modify: `src/Rigwise.App/MainWindow.xaml` (nova entrada de navegação e painel), `src/Rigwise.App/Localizer.cs` se as strings novas precisarem de entrada
- Test: manual na app

**Interfaces:**
- Consumes: `Scanner`, `Quarantine`, `SignatureStore`, `ScanReport`

- [ ] **Step 1: Ler** `MainWindow.Storage.cs` e a secção correspondente de `MainWindow.xaml` e copiar o padrão (navegação, botão iniciar/cancelar com `CancellationTokenSource`, progresso, lista).

- [ ] **Step 2: Implement** os controlos: Análise rápida (`%USERPROFILE%\Downloads`, `%TEMP%`, pastas de arranque), completa (todas as unidades fixas), personalizada (seletor de pasta); barra de progresso; lista de ameaças com veredicto, caminho e motivo; botões Quarentena, Restaurar, Eliminar, "Atualizar assinaturas"; aviso se `YaraLayer.Available == false` ou se `hashes.txt` não existe. Ações que mexem em ficheiros passam por `SafetyConfirm` como as outras páginas. A análise corre fora do thread da UI.

- [ ] **Step 3: Run** `dotnet build Rigwise.sln` — Expected: sem erros.

- [ ] **Step 4: Verify** com `preview`/execução da app: analisar uma pasta de teste com um ficheiro de hash conhecido, pôr em quarentena, restaurar. Confirmar que a UI não bloqueia durante uma análise completa e que cancelar funciona.

---

## Self-review

- **Cobertura da spec:** Scanner, camadas (hash, heurística PE, YARA), assinaturas, quarentena, `ChangeLog`/`Timeline`, CLI e UI têm tarefa. Critério de sucesso da spec coberto pelas Tasks 1, 3 e 6.
- **Risco declarado:** a chave abuse.ch e o binding `dnYara` precisam de confirmação ao implementar (Tasks 4 e 5); falha de qualquer um não bloqueia as outras camadas.
- **Por verificar:** `Timeline` não é tocada diretamente; a entrada `ChangeLog` deve aparecer lá. Confirmar na Task 3.
