using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rigwise.Core.Updates;
using Rigwise.Core.Util;

namespace Rigwise.App;

public enum UpdateChoice { Later, Update, Skip }

/// <summary>Janela "há uma versão nova", no tema da app (em vez da MessageBox do Windows).</summary>
public static class UpdateDialog
{
    public static UpdateChoice Ask(Window owner, ReleaseInfo rel)
    {
        var res = Application.Current.Resources;
        var win = new Window
        {
            Title = Loc.T("Atualizar Rigwise"),
            Owner = owner,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = (Brush)res["BgBrush"],
            Foreground = (Brush)res["TextBrush"],
            FontFamily = (FontFamily)Application.Current.FindResource("AppFont"),
            FontSize = 13,
        };
        WindowTheme.Apply(win);
        var choice = UpdateChoice.Later;

        // cabeçalho: logo + título + versões
        var head = new DockPanel();
        var logo = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Rigwise;component/logo.png")), Width = 52, Height = 52, Margin = new Thickness(0, 0, 14, 0) };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(logo, Dock.Left);
        head.Children.Add(logo);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = Loc.T("Há uma versão nova"), FontSize = 20, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock
        {
            Text = $"{Updater.AppVersion.ToString(3)}  →  {rel.Version.ToString(3)}",
            Foreground = (Brush)res["AccentBrush"], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0),
        });
        head.Children.Add(titles);

        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        panel.Children.Add(head);

        var notes = string.IsNullOrWhiteSpace(rel.Notes) ? "" : Updater.PlainNotes(rel.Notes);
        if (notes.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = Loc.T("O que muda"), Foreground = (Brush)res["MutedBrush"], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 6) });
            panel.Children.Add(new Border
            {
                Background = (Brush)res["CardBrush"], BorderBrush = (Brush)res["LineBrush"], BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 6, 10),
                Child = new ScrollViewer
                {
                    MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, 0, 8, 0) },
                },
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("A app fecha, atualiza-se e volta a abrir sozinha. As tuas definições e o histórico ficam."),
            Foreground = (Brush)res["MutedBrush"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0),
        });

        var skip = new Button { Content = Loc.T("Saltar esta versão"), Style = (Style)res["RowButton"], Margin = new Thickness(0) };
        var later = new Button { Content = Loc.T("Mais tarde"), IsCancel = true };
        var update = new Button { Content = Loc.T("Atualizar agora"), IsDefault = true, Style = (Style)res["PrimaryButton"], Margin = new Thickness(8, 0, 0, 0) };
        skip.Click += (_, _) => { choice = UpdateChoice.Skip; win.Close(); };
        update.Click += (_, _) => { choice = UpdateChoice.Update; win.Close(); };

        var buttons = new DockPanel { Margin = new Thickness(0, 20, 0, 0), LastChildFill = false };
        DockPanel.SetDock(skip, Dock.Left);
        DockPanel.SetDock(update, Dock.Right);
        DockPanel.SetDock(later, Dock.Right);
        buttons.Children.Add(skip);
        buttons.Children.Add(update);
        buttons.Children.Add(later);
        panel.Children.Add(buttons);

        win.Content = panel;
        win.Loaded += (_, _) => update.Focus();
        win.ShowDialog();
        return choice;
    }
}
