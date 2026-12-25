
using NAudio.Wave;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RAY.Services;

public sealed class TextToSpeechService : IDisposable
{
    private const string PythonPath =
        @"C:\RAY\venvs\piper\Scripts\python.exe";

    private const string ModelPath =
        @"C:\RAY\Models\Piper\ru_RU-igm3804-medium.onnx";

    private readonly SemaphoreSlim _speakLock = new(1, 1);
    private readonly object _sync = new();

    private CancellationTokenSource? _activeCts;
    private Process? _activeProcess;
    private WaveOutEvent? _output;
    private AudioFileReader? _audioReader;

    private bool _disposed;

    public float Volume { get; set; } = 1.0f;

    public int SelectedDeviceNumber { get; set; } = -1;

    public static List<(int Id, string Name)> GetAvailableOutputDevices()
    {
        var devices = new List<(int Id, string Name)>();
        for (int i = 0; i < WaveOut.DeviceCount; i++)
        {
            var capabilities = WaveOut.GetCapabilities(i);
            devices.Add((i, capabilities.ProductName));
        }
        return devices;
    }

    // 1.0 = обычная скорость.
    // Меньше 1.0 = медленнее.
    // Больше 1.0 = быстрее.
    public float LengthScale { get; set; } = 1.0f;

    public async Task SpeakAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        ObjectDisposedException.ThrowIf(_disposed, this);

        await _speakLock.WaitAsync(cancellationToken);

        string? tempDirectory = null;
        CancellationTokenSource? localCts = null;

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            localCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

            lock (_sync)
            {
                _activeCts = localCts;
            }

            localCts.Token.ThrowIfCancellationRequested();

            if (!File.Exists(PythonPath))
                throw new FileNotFoundException(
                    "Не найден Python для Piper.",
                    PythonPath);

            if (!File.Exists(ModelPath))
                throw new FileNotFoundException(
                    "Не найдена голосовая модель Piper.",
                    ModelPath);

            tempDirectory = Path.Combine(
                Path.GetTempPath(),
                "RAY_TTS_" + Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(tempDirectory);

            string inputPath = Path.Combine(
                tempDirectory,
                "input.txt");

            string outputPath = Path.Combine(
                tempDirectory,
                "speech.wav");

            await File.WriteAllTextAsync(
                inputPath,
                text,
                new UTF8Encoding(false),
                localCts.Token);

            await GenerateSpeechAsync(
                inputPath,
                outputPath,
                localCts.Token);

            localCts.Token.ThrowIfCancellationRequested();

            await PlayAudioAsync(
                outputPath,
                localCts.Token);
        }
        finally
        {
            StopPlayback();

            lock (_sync)
            {
                if (ReferenceEquals(_activeCts, localCts))
                    _activeCts = null;
            }

            localCts?.Dispose();

            if (tempDirectory != null)
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                        Directory.Delete(tempDirectory, true);
                }
                catch
                {
                    // Временные файлы не должны ломать работу R.A.Y.
                }
            }

            _speakLock.Release();
        }
    }

    private async Task GenerateSpeechAsync(
        string inputPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = PythonPath,
            WorkingDirectory = Path.GetDirectoryName(ModelPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        startInfo.ArgumentList.Add("-m");
        startInfo.ArgumentList.Add("piper_tts");

        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(ModelPath);

        startInfo.ArgumentList.Add("--input-file");
        startInfo.ArgumentList.Add(inputPath);

        startInfo.ArgumentList.Add("--output-file");
        startInfo.ArgumentList.Add(outputPath);

        startInfo.ArgumentList.Add("--length-scale");
        startInfo.ArgumentList.Add(
            LengthScale.ToString(
                System.Globalization.CultureInfo.InvariantCulture));

        using var process = new Process
        {
            StartInfo = startInfo
        };

        if (!process.Start())
            throw new InvalidOperationException(
                "Не удалось запустить Piper.");

        lock (_sync)
        {
            _activeProcess = process;
        }

        try
        {
            Task<string> stdoutTask =
                process.StandardOutput.ReadToEndAsync();

            Task<string> stderrTask =
                process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync(cancellationToken);

            string stdout = await stdoutTask;
            string stderr = await stderrTask;

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "Ошибка генерации речи Piper:\n" +
                    stderr + "\n" + stdout);
            }

            if (!File.Exists(outputPath))
            {
                throw new FileNotFoundException(
                    "Piper не создал WAV-файл.",
                    outputPath);
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(true);
            }
            catch
            {
                // Процесс уже мог завершиться.
            }

            throw;
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeProcess, process))
                    _activeProcess = null;
            }
        }
    }

    private async Task PlayAudioAsync(
        string audioPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var reader = new AudioFileReader(audioPath)
        {
            Volume = Math.Clamp(Volume, 0f, 1f)
        };

        var output = new WaveOutEvent
        {
            DeviceNumber = SelectedDeviceNumber
        };

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception != null)
                completion.TrySetException(args.Exception);
            else
                completion.TrySetResult();
        };

        lock (_sync)
        {
            _audioReader = reader;
            _output = output;
        }

        try
        {
            output.Init(reader);
            output.Play();

            using var registration = cancellationToken.Register(
                () => output.Stop());

            await completion.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_output, output))
                    _output = null;

                if (ReferenceEquals(_audioReader, reader))
                    _audioReader = null;
            }

            output.Dispose();
            reader.Dispose();
        }
    }

    private void StopPlayback()
    {
        lock (_sync)
        {
            try
            {
                _activeCts?.Cancel();
            }
            catch
            {
                // Защита от гонки при завершении воспроизведения.
            }

            try
            {
                if (_output?.PlaybackState == PlaybackState.Playing)
                    _output.Stop();
            }
            catch
            {
                // Устройство воспроизведения могло уже остановиться.
            }

            try
            {
                if (_activeProcess is { HasExited: false } process)
                    process.Kill(true);
            }
            catch
            {
                // Процесс мог завершиться самостоятельно.
            }
        }
    }

    public void Stop()
    {
        StopPlayback();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopPlayback();
    }
}
