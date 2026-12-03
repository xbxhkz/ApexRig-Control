using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ApexRig.App.Controls;
using ApexRig.Core.Catalog;
using ApexRig.Core.Engine;
using ApexRig.Core.Platform;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ApexRig.App.Apply;

/// <summary>WPF-UI ContentDialogs for the apply flow. Content is built in code from the plan/result.</summary>
public sealed class DialogService(CatalogLookup lookup) : IDialogService
{
    /// <summary>Set by the main window once it exists.</summary>
    public ContentDialogHost? Host { get; set; }

    public async Task<bool> ConfirmReview(BatchPlan plan)
    {
        var body = new StackPanel();
        Add(body, Label("CHANGES"));
        foreach (var c in plan.Changes)
            Add(body, Text($"{c.Kind switch { ChangeKind.Apply => "Apply", ChangeKind.ResetToDefault => "Reset to Windows default", _ => "Undo" }} — {c.Tweak.Title}" +
                           $"  [{c.Tweak.Tier}]{(c.AddedAsDependency ? "  (required by another change)" : "")}",
                bold: false, brush: c.Tweak.Tier == Tier.Safe ? null : TierBrush(c.Tweak.Tier)));

        if (plan.Skipped.Count > 0)
        {
            Add(body, Label("CAN'T BE UNDONE AUTOMATICALLY"));
            foreach (var sk in plan.Skipped) Add(body, Text("– " + sk.Message, brush: TierBrush(Tier.Advanced)));
        }
        if (plan.Blocking.Count > 0)
        {
            Add(body, Label("CAN'T APPLY YET"));
            foreach (var b in plan.Blocking) Add(body, Text("✕ " + b.Message, brush: TierBrush(Tier.Critical)));
        }
        foreach (var (title, w) in plan.ActiveWarnings)
            Add(body, new InfoBar
            {
                IsOpen = true, IsClosable = false, Title = title, Message = w.Message, Margin = new Thickness(0, 6, 0, 0),
                Severity = w.Severity == Severity.High ? InfoBarSeverity.Error : InfoBarSeverity.Warning,
            });
        if (plan.Breaks.Count > 0)
        {
            Add(body, Label("THIS WILL STOP WORKING"));
            foreach (var (title, b) in plan.Breaks) Add(body, Text($"⚠ {b.Feature} — {b.Detail}  ({title})"));
        }
        Add(body, Label("BEFORE APPLYING"));
        Add(body, Text("A System Restore point is created and every original value is recorded, so each change can be undone from History & Restore."));
        if (plan.Restart != RestartKind.None) Add(body, Text(RestartLine(plan.Restart), bold: true));

        var result = await Show(new ContentDialog(Host)
        {
            Title = $"Review {plan.Changes.Count} change{(plan.Changes.Count == 1 ? "" : "s")}",
            Content = Scroll(body),
            PrimaryButtonText = "Apply",
            IsPrimaryButtonEnabled = plan.CanExecute,
            PrimaryButtonAppearance = plan.HighestTier == Tier.Safe ? ControlAppearance.Primary : ControlAppearance.Caution,
            CloseButtonText = "Cancel",
        });
        return result == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmCritical(IReadOnlyList<TweakDefinition> critical)
    {
        var body = new StackPanel();
        Add(body, Text("These changes can stop Windows from starting or remove important protections. " +
                       "Read the worst case and how to recover before you continue.", bold: true));
        foreach (var t in critical)
        {
            Add(body, Label(t.Title.ToUpperInvariant()));
            foreach (var b in t.Breaks) Add(body, Text($"⚠ {b.Feature} — {b.Detail}", brush: TierBrush(Tier.Critical)));
            Add(body, Text("If something goes wrong: " + t.Recovery));
        }
        Add(body, Text("A System Restore point will be created first. If one can't be, you'll be asked how to proceed."));

        var dialog = new ContentDialog(Host)
        {
            Title = "Critical changes — confirm",
            CloseButtonText = "Cancel",
            CloseButtonAppearance = ControlAppearance.Primary,
        };
        var hold = new HoldToConfirmButton("Hold to apply critical changes") { Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        hold.Confirmed += (_, _) => dialog.Hide(ContentDialogResult.Primary);
        Add(body, hold);
        dialog.Content = Scroll(body);
        return await Show(dialog) == ContentDialogResult.Primary;
    }

    public async Task<RestorePointChoice?> ResolveRestorePointBlocked(RestorePointResult r)
    {
        RestorePointChoice? choice = null;
        var body = new StackPanel();
        Add(body, Text(r.Outcome switch
        {
            RestorePointOutcome.RateLimited => "Windows only allows one restore point every 24 hours, and one was already made today.",
            RestorePointOutcome.Disabled => "System Restore is off on this PC.",
            _ => $"Windows could not create a restore point ({r.Detail}).",
        }, bold: true));
        Add(body, Text("Critical changes are blocked until there is a way back. Choose how to continue:"));

        var check = new CheckBox { Content = "I have my own backup — proceed anyway", Margin = new Thickness(0, 12, 0, 0) };
        var proceed = new Wpf.Ui.Controls.Button { Content = "Continue without a restore point", IsEnabled = false, Margin = new Thickness(0, 6, 0, 0), Appearance = ControlAppearance.Danger };
        check.Checked += (_, _) => proceed.IsEnabled = true;
        check.Unchecked += (_, _) => proceed.IsEnabled = false;
        Add(body, check);
        Add(body, proceed);

        var dialog = new ContentDialog(Host)
        {
            Title = "No restore point",
            Content = body,
            PrimaryButtonText = r.Outcome switch
            {
                RestorePointOutcome.Disabled => "Turn on System Restore and continue",
                RestorePointOutcome.RateLimited => "Allow one extra restore point now",
                _ => "Try again",
            },
            CloseButtonText = "Cancel",
        };
        proceed.Click += (_, _) => { choice = RestorePointChoice.OwnBackup; dialog.Hide(ContentDialogResult.None); };

        var res = await Show(dialog);
        if (res == ContentDialogResult.Primary)
            choice = r.Outcome switch
            {
                RestorePointOutcome.Disabled => RestorePointChoice.EnableSystemRestore,
                RestorePointOutcome.RateLimited => RestorePointChoice.LiftLimitOnce,
                _ => RestorePointChoice.Default,
            };
        return choice;
    }

    public async Task ShowResult(BatchResult r)
    {
        var body = new StackPanel();
        Add(body, Text(r.RestorePoint.Outcome == RestorePointOutcome.Created
            ? "✓ Restore point created."
            : $"No restore point was created ({r.RestorePoint.Detail ?? r.RestorePoint.Outcome.ToString()}). Changes can still be undone from History & Restore.",
            brush: r.RestorePoint.Outcome == RestorePointOutcome.Created ? null : TierBrush(Tier.Advanced)));
        foreach (var i in r.Items)
            Add(body, Text(i.Outcome switch
            {
                ItemOutcome.Applied => $"✓ Applied — {lookup.Title(i.TweakId)}",
                ItemOutcome.Reverted => $"↺ Undone — {lookup.Title(i.TweakId)}",
                ItemOutcome.SkippedTargetMissing => $"– Skipped (not found on this PC) — {lookup.Title(i.TweakId)}",
                _ => $"✕ Failed — {lookup.Title(i.TweakId)}: {i.Error}",
            }, brush: i.Outcome == ItemOutcome.Failed ? TierBrush(Tier.Critical) : null));
        if (r.Outcome == BatchOutcome.CompletedWithErrors)
            Add(body, Text("Failed changes stay in Pending so you can retry or discard them."));
        if (r.Restart != RestartKind.None) Add(body, Text(RestartLine(r.Restart), bold: true));

        var dialog = new ContentDialog(Host)
        {
            Title = r.Outcome == BatchOutcome.Completed ? "Done" : "Done, with problems",
            Content = Scroll(body),
            CloseButtonText = "Close",
            PrimaryButtonText = r.Restart switch
            {
                RestartKind.Reboot => "Restart now",
                RestartKind.SignOut => "Sign out now",
                _ => "",
            },
        };
        if (await Show(dialog) == ContentDialogResult.Primary)
            Process.Start(new ProcessStartInfo("shutdown.exe", r.Restart == RestartKind.Reboot ? "/r /t 0" : "/l") { CreateNoWindow = true });
    }

    public async Task<bool> Ask(string title, string message, string yes)
    {
        var body = new StackPanel();
        Add(body, Text(message));
        var dialog = new ContentDialog(Host)
        {
            Title = title,
            Content = Scroll(body),
            PrimaryButtonText = yes,
            PrimaryButtonAppearance = ControlAppearance.Caution,
            CloseButtonText = "Cancel",
        };
        return await Show(dialog) == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> Show(ContentDialog d)
    {
        if (Host is null) throw new InvalidOperationException("Dialog host not set");
        d.DialogMaxWidth = 720;
        DialogStyling.Apply(d);
        return await d.ShowAsync();
    }

    private static string RestartLine(RestartKind r) => r switch
    {
        RestartKind.Reboot => "Restart your PC for these changes to take full effect.",
        RestartKind.SignOut => "Sign out and back in for these changes to take full effect.",
        RestartKind.Explorer => "Explorer (taskbar and desktop) will restart briefly.",
        _ => "",
    };

    private static ScrollViewer Scroll(UIElement e) => new() { Content = e, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static void Add(Panel p, UIElement e) => p.Children.Add(e);
    private static Brush TierBrush(Tier t) => (Brush)Application.Current.Resources[t == Tier.Critical ? "TierCriticalBrush" : "TierAdvancedBrush"];

    private static TextBlock Label(string s) => new()
    {
        Text = s, FontSize = 12, Margin = new Thickness(0, 12, 0, 4),
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };

    private static TextBlock Text(string s, bool bold = false, Brush? brush = null)
    {
        var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
        if (bold) t.FontWeight = FontWeights.SemiBold;
        if (brush is not null) t.Foreground = brush;
        return t;
    }
}

/// <summary>Tweak id → title for result messages.</summary>
public sealed class CatalogLookup(TweakCatalog catalog)
{
    public string Title(string id) => catalog.Find(id)?.Title ?? id;
}
