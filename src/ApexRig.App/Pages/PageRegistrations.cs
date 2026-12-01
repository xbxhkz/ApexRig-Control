using ApexRig.App.Tweaks;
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
        s.AddSingleton<HistoryPage>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<SettingsPage>();
    }
}
