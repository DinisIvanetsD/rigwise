# PC Optimizer (Windows)

App para diagnosticar, otimizar e vigiar um PC com Windows 10/11. Feita em C# / .NET 8 / WPF.

## Como correr

```bash
dotnet run --project src/PCOptimizer.App
```

A app abre sem permissões de administrador. Quando uma ação precisa delas, oferece **"Abrir como administrador"**.
Em **Definições › Instalar no PC** instala-se para o utilizador (Menu Iniciar, Definições › Aplicações), sem administrador.

## As abas

| Aba | O que faz |
|---|---|
| 🏠 **Início** | Cartões de **CPU, GPU, RAM e disco ao vivo**, saúde do PC com gráfico da evolução, ações rápidas, recomendações, atividade recente e a tabela **antes/depois** (arranque, RAM, programas no arranque, ping, espaço). |
| ❤ **Centro de saúde** | Discos (SMART), temperaturas do CPU e da GPU, estabilidade do Windows (ecrãs azuis, desligares, crashes) e bateria num só sítio, mais o teste de RAM. Só lê. |
| 🔍 **Diagnóstico** | RAM, CPU, discos (SMART), **ecrãs azuis com análise dos minidumps** (o driver que estava a correr, ou se aponta para a RAM), desligares súbitos, erros WHEA, apps que crasham, drivers, quebras de rede por falta de portas. |
| ⚡ **Otimização** | Perfis Gaming, Rede, Vídeo, Música, Desktop. Cada ajuste guarda o estado original e pode ser revertido. |
| 🔧 **Drivers** | Dispositivos sem driver ou com erro, drivers do Windows Update, **descarregar e instalar** versões novas das fontes oficiais (NVIDIA, AMD, Catálogo do Microsoft Update) com verificação da assinatura, limpeza de versões antigas. |
| 💾 **Espaço em disco** | Programas e jogos (úteis/inúteis, usados/não usados), o que ocupa espaço com o conselho "é seguro apagar?", limpeza rápida. Confirmações por nível de risco. |
| 🚀 **Arranque** · 📊 **Monitor** · 🧠 **Teste de RAM** · 🌐 **Rede** | Programas de arranque, memory leaks, teste de RAM sem reiniciar + estabilizador, diagnóstico de lag e quebras de ligação. |
| 🕘 **Histórico** | Tudo o que a app mudou, com **Desfazer** (ajustes, arranque, DNS, QoS, pastas da Reciclagem; drivers pelo ponto de restauro). |
| ⚙ **Definições** | Arrancar com o Windows, manutenção automática, **modo simulação**, atualizações, instalação. |

### Modo simulação

Em Definições › Modo simulação, todas as ações que mudam o PC passam por `Simulation.Guard` e só dizem o que fariam.
Serve para experimentar a app sem riscos (e não pede administrador).

### Manutenção automática

De N em N dias (com a app aberta ou na bandeja) procura problemas graves, drivers novos e discos cheios, e avisa por notificação.
Só lê: nunca muda nada sozinha. Só avisa coisas novas.

## Estrutura

```
src/
  PCOptimizer.Core/   lógica (sem interface)
    Ai/               assistente (Claude, Ollama local, Claude no browser)
    Benchmark/        medições antes/depois e histórico da saúde
    Diagnostics/      verificações, ferramentas, leitura de minidumps (CrashDumps)
    Drivers/          DriverManager (análise), DriverDownloads (fontes oficiais)
    History/          ChangeLog (histórico + desfazer), RecycleBin (recuperar da Reciclagem)
    Maintenance/      verificação periódica
    Memory/           teste de RAM, estabilizador, isolamento de páginas
    Monitoring/       deteção de memory leaks
    Network/          ping, diagnóstico, DNS, QoS, vigia de quebras de ligação
    Optimization/     ajustes reversíveis e perfis
    Settings/         definições, arrancar com o Windows
    Storage/          discos, programas, pastas, limpeza
    Updates/          atualizações (GitHub Releases) e instalador por utilizador
  PCOptimizer.App/    interface WPF
  PCOptimizer.Cli/    linha de comandos para testar o Core (só leituras)
tests/
  PCOptimizer.Tests/  xUnit: regras de segurança, minidumps, Reciclagem, simulação, drivers
build/
  publish.ps1         testes + ZIP para as Releases (-Release cria a Release no GitHub)
```

### Interface (desde a 0.12)

- **Continua WPF**, não Electron. Uma reescrita em Electron + React obrigava a refazer ~10 mil linhas de interface e a pôr uma ponte IPC até um processo .NET com administrador, e a app ficava >100 MB. A interface chama o Core diretamente, no mesmo processo.
- **Cores e estilos** em `App.xaml` (`BgBrush`, `CardBrush`, `AccentBrush` #2878FF, `SideNavButton`, `Icon`…) e as cores usadas no código em `Palette` (`ViewModels.cs`). Ícones: fonte *Segoe Fluent Icons* (Windows 11), com *Segoe MDL2 Assets* de reserva (Windows 10). Letra: **Inter 4.1** embutida no exe (`src/PCOptimizer.App/Fonts/`, recurso `AppFont`), com Segoe UI de reserva; funciona sem internet. Usam-se 4 pesos estáticos (Regular, Medium, SemiBold, Bold) porque o WPF lida mal com fontes variáveis. Licença SIL OFL 1.1 em `Fonts/Inter-OFL.txt`, copiada para junto do exe.
- **Menu lateral**: `MainWindow.Areas.cs` liga cada área às abas que já existiam (uma área com várias abas mostra separadores por cima).
- **Início**: `MainWindow.Dashboard.cs` (cartões ao vivo, cabeçalho, atividade recente). Tudo é lido de 5 em 5 s **só com o Início à vista** e a janela não minimizada; se se sair do Início a meio, as leituras dessa volta não se mostram. Os limites Bom/Atenção/Crítico estão em `Core/Hardware/Dashboard.cs`, com testes, e são os mesmos do resto da app.
  - CPU: uso pelo `CpuSampler` (GetSystemTimes); temperatura pelo `CpuThermal` (LibreHardwareMonitor com PawnIO e administrador, aberto uma vez e reaberto se falhar; senão zonas ACPI válidas). Sem temperatura o cartão diz porquê (falta administrador, falta PawnIO, indisponível).
  - GPU: ver "Leituras da placa gráfica e cancelamento" abaixo. `Sensors.ReadNvidiaAsync` distingue "não é NVIDIA" (lista vazia) de "a leitura falhou" (null).
  - RAM: `GlobalMemoryStatusEx`. Disco: espaço livre do disco do Windows.
  - Mini-gráfico: as últimas 24 leituras reais de cada cartão (2 minutos), só a partir de 3.
- **Nunca inventar valores**: sem leitura o cartão mostra "—" / "Sem sensor". Se uma leitura que funcionava falha, o último valor fica até 12 s, depois mostra a idade ("última leitura há 20 s") e aos 30 s desaparece (`Dashboard.Age`). Um 0% só aparece quando foi medido (a placa em repouso). Os contadores SMART que o Windows só dá com administrador ficam em branco, não a 0.

### Leituras da placa gráfica e cancelamento

- **`GpuMonitor.Shared`** é o único sítio que lê a placa (Início e Centro de saúde). Junta três fontes em paralelo: `nvidia-smi` (`Sensors.ReadNvidiaAsync`), contadores do Windows (`GpuEngine.Read`, só o uso) e LibreHardwareMonitor (`LibreGpu`, AMD/Intel). Quem pede enquanto há uma leitura a correr junta-se a ela (uma só leitura: `Reads`); resultados com menos de 4 s vêm da cache (`GpuSnapshot.When`). Cada fonte falha à parte: `Nvidia`/`AmdIntel` a null = "a leitura falhou" (`AnyFailed`), lista vazia = "não há esta marca". A leitura partilhada só é cancelada quando o último a esperar cancela.
- **Temperatura AMD/Intel** (`LibreGpu`): LibreHardwareMonitorLib 0.9.6 (`GpuAmd` por ADL, `GpuIntel` por IGCL), aberto uma só vez e só se o WMI diz que há uma placa Intel/AMD. Aceita-se uma temperatura entre 1 e 120 °C (`MinC`/`MaxC`): 0, 255 e negativos são lixo do driver e não se mostram. Prefere "GPU Core"; ignora Hot Spot e Memória. **Só testado com sensores simulados** (`FromSensors`); ver `docs/hardware-matrix-0.12.0.md`.
- **O que o cancelamento faz de facto** (não dizer mais do que isto):
  - `Shell.RunAsync(ct)`: mata o processo e os filhos (`Kill(true)`), espera a saída e só depois lança `OperationCanceledException`. Tempo limite devolve `ShellResult(-1, …, "Tempo limite excedido.")`. Os testes provam-no com processos reais.
  - `Wmi.Query(timeout, ct)`: o WMI tem tempo limite do lado dele (`EnumerationOptions.Timeout`, 3 s) e o `ct` é verificado entre resultados. **Uma chamada WMI já a decorrer não é interrompida**: acaba sozinha, no máximo ao fim do tempo limite.
  - Leituras em processo (CPU, LibreHardwareMonitor): não se interrompem a meio; o resultado de uma volta cancelada é deitado fora (`_sensorCts` em `MainWindow.Dashboard.cs`).
  - Cancelar não é falhar: `OperationCanceledException` atravessa `Guard` e nunca vira "a leitura falhou" nem conta como verificação falhada no diagnóstico.
  - `ProblemRecorder` (gravar um problema) continua a lançar o seu próprio `nvidia-smi` em modo contínuo, fora do `GpuMonitor`, de propósito: é uma gravação, não uma leitura de cartão.

### Janela e escala do Windows

O tamanho de design mínimo é 1040×640 DIP (`DesignMinWidth/Height`, `MainWindow.Shell.cs`). `FitToWorkArea` desce o mínimo, a largura e a altura quando a área de trabalho em DIP é menor (1080p: 1536×816 a 125%, 1280×672 a 150%, 1097×569 a 175%, 960×492 a 200%) e `DpiChanged` repete a conta ao mudar de ecrã ou de escala. O menu lateral tem barra de deslocação e os cartões passam a 2 colunas.

### Pontuação de saúde

`Dashboard.HealthScore`, com testes. Começa em 100; cada problema **crítico** do diagnóstico tira 20 e cada **aviso** tira 6; mínimo 5. Classificação: ≥ 90 Excelente, ≥ 75 Bom, ≥ 50 Precisa de atenção, abaixo disso Tem problemas sérios.

- Uma verificação que falha (erro ao ler) fica marcada `Finding.Unverified`: não tira pontos nem conta como "está bem". O Início mostra "Pontuação parcial: x de y verificações feitas". Sem nenhuma verificação feita não há pontuação ("—").
- Estabilidade: um ecrã azul é um crash confirmado (3 = crítico); um "desligou-se de repente" só é suspeito (pode ser falta de luz) e nunca passa de Atenção sozinho.
- Só há uma análise de cada vez (todos os botões que a lançam passam pelo `RunScanAsync`). Se falhar, o Início diz "A análise falhou" em vez de ficar em "A analisar…".

Os dados ficam em `%LOCALAPPDATA%\PCOptimizer` (histórico, definições, backups dos ajustes, medições).

## Testes

```bash
dotnet test tests/PCOptimizer.Tests
```

`MonitoringTests` cobre cancelamento e processos (reais), tempo limite do WMI, `GpuMonitor` (fontes simuladas: deduplicação, cache, leitura velha, último a cancelar), prioridade NVIDIA > AMD/Intel, validação de temperaturas e pontuação quando uma verificação falha. `LocTests` corre `build/i18n.py missing` e exige "0 sem tradução" (precisa de Python). Testes com fontes simuladas **não** contam como validação em hardware: ver a matriz.

Os testes da Reciclagem enviam ficheiros de teste para a Reciclagem e confirmam que o "Desfazer" os devolve.

## Linha de comandos (só leituras)

```bash
dotnet run --project src/PCOptimizer.Cli -- diag
```

Outros comandos: `tweaks`, `startup`, `net [host]`, `dns`, `bloat`, `leak`, `monitor 30`, `drivers`, `driver-offers`, `crashes [pasta]`, `metrics`, `disk`.

## Desenvolvimento

- Capturas de ecrã: `PCOptimizer.exe --screenshots <pasta> [--only <NomeDaAba>]`.
- Para testar sem mexer nos dados reais: `PCOPT_HISTORY_FILE`, `PCOPT_SETTINGS_FILE`, `PCOPT_METRICS_FILE`.
- Versões: subir `<Version>` em `PCOptimizer.App.csproj`, escrever as novidades no `CHANGELOG.md` e enviar a tag
  (`git tag v0.9.4` e `git push origin v0.9.4`): o GitHub Actions testa, faz o ZIP e cria a Release.
  Sem a tag, `build\publish.ps1 -Release` faz o mesmo no PC (precisa do gh com login).
  O atualizador só vê as Releases se o repositório for público.
