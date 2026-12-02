using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ApexRig.App.Impact;
using MotionHelper = ApexRig.App.Motion.Motion;

namespace ApexRig.App.Pages;

public partial class ImpactPage : Page
{
    private static readonly TimeSpan BarStagger = TimeSpan.FromMilliseconds(60);
    private readonly ImpactViewModel _vm;

    public ImpactPage(ImpactViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => { CountSummary(); GrowBars(); };
        vm.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ImpactViewModel.Summary)) Dispatcher.Invoke(CountSummary);
        if (e.PropertyName == nameof(ImpactViewModel.Rows)) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, GrowBars);
    }

    private void CountSummary()
    {
        MotionHelper.CountUp(SafeCount, _vm.Summary.Safe);
        MotionHelper.CountUp(AdvancedCount, _vm.Summary.Advanced);
        MotionHelper.CountUp(CriticalCount, _vm.Summary.Critical);
    }

    /// <summary>Paired bars grow into place, 60 ms apart (spec §6.5).</summary>
    private void GrowBars()
    {
        for (var i = 0; i < RowList.Items.Count; i++)
        {
            if (RowList.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp || RowList.Items[i] is not MetricRow row) continue;
            cp.ApplyTemplate();
            var template = cp.ContentTemplate;
            if (template.FindName("BarTrack", cp) is not FrameworkElement track) continue;
            var width = track.ActualWidth;
            var delay = TimeSpan.FromTicks(BarStagger.Ticks * i);
            if (template.FindName("BeforeBar", cp) is FrameworkElement before) MotionHelper.GrowWidth(before, row.BeforeFraction * width, delay);
            if (template.FindName("AfterBar", cp) is FrameworkElement after) MotionHelper.GrowWidth(after, row.AfterFraction * width, delay);
        }
    }
}
