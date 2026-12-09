# Matriz de validação de hardware: Rigwise 0.12.0

Só se marca "Verificado" o que foi visto a funcionar nessa configuração. "Simulado" = só testes automáticos com dados inventados pelo teste; **não** é validação física.

| Configuração | CPU / uso | GPU: uso | GPU: temperatura | Estado |
|---|---|---|---|---|
| Intel CPU + NVIDIA | não testado | `nvidia-smi` igual ao já usado | NVAPI/`nvidia-smi` | Não verificado (código partilhado com a linha NVIDIA, sem máquina Intel) |
| **AMD Ryzen 5 5600X + RTX 3060 Ti** (este PC) | verificado (uso; temperatura exige administrador+PawnIO: o cartão diz "falta o PawnIO") | verificado (`nvidia-smi`) | verificado por uma sonda do LibreHardwareMonitor (NVAPI, sem administrador). Na Sandbox (GPU virtual) a temperatura não existe e o cartão diz "o driver desta placa não a dá" | **Verificado neste PC** |
| AMD CPU + Radeon | uso do CPU como acima | contadores do Windows: simulado | LibreHardwareMonitor/ADL: **simulado** | Não verificado |
| Intel CPU + Intel (Arc/Iris/UHD) | não testado | contadores do Windows: simulado | LibreHardwareMonitor/IGCL: **simulado** | Não verificado |
| AMD CPU + Intel GPU | não testado | simulado | simulado | Não verificado |
| Portátil só com gráfica integrada | não testado | simulado | simulado | Não verificado |
| Portátil com gráfica dedicada (híbrido) | não testado | `GpuMonitor.Primary` escolhe NVIDIA; simulado para AMD/Intel | idem | Não verificado |

## O que se sabe pelo código e pelos dados do fabricante (não é validação)

- LibreHardwareMonitor 0.9.6 lê AMD por ADL (`_temperatureCore`, hot spot) e Intel por IGCL (`GpuCore`, memória). A leitura abriu e correu sem administrador neste PC, mas **só viu a NVIDIA**.
- Em gráficas integradas Intel e APUs AMD o driver pode não expor temperatura: nesse caso o cartão diz "o driver desta placa não a dá" em vez de 0.
- Em portáteis híbridos, o `Primary` mostra a NVIDIA; a integrada não é mostrada.

## Para fechar a matriz

Correr o `PCOptimizer.exe`, abrir o Início e o Centro de saúde, e anotar: nome da placa, uso (%), temperatura (°C) e se bate certo com o Gestor de Tarefas ou o HWiNFO. Um valor 0, ou preso, é um bug.
