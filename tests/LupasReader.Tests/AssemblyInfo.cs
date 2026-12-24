using Xunit;

// Multiple ViewModel tests share the process-wide Avalonia Dispatcher.UIThread singleton.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
