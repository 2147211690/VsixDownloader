using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VsixDownloader.ViewModels;

namespace VsixDownloader.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        if (this.FindControl<Button>("BrowseButton") is { } browse)
            browse.Click += async (_, _) => await PickFolderAsync();
    }

    private async Task PickFolderAsync()
    {
        if (DataContext is not MainWindowViewModel vm) return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择下载目录",
            AllowMultiple = false,
        });

        if (folders.Count > 0)
            vm.DownloadDirectory = folders[0].Path.LocalPath;
    }
}
