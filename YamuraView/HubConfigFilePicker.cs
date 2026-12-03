using YamuraView.Core;

namespace YamuraView;

/// <summary>
/// Opens and saves the hub's config.ini. Windows uses the native WinRT pickers bound to the app
/// window (as <see cref="TrackMapFilePicker"/> does). Elsewhere a picked file is a copy the app can't
/// write back, so a save writes config.ini into the cache and hands it to the share sheet
/// (Save to Files, or a USB card reader's folder).
/// </summary>
public static class HubConfigFilePicker
{
    /// <summary>True where a picked file can be written back in place.</summary>
    public static bool CanSaveInPlace =>
#if WINDOWS
        true;
#else
        false;
#endif

    /// <summary>Prompts for a config.ini; returns (path, text), or null if cancelled.</summary>
    public static async Task<(string Path, string Text)?> PickOpenAsync()
    {
#if WINDOWS
        Windows.Storage.Pickers.FileOpenPicker picker = new()
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder
        };
        picker.FileTypeFilter.Add(".ini");
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow(picker);
        Windows.Storage.StorageFile? file = await picker.PickSingleFileAsync();
        if (file == null)
        {
            return null;
        }
        return (file.Path, await File.ReadAllTextAsync(file.Path));
#else
        FilePickerFileType fileType = new(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, new[] { "*/*" } },
            { DevicePlatform.iOS, new[] { "public.data", "public.text" } },
            { DevicePlatform.MacCatalyst, new[] { "public.data", "public.text" } },
        });
        FileResult? result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Select the hub's config.ini",
            FileTypes = fileType
        });
        if (result == null)
        {
            return null;
        }
        using Stream stream = await result.OpenReadAsync();
        using StreamReader reader = new(stream);
        return (result.FullPath, await reader.ReadToEndAsync());
#endif
    }

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> (Windows only).</summary>
    public static Task SaveInPlaceAsync(string path, string text) => File.WriteAllTextAsync(path, text);

    /// <summary>
    /// Save As: on Windows a save picker (returns the path, or null if cancelled); elsewhere the file
    /// goes to the share sheet as config.ini (returns null - where it went is up to the user).
    /// </summary>
    public static async Task<string?> SaveAsAsync(string text)
    {
#if WINDOWS
        Windows.Storage.Pickers.FileSavePicker picker = new()
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
            SuggestedFileName = "config"
        };
        picker.FileTypeChoices.Add("Hub configuration", new List<string> { ".ini" });
        InitializeWithWindow(picker);
        Windows.Storage.StorageFile? file = await picker.PickSaveFileAsync();
        if (file == null)
        {
            return null;
        }
        await File.WriteAllTextAsync(file.Path, text);
        return file.Path;
#else
        string path = Path.Combine(FileSystem.CacheDirectory, HubConfigFile.FileName);
        await File.WriteAllTextAsync(path, text);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Save config.ini",
            File = new ShareFile(path)
        });
        return null;
#endif
    }

#if WINDOWS
    static void InitializeWithWindow(object picker)
    {
        Microsoft.UI.Xaml.Window? window = (Application.Current?.Windows[0].Handler?.PlatformView) as Microsoft.UI.Xaml.Window;
        if (window != null)
        {
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }
    }
#endif
}
