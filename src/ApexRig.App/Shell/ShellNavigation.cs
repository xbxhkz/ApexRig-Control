using ApexRig.App.Pages;
using Wpf.Ui.Controls;

namespace ApexRig.App.Shell;

public sealed record NavItem(string Label, Type PageType, SymbolRegular Icon);

/// <summary>The sidebar's pages, in order (Phase 2 spec §6.3).</summary>
public static class ShellNavigation
{
    public static IReadOnlyList<NavItem> Main { get; } =
    [
        new("Dashboard", typeof(DashboardPage), SymbolRegular.Home24),
        new("Tweaks", typeof(TweaksPage), SymbolRegular.Options24),
        new("Presets", typeof(PresetsPage), SymbolRegular.Sparkle24),
        new("Impact", typeof(ImpactPage), SymbolRegular.DataTrending24),
        new("Power", typeof(PowerPage), SymbolRegular.Battery1024),
        new("Interrupts", typeof(InterruptsPage), SymbolRegular.DeveloperBoard24),
        new("NVIDIA", typeof(NvidiaPage), SymbolRegular.Games24),
        new("AMD", typeof(AmdPage), SymbolRegular.Games24),
        new("Intel", typeof(IntelPage), SymbolRegular.Games24),
        new("History & Restore", typeof(HistoryPage), SymbolRegular.History24),
    ];

    /// <summary>The main items for this PC: each GPU page only appears when that vendor's page is available (several on a
    /// laptop with two GPUs; the Intel page follows <see cref="ApexRig.Core.Platform.IntelVisibility.ShowPage"/>).</summary>
    public static IReadOnlyList<NavItem> MainFor(bool nvidiaAvailable, bool amdAvailable, bool intelAvailable) =>
        Main.Where(n => (nvidiaAvailable || n.PageType != typeof(NvidiaPage)) && (amdAvailable || n.PageType != typeof(AmdPage))
                        && (intelAvailable || n.PageType != typeof(IntelPage))).ToList();

    public static IReadOnlyList<NavItem> Footer { get; } =
    [
        new("Settings", typeof(SettingsPage), SymbolRegular.Settings24),
    ];
}
