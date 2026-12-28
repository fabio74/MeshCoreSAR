using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;
using MeshCoreTracker.Models;

namespace MeshCoreTracker.Services;

public static class GpxSaveService
{
    public static async Task<string?> SaveAsync(
        IReadOnlyDictionary<string, List<TrackPoint>> tracks)
    {
        var suggestedName = $"MeshCoreTracks_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.gpx";

#if WINDOWS
        var picker = new global::Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = global::Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName),
            DefaultFileExtension = ".gpx"
        };

        picker.FileTypeChoices.Add(
            "Traccia GPX",
            new List<string> { ".gpx" });

        // In una app MAUI/WinUI desktop il picker WinRT deve essere associato
        // esplicitamente alla finestra nativa dell'applicazione.
        var mauiWindow = Application.Current?.Windows.FirstOrDefault()
            ?? throw new InvalidOperationException("Finestra MAUI non disponibile.");

        var nativeWindow = mauiWindow.Handler?.PlatformView as Microsoft.UI.Xaml.Window
            ?? throw new InvalidOperationException("Finestra Windows nativa non disponibile.");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return null; // l'utente ha premuto Annulla

        // Usiamo il percorso scelto dall'utente: nessun file temporaneo intermedio.
        return GpxExporter.Export(tracks, file.Path);
#else
        // Fallback per piattaforme dove questa versione non implementa ancora
        // un Save As nativo: crea il GPX nell'area app e apre il foglio di condivisione.
        var path = GpxExporter.Export(tracks);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Esporta tracce MeshCore GPX",
            File = new ShareFile(path, "application/gpx+xml")
        });
        return path;
#endif
    }
}
