// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Gueder798.Inking;
using Gueder798.Inking.Erasing;
using Gueder798.Inking.Interactives;
using Gueder798.Inking.Primitive;
using Microsoft.Extensions.Logging;
using OpenVisor.Controls;
using OpenVisor.ViewModels;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenVisor.Contracts.Messages;
using OpenVisor.Contracts;

namespace OpenVisor.Views;

/// <summary>
/// 主窗口：承载相机预览、截图列表、图像缩放/平移、墨迹批注，以及设置与关于弹窗。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>截图列表指针按下时命中的项，用于识别“点击已选中项以取消选择”。</summary>
    private CaptureItem? _pointerDownItem;
    /// <summary>截图列表按下瞬间已选中的项，与 <see cref="_pointerDownItem"/> 比较以判断是否为同一项。</summary>
    private CaptureItem? _pointerDownSelected;

    /// <summary>按截图 Id 缓存的墨迹画布，避免切换图层时重复创建、丢失笔迹。</summary>
    private readonly Dictionary<Guid, InkCanvas> _inkCanvasCache = [];
    /// <summary>当前挂载到 InkContainer 上的活跃墨迹画布。</summary>
    private InkCanvas? _activeInkCanvas;
    /// <summary>当前工具模式：移动、批注或橡皮擦。</summary>
    private ToolMode _currentToolMode = ToolMode.Move;

    /// <summary>
    /// 手动落笔输入状态。InkContainer 作为全窗口命中层接管输入，
    /// 再把屏幕坐标映射到画布局部坐标，因此不再依赖 InkCanvas 自身的命中区域。
    /// </summary>
    private sealed class ManualInkInput
    {
        /// <summary>该指针最近一次采样的触点（用于压感/接触尺寸兜底）。</summary>
        public InkStylusPoint LastPoint { get; set; }

        /// <summary>该指针当前是否处于书写（而非擦除）状态。</summary>
        public bool IsWriting { get; set; }
    }

    /// <summary>当前正在进行的手动落笔输入，按指针 Id 索引。</summary>
    private readonly Dictionary<int, ManualInkInput> _manualInkInputs = [];

    // ===== 三个状态变量（核心） =====
    /// <summary>当前视图缩放倍率。</summary>
    private double _scale = 1.0;
    /// <summary>当前视图在 X 轴上的平移量（屏幕像素）。</summary>
    private double _offsetX = 0;
    /// <summary>当前视图在 Y 轴上的平移量（屏幕像素）。</summary>
    private double _offsetY = 0;

    /// <summary>允许的最小缩放倍率。</summary>
    private const double MinScale = 0.1;
    /// <summary>允许的最大缩放倍率。</summary>
    private const double MaxScale = 10.0;

    // ===== 手动触摸处理（替代 PinchGestureRecognizer） =====
    /// <summary>当前处于按下状态的指针 Id 到其位置的映射，用于多点触摸处理。</summary>
    private readonly Dictionary<int, Point> _activePointers = [];
    /// <summary>双指捏合开始瞬间的两指间距。</summary>
    private double _pinchStartDistance;
    /// <summary>双指捏合开始瞬间的缩放倍率。</summary>
    private double _pinchStartScale;
    /// <summary>是否正在双指捏合（缩放或整体平移）。</summary>
    private bool _isPinching;
    /// <summary>是否正在单指拖动（Move 模式下）。</summary>
    private bool _isDragging;
    /// <summary>拖动起始点，用于计算每一帧的位移增量。</summary>
    private Point _dragStartPoint;
    // ===== 笔迹设置（保留） =====
    /// <summary>当前画笔颜色，默认为红色。</summary>
    private SKColor _currentInkColor = new(0xFF, 0x00, 0x00);
    /// <summary>当前画笔粗细（屏幕像素）。</summary>
    private float _currentInkThickness = 4.0f;


    // ===== Transform（C# 构造，绕过 XAML 命名坑） =====
    /// <summary>预览图像的缩放变换，由代码创建以规避 XAML 命名问题。</summary>
    private ScaleTransform _previewScale = null!;
    /// <summary>预览图像的平移变换。</summary>
    private TranslateTransform _previewTranslate = null!;
    /// <summary>墨迹画布的缩放变换。</summary>
    private ScaleTransform _inkScale = null!;
    /// <summary>墨迹画布的平移变换。</summary>
    private TranslateTransform _inkTranslate = null!;
    /// <summary>只挂在活跃 InkCanvas 上的变换组，InkContainer 本身不再被变换。</summary>
    private TransformGroup _inkTransformGroup = null!;

    // ★ 避免重复订阅旧 VM

    /// <summary>双指捏合开始时的两指中心点。</summary>
    private Point _pinchStartCenter;
    /// <summary>双指捏合开始时的 X 轴偏移量。</summary>
    private double _pinchStartOffsetX;
    /// <summary>双指捏合开始时的 Y 轴偏移量。</summary>
    private double _pinchStartOffsetY;

    /// <summary>橡皮擦的屏幕像素宽度。</summary>
    private double _eraserWidth = 48;
    /// <summary>橡皮擦的屏幕像素高度。</summary>
    private double _eraserHeight = 72;

    // 每张图（含 Guid.Empty 预览层）独立的视图状态
    /// <summary>每个图层（含 Guid.Empty 预览层）独立的视图状态：缩放与偏移。</summary>
    private readonly Dictionary<Guid, (double Scale, double OffsetX, double OffsetY)> _viewStates = [];
    /// <summary>当前活跃视图状态所属的图层 Id。</summary>
    private Guid _currentViewKey = Guid.Empty;   // 当前活状态归属哪个 key

    /// <summary>当前已订阅 PropertyChanged 的 ViewModel，切换 DataContext 时用于退订旧实例。</summary>
    private MainViewModel? _subscribedViewModel;


    /// <summary>日志记录器。</summary>
    private readonly ILogger<MainWindow> _logger;

    /// <summary>
    /// 无参构造函数：供 Avalonia XAML 运行时加载器与设计器预览使用（满足 AVLN3001）。
    /// 运行时主窗口实际由依赖注入调用下方的带参构造函数创建，这里不做业务初始化。
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        _logger = NullLogger<MainWindow>.Instance;
    }

    /// <summary>
    /// 初始化主窗口：构建预览与墨迹的渲染变换、挂载各类指针/窗口事件，并注册“未找到摄像头”消息。
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public MainWindow(MainViewModel viewModel, ILogger<MainWindow> logger)
    {
        InitializeComponent();
        DataContext = viewModel;

        _logger = logger;

        // ===== 构造 RenderTransform（墨迹变换只挂到画布，不挂到输入容器） =====
        _previewScale = new ScaleTransform();
        _previewTranslate = new TranslateTransform();
        BackgroundImage.RenderTransform = new TransformGroup
        {
            Children = { _previewScale, _previewTranslate }
        };

        _inkScale = new ScaleTransform();
        _inkTranslate = new TranslateTransform();
        // ★ 关键：变换只作用于 InkCanvas 的视觉输出，InkContainer 保持全窗口命中区域。
        _inkTransformGroup = new TransformGroup
        {
            Children = { _inkScale, _inkTranslate }
        };
        InkContainer.ClipToBounds = false;

        CaptureList.AddHandler(PointerPressedEvent, OnCaptureListPointerPressed, RoutingStrategies.Tunnel);
        CaptureList.AddHandler(PointerReleasedEvent, OnCaptureListPointerReleased, RoutingStrategies.Tunnel);

        // 手动触摸：同时挂到 Root（Move 模式）和 InkContainer（Annotate 模式）
        foreach (var el in new Control[] { BackgroundImageRoot, InkContainer })
        {
            // ★ 先关颜色弹窗（不吞事件），必须在落笔 handler 之前注册；
            // handledEventsToo=true 保证即使事件被标记 Handled 也会执行
            el.AddHandler(PointerPressedEvent, OnCanvasPointerDownDismissPopup, RoutingStrategies.Tunnel, handledEventsToo: true);
            el.AddHandler(PointerPressedEvent, OnTouchPointerPressed, RoutingStrategies.Tunnel);
            el.AddHandler(PointerMovedEvent, OnTouchPointerMoved, RoutingStrategies.Tunnel);
            el.AddHandler(PointerReleasedEvent, OnTouchPointerReleased, RoutingStrategies.Tunnel);
            el.AddHandler(PointerCaptureLostEvent, OnTouchPointerCaptureLost, RoutingStrategies.Tunnel);

            // ★ 关键：屏蔽触摸/长按导致的右键上下文菜单
            el.AddHandler(ContextRequestedEvent,
                (s, e) => e.Handled = true,
                RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
        }

        BackgroundImageRoot.PointerWheelChanged += OnPointerWheelChanged;

        Loaded += OnWindowLoaded;
        Closed += OnWindowClosedCancelClearInk;
        Closed += OnWindowClosed;

        BackgroundImage.AddHandler(InputElement.RightTappedEvent, (s, e) =>
        {
            e.Handled = true; // 彻底阻止右键/长按菜单
        }, RoutingStrategies.Tunnel);

        DataContextChanged += OnDataContextChanged;

        BackgroundImage.RenderTransformOrigin = RelativePoint.TopLeft;

        WeakReferenceMessenger.Default.Register<MainWindow, NoCameraFoundMessage>(
            this, async (recipient, message) =>
            {
                try
                {
                    await recipient.ShowNoCameraDialogAsync(message.Reason);
                    _logger.LogDebug("收到 NoCameraFoundMessage：{Reason}", message.Reason);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "处理 NoCameraFoundMessage 时抛出异常");
                }
            });

        WeakReferenceMessenger.Default.Register<MainWindow, ShowAboutMessage>(
            this, (recipient, message) =>
            {
                message.Reply(recipient.ShowAboutDialogAsync());
            });

        WeakReferenceMessenger.Default.Register<MainWindow, ShowLibrariesMessage>(
            this, (recipient, message) =>
            {
                _ = recipient.ShowLibrariesDialogAsync();
            });

        // ★ DataContext 在构造函数开头就已赋值，但那次变更发生时下面这行订阅还没执行，
        //   通知会永久丢失，导致 PropertyChanged 从未订阅、画布从未初始化、模式切换失效。
        //   所有字段就绪后在此显式同步一次；后续 DataContext 变化仍由事件处理器负责。
        SyncDataContext();
    }

    /// <summary>窗口依赖属性发生变化时触发；当窗口回到 Normal 状态时强制恢复为全屏。</summary>
    /// <param name="change">发生变化的属性及其新旧值。</param>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
        {
            var newState = change.GetNewValue<WindowState>();
            if (newState == WindowState.Normal)
            {
                WindowState = WindowState.FullScreen;
            }
        }
    }

    /// <summary>DataContext 变化时退订旧 ViewModel、订阅新 ViewModel，并同步工具模式与当前画布。</summary>
    private void OnDataContextChanged(object? sender, EventArgs e) => SyncDataContext();

    /// <summary>退订旧 ViewModel、订阅新 ViewModel，并同步工具模式与当前画布。</summary>
    private void SyncDataContext()
    {
        // ★ 先取消旧 VM 的订阅（幂等：重复调用不会重复挂载处理器）
        _subscribedViewModel?.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = null;

        if (DataContext is MainViewModel mainVm)
        {
            _subscribedViewModel = mainVm;
            mainVm.PropertyChanged += OnViewModelPropertyChanged;

            _currentToolMode = mainVm.ToolMode;
            SwitchInkCanvas(mainVm.SelectedCapture?.Id ?? Guid.Empty);
        }
    }

    /// <summary>响应 ViewModel 的属性变化，处理工具模式切换与选中截图切换。</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;

        if (e.PropertyName == nameof(MainViewModel.ToolMode))
        {
            _currentToolMode = vm.ToolMode;
            ApplyToolMode();
            _logger.LogDebug("工具模式切换为 {ToolMode}", _currentToolMode);
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedCapture))
        {
            SwitchInkCanvas(vm.SelectedCapture?.Id ?? Guid.Empty);
        }
    }

    /// <summary>切换墨迹画布：先快照旧图层视图状态，再取出或新建目标画布并恢复其视图状态。</summary>
    /// <param name="targetId">目标截图 Id；Guid.Empty 表示未选中截图时的预览层。</param>
    private void SwitchInkCanvas(Guid targetId)
    {
        // ★ 切换图层前先收尾当前笔迹，避免半截笔迹挂到新画布上
        CancelManualInkInputs();

        // ★ 1. 先保存当前图层的视图状态（离开时快照）
        _viewStates[_currentViewKey] = (_scale, _offsetX, _offsetY);

        // 2. 切画布（原逻辑不变）
        if (_activeInkCanvas != null)
        {
            InkContainer.Children.Remove(_activeInkCanvas);
            _activeInkCanvas.RenderTransform = null;
        }

        if (!_inkCanvasCache.TryGetValue(targetId, out var canvas))
        {
            canvas = new InkCanvas
            {
                Width = 4000,
                Height = 4000,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
            };
            if (canvas.AvaloniaSkiaInkCanvas?.Settings is { } initSettings)
            {
                initSettings.EnableStylusSizeAsEraserSize = false;   // 关触控笔覆盖
                initSettings.LockMinEraserSize = false;   // 关 Min 夹紧
                initSettings.MaxEraserSize = new Size(double.MaxValue, double.MaxValue); // 放开 Max
                initSettings.EraserViewCreator = new DelegateEraserViewCreator(() => new EraserView());
            }
            _inkCanvasCache[targetId] = canvas;
        }

        // ★ 变换只挂在画布上；输入统一由全窗口的 InkContainer 接管，画布本身不参与命中测试。
        canvas.RenderTransformOrigin = RelativePoint.TopLeft;
        canvas.RenderTransform = _inkTransformGroup;
        canvas.IsHitTestVisible = false;

        InkContainer.Children.Add(canvas);
        _activeInkCanvas = canvas;
        _currentViewKey = targetId;

        // ★ 3. 恢复目标图层的视图状态（首次进入 → 默认 1×/居中）
        if (_viewStates.TryGetValue(targetId, out var state))
        {
            _scale = state.Scale;
            _offsetX = state.OffsetX;
            _offsetY = state.OffsetY;
        }
        else
        {
            _scale = 1.0;
            _offsetX = 0;
            _offsetY = 0;
        }

        ApplyToolMode();
        ApplyInkSettings();
        ApplyBoothPreviewTransform();
        SyncInkTransform();
    }

    /// <summary>把当前画笔颜色、按缩放换算后的粗细及橡皮擦尺寸应用到活跃画布。</summary>
    private void ApplyInkSettings()
    {
        if (_activeInkCanvas?.AvaloniaSkiaInkCanvas?.Settings is { } settings)
        {
            settings.InkColor = _currentInkColor;
            settings.InkThickness = _currentInkThickness / (float)_scale;
            settings.EraserSize = new Size(
            _eraserWidth / _scale,
            _eraserHeight / _scale);
        }
    }

    /// <summary>根据当前工具模式配置画布与容器的命中测试及编辑模式，并清理模式切换残留状态。</summary>
    private void ApplyToolMode()
    {
        if (_activeInkCanvas == null) return;

        // 切模式时清理未完成的笔迹，避免 Style 切换后留下悬空输入。
        CancelManualInkInputs();

        // ★ InkCanvas 永不参与命中测试；InkContainer 作为全窗口输入层接收落笔。
        _activeInkCanvas.IsHitTestVisible = false;

        switch (_currentToolMode)
        {
            case ToolMode.Move:
                _activeInkCanvas.EditingMode = InkCanvasEditingMode.None;
                InkContainer.IsHitTestVisible = false;
                break;
            case ToolMode.Annotate:
                _activeInkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                InkContainer.IsHitTestVisible = true;
                break;
            case ToolMode.Eraser:
                _activeInkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
                InkContainer.IsHitTestVisible = true;
                SyncInkTransform();
                break;
        }

        // 切模式时清理残留
        if (!_isPinching)
        {
            _activePointers.Clear();       // ★ 防止 Move→Annotate 切时字典有旧记录
            _isDragging = false;
        }
    }

    // ================= 统一缩放入口 =================

    /// <summary>以指定锚点为中心缩放到目标倍率，保持锚点在屏幕上的位置不变。</summary>
    /// <param name="targetScale">目标缩放倍率，会被限制在 MinScale 与 MaxScale 之间。</param>
    /// <param name="origin">缩放锚点（BackgroundImageRoot 坐标系）。</param>
    private void ApplyZoom(double targetScale, Point origin)
    {
        targetScale = Math.Clamp(targetScale, MinScale, MaxScale);
        if (Math.Abs(targetScale - _scale) < 1e-6) return;

        double ratio = targetScale / _scale;

        // 锚点不动公式
        _offsetX = origin.X - (origin.X - _offsetX) * ratio;
        _offsetY = origin.Y - (origin.Y - _offsetY) * ratio;

        _scale = targetScale;

        ApplyBoothPreviewTransform();
        SyncInkTransform();
    }

    /// <summary>把当前缩放与偏移同步到预览图像的 RenderTransform。</summary>
    private void ApplyBoothPreviewTransform()
    {
        _previewScale.ScaleX = _scale;
        _previewScale.ScaleY = _scale;
        _previewTranslate.X = _offsetX;
        _previewTranslate.Y = _offsetY;
    }

    /// <summary>把当前缩放与偏移同步到墨迹画布，并按缩放更新笔迹粗细与橡皮擦尺寸。</summary>
    private void SyncInkTransform()
    {
        _inkScale.ScaleX = _scale;
        _inkScale.ScaleY = _scale;
        _inkTranslate.X = _offsetX;
        _inkTranslate.Y = _offsetY;

        if (_activeInkCanvas?.AvaloniaSkiaInkCanvas?.Settings is { } settings)
            settings.InkThickness = _currentInkThickness / (float)_scale;

        SyncEraserSize();
    }

    /// <summary>
    /// 把橡皮擦"屏幕像素"尺寸换算为画布局部坐标系下的逻辑尺寸并应用。
    /// InkCanvas 施加了 ScaleTransform(_scale)，因此 逻辑尺寸 = 屏幕尺寸 / _scale，
    /// 屏幕上显示的大小就与缩放倍数无关，恒为 _eraserWidth × _eraserHeight。
    /// </summary>
    private void SyncEraserSize()
    {
        if (_activeInkCanvas is null) return;

        // (1) InkCanvas 自身的橡皮擦半径/粗细（若 Gueder798.Inking 版本暴露了相关设置）
        if (_activeInkCanvas.AvaloniaSkiaInkCanvas?.Settings is { } settings)
        {
            settings.EraserSize = new Size(
            _eraserWidth / _scale,
            _eraserHeight / _scale);
        }
    }

    // ================= 手动落笔输入路由 =================

    /// <summary>把 InkContainer（全窗口输入层）坐标换算为画布局部坐标。</summary>
    private Point ToInkCanvasPoint(Point containerPoint)
        => new((containerPoint.X - _offsetX) / _scale, (containerPoint.Y - _offsetY) / _scale);

    /// <summary>把 Avalonia 指针点转为墨迹库使用的触点，并复用上一点的压感/接触尺寸作为兜底。</summary>
    private InkStylusPoint ToInkStylusPoint(PointerPoint pointerPoint, InkStylusPoint? lastPoint)
    {
        var pressure = pointerPoint.Properties.Pressure;
        if (lastPoint is { } last && (pressure == 0 || Math.Abs(pressure - InkStylusPoint.DefaultPressure) < 0.00001))
            pressure = last.Pressure;

        var contactRect = pointerPoint.Properties.ContactRect;
        var width = contactRect.Width;
        var height = contactRect.Height;
        if (lastPoint is { } lastSize)
        {
            if (width == 0 && lastSize.Width is { } lastWidth) width = lastWidth;
            if (height == 0 && lastSize.Height is { } lastHeight) height = lastHeight;
        }

        var local = ToInkCanvasPoint(pointerPoint.Position);
        return new InkStylusPoint(local.X, local.Y, pressure)
        {
            Width = width != 0 ? width : null,
            Height = height != 0 ? height : null,
        };
    }

    /// <summary>开始一笔手动落笔：批注进入 Writing 流程，橡皮进入 Eraser 流程。</summary>
    private void StartManualInkInput(int pointerId, ulong timestamp, PointerPoint pointerPoint)
    {
        if (_activeInkCanvas is null) return;

        var point = ToInkStylusPoint(pointerPoint, null);
        var input = new ManualInkInput { LastPoint = point };
        var args = new InkingModeInputArgs(pointerId, point, timestamp);

        if (_currentToolMode == ToolMode.Annotate)
        {
            if (_manualInkInputs.Count == 0)
                _activeInkCanvas.AvaloniaSkiaInkCanvas.WritingStart();
            input.IsWriting = true;
            _activeInkCanvas.AvaloniaSkiaInkCanvas.WritingDown(in args);
        }
        else if (_currentToolMode == ToolMode.Eraser)
        {
            _activeInkCanvas.AvaloniaSkiaInkCanvas.EraserMode.EraserDown(in args);
        }

        _manualInkInputs[pointerId] = input;
    }

    /// <summary>继续一笔手动落笔，把全窗口坐标转换后的点送给墨迹库。</summary>
    private void MoveManualInkInput(int pointerId, ulong timestamp, PointerPoint pointerPoint)
    {
        if (_isPinching || _activeInkCanvas is null) return;
        if (!_manualInkInputs.TryGetValue(pointerId, out var input)) return;

        var point = ToInkStylusPoint(pointerPoint, input.LastPoint);
        input.LastPoint = point;
        var args = new InkingModeInputArgs(pointerId, point, timestamp);

        if (input.IsWriting)
            _activeInkCanvas.AvaloniaSkiaInkCanvas.WritingMove(in args);
        else
            _activeInkCanvas.AvaloniaSkiaInkCanvas.EraserMode.EraserMove(in args);
    }

    /// <summary>结束一笔手动落笔；<paramref name="pointerPoint"/> 为空时以最后一个点收尾。</summary>
    private void FinishManualInkInput(int pointerId, ulong timestamp, PointerPoint? pointerPoint)
    {
        if (_activeInkCanvas is null) return;
        if (!_manualInkInputs.Remove(pointerId, out var input)) return;

        var point = pointerPoint is { } currentPoint
            ? ToInkStylusPoint(currentPoint, input.LastPoint)
            : input.LastPoint;
        var args = new InkingModeInputArgs(pointerId, point, timestamp);

        if (input.IsWriting)
        {
            _activeInkCanvas.AvaloniaSkiaInkCanvas.WritingUp(in args);
            if (_manualInkInputs.Count == 0)
                _activeInkCanvas.AvaloniaSkiaInkCanvas.WritingCompleted();
        }
        else
        {
            _activeInkCanvas.AvaloniaSkiaInkCanvas.EraserMode.EraserUp(in args);
        }
    }

    /// <summary>取消所有未完成的手动落笔（切模式、切图层、双指捏合时调用）。</summary>
    private void CancelManualInkInputs()
    {
        foreach (var pointerId in _manualInkInputs.Keys.ToArray())
            FinishManualInkInput(pointerId, 0, null);
    }

    // ================= 手动触摸处理 =================

    /// <summary>指针按下：单指记录拖拽起点或启动手动落笔，双指则初始化捏合缩放/平移。</summary>
    private void OnTouchPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_currentToolMode != ToolMode.Move && _currentToolMode != ToolMode.Annotate && _currentToolMode != ToolMode.Eraser) return;

        // ★ 落笔/落擦即关颜色与橡皮擦弹窗。点面板内部走 PopupRoot，不会进入本方法，不受影响。
        // 这是最可靠的关闭点：能写出墨迹/擦除就说明本方法已执行。
        CloseColorPopupIfOpen();
        CloseEraserPopupIfOpen();

        var pos = e.GetPosition(BackgroundImageRoot);
        _activePointers[e.Pointer.Id] = pos;

        if (_activePointers.Count == 1)
        {
            if (_currentToolMode == ToolMode.Move)
            {
                _isDragging = true;
                _dragStartPoint = pos;
                e.Pointer.Capture(BackgroundImageRoot);
                e.Handled = true;          // ★ 只有 Move 单指才拦截
            }
            else
            {
                // ★ Annotate/Eraser：由全窗口输入层接管，图片外也能落笔。
                StartManualInkInput(e.Pointer.Id, e.Timestamp, e.GetCurrentPoint(InkContainer));
                e.Pointer.Capture(InkContainer);
                e.Handled = true;          // 阻止事件继续进入 InkCanvas，避免重复落笔
            }
        }
        else if (_activePointers.Count == 2)
        {
            _isDragging = false;
            _isPinching = true;

            // ★ 双指缩放开始时收掉第一指已经写下的半截笔迹
            CancelManualInkInputs();

            var pts = _activePointers.Values.ToArray();
            double dx = pts[0].X - pts[1].X;
            double dy = pts[0].Y - pts[1].Y;
            _pinchStartDistance = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1);
            _pinchStartScale = _scale;

            // ★ 记录起始中心与起始 offset，用于"双指整体平移 + 缩放"
            _pinchStartCenter = new Point((pts[0].X + pts[1].X) / 2,
                                          (pts[0].Y + pts[1].Y) / 2);
            _pinchStartOffsetX = _offsetX;
            _pinchStartOffsetY = _offsetY;

            e.Handled = true;              // ★ 双指时拦截第二指，避免污染笔迹
        }
    }

    /// <summary>指针移动：双指时同步缩放与平移，单指 Move 模式拖动视图，Annotate/Eraser 模式继续笔迹。</summary>
    private void OnTouchPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_activePointers.ContainsKey(e.Pointer.Id)) return;

        var pos = e.GetPosition(BackgroundImageRoot);
        _activePointers[e.Pointer.Id] = pos;

        if (_activePointers.Count >= 2)
        {
            var pts = _activePointers.Values.ToArray();
            double dx = pts[0].X - pts[1].X;
            double dy = pts[0].Y - pts[1].Y;
            double dist = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1);

            double targetScale = Math.Clamp(
                _pinchStartScale * (dist / _pinchStartDistance),
                MinScale, MaxScale);

            var center = new Point((pts[0].X + pts[1].X) / 2,
                                   (pts[0].Y + pts[1].Y) / 2);

            // ★ 用起始状态推算，双指平移与缩放同时生效
            double ratio = targetScale / _pinchStartScale;
            _offsetX = center.X - (_pinchStartCenter.X - _pinchStartOffsetX) * ratio;
            _offsetY = center.Y - (_pinchStartCenter.Y - _pinchStartOffsetY) * ratio;
            _scale = targetScale;

            ApplyBoothPreviewTransform();
            SyncInkTransform();
            e.Handled = true;
        }
        else if (_isDragging && _currentToolMode == ToolMode.Move)
        {
            var delta = pos - _dragStartPoint;
            _dragStartPoint = pos;
            _offsetX += delta.X;
            _offsetY += delta.Y;

            ApplyBoothPreviewTransform();
            SyncInkTransform();
            e.Handled = true;
        }
        else if (_manualInkInputs.ContainsKey(e.Pointer.Id))
        {
            // ★ 单指批注/擦除：坐标已在 ToInkStylusPoint 中按当前缩放/偏移映射。
            MoveManualInkInput(e.Pointer.Id, e.Timestamp, e.GetCurrentPoint(InkContainer));
            e.Handled = true;
        }
    }

    /// <summary>指针抬起：结束捏合或当前笔迹，并在剩余单指时继续拖拽。</summary>
    private void OnTouchPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        bool wasPinching = _isPinching;
        _activePointers.Remove(e.Pointer.Id);

        // ★ 非捏合时先收尾当前笔迹（批注成笔 / 擦除生效）
        if (!wasPinching && _manualInkInputs.ContainsKey(e.Pointer.Id))
        {
            FinishManualInkInput(e.Pointer.Id, e.Timestamp, e.GetCurrentPoint(InkContainer));
            e.Handled = true;
        }

        if (wasPinching && _activePointers.Count < 2)
        {
            _isPinching = false;

            // 双指抬一指 → 剩余一指继续拖拽
            if (_activePointers.Count == 1 && _currentToolMode == ToolMode.Move)
            {
                _isDragging = true;
                _dragStartPoint = _activePointers.Values.First();
            }
        }

        if (_activePointers.Count == 0)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
        }
    }

    /// <summary>指针捕获丢失时清理活动指针、捏合/拖拽状态，并收尾未完成的笔迹。</summary>
    private void OnTouchPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _activePointers.Remove(e.Pointer.Id);
        if (_activePointers.Count < 2) _isPinching = false;
        if (_activePointers.Count == 0) _isDragging = false;

        FinishManualInkInput(e.Pointer.Id, 0, null);
    }

    /// <summary>截图列表指针按下时，记录命中项及当时已选中的项。</summary>
    private void OnCaptureListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>();
        _pointerDownItem = item?.DataContext as CaptureItem;
        _pointerDownSelected = CaptureList.SelectedItem as CaptureItem;
    }

    /// <summary>截图列表指针抬起时，若按下与松开针对同一已选中项，则交由 ListBox 完成取消选择。</summary>
    private void OnCaptureListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var downItem = _pointerDownItem;
        var downSelected = _pointerDownSelected;
        _pointerDownItem = null;
        _pointerDownSelected = null;

        if (downItem is null || !ReferenceEquals(downItem, downSelected))
            return;

        // Tunnel 阶段先别动，等 ListBox 内部选择逻辑跑完再清空
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(CaptureList.SelectedItem, downItem))
                CaptureList.SelectedItem = null;
        }, DispatcherPriority.Background);
    }

    // ================= 缩放滚轮 =================

    /// <summary>鼠标滚轮事件：按住 Ctrl 时以指针位置为锚点对视图进行缩放。</summary>
    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (_currentToolMode != ToolMode.Move && _currentToolMode != ToolMode.Annotate) return;

        var origin = e.GetPosition(BackgroundImageRoot);
        double factor = e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        ApplyZoom(_scale * factor, origin);
        e.Handled = true;
    }

    // ================= 工具按钮 =================

    /// <summary>工具按钮点击：只负责把点击转发给 VM，选中状态与弹窗逻辑全部由 VM 决定。</summary>
    private void OnToolButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (ReferenceEquals(sender, MoveButton))
            vm.HandleToolButtonClick(ToolMode.Move);
        else if (ReferenceEquals(sender, AnnotateButton))
            vm.HandleToolButtonClick(ToolMode.Annotate);
        else if (ReferenceEquals(sender, EraserButton))
            vm.HandleToolButtonClick(ToolMode.Eraser);
    }

    // ================= 颜色 / 粗细 =================

    /// <summary>颜色单选按钮选中：读取 Tag 中的 SolidColorBrush 更新画笔颜色并应用到活跃画布。</summary>
    private void OnColorSelected(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsChecked: true, Tag: SolidColorBrush brush })
        {
            _currentInkColor = new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A);

            if (_activeInkCanvas?.AvaloniaSkiaInkCanvas?.Settings is { } settings)
            {
                settings.InkColor = _currentInkColor;
            }
            // 不在这里关弹窗：选完颜色/粗细后弹窗保持打开，方便连续选择。
            // 关闭交给画布上的 OnCanvasPointerDownDismissPopup 处理。
        }
    }

    /// <summary>粗细单选按钮选中：解析 Tag 中的浮点数值更新画笔粗细并同步墨迹变换。</summary>
    private void OnThicknessSelected(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsChecked: true, Tag: string thicknessStr })
        {
            if (float.TryParse(thicknessStr, out float thickness))
            {
                _currentInkThickness = thickness;
                SyncInkTransform();
            }
        }
    }

    /// <summary>
    /// 画布按下时关闭颜色/橡皮擦弹窗（两者均已关闭 IsLightDismissEnabled，改由这里处理）。
    /// 关键：不设置 e.Handled，让这次按下继续传给 OnTouchPointerPressed 落笔，
    /// 否则“关弹窗的那一下点击”会被吞掉，表现为选完选项后第一笔/第一擦无效。
    /// 点弹窗内部的选项时事件走独立的 PopupRoot，不会经过这里，弹窗得以保持打开。
    /// </summary>
    private void OnCanvasPointerDownDismissPopup(object? sender, PointerPressedEventArgs e)
    {
        CloseColorPopupIfOpen();
        CloseEraserPopupIfOpen();
        // 刻意不设 e.Handled = true
    }

    /// <summary>关闭颜色弹窗（幂等）。</summary>
    private void CloseColorPopupIfOpen()
    {
        if (DataContext is MainViewModel vm && vm.IsColorPopupOpen)
            vm.IsColorPopupOpen = false;
    }

    /// <summary>关闭橡皮擦弹窗（幂等）。</summary>
    private void CloseEraserPopupIfOpen()
    {
        if (DataContext is MainViewModel vm && vm.IsEraserPopupOpen)
            vm.IsEraserPopupOpen = false;
    }

    /// <summary>是否正在显示“未找到摄像头”对话框，防止重复弹出。</summary>
    private bool _isNoCameraDialogShowing;

    /// <summary>弹出“未找到摄像头”提示链：先询问是否查看示例图，经二次确认后展示或跳过示例图。</summary>
    /// <param name="reason">未找到摄像头的原因，仅用于日志输出。</param>
    /// <returns>表示整个弹窗交互过程完成的异步任务。</returns>
    private async Task ShowNoCameraDialogAsync(string reason)
    {
        _logger.LogDebug("进入 ShowNoCameraDialogAsync，_isNoCameraDialogShowing={Showing}", _isNoCameraDialogShowing);
        if (_isNoCameraDialogShowing) return;
        _isNoCameraDialogShowing = true;

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            var vm = DataContext as MainViewModel;

            // ===== 第一关：提示没摄像头，并问要不要看示例图 =====
            var dlg1 = new FAContentDialog
            {
                Title = "哎呀，摄像头集体失踪",
                Content = reason +
                          "\n\n不过别慌，我们这儿还压箱底了几张壁纸，给你随机展示一张。" +
                          "要不要先凑合看看？",
                PrimaryButtonText = "让我康康！",
                SecondaryButtonText = "再找找看",
                CloseButtonText = "算了算了",
                DefaultButton = FAContentDialogButton.Primary,
            };

            var r1 = await dlg1.ShowAsync(this);

            if (r1 == FAContentDialogResult.Primary)
            {
                vm?.ShowSampleImage();
            }
            else if (r1 == FAContentDialogResult.Secondary)
            {
                // 用户想再找找摄像头
                if (vm is not null)
                {
                    vm.SuppressNoCameraDialog = true;
                    try { await vm.RefreshCamerasCommand.ExecuteAsync(null); }
                    finally { vm.SuppressNoCameraDialog = false; }
                }
            }
            else
            {
                // Close：什么都不展示
                vm?.ClearPreviewImage();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ShowNoCameraDialogAsync 执行失败");
        }
        finally
        {
            _isNoCameraDialogShowing = false;
        }
    }

    // ★ 保证只自动探测一次，避免重复弹窗
    /// <summary>是否已执行过摄像头自动探测，保证整个生命周期只探测一次。</summary>
    private bool _camerasProbed;

    /// <summary>窗口加载完成后退订自身，并在 DataContext 就绪时尝试探测摄像头。</summary>
    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        _logger.LogDebug("窗口已加载，DataContext={DataContext}", DataContext?.GetType().Name);
        if (DataContext is MainViewModel vm)
            TryProbeCameras(vm);
    }

    /// <summary>
    /// 启动时 / DataContext 就绪时调用一次：
    /// 若无摄像头且未在刷新，则主动触发一次设备枚举。
    /// RefreshCamerasAsync 内部已有 NoCameraFoundMessage 分发逻辑，
    /// 会驱动 MainWindow.ShowNoCameraDialogAsync 弹出提示。
    /// </summary>
    private void TryProbeCameras(MainViewModel vm)
    {
        _logger.LogDebug("尝试探测摄像头：probed={Probed}, refreshing={Refreshing}, cameras={Count}",
            _camerasProbed, vm.IsRefreshingCameras, vm.Cameras.Count);
        if (_camerasProbed) return;
        if (vm.IsRefreshingCameras) return;
        if (vm.Cameras.Count > 0) return;

        _camerasProbed = true;
        _logger.LogDebug("执行 RefreshCamerasCommand 进行摄像头探测");
        vm.RefreshCamerasCommand.Execute(null);
    }

    // 在 MainWindow 类中添加这两个方法：
    /// <summary>最小化按钮点击：将窗口状态设为最小化。</summary>
    private void OnMinimizeClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    /// <summary>退出按钮点击：关闭主窗口。</summary>
    private void OnExitClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Close();
    }

    /*
    /// <summary>神秘宝物按钮点击：先关闭菜单，再用系统默认浏览器打开目标网址。</summary>
    private void OnTreasureClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsMenuPopupOpen = false;

        const string url = "https://b23.tv/MgnukTm";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开链接失败：{Url}", url);
        }
    }
    */

    /// <summary>是否正在执行清空墨迹流程，防止连续滑动重复触发。</summary>
    private bool _isClearingInk; // 防止连续滑动导致重复触发

    /// <summary>当前清空墨迹流程的取消源，窗口关闭时用于取消尚未完成的延迟续体。</summary>
    private CancellationTokenSource? _clearInkCts;

    /// <summary>窗口关闭时取消尚未完成的清空墨迹延迟。</summary>
    private void OnWindowClosedCancelClearInk(object? sender, EventArgs e)
    {
        _clearInkCts?.Cancel();
    }

    /// <summary>清空滑块值变化：拉到 100 时清空当前画布墨迹，延迟后复位滑块并收起橡皮面板。</summary>
    private void OnClearSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        // 当滑块拉到 100 时触发，且防止重复触发
        if (e.NewValue < 99.9 || sender is not Slider slider || _isClearingInk) return;

        var cts = new CancellationTokenSource();
        _clearInkCts = cts;
        _ = ClearInkAsync(slider, cts);
    }

    /// <summary>执行清空流程；异常与取消都会在 finally 中释放状态锁，保证滑块仍可再次触发。</summary>
    private async Task ClearInkAsync(Slider slider, CancellationTokenSource cts)
    {
        _isClearingInk = true;
        try
        {
            // 1. 立即清空画布（用户在此时会看到画面上的墨迹瞬间消失）
            ClearAllStrokes();

            // 2. 视觉延迟：让画布停留在空状态约 250 毫秒
            // 这点时间足够用户确认“啊，确实清空了”，又不会觉得卡顿
            await Task.Delay(250, cts.Token);

            // 3. 重置滑块，并平滑收起 Popup
            slider.Value = 0;
            if (DataContext is MainViewModel vm)
            {
                vm.IsEraserPopupOpen = false;
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时取消，无需继续操作 UI
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "清空墨迹流程执行失败");
        }
        finally
        {
            if (ReferenceEquals(_clearInkCts, cts))
                _clearInkCts = null;
            cts.Dispose();
            _isClearingInk = false;
        }
    }

    /// <summary>清空当前图层全部笔迹：释放并移除旧画布后，按同一 key 重建一个空画布。</summary>
    private void ClearAllStrokes()
    {
        if (_activeInkCanvas == null) return;

        // 0. 先收尾当前笔迹，避免对即将释放的画布继续写点
        CancelManualInkInputs();

        // 1. 找出当前活跃画布对应的 key (Id)
        // 如果没有选中任何截图，默认层就是 Guid.Empty
        Guid currentId = Guid.Empty;
        if (DataContext is MainViewModel vm && vm.SelectedCapture != null)
        {
            currentId = vm.SelectedCapture.Id;
        }

        // 2. 从视觉树移除旧画布
        InkContainer.Children.Remove(_activeInkCanvas);

        // 3. 如果 InkCanvas 实现了 IDisposable，尽量释放底层资源
        (_activeInkCanvas as IDisposable)?.Dispose();
        _activeInkCanvas = null;

        // 4. 从缓存中移除，让 SwitchInkCanvas 知道需要重建
        _inkCanvasCache.Remove(currentId);

        // 5. 重新调用现成的切换逻辑，这会自动 new 一个空画布并应用当前的画笔设置
        SwitchInkCanvas(currentId);

        _logger.LogDebug("已重置墨迹图层");
    }


    /// <summary>
    /// 展示“关于”弹窗，返回用户是否选择继续查看第三方开源许可。
    /// 异常时展示兜底错误弹窗，避免无任何提示。
    /// </summary>
    private async Task<bool> ShowAboutDialogAsync()
    {
        try
        {
            var dialog = new FAContentDialog
            {
                Title = "关于 OpenVisor",
                Content = "OpenVisor 是一款轻量级的相机预览与屏幕批注工具。\n\n" +
                          "本软件遵循 GNU General Public License v3.0 (GPL-3.0) 协议开源发布。\n" +
                          "您可以自由分发和修改，但必须保留相同的开源协议。\n\n" +
                          "软件版本：" + Version.GetAppVersion() + "\n\n" +
                          "Copyright (C) 2026 Gueder798",
                PrimaryButtonText = "查看第三方库",
                CloseButtonText = "关闭",
                DefaultButton = FAContentDialogButton.Close,
            };

            var result = await dialog.ShowAsync(this);
            return result is FAContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "关于窗口弹出失败");
            await ShowErrorDialogAsync("发生错误", $"发生异常：\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>展示第三方开源许可列表弹窗，读取许可清单失败时展示兜底错误弹窗。</summary>
    private async Task ShowLibrariesDialogAsync()
    {
        try
        {
            // 等待第一个弹窗彻底从视觉树卸载，避免两个 FAContentDialog 同时初始化时相互干扰。
            await Task.Delay(200);

            var listPanel = new StackPanel { Spacing = 8, MinWidth = 400 };

            var libraries = LoadThirdPartyLicenses();
            foreach (var lib in libraries)
            {
                // 构造单行布局：左侧库名+版本，右侧协议
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

                var nameText = string.IsNullOrEmpty(lib.Version) ? lib.Name : $"{lib.Name} {lib.Version}";
                var nameBlock = new TextBlock
                {
                    Text = nameText,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                };
                var licBlock = new TextBlock
                {
                    Text = lib.License,
                    Foreground = Brushes.Gray,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 220
                };

                Grid.SetColumn(licBlock, 1);
                grid.Children.Add(nameBlock);
                grid.Children.Add(licBlock);

                listPanel.Children.Add(grid);
            }

            int count = libraries.Count;

            // 如果还是没读到数据，加上醒目的错误提示
            if (count == 0)
            {
                _logger.LogWarning("关于窗口：未能读取到任何第三方许可信息");
                listPanel.Children.Add(new TextBlock
                {
                    Text = "未能读取到第三方许可信息。\n请确认构建时已生成 Assets/ThirdPartyLicenses.json，或 Resources.resx 中存在 'Lib_' 前缀条目。",
                    Foreground = Brushes.Red,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var scrollViewer = new ScrollViewer
            {
                MaxHeight = 400,
                Content = listPanel,
                Padding = new Thickness(0, 0, 16, 0)
            };

            var dialog = new FAContentDialog
            {
                Title = $"开源许可 (共 {count} 个库)",
                Content = scrollViewer,
                CloseButtonText = "关闭",
                DefaultButton = FAContentDialogButton.Close,
            };

            await dialog.ShowAsync(this);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "展示第三方库弹窗失败");
            await ShowErrorDialogAsync("发生错误", $"发生异常：\n\n{ex.Message}");
        }
    }

    /// <summary>展示兜底错误弹窗；弹窗本身失败时仅记录日志，不再向上抛出。</summary>
    private async Task ShowErrorDialogAsync(string title, string content)
    {
        try
        {
            var dialog = new FAContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = "关闭",
                DefaultButton = FAContentDialogButton.Close,
            };
            await dialog.ShowAsync(this);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "错误弹窗展示失败");
        }
    }

    /// <summary>
    /// 窗口关闭时收尾：结束未完成输入、退订并释放 ViewModel、释放所有墨迹画布。
    /// </summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        CancelManualInkInputs();

        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }

        if (DataContext is MainViewModel vm)
            vm.Dispose();

        InkContainer.Children.Clear();
        foreach (var canvas in _inkCanvasCache.Values)
            (canvas as IDisposable)?.Dispose();
        _inkCanvasCache.Clear();
        _activeInkCanvas = null;
    }

    /// <summary>
    /// 读取第三方许可清单：优先读取构建时自动生成的 JSON 资源，
    /// 若不存在或解析失败则回退到 Resources.resx 中的 Lib_ 条目。
    /// </summary>
    private List<LibraryInfo> LoadThirdPartyLicenses()
    {
        // 1. 首选：构建时由 NuGet 依赖自动生成的清单
        try
        {
            var uri = new Uri("avares://OpenVisor/Assets/ThirdPartyLicenses.json");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                using var doc = JsonDocument.Parse(stream);
                var result = new List<LibraryInfo>();
                foreach (var element in doc.RootElement.EnumerateArray())
                {
                    var name = element.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var version = element.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
                    var license = element.TryGetProperty("license", out var l) ? l.GetString() ?? "Unknown" : "Unknown";
                    if (!string.IsNullOrWhiteSpace(name))
                        result.Add(new LibraryInfo(name, version, license));
                }
                if (result.Count > 0)
                {
                    _logger.LogDebug("已从自动生成的清单加载 {Count} 个第三方库", result.Count);
                    return result;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取自动生成的许可清单失败，回退到资源文件");
        }

        // 2. 回退：Resources.resx 中的 Lib_ 条目（兼容旧构建）
        var fallback = new List<LibraryInfo>();
        var resourceManager = new System.Resources.ResourceManager("OpenVisor.Properties.Resources", typeof(MainWindow).Assembly);
        var resourceSet = resourceManager.GetResourceSet(System.Globalization.CultureInfo.CurrentUICulture, true, true);
        if (resourceSet != null)
        {
            foreach (System.Collections.DictionaryEntry entry in resourceSet)
            {
                if (entry.Key is string key && key.StartsWith("Lib_"))
                {
                    var displayName = key[4..];
                    var license = entry.Value?.ToString() ?? "Unknown";
                    fallback.Add(new LibraryInfo(displayName, "", license));
                }
            }
        }
        return fallback;
    }

    /// <summary>窗口状态变化回调：若状态为 Normal 则强制切回全屏。</summary>
    private void OnWindowStateChanged(WindowState state)
    {
        if (state is WindowState.Normal)
        {
            WindowState = WindowState.FullScreen;
        }
    }
}