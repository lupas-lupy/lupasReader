using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Services;

namespace LupasReader.ViewModels;

public sealed partial class HelpDialogViewModel : ViewModelBase
{
    private readonly AppDatabase _db;

    public LocalizationService Loc { get; }

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _databaseSizeText = "0 MB";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNavTab))]
    [NotifyPropertyChangedFor(nameof(IsViewTab))]
    [NotifyPropertyChangedFor(nameof(IsImageTab))]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab))]
    [NotifyPropertyChangedFor(nameof(IsAboutTab))]
    private int _selectedTabIndex;

    public bool IsNavTab => SelectedTabIndex == 0;
    public bool IsViewTab => SelectedTabIndex == 1;
    public bool IsImageTab => SelectedTabIndex == 2;
    public bool IsGeneralTab => SelectedTabIndex == 3;
    public bool IsAboutTab => SelectedTabIndex == 4;

    public HelpDialogViewModel(LocalizationService loc, AppDatabase db)
    {
        Loc = loc;
        _db = db;
    }

    [RelayCommand]
    public void Open()
    {
        double mb = _db.GetDatabaseSizeMb();
        DatabaseSizeText = string.Format(CultureInfo.CurrentCulture, "{0:0.##} MB", mb);
        IsOpen = true;
    }

    public void OpenTab(int tabIndex)
    {
        SelectedTabIndex = Math.Clamp(tabIndex, 0, 4);
        Open();
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    [RelayCommand]
    private void SelectTab(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
            SelectedTabIndex = idx;
    }
}
