using System.Windows;
using System.Windows.Controls;

namespace Rigwise.App;

/// <summary>
/// O menu lateral tem 5 áreas; cada área junta as abas de um assunto e mostra-as como separadores ao lado do menu.
/// As abas continuam a ser as mesmas: só muda a forma de lá chegar.
/// </summary>
public partial class MainWindow
{
    public static readonly (string Key, string[] Tabs)[] Areas =
    {
        ("home", new[] { "HomeTab" }),
        ("games", new[] { "FpsTab", "NetworkTab" }),
        ("optimize", new[] { "OptimizeTab", "StorageTab", "StartupTab" }),
        ("problems", new[] { "DiagTab", "HealthTab", "DriversTab", "RamTab" }),
        // "Mais" abre uma grelha de atalhos; as páginas daqui não têm separadores, só "← Mais"
        ("more", new[] { "MoreTab", "ComponentsTab", "MonitorTab", "ProcessesTab", "AnalyticsTab", "RecorderTab", "AppsTab",
            "ServicesTab", "SecurityTab", "UpdatesTab", "WifiTab", "PeripheralsTab", "InventoryTab", "HistoryTab",
            "NotificationsTab", "SettingsTab" }),
    };

    /// <summary>A área de uma aba.</summary>
    public static string? AreaOf(string? tab) => Areas.FirstOrDefault(a => a.Tabs.Contains(tab)).Key;

    /// <summary>A última aba aberta em cada área: voltar a uma área abre onde se estava.</summary>
    readonly Dictionary<string, string> _lastTabInArea = new();

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string area } || Tabs is null) return;
        var current = (Tabs.SelectedItem as TabItem)?.Name;
        if (AreaOf(current) == area) return; // já está nesta área (a sincronização chamou isto)
        var tabs = Areas.First(a => a.Key == area).Tabs;
        var target = area != "more" && _lastTabInArea.TryGetValue(area, out var last) ? last : tabs[0];
        if (FindName(target) is TabItem tab) Tabs.SelectedItem = tab;
    }

    void Settings_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = SettingsTab;

    void MoreTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name } && FindName(name) is TabItem tab) Tabs.SelectedItem = tab;
    }

    /// <summary>Marca a área da aba aberta e mostra os separadores dessa área. Chamado a cada mudança de aba.</summary>
    void SyncNav()
    {
        var name = (Tabs.SelectedItem as TabItem)?.Name;
        var area = AreaOf(name);
        if (area != null && name != null) _lastTabInArea[area] = name;
        foreach (var nav in NavPanel.Children.OfType<RadioButton>())
        {
            var on = (string)nav.Tag == area;
            if (nav.IsChecked != on) nav.IsChecked = on;
        }

        SubNavPanel.Children.Clear();
        var tabs = Areas.FirstOrDefault(a => a.Key == area).Tabs;
        // em "Mais" seriam separadores demais: só um botão para voltar à grelha
        if (area == "more") tabs = name == "MoreTab" ? null : new[] { "MoreTab", name! };
        if (tabs is not { Length: > 1 }) return;
        foreach (var t in tabs)
        {
            if (FindName(t) is not TabItem tab) continue;
            var chip = new RadioButton
            {
                Content = t == "MoreTab" && area == "more" ? "← " + tab.Header : tab.Header, // já traduzido pelo Localizer
                Tag = t,
                GroupName = "subnav",
                IsChecked = t == name,
                Margin = new Thickness(0, 0, 6, 0),
                Style = (Style)FindResource("ChipButton"),
            };
            chip.Checked += (_, _) => Tabs.SelectedItem = tab;
            SubNavPanel.Children.Add(chip);
        }
    }
}
