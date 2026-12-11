using System.IO;
using System.Windows;
using Rigwise.Core.Settings;
using Rigwise.Core.Updates;
using Rigwise.Core.Util;

namespace Rigwise.App;

public partial class App : Application
{
    public static string LogPath => Path.Combine(Rigwise.Core.Settings.AppSettings.DataFolder, "error.log");

    const string MutexName = @"Local\Rigwise.SingleInstance";
    const string ShowEventName = @"Local\Rigwise.Show";
    Mutex? _single;
    EventWaitHandle? _showEvent;

    /// <summary>
    /// Abre um "issue" novo no repositório público das versões, com o erro já escrito (sem o nome de utilizador).
    /// Nada é enviado sozinho: a pessoa vê o texto no browser e decide se envia.
    /// </summary>
    static void ReportError(Exception ex)
    {
        var body = Rigwise.Core.Util.PcSummary.Redact(
            $"**Versão:** {Rigwise.App.MainWindow.AppVersion} · Windows build {Environment.OSVersion.Version.Build}\n\n" +
            "**O que estava a fazer:** \n\n```\n" + ex + "\n```");
        if (body.Length > 5000) body = body[..5000] + "\n```"; // o URL tem limite de tamanho
        var url = "https://github.com/DinisIvanetsD/rigwise/issues/new?title=" +
                  Uri.EscapeDataString(Rigwise.Core.Util.PcSummary.Redact("Erro: " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0])) + "&body=" + Uri.EscapeDataString(body);
        Rigwise.Core.Util.Shell.Open(url);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true; // a app continua a funcionar
            var answer = MessageBox.Show(
                Loc.T($"Aconteceu um erro inesperado, mas a app continua a funcionar.\n\n{args.Exception.Message}\n\n") +
                Loc.T($"Os detalhes ficaram em {LogPath}.\nReportar o erro? Abre uma página no GitHub já preenchida; revês e envias tu."),
                Loc.T("Rigwise — erro inesperado"), MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes) ReportError(args.Exception);
        };
        // erros em tarefas de fundo: só ficam no registo (não incomodam o utilizador)
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Log(ex);
        };
        base.OnStartup(e);
        var args = e.Args;
        AppSettings.MoveOldDataFolder(); // antes de ler as definições
        if (StartedUnderOldName(args)) { Shutdown(); return; }
        Loc.Language = AppSettings.Current.Language ?? "auto";
        Localizer.Register();
        Installer.CleanUpOldName();

        // na versão da Microsoft Store é a Store que instala, atualiza e desinstala
        if (Packaging.IsPackaged && (args.Contains("--uninstall") || args.Contains("--install") || args.Contains("--update")))
        {
            Shutdown(1);
            return;
        }

        if (args.Contains("--uninstall"))
        {
            RunUninstall();
            Shutdown();
            return;
        }

        // instalação sem janelas (ex.: scripts): --install [--desktop]; código de saída 0 = instalada
        if (args.Contains("--install"))
        {
            _ = InstallFromCommandLineAsync(args.Contains("--desktop"));
            return;
        }

        // cópia de segurança agendada (Tarefas Agendadas): sem janelas; 0 = copiada, 1 = erro, 2 = sem destino
        if (args.Contains(Rigwise.Core.Storage.BackupSchedule.Argument))
        {
            _ = Task.Run(() =>
            {
                try { return Rigwise.Core.Storage.BackupSchedule.RunScheduled(AppSettings.Current) is null ? 2 : 0; }
                catch (Exception ex) { Log(ex); return 1; }
            }).ContinueWith(t => Dispatcher.Invoke(() => Shutdown(t.Result)));
            return;
        }

        // atualização sem janelas: 0 = atualizada (ou já estava), 1 = erro
        if (args.Contains("--update"))
        {
            _ = UpdateFromCommandLineAsync();
            return;
        }

        // só uma cópia aberta: se já houver uma, pede-lhe para aparecer e sai
        // (o modo de capturas para desenvolvimento pode correr ao lado)
        var screenshots = args.Contains("--screenshots");
        if (!screenshots)
        {
            _single = new Mutex(true, MutexName, out var first);
            // reaberta como administrador: a janela antiga ainda está a fechar, espera por ela em vez de desistir
            if (!first && (args.Contains("--diag") || args.Contains("--elevated")))
            {
                try { first = _single.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { first = true; }
            }
            if (!first)
            {
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                Shutdown();
                return;
            }
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }

        // ecrã de abertura nativo: aparece antes de a janela principal se montar (~0,4 s) e desvanece quando ela está desenhada
        var tray = args.Contains("--tray");
        SplashScreen? splash = null;
        if (!tray && !screenshots)
        {
            splash = new SplashScreen("splash.png");
            splash.Show(false, true);
        }
        MainWindow window;
        try { window = new MainWindow(); }
        catch { splash?.Close(TimeSpan.Zero); throw; }
        MainWindow = window;
        if (_showEvent != null)
        {
            var ev = _showEvent;
            new Thread(() =>
            {
                try
                {
                    while (ev.WaitOne()) window.Dispatcher.BeginInvoke(window.ShowFromTray);
                }
                catch (ObjectDisposedException) { } // a app está a fechar
            }) { IsBackground = true }.Start();
        }

        window.ContentRendered += (_, _) => splash?.Close(TimeSpan.FromMilliseconds(250));
        if (args.Contains("--update-failed")) // o script de atualização não conseguiu copiar tudo
            window.ContentRendered += (_, _) => MessageBox.Show(window,
                Loc.T("A atualização não terminou: alguns ficheiros estavam em uso (antivírus, ou outra janela da app).\n\nTenta outra vez em Mais → Definições → Atualizações da app."),
                Loc.T("Atualizar Rigwise"), MessageBoxButton.OK, MessageBoxImage.Warning);
        if (tray && !screenshots) window.StartHidden();
        else window.Show();
    }

    /// <summary>
    /// O atualizador das versões antigas só conhece o executável com o nome antigo: copia esta versão para a pasta
    /// antiga e abre-a com esse nome. Aqui muda-se a instalação para a pasta nova e abre-se o Rigwise.exe.
    /// Devolve true se abriu o Rigwise.exe (esta cópia deve fechar).
    /// </summary>
    static bool StartedUnderOldName(string[] args)
    {
        if (Packaging.IsPackaged || !Path.GetFileName(Environment.ProcessPath ?? "").Equals(OldName.Exe, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            var exe = Installer.IsRunningOldInstall
                ? Task.Run(() => Installer.MoveOldInstallAsync(Rigwise.App.MainWindow.AppVersion)).GetAwaiter().GetResult()
                : Path.Combine(AppContext.BaseDirectory, "Rigwise.exe");
            if (!File.Exists(exe)) return false;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, string.Join(" ", args.Select(a => $"\"{a}\""))) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log(ex); // não deu para mudar: continua a funcionar a partir da pasta antiga e tenta no próximo arranque
            return false;
        }
    }

    /// <summary>Liberta o "só uma cópia" (antes de abrir outra cópia da app, ex.: a instalada).</summary>
    public void ReleaseSingleInstance()
    {
        try { _single?.ReleaseMutex(); } catch { }
        _single?.Dispose();
        _single = null;
        _showEvent?.Dispose();
        _showEvent = null;
    }

    async Task InstallFromCommandLineAsync(bool desktop)
    {
        try
        {
            await Installer.InstallAsync(desktop, Rigwise.App.MainWindow.AppVersion);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Log(ex);
            Shutdown(1);
        }
    }

    async Task UpdateFromCommandLineAsync()
    {
        try
        {
            Updater.AppVersion = new Version(Rigwise.App.MainWindow.AppVersion);
            var r = await Updater.CheckAsync();
            if (r.State == UpdateState.Available && r.Release is ReleaseInfo rel)
                Updater.Apply(await Updater.PrepareAsync(rel, null));
            Shutdown(r.State is UpdateState.Available or UpdateState.UpToDate ? 0 : 1);
        }
        catch (Exception ex)
        {
            Log(ex);
            Shutdown(1);
        }
    }

    static void RunUninstall()
    {
        if (MessageBox.Show(Loc.T("Desinstalar o Rigwise?\n\nOs ajustes que aplicaste continuam como estão. Se quiseres voltar ao estado original, ") +
                            Loc.T("abre a app e usa \"Reverter tudo\" na Otimização antes de desinstalar."),
                Loc.T("Desinstalar Rigwise"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var removeData = MessageBox.Show(Loc.T("Apagar também os dados da app (histórico, definições e backups dos ajustes)?\n\n") +
                                         Loc.T("Se disseres que não, ficam guardados para uma futura instalação."),
            Loc.T("Desinstalar Rigwise"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        try
        {
            Installer.Uninstall(removeData);
            MessageBox.Show(Loc.T("O Rigwise foi desinstalado."), "Rigwise");
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.T("Não foi possível desinstalar: ") + ex.Message, "Rigwise");
        }
    }

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            // não deixa o registo crescer para sempre: acima de 1 MB passa a error.old.log
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > 1 << 20) File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.log"), true);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] v{Rigwise.App.MainWindow.AppVersion} {ex}\n\n");
        }
        catch { }
    }
}
