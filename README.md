<div align="center">

<img src="docs/img/icon.png" width="96" alt="Rigwise">

# Rigwise

**Finds out why your PC is slow, crashes or lags, and fixes it.**

[![Latest release](https://img.shields.io/github/v/release/DinisIvanetsD/rigwise?label=version&color=555555)](https://github.com/DinisIvanetsD/rigwise/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/DinisIvanetsD/rigwise/total?color=555555)](https://github.com/DinisIvanetsD/rigwise/releases)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-555555)
![Free](https://img.shields.io/badge/price-free-3fb950)
[![License: MIT](https://img.shields.io/badge/license-MIT-555555)](LICENSE)

### [⬇ Download](https://github.com/DinisIvanetsD/rigwise/releases/latest/download/Rigwise-win-x64.zip) · [Website](https://rigwise-vercel.vercel.app)

<img src="docs/img/diag-en.png" width="820" alt="Rigwise diagnostics">

</div>

## What it does

| | |
|---|---|
| 🔍 **Diagnostics** | Blue screens, unstable RAM, disks, drivers and network, explained in plain words, with a button to fix each one. |
| ⚡ **Optimization** | Profiles for gaming, network, video, music, work and privacy. Every tweak can be undone. |
| 🎮 **Game mode** | Detects your game, measures live ping to the server and shows whether lag comes from your home, your ISP or the server. |
| 📈 **FPS** | Average FPS, 1% lows and stutters in any game (Intel PresentMon, no injection). A 60-second before/after test tells you if a tweak really helped, and every session is recorded so you can replay it and see what caused each drop. |
| 📦 **Apps** | Install and update 50+ popular apps in one go, through Microsoft's winget. |
| 🔧 **Drivers** | Missing or outdated drivers from official sources (NVIDIA, AMD, Microsoft). |
| 🧠 **RAM test** | Checks your memory for errors without restarting the PC. |
| 💾 **Disks** | Disk health (SMART), wear and speed test, duplicate and large-file finder, and a simple backup to another drive. |
| ♻ **File recovery** | Finds deleted files on NTFS, FAT32 and exFAT drives that haven't been overwritten yet. Read-only: it always saves somewhere else. |
| ↶ **History** | Everything the app changed, with Undo. |

In **English** and **Portuguese**. No ads, no account, none of your data sent anywhere.

**If Rigwise helped you, please [star the repo](https://github.com/DinisIvanetsD/rigwise) ⭐. It helps other people find it.**

## Install

1. [Download the ZIP](https://github.com/DinisIvanetsD/rigwise/releases/latest/download/Rigwise-win-x64.zip) and extract it (right-click › Extract All).
2. Open `Rigwise.exe`. If Windows shows the blue SmartScreen warning, click **More info › Run anyway** (the app isn't code-signed yet).
3. Go to **Settings › Install on the PC** to add it to the Start menu. It then updates itself.

**Coming from PC Optimizer (0.12.x or older)?** Just update from inside the app. Version 0.13.0 moves everything to the new name on its own: the app goes to `%LOCALAPPDATA%\Programs\Rigwise`, your settings and history to `%LOCALAPPDATA%\Rigwise`, and the shortcuts and start-with-Windows entry follow.

**FPS without admin:** Windows only lets PresentMon read FPS as administrator or as a member of the *Performance Log Users* group. To add yourself once, run this in an admin PowerShell, then sign out and back in:

```powershell
Add-LocalGroupMember -SID S-1-5-32-559 -Member $env:USERNAME
```

---

<details>
<summary><b>Português</b></summary>

**Descobre porque é que o PC está lento, crasha ou dá lag, e resolve.**

- **Diagnóstico**: ecrãs azuis, RAM instável, discos, drivers e rede, explicados em linguagem simples, com um botão para resolver.
- **Otimização**: perfis para jogos, rede, vídeo, música, trabalho e privacidade. Cada ajuste pode ser desfeito.
- **Modo jogo**: deteta o jogo, mede o ping ao servidor ao vivo e mostra se o lag vem da tua casa, do operador ou do servidor.
- **Apps**: instala e atualiza mais de 50 apps populares de uma vez, pelo winget da Microsoft.
- **Drivers**: em falta ou antigos, das fontes oficiais (NVIDIA, AMD, Microsoft).
- **FPS**: FPS médios, 1% low e engasgos em qualquer jogo, teste antes/depois e replay de cada sessão.
- **Discos**: saúde (SMART), velocidade, duplicados, cópia de segurança e **recuperar ficheiros apagados**.
- **Teste de RAM** sem reiniciar e **Histórico** de tudo o que mudou, com Desfazer.

**Instalar:** descarrega o ZIP, extrai-o e abre o `Rigwise.exe`. Se aparecer o aviso azul do Windows, clica em **Mais informações › Executar mesmo assim** (a app ainda não tem assinatura digital paga). Depois, em **Definições › Instalar no PC**, fica no Menu Iniciar e atualiza-se sozinha.

**Vens do PC Optimizer (0.12.x ou anterior)?** Atualiza dentro da app. A 0.13.0 muda tudo para o nome novo sozinha: a app, as definições, o histórico, os atalhos e o arranque com o Windows.


</details>

## Build from source

The source code is in this repository (C# / .NET 8 / WPF). See [DEVELOPMENT.md](DEVELOPMENT.md) for how to build and run it.

```bash
dotnet run --project src/Rigwise.App
```
