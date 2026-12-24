using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LupasReader.ViewModels;

namespace LupasReader.Views;

public partial class AudioExportWindow : Window
{
    public AudioExportWindow()
    {
        InitializeComponent();
        Closing += OnWindowClosing;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is AudioExportDialogViewModel vm)
        {
            vm.RequestClose = Close;
            vm.BrowsePathAsync = BrowsePathAsync;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (DataContext is AudioExportDialogViewModel vm && (vm.IsExporting || vm.IsDownloadingFfmpeg))
        {
            vm.CancelOrCloseCommand.Execute(null);
            e.Cancel = true;
        }
    }

    private async Task<string?> BrowsePathAsync(bool isFileTarget, string currentPath, string ext)
    {
        var sp = StorageProvider;
        if (sp is null) return null;

        IStorageFolder? startFolder = null;
        try
        {
            string? dir = isFileTarget ? Path.GetDirectoryName(currentPath) : currentPath;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                startFolder = await sp.TryGetFolderFromPathAsync(dir);
        }
        catch { }

        if (isFileTarget)
        {
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedStartLocation = startFolder,
                SuggestedFileName = Path.GetFileName(currentPath),
                DefaultExtension = ext,
                FileTypeChoices = new List<FilePickerFileType>
                {
                    new(ext.ToUpperInvariant()) { Patterns = new[] { $"*.{ext}" } }
                }
            });
            return file?.TryGetLocalPath();
        }
        else
        {
            var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                SuggestedStartLocation = startFolder,
                AllowMultiple = false
            });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }
    }
}
