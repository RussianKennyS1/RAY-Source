using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace RAY;

/// <summary>
/// Единая плавная прокрутка для всех ScrollViewer приложения.
/// Колёсико анимируется, а перетаскивание ползунка остаётся прямым и точным.
/// </summary>
internal static class SmoothScrollBehavior
{
    private sealed class AnimationState
    {
        public DispatcherTimer? Timer { get; set; }
        public double StartOffset { get; set; }
        public double TargetOffset { get; set; }
        public DateTime StartedAt { get; set; }
    }

    private static readonly ConditionalWeakTable<ScrollViewer, AnimationState> States = new();
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnScrollViewerLoaded),
            true);

        EventManager.RegisterClassHandler(
            typeof(ScrollViewer),
            UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel),
            true);

        EventManager.RegisterClassHandler(
            typeof(Thumb),
            Thumb.DragStartedEvent,
            new DragStartedEventHandler(OnThumbDragStarted),
            true);
    }

    private static void OnScrollViewerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer)
        {
            // Переводим прокрутку на пиксели, чтобы ползунок и колесо
            // не перескакивали между элементами ItemsControl.
            viewer.CanContentScroll = false;
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
            return;

        // Событие может проходить через несколько вложенных ScrollViewer.
        // Обрабатываем его только в самом внутреннем подходящем контейнере.
        if (!ReferenceEquals(FindScrollableScrollViewer(
                e.OriginalSource as DependencyObject,
                e.Delta), viewer))
            return;

        double lines = SystemParameters.WheelScrollLines;
        double distance = lines < 0
            ? Math.Max(80, viewer.ViewportHeight * 0.85)
            : Math.Max(1, lines) * 42;

        double delta = e.Delta > 0 ? -distance : distance;
        var state = States.GetValue(viewer, _ => new AnimationState());

        double currentTarget = state.Timer?.IsEnabled == true
            ? state.TargetOffset
            : viewer.VerticalOffset;

        state.StartOffset = viewer.VerticalOffset;
        state.TargetOffset = Math.Clamp(
            currentTarget + delta,
            0,
            viewer.ScrollableHeight);
        state.StartedAt = DateTime.UtcNow;

        if (state.Timer is null)
        {
            state.Timer = new DispatcherTimer(
                DispatcherPriority.Render,
                viewer.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };

            state.Timer.Tick += (_, _) => Animate(viewer, state);
        }

        state.Timer.Stop();
        state.Timer.Start();
        e.Handled = true;
    }

    private static void Animate(ScrollViewer viewer, AnimationState state)
    {
        const double durationMs = 190;

        double elapsed = (DateTime.UtcNow - state.StartedAt).TotalMilliseconds;
        double progress = Math.Clamp(elapsed / durationMs, 0, 1);
        double eased = 1 - Math.Pow(1 - progress, 3);

        double offset = state.StartOffset +
                        (state.TargetOffset - state.StartOffset) * eased;

        viewer.ScrollToVerticalOffset(offset);

        if (progress < 1)
            return;

        viewer.ScrollToVerticalOffset(state.TargetOffset);
        state.Timer?.Stop();
    }

    private static void OnThumbDragStarted(object sender, DragStartedEventArgs e)
    {
        var viewer = FindNearestScrollViewer(e.OriginalSource as DependencyObject);
        if (viewer is null || !States.TryGetValue(viewer, out var state))
            return;

        // Не даём анимации колёсика спорить с движением мыши за ползунок.
        state.Timer?.Stop();
    }


    private static ScrollViewer? FindScrollableScrollViewer(
        DependencyObject? element,
        int wheelDelta)
    {
        while (element is not null)
        {
            if (element is ScrollViewer viewer && viewer.ScrollableHeight > 0)
            {
                bool canMove = wheelDelta > 0
                    ? viewer.VerticalOffset > 0.5
                    : viewer.VerticalOffset < viewer.ScrollableHeight - 0.5;

                if (canMove)
                    return viewer;
            }

            if (element is Visual or Visual3D)
                element = VisualTreeHelper.GetParent(element);
            else
                element = LogicalTreeHelper.GetParent(element);
        }

        return null;
    }

    private static ScrollViewer? FindNearestScrollViewer(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ScrollViewer viewer)
                return viewer;

            if (element is Visual or Visual3D)
                element = VisualTreeHelper.GetParent(element);
            else
                element = LogicalTreeHelper.GetParent(element);
        }

        return null;
    }
}
