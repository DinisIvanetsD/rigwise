# Modelo de segurança

## Fronteiras de confiança

1. **Utilizador → app elevada.** A app corre sem admin; reabre-se elevada (`Admin.RestartElevated`) só quando o utilizador pede uma ação que precisa. Tudo o que vem de `%LOCALAPPDATA%\Rigwise` (snapshots, sessão de jogo, histórico) pode ter sido escrito por outro processo do utilizador: **antes de chegar a um comando elevado, valida-se o formato** (GUID, inteiro, IP, chave de uma lista fixa). Nunca se executa um caminho ou argumento livre lido daí.
2. **Internet → app.** Downloads só por HTTPS de anfitriões conhecidos; atualizações com tamanho + SHA-256 e versão conferida; instaladores de drivers com assinatura Authenticode do fabricante exato.
3. **App → internet.** Nada é enviado sem o utilizador ver: o relatório de erro abre o browser com o texto já sem nome de utilizador (`PcSummary.Redact`).

## Regras de produto (invioláveis)

- Nunca desativar Microsoft Defender, Firewall do Windows, UAC ou Windows Update. (A pausa oficial do Windows Update durante um jogo, limitada a 4 h e desligável, é permitida.)
- Funcionalidades de segurança são **só de leitura**: o Centro de segurança mostra o estado e abre as Definições do Windows; não muda nada sozinho.
- Confirmação antes de qualquer alteração ao sistema; cada alteração fica no Histórico e, quando possível, tem Undo.
- Nunca chamar "malware" a um processo só por gastar recursos.
- Nenhum valor inventado: sem leitura, mostra-se "—" e a razão.

## Checklist para código novo que corre elevado

- [ ] Os dados vêm de um ficheiro gravável pelo utilizador? Validar o formato com uma regra estrita e testar com um valor adulterado em `SecurityTests`.
- [ ] Scripts PowerShell: valores só por `Shell.Quote`; nunca concatenar texto livre.
- [ ] Argumentos de programas (`powercfg`, `bcdedit`, `sc`): só formatos validados (GUID, número).
- [ ] `Simulation.Guard` no início; `Admin.Require` antes de mudar.
- [ ] `ChangeLog.Record` com `UndoKind` (ou `None` se não der para desfazer, e a UI avisa).
