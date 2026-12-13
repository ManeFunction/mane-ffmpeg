using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Views;

/// <summary>The Export frames dialog (see <see cref="ExportFramesViewModel"/>); closes with the options, or null.</summary>
public partial class ExportFramesWindow : Window
{
    public ExportFramesWindow()
    {
        InitializeComponent();
        // Its folder field needs Cut, Copy and Paste, which macOS only offers through the Edit menu.
        EditMenu.Attach(this);
    }

    public ExportFramesWindow(ExportFramesViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose = options => Close(options);
        vm.InstallFormatsAsync = async () =>
        {
            await new SetupWindow(SetupViewModel.ForImageFormats()).ShowModal(this);
            return AppServices.Instance.Tools is { } tools ? await ImageFormatSupport.OfAsync(tools) : null;
        };
        vm.PickFolder = async () =>
        {
            var start = vm.OutputFolder is { } folder && Directory.Exists(folder)
                ? await StorageProvider.TryGetFolderFromPathAsync(folder) : null;
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Export frames to",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            return picked.FirstOrDefault()?.TryGetLocalPath();
        };
    }

    public Task<FrameExportOptions?> ShowAsync(Window owner) => this.ShowModal<FrameExportOptions?>(owner);
}
