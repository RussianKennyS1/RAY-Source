
using NAudio.Wave;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xaml;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;
using System.Diagnostics;

namespace RAY.Services;

public sealed class VoiceInputService : IDisposable
{
    // Более чувствительное обнаружение обычной речи.
    private const float VadStartThreshold = 0.0045f;
    private const float VadContinueThreshold = 0.0025f;

    private const int VadSilenceMilliseconds = 500;
    private const int VadPreRollMilliseconds = 400;
    private const int VadNoSpeechTimeoutSeconds = 15;
    private const int VadMaxUtteranceSeconds = 30;
    private const int SampleRate = 16000;
    private const int BufferMilliseconds = 100;

    // Короткие фрагменты дают обновление текста примерно каждые две секунды.
    private const int ChunkSeconds = 3;

    // Перекрытие помогает Whisper не терять слова на границах фрагментов.
    private const int OverlapSeconds = 1;

    private const float MinimumAudioLevel = 0.006f;

    // Moderate software gain helps with quiet microphone input.
    // Samples are clamped to avoid exceeding the valid PCM range.
    private const float InputGain = 2.0f;

    // Нейтральный контекст для смешанной русско-английской диктовки.
    // Не содержит имён папок, пользователей или фиксированных словарей.
    private const string TranscriptionPrompt =
        "Речь может содержать русские и английские слова в одной фразе. " +
        "Английские имена пользователей, названия папок, файлов, приложений " +
        "и технические идентификаторы сохраняй латиницей. " +
        "Не переводи английские слова на русский и не заменяй их похожими русскими словами.";

    private readonly ConcurrentQueue<float[]> _audioQueue = new();
    // Полная копия аудиопотока нужна для финального распознавания одной фразой.
    private readonly ConcurrentQueue<float[]> _completeRecordingAudio = new();

    private readonly string _modelRoot;
    private readonly string _modelPath;

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;

    private WaveIn? _waveIn;
    private Task? _processingTask;

    private TaskCompletionSource<bool>? _recordingStopped;

    private volatile bool _isStopping;
    private bool _disposed;

    private string _committedText = "";
    private Exception? _recordingError;

    public event Action<string>? TextUpdated;
    public event Action<string>? StatusChanged;
    public event Action<float>? AudioLevelUpdated;

    public int SelectedDeviceNumber { get; set; } = -1;

    public static List<(int Id, string Name)> GetAvailableInputDevices()
    {
        var devices = new List<(int Id, string Name)>();
        for (int i = 0; i < WaveIn.DeviceCount; i++)
        {
            var capabilities = WaveIn.GetCapabilities(i);
            devices.Add((i, capabilities.ProductName));
        }
        return devices;
    }

    public TimeSpan LastCaptureDuration { get; private set; }

    public TimeSpan LastRecognitionDuration { get; private set; }

    private Stopwatch? _ordinaryCaptureTimer;

    public bool IsRecording =>
        _waveIn is not null && !_isStopping;

    public VoiceInputService()
    {
        _modelRoot = @"C:\RAY\Models\Whisper\LargeV3Turbo";

        _modelPath = Path.Combine(
            _modelRoot,
            "ggml-large-v3-turbo.bin");
    }
    

    public async Task StartRecordingAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_waveIn is not null)
            throw new InvalidOperationException(
                "Запись уже запущена.");

        StatusChanged?.Invoke(
            "Подготовка мультиязычной модели...");

        await EnsureModelAsync(cancellationToken);

        InitializeWhisper();

        while (_audioQueue.TryDequeue(out _))
        {
        }

        while (_completeRecordingAudio.TryDequeue(out _))
        {
        }

        _committedText = "";
        _recordingError = null;
        LastCaptureDuration = TimeSpan.Zero;
        LastRecognitionDuration = TimeSpan.Zero;
        _isStopping = false;

        _recordingStopped = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var waveIn = new WaveIn
        {
            DeviceNumber = SelectedDeviceNumber,
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = BufferMilliseconds,
            NumberOfBuffers = 3
        };

        waveIn.DataAvailable += WaveIn_DataAvailable;
        waveIn.RecordingStopped += WaveIn_RecordingStopped;

        _waveIn = waveIn;

        try
        {
            _processingTask = Task.Run(ProcessAudioLoopAsync);

            waveIn.StartRecording();
            _ordinaryCaptureTimer = Stopwatch.StartNew();

            StatusChanged?.Invoke(
                "Слушаю... Можно говорить.");
        }
        catch
        {
            waveIn.DataAvailable -= WaveIn_DataAvailable;
            waveIn.RecordingStopped -= WaveIn_RecordingStopped;

            waveIn.Dispose();
            _waveIn = null;

            _isStopping = true;

            throw;
        }
    }


    private async Task EnsureModelAsync(
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_modelRoot);

        if (File.Exists(_modelPath))
            return;

        StatusChanged?.Invoke(
            "Скачиваю Whisper Large-v3-Turbo (около 1,6 ГБ)...");

        string temporaryPath = _modelPath + ".download";

        try
        {
            using var modelStream =
                await WhisperGgmlDownloader.Default
                    .GetGgmlModelAsync(GgmlType.LargeV3Turbo);

            await using (var fileStream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                await modelStream.CopyToAsync(
                    fileStream,
                    cancellationToken);

                await fileStream.FlushAsync(cancellationToken);
            }

            File.Move(
                temporaryPath,
                _modelPath,
                overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }




    private void InitializeWhisper()
    {
        if (_processor is not null)
            return;

        StatusChanged?.Invoke(
            "Загружаю Whisper Large-v3-Turbo в память...");

        try
        {
            _factory = WhisperFactory.FromPath(_modelPath);

            string runtime =
                RuntimeOptions.LoadedLibrary?.ToString() ?? "Не определён";

            StatusChanged?.Invoke(
                $"Whisper Runtime: {runtime}");
            // Автоопределение языка помогает смешанной русско-английской речи.
            // Не задаём фиксированный словарь или initial prompt: модель должна
            // распознавать незнакомые имена и названия по самому аудио.
            _processor = _factory.CreateBuilder()
                .WithLanguage("auto")
                .WithPrompt(TranscriptionPrompt)
                .WithCarryInitialPrompt(true)
                .Build();

            StatusChanged?.Invoke(
                "Whisper Large-v3-Turbo успешно загружена.");
        }
        catch
        {
            _processor?.Dispose();
            _factory?.Dispose();

            _processor = null;
            _factory = null;

            throw;
        }
    }



    private void WaveIn_DataAvailable(
        object? sender,
        WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _isStopping)
            return;

        int sampleCount = e.BytesRecorded / 2;

        var samples = new float[sampleCount];

        for (int i = 0; i < sampleCount; i++)
        {
            short sample = BitConverter.ToInt16(
                e.Buffer,
                i * 2);

            samples[i] = Math.Clamp(
                (sample / 32768f) * InputGain,
                -1f,
                1f);
        }

        float sum = 0f;
        foreach (float sample in samples)
            sum += sample * sample;

        float rms = MathF.Sqrt(sum / samples.Length);
        AudioLevelUpdated?.Invoke(Math.Clamp(rms * 8f, 0f, 1f));

        _audioQueue.Enqueue(samples);
        _completeRecordingAudio.Enqueue(samples);
    }

    private void WaveIn_RecordingStopped(
        object? sender,
        StoppedEventArgs e)
    {
        if (e.Exception is not null)
            _recordingError = e.Exception;

        _recordingStopped?.TrySetResult(true);
    }

    private async Task ProcessAudioLoopAsync()
    {
        var audioBuffer = new System.Collections.Generic.List<float>();

        int chunkSamples = SampleRate * ChunkSeconds;
        int overlapSamples = SampleRate * OverlapSeconds;

        while (true)
        {
            while (_audioQueue.TryDequeue(out float[]? samples))
            {
                audioBuffer.AddRange(samples);
            }

            if (audioBuffer.Count >= chunkSamples)
            {
                float[] chunk = audioBuffer
                    .Take(chunkSamples)
                    .ToArray();

                int removeCount = chunkSamples - overlapSamples;

                audioBuffer.RemoveRange(0, removeCount);

                await ProcessChunkAsync(chunk);

                continue;
            }

            if (_isStopping && _audioQueue.IsEmpty)
            {
                if (audioBuffer.Count > SampleRate / 2)
                {
                    await ProcessChunkAsync(
                        audioBuffer.ToArray());
                }

                break;
            }

            await Task.Delay(20);
        }
    }

    private async Task ProcessChunkAsync(float[] samples)
    {
        if (_processor is null || samples.Length == 0)
            return;

        float sum = 0;

        foreach (float sample in samples)
            sum += sample * sample;

        float rms = MathF.Sqrt(sum / samples.Length);

        // Не отправляем в Whisper полную тишину.
        if (rms < MinimumAudioLevel)
            return;

        StatusChanged?.Invoke(
            "Распознаю речь...");

        using var wavStream = CreateWavStream(samples);

        var textBuilder = new StringBuilder();
        var whisperTimer = Stopwatch.StartNew();

        await foreach (var result in _processor.ProcessAsync(wavStream))
        {
            string text = result.Text.Trim();

            if (string.IsNullOrWhiteSpace(text))
                continue;

            if (textBuilder.Length > 0)
                textBuilder.Append(' ');

            textBuilder.Append(text);
        }

        whisperTimer.Stop();

        string recognizedText = textBuilder.ToString().Trim();

        if (string.IsNullOrWhiteSpace(recognizedText))
            return;

        _committedText = MergeText(
            _committedText,
            recognizedText);

        TextUpdated?.Invoke(_committedText);

        StatusChanged?.Invoke(
            "Слушаю... Можно говорить.");
    }

    private static MemoryStream CreateWavStream(float[] samples)
    {
        var stream = new MemoryStream();

        using (var writer = new BinaryWriter(
            stream,
            Encoding.ASCII,
            leaveOpen: true))
        {
            int dataSize = samples.Length * 2;

            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));

            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(SampleRate);
            writer.Write(SampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);

            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);

            foreach (float sample in samples)
            {
                float clamped = Math.Clamp(sample, -1f, 1f);

                short pcm = (short)(
                    clamped * (clamped < 0 ? 32768f : 32767f));

                writer.Write(pcm);
            }
        }

        stream.Position = 0;

        return stream;
    }

    private static string MergeText(
        string existing,
        string incoming)
    {
        if (string.IsNullOrWhiteSpace(existing))
            return incoming.Trim();

        if (string.IsNullOrWhiteSpace(incoming))
            return existing.Trim();

        string[] oldWords = existing.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries);

        string[] newWords = incoming.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries);

        int maxOverlap = Math.Min(
            Math.Min(oldWords.Length, newWords.Length),
            12);

        int overlap = 0;

        for (int count = maxOverlap; count > 0; count--)
        {
            bool matches = true;

            for (int i = 0; i < count; i++)
            {
                string oldWord = NormalizeWord(
                    oldWords[oldWords.Length - count + i]);

                string newWord = NormalizeWord(
                    newWords[i]);

                if (!string.Equals(
                    oldWord,
                    newWord,
                    StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                overlap = count;
                break;
            }
        }

        string addition = string.Join(
            " ",
            newWords.Skip(overlap));

        if (string.IsNullOrWhiteSpace(addition))
            return existing.Trim();

        return existing.Trim() + " " + addition;
    }

    private static string NormalizeWord(string word)
    {
        return word.Trim(
            ' ', '.', ',', '!', '?', ':', ';',
            '"', '\'', '(', ')', '[', ']');
    }
    public async Task<string> ListenForUtteranceAsync(
    CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_waveIn is not null)
            throw new InvalidOperationException("Устройство записи уже используется.");

        await EnsureModelAsync(cancellationToken);
        InitializeWhisper();

        var captureTimer = Stopwatch.StartNew();

        var capturedAudio = new System.Collections.Generic.List<float>();
        var preRoll = new ConcurrentQueue<float[]>();

        int preRollSampleCount = 0;
        int silenceSampleCount = 0;

        bool speechStarted = false;

        Exception? recordingError = null;

        object audioLock = new();

        var speechStartedSignal = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var utteranceFinished = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var recordingStopped = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var waveIn = new WaveIn
        {
            DeviceNumber = SelectedDeviceNumber,
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = BufferMilliseconds,
            NumberOfBuffers = 3
        };

        int preRollLimit = SampleRate * VadPreRollMilliseconds / 1000;
        int silenceLimit = SampleRate * VadSilenceMilliseconds / 1000;
        int maxUtteranceSamples = SampleRate * VadMaxUtteranceSeconds;

        waveIn.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded <= 0)
                return;

            int count = e.BytesRecorded / 2;
            var frame = new float[count];

            float sum = 0;

            for (int i = 0; i < count; i++)
            {
                short sample = BitConverter.ToInt16(e.Buffer, i * 2);
                frame[i] = Math.Clamp(
                    (sample / 32768f) * InputGain,
                    -1f,
                    1f);
                sum += frame[i] * frame[i];
            }

            float rms = MathF.Sqrt(sum / count);
            AudioLevelUpdated?.Invoke(Math.Clamp(rms * 8f, 0f, 1f));

            lock (audioLock)
            {
                if (!speechStarted)
                {
                    preRoll.Enqueue(frame);
                    preRollSampleCount += frame.Length;

                    while (preRollSampleCount > preRollLimit &&
                           preRoll.TryDequeue(out var oldFrame))
                    {
                        preRollSampleCount -= oldFrame.Length;
                    }

                    if (rms >= VadStartThreshold)
                    {
                        speechStarted = true;

                        while (preRoll.TryDequeue(out var bufferedFrame))
                            capturedAudio.AddRange(bufferedFrame);

                        preRollSampleCount = 0;
                        silenceSampleCount = 0;

                        speechStartedSignal.TrySetResult(true);
                    }
                }
                else
                {
                    capturedAudio.AddRange(frame);

                    if (rms >= VadContinueThreshold)
                    {
                        silenceSampleCount = 0;
                    }
                    else
                    {
                        silenceSampleCount += frame.Length;
                    }

                    if (silenceSampleCount >= silenceLimit ||
                        capturedAudio.Count >= maxUtteranceSamples)
                    {
                        utteranceFinished.TrySetResult(true);
                    }
                }
            }
        };

        waveIn.RecordingStopped += (_, e) =>
        {
            recordingError = e.Exception;
            recordingStopped.TrySetResult(true);
        };

        _waveIn = waveIn;
        _isStopping = false;

        try
        {
            StatusChanged?.Invoke("Голосовой режим: слушаю...");

            waveIn.StartRecording();

            Task noSpeechTimeout = Task.Delay(
                TimeSpan.FromSeconds(VadNoSpeechTimeoutSeconds),
                cancellationToken);

            Task firstResult = await Task.WhenAny(
                speechStartedSignal.Task,
                noSpeechTimeout);

            cancellationToken.ThrowIfCancellationRequested();

            if (firstResult == noSpeechTimeout)
            {
                StatusChanged?.Invoke("Речь не обнаружена. Продолжаю слушать.");
                return "";
            }

            StatusChanged?.Invoke("Распознал начало речи. Слушаю фразу...");

            Task maxWait = Task.Delay(
                TimeSpan.FromSeconds(VadMaxUtteranceSeconds + 2),
                cancellationToken);

            await Task.WhenAny(
                utteranceFinished.Task,
                maxWait);

            cancellationToken.ThrowIfCancellationRequested();

            captureTimer.Stop();
            LastCaptureDuration = captureTimer.Elapsed;

            waveIn.StopRecording();

            await recordingStopped.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            if (recordingError is not null)
            {
                throw new InvalidOperationException(
                    "Ошибка записи аудио.",
                    recordingError);
            }

            float[] audio;

            lock (audioLock)
            {
                audio = capturedAudio.ToArray();
            }

            // Используем ту же обрезку тишины, что и в обычной диктовке,
            // чтобы финальное аудио обоих режимов поступало в Whisper
            // с одинаковыми отступами до и после речи.
            audio = TrimRecordingSilence(audio);

            if (audio.Length < SampleRate / 3)
                return "";

            StatusChanged?.Invoke("Распознаю фразу через Whisper...");

            using var wavStream = CreateWavStream(audio);

            var whisperTimer = Stopwatch.StartNew();
            var textBuilder = new StringBuilder();

            await foreach (var result in _processor!.ProcessAsync(wavStream))
            {
                string text = result.Text.Trim();

                if (string.IsNullOrWhiteSpace(text))
                    continue;

                if (textBuilder.Length > 0)
                    textBuilder.Append(' ');

                textBuilder.Append(text);
            }

            whisperTimer.Stop();
            LastRecognitionDuration = whisperTimer.Elapsed;

            string recognized = textBuilder.ToString().Trim();

            TextUpdated?.Invoke(recognized);

            StatusChanged?.Invoke("Фраза распознана.");

            return recognized;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            _isStopping = true;

            try
            {
                waveIn.StopRecording();
            }
            catch
            {
                // Запись уже могла завершиться.
            }

            try
            {
                await recordingStopped.Task.WaitAsync(
                    TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Не блокируем завершение голосового режима.
            }

            waveIn.Dispose();

            if (ReferenceEquals(_waveIn, waveIn))
                _waveIn = null;

            StatusChanged?.Invoke("Ожидаю следующую фразу...");
        }
    }
    public async Task<string> StopRecordingAsync(
        CancellationToken cancellationToken = default)
    {
        var waveIn = _waveIn;

        if (waveIn is null || _recordingStopped is null)
        {
            throw new InvalidOperationException(
                "Запись не запущена.");
        }

        StatusChanged?.Invoke(
            "Завершаю распознавание...");

        _ordinaryCaptureTimer?.Stop();
        LastCaptureDuration = _ordinaryCaptureTimer?.Elapsed ?? TimeSpan.Zero;
        _ordinaryCaptureTimer = null;

        waveIn.StopRecording();

        await _recordingStopped.Task.WaitAsync(
            cancellationToken);

        _isStopping = true;

        if (_recordingError is not null)
        {
            throw new InvalidOperationException(
                "Ошибка записи аудио.",
                _recordingError);
        }

        if (_processingTask is not null)
        {
            await _processingTask.WaitAsync(
                cancellationToken);
        }

        // Промежуточные чанки нужны только для живого отображения текста.
        // Финальный результат получаем одним проходом по полной записи.
        string result = await RecognizeCompleteRecordingAsync(
            cancellationToken);

        if (!string.IsNullOrWhiteSpace(result))
        {
            _committedText = result;
            TextUpdated?.Invoke(result);
        }

        waveIn.DataAvailable -= WaveIn_DataAvailable;
        waveIn.RecordingStopped -= WaveIn_RecordingStopped;

        waveIn.Dispose();

        _waveIn = null;
        _recordingStopped = null;
        _processingTask = null;

        StatusChanged?.Invoke(
            "Распознавание завершено.");

        return result;
    }

    private async Task<string> RecognizeCompleteRecordingAsync(
        CancellationToken cancellationToken)
    {
        if (_processor is null)
            return _committedText.Trim();

        var frames = new List<float[]>();
        int totalSamples = 0;

        while (_completeRecordingAudio.TryDequeue(out float[]? frame))
        {
            frames.Add(frame);
            totalSamples += frame.Length;
        }

        if (totalSamples < SampleRate / 3)
            return _committedText.Trim();

        var completeAudio = new float[totalSamples];
        int offset = 0;

        foreach (float[] frame in frames)
        {
            Array.Copy(frame, 0, completeAudio, offset, frame.Length);
            offset += frame.Length;
        }

        // Обычная диктовка записывает и паузы до/после речи.
        // Перед финальным проходом убираем только длинную тишину по краям,
        // сохраняя небольшой запас, как в VAD непрерывного режима.
        completeAudio = TrimRecordingSilence(completeAudio);

        if (completeAudio.Length < SampleRate / 3)
            return _committedText.Trim();

        float sum = 0f;
        foreach (float sample in completeAudio)
            sum += sample * sample;

        float rms = MathF.Sqrt(sum / completeAudio.Length);
        if (rms < MinimumAudioLevel)
            return _committedText.Trim();

        StatusChanged?.Invoke(
            "Финально распознаю всю запись целиком...");

        using var wavStream = CreateWavStream(completeAudio);
        var textBuilder = new StringBuilder();
        var recognitionTimer = Stopwatch.StartNew();

        // Промежуточные чанки непрерывного режима уже использовали основной
        // processor. Финальный проход запускаем на отдельном экземпляре,
        // чтобы контекст предыдущих фрагментов не влиял на итоговую фразу.
        using var finalProcessor = _factory!.CreateBuilder()
            .WithLanguage("auto")
            .WithPrompt(TranscriptionPrompt)
            .WithCarryInitialPrompt(true)
            .Build();

        await foreach (var result in finalProcessor.ProcessAsync(wavStream))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string text = result.Text.Trim();
            if (string.IsNullOrWhiteSpace(text))
                continue;

            if (textBuilder.Length > 0)
                textBuilder.Append(' ');

            textBuilder.Append(text);
        }

        recognitionTimer.Stop();
        LastRecognitionDuration = recognitionTimer.Elapsed;

        string finalText = textBuilder.ToString().Trim();

        return string.IsNullOrWhiteSpace(finalText)
            ? _committedText.Trim()
            : finalText;
    }

    private static float[] TrimRecordingSilence(float[] samples)
    {
        if (samples.Length == 0)
            return samples;

        const int frameMilliseconds = 20;
        const float silenceThreshold = VadContinueThreshold;
        const int keepBeforeMilliseconds = 400;
        const int keepAfterMilliseconds = 300;

        int frameSize = SampleRate * frameMilliseconds / 1000;
        int firstSpeechSample = -1;
        int lastSpeechSample = -1;

        for (int start = 0; start < samples.Length; start += frameSize)
        {
            int count = Math.Min(frameSize, samples.Length - start);
            double sum = 0;

            for (int i = 0; i < count; i++)
            {
                double value = samples[start + i];
                sum += value * value;
            }

            float rms = (float)Math.Sqrt(sum / count);
            if (rms < silenceThreshold)
                continue;

            if (firstSpeechSample < 0)
                firstSpeechSample = start;

            lastSpeechSample = start + count;
        }

        // Если речь не обнаружена по порогу, не рискуем обрезать запись.
        if (firstSpeechSample < 0 || lastSpeechSample <= firstSpeechSample)
            return samples;

        int paddingBefore = SampleRate * keepBeforeMilliseconds / 1000;
        int paddingAfter = SampleRate * keepAfterMilliseconds / 1000;

        int startSample = Math.Max(0, firstSpeechSample - paddingBefore);
        int endSample = Math.Min(samples.Length, lastSpeechSample + paddingAfter);
        int length = endSample - startSample;

        if (length <= 0 || length >= samples.Length)
            return samples;

        var trimmed = new float[length];
        Array.Copy(samples, startSample, trimmed, 0, length);
        return trimmed;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            if (_waveIn is not null)
            {
                _waveIn.StopRecording();

                _recordingStopped?.Task.Wait(
                    TimeSpan.FromSeconds(5));

                _isStopping = true;

                _processingTask?.Wait(
                    TimeSpan.FromSeconds(30));
            }
        }
        catch
        {
            // Приложение закрывается.
        }

        _waveIn?.Dispose();
        _waveIn = null;

        _processor?.Dispose();
        _factory?.Dispose();

        _processor = null;
        _factory = null;
    }
}
