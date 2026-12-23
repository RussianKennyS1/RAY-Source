
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TesseractOCR;
using TesseractOCR.Enums;
using TesseractOCR.Pix;

namespace RAY.Services;

public sealed class OcrWord
{
    public string Text { get; init; } = string.Empty;

    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }

    public float Confidence { get; init; }
}

public sealed class OcrResult
{
    public string FullText { get; init; } = string.Empty;

    public float MeanConfidence { get; init; }

    public int ImageWidth { get; init; }
    public int ImageHeight { get; init; }

    public List<OcrWord> Words { get; init; } = new();

    public int WordCount => Words.Count;
}

public sealed class ScreenOcrService
{
    private readonly string _dataPath;
    private readonly Engine _engine;

    public ScreenOcrService()
    {
        _dataPath = Path.Combine(
            AppContext.BaseDirectory,
            "tessdata");

        if (!Directory.Exists(_dataPath))
        {
            throw new DirectoryNotFoundException(
                $"Папка OCR-моделей не найдена: {_dataPath}");
        }

        string russianModel = Path.Combine(
            _dataPath,
            "rus.traineddata");

        string englishModel = Path.Combine(
            _dataPath,
            "eng.traineddata");

        if (!File.Exists(russianModel) ||
            !File.Exists(englishModel))
        {
            throw new FileNotFoundException(
                "Не найдены языковые модели OCR.\n\n" +
                $"Ожидаются файлы:\n{russianModel}\n{englishModel}");
        }
        // Reuse the native Tesseract engine instead of initializing it for every search.
        _engine = new Engine(
            _dataPath,
            "rus+eng",
            EngineMode.LstmOnly);
    }

    public async Task<OcrResult> RecognizeAsync(
        byte[] imageBytes,
        CancellationToken cancellationToken = default)
    {
        if (imageBytes == null || imageBytes.Length == 0)
        {
            throw new ArgumentException(
                "Изображение пустое.",
                nameof(imageBytes));
        }

        return await Task.Run(
            () => Recognize(imageBytes, cancellationToken),
            cancellationToken);
    }

    private OcrResult Recognize(
        byte[] imageBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

using var image = Image.LoadFromMemory(imageBytes);

        cancellationToken.ThrowIfCancellationRequested();

        using var page = _engine.Process(
            image,
            PageSegMode.Auto);

        string fullText = page.Text?.Trim() ?? string.Empty;

        var words = new List<OcrWord>();

        foreach (var block in page.Layout)
        {
            foreach (var paragraph in block.Paragraphs)
            {
                foreach (var line in paragraph.TextLines)
                {
                    foreach (var word in line.Words)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        string text = word.Text?.Trim() ?? string.Empty;

                        if (string.IsNullOrWhiteSpace(text))
                            continue;

                        if (word.BoundingBox is not { } box)
                            continue;

                        words.Add(new OcrWord
                        {
                            Text = text,

                            X = box.X1,
                            Y = box.Y1,

                            Width = box.Width,
                            Height = box.Height,

                            Confidence = word.Confidence
                        });
                    }
                }
            }
        }

        return new OcrResult
        {
            FullText = fullText,

            MeanConfidence = page.MeanConfidence * 100f,

            ImageWidth = image.Width,
            ImageHeight = image.Height,

            Words = words
        };
    }
}
