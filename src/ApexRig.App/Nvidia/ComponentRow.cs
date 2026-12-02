using ApexRig.Core.NvidiaDriver;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ApexRig.App.Nvidia;

/// <summary>One row of the Driver tab's component checklist. Toggling asks the view model, which recomputes the closure.</summary>
public sealed partial class ComponentRow(ComponentInfo info, Action<ComponentRow, bool> toggled) : ObservableObject
{
    private bool _isOn;

    public ComponentInfo Info => info;
    public string Package => info.Package;
    public string Title => info.Title;
    public string Description => info.Description;
    public string WithoutIt => "Without it: " + info.WithoutIt;
    public bool IsRequired => info.Required;
    public bool CanToggle => !info.Required;

    /// <summary>Bound two-way to the checkbox. The required display driver can't be turned off.</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (value == _isOn) return;
            if (IsRequired) { OnPropertyChanged(); return; }   // snap the checkbox back
            toggled(this, value);
        }
    }

    /// <summary>"Needed by NVIDIA App" when the row is on only because something chosen needs it.</summary>
    [ObservableProperty] public partial string? PulledInBy { get; internal set; }

    internal void SetOn(bool on) => SetProperty(ref _isOn, on, nameof(IsOn));
}
