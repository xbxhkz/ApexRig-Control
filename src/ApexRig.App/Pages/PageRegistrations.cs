using ApexRig.App.Apply;
using ApexRig.App.Services;
using ApexRig.App.Tweaks;
using ApexRig.Core.Engine;
using Microsoft.Extensions.DependencyInjection;

namespace ApexRig.App.Pages;

/// <summary>Pages are resolved by NavigationView through the service provider.</summary>
public static class PageRegistrations
{
    public static void Add(IServiceCollection s)
    {
        s.AddSingleton<DashboardViewModel>();
        s.AddSingleton<DashboardPage>();
        s.AddSingleton<TweaksViewModel>();
        s.AddSingleton<TweaksPage>();
        s.AddSingleton(sp => new HistoryViewModel(sp.GetRequiredService<CatalogState>(), sp.GetRequiredService<RevertService>(),
            sp.GetRequiredService<ChangeSet>(), () => sp.GetRequiredService<ApplyFlow>().RunAsync()));
        s.AddSingleton<HistoryPage>();
        s.AddSingleton<PresetsPage>();
        s.AddSingleton<ImpactPage>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<SettingsPage>();
    }
}
