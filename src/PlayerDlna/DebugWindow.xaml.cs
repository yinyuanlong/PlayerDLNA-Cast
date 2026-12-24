using System.Collections.Specialized;
using System.Windows;
using PlayerDlna.ViewModels;

namespace PlayerDlna;

public partial class DebugWindow : Window
{
    private bool _scrollPending;

    public DebugWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
            oldVm.LogMessages.CollectionChanged -= OnLogCollectionChanged;

        if (e.NewValue is MainViewModel vm)
        {
            vm.LogMessages.CollectionChanged += OnLogCollectionChanged;
            ScrollLogToEnd();
        }
    }

    private void OnLogCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_scrollPending)
            return;

        _scrollPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                ScrollLogToEnd();
            }
            finally
            {
                _scrollPending = false;
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ScrollLogToEnd()
    {
        if (LogList.Items.Count > 0)
            LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.LogMessages.CollectionChanged -= OnLogCollectionChanged;
    }
}
