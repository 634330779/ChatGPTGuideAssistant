using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ChatGPTGuideAssistant.WindowsDetection;

internal sealed class WindowsOcrRecognizer
{
    private readonly IReadOnlyList<OcrEngine> _engines;

    public WindowsOcrRecognizer()
    {
        _engines = new[] { "zh-Hans", "en-US" }
            .Select(language => OcrEngine.TryCreateFromLanguage(new Language(language)))
            .Where(engine => engine is not null)
            .Cast<OcrEngine>()
            .ToArray();
    }

    public async Task<string?> RecognizeWindowAsync(IntPtr window, CancellationToken cancellationToken)
        => (await RecognizeWindowFrameAsync(window, cancellationToken))?.Text;

    public Task<OcrFrame?> RecognizeWindowFrameAsync(IntPtr window, CancellationToken cancellationToken) =>
        RecognizeFrameAsync(WindowCapture.CapturePng(window), cancellationToken);

    internal async Task<OcrFrame?> RecognizeFrameAsync(byte[]? image, CancellationToken cancellationToken)
    {
        if (_engines.Count == 0)
        {
            return null;
        }

        if (image is null || image.Length == 0)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(image);
        await writer.StoreAsync();
        await writer.FlushAsync();
        writer.DetachStream();
        stream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);

        var groups = new List<OcrTextLine[]>();
        foreach (var engine in _engines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(bitmap);
            groups.Add(result.Lines.Where(line => line.Words.Count > 0 && !string.IsNullOrWhiteSpace(line.Text))
                .Select(line => new OcrTextLine(line.Text.Trim(), GetBounds(line))).ToArray());
        }

        return new OcrFrame(image, bitmap.PixelWidth, bitmap.PixelHeight, groups);
    }

    private static Rect GetBounds(OcrLine line)
    {
        var bounds = line.Words[0].BoundingRect;
        foreach (var word in line.Words.Skip(1))
        {
            bounds.Union(word.BoundingRect);
        }

        return bounds;
    }
}

internal sealed record OcrTextLine(string Text, Rect Bounds);

internal sealed record OcrFrame(byte[] Image, int Width, int Height, IReadOnlyList<OcrTextLine[]> Groups)
{
    public string Text => string.Join("\n", Groups.SelectMany(group => group).Select(line => line.Text).Distinct());
}
