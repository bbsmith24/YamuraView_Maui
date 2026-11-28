namespace YamuraView;

/// <summary>
/// One picker for Files > Open: any mix of log files, track maps (.ytm) and videos, sorted
/// by extension afterwards (see MainPage.OnOpenAnyFilesClicked). Windows uses the WinRT
/// picker bound to the app window (MAUI's own crashes there when several files are picked);
/// iOS/Mac open the files
/// in place with security-scoped access, which stays held until <see cref="Finish"/> (the
/// file used as the video keeps it); Android uses the MAUI picker, which copies each file
/// into the app cache.
/// </summary>
public static class OpenFilesPicker
{
    public static readonly string[] LogExtensions = { ".yl5", ".ylg", ".txt", ".csv", ".tsv" };
    public const string TrackMapExtension = ".ytm";

    public static async Task<IReadOnlyList<string>> PickAsync()
    {
#if WINDOWS
        Windows.Storage.Pickers.FileOpenPicker picker = new()
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder
        };
        foreach (string extension in LogExtensions.Append(TrackMapExtension).Concat(VideoFileAccess.Extensions))
        {
            picker.FileTypeFilter.Add(extension);
        }

        Microsoft.UI.Xaml.Window? window = (Application.Current?.Windows[0].Handler?.PlatformView) as Microsoft.UI.Xaml.Window;
        if (window != null)
        {
            IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }

        IReadOnlyList<Windows.Storage.StorageFile> files = await picker.PickMultipleFilesAsync();
        return files.Select(f => f.Path).ToList();
#elif IOS || MACCATALYST
        Finish(null); // anything left over from an earlier pick
        Foundation.NSUrl[] urls = await DocumentPicker.PickAsync(
            new[] { UniformTypeIdentifiers.UTTypes.Data, UniformTypeIdentifiers.UTTypes.Movie }, allowMultiple: true);
        List<string> paths = new();
        foreach (Foundation.NSUrl url in urls)
        {
            if (url.Path is string path)
            {
                pending[path] = (url, url.StartAccessingSecurityScopedResource());
                paths.Add(path);
            }
        }
        return paths;
#else
        IEnumerable<FileResult?> results = await FilePicker.Default.PickMultipleAsync(new PickOptions
        {
            PickerTitle = "Select log files, a track map and/or a video",
            FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "*/*" } },
            })
        });
        return results.Where(r => r != null).Select(r => r!.FullPath).ToList();
#endif
    }

    /// <summary>Done with the picked files: releases their iOS/Mac file access, except the
    /// one now loaded as the video (<paramref name="videoPath"/>), which is handed to
    /// <see cref="VideoFileAccess"/> to hold until the video is closed. No-op elsewhere.</summary>
    public static void Finish(string? videoPath)
    {
#if IOS || MACCATALYST
        foreach ((string path, (Foundation.NSUrl url, bool accessing)) in pending)
        {
            if (path == videoPath)
            {
                VideoFileAccess.Adopt(url, accessing);
            }
            else if (accessing)
            {
                url.StopAccessingSecurityScopedResource();
            }
        }
        pending.Clear();
#endif
    }

#if IOS || MACCATALYST
    private static readonly Dictionary<string, (Foundation.NSUrl Url, bool Accessing)> pending = new();
#endif
}
