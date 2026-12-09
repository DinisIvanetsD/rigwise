# Lançamento: Rigwise 0.12.0

Estado: **publicada** a 9 de dezembro de 2026 no GitHub Releases (tag `v0.12.0` no commit `974f2bc`).
O texto abaixo é o relatório de prontidão feito antes do lançamento; fica como registo.

## O que entra

O ramo `feature/dashboard-redesign`, a partir de `rigwise/main`:

- `01c34b4` e `f233784` (menu lateral, Início, Centro de saúde), já feitos.
- Esta ronda: letra Inter embutida, cartões com estados honestos e mini-gráfico, uso da GPU em AMD e Intel,
  pontuação com cobertura, análise sem bloqueios nem duplicados, recomendações explicadas, atividade clicável.

As novidades estão no `CHANGELOG.md` (secção 0.12.0).

## Relatório de prontidão

Legenda: **Verificado** = visto a funcionar; **Parcial** = parte vista; **Não verificado**; **Bloqueado** = falta algo fora do meu alcance.

| Requisito | Estado | Prova |
|---|---|---|
| Instalar a 0.11.0 | **Verificado** | Windows Sandbox (Windows 11 26100, sem dados): `--install --desktop` código 0, 496 ficheiros, registo 0.11.0, atalhos criados |
| Atualizar 0.11.0 → 0.12.0 | **Verificado** | pelo "Atualizar a partir de um ZIP" da própria 0.11.0 (o `aplicar.cmd` real); a app voltou sozinha com `--updated`, exe 0.12.0, Inter junto |
| Dados antigos preservados | **Verificado** | `history.json`, `metrics.json`, `snapshots.json` com SHA-256 iguais antes e depois; `settings.json` só ganhou a posição da janela; `health.json` ganhou a leitura nova |
| Instalação interrompida | **Verificado** | instalador morto aos 310 de 496 ficheiros; nova instalação por cima: 0 ficheiros em falta, dados intactos |
| Desinstalar (guardar dados) e reinstalar | **Verificado** | "Sim" + "Não": app, registo e atalhos saem, os 5 ficheiros de dados ficam com os mesmos hashes; reinstalar dá 0.12.0 |
| Deteção de versão | **Verificado, com 1 correção** | a atualização deixava `DisplayVersion` em 0.11.0 no registo; corrigido (`Installer.CurrentVersion`) e confirmado na Sandbox |
| Cancelamento real do `nvidia-smi` | **Verificado** | testes com processos reais: o processo e o filho morrem, tempo limite devolve -1, token já cancelado nem lança |
| Cancelamento de WMI | **Parcial** | tempo limite WMI de 3 s e `ct` entre resultados, testados; uma chamada já a decorrer **não** é interrompida |
| Cancelamento das leituras em processo (CPU, LHM) | **Parcial** | o resultado é deitado fora; a leitura não pára a meio |
| Monitor de GPU partilhado | **Verificado (simulado)** | testes com fontes falsas: 1 leitura para 2 pedidos, cache 4 s, leitura velha, falha, último a cancelar; na app vista no PC e na Sandbox |
| Temperatura AMD/Intel | **Não verificado em hardware** | implementada por LibreHardwareMonitor; só testes simulados; sem Radeon nem Intel aqui |
| Testes automáticos | **Verificado** | 384 de 384 |
| Traduções PT/EN | **Verificado** | `i18n.py missing` = 0, agora dentro dos testes |
| Pontuação de saúde com falhas | **Verificado** | testes: 94 com uma verificação falhada; sem nenhuma, "—" |
| Escala 100/125/150/175% neste PC (1080p) | **Verificado** | escala do Windows mudada a sério e reposta a 100%: a janela cabe em todas (medido) e as capturas do ecrã inteiro mostram texto nítido, nada cortado; a 150% o nome do CPU e "falta administrador" encurtam com "…"; a 175% os cartões passam a 2 colunas |
| Escala 200% | **Bloqueado** | o Windows não oferece 200% neste monitor (máximo 175%); coberto só pelo tamanho efetivo 960×492 |
| Matriz de hardware | **Parcial** | ver `docs/hardware-matrix-0.12.0.md`: só AMD + NVIDIA (este PC) |
| Temperatura CPU com PawnIO | **Verificado** | PawnIO 2.2.0 instalado neste PC; a app como administrador mostra 59 °C no cartão do CPU (Ryzen 5 5600X a 75%) |
| Gaming Center | não iniciado | como pedido |

### Problema por explicar

Numa corrida da desinstalação feita por script (cliques por automação que, segundo o próprio script, não encontraram botões) a pasta de dados foi apagada, apesar de ninguém ter respondido "Sim" a "Apagar também os dados". Repeti duas vezes à mão, com os 5 ficheiros de dados e os diálogos a esperar resposta: os dados ficaram sempre. O código (`Installer.Uninstall(removeData)`) só apaga os dados com "Sim". Repeti depois **o mesmo script, sem mudanças**, numa Sandbox nova com os 5 ficheiros: os diálogos ficaram à espera de resposta e os dados ficaram todos. Não se reproduz. O segundo diálogo tem "Não" como botão por omissão (Enter não apaga), por isso apagar exige um clique em "Sim". A explicação mais provável é um clique humano na janela da Sandbox, que estava no ecrã, mas isso não ficou provado.

## Passos feitos nesta ronda

- Cancelamento, `GpuMonitor`, `LibreGpu`, janela ajustada à área de trabalho, `DisplayVersion` corrigido.
- Testes: 353 → 384. `<Version>` em 0.12.0; o CHANGELOG já não diz "por lançar".

## Passos para lançar (feitos)

1. Juntar `feature/dashboard-redesign` ao `main`.
2. (A `<Version>` já está em 0.12.0.)
3. Tirar "(por lançar)" do CHANGELOG.
4. Enviar a tag `v0.12.0`: o `release.yml` compila, cria o zip e publica no GitHub Releases. O atualizador da
   app confirma o SHA-256 que o GitHub calcula.

## Riscos conhecidos

- **A app não está assinada.** A SignPath ainda não aprovou, por isso o SmartScreen continua a avisar.
- **A primeira leitura de GPU pelo WMI demora cerca de 0,3 s.** Corre fora da interface, de 5 em 5 s e só com o
  Início à vista.
- **O cancelamento tem limites**: o `nvidia-smi` é morto, mas uma chamada WMI já a decorrer acaba sozinha (máx. 3 s) e as leituras em processo não param a meio. Ver `DEVELOPMENT.md`.
- **Temperatura AMD/Intel nunca vista em hardware real.**
