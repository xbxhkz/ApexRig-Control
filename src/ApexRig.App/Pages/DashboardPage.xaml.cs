using System.ComponentModel;
using System.Windows.Controls;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Pages;

public partial class DashboardPage : Page
{
    private readonly DashboardViewModel _vm;

    public DashboardPage(DashboardViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => CountAll();
        vm.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DashboardViewModel.TotalTweaks) or nameof(DashboardViewModel.AppliedSafe)
            or nameof(DashboardViewModel.AppliedAdvanced) or nameof(DashboardViewModel.AppliedCritical))
            Dispatcher.Invoke(CountAll);
    }

    private void CountAll()
    {
        MotionHelper.CountUp(TotalText, _vm.TotalTweaks);
        MotionHelper.CountUp(SafeText, _vm.AppliedSafe);
        MotionHelper.CountUp(AdvancedText, _vm.AppliedAdvanced);
        MotionHelper.CountUp(CriticalText, _vm.AppliedCritical);
    }
}
