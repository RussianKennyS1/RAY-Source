
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace RAY;

public static class RayDialog
{
    private static readonly Brush BackgroundBrush = MakeBrush("#090909");
    private static readonly Brush PanelBrush = MakeBrush("#101010");
    private static readonly Brush InputBrush = MakeBrush("#171717");
    private static readonly Brush HoverBrush = MakeBrush("#252525");
    private static readonly Brush PressBrush = MakeBrush("#303030");
    private static readonly Brush BorderBrush = MakeBrush("#303030");
    private static readonly Brush TextBrush = MakeBrush("#F2F2F2");
    private static readonly Brush MutedBrush = MakeBrush("#929292");
    private static readonly Brush PrimaryBrush = MakeBrush("#292929");

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string confirmText = "Подтвердить",
        string cancelText = "Отмена")
    {
        var window = CreateWindow(owner, title, 460, resizable: true);
        var layout = CreateLayout();

        AddTitle(layout, title, window);
        AddMessage(layout, message);

        var buttons = CreateButtonPanel();

        var cancelButton = CreateButton(cancelText, false);
        cancelButton.Margin = new Thickness(0, 0, 8, 0);
        cancelButton.IsCancel = true;
        buttons.Children.Add(cancelButton);

        var confirmButton = CreateButton(confirmText, true);
        confirmButton.IsDefault = true;
        confirmButton.Click += (_, _) =>
        {
            window.DialogResult = true;
        };

        buttons.Children.Add(confirmButton);

        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);

        window.Content = CreateRoot(layout);

        return window.ShowDialog() == true;
    }

    public static void Info(
        Window? owner,
        string title,
        string message)
    {
        ShowMessage(owner, title, message, "Понятно");
    }

    public static void Warning(
        Window? owner,
        string title,
        string message)
    {
        ShowMessage(owner, title, message, "Понятно");
    }

    public static void Error(
        Window? owner,
        string title,
        string message)
    {
        ShowMessage(owner, title, message, "Закрыть");
    }

    public static string? Prompt(
        Window? owner,
        string title,
        string message,
        string initialValue = "",
        string confirmText = "Сохранить",
        string cancelText = "Отмена")
    {
        var window = CreateWindow(owner, title, 460);
        var layout = CreateLayout();

        AddTitle(layout, title, window);

        var content = new StackPanel();

        content.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = MutedBrush,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var input = new TextBox
        {
            Text = initialValue,
            Background = InputBrush,
            Foreground = TextBrush,
            CaretBrush = TextBrush,
            BorderBrush = BorderBrush,
            SelectionBrush = MakeBrush("#555555"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 8),
            FontSize = 13,
            MinHeight = 40,
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null
        };

        input.Resources[typeof(TextBox)] = CreateInputStyle();

        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;

                if (!string.IsNullOrWhiteSpace(input.Text))
                    window.DialogResult = true;
            }
        };

        content.Children.Add(input);

        Grid.SetRow(content, 1);
        layout.Children.Add(content);

        var buttons = CreateButtonPanel();

        var cancelButton = CreateButton(cancelText, false);
        cancelButton.IsCancel = true;
        buttons.Children.Add(cancelButton);

        var confirmButton = CreateButton(confirmText, true);
        confirmButton.IsDefault = true;
        confirmButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                input.Focus();
                return;
            }

            window.DialogResult = true;
        };

        buttons.Children.Add(confirmButton);

        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);

        window.Content = CreateRoot(layout);

        window.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        return window.ShowDialog() == true
            ? input.Text.Trim()
            : null;
    }

    private static void ShowMessage(
        Window? owner,
        string title,
        string message,
        string buttonText)
    {
        var window = CreateWindow(owner, title, 460);
        var layout = CreateLayout();

        AddTitle(layout, title, window);
        AddMessage(layout, message);

        var buttons = CreateButtonPanel();

        var closeButton = CreateButton(buttonText, true);
        closeButton.IsDefault = true;
        closeButton.Click += (_, _) => window.Close();

        buttons.Children.Add(closeButton);

        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);

        window.Content = CreateRoot(layout);

        window.ShowDialog();
    }

    private static Window CreateWindow(
        Window? owner,
        string title,
        double width,
        bool resizable = false)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = resizable ? 230 : 180,
            SizeToContent = resizable ? SizeToContent.Manual : SizeToContent.Height,
            MinWidth = resizable ? 420 : width,
            MinHeight = 180,
            MaxWidth = resizable ? 900 : 560,
            MaxHeight = 720,
            WindowStyle = WindowStyle.None,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Foreground = TextBrush,
            FontFamily = new FontFamily("Segoe UI"),
            WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Owner = owner
        };

        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = resizable ? new Thickness(6) : new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false
        });

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                window.Close();
                e.Handled = true;
            }
        };

        return window;
    }

    private static Grid CreateLayout()
    {
        var layout = new Grid
        {
            Margin = new Thickness(0)
        };

        layout.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        layout.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        layout.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });

        return layout;
    }

    private static void AddTitle(
        Grid layout,
        string title,
        Window window)
    {
        var titleBar = new Grid
        {
            Height = 34,
            Margin = new Thickness(0, 0, 0, 16)
        };

        titleBar.ColumnDefinitions.Add(
            new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });

        titleBar.ColumnDefinitions.Add(
            new ColumnDefinition { Width = GridLength.Auto });

        titleBar.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = TextBrush,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var closeButton = new Button
        {
            Content = "×",
            Width = 32,
            Height = 32,
            Background = Brushes.Transparent,
            Foreground = MutedBrush,
            BorderThickness = new Thickness(0),
            FontSize = 21,
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            Template = CreateCloseButtonTemplate()
        };

        closeButton.Click += (_, _) => window.Close();

        Grid.SetColumn(closeButton, 1);
        titleBar.Children.Add(closeButton);

        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    window.DragMove();
                }
                catch
                {
                }
            }
        };

        Grid.SetRow(titleBar, 0);
        layout.Children.Add(titleBar);
    }

    private static void AddMessage(
        Grid layout,
        string message)
    {
        var messageText = new TextBlock
        {
            Text = message,
            Foreground = MutedBrush,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 24),
            MaxWidth = 410
        };

        Grid.SetRow(messageText, 1);
        layout.Children.Add(messageText);
    }

    private static StackPanel CreateButtonPanel()
    {
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
    }

    private static Border CreateRoot(Grid layout)
    {
        return new Border
        {
            Background = BackgroundBrush,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20),
            Margin = new Thickness(1),
            ClipToBounds = true,
            Child = layout
        };
    }

    private static Button CreateButton(
        string text,
        bool primary)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 90,
            Height = 36,
            Padding = new Thickness(14, 0, 14, 0),
            Background = primary ? PrimaryBrush : PanelBrush,
            Foreground = TextBrush,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand,
            FocusVisualStyle = null,
            Template = CreateButtonTemplate(primary)
        };

        return button;
    }

    private static ControlTemplate CreateButtonTemplate(bool primary)
    {
        var template = new ControlTemplate(typeof(Button));

        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty,
            new System.Windows.Data.Binding("Background")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
        border.SetBinding(Border.BorderBrushProperty,
            new System.Windows.Data.Binding("BorderBrush")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(ContentPresenter.MarginProperty, new Thickness(2));

        border.AppendChild(content);
        template.VisualTree = border;

        var hover = new Trigger
        {
            Property = UIElement.IsMouseOverProperty,
            Value = true
        };

        hover.Setters.Add(new Setter(
            Control.BackgroundProperty,
            primary ? MakeBrush("#353535") : HoverBrush));

        template.Triggers.Add(hover);

        var pressed = new Trigger
        {
            Property = ButtonBase.IsPressedProperty,
            Value = true
        };

        pressed.Setters.Add(new Setter(
            Control.BackgroundProperty,
            primary ? MakeBrush("#414141") : PressBrush));

        template.Triggers.Add(pressed);

        var disabled = new Trigger
        {
            Property = UIElement.IsEnabledProperty,
            Value = false
        };

        disabled.Setters.Add(new Setter(
            UIElement.OpacityProperty,
            0.45));

        template.Triggers.Add(disabled);

        return template;
    }

    private static ControlTemplate CreateCloseButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));

        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);

        border.AppendChild(content);
        template.VisualTree = border;

        var hover = new Trigger
        {
            Property = UIElement.IsMouseOverProperty,
            Value = true
        };

        hover.Setters.Add(new Setter(
            Border.BackgroundProperty,
            HoverBrush));

        hover.Setters.Add(new Setter(
            Control.ForegroundProperty,
            TextBrush));

        template.Triggers.Add(hover);

        return template;
    }

    private static Style CreateInputStyle()
    {
        var style = new Style(typeof(TextBox));

        style.Setters.Add(new Setter(
            Control.BackgroundProperty,
            InputBrush));

        style.Setters.Add(new Setter(
            Control.ForegroundProperty,
            TextBrush));

        style.Setters.Add(new Setter(
            Control.BorderBrushProperty,
            BorderBrush));

        style.Setters.Add(new Setter(
            Control.BorderThicknessProperty,
            new Thickness(1)));

        var template = new ControlTemplate(typeof(TextBox));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness")
        {
            RelativeSource = RelativeSource.TemplatedParent
        });

        var contentHost = new FrameworkElementFactory(typeof(ScrollViewer));
        contentHost.Name = "PART_ContentHost";
        border.AppendChild(contentHost);
        template.VisualTree = border;

        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        return style;
    }

    private static SolidColorBrush MakeBrush(string color)
    {
        var brush = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(color)!);

        brush.Freeze();

        return brush;
    }
}
