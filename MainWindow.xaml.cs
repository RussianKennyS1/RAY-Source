
using RAY.Models;
using RAY.Services;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Text.Json;

namespace RAY;

public partial class MainWindow : Window
{
    private bool _isChatGenerating;
    private bool _isFindingUIElements;
    private bool _isInitializing;
    private bool _isGenerating;
    private bool _isRefreshingHistory;

    private string _selectedModel = "qwen3.5-9b";

    private readonly UIAutomationService _uiAutomationService;
    private readonly UIElementFinderService _uiElementFinderService;
    private readonly UIActionService _uiActionService;
    private readonly OcrElementFinderService _ocrElementFinderService;
    private readonly VisualElementFinderService _visualElementFinderService;
    private readonly UICommandRouter _uiCommandRouter;

    private readonly MouseControlService _mouseControlService;
    private readonly KeyboardControlService _keyboardControlService;

    private readonly AIClient _aiClient;
    private readonly ModelManager _modelManager;
    private readonly ScreenCaptureService _screenCaptureService;
    private readonly WindowDetectionService _windowDetectionService;
    private readonly ScreenOcrService _screenOcrService;
    private readonly ChatService _chatService;
    private readonly TranscriptCorrectionService _transcriptCorrectionService;
    private readonly CommandRouter _commandRouter;
    private readonly WindowsControlService _windowsControlService;
    private readonly ActionPermissionService _actionPermissionService;

    private readonly VoiceInputService _voiceInputService;
    private readonly TextToSpeechService _textToSpeechService;

    private CancellationTokenSource? _generationCts;
    private CancellationTokenSource? _voiceSessionCts;

    private bool _isRecording;
    private bool _isVoiceBusy;
    private bool _isVoiceSessionActive;
    private string _dictationBaseText = "";
    private readonly List<string> _pendingAttachments = new();
    private readonly List<Border> _audioBars = new();
    private float _audioLevelTarget;
    private float _audioLevelCurrent;
    private readonly System.Windows.Threading.DispatcherTimer _audioVisualizerTimer =
        new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };


    // ---------------------------------------------------------
    // КОНСТРУКТОР
    // ---------------------------------------------------------

    public MainWindow()
    {
        InitializeComponent();
        InitializeAudioVisualizer();
        _audioVisualizerTimer.Tick += AudioVisualizerTimer_Tick;

        _uiAutomationService = new UIAutomationService();

        _uiElementFinderService =
            new UIElementFinderService(_uiAutomationService);

        _mouseControlService = new MouseControlService();
        _keyboardControlService = new KeyboardControlService();

        _uiActionService = new UIActionService(
            _mouseControlService,
            _keyboardControlService);

        _uiCommandRouter = new UICommandRouter();

        _screenOcrService = new ScreenOcrService();

        _aiClient = new AIClient();
        _modelManager = new ModelManager(_aiClient);

        _screenCaptureService = new ScreenCaptureService();
        _ocrElementFinderService = new OcrElementFinderService(
            _screenCaptureService, _screenOcrService);
        _visualElementFinderService = new VisualElementFinderService(
            _screenCaptureService, _aiClient);
        _windowDetectionService = new WindowDetectionService();

        _transcriptCorrectionService =
            new TranscriptCorrectionService(_aiClient);

        _commandRouter = new CommandRouter();
        _windowsControlService = new WindowsControlService();
        _actionPermissionService = new ActionPermissionService();

        var store = new LocalDataStore();

        _chatService = new ChatService(_aiClient, store);

        _voiceInputService = new VoiceInputService();
        _textToSpeechService = new TextToSpeechService();
        LoadAudioDeviceSettings();

        _voiceInputService.StatusChanged += status =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                ActivityText.Text = status;
                AIStatusText.Text = status;
            });
        };

        _voiceInputService.AudioLevelUpdated += level =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (AudioVisualizerGrid is not null &&
                    (_isRecording || _isVoiceSessionActive))
                {
                    UpdateAudioVisualizer(level);
                }
            });
        };

        MessageInput.Focus();
    }

    private static readonly string AudioSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RAY",
        "audio-settings.json");

    private sealed class AudioSettingsData
    {
        public int InputDeviceNumber { get; set; } = -1;
        public int OutputDeviceNumber { get; set; } = -1;
    }

    private sealed class AudioDeviceOption
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public override string ToString() => Name;
    }

    private void LoadAudioDeviceSettings()
    {
        try
        {
            if (!File.Exists(AudioSettingsPath))
                return;

            var settings = JsonSerializer.Deserialize<AudioSettingsData>(
                File.ReadAllText(AudioSettingsPath));

            if (settings is null)
                return;

            _voiceInputService.SelectedDeviceNumber = settings.InputDeviceNumber;
            _textToSpeechService.SelectedDeviceNumber = settings.OutputDeviceNumber;
        }
        catch
        {
            // Повреждённый файл настроек не должен мешать запуску R.A.Y.
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var inputOptions = new List<AudioDeviceOption>
        {
            new() { Id = -1, Name = "По умолчанию (Windows)" }
        };
        inputOptions.AddRange(VoiceInputService.GetAvailableInputDevices()
            .Select(d => new AudioDeviceOption { Id = d.Id, Name = d.Name }));

        var outputOptions = new List<AudioDeviceOption>
        {
            new() { Id = -1, Name = "По умолчанию (Windows)" }
        };
        outputOptions.AddRange(TextToSpeechService.GetAvailableOutputDevices()
            .Select(d => new AudioDeviceOption { Id = d.Id, Name = d.Name }));

        var muted = new SolidColorBrush(Color.FromRgb(145, 145, 145));
        var bright = new SolidColorBrush(Color.FromRgb(240, 240, 240));
        var panelBrush = new SolidColorBrush(Color.FromRgb(27, 27, 27));
        var borderBrush = new SolidColorBrush(Color.FromRgb(52, 52, 52));

        var inputCombo = CreateAudioDeviceCombo(inputOptions, _voiceInputService.SelectedDeviceNumber);
        var outputCombo = CreateAudioDeviceCombo(outputOptions, _textToSpeechService.SelectedDeviceNumber);

        var dialog = new Window
        {
            Title = "Настройки R.A.Y.",
            Width = 560,
            Height = 440,
            MinWidth = 480,
            MinHeight = 360,
            ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Foreground = bright,
            ShowInTaskbar = false
        };

        System.Windows.Shell.WindowChrome.SetWindowChrome(dialog,
            new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 42,
                ResizeBorderThickness = new Thickness(7),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                UseAeroCaptionButtons = false
            });

        var root = new Grid();

        var windowClip = new RectangleGeometry
        {
            RadiusX = 14,
            RadiusY = 14
        };
        root.Clip = windowClip;
        root.SizeChanged += (_, _) =>
        {
            windowClip.Rect = new Rect(root.RenderSize);
        };

        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Grid
        {
            Height = 42,
            Background = new SolidColorBrush(Color.FromRgb(9, 9, 9))
        };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        titleBar.Children.Add(new TextBlock
        {
            Text = "R.A.Y.  |  НАСТРОЙКИ",
            Foreground = new SolidColorBrush(Color.FromRgb(170, 170, 170)),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(17, 0, 0, 0)
        });

        var titleClose = new Button
        {
            Content = "×",
            Width = 48,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180)),
            BorderThickness = new Thickness(0),
            FontSize = 18,
            Cursor = Cursors.Hand,
            Focusable = false
        };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(titleClose, true);
        titleClose.Click += (_, _) => dialog.Close();
        titleClose.MouseEnter += (_, _) =>
        {
            titleClose.Background = new SolidColorBrush(Color.FromRgb(190, 45, 45));
            titleClose.Foreground = Brushes.White;
        };
        titleClose.MouseLeave += (_, _) =>
        {
            titleClose.Background = Brushes.Transparent;
            titleClose.Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180));
        };
        Grid.SetColumn(titleClose, 1);
        titleBar.Children.Add(titleClose);
        titleBar.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ButtonState == MouseButtonState.Pressed)
                dialog.DragMove();
        };
        root.Children.Add(titleBar);

        var body = new Grid { Margin = new Thickness(20) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock
        {
            Text = "Аудиоустройства",
            Foreground = bright,
            FontSize = 19,
            FontWeight = FontWeights.SemiBold
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Выберите устройства для голосового общения.",
            Foreground = muted,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 12, 0)
        });
        header.Children.Add(heading);

        Grid.SetRow(header, 0);
        body.Children.Add(header);

        var cards = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        cards.Children.Add(CreateAudioDeviceCard(
            "МИКРОФОН",
            "Вход звука для распознавания речи.",
            "ВХОДНОЕ УСТРОЙСТВО",
            inputCombo, panelBrush, borderBrush, muted, bright));
        cards.Children.Add(CreateAudioDeviceCard(
            "НАУШНИКИ ИЛИ КОЛОНКИ",
            "Выход звука для голоса R.A.Y.",
            "УСТРОЙСТВО ВЫВОДА",
            outputCombo, panelBrush, borderBrush, muted, bright));
        var cardsScroll = new ScrollViewer
        {
            Content = cards,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false
        };
        Grid.SetRow(cardsScroll, 1);
        body.Children.Add(cardsScroll);

        var footer = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new TextBlock
        {
            Text = "Настройки сохраняются на этом компьютере.",
            Foreground = muted,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new Button
        {
            Content = "Отмена",
            Width = 88,
            Height = 36,
            Margin = new Thickness(0, 0, 8, 0),
            Background = panelBrush,
            Foreground = new SolidColorBrush(Color.FromRgb(225, 115, 115)),
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Template = CreateSettingsButtonTemplate()
        };
        cancel.Click += (_, _) => dialog.Close();

        var save = new Button
        {
            Content = "Сохранить",
            Width = 112,
            Height = 36,
            Background = panelBrush,
            Foreground = bright,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand,
            Template = CreateSettingsButtonTemplate()
        };
        save.Click += (_, _) =>
        {
            _voiceInputService.SelectedDeviceNumber =
                inputCombo.SelectedValue is int inputId ? inputId : -1;
            _textToSpeechService.SelectedDeviceNumber =
                outputCombo.SelectedValue is int outputId ? outputId : -1;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AudioSettingsPath)!);
                File.WriteAllText(AudioSettingsPath,
                    JsonSerializer.Serialize(new AudioSettingsData
                    {
                        InputDeviceNumber = _voiceInputService.SelectedDeviceNumber,
                        OutputDeviceNumber = _textToSpeechService.SelectedDeviceNumber
                    }, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                MessageBox.Show(dialog, $"Не удалось сохранить настройки аудио: {ex.Message}",
                    "R.A.Y.", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            dialog.DialogResult = true;
            dialog.Close();
        };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        Grid.SetColumn(actions, 1);
        footer.Children.Add(actions);
        Grid.SetRow(footer, 2);
        body.Children.Add(footer);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        dialog.Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(17, 17, 17)),
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = root
        };
        dialog.ShowDialog();
    }

    private static ControlTemplate CreateSettingsButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        return template;
    }

    private static ComboBox CreateAudioDeviceCombo(
        List<AudioDeviceOption> options, int selectedDevice)
    {
        return new ComboBox
        {
            ItemsSource = options,
            Style = Application.Current.MainWindow?.TryFindResource(typeof(ComboBox)) as Style,
            ItemContainerStyle = Application.Current.MainWindow?.TryFindResource(typeof(ComboBoxItem)) as Style,
            DisplayMemberPath = nameof(AudioDeviceOption.Name),
            SelectedValuePath = nameof(AudioDeviceOption.Id),
            SelectedValue = selectedDevice,
            Height = 34,
            Padding = new Thickness(10, 4, 8, 4),
            FontSize = 11,
            Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)),
            Foreground = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(59, 59, 59)),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    private static Border CreateAudioDeviceCard(
        string title, string description, string fieldLabel, ComboBox combo,
        Brush panelBrush, Brush borderBrush, Brush mutedBrush, Brush textBrush)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = textBrush,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = description,
            Foreground = mutedBrush,
            FontSize = 9,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 3, 0, 8)
        });
        content.Children.Add(new TextBlock
        {
            Text = fieldLabel,
            Foreground = mutedBrush,
            FontSize = 8,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        content.Children.Add(combo);

        return new Border
        {
            Background = panelBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(11),
            Margin = new Thickness(0, 0, 0, 8),
            Child = content
        };
    }

    private async Task<string> CorrectVoiceTranscriptSafelyAsync(
        string transcript,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transcript) ||
            string.IsNullOrWhiteSpace(_selectedModel))
        {
            return transcript;
        }

        try
        {
            var result =
                await _transcriptCorrectionService.CorrectWithDiagnosticsAsync(
                    _selectedModel,
                    transcript,
                    cancellationToken);

            // The correction service may reject language flips. In that case,
            // retain the raw Whisper transcript rather than guessing.
            return result.WasCorrectionAccepted
                ? result.CorrectedText
                : transcript;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AIStatusText.ToolTip =
                $"Коррекция транскрипции недоступна: {ex.Message}\n" +
                $"Использован исходный текст Whisper: {transcript}";
            return transcript;
        }
    }

    private string BuildDictationText(string recognizedText)
    {
        if (string.IsNullOrWhiteSpace(recognizedText))
            return _dictationBaseText;

        if (string.IsNullOrWhiteSpace(_dictationBaseText))
            return recognizedText;

        string separator = char.IsWhiteSpace(_dictationBaseText[^1])
            ? string.Empty
            : " ";

        return _dictationBaseText + separator + recognizedText;
    }

    private void InitializeAudioVisualizer()
    {
        const int barCount = 112;

        AudioVisualizerGrid.ColumnDefinitions.Clear();
        AudioVisualizerGrid.Children.Clear();
        _audioBars.Clear();

        for (int i = 0; i < barCount; i++)
        {
            AudioVisualizerGrid.ColumnDefinitions.Add(
                new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

            var bar = new Border
            {
                Width = 1.35,
                Height = 1.5,
                CornerRadius = new CornerRadius(1),
                Background = new SolidColorBrush(Color.FromRgb(174, 174, 174)),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.9
            };

            Grid.SetColumn(bar, i);
            AudioVisualizerGrid.Children.Add(bar);
            _audioBars.Add(bar);
        }
    }

    // AudioLevelUpdated supplies the microphone volume. The timer animates
    // the waveform between microphone callbacks so the bars flow smoothly.
    private void UpdateAudioVisualizer(float audioLevel)
    {
        _audioLevelTarget = Math.Clamp(audioLevel, 0f, 1f);
    }

    private void AudioVisualizerTimer_Tick(object? sender, EventArgs e)
    {
        if (_audioBars.Count == 0)
            return;

        // Smooth microphone volume so the waveform reacts naturally.
        _audioLevelCurrent +=
            (_audioLevelTarget - _audioLevelCurrent) * 0.32f;

        // Move the existing waveform from LEFT to RIGHT.
        // The newest microphone sample enters at the left edge.
        for (int i = _audioBars.Count - 1; i > 0; i--)
        {
            _audioBars[i].Height = _audioBars[i - 1].Height;
            _audioBars[i].Opacity = _audioBars[i - 1].Opacity;
        }

        // A quiet dotted baseline remains visible when nobody is speaking.
        double height = 1.5 + _audioLevelCurrent * 42.5;
        _audioBars[0].Height = Math.Clamp(height, 1.5, 44);
        _audioBars[0].Opacity =
            0.45 + Math.Clamp(_audioLevelCurrent, 0f, 1f) * 0.55;
    }

    // ---------------------------------------------------------
    // ПОДТВЕРЖДЕНИЯ КОМАНД WINDOWS
    // ---------------------------------------------------------

    private static string GetCommandConfirmationMessage(RayCommand command)
    {
        return command.Type switch
        {
            RayCommandType.CloseWindow =>
                $"R.A.Y. собирается закрыть окно:\n\n" +
                $"{command.Target}\n\n" +
                "Приложение может показать собственный запрос на сохранение данных.",

            RayCommandType.ExitApplication =>
                $"R.A.Y. собирается завершить приложение:\n\n" +
                $"{command.Target}\n\n" +
                "Если обычное закрытие не сработает, приложение может быть " +
                "принудительно завершено. Несохранённые данные могут быть потеряны.",

            _ =>
                $"R.A.Y. собирается выполнить действие:\n\n" +
                $"{command.Type}: {command.Target}\n\n" +
                "Разрешить выполнение?"
        };
    }

    private static string GetCommandConfirmationButton(RayCommand command)
    {
        return command.Type switch
        {
            RayCommandType.CloseWindow => "Закрыть",
            RayCommandType.ExitApplication => "Завершить",
            _ => "Выполнить"
        };
    }

    // ---------------------------------------------------------
    // ПОДТВЕРЖДЕНИЕ ОПАСНЫХ UI-ДЕЙСТВИЙ
    // ---------------------------------------------------------

    private static bool RequiresUIConfirmation(
        UIActionCommand command,
        UIElementSearchResult target)
    {
        string text =
            $"{command.Target} {target.Element.Name}".ToLowerInvariant();

        string[] dangerousTerms =
        {
            "удалить",
            "удаление",
            "delete",
            "remove",
            "очистить",
            "clear",
            "форматировать",
            "format",
            "купить",
            "buy",
            "purchase",
            "оплатить",
            "pay",
            "платёж",
            "payment",
            "отправить",
            "send",
            "submit",
            "подтвердить",
            "confirm",
            "выйти",
            "exit",
            "закрыть",
            "close",
            "установить",
            "install",
            "сбросить",
            "reset"
        };

        return dangerousTerms.Any(text.Contains);
    }

    // ---------------------------------------------------------
    // ОБРАБОТКА UI-КОМАНД
    // ---------------------------------------------------------

    private async Task ExecuteUICommandAsync(
        string userMessage,
        UIActionCommand command,
        bool speakResponse = false,
        CancellationToken cancellationToken = default)
    {
        if (_isGenerating || _isFindingUIElements)
            return;

        _isGenerating = true;
        _isFindingUIElements = true;

        MessageInput.IsEnabled = false;
        SendButton.IsEnabled = false;
        MicButton.IsEnabled = false;
        FindUIElementButton.IsEnabled = false;

        AddMessage("ВЫ", userMessage, true);
        MessageInput.Clear();

        ActivityText.Text = "Анализирую интерфейс...";
        AIStatusText.Text = "R.A.Y. UI Control";

        var responseMessage = AddMessage(
            "R.A.Y.",
            "Ищу нужный элемент интерфейса...",
            false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Специализированная команда закрытия конкретной вкладки.
            // Не запускаем общий обход UI, OCR и тяжёлую Vision-модель.
            if (command.Type == UIActionType.Click &&
                TryParseCloseTabRequest(command.Target, out string tabName))
            {
                var appWindows = await Task.Run(
                    () => _uiElementFinderService.FindApplicationWindows(command.Target),
                    cancellationToken);

                if (appWindows.Count == 0)
                {
                    responseMessage.Text =
                        "Блокнот не найден среди открытых окон. Никаких нажатий не выполнялось.";
                }
                else
                {
                    var targetWindow = appWindows
                        .Where(window => window.IsVisible && !window.IsMinimized)
                        .OrderByDescending(window => window.IsForeground)
                        .FirstOrDefault();

                    if (targetWindow == null)
                    {
                        responseMessage.Text =
                            "Блокнот найден, но его окно свёрнуто или скрыто. Разверни его, чтобы закрыть нужную вкладку.";
                    }
                    else
                    {
                        ActivityText.Text = "Закрываю указанную вкладку...";
                        AIStatusText.Text = "R.A.Y. Tab Control";

                        string closeResult = await _uiActionService.CloseTabAsync(
                            targetWindow.ProcessId,
                            tabName,
                            cancellationToken);

                        responseMessage.Text =
                            $"Приложение: {targetWindow.Title}\n" +
                            $"Вкладка: «{tabName}»\n\n" +
                            closeResult;
                    }
                }

                ActivityText.Text = IsCommandFailure(responseMessage.Text)
                    ? "Вкладка не закрыта"
                    : "Команда закрытия вкладки обработана";
                AIStatusText.Text = "R.A.Y. Tab Control";

                await _chatService.AddLocalExchangeAsync(
                    userMessage,
                    responseMessage.Text);

                RefreshHistoryList();

                if (speakResponse)
                {
                    await SpeakResponseSafelyAsync(
                        responseMessage.Text,
                        cancellationToken);
                }

                return;
            }

            var results = await Task.Run(
                () => _uiElementFinderService.FindElements(
                    command.Target,
                    20),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (results == null || results.Count == 0)
            {
                bool hasApplicationTarget =
                    _uiElementFinderService.HasApplicationTarget(command.Target);

                List<UIWindowInfo>? scopedWindows = null;

                if (hasApplicationTarget)
                {
                    var matchingWindows = await Task.Run(
                        () => _uiElementFinderService.FindApplicationWindows(command.Target),
                        cancellationToken);

                    if (matchingWindows.Count == 0)
                    {
                        responseMessage.Text =
                            $"Приложение из запроса «{command.Target}» не обнаружено среди открытых окон.";
                        ActivityText.Text = "Приложение не найдено";
                        AIStatusText.Text = "R.A.Y. Window Detection";
                    }
                    else
                    {
                        // Для поиска выбираем одно наиболее релевантное окно,
                        // иначе OCR и Vision последовательно проверяют все окна приложения.
                        var targetWindow = matchingWindows
                            .Where(window => window.IsVisible && !window.IsMinimized)
                            .OrderByDescending(window => window.IsForeground)
                            .FirstOrDefault();

                        scopedWindows = targetWindow == null
                            ? new List<UIWindowInfo>()
                            : new List<UIWindowInfo> { targetWindow };

                        if (scopedWindows.Count == 0)
                        {
                            responseMessage.Text =
                                _uiElementFinderService.DescribeWindowAvailability(command.Target) +
                                "\nOCR не запускался: свёрнутое окно нельзя надёжно просканировать.";
                            ActivityText.Text = "Окно свёрнуто";
                            AIStatusText.Text = "R.A.Y. Window Detection";
                        }
                    }
                }

                if (!hasApplicationTarget)
                {
                    // Если приложение не названо, ищем в активном окне.
                    // Само окно R.A.Y. исключаем, иначе помощник будет искать
                    // кнопки в собственном чате вместо целевого приложения.
                    var availableWindows = await Task.Run(
                        () => _uiAutomationService.GetOpenWindows(collectElements: false)
                            .Where(window =>
                                window.IsVisible &&
                                !window.IsMinimized &&
                                !window.Title.Contains("R.A.Y.", StringComparison.OrdinalIgnoreCase) &&
                                !window.Title.Contains("Remote Assistant for You", StringComparison.OrdinalIgnoreCase))
                            .ToList(),
                        cancellationToken);

                    var activeWindow = availableWindows.FirstOrDefault(window => window.IsForeground)
                        ?? availableWindows.FirstOrDefault();

                    scopedWindows = activeWindow == null
                        ? new List<UIWindowInfo>()
                        : new List<UIWindowInfo> { activeWindow };
                }

                if (scopedWindows is { Count: > 0 })
                {
                    ActivityText.Text = "Резервный поиск OCR в выбранном окне...";
                    AIStatusText.Text = "R.A.Y. Vision / OCR";

                    var ocrResults = await _ocrElementFinderService.FindAsync(
                        command.Target,
                        10,
                        cancellationToken,
                        scopedWindows);

                    if (ocrResults.Count == 0)
                    {
                        ActivityText.Text = "Визуальный поиск в пределах окна...";
                        AIStatusText.Text = "R.A.Y. Vision / Visual AI";

                        var visualResults = await _visualElementFinderService.FindAsync(
                            _selectedModel,
                            command.Target,
                            scopedWindows,
                            5,
                            cancellationToken);

                        if (visualResults.Count == 0)
                        {
                            responseMessage.Text =
                                "UI Automation не нашёл элемент, OCR не распознал подходящий текст, " +
                                "а визуальная модель не смогла уверенно определить нужную кнопку или иконку.\n\n" +
                                "Попробуй уточнить приложение или название элемента.";
                            ActivityText.Text = "Элемент не найден";
                            AIStatusText.Text = "UI Automation + OCR + Vision";
                        }
                        else if (visualResults.Count > 1 &&
                                 visualResults[0].Confidence - visualResults[1].Confidence < 0.12)
                        {
                            responseMessage.Text =
                                "Визуальная модель обнаружила несколько похожих объектов. " +
                                "Не буду выбирать случайный.\n\n" +
                                string.Join("\n\n", visualResults.Select((item, index) =>
                                    $"{index + 1}. {item.Description} ({item.TargetType}), " +
                                    $"монитор {item.MonitorIndex + 1}, координаты {item.CenterX}, {item.CenterY}, " +
                                    $"уверенность {item.Confidence:P0}. {item.Reason}"));
                            ActivityText.Text = "Нужно уточнение";
                            AIStatusText.Text = "Несколько визуальных совпадений";
                        }
                        else
                        {
                            var target = visualResults[0];
                            string actionResult;

                            switch (command.Type)
                            {
                                case UIActionType.Find:
                                case UIActionType.Hover:
                                    actionResult = await _uiActionService.HoverAtAsync(
                                        target.CenterX,
                                        target.CenterY,
                                        target.Description,
                                        cancellationToken);
                                    break;

                                case UIActionType.Click:
                                    bool confirmed = RayDialog.Confirm(
                                        this,
                                        "Подтверждение визуального нажатия",
                                        $"Визуальная модель нашла объект:\n\n" +
                                        $"«{target.Description}» ({target.TargetType})\n" +
                                        $"Монитор: {target.MonitorIndex + 1}\n" +
                                        $"Координаты: {target.CenterX}, {target.CenterY}\n" +
                                        $"Уверенность: {target.Confidence:P0}\n\n" +
                                        $"{target.Reason}\n\n" +
                                        "Нажать мышью по центру найденной области?",
                                        "Нажать",
                                        "Отмена");

                                    actionResult = confirmed
                                        ? await _uiActionService.ClickAtAsync(
                                            target.CenterX,
                                            target.CenterY,
                                            target.Description,
                                            cancellationToken)
                                        : "Визуальное нажатие отменено.";
                                    break;

                                case UIActionType.Toggle:
                                    actionResult =
                                        "Визуальный поиск нашёл объект, но не может надёжно определить " +
                                        "его текущее состояние. Переключение отменено.";
                                    break;

                                default:
                                    actionResult = "Неизвестный тип UI-команды.";
                                    break;
                            }

                            responseMessage.Text =
                                $"Источник: визуальная модель\n" +
                                $"Объект: «{target.Description}» ({target.TargetType})\n" +
                                $"Монитор: {target.MonitorIndex + 1}\n" +
                                $"Координаты: {target.CenterX}, {target.CenterY}\n" +
                                $"Уверенность модели: {target.Confidence:P0}\n" +
                                $"Обоснование: {target.Reason}\n\n" +
                                actionResult;
                            ActivityText.Text = "Визуальный поиск завершён";
                            AIStatusText.Text = "R.A.Y. Vision / Visual AI";
                        }
                    }
                    else if (ocrResults.Count > 1 &&
                             ocrResults[0].Score - ocrResults[1].Score < 35)
                    {
                        responseMessage.Text =
                            "OCR обнаружил несколько похожих областей. Не буду нажимать наугад.\n\n" +
                            OcrElementFinderService.FormatResults(command.Target, ocrResults);
                        ActivityText.Text = "Нужно уточнение";
                        AIStatusText.Text = "Несколько OCR-совпадений";
                    }
                    else
                    {
                        var target = ocrResults[0];
                        string actionResult;

                        switch (command.Type)
                        {
                            case UIActionType.Find:
                            case UIActionType.Hover:
                                actionResult = await _uiActionService.HoverAtAsync(
                                    target.CenterX,
                                    target.CenterY,
                                    target.Text,
                                    cancellationToken);
                                break;

                            case UIActionType.Click:
                                bool confirmed = RayDialog.Confirm(
                                    this,
                                    "Подтверждение нажатия OCR",
                                    $"UI Automation не нашёл элемент. OCR распознал текст:\n\n" +
                                    $"«{target.Text}»\nКоординаты: {target.CenterX}, {target.CenterY}\n" +
                                    $"Уверенность OCR: {target.Confidence:F0}%\n\n" +
                                    "Нажать мышью по центру этой области?",
                                    "Нажать",
                                    "Отмена");

                                actionResult = confirmed
                                    ? await _uiActionService.ClickAtAsync(
                                        target.CenterX,
                                        target.CenterY,
                                        target.Text,
                                        cancellationToken)
                                    : "Нажатие по OCR-области отменено.";
                                break;

                            case UIActionType.Toggle:
                                actionResult =
                                    "Переключение по OCR пока не поддерживается: " +
                                    "распознавание текста не определяет надёжно состояние переключателя.";
                                break;

                            default:
                                actionResult = "Неизвестный тип UI-команды.";
                                break;
                        }

                        responseMessage.Text =
                            $"Источник: OCR (резервный поиск)\n" +
                            $"Распознанный текст: «{target.Text}»\n" +
                            $"Монитор: {target.MonitorIndex + 1}\n" +
                            $"Координаты: {target.CenterX}, {target.CenterY}\n" +
                            $"Уверенность: {target.Confidence:F0}%\n\n" +
                            actionResult;

                        ActivityText.Text = "OCR-поиск завершён";
                        AIStatusText.Text = "R.A.Y. Vision / OCR";
                    }
                }
                else if (!hasApplicationTarget)
                {
                    responseMessage.Text =
                        "Не удалось определить целевое окно. Открой нужное приложение и повтори команду.";
                    ActivityText.Text = "Целевое окно не найдено";
                    AIStatusText.Text = "R.A.Y. Window Detection";
                }

            }
            else
            {
                if (results.Count > 1)
                {
                    double firstScore = results[0].Score;
                    double secondScore = results[1].Score;

                    bool ambiguous =
                        Math.Abs(firstScore - secondScore) < 8;

                    if (ambiguous)
                    {
                        responseMessage.Text =
                            "Найдено несколько одинаково подходящих элементов.\n\n" +
                            "Я не буду выбирать случайный элемент.\n\n" +
                            _uiElementFinderService.FormatResults(
                                command.Target,
                                results.Take(10).ToList());

                        ActivityText.Text = "Нужно уточнение";
                        AIStatusText.Text = "Несколько совпадений";

                        return;
                    }
                }

                UIElementSearchResult target = results[0];

                cancellationToken.ThrowIfCancellationRequested();

                string actionResult;

                switch (command.Type)
                {
                    case UIActionType.Find:
                    case UIActionType.Hover:

                        ActivityText.Text = "Навожу курсор...";
                        AIStatusText.Text = "R.A.Y. Mouse Control";

                        actionResult = await _uiActionService.HoverAsync(
                            target,
                            cancellationToken);

                        break;

                    case UIActionType.Click:

                        if (RequiresUIConfirmation(command, target))
                        {
                            bool confirmed = RayDialog.Confirm(
                                this,
                                "Подтверждение нажатия",
                                "R.A.Y. собирается нажать потенциально опасный элемент:\n\n" +
                                $"{target.Element.Name}\n\n" +
                                $"Приложение: {target.WindowTitle}\n\n" +
                                "Продолжить?",
                                "Нажать",
                                "Отмена");

                            if (!confirmed)
                            {
                                actionResult =
                                    "Нажатие отменено пользователем.";

                                break;
                            }
                        }

                        ActivityText.Text = "Нажимаю на элемент...";
                        AIStatusText.Text = "R.A.Y. UI Control";

                        actionResult = await _uiActionService.ClickAsync(
                            target,
                            cancellationToken);

                        break;

                    case UIActionType.Toggle:

                        if (RequiresUIConfirmation(command, target))
                        {
                            bool confirmed = RayDialog.Confirm(
                                this,
                                "Подтверждение переключения",
                                "R.A.Y. собирается изменить состояние элемента:\n\n" +
                                $"{target.Element.Name}\n\n" +
                                $"Приложение: {target.WindowTitle}\n\n" +
                                "Продолжить?",
                                "Переключить",
                                "Отмена");

                            if (!confirmed)
                            {
                                actionResult =
                                    "Переключение отменено пользователем.";

                                break;
                            }
                        }

                        ActivityText.Text = "Переключаю элемент...";
                        AIStatusText.Text = "R.A.Y. UI Control";

                        actionResult = await _uiActionService.ToggleAsync(
                            target,
                            cancellationToken);

                        break;

                    default:

                        actionResult = "Неизвестный тип UI-команды.";

                        break;
                }

                responseMessage.Text =
                    $"Элемент: {target.Element.Name}\n" +
                    $"Приложение: {target.WindowTitle}\n" +
                    $"PID: {target.ProcessId}\n\n" +
                    actionResult;

                if (IsCommandFailure(actionResult))
                {
                    ActivityText.Text = "Действие не выполнено";
                    AIStatusText.Text = "Ошибка UI Control";
                }
                else
                {
                    ActivityText.Text = "UI-команда обработана";
                    AIStatusText.Text = "R.A.Y. готов";
                }
            }

            await _chatService.AddLocalExchangeAsync(
                userMessage,
                responseMessage.Text);

            RefreshHistoryList();

            if (speakResponse)
            {
                await SpeakResponseSafelyAsync(
                    responseMessage.Text,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            responseMessage.Text = "Выполнение UI-команды отменено.";

            ActivityText.Text = "Операция отменена";
            AIStatusText.Text = "Остановлено";

            await _chatService.AddLocalExchangeAsync(
                userMessage,
                responseMessage.Text);

            RefreshHistoryList();
        }
        catch (Exception ex)
        {
            responseMessage.Text =
                "Не удалось выполнить UI-команду.\n\n" +
                ex.Message;

            ActivityText.Text = "Ошибка UI Control";
            AIStatusText.Text = ex.Message;

            await _chatService.AddLocalExchangeAsync(
                userMessage,
                responseMessage.Text);

            RefreshHistoryList();

            if (speakResponse)
            {
                await SpeakResponseSafelyAsync(
                    responseMessage.Text);
            }
        }
        finally
        {
            _isGenerating = false;
            _isFindingUIElements = false;

            MessageInput.IsEnabled = !_isVoiceSessionActive;
            SendButton.IsEnabled = !_isVoiceSessionActive;

            MicButton.IsEnabled =
                !_isInitializing && !_isVoiceSessionActive;

            FindUIElementButton.IsEnabled = true;
            VoiceChatButton.IsEnabled = true;

            ChatScrollViewer.ScrollToEnd();
            MessageInput.Focus();
        }
    }

    // ---------------------------------------------------------
    // ПОИСК UI-ЭЛЕМЕНТОВ ЧЕРЕЗ КНОПКУ
    // ---------------------------------------------------------

    private async void FindUIElementButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isFindingUIElements || _isGenerating || _isInitializing)
            return;

        string query = MessageInput.Text.Trim();

        if (string.IsNullOrWhiteSpace(query))
        {
            AddMessage(
                "R.A.Y.",
                "Сначала укажи, какой элемент нужно найти.",
                false);

            return;
        }

        _isFindingUIElements = true;
        FindUIElementButton.IsEnabled = false;

        ActivityText.Text = "Сканирую интерфейс Windows...";
        AIStatusText.Text = "Поиск UI-элементов";

        var progressMessage = AddMessage(
            "R.A.Y.",
            "Изучаю открытые окна и ищу подходящие элементы интерфейса...",
            false);

        try
        {
            var results = await Task.Run(
                () => _uiElementFinderService.FindElements(query, 20));

            string output = await Task.Run(
                () => _uiElementFinderService.FormatResults(
                    query,
                    results));

            progressMessage.Text = output;

            ActivityText.Text = "Поиск завершён";
            AIStatusText.Text = "Готов к работе";
        }
        catch (Exception ex)
        {
            progressMessage.Text =
                "Не удалось выполнить поиск элементов интерфейса.\n\n" +
                ex.Message;

            ActivityText.Text = "Ошибка поиска";
            AIStatusText.Text = "Ошибка";
        }
        finally
        {
            _isFindingUIElements = false;
            FindUIElementButton.IsEnabled = true;
        }

        ChatScrollViewer.ScrollToEnd();
    }

    // ---------------------------------------------------------
    // УПРАВЛЕНИЕ ОКНАМИ R.A.Y.
    // ---------------------------------------------------------

    private void MinimizeWindow_Click(
        object sender,
        RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeWindow_Click(
        object sender,
        RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseWindow_Click(
        object sender,
        RoutedEventArgs e)
    {
        Close();
    }

    private static bool RequiresVisualIconSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        return Regex.IsMatch(
            query,
            @"(крестик|иконк\w*|значок|шестер\w*|луп\w*|три\s+точки|три\s+полос|без\s+текста|пиктограмм\w*|графическ\w*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool TryParseCloseTabRequest(
        string target,
        out string tabName)
    {
        tabName = string.Empty;

        if (string.IsNullOrWhiteSpace(target))
            return false;

        bool asksToClose =
            Regex.IsMatch(
                target,
                @"\b(закрыть|закрой|закрытия|close)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            Regex.IsMatch(
                target,
                @"^\s*вкладк\w*",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        bool mentionsTab = Regex.IsMatch(
            target,
            @"\bвкладк\w*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        bool targetsNotepad = Regex.IsMatch(
            target,
            @"\b(блокнот\w*|notepad)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (!asksToClose || !mentionsTab || !targetsNotepad)
            return false;

        Match match = Regex.Match(
            target,
            @"вкладк\w*\s+(.+?)\s+(?:в|из)\s+(?:блокнот\w*|notepad)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (!match.Success)
            return false;

        tabName = match.Groups[1].Value.Trim(
            ' ', '\t', '\r', '\n', ',', '.', '!', '?', '"', '\'');

        return !string.IsNullOrWhiteSpace(tabName);
    }

    // ---------------------------------------------------------
    // ПРОВЕРКА РЕЗУЛЬТАТОВ КОМАНД
    // ---------------------------------------------------------

    private static bool IsCommandFailure(string result)
    {
        if (string.IsNullOrWhiteSpace(result))
            return true;

        string text = result.ToLowerInvariant();

        string[] failureMarkers =
        {
            "ошибка",
            "не удалось",
            "не получилось",
            "не выполнено",
            "не выполнена",
            "запрещено",
            "отменено",
            "не найдено",
            "не найден",
            "не обнаружено",
            "остаётся открытым",
            "остается открытым",
            "не закрылось",
            "не закрыто",
            "не отвечает"
        };

        return failureMarkers.Any(marker => text.Contains(marker));
    }

    // ---------------------------------------------------------
    // UI AUTOMATION: АНАЛИЗ ОКОН
    // ---------------------------------------------------------

    private async Task TestUIAutomationAsync()
    {
        try
        {
            ActivityText.Text = "Сканирую интерфейс Windows...";
            AIStatusText.Text = "R.A.Y. UI Automation";

            var windows = await Task.Run(
                () => _uiAutomationService.GetOpenWindows());

            var monitors = _screenCaptureService.GetMonitors()
                .OrderBy(m => m.X)
                .ToList();

            var result = new StringBuilder();

            result.AppendLine("АНАЛИЗ UI AUTOMATION");
            result.AppendLine();

            foreach (var monitor in monitors)
            {
                int monitorIndex = monitors.IndexOf(monitor);

                string monitorName = monitors.Count == 1
                    ? "Основной монитор"
                    : monitorIndex == 0
                        ? "Левый монитор"
                        : monitorIndex == monitors.Count - 1
                            ? "Правый монитор"
                            : $"Монитор {monitorIndex + 1}";

                result.AppendLine($"===== {monitorName} =====");

                var monitorWindows = windows.Where(window =>
                    window.X < monitor.X + monitor.Width &&
                    window.X + window.Width > monitor.X &&
                    window.Y < monitor.Y + monitor.Height &&
                    window.Y + window.Height > monitor.Y);

                foreach (var window in monitorWindows)
                {
                    result.AppendLine();
                    result.AppendLine($"ОКНО: {window.Title}");
                    result.AppendLine($"PID: {window.ProcessId}");

                    foreach (var element in window.Elements)
                    {
                        if (element.IsOffscreen)
                            continue;

                        result.AppendLine(
                            $"[{element.ControlType}] {element.Name} | " +
                            $"X={element.X:F0}, Y={element.Y:F0} | " +
                            $"Размер={element.Width:F0}x{element.Height:F0} | " +
                            $"Invoke={element.SupportsInvoke} | " +
                            $"Value={element.SupportsValue} | " +
                            $"Toggle={element.SupportsToggle}");
                    }
                }

                result.AppendLine();
            }

            AddMessage(
                "R.A.Y. UI AUTOMATION",
                result.ToString(),
                false);

            ActivityText.Text = "Сканирование интерфейса завершено";
            AIStatusText.Text = "UI Automation готов";
        }
        catch (Exception ex)
        {
            ActivityText.Text = "Ошибка UI Automation";
            AIStatusText.Text = ex.Message;

            RayDialog.Error(
                this,
                "UI Automation",
                ex.Message);
        }
    }

    private async void TestUIAutomationButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await TestUIAutomationAsync();
    }

    // ---------------------------------------------------------
    // ГОЛОСОВОЙ СИНТЕЗ
    // ---------------------------------------------------------

    private async Task SpeakResponseSafelyAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            string speechText = PrepareTextForSpeech(text);

            if (string.IsNullOrWhiteSpace(speechText))
                return;

            ActivityText.Text = "R.A.Y. говорит...";
            AIStatusText.Text = "Голосовой синтез Piper";

            await _textToSpeechService.SpeakAsync(
                speechText,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Речь была остановлена пользователем.
        }
        catch (Exception ex)
        {
            ActivityText.Text = "Голосовой синтез недоступен";
            AIStatusText.Text = ex.Message;
        }
    }

    // ---------------------------------------------------------
    // ЗРЕНИЕ: АНАЛИЗ МОНИТОРОВ
    // ---------------------------------------------------------

    private async void CaptureScreenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isGenerating ||
            _isInitializing ||
            _isVoiceBusy ||
            _isRecording ||
            _isVoiceSessionActive)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedModel))
        {
            RayDialog.Warning(
                this,
                "R.A.Y. Vision",
                "Сначала выбери языковую модель.");

            return;
        }

        _isGenerating = true;

        _generationCts = new CancellationTokenSource();
        CancellationToken token = _generationCts.Token;

        CaptureScreenButton.IsEnabled = false;
        MessageInput.IsEnabled = false;
        SendButton.IsEnabled = false;
        MicButton.IsEnabled = false;
        VoiceChatButton.IsEnabled = false;

        ActivityText.Text = "Подготавливаю мониторы...";
        AIStatusText.Text = "R.A.Y. Vision";

        try
        {
            var monitors = await Task.Run(
                () => _screenCaptureService.GetMonitors(),
                token);

            if (monitors == null || monitors.Count == 0)
            {
                throw new InvalidOperationException(
                    "Не удалось обнаружить мониторы.");
            }

            var orderedMonitors = monitors
                .OrderBy(m => m.X)
                .ToList();

            ActivityText.Text = "Сканирую открытые окна...";
            AIStatusText.Text = "R.A.Y. Window Detection";

            string windowsDescription = await Task.Run(
                () => _windowDetectionService.GetWindowsDescription(),
                token);

            var analysisResults = new StringBuilder();

            AddMessage(
                "ВЫ",
                "Проанализируй каждый мой монитор.",
                true);

            var responseText = AddMessage(
                "R.A.Y. VISION",
                "Подготавливаю анализ мониторов...",
                false);

            for (int i = 0; i < orderedMonitors.Count; i++)
            {
                token.ThrowIfCancellationRequested();

                var monitor = orderedMonitors[i];

                string monitorName = orderedMonitors.Count == 1
                    ? "Основной монитор"
                    : i == 0
                        ? "Левый монитор"
                        : i == orderedMonitors.Count - 1
                            ? "Правый монитор"
                            : $"Монитор {i + 1}";

                string primaryInfo = monitor.IsPrimary
                    ? "Этот монитор является основным."
                    : "Этот монитор не является основным.";

                ActivityText.Text =
                    $"Захватываю изображение: {monitorName}...";

                AIStatusText.Text =
                    $"R.A.Y. Vision | {i + 1}/{orderedMonitors.Count}";

                byte[] imageBytes = await Task.Run(
                    () => _screenCaptureService.CaptureMonitorAsPng(
                        monitor.Index),
                    token);

                ActivityText.Text =
                    $"Распознаю текст: {monitorName}...";

                OcrResult ocrResult =
                    await _screenOcrService.RecognizeAsync(
                        imageBytes,
                        token);

                string ocrDescription = string.Join(
                    Environment.NewLine,
                    ocrResult.Words
                        .Take(120)
                        .Select(word =>
                            $"Текст: \"{word.Text}\" | " +
                            $"X: {word.X}, Y: {word.Y} | " +
                            $"Размер: {word.Width}x{word.Height} | " +
                            $"Уверенность: {word.Confidence:P0}"));

                string prompt =
                    "Ты анализируешь ОДИН конкретный монитор компьютера. " +
                    "Не описывай другие мониторы и не переноси на этот экран " +
                    "содержимое окон, которых на изображении нет.\n\n" +

                    $"РАСПОЛОЖЕНИЕ: {monitorName}.\n" +
                    $"РАЗРЕШЕНИЕ: {monitor.Width}x{monitor.Height}.\n" +
                    $"СТАТУС: {primaryInfo}\n\n" +

                    "Проанализируй изображение:\n" +
                    "1. Какие приложения и окна видны?\n" +
                    "2. Что отображается в каждом окне?\n" +
                    "3. Есть ли ошибки, предупреждения или диалоговые окна?\n" +
                    "4. Какое окно выглядит активным?\n" +
                    "5. Какие важные элементы интерфейса видны?\n\n" +

                    "Дополнительная информация от Windows " +
                    "(это список окон всего рабочего стола, " +
                    "а не только текущего монитора):\n\n" +
                    "РЕЗУЛЬТАТЫ OCR:\n" +
                    "Ниже приведён текст, непосредственно распознанный " +
                    "OCR-движком с этого монитора. " +
                    "Координаты отсчитываются от левого верхнего угла " +
                    "изображения текущего монитора.\n\n" +

                    (ocrDescription.Length > 0
                        ? ocrDescription
                        : "Текст не обнаружен.") +

                    "\n\n" +
                    windowsDescription;

                ActivityText.Text =
                    $"Анализирую: {monitorName}...";

                string monitorResponse =
                    await _aiClient.AnalyzeImageAsync(
                        _selectedModel,
                        prompt,
                        imageBytes,
                        token);

                analysisResults.AppendLine(
                    $"===== {monitorName} =====");

                analysisResults.AppendLine(
                    $"OCR: обнаружено слов: {ocrResult.WordCount}");

                analysisResults.AppendLine(
                    $"Средняя уверенность OCR: {ocrResult.MeanConfidence:F1}%");

                analysisResults.AppendLine("Распознанный текст:");

                analysisResults.AppendLine(
                    string.IsNullOrWhiteSpace(ocrResult.FullText)
                        ? "Текст не обнаружен."
                        : ocrResult.FullText);

                analysisResults.AppendLine();
                analysisResults.AppendLine("Анализ визуальной модели:");

                analysisResults.AppendLine(
                    string.IsNullOrWhiteSpace(monitorResponse)
                        ? "Не удалось получить описание этого монитора."
                        : monitorResponse);

                analysisResults.AppendLine();

                responseText.Text = analysisResults.ToString();

                ChatScrollViewer.ScrollToEnd();
            }

            token.ThrowIfCancellationRequested();

            ActivityText.Text = "Объединяю результаты анализа...";
            AIStatusText.Text = "R.A.Y. Vision | Финализация";

            string finalResponse =
                "Анализ рабочего стола завершён.\n\n" +
                analysisResults;

            responseText.Text = finalResponse;

            await _chatService.AddLocalExchangeAsync(
                "Проанализируй каждый мой монитор.",
                finalResponse);

            RefreshHistoryList();

            ActivityText.Text = "Анализ всех мониторов завершён";
            AIStatusText.Text = "R.A.Y. Vision готов";
        }
        catch (OperationCanceledException)
        {
            ActivityText.Text = "Анализ отменён";
            AIStatusText.Text = "Операция остановлена";
        }
        catch (Exception ex)
        {
            ActivityText.Text = "Ошибка анализа экрана";
            AIStatusText.Text = ex.Message;

            RayDialog.Error(
                this,
                "R.A.Y. Vision",
                "Не удалось проанализировать экран.\n\n" + ex.Message);
        }
        finally
        {
            _generationCts?.Dispose();
            _generationCts = null;

            _isGenerating = false;

            CaptureScreenButton.IsEnabled = true;
            MessageInput.IsEnabled = !_isVoiceSessionActive;
            SendButton.IsEnabled = !_isVoiceSessionActive;

            MicButton.IsEnabled =
                !_isInitializing && !_isVoiceSessionActive;

            VoiceChatButton.IsEnabled = true;

            ChatScrollViewer.ScrollToEnd();
            MessageInput.Focus();
        }
    }

    // ---------------------------------------------------------
    // УПРАВЛЕНИЕ WINDOWS: ОДНА КОМАНДА
    // ---------------------------------------------------------

    private async Task ExecuteWindowsCommandAsync(
        string userMessage,
        RayCommand command,
        bool speakResponse = false)
    {
        _isGenerating = true;

        MessageInput.IsEnabled = false;
        MicButton.IsEnabled = false;
        SendButton.IsEnabled = false;

        AddMessage("ВЫ", userMessage, true);
        MessageInput.Clear();

        ActivityText.Text = "Выполняю команду Windows...";
        AIStatusText.Text = "Управление системой";

        try
        {
            string result;

            var permission = _actionPermissionService.Evaluate(command);

            if (permission == ActionPermission.Denied)
            {
                result = "Действие запрещено: " + command.Target;
            }
            else if (permission == ActionPermission.RequiresConfirmation)
            {
                bool confirmed = RayDialog.Confirm(
                    this,
                    "Подтверждение действия",
                    GetCommandConfirmationMessage(command),
                    GetCommandConfirmationButton(command),
                    "Отмена");

                if (!confirmed)
                {
                    result = "Действие отменено пользователем.";
                }
                else
                {
                    result = await _windowsControlService.ExecuteAsync(command);
                }
            }
            else
            {
                result = await _windowsControlService.ExecuteAsync(command);
            }

            if (IsCommandFailure(result))
            {
                string errorMessage =
                    $"Не получилось выполнить команду: {userMessage}\n{result}";

                await _chatService.AddLocalExchangeAsync(
                    userMessage,
                    errorMessage);

                AddMessage("R.A.Y.", errorMessage, false);

                if (speakResponse)
                    await SpeakResponseSafelyAsync(errorMessage);

                RefreshHistoryList();

                ActivityText.Text = "Не удалось выполнить команду";
                AIStatusText.Text = "Ошибка выполнения";
            }
            else
            {
                ActivityText.Text = "Команда выполнена";
                AIStatusText.Text = "Система готова";
            }
        }
        catch (Exception ex)
        {
            string errorMessage =
                $"Не получилось выполнить команду: {userMessage}\n{ex.Message}";

            await _chatService.AddLocalExchangeAsync(
                userMessage,
                errorMessage);

            AddMessage("R.A.Y.", errorMessage, false);

            if (speakResponse)
                await SpeakResponseSafelyAsync(errorMessage);

            ActivityText.Text = "Ошибка выполнения";
            AIStatusText.Text = ex.Message;

            RefreshHistoryList();
        }
        finally
        {
            _isGenerating = false;

            MessageInput.IsEnabled = !_isVoiceSessionActive;
            MicButton.IsEnabled = !_isInitializing && !_isVoiceSessionActive;
            SendButton.IsEnabled = !_isVoiceSessionActive;
            VoiceChatButton.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------
    // УПРАВЛЕНИЕ WINDOWS: НЕСКОЛЬКО КОМАНД
    // ---------------------------------------------------------

    private async Task ExecuteWindowsCommandsAsync(
        string userMessage,
        System.Collections.Generic.IReadOnlyList<RayCommand> commands,
        bool speakResponse = false)
    {
        if (commands == null || commands.Count == 0)
            return;

        _isGenerating = true;

        MessageInput.IsEnabled = false;
        MicButton.IsEnabled = false;
        SendButton.IsEnabled = false;

        AddMessage("ВЫ", userMessage, true);
        MessageInput.Clear();

        ActivityText.Text = "Выполняю команды Windows...";
        AIStatusText.Text = $"Команд в очереди: {commands.Count}";

        var failures = new System.Collections.Generic.List<string>();

        try
        {
            foreach (var command in commands)
            {
                ActivityText.Text = $"Выполняю: {command.Target}";
                AIStatusText.Text = command.Type.ToString();

                try
                {
                    var permission = _actionPermissionService.Evaluate(command);

                    if (permission == ActionPermission.Denied)
                    {
                        failures.Add(
                            $"{command.Target}: действие запрещено.");

                        continue;
                    }

                    if (permission == ActionPermission.RequiresConfirmation)
                    {
                        bool confirmed = RayDialog.Confirm(
                            this,
                            "Подтверждение действия",
                            GetCommandConfirmationMessage(command),
                            GetCommandConfirmationButton(command),
                            "Отмена");

                        if (!confirmed)
                        {
                            failures.Add(
                                $"{command.Target}: действие отменено.");

                            continue;
                        }
                    }

                    string result =
                        await _windowsControlService.ExecuteAsync(command);

                    if (IsCommandFailure(result))
                    {
                        failures.Add(
                            $"{command.Target}: {result}");
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(
                        $"{command.Target}: ошибка выполнения. {ex.Message}");
                }
            }

            if (failures.Count > 0)
            {
                string errorMessage =
                    $"Не получилось выполнить команду: {userMessage}\n\n" +
                    string.Join(Environment.NewLine, failures);

                await _chatService.AddLocalExchangeAsync(
                    userMessage,
                    errorMessage);

                AddMessage("R.A.Y.", errorMessage, false);

                if (speakResponse)
                    await SpeakResponseSafelyAsync(errorMessage);

                RefreshHistoryList();

                ActivityText.Text = "Некоторые команды не выполнены";
                AIStatusText.Text = "Есть ошибки";
            }
            else
            {
                ActivityText.Text = "Команды выполнены";
                AIStatusText.Text = "Система готова";
            }
        }
        catch (Exception ex)
        {
            string errorMessage =
                $"Не получилось выполнить команду: {userMessage}\n{ex.Message}";

            await _chatService.AddLocalExchangeAsync(
                userMessage,
                errorMessage);

            AddMessage("R.A.Y. CORE", errorMessage, false);

            if (speakResponse)
                await SpeakResponseSafelyAsync(errorMessage);

            ActivityText.Text = "Ошибка выполнения";
            AIStatusText.Text = ex.Message;
        }
        finally
        {
            _isGenerating = false;

            MessageInput.IsEnabled = !_isVoiceSessionActive;
            MicButton.IsEnabled =
                !_isInitializing && !_isVoiceSessionActive;

            SendButton.IsEnabled = !_isVoiceSessionActive;
            VoiceChatButton.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------
    // ОБЫЧНЫЙ ГОЛОСОВОЙ ВВОД
    // ---------------------------------------------------------

    private async void MicButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        // Повторное нажатие завершает диктовку, не удаляя уже распознанный текст.
        if (_isRecording)
        {
            if (!_voiceInputService.IsRecording || _isVoiceBusy)
                return;

            _isVoiceBusy = true;
            MicButton.IsEnabled = false;

            try
            {
                ActivityText.Text = "Завершаю диктовку...";
                AIStatusText.Text = "Финально распознаю всю запись";

                string finalText =
                    await _voiceInputService.StopRecordingAsync();

                if (!string.IsNullOrWhiteSpace(finalText))
                {
                    string whisperText = finalText;

                    ActivityText.Text = "Проверяю распознанный текст...";
                    AIStatusText.Text = "Исправляю ошибки Whisper";

                    var correctionTimer = Stopwatch.StartNew();
                    finalText = await CorrectVoiceTranscriptSafelyAsync(
                        whisperText);
                    correctionTimer.Stop();

                    MessageInput.Text = BuildDictationText(finalText);
                    MessageInput.CaretIndex = MessageInput.Text.Length;

                    AIStatusText.ToolTip =
                        $"WHISPER: {whisperText}\n\n" +
                        $"ГОТОВЫЙ ТЕКСТ: {finalText}\n\n" +
                        $"Время записи: {_voiceInputService.LastCaptureDuration.TotalSeconds:F2} с\n" +
                        $"Время Whisper: {_voiceInputService.LastRecognitionDuration.TotalSeconds:F2} с\n" +
                        $"Время коррекции: {correctionTimer.Elapsed.TotalSeconds:F2} с";
                }

                ActivityText.Text = "Диктовка завершена";
                AIStatusText.Text = "Готовый текст вставлен в поле ввода";
            }
            catch (Exception ex)
            {
                ActivityText.Text = "Ошибка остановки диктовки";
                AIStatusText.Text = ex.Message;

                RayDialog.Error(
                    this,
                    "R.A.Y. - Голосовая система",
                    "Не удалось завершить диктовку.\n\n" + ex.Message);
            }
            finally
            {
                _isRecording = false;
                _isVoiceBusy = false;

                UpdateAudioVisualizer(0);
                _audioVisualizerTimer.Stop();
                AudioVisualizerGrid.Visibility = Visibility.Collapsed;

                MicButton.IsEnabled =
                    !_isGenerating &&
                    !_isInitializing &&
                    !_isVoiceSessionActive;

                MicButton.Style =
                    (Style)FindResource("InputIconButtonInactive");
                MicButton.ToolTip = "Начать диктовку";

                MessageInput.Focus();
                MessageInput.CaretIndex = MessageInput.Text.Length;
            }

            return;
        }

        if (_isVoiceSessionActive ||
            _isVoiceBusy ||
            _isGenerating ||
            _isInitializing)
        {
            return;
        }

        _isVoiceBusy = true;
        _isRecording = true;

        MicButton.IsEnabled = true;
        MicButton.Style =
            (Style)FindResource("InputIconButtonActive");
        MicButton.ToolTip = "Остановить диктовку";

        _dictationBaseText = MessageInput.Text;
        MessageInput.CaretIndex = MessageInput.Text.Length;
        UpdateAudioVisualizer(0);
        _audioVisualizerTimer.Start();
        AudioVisualizerGrid.Visibility = Visibility.Visible;

        try
        {
            ActivityText.Text = "Слушаю... готовый текст появится после завершения диктовки.";
            AIStatusText.Text = "Запускаю диктовку";

            await _voiceInputService.StartRecordingAsync();

            _isVoiceBusy = false;
            ActivityText.Text = "Диктую... Говори обычным голосом.";
            AIStatusText.Text = "Запись идёт. Итоговый текст появится после остановки.";
        }
        catch (Exception ex)
        {
            _isRecording = false;
            _isVoiceBusy = false;

            UpdateAudioVisualizer(0);
            _audioVisualizerTimer.Stop();
            AudioVisualizerGrid.Visibility = Visibility.Collapsed;

            MicButton.Style =
                (Style)FindResource("InputIconButtonInactive");
            MicButton.ToolTip = "Начать диктовку";

            ActivityText.Text = "Ошибка голосового ввода";
            AIStatusText.Text = "Не удалось запустить микрофон";

            RayDialog.Error(
                this,
                "R.A.Y. - Голосовая система",
                "Не удалось запустить диктовку.\n\n" + ex.Message);
        }
    }

    // ---------------------------------------------------------
    // НЕПРЕРЫВНЫЙ ГОЛОСОВОЙ РЕЖИМ
    // ---------------------------------------------------------

    private async void VoiceChatButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isVoiceSessionActive)
        {
            VoiceChatButton.IsEnabled = false;

            _voiceSessionCts?.Cancel();
            _generationCts?.Cancel();
            _textToSpeechService.Stop();

            ActivityText.Text = "Останавливаю голосовой режим...";
            AIStatusText.Text = "Завершение разговора";

            return;
        }

        if (_isGenerating || _isInitializing ||
            _isVoiceBusy || _isRecording)
        {
            return;
        }

        _voiceSessionCts = new CancellationTokenSource();
        CancellationToken token = _voiceSessionCts.Token;

        _isVoiceSessionActive = true;

        UpdateAudioVisualizer(0);
        _audioVisualizerTimer.Start();
        AudioVisualizerGrid.Visibility = Visibility.Visible;

        VoiceChatButton.Style =
            (Style)FindResource("InputIconButtonActive");

        VoiceChatButton.ToolTip = "Остановить голосовой диалог";

        MessageInput.IsEnabled = false;
        SendButton.IsEnabled = false;
        MicButton.IsEnabled = false;

        try
        {
            ActivityText.Text = "Голосовое общение активно";
            AIStatusText.Text = "R.A.Y. слушает";

            while (!token.IsCancellationRequested)
            {
                ActivityText.Text = "Слушаю тебя...";
                AIStatusText.Text = "Ожидаю речь";

                var recognitionTimer = Stopwatch.StartNew();

                string recognizedText =
                    await _voiceInputService.ListenForUtteranceAsync(token);

                recognitionTimer.Stop();
                token.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(recognizedText))
                    continue;

                ActivityText.Text = "Проверяю распознанную фразу...";
                AIStatusText.Text = "Исправляю ошибки Whisper";

                var correctionTimer = Stopwatch.StartNew();
                string finalText = await CorrectVoiceTranscriptSafelyAsync(
                    recognizedText,
                    token);
                correctionTimer.Stop();

                AIStatusText.ToolTip =
                    $"WHISPER: {recognizedText}\n\n" +
                    $"ГОТОВЫЙ ТЕКСТ: {finalText}\n\n" +
                    $"Время записи и ожидания конца фразы: {_voiceInputService.LastCaptureDuration.TotalSeconds:F2} с\n" +
                    $"Время распознавания Whisper: {_voiceInputService.LastRecognitionDuration.TotalSeconds:F2} с\n" +
                    $"Время коррекции: {correctionTimer.Elapsed.TotalSeconds:F2} с\n" +
                    $"Общее время этапа распознавания и коррекции: {(recognitionTimer.Elapsed + correctionTimer.Elapsed).TotalSeconds:F2} с";

                ActivityText.Text = "Фраза готова, отправляю запрос...";
                AIStatusText.Text =
                    $"Whisper: {_voiceInputService.LastRecognitionDuration.TotalSeconds:F1} с | коррекция завершена";

                var responseTimer = Stopwatch.StartNew();

                await SendMessageAsync(
                    finalText,
                    speakResponse: true,
                    cancellationToken: token);

                responseTimer.Stop();
                AIStatusText.ToolTip +=
                    $"\n\nВремя обработки и ответа R.A.Y.: {responseTimer.Elapsed.TotalSeconds:F2} с.";

                token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException)
        {
            // Голосовой режим остановлен.
        }
        catch (Exception ex)
        {
            ActivityText.Text = "Ошибка голосового режима";
            AIStatusText.Text = ex.Message;

            RayDialog.Error(
                this,
                "R.A.Y. Voice",
                "Ошибка голосового общения:\n\n" + ex.Message);
        }
        finally
        {
            _textToSpeechService.Stop();

            _isVoiceSessionActive = false;

            UpdateAudioVisualizer(0);
            _audioVisualizerTimer.Stop();
            AudioVisualizerGrid.Visibility = Visibility.Collapsed;

            _voiceSessionCts?.Dispose();
            _voiceSessionCts = null;

            VoiceChatButton.ToolTip = "Начать голосовой диалог";
            VoiceChatButton.IsEnabled = true;

            MessageInput.IsEnabled = true;
            SendButton.IsEnabled = true;
            MicButton.IsEnabled = !_isInitializing && !_isGenerating;

            ActivityText.Text = "Голосовой режим завершён";
            AIStatusText.Text = "Система готова";

            MessageInput.Focus();

            VoiceChatButton.Style =
                (Style)FindResource("InputIconButtonInactive");
        }
    }

    // ---------------------------------------------------------
    // ИНИЦИАЛИЗАЦИЯ
    // ---------------------------------------------------------

    private async void Window_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        await InitializeAIAsync();
    }

    private enum ConnectionState
    {
        Checking,
        Connected,
        Disconnected
    }

    private void SetConnectionStatus(string text, ConnectionState state)
    {
        ConnectionStatusText.Text = text;

        var (background, border, dot, foreground) = state switch
        {
            ConnectionState.Connected =>
                ("#123A2B", "#1D7653", "#35D399", "#8BE8BE"),

            ConnectionState.Disconnected =>
                ("#401F22", "#8C343B", "#FF626B", "#FF9A9F"),

            _ =>
                ("#302A1B", "#80652A", "#F5C451", "#F5D98A")
        };

        ConnectionStatusBadge.Background = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(background)!);
        ConnectionStatusBadge.BorderBrush = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(border)!);
        ConnectionStatusIndicator.Fill = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(dot)!);
        ConnectionStatusText.Foreground = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(foreground)!);
    }

    private async Task InitializeAIAsync()
    {
        _isInitializing = true;

        SetConnectionStatus(" ПРОВЕРКА...", ConnectionState.Checking);
        AIStatusText.Text = "Загрузка локальной памяти...";
        AIModelNameText.Text = "Поиск моделей";

        try
        {
            await _chatService.InitializeAsync();

            RenderCurrentConversation();
            RefreshHistoryList();

            AIStatusText.Text = "Подключение к LM Studio...";

            var models = await _modelManager.GetAvailableModelsAsync();

            ModelSelector.ItemsSource = models;

            if (models.Count == 0)
            {
                throw new InvalidOperationException(
                    "LM Studio не обнаружила доступных моделей.");
            }

            int preferredIndex = models.IndexOf("qwen3.5-9b");

            ModelSelector.SelectedIndex =
                preferredIndex >= 0 ? preferredIndex : 0;

            _selectedModel = models[ModelSelector.SelectedIndex];

            SetConnectionStatus(" ПОДКЛЮЧЕНО", ConnectionState.Connected);
            AIModelNameText.Text = _selectedModel;
            AIStatusText.Text = $"Доступно моделей: {models.Count}";

            AddMessage(
                "R.A.Y. CORE",
                "Связь с LM Studio установлена. Локальная память загружена. Я готов к работе.",
                false);
        }
        catch (Exception ex)
        {
            SetConnectionStatus(" НЕТ СВЯЗИ", ConnectionState.Disconnected);
            AIModelNameText.Text = "Модель не подключена";
            AIStatusText.Text = "Ошибка инициализации";

            AddMessage(
                "R.A.Y. CORE",
                "Не удалось инициализировать систему.\n\n" + ex.Message,
                false);
        }
        finally
        {
            _isInitializing = false;
            MessageInput.Focus();
        }
    }

    // ---------------------------------------------------------
    // ИСТОРИЯ ДИАЛОГОВ
    // ---------------------------------------------------------

    private void RefreshHistoryList()
    {
        _isRefreshingHistory = true;

        try
        {
            HistoryListBox.ItemsSource = null;
            HistoryListBox.ItemsSource = _chatService.Conversations;

            if (_chatService.CurrentConversation is not null)
            {
                HistoryListBox.SelectedItem =
                    _chatService.Conversations.FirstOrDefault(
                        c => c.Id == _chatService.CurrentConversation.Id);
            }
        }
        finally
        {
            _isRefreshingHistory = false;
        }
    }

    private void RenderCurrentConversation()
    {
        ChatPanel.Children.Clear();

        var conversation = _chatService.CurrentConversation;

        if (conversation is null || conversation.Messages.Count == 0)
        {
            AddMessage(
                "R.A.Y. CORE",
                "Новый диалог создан. Ожидаю вашу команду.",
                false);

            return;
        }

        foreach (var message in conversation.Messages)
        {
            if (message.role == "user")
            {
                AddMessage("ВЫ", message.content, true);
            }
            else if (message.role == "assistant")
            {
                AddMessage("R.A.Y.", message.content, false);
            }
        }

        ChatScrollViewer.ScrollToEnd();
    }

    private async void NewChatButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isGenerating)
        {
            RayDialog.Info(
                this,
                "R.A.Y.",
                "Дождитесь завершения генерации ответа.");

            return;
        }

        await _chatService.StartNewConversationAsync();

        RenderCurrentConversation();
        RefreshHistoryList();

        MessageInput.Focus();
    }

    private async void HistoryListBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_isRefreshingHistory ||
            HistoryListBox.SelectedItem is not Conversation conversation)
        {
            return;
        }

        if (_isGenerating)
        {
            RayDialog.Info(
                this,
                "R.A.Y.",
                "Сначала дождитесь завершения ответа.");

            RefreshHistoryList();
            return;
        }

        try
        {
            await _chatService.LoadConversationAsync(conversation.Id);

            RenderCurrentConversation();
            MessageInput.Focus();
        }
        catch (Exception ex)
        {
            RayDialog.Error(
                this,
                "Ошибка открытия диалога",
                ex.Message);
        }
    }

    private async void RenameChatButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (HistoryListBox.SelectedItem is not Conversation conversation)
        {
            RayDialog.Info(
                this,
                "Переименование диалога",
                "Сначала выберите диалог.");

            return;
        }

        string? newTitle = RayDialog.Prompt(
            this,
            "Переименование диалога",
            "Введите новое название:",
            conversation.Title);

        if (string.IsNullOrWhiteSpace(newTitle))
            return;

        await _chatService.RenameConversationAsync(
            conversation.Id,
            newTitle);

        RefreshHistoryList();
    }

    private async void DeleteChatButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (HistoryListBox.SelectedItem is not Conversation conversation)
        {
            RayDialog.Info(
                this,
                "Удаление диалога",
                "Сначала выберите диалог.");

            return;
        }

        bool confirmed = RayDialog.Confirm(
            this,
            "Удаление диалога",
            $"Удалить диалог «{conversation.Title}»?\n\n" +
            "Это действие нельзя отменить.",
            "Удалить",
            "Отмена");

        if (!confirmed)
            return;

        if (_isGenerating)
        {
            RayDialog.Warning(
                this,
                "Удаление диалога",
                "Нельзя удалять диалог во время генерации.");

            return;
        }

        await _chatService.DeleteConversationAsync(conversation.Id);

        RenderCurrentConversation();
        RefreshHistoryList();
    }

    private void MemoryButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        var window = new MemoryWindow(_chatService)
        {
            Owner = this
        };

        window.ShowDialog();
    }

    // ---------------------------------------------------------
    // ФОРМАТИРОВАНИЕ ТЕКСТА ДЛЯ PIPER
    // ---------------------------------------------------------

    private static string PrepareTextForSpeech(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        text = Regex.Replace(
            text,
            @"```[\s\S]*?```",
            " ");

        text = Regex.Replace(
            text,
            @"\[([^\]]+)\]\([^)]+\)",
            "$1");

        text = Regex.Replace(
            text,
            @"https?://\S+",
            " ");

        text = Regex.Replace(
            text,
            @"(?m)^\s{0,3}#{1,6}\s*",
            "");

        text = Regex.Replace(
            text,
            @"(?m)^\s*[-*+]\s+",
            "");

        text = Regex.Replace(
            text,
            @"(?m)^\s*\d+[.)]\s+",
            "");

        text = Regex.Replace(
            text,
            @"(\*\*|__)(.*?)\1",
            "$2");

        text = Regex.Replace(
            text,
            @"(?<!\*)\*([^*\n]+)\*(?!\*)",
            "$1");

        text = Regex.Replace(
            text,
            @"(?<!_)_([^_\n]+)_(?!_)",
            "$1");

        text = Regex.Replace(
            text,
            @"[*_`~#>|\\]",
            " ");

        text = Regex.Replace(text, @"\s+", " ");
        text = Regex.Replace(text, @"\s+([,.!?;:])", "$1");

        text = Regex.Replace(
            text,
            @"[\uD800-\uDBFF][\uDC00-\uDFFF]|[\u2600-\u27BF\uFE0F\u200D]",
            " ");

        return text.Trim();
    }

    // ---------------------------------------------------------
    // ВЫБОР МОДЕЛИ
    // ---------------------------------------------------------

    private void ModelSelector_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_isInitializing ||
            ModelSelector.SelectedItem is not string model)
        {
            return;
        }

        _selectedModel = model;

        AIModelNameText.Text = model;
        AIStatusText.Text = "Модель выбрана";

        AddMessage(
            "R.A.Y. CORE",
            $"Активная модель изменена на {model}.",
            false);
    }

    // ---------------------------------------------------------
    // ОТПРАВКА СООБЩЕНИЙ
    // ---------------------------------------------------------

    private async void SendButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isChatGenerating)
        {
            _generationCts?.Cancel();
            return;
        }

        await SendMessageAsync();
    }

    private void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(24, 24, 24)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(54, 54, 54)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5),
            HasDropShadow = false,
            SnapsToDevicePixels = true
        };

        var menuBorder = new FrameworkElementFactory(typeof(Border));
        menuBorder.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(24, 24, 24)));
        menuBorder.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(54, 54, 54)));
        menuBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        menuBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        var menuItems = new FrameworkElementFactory(typeof(ItemsPresenter));
        menuItems.SetValue(ItemsPresenter.MarginProperty, new Thickness(3));
        menuBorder.AppendChild(menuItems);
        menu.Template = new ControlTemplate(typeof(ContextMenu)) { VisualTree = menuBorder };

        var itemStyle = new Style(typeof(MenuItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 9, 18, 9)));
        itemStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12d));
        itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, CreateAttachmentMenuItemTemplate()));
        menu.Resources[typeof(MenuItem)] = itemStyle;

        AddAttachmentMenuItem(menu, "＋", "Прикрепить файл", "Все файлы|*.*");
        AddAttachmentMenuItem(menu, "▧", "Добавить изображение", "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp");
        AddAttachmentMenuItem(menu, "▶", "Добавить видео", "Видео|*.mp4;*.mkv;*.avi;*.mov;*.webm");

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private static ControlTemplate CreateAttachmentMenuItemTemplate()
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.Name = "MenuItemBorder";
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        root.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        root.SetValue(Border.PaddingProperty, new Thickness(10, 8, 14, 8));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        root.AppendChild(content);

        var template = new ControlTemplate(typeof(MenuItem)) { VisualTree = root };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(48, 48, 48)), "MenuItemBorder"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(62, 62, 62)), "MenuItemBorder"));
        template.Triggers.Add(pressed);
        return template;
    }

    private void AddAttachmentMenuItem(ContextMenu menu, string symbol, string title, string filter)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock
        {
            Text = symbol,
            Width = 25,
            Foreground = new SolidColorBrush(Color.FromRgb(190, 190, 190)),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Title = title,
                Filter = filter + "|Все файлы|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) == true)
                AddAttachments(dialog.FileNames);
        };
        menu.Items.Add(item);
    }

    private void MessageInput_DragOver(object sender, DragEventArgs e)
    {
        bool hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void MessageInput_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            AddAttachments(files);

        e.Handled = true;
    }

    private void AddAttachments(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (File.Exists(path) && !_pendingAttachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                _pendingAttachments.Add(path);
        }

        RefreshAttachmentPanel();
    }

    private void RefreshAttachmentPanel()
    {
        AttachmentScroller.Visibility = _pendingAttachments.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        int count = _pendingAttachments.Count;
        AttachmentSummaryText.Text = $"Вложений: {count}";
        AttachmentManageButton.ToolTip = $"Управление вложениями ({count})";
    }

    private void ManageAttachments_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingAttachments.Count == 0)
            return;

        var manager = new Window
        {
            Title = "Вложения сообщения",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 820,
            Height = 640,
            MinWidth = 680,
            MinHeight = 480,
            Background = Brushes.Transparent,
            AllowsTransparency = true,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI"),
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize
        };

        System.Windows.Shell.WindowChrome.SetWindowChrome(manager, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 42,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(14)
        });

        Button MakeButton(string text, bool primary = false)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(15, 8, 15, 8),
                Margin = new Thickness(5, 0, 0, 0),
                Background = new SolidColorBrush(primary
                    ? Color.FromRgb(225, 225, 225)
                    : Color.FromRgb(42, 42, 42)),
                Foreground = new SolidColorBrush(primary
                    ? Color.FromRgb(20, 20, 20)
                    : Color.FromRgb(225, 225, 225)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(65, 65, 65)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                FontSize = 12,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
            };
        }

        FrameworkElement BuildContent()
        {
            var root = new Grid();

            // Border.ClipToBounds clips only to a rectangle. Clip the complete
            // window content to a rounded geometry so the title bar cannot
            // paint square corners over the rounded outer frame.
            var windowClip = new RectangleGeometry
            {
                RadiusX = 14,
                RadiusY = 14
            };
            root.Clip = windowClip;
            root.SizeChanged += (_, args) =>
            {
                windowClip.Rect = new Rect(root.RenderSize);
            };

            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleBar = new Grid
            {
                Background = new SolidColorBrush(Color.FromRgb(9, 9, 9)),
                Height = 42
            };
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var appTitle = new TextBlock
            {
                Text = "R.A.Y.  |  ВЛОЖЕНИЯ",
                Foreground = new SolidColorBrush(Color.FromRgb(170, 170, 170)),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(17, 0, 0, 0)
            };
            titleBar.Children.Add(appTitle);

            var titleButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            var closeWindowButton = new Button
            {
                Content = "×",
                Width = 48,
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180)),
                BorderThickness = new Thickness(0),
                FontSize = 18,
                Cursor = Cursors.Hand
            };
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(closeWindowButton, true);
            closeWindowButton.Click += (_, _) => manager.Close();
            closeWindowButton.MouseEnter += (_, _) =>
            {
                closeWindowButton.Background = new SolidColorBrush(Color.FromRgb(190, 45, 45));
                closeWindowButton.Foreground = Brushes.White;
            };
            closeWindowButton.MouseLeave += (_, _) =>
            {
                closeWindowButton.Background = Brushes.Transparent;
                closeWindowButton.Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180));
            };
            titleButtons.Children.Add(closeWindowButton);
            Grid.SetColumn(titleButtons, 1);
            titleBar.Children.Add(titleButtons);
            Grid.SetRow(titleBar, 0);
            root.Children.Add(titleBar);

            var body = new DockPanel { Margin = new Thickness(20) };
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            header.Children.Add(new TextBlock
            {
                Text = "Вложения",
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            header.Children.Add(new TextBlock
            {
                Text = $"Подготовлено файлов: {_pendingAttachments.Count}. Удаляй ненужные, всё остальное отправится вместе с сообщением.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(145, 145, 145)),
                Margin = new Thickness(0, 5, 0, 0)
            });
            DockPanel.SetDock(header, Dock.Top);
            body.Children.Add(header);

            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 15, 0, 0) };
            var clearButton = MakeButton("Очистить всё");
            clearButton.Foreground = new SolidColorBrush(Color.FromRgb(225, 115, 115));
            clearButton.Click += (_, _) =>
            {
                _pendingAttachments.Clear();
                RefreshAttachmentPanel();
                manager.Close();
            };
            DockPanel.SetDock(clearButton, Dock.Left);
            footer.Children.Add(clearButton);

            var closeButton = MakeButton("Готово");
            closeButton.Foreground = Brushes.White;
            closeButton.Click += (_, _) => manager.Close();
            DockPanel.SetDock(closeButton, Dock.Right);
            footer.Children.Add(closeButton);

            DockPanel.SetDock(footer, Dock.Bottom);
            body.Children.Add(footer);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            var groups = new StackPanel();

            void AddSection(string title, List<string> paths, string emptyText)
            {
                if (paths.Count == 0)
                    return;

                var section = new StackPanel { Margin = new Thickness(0, 0, 0, 17) };
                section.Children.Add(new TextBlock
                {
                    Text = $"{title}  ·  {paths.Count}",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(185, 185, 185)),
                    Margin = new Thickness(1, 0, 0, 9)
                });

                var cards = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (string path in paths)
                {
                    string extension = Path.GetExtension(path).ToLowerInvariant();
                    bool isImage = extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";
                    bool isVideo = extension is ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm";

                    var card = new Border
                    {
                        Width = 365,
                        Height = 76,
                        Margin = new Thickness(0, 0, 10, 9),
                        Padding = new Thickness(9),
                        Background = new SolidColorBrush(Color.FromRgb(29, 29, 29)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(55, 55, 55)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10)
                    };

                    var layout = new Grid();
                    layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
                    layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

                    var preview = new Border
                    {
                        Width = 48,
                        Height = 48,
                        CornerRadius = new CornerRadius(7),
                        Background = new SolidColorBrush(Color.FromRgb(17, 17, 17)),
                        ClipToBounds = true,
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    if (isImage)
                    {
                        preview.Child = CreateAttachmentPreview(path);
                    }
                    else
                    {
                        preview.Child = new TextBlock
                        {
                            Text = isVideo ? "▶" : GetAttachmentGlyph(extension),
                            FontSize = isVideo ? 19 : 10,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Color.FromRgb(185, 185, 185)),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                    }

                    layout.Children.Add(preview);

                    var details = new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 5, 0)
                    };
                    details.Children.Add(new TextBlock
                    {
                        Text = Path.GetFileName(path),
                        FontSize = 11,
                        Foreground = Brushes.White,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = path
                    });

                    string sizeText;
                    try
                    {
                        long bytes = new FileInfo(path).Length;
                        sizeText = bytes >= 1024L * 1024L
                            ? $"{bytes / 1024d / 1024d:0.0} МБ"
                            : bytes >= 1024L
                                ? $"{bytes / 1024d:0} КБ"
                                : $"{bytes} Б";
                    }
                    catch { sizeText = "Размер неизвестен"; }

                    details.Children.Add(new TextBlock
                    {
                        Text = (isImage ? "Изображение" : isVideo ? "Видео" : "Файл") + $"  ·  {sizeText}",
                        FontSize = 9,
                        Foreground = new SolidColorBrush(Color.FromRgb(135, 135, 135)),
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                    Grid.SetColumn(details, 1);
                    layout.Children.Add(details);

                    var remove = new Button
                    {
                        Content = "×",
                        Width = 26,
                        Height = 26,
                        Padding = new Thickness(0),
                        Background = Brushes.Transparent,
                        Foreground = new SolidColorBrush(Color.FromRgb(155, 155, 155)),
                        BorderThickness = new Thickness(0),
                        FontSize = 19,
                        Cursor = Cursors.Hand,
                        ToolTip = "Убрать вложение",
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    remove.Click += (_, _) =>
                    {
                        _pendingAttachments.Remove(path);
                        RefreshAttachmentPanel();
                        manager.Content = BuildContent();
                        if (_pendingAttachments.Count == 0)
                            manager.Close();
                    };
                    Grid.SetColumn(remove, 2);
                    layout.Children.Add(remove);

                    card.Child = layout;
                    cards.Children.Add(card);
                }

                section.Children.Add(cards);
                groups.Children.Add(section);
            }

            var existing = _pendingAttachments.Where(File.Exists).ToList();
            var images = existing.Where(p => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }
                .Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
            var videos = existing.Where(p => new[] { ".mp4", ".mkv", ".avi", ".mov", ".webm" }
                .Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
            var media = images.Concat(videos).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = existing.Where(p => !media.Contains(p)).ToList();

            AddSection("ИЗОБРАЖЕНИЯ", images, "Нет изображений");
            AddSection("ВИДЕО", videos, "Нет видео");
            AddSection("ФАЙЛЫ", files, "Нет файлов");

            if (groups.Children.Count == 0)
            {
                groups.Children.Add(new TextBlock
                {
                    Text = "Вложения не найдены. Возможно, исходные файлы были перемещены или удалены.",
                    Foreground = new SolidColorBrush(Color.FromRgb(145, 145, 145)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 8, 2, 0)
                });
            }

            scroll.Content = groups;
            body.Children.Add(scroll);
            return new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(15, 15, 15)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(48, 48, 48)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                ClipToBounds = true,
                Child = root
            };
        }

        manager.Content = BuildContent();
        manager.ShowDialog();
    }

    private static string GetAttachmentGlyph(string extension)
    {
        return extension switch
        {
            ".pdf" => "PDF",
            ".doc" or ".docx" or ".txt" or ".rtf" => "TXT",
            ".xls" or ".xlsx" or ".csv" => "XLS",
            ".zip" or ".rar" or ".7z" => "ZIP",
            ".exe" or ".msi" => "APP",
            _ => "FILE"
        };
    }

    private static FrameworkElement CreateAttachmentPreview(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        var previewBorder = new Border
        {
            Width = 42,
            Height = 42,
            Background = new SolidColorBrush(Color.FromRgb(18, 18, 18)),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true
        };

        if (extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp")
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 100;
                bitmap.EndInit();
                bitmap.Freeze();

                previewBorder.Child = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.UniformToFill
                };
                return previewBorder;
            }
            catch
            {
                previewBorder.Child = new TextBlock
                {
                    Text = "IMG",
                    Foreground = Brushes.Gray,
                    FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                return previewBorder;
            }
        }

        if (extension is ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm")
        {
            var video = new MediaElement
            {
                Source = new Uri(path, UriKind.Absolute),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Stop,
                Stretch = Stretch.UniformToFill,
                IsMuted = true,
                ScrubbingEnabled = true
            };
            video.MediaOpened += (_, _) =>
            {
                video.Position = TimeSpan.Zero;
                video.Pause();
            };
            video.MediaFailed += (_, _) =>
            {
                previewBorder.Child = new TextBlock
                {
                    Text = "▶",
                    Foreground = Brushes.White,
                    FontSize = 17,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            };
            previewBorder.Child = video;
            video.Loaded += (_, _) => video.Play();
            return previewBorder;
        }

        return previewBorder;
    }

    private static FrameworkElement CreateFileFallback(string symbol, string label)
    {
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new TextBlock
        {
            Text = symbol,
            Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180)),
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.FromRgb(130, 130, 130)),
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        return stack;
    }

    private string BuildAttachmentPrompt(string message)
    {
        if (_pendingAttachments.Count == 0)
            return message;

        var result = new StringBuilder(message);
        result.AppendLine();
        result.AppendLine();
        result.AppendLine("ПРИКРЕПЛЁННЫЕ ФАЙЛЫ:");

        foreach (string path in _pendingAttachments)
        {
            result.AppendLine($"- {Path.GetFileName(path)} (локальный путь: {path})");

            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".txt" or ".md" or ".csv" or ".json" or ".xml" or ".log")
            {
                try
                {
                    string content = File.ReadAllText(path);
                    if (content.Length > 20000)
                        content = content[..20000] + Environment.NewLine + "[Файл обрезан до 20 000 символов]";

                    result.AppendLine("Содержимое текстового файла:");
                    result.AppendLine(content);
                }
                catch (Exception ex)
                {
                    result.AppendLine($"Не удалось прочитать текст файла: {ex.Message}");
                }
            }
            else if (extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp")
            {
                result.AppendLine("Это изображение. Текущая текстовая модель не получает его пиксели автоматически.");
            }
            else if (extension is ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm")
            {
                result.AppendLine("Это видео. Для анализа видеоряда потребуется отдельная обработка кадров.");
            }
        }

        return result.ToString();
    }

    private void MessageInput_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(UpdateMessageInputHeight));
    }

    private void UpdateMessageInputHeight()
    {
        if (MessageInput == null)
            return;

        const double minHeight = 42;
        const double maxHeight = 140;

        double lineHeight = MessageInput.FontSize * 1.45;
        int lines = Math.Max(1, MessageInput.LineCount);

        double desiredHeight =
            lines * lineHeight +
            MessageInput.Padding.Top +
            MessageInput.Padding.Bottom + 4;

        MessageInput.Height = Math.Clamp(
            desiredHeight,
            minHeight,
            maxHeight);
    }

    private async void MessageInput_KeyDown(
        object sender,
        KeyEventArgs e)
    {
        if (e.Key == Key.Enter &&
            Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await SendMessageAsync();
        }
        else if (e.Key == Key.Escape && _isGenerating)
        {
            e.Handled = true;
            _generationCts?.Cancel();
        }
    }

    // ---------------------------------------------------------
    // ГЛАВНЫЙ МАРШРУТИЗАТОР СООБЩЕНИЙ
    // ---------------------------------------------------------

    private async Task SendMessageAsync(
        string? messageOverride = null,
        bool speakResponse = false,
        CancellationToken cancellationToken = default)
    {
        if (_isGenerating ||
            _isInitializing ||
            _isVoiceBusy ||
            _isRecording ||
            (_isVoiceSessionActive && messageOverride is null))
        {
            return;
        }

        string message = messageOverride ?? MessageInput.Text.Trim();

        if (string.IsNullOrWhiteSpace(message) && _pendingAttachments.Count == 0)
            return;

        if (_pendingAttachments.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(message))
                message = "Проанализируй прикреплённые файлы.";
            message = BuildAttachmentPrompt(message);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 1. Сначала проверяем команды управления интерфейсом.
        if (_uiCommandRouter.TryParse(message, out var uiCommand))
        {
            await ExecuteUICommandAsync(
                message,
                uiCommand,
                speakResponse,
                cancellationToken);

            return;
        }

        // 2. Затем проверяем команды управления Windows.
        if (_commandRouter.TryParseMany(message, out var commands))
        {
            if (commands.Count == 1)
            {
                await ExecuteWindowsCommandAsync(
                    message,
                    commands[0],
                    speakResponse);
            }
            else
            {
                await ExecuteWindowsCommandsAsync(
                    message,
                    commands,
                    speakResponse);
            }

            return;
        }

        // 3. Если это не команда, отправляем запрос в Qwen.
        if (string.IsNullOrWhiteSpace(_selectedModel))
        {
            AddMessage(
                "R.A.Y. CORE",
                "Сначала необходимо выбрать языковую модель.",
                false);

            return;
        }

        AddMessage("ВЫ", message, true);

        _pendingAttachments.Clear();
        RefreshAttachmentPanel();
        MessageInput.Clear();

        _isGenerating = true;
        _isChatGenerating = true;

        MessageInput.IsEnabled = true;
        MicButton.IsEnabled = false;

        SendButton.IsEnabled = true;
        SendButton.Content = "■";
        SendButton.ToolTip = "Остановить генерацию";

        ActivityText.Text = "R.A.Y. формирует ответ...";
        AIStatusText.Text = "Генерация ответа";

        var responseText = AddMessage(
            "R.A.Y.",
            "Анализирую запрос...",
            false);

        _generationCts = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken)
            : new CancellationTokenSource();

        CancellationToken generationToken = _generationCts.Token;

        try
        {
            string response = await _chatService.SendAsync(
                _selectedModel,
                message,
                generationToken);

            responseText.Text = string.IsNullOrWhiteSpace(response)
                ? "Модель вернула пустой ответ."
                : response;

            if (speakResponse && !string.IsNullOrWhiteSpace(response))
            {
                await SpeakResponseSafelyAsync(
                    response,
                    generationToken);
            }

            RefreshHistoryList();
        }
        catch (OperationCanceledException)
        {
            responseText.Text = "Генерация ответа отменена.";
        }
        catch (Exception ex)
        {
            responseText.Text =
                "Не удалось получить ответ от модели.\n\n" +
                ex.Message;

            AIStatusText.Text = "Ошибка генерации";
        }
        finally
        {
            _generationCts?.Dispose();
            _generationCts = null;

            _isGenerating = false;
            _isChatGenerating = false;

            CaptureScreenButton.IsEnabled = true;

            MessageInput.IsEnabled = !_isVoiceSessionActive;
            SendButton.IsEnabled = !_isVoiceSessionActive;

            SendButton.Content = "↑";
            SendButton.ToolTip = "Отправить сообщение";

            MicButton.IsEnabled =
                !_isInitializing && !_isVoiceSessionActive;

            VoiceChatButton.IsEnabled = true;

            ChatScrollViewer.ScrollToEnd();
            MessageInput.Focus();
        }
    }

    // ---------------------------------------------------------
    // ПРОКРУТКА ЧАТА КОЛЁСИКОМ МЫШИ
    // ---------------------------------------------------------

    private void ChatScrollViewer_PreviewMouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        if (ChatScrollViewer == null || e.Delta == 0)
            return;

        // TextBox внутри сообщений может перехватывать MouseWheel.
        // Обрабатываем событие на родительском ScrollViewer заранее,
        // чтобы колесо прокручивало весь чат даже над текстом сообщения.
        ChatScrollViewer.ScrollToVerticalOffset(
            ChatScrollViewer.VerticalOffset - e.Delta);

        e.Handled = true;
    }

    // ---------------------------------------------------------
    // ДОБАВЛЕНИЕ СООБЩЕНИЙ В ИНТЕРФЕЙС
    // ---------------------------------------------------------

    private TextBox AddMessage(
        string author,
        string message,
        bool isUser)
    {
        var container = new Border
        {
            Background = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    isUser ? "#252525" : "#191919")!),

            BorderBrush = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString("#303030")!),

            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(17, 14, 17, 14),
            Margin = new Thickness(0, 7, 0, 7),
            MaxWidth = 540,

            HorizontalAlignment = isUser
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Left
        };

        var content = new StackPanel();

        var title = new TextBlock
        {
            Text = author,

            Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(
                    isUser ? "#E5E5E5" : "#AFAFAF")!),

            FontWeight = FontWeights.SemiBold,
            FontSize = 11
        };

        // Read-only TextBox keeps the message selectable with the mouse
        // and supports Ctrl+C / the standard Copy context-menu command.
        var body = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Foreground = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString("#F2F2F2")!),
            FontSize = 13,
            Margin = new Thickness(0, 8, 0, 0),
            Cursor = Cursors.IBeam,
            Focusable = true
        };

        content.Children.Add(title);
        content.Children.Add(body);

        container.Child = content;

        ChatPanel.Children.Add(container);
        ChatScrollViewer.ScrollToEnd();

        return body;
    }

    // ---------------------------------------------------------
    // ЗАКРЫТИЕ ПРИЛОЖЕНИЯ
    // ---------------------------------------------------------

    protected override void OnClosed(EventArgs e)
    {
        _voiceSessionCts?.Cancel();
        _generationCts?.Cancel();

        _textToSpeechService.Stop();

        _voiceInputService.Dispose();
        _textToSpeechService.Dispose();

        base.OnClosed(e);
    }
}
