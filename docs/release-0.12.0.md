# Proposta de lançamento: Rigwise 0.12.0

Estado: **proposta**. Nada foi publicado, enviado (push) nem juntado (merge).

## O que entra

O ramo `feature/dashboard-redesign`, a partir de `rigwise/main`:

- `01c34b4` e `f233784` (menu lateral, Início, Centro de saúde), já feitos.
- Esta ronda: letra Inter embutida, cartões com estados honestos e mini-gráfico, uso da GPU em AMD e Intel,
  pontuação com cobertura, análise sem bloqueios nem duplicados, recomendações explicadas, atividade clicável.

As novidades estão no `CHANGELOG.md` (secção 0.12.0).

## Verificações feitas

| Verificação | Resultado |
|---|---|
| Testes automáticos | 353 de 353 passam (eram 340) |
| Compilação Debug | sem erros |
| Textos por traduzir (`build/i18n.py missing`) | 0 |
| Capturas de ecrã a 1440×900 (Início, Centro de saúde) | revistas |
| Letra Inter na versão compilada e licença em `Fonts/Inter-OFL.txt` | confirmadas |

Só foram testadas neste PC: Ryzen 5 5600X, RTX 3060 Ti, SSD NVMe da WD e disco HDD da Seagate. AMD Radeon, Intel
(CPU e GPU) e portáteis só estão cobertos por testes automáticos com dados simulados.

## Por verificar antes de lançar

1. **Instalação limpa e atualização** a partir da 0.11.0 (pelo atualizador da app): confirmar que o histórico,
   as definições e as medições em `%LOCALAPPDATA%\PCOptimizer` continuam lá.
   - Esta versão não muda o formato de nenhum ficheiro de dados nem acrescenta definições: não há migração.
2. **Escala do Windows a 125% e 150%**. A app já está em modo PerMonitorV2, mas ninguém viu ainda a Inter nem o
   anel nessas escalas.
3. **Como administrador com PawnIO**: confirmar a temperatura do CPU no cartão e que o LibreHardwareMonitor,
   agora aberto uma só vez, fecha bem ao sair.
4. **Uma placa AMD ou Intel**, se houver acesso a uma: confirmar o uso da GPU pelos contadores do Windows.

## Passos para lançar (só com aprovação)

1. Juntar `feature/dashboard-redesign` ao `main`.
2. Subir `<Version>` para `0.12.0` em `src/PCOptimizer.App/PCOptimizer.App.csproj`.
3. Tirar "(por lançar)" do CHANGELOG.
4. Enviar a tag `v0.12.0`: o `release.yml` compila, cria o zip e publica no GitHub Releases. O atualizador da
   app confirma o SHA-256 que o GitHub calcula.

## Riscos conhecidos

- **A app não está assinada.** A SignPath ainda não aprovou, por isso o SmartScreen continua a avisar.
- **A primeira leitura de GPU pelo WMI demora cerca de 0,3 s.** Corre fora da interface, de 5 em 5 s e só com o
  Início à vista.
- **As leituras não são canceladas de verdade.** O `nvidia-smi` e o WMI não aceitam cancelamento: ao sair do
  Início, a volta em curso termina e o resultado é deitado fora. O tempo máximo é 10 s, o limite do `nvidia-smi`.
