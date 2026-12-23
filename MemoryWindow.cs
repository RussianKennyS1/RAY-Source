
using RAY.Models;
using RAY.Services;
using System;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shell;

namespace RAY;

public sealed class MemoryWindow : Window
{
    private readonly ChatService _chatService;

    private readonly ListBox _memoryList;
    private readonly ComboBox _categoryBox;
    private readonly TextBox _contentBox;
    private readonly WrapPanel _categoryFilterPanel;
    private string _selectedCategoryFilter = string.Empty;

    private static readonly Brush BackgroundBrush = Brush("#090909");
    private static readonly Brush PanelBrush = Brush("#191919");
    private static readonly Brush InputBrush = Brush("#202020");
    private static readonly Brush BorderBrushColor = Brush("#303030");
    private static readonly Brush TextBrush = Brush("#F2F2F2");
    private static readonly Brush MutedBrush = Brush("#929292");
    private static readonly Brush AccentBrush = Brush("#E5E5E5");

    public MemoryWindow(ChatService chatService)
    {
        _chatService = chatService;

        Title = "Память R.A.Y.";

        Width = 720;
        Height = 620;

        MinWidth = 560;
        MinHeight = 480;

        MaxWidth = 1100;
        MaxHeight = 900;

        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;

        Background = BackgroundBrush;
        Foreground = TextBrush;
        FontFamily = new FontFamily("Segoe UI");
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 42,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            UseAeroCaptionButtons = false
        });
        BorderThickness = new Thickness(0);

        // Главная сетка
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

        root.RowDefinitions.Add(
     new RowDefinition { Height = new GridLength(42) });

        root.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        root.RowDefinitions.Add(
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        root.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        // Верхняя панель
        var titleBar = new Grid
        {
            Height = 42,
            Margin = new Thickness(0),
            Background = Brush("#090909")
        };

        titleBar.ColumnDefinitions.Add(
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        titleBar.ColumnDefinitions.Add(
            new ColumnDefinition { Width = GridLength.Auto });

        var windowTitle = new TextBlock
        {
            Text = "R.A.Y.  |  ПАМЯТЬ",
            Foreground = MutedBrush,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        titleBar.Children.Add(windowTitle);

        var closeButton = new Button
        {
            Content = "×",
            Width = 42,
            Height = 42,
            Background = Brushes.Transparent,
            Foreground = Brush("#B4B4B4"),
            BorderThickness = new Thickness(0),
            FontSize = 23,
            FontWeight = FontWeights.Light,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false
        };
        closeButton.HorizontalAlignment = HorizontalAlignment.Right;
        closeButton.VerticalAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(closeButton, true);
        closeButton.Click += (_, _) => Close();
        closeButton.MouseEnter += (_, _) =>
        {
            closeButton.Background = Brush("#BE2D2D");
            closeButton.Foreground = Brushes.White;
        };
        closeButton.MouseLeave += (_, _) =>
        {
            closeButton.Background = Brushes.Transparent;
            closeButton.Foreground = Brush("#B4B4B4");
        };

        Grid.SetColumn(closeButton, 1);
        titleBar.Children.Add(closeButton);

        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch
                {
                    // Игнорируем прерывание перетаскивания.
                }
            }
        };

        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);

        // Заголовок памяти
        var header = new StackPanel
        {
            Margin = new Thickness(20, 18, 20, 18)
        };

        header.Children.Add(new TextBlock
        {
            Text = "ДОЛГОВРЕМЕННАЯ ПАМЯТЬ",
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentBrush
        });

        header.Children.Add(new TextBlock
        {
            Text = "Сведения, которые R.A.Y. сможет учитывать в разных диалогах.",
            FontSize = 12,
            Foreground = MutedBrush,
            Margin = new Thickness(0, 6, 0, 0)
        });

        Grid.SetRow(header, 1);
        root.Children.Add(header);

        // Центральная область
        var center = new Grid
        {
            ClipToBounds = true,
            Margin = new Thickness(20, 0, 20, 0)
        };

        center.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        center.RowDefinitions.Add(
            new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        center.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        // Панель переключения категорий
        _categoryFilterPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8)
        };
        RefreshCategoryFilterButtons();
        Grid.SetRow(_categoryFilterPanel, 0);
        center.Children.Add(_categoryFilterPanel);

        // Список записей памяти
        _memoryList = new ListBox
        {
            Background = Brushes.Transparent,
            Foreground = TextBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 15),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemContainerStyle = CreateMemoryItemStyle()
        };

        ScrollViewer.SetCanContentScroll(_memoryList, true);

        ScrollViewer.SetVerticalScrollBarVisibility(
            _memoryList,
            ScrollBarVisibility.Auto);

        ScrollViewer.SetHorizontalScrollBarVisibility(
            _memoryList,
            ScrollBarVisibility.Disabled);

        _memoryList.ItemTemplate = CreateMemoryTemplate();

        // Список находится под панелью категорий.
        Grid.SetRow(_memoryList, 1);
        center.Children.Add(_memoryList);

        // Редактор
        var editor = new Border
        {
            Background = Brush("#111111"),
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16)
        };

        var editorPanel = new StackPanel();

        editorPanel.Children.Add(new TextBlock
        {
            Text = "НОВАЯ ЗАПИСЬ",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = MutedBrush,
            Margin = new Thickness(0, 0, 0, 12)
        });

        // Категории
        _categoryBox = new ComboBox
        {
            ItemsSource = new[]
            {
                new MemoryCategory("General", "Общее", "Общие сведения и контекст, который не относится к другим разделам."),
                new MemoryCategory("Preferences", "Предпочтения", "Стиль общения, привычки и предпочтения в работе с R.A.Y."),
                new MemoryCategory("Projects", "Проекты", "Разрабатываемые проекты, цели, решения и текущий прогресс."),
                new MemoryCategory("Work", "Работа", "Профессиональная деятельность, рабочие задачи и навыки."),
                new MemoryCategory("Technology", "Технологии", "Устройства, программы, технические настройки и инструменты."),
                new MemoryCategory("Other", "Другое", "Полезные сведения, которые не подходят к остальным категориям.")
            },
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 12),
            Background = InputBrush,
            Foreground = TextBrush,
            BorderBrush = Brush("#383838"),
            BorderThickness = new Thickness(1),
            FontSize = 13,
            MinHeight = 38,
            Padding = new Thickness(10, 7, 10, 7)
        };

        var itemStyle = new Style(typeof(ComboBoxItem));

        itemStyle.Setters.Add(
            new Setter(Control.BackgroundProperty, Brush("#202020")));

        itemStyle.Setters.Add(
            new Setter(Control.ForegroundProperty, TextBrush));

        itemStyle.Setters.Add(
            new Setter(Control.PaddingProperty, new Thickness(12, 9, 12, 9)));
        itemStyle.Setters.Add(
            new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

        itemStyle.Setters.Add(
            new Setter(Control.BorderThicknessProperty, new Thickness(0)));

        var hover = new Trigger
        {
            Property = ComboBoxItem.IsHighlightedProperty,
            Value = true
        };

        hover.Setters.Add(
            new Setter(Control.BackgroundProperty, Brush("#353535")));

        itemStyle.Triggers.Add(hover);

        var selected = new Trigger
        {
            Property = ComboBoxItem.IsSelectedProperty,
            Value = true
        };

        selected.Setters.Add(
            new Setter(Control.BackgroundProperty, Brush("#404040")));

        itemStyle.Triggers.Add(selected);

        _categoryBox.ItemContainerStyle = itemStyle;

        // Шаблон ComboBox
        var template = new ControlTemplate(typeof(ComboBox));

        var rootGrid = new FrameworkElementFactory(typeof(Grid));

        var background = new FrameworkElementFactory(typeof(Border));

        background.SetValue(Border.BackgroundProperty, InputBrush);
        background.SetValue(Border.BorderBrushProperty, Brush("#383838"));
        background.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        background.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));

        rootGrid.AppendChild(background);

        var panel = new FrameworkElementFactory(typeof(DockPanel));

        panel.SetValue(DockPanel.LastChildFillProperty, true);

        var arrow = new FrameworkElementFactory(typeof(TextBlock));

        arrow.SetValue(TextBlock.TextProperty, "⌄");
        arrow.SetValue(TextBlock.ForegroundProperty, MutedBrush);
        arrow.SetValue(TextBlock.FontSizeProperty, 17.0);
        arrow.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 12, 2));
        arrow.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(DockPanel.DockProperty, Dock.Right);

        panel.AppendChild(arrow);

        var selectedContent = new FrameworkElementFactory(typeof(ContentPresenter));

        selectedContent.SetBinding(
            ContentPresenter.ContentProperty,
            new Binding("SelectionBoxItem")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
        selectedContent.SetBinding(
            ContentPresenter.ContentTemplateProperty,
            new Binding("SelectionBoxItemTemplate")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });

        selectedContent.SetValue(
            ContentPresenter.MarginProperty,
            new Thickness(10, 0, 5, 0));

        selectedContent.SetValue(
            ContentPresenter.VerticalAlignmentProperty,
            VerticalAlignment.Center);

        selectedContent.SetValue(
            ContentPresenter.HorizontalAlignmentProperty,
            HorizontalAlignment.Left);

        panel.AppendChild(selectedContent);
        rootGrid.AppendChild(panel);

        // Кнопка раскрытия
        var toggle = new FrameworkElementFactory(typeof(ToggleButton));

        toggle.SetBinding(
            ToggleButton.IsCheckedProperty,
            new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent,
                Mode = BindingMode.TwoWay
            });

        toggle.SetValue(Control.BackgroundProperty, Brushes.Transparent);
        toggle.SetValue(Control.BorderThicknessProperty, new Thickness(0));
        toggle.SetValue(Control.FocusableProperty, false);
        toggle.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        toggle.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
        toggle.SetValue(Control.OpacityProperty, 0.01);

        rootGrid.AppendChild(toggle);

        // Выпадающий список
        var popup = new FrameworkElementFactory(typeof(Popup));

        popup.Name = "PART_Popup";

        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.FocusableProperty, false);
        popup.SetBinding(
            FrameworkElement.WidthProperty,
            new Binding("ActualWidth")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });

        popup.SetBinding(
            Popup.IsOpenProperty,
            new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });

        popup.SetBinding(
            Popup.PlacementTargetProperty,
            new Binding
            {
                RelativeSource = RelativeSource.TemplatedParent
            });

        var popupBorder = new FrameworkElementFactory(typeof(Border));

        popupBorder.SetValue(Border.BackgroundProperty, InputBrush);
        popupBorder.SetValue(Border.BorderBrushProperty, Brush("#383838"));
        popupBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        popupBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        popupBorder.SetValue(Border.PaddingProperty, new Thickness(4));

        var scrollViewer = new FrameworkElementFactory(typeof(ScrollViewer));

        scrollViewer.SetValue(
            ScrollViewer.CanContentScrollProperty, true);

        scrollViewer.SetValue(
            ScrollViewer.VerticalScrollBarVisibilityProperty,
            ScrollBarVisibility.Auto);

        var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));

        scrollViewer.AppendChild(itemsPresenter);
        popupBorder.AppendChild(scrollViewer);
        popup.AppendChild(popupBorder);

        rootGrid.AppendChild(popup);

        template.VisualTree = rootGrid;

        _categoryBox.Template = template;
        _categoryBox.ItemTemplate = CreateCategoryTemplate();

        editorPanel.Children.Add(_categoryBox);

        // Текст записи
        _contentBox = new TextBox
        {
            Height = 75,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8),
            Background = InputBrush,
            Foreground = TextBrush,
            CaretBrush = Brushes.White,
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            FontSize = 13,
            ToolTip = "Например: предпочитаю ответы на русском языке."
        };

        editorPanel.Children.Add(_contentBox);

        // Кнопки
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var addButton = CreateButton("Добавить", true);
        addButton.Foreground = Brushes.White;
        addButton.Click += AddMemory_Click;

        var deleteButton = CreateButton("Удалить выбранное", false);
        deleteButton.Foreground = Brush("#E17373");
        deleteButton.Margin = new Thickness(8, 0, 0, 0);
        deleteButton.Click += DeleteMemory_Click;

        buttons.Children.Add(addButton);
        buttons.Children.Add(deleteButton);

        editorPanel.Children.Add(buttons);

        editor.Child = editorPanel;

        // Редактор находится под списком.
        Grid.SetRow(editor, 2);
        center.Children.Add(editor);

        Grid.SetRow(center, 2);
        root.Children.Add(center);

        // Нижняя подпись
        var footer = new TextBlock
        {
            Text = "Память хранится локально на этом компьютере.",
            Foreground = MutedBrush,
            FontSize = 10,
            Margin = new Thickness(20, 12, 20, 16)
        };

        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        Content = new Border
        {
            Background = Brush("#111111"),
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = root
        };

        RefreshMemoryList();
    }

    private static DataTemplate CreateCategoryTemplate()
    {
        var template = new DataTemplate(typeof(MemoryCategory));
        var panel = new FrameworkElementFactory(typeof(StackPanel));

        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(MemoryCategory.DisplayName)));
        title.SetValue(TextBlock.ForegroundProperty, TextBrush);
        title.SetValue(TextBlock.FontSizeProperty, 13.0);
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);

        var description = new FrameworkElementFactory(typeof(TextBlock));
        description.SetBinding(TextBlock.TextProperty, new Binding(nameof(MemoryCategory.Description)));
        description.SetValue(TextBlock.ForegroundProperty, MutedBrush);
        description.SetValue(TextBlock.FontSizeProperty, 10.5);
        description.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        description.SetValue(TextBlock.MarginProperty, new Thickness(0, 3, 0, 0));

        panel.AppendChild(title);
        panel.AppendChild(description);
        template.VisualTree = panel;
        return template;
    }

    private static Style CreateMemoryItemStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));

        var template = new ControlTemplate(typeof(ListBoxItem));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "ItemBorder";
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetValue(Border.PaddingProperty, new Thickness(3));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        border.AppendChild(content);
        template.VisualTree = border;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Brush("#242424"), "ItemBorder"));
        template.Triggers.Add(hover);

        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, Brush("#303030"), "ItemBorder"));
        selected.Setters.Add(new Setter(Border.BorderBrushProperty, Brush("#484848"), "ItemBorder"));
        template.Triggers.Add(selected);

        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }

    private static DataTemplate CreateMemoryTemplate()
    {
        var template = new DataTemplate(typeof(MemoryEntry));

        var card = new FrameworkElementFactory(typeof(Border));

        card.SetValue(Border.BackgroundProperty, PanelBrush);
        card.SetValue(Border.BorderBrushProperty, BorderBrushColor);
        card.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        card.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        card.SetValue(Border.PaddingProperty, new Thickness(9, 7, 9, 7));
        card.SetValue(Border.MarginProperty, new Thickness(0, 0, 0, 8));

        var panel = new FrameworkElementFactory(typeof(StackPanel));

        var category = new FrameworkElementFactory(typeof(TextBlock));

        category.SetBinding(
            TextBlock.TextProperty,
            new Binding("Category")
            {
                Converter = new MemoryCategoryNameConverter()
            });

        category.SetValue(TextBlock.ForegroundProperty, AccentBrush);
        category.SetValue(TextBlock.FontSizeProperty, 10.0);
        category.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);

        var content = new FrameworkElementFactory(typeof(TextBlock));

        content.SetBinding(
            TextBlock.TextProperty,
            new Binding("Content"));

        content.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        content.SetValue(TextBlock.MarginProperty, new Thickness(0, 3, 0, 0));
        content.SetValue(TextBlock.ForegroundProperty, TextBrush);
        content.SetValue(TextBlock.FontSizeProperty, 12.0);

        panel.AppendChild(category);
        panel.AppendChild(content);

        card.AppendChild(panel);

        template.VisualTree = card;

        return template;
    }

    private static Button CreateButton(string text, bool primary)
    {
        return new Button
        {
            Content = text,
            Padding = new Thickness(15, 8, 15, 8),
            Background = primary ? Brush("#292929") : InputBrush,
            Foreground = TextBrush,
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.Medium,
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = CreateMemoryButtonTemplate()
        };
    }

    private static ControlTemplate CreateMemoryButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetBinding(Border.BackgroundProperty, new Binding("Background")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(ContentPresenter.MarginProperty, new Thickness(2));
        border.AppendChild(content);
        template.VisualTree = border;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#353535")));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.BackgroundProperty, Brush("#414141")));
        template.Triggers.Add(pressed);

        return template;
    }

    private sealed record MemoryCategory(string Value, string DisplayName, string Description);

    private sealed class MemoryCategoryNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value?.ToString() ?? string.Empty;
            return key switch
            {
                "General" => "Общее",
                "Preferences" => "Предпочтения",
                "Projects" => "Проекты",
                "Work" => "Работа",
                "Technology" => "Технологии",
                "Other" => "Другое",
                _ => key
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    private sealed class MemoryCategoryDescriptionConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value?.ToString() ?? string.Empty;
            return key switch
            {
                "General" => "Общие сведения и контекст.",
                "Preferences" => "Стиль общения и личные предпочтения.",
                "Projects" => "Проекты, цели, решения и прогресс.",
                "Work" => "Рабочие задачи, деятельность и навыки.",
                "Technology" => "Устройства, программы и технические настройки.",
                "Other" => "Полезные сведения из других областей.",
                _ => string.Empty
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(color)!);

        brush.Freeze();

        return brush;
    }

    private void RefreshCategoryFilterButtons()
    {
        _categoryFilterPanel.Children.Clear();

        var categories = new[]
        {
            (Value: "", Label: "Все"),
            (Value: "General", Label: "Общее"),
            (Value: "Preferences", Label: "Предпочтения"),
            (Value: "Projects", Label: "Проекты"),
            (Value: "Work", Label: "Работа"),
            (Value: "Technology", Label: "Технологии"),
            (Value: "Other", Label: "Другое")
        };

        foreach (var category in categories)
        {
            bool isSelected = _selectedCategoryFilter == category.Value;
            var button = CreateButton(category.Label, isSelected);
            button.Padding = new Thickness(13, 7, 13, 7);
            button.Margin = new Thickness(0, 0, 7, 7);
            button.FontSize = 11;
            button.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Foreground = isSelected ? Brush("#FFFFFF") : MutedBrush;
            button.Background = isSelected ? Brush("#3A3A3A") : InputBrush;
            button.Click += (_, _) =>
            {
                _selectedCategoryFilter = category.Value;
                RefreshCategoryFilterButtons();
                RefreshMemoryList();
            };

            _categoryFilterPanel.Children.Add(button);
        }
    }

    private void RefreshMemoryList()
    {
        _memoryList.ItemsSource = null;

        var memories = _chatService.Memories.AsEnumerable();

        if (!string.IsNullOrEmpty(_selectedCategoryFilter))
        {
            memories = memories.Where(m =>
                string.Equals(m.Category, _selectedCategoryFilter, StringComparison.OrdinalIgnoreCase));
        }

        _memoryList.ItemsSource = memories
            .OrderByDescending(m => m.UpdatedAt)
            .ToList();
    }

    private async void AddMemory_Click(
        object sender,
        RoutedEventArgs e)
    {
        string content = _contentBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(content))
        {
            RayDialog.Info(
              this,
              "Память R.A.Y.",
              "Введите текст записи.");

            return;
        }

        string category = (_categoryBox.SelectedItem as MemoryCategory)?.Value ?? "General";

        await _chatService.AddMemoryAsync(category, content);

        _contentBox.Clear();

        RefreshMemoryList();
    }

    private async void DeleteMemory_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_memoryList.SelectedItem is not MemoryEntry memory)
        {
            RayDialog.Info(
              this,
              "Память R.A.Y.",
              "Сначала выберите запись.");

            return;
        }

        bool confirmed = RayDialog.Confirm(
     this,
     "Удаление памяти",
     $"Удалить выбранную запись?\n\n{memory.Content}",
     "Удалить",
     "Отмена");

        if (!confirmed)
            return;

        await _chatService.DeleteMemoryAsync(memory.Id);

        RefreshMemoryList();
    }
}
