using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ManeFfmpeg.Core.Ffmpeg;
using ManeFfmpeg.UI.Services;
using ManeFfmpeg.UI.ViewModels;

namespace ManeFfmpeg.UI.Views;

/// <summary>The Convert audio dialog (see <see cref="ConvertAudioViewModel"/>); closes with the options, or null.</summary>
public partial class ConvertAudioWindow : Window
{
    public ConvertAudioWindow()
    {
        InitializeComponent();
        // Its folder field needs Cut, Copy and Paste, which macOS only offers through the Edit menu.
        EditMenu.Attach(this);
    }

    public ConvertAudioWindow(ConvertAudioViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose = options => Close(options);
        vm.PickFolder = async () =>
        {
            var start = vm.OutputFolder is { } folder && Directory.Exists(folder)
                ? await StorageProvider.TryGetFolderFromPathAsync(folder) : null;
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Save converted files to",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            return picked.FirstOrDefault()?.TryGetLocalPath();
        };
    }

    public Task<AudioConversionOptions?> ShowAsync(Window owner) => this.ShowModal<AudioConversionOptions?>(owner);
}
