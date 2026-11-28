namespace YamuraView;

/// <summary>
/// The loaded action-camera video's file (videos are picked in Files &gt; Open - see
/// <see cref="OpenFilesPicker"/>). On iOS and Mac Catalyst the file is opened in place, and
/// its security-scoped access is held here until <see cref="Release"/>: without it AVPlayer
/// and the GPMF reader are refused ("you don't have permission to view it"). No-op elsewhere.
/// </summary>
public static class VideoFileAccess
{
    public static readonly string[] Extensions = { ".mp4", ".mov", ".m4v", ".lrv" };

    /// <summary>Gives up access to the current video's file (iOS/Mac; no-op elsewhere).
    /// Called when the video is closed or replaced.</summary>
    public static void Release()
    {
#if IOS || MACCATALYST
        accessedUrl?.StopAccessingSecurityScopedResource();
        accessedUrl = null;
#endif
    }

#if IOS || MACCATALYST
    private static Foundation.NSUrl? accessedUrl;

    /// <summary>Makes <paramref name="url"/> the loaded video's file, releasing the previous
    /// one. <paramref name="accessing"/> says whether its security-scoped access was
    /// started (and so must be stopped later).</summary>
    internal static void Adopt(Foundation.NSUrl url, bool accessing)
    {
        Release();
        if (accessing)
        {
            accessedUrl = url;
        }
    }
#endif
}

#if IOS || MACCATALYST
/// <summary>Presents a UIDocumentPicker that opens files in place (no copy) and returns the
/// picked URLs - empty when cancelled. The caller starts/stops security-scoped access.</summary>
internal static class DocumentPicker
{
    private static PickerDelegate? pickerDelegate; // kept alive while the picker is up

    public static async Task<Foundation.NSUrl[]> PickAsync(UniformTypeIdentifiers.UTType[] types, bool allowMultiple)
    {
        TaskCompletionSource<Foundation.NSUrl[]> tcs = new();
        UIKit.UIDocumentPickerViewController picker = new(types, asCopy: false)
        {
            AllowsMultipleSelection = allowMultiple
        };
        pickerDelegate = new PickerDelegate(tcs);
        picker.Delegate = pickerDelegate;
        UIKit.UIViewController? presenter = Platform.GetCurrentUIViewController();
        if (presenter == null)
        {
            return Array.Empty<Foundation.NSUrl>();
        }
        presenter.PresentViewController(picker, true, null);
        Foundation.NSUrl[] urls = await tcs.Task;
        pickerDelegate = null;
        return urls;
    }

    private sealed class PickerDelegate(TaskCompletionSource<Foundation.NSUrl[]> tcs) : UIKit.UIDocumentPickerDelegate
    {
        public override void DidPickDocument(UIKit.UIDocumentPickerViewController controller, Foundation.NSUrl[] urls)
            => tcs.TrySetResult(urls);

        public override void WasCancelled(UIKit.UIDocumentPickerViewController controller)
            => tcs.TrySetResult(Array.Empty<Foundation.NSUrl>());
    }
}
#endif
