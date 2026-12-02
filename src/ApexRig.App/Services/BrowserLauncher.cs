using System.Diagnostics;

namespace ApexRig.App.Services;

/// <summary>
/// Opens a web page from the always-elevated app without giving the browser admin rights: the URL is handed to
/// explorer.exe, which passes it to the user's already-running, unelevated shell to open in their default browser.
/// </summary>
public static class BrowserLauncher
{
    public static ProcessStartInfo StartInfoFor(Uri page)
    {
        if (page.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("Only https pages are opened.", nameof(page));
        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(page.AbsoluteUri);
        return psi;
    }

    public static void Open(Uri page) => Process.Start(StartInfoFor(page))?.Dispose();
}
