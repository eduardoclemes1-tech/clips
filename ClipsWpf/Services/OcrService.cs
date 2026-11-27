using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Clips.Services;

/// <summary>
/// Extrai texto de imagens/prints usando o motor OCR nativo do Windows 10/11 (100% offline).
/// </summary>
public static class OcrService
{
    public static async Task<(bool Ok, string TextOrError)> ExtractTextFromImageAsync(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return (false, "Arquivo de imagem não encontrado.");

        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.AvailableRecognizerLanguages
                    .Select(OcrEngine.TryCreateFromLanguage)
                    .FirstOrDefault(e => e != null);

            if (engine == null)
                return (false, "Nenhum pacote de idioma OCR disponível no Windows.");

            byte[] bytes = await File.ReadAllBytesAsync(imagePath);
            using var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);

            var result = await engine.RecognizeAsync(softwareBitmap);
            string extracted = string.Join(
                Environment.NewLine,
                result.Lines.Select(l => l.Text.Trim()).Where(t => !string.IsNullOrEmpty(t)));

            if (string.IsNullOrWhiteSpace(extracted))
                return (false, "Nenhum texto reconhecido na imagem.");

            return (true, extracted);
        }
        catch (Exception ex)
        {
            App.LogError("OcrService.ExtractTextFromImageAsync", ex);
            return (false, "Não foi possível ler o texto da imagem.");
        }
    }
}
