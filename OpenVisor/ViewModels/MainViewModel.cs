// SPDX-License-Identifier: GPL-3.0-or-later
// ------------------------------------------------------------------------------
// OpenVisor · MainViewModel.cs
// 职责：工具模式 / 历史抽屉 / 摄像头枚举与预览 / 拍照 / 弹窗状态
// ------------------------------------------------------------------------------

using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenVisor.Contracts;
using OpenVisor.Contracts.Messages;
using OpenVisor.Services;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor.ViewModels;

/// <summary>
/// 历史抽屉中的单张照片条目。
/// </summary>
public partial class CaptureItem : ObservableObject
{
    /// <summary>显示序号，1 表示最近一次拍摄。</summary>
    [ObservableProperty]
    public partial int Index { get; set; }

    /// <summary>照片唯一标识。</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>解码后的位图，供 UI 直接绑定显示。</summary>
    public Bitmap Image { get; init; } = null!;

    /// <summary>照片落盘的完整路径。</summary>
    public string FilePath { get; init; } = string.Empty;

    /// <summary><see cref="Id"/> 的前 8 位十六进制，便于调试和简短展示。</summary>
    public string ShortId => Id.ToString("N")[..8];
}

/// <summary>
/// 主窗口视图模型：统筹工具模式、摄像头枚举与实时预览、拍照历史，以及各弹窗的开关状态。
/// </summary>
/// <remarks>
/// 预览链路做了两级节流：采集线程只写入一次帧引用（<see cref="OnPreviewFrame"/>），
/// UI 线程由 <see cref="DispatcherTimer"/> 定时取帧解码（<see cref="OnPreviewTick"/>），
/// 避免高频帧把 Dispatcher 队列打满。
/// </remarks>
public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly ICameraService _cameraService;
    private readonly ILogger<MainViewModel> _logger;

    /// <summary>默认构造（供 XAML 设计器使用），使用真实摄像头服务与空日志器。</summary>
    public MainViewModel()
        : this(new CameraService(), NullLogger<MainViewModel>.Instance) { }

    /// <summary>
    /// 依赖注入构造，替换摄像头服务与日志器，便于单元测试。
    /// </summary>
    public MainViewModel(ICameraService cameraService, ILogger<MainViewModel> logger)
    {
        _cameraService = cameraService;
        _logger = logger;
    }

    #region 工具模式

    private ToolMode _toolMode = ToolMode.Move;

    /// <summary>
    /// 当前工具模式；变更时通知 View 切换画布输入方式，并同步三个工具按钮的选中状态。
    /// </summary>
    public ToolMode ToolMode
    {
        get => _toolMode;
        set
        {
            if (_toolMode == value) return;
            _toolMode = value;

            OnPropertyChanged();
            // 三个 bool 是工具按钮的绑定目标，必须跟着一起刷新。
            NotifyToolCheckedChanged();

            // 切换工具后，原工具的颜色 / 橡皮面板不再适用，统一收起。
            IsColorPopupOpen = false;
            IsEraserPopupOpen = false;
        }
    }

    /// <summary>是否选中“移动”工具（工具按钮 IsChecked 单向绑定用）。</summary>
    public bool IsMoveChecked => ToolMode == ToolMode.Move;

    /// <summary>是否选中“批注”工具。</summary>
    public bool IsAnnotateChecked => ToolMode == ToolMode.Annotate;

    /// <summary>是否选中“橡皮擦”工具。</summary>
    public bool IsEraserChecked => ToolMode == ToolMode.Eraser;

    /// <summary>
    /// 工具按钮点击：切换到对应工具；若点击的是当前已激活的工具，则保持模式不变，
    /// 改为切换该工具的设置面板（批注 → 颜色 / 粗细，橡皮 → 清除滑块）。
    /// </summary>
    /// <remarks>
    /// 点击瞬间 ToggleButton 已先改写自身的 IsChecked，因此这里统一补发通知，
    /// 由单向绑定按 <see cref="ToolMode"/> 重新校正三个按钮的勾选状态。
    /// </remarks>
    public void HandleToolButtonClick(ToolMode mode)
    {
        if (ToolMode != mode)
        {
            ToolMode = mode;
            return;
        }

        switch (mode)
        {
            case ToolMode.Annotate:
                IsColorPopupOpen = !IsColorPopupOpen;
                break;
            case ToolMode.Eraser:
                IsEraserPopupOpen = !IsEraserPopupOpen;
                break;
        }

        // 再次点击已激活按钮时源值没有变化，需要显式通知才能把按钮的勾选状态拉回来。
        NotifyToolCheckedChanged();
    }

    /// <summary>通知三个工具按钮的选中绑定重新读取状态。</summary>
    private void NotifyToolCheckedChanged()
    {
        OnPropertyChanged(nameof(IsMoveChecked));
        OnPropertyChanged(nameof(IsAnnotateChecked));
        OnPropertyChanged(nameof(IsEraserChecked));
    }

    #endregion

    #region 历史抽屉

    /// <summary>历史抽屉是否展开。</summary>
    [ObservableProperty]
    public partial bool IsDrawerOpen { get; set; }

    /// <summary>展开 / 收起历史抽屉。</summary>
    [RelayCommand]
    private void ToggleDrawer() => IsDrawerOpen = !IsDrawerOpen;

    #endregion

    #region 拍照历史

    /// <summary>已拍摄照片列表（最新在前）。</summary>
    public ObservableCollection<CaptureItem> Captures { get; } = new();

    /// <summary>是否至少有一张照片。</summary>
    public bool HasCapturedImage => Captures.Count > 0;

    /// <summary>当前选中的照片；切换会联动预览状态与拍照按钮的可用性。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedImage))]
    [NotifyPropertyChangedFor(nameof(IsShowingPreview))]
    [NotifyPropertyChangedFor(nameof(CanCapture))]
    [NotifyCanExecuteChangedFor(nameof(CaptureFrameCommand))]
    public partial CaptureItem? SelectedCapture { get; set; }

    /// <summary>当前选中照片的位图，等价于 <see cref="SelectedCapture"/> 的图像。</summary>
    public Bitmap? SelectedImage => SelectedCapture?.Image;

    /// <summary>选中照片变化时联动拍照开关，并在“看历史 / 看预览”之间切换摄像头预览。</summary>
    partial void OnSelectedCaptureChanged(CaptureItem? value)
    {
        // 历史照片与实时预览互斥：看照片就停预览，回到预览态再启动。
        if (value is null)
        {
            _ = StartPreviewAsync();
        }
        else
        {
            _ = StopPreviewAsync();
        }
    }

    /// <summary>停止预览并清空预览画面。</summary>
    private async Task StopAndClearPreviewAsync()
    {
        await StopPreviewAsync().ConfigureAwait(true);
        ClearPreviewImage();
    }

    /// <summary>
    /// 是否允许拍照：已选中摄像头、且当前不在查看历史照片时才可用。
    /// 与 CaptureFrameCommand 的 CanExecute 条件保持一致。
    /// </summary>
    public bool CanCapture => SelectedCamera is not null && SelectedCapture is null;

    /// <summary>
    /// 把一次拍摄结果加入历史：新照片置顶，老照片序号顺延，并自动展开抽屉。
    /// </summary>
    /// <param name="bitmap">已解码的位图。</param>
    /// <param name="filePath">照片保存路径。</param>
    public void SetCapturedImage(Bitmap bitmap, string filePath)
    {
        foreach (var item in Captures)
            item.Index++;

        Captures.Add(new CaptureItem
        {
            Index = 1,
            Image = bitmap,
            FilePath = filePath
        });

        IsDrawerOpen = true;
        OnPropertyChanged(nameof(HasCapturedImage));
    }

    #endregion

    #region 摄像头

    /// <summary>已枚举到的摄像头列表。</summary>
    public ObservableCollection<CameraInfo> Cameras { get; } = new();

    /// <summary>当前选中的摄像头；切换后自动重启预览。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCamera))]
    [NotifyPropertyChangedFor(nameof(CanCapture))]
    [NotifyCanExecuteChangedFor(nameof(CaptureFrameCommand))]
    public partial CameraInfo? SelectedCamera { get; set; }

    /// <summary>是否已选中摄像头。</summary>
    public bool HasCamera => SelectedCamera is not null;

    /// <summary>选中摄像头变化时重启预览（查看历史照片时由重启逻辑自行跳过）。</summary>
    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        _logger.LogInformation("选中摄像头变更：{CameraId}", value?.Id ?? "无");
        _ = RestartPreviewAsync();
    }

    /// <summary>是否正在枚举摄像头。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoCamera))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCamerasCommand))]
    public partial bool IsRefreshingCameras { get; set; }

    /// <summary>枚举结束且没有任何摄像头（用于显示空状态）。</summary>
    public bool HasNoCamera => !IsRefreshingCameras && Cameras.Count == 0;

    /// <summary>摄像头相关的状态文案，直接显示在 UI 上。</summary>
    [ObservableProperty]
    public partial string? CameraStatus { get; set; } = "尚未加载摄像头列表";

    /// <summary>是否压制“无摄像头”提示弹窗（例如启动阶段静默探测）。</summary>
    public bool SuppressNoCameraDialog { get; set; }

    /// <summary>
    /// 重新枚举摄像头：先停预览，再探测设备、修正选中项，最后按结果更新状态或发消息。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefreshCameras))]
    private async Task RefreshCamerasAsync()
    {
        IsRefreshingCameras = true;
        CameraStatus = "正在检测摄像头…";
        try
        {
            await StopPreviewAsync().ConfigureAwait(true);

            var list = await _cameraService.GetCamerasAsync().ConfigureAwait(true);

            Cameras.Clear();
            foreach (var c in list)
                Cameras.Add(c);

            // 保留仍存在的选中项，否则回退到第一个设备。
            if (SelectedCamera is null || !Cameras.Any(c => c.Id == SelectedCamera.Id))
                SelectedCamera = Cameras.FirstOrDefault();

            if (Cameras.Count == 0)
            {
                CameraStatus = "未检测到可用摄像头";
                _logger.LogDebug("摄像头探测完成，未发现设备，发送消息");
                if (!SuppressNoCameraDialog)
                {
                    WeakReferenceMessenger.Default.Send(new NoCameraFoundMessage(
                        "？？？没有找到摄像头。你是不是没有连接？"));
                }
            }
            else
            {
                CameraStatus = $"已检测到 {Cameras.Count} 个摄像头";
                _logger.LogInformation("摄像头枚举完成，发现 {Count} 个设备：{Cameras}",
                    Cameras.Count, string.Join("; ", Cameras.Select(c => $"{c.Id} ({c.DeviceType})")));
            }
        }
        catch (Exception ex)
        {
            // 枚举失败同样按“无摄像头”处理，但保留异常信息。
            Cameras.Clear();
            SelectedCamera = null;
            CameraStatus = $"枚举摄像头失败：{ex.Message}";
            _logger.LogError(ex, "枚举摄像头时发生异常");
            if (!SuppressNoCameraDialog)
            {
                _logger.LogDebug("枚举摄像头异常，发送 NoCameraFoundMessage");
                WeakReferenceMessenger.Default.Send(new NoCameraFoundMessage(
                    $"枚举摄像头时发生错误：\n\n{ex.Message}"));
            }
        }
        finally
        {
            IsRefreshingCameras = false;
            OnPropertyChanged(nameof(HasNoCamera));
            OnPropertyChanged(nameof(CanCapture));
            CaptureFrameCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>仅当没有正在枚举时才允许刷新摄像头。</summary>
    private bool CanRefreshCameras() => !IsRefreshingCameras;

    #endregion

    #region 实时预览

    /// <summary>摄像头最新一帧（用于 Image 显示；null 时显示默认静态图）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingPreview))]
    public partial Bitmap? PreviewImage { get; set; }

    /// <summary>是否正在显示实时预览帧（未查看历史照片且已有预览帧）。</summary>
    public bool IsShowingPreview => SelectedCapture is null && PreviewImage is not null;

    private CancellationTokenSource? _previewCts;
    private IPreviewSession? _previewSession;

    /// <summary>采集线程发布、UI 线程借出的最新池化帧（用 Interlocked 交换保护所有权）。</summary>
    private PreviewFrameBuffer? _latestFrame;

    /// <summary>UI 线程已解码的帧号，按 FrameIndex 去重（池化后数组引用会复用，不能再按引用判重）。</summary>
    private long _lastDecodedIndex = -1;

    /// <summary>预览解码代次：停止预览或切图时递增，用于丢弃仍在后台解码的过期帧。</summary>
    private long _previewDecodeGeneration;

    /// <summary>是否已有后台预览解码任务在跑，防止线程池堆积。</summary>
    private int _previewDecodeInFlight;

    /// <summary>UI 线程定时取帧解码，天然节流、不堆积 Dispatcher 队列。</summary>
    private DispatcherTimer? _previewTimer;

    /// <summary>预览解码目标间隔（33ms ≈ 30fps）。</summary>
    private static readonly TimeSpan PreviewFrameInterval = TimeSpan.FromMilliseconds(33);

    private bool _hasNotifiedCameraUnavailable;

    /// <summary>启动实时预览；会先停止已有会话，并在无摄像头或查看历史时直接返回。</summary>
    public async Task StartPreviewAsync()
    {
        if (_disposed) return;
        await StopPreviewAsync().ConfigureAwait(true);

        if (SelectedCamera is null) return;
        if (SelectedCapture is not null) return;

        var cameraId = SelectedCamera.Id;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var thisCts = cts;

        _logger.LogInformation("开始启动摄像头预览：{CameraId}", cameraId);

        try
        {
            var session = await _cameraService.StartPreviewAsync(
                cameraId,
                bytes => OnPreviewFrame(bytes, thisCts),
                cts.Token).ConfigureAwait(true);

            // 代次校验：只有当前 CTS 对应的会话才允许落地，旧会话直接释放。
            if (!ReferenceEquals(_previewCts, thisCts))
            {
                _logger.LogDebug("预览会话已过期（代次校验未通过），丢弃：{CameraId}", cameraId);
                if (session is not null) await session.DisposeAsync().ConfigureAwait(true);
                return;
            }

            _previewSession = session;

            if (session is null)
            {
                _logger.LogWarning("摄像头无法启动预览：{CameraId}", cameraId);
                NotifyCameraUnavailable("摄像头已找到，但无法启动预览（可能被其它程序占用，或视频格式不受支持）。");
            }
            else
            {
                _hasNotifiedCameraUnavailable = false;
                StartPreviewTimer();
                _logger.LogInformation("摄像头预览已启动：{CameraId}", cameraId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "启动摄像头预览失败：{CameraId}", cameraId);
            if (ReferenceEquals(_previewCts, thisCts))
            {
                NotifyCameraUnavailable($"摄像头被枚举到了，但打开失败：\n\n{ex.Message}\n\n这通常是格式不兼容或设备未就绪。");
            }
        }
    }

    /// <summary>创建并启动 UI 线程的解码定时器（先清掉上一轮的解码引用）。</summary>
    private void StartPreviewTimer()
    {
        StopPreviewTimer();
        _lastDecodedIndex = -1;

        var timer = new DispatcherTimer(PreviewFrameInterval, DispatcherPriority.Background, OnPreviewTick);
        _previewTimer = timer;
        timer.Start();
    }

    /// <summary>停止解码定时器并复位解码状态。</summary>
    private void StopPreviewTimer()
    {
        var timer = _previewTimer;
        _previewTimer = null;
        if (timer is not null)
        {
            timer.Stop();
            timer.Tick -= OnPreviewTick;
        }
        _lastDecodedIndex = -1;
        // 让仍在后台解码的旧帧失效，停止预览后不会再把画面贴回来。
        Interlocked.Increment(ref _previewDecodeGeneration);
        Interlocked.Exchange(ref _previewDecodeInFlight, 0);
    }

    /// <summary>
    /// 定时 tick：取最新帧，按帧号去重，复制出独立字节后立刻归还池化缓冲，
    /// 真正的 JPEG 解码丢到后台线程，避免全幅解码卡住 UI 线程。
    /// </summary>
    private void OnPreviewTick(object? sender, EventArgs e)
    {
        // 换出旧帧引用并归还：无论是否解码，池化缓冲都必须回到池里。
        var frame = Interlocked.Exchange(ref _latestFrame, null);
        if (frame is null) return;

        try
        {
            if (frame.FrameIndex == _lastDecodedIndex) return;
            _lastDecodedIndex = frame.FrameIndex;

            // 上一帧还没解码完就跳过这一帧，保持"只看最新画面"且不堆积任务。
            if (Interlocked.Exchange(ref _previewDecodeInFlight, 1) != 0) return;

            var generation = Interlocked.Increment(ref _previewDecodeGeneration);
            var bytes = frame.Buffer.AsSpan(0, frame.Length).ToArray();
            _ = Task.Run(() => DecodePreviewFrame(bytes, generation));
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _previewDecodeInFlight, 0);
            _logger.LogWarning(ex, "预览帧调度解码失败");
        }
        finally
        {
            frame.Dispose();
        }
    }

    /// <summary>后台线程解码 JPEG，回到 UI 线程后按代次决定是否替换预览位图。</summary>
    private void DecodePreviewFrame(byte[] bytes, long generation)
    {
        Bitmap? bitmap = null;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            bitmap = new Bitmap(ms);
            var decoded = bitmap;
            bitmap = null;   // 所有权转交给 UI 回调

            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || generation != Interlocked.Read(ref _previewDecodeGeneration))
                {
                    decoded.Dispose();
                    return;
                }

                var old = PreviewImage;
                PreviewImage = decoded;
                old?.Dispose();
            }, DispatcherPriority.Render);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "预览帧解码失败");
        }
        finally
        {
            bitmap?.Dispose();
            Interlocked.Exchange(ref _previewDecodeInFlight, 0);
        }
    }

    /// <summary>
    /// 在预览帧压缩线程执行：换入新帧并归还上一帧，零分配、零调度、不阻塞。
    /// </summary>
    private void OnPreviewFrame(PreviewFrameBuffer frame, CancellationTokenSource cts)
    {
        if (cts.IsCancellationRequested)
        {
            frame.Dispose();
            return;
        }
        // 上一帧若还没被 UI 取走，则它永远不会被显示，直接归还给池。
        var stale = Interlocked.Exchange(ref _latestFrame, frame);
        stale?.Dispose();

        // 二次检查：若 Exchange 之后预览已停止（Stop 可能已清过场），
        // 换出刚放入的帧并归还，避免残留导致池化失效。
        if (cts.IsCancellationRequested)
        {
            var abandoned = Interlocked.Exchange(ref _latestFrame, null);
            abandoned?.Dispose();
        }
    }

    /// <summary>把设备置为不可用并提示用户（只提示一次，避免重复弹窗）。</summary>
    private void NotifyCameraUnavailable(string reason)
    {
        if (_hasNotifiedCameraUnavailable) return;
        _hasNotifiedCameraUnavailable = true;

        _logger.LogWarning("摄像头被标记为不可用：{Reason}", reason.Replace("\n", " "));
        Cameras.Clear();
        SelectedCamera = null;
        CameraStatus = "未检测到可用摄像头";
        OnPropertyChanged(nameof(HasNoCamera));

        ClearPreviewImage();

        if (!SuppressNoCameraDialog)
        {
            WeakReferenceMessenger.Default.Send(new NoCameraFoundMessage(reason));
        }
    }

    /// <summary>停止预览：先停定时器，再取消采集、释放会话与帧缓存。</summary>
    public async Task StopPreviewAsync()
    {
        StopPreviewTimer();

        var cts = _previewCts;
        _previewCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (Exception ex) { _logger.LogDebug(ex, "取消预览令牌时发生异常（通常已释放）"); }
            cts.Dispose();
        }

        var session = _previewSession;
        _previewSession = null;

        if (session is not null)
        {
            try { await session.DisposeAsync().ConfigureAwait(true); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时发生异常"); }
        }

        // 采集线程已停，此时归还残留帧是安全的。
        var pending = Interlocked.Exchange(ref _latestFrame, null);
        pending?.Dispose();
        _lastDecodedIndex = -1;
    }

    /// <summary>切换摄像头后重启预览；查看历史照片时不打扰。</summary>
    private async Task RestartPreviewAsync()
    {
        if (SelectedCapture is not null) return;
        await StartPreviewAsync().ConfigureAwait(true);
    }

    /// <summary>根据选中状态决定启动还是停止预览。</summary>
    private async Task TogglePreviewForSelectionAsync(bool shouldStart)
    {
        if (shouldStart) await StartPreviewAsync().ConfigureAwait(true);
        else await StopPreviewAsync().ConfigureAwait(true);
    }

    #endregion

    #region 拍照

    /// <summary>
    /// 拍照：从当前预览会话取最新全幅原始帧并落盘，绝不二次打开摄像头；
    /// 原始帧是 JPEG 时直接写盘，避免重编码。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCaptureFrame))]
    private async Task CaptureFrameAsync()
    {
        if (SelectedCamera is null)
        {
            CameraStatus = Cameras.Count == 0
                ? "当前没有可用摄像头，请先在“设置”中刷新设备列表。"
                : "请先在“设置”中选择摄像头。";
            return;
        }

        CameraStatus = "正在拍照…";
        try
        {
            // 从同一预览会话取压缩前的全幅原始帧：不与 UI 预览帧竞争，也不重新打开设备。
            long frameIndex = -1;
            var bytes = _previewSession?.TryGetLatestFrame(out frameIndex);
            if (bytes is null)
            {
                CameraStatus = "预览画面尚未就绪，请稍后再试";
                return;
            }

            // 全幅 JPEG 解码和落盘都移到后台线程，UI 线程只负责最后更新历史列表。
            var isJpeg = IsJpeg(bytes);
            var picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var path = Path.Combine(picturesDir, "OpenVisor", $"OpenVisor_{DateTime.Now:yyyyMMdd_HHmmss}.jpg");

            var bitmap = await Task.Run(() =>
            {
                using var ms = new MemoryStream(bytes, writable: false);
                return new Bitmap(ms);
            }).ConfigureAwait(true);

            bool saved = false;
            string? saveError = null;
            try
            {
                await Task.Run(() =>
                {
                    // 必须创建照片文件所在的完整目录（Pictures/OpenVisor），不能只建 Pictures。
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    // 原始帧已是 JPEG（智能选格式后绝大多数情况）时直接落盘，零重编码。
                    if (isJpeg)
                        File.WriteAllBytes(path, bytes);
                    else
                        bitmap.Save(path, new JpegBitmapEncoderOptions { Quality = 85 });
                }).ConfigureAwait(true);
                saved = true;
            }
            catch (Exception ex)
            {
                saveError = ex.Message;
                _logger.LogError(ex, "照片保存失败：{Path}", path);
            }

            SetCapturedImage(bitmap, path);
            _logger.LogInformation("拍照完成：{Path}，字节数={Bytes}，落盘={Saved}，Jpeg={IsJpeg}，帧号={FrameIndex}",
                path, bytes.Length, saved, IsJpeg(bytes), frameIndex);
            CameraStatus = saved ? "拍照成功" : $"拍照成功但保存失败：{saveError}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "拍照失败：{CameraId}", SelectedCamera?.Id);
            CameraStatus = $"拍照失败：{ex.Message}";
        }
    }

    /// <summary>判断字节流是否为 JPEG（FF D8 FF 魔数）。</summary>
    private static bool IsJpeg(ReadOnlySpan<byte> data)
        => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>只有在预览态且已选中摄像头时才允许拍照。</summary>
    private bool CanCaptureFrame() => SelectedCapture == null && SelectedCamera != null;

    #endregion

    #region 弹窗

    /// <summary>设置弹窗是否打开。</summary>
    [ObservableProperty]
    public partial bool IsSettingsPopupOpen { get; set; }

    /// <summary>颜色弹窗是否打开。</summary>
    [ObservableProperty]
    public partial bool IsColorPopupOpen { get; set; }

    /// <summary>橡皮擦弹窗是否打开。</summary>
    [ObservableProperty]
    public partial bool IsEraserPopupOpen { get; set; }

    /// <summary>菜单弹窗是否打开。</summary>
    [ObservableProperty]
    public partial bool IsMenuPopupOpen { get; set; }

    /// <summary>切换设置弹窗；首次打开且列表为空时自动探测摄像头。</summary>
    [RelayCommand]
    private void ToggleSettings()
    {
        IsSettingsPopupOpen = !IsSettingsPopupOpen;

        if (IsSettingsPopupOpen && Cameras.Count == 0 && !IsRefreshingCameras)
            RefreshCamerasCommand.Execute(null);
    }

    /// <summary>切换主菜单弹窗。</summary>
    [RelayCommand]
    private void ToggleMenuPopup() => IsMenuPopupOpen = !IsMenuPopupOpen;

    // 弹窗互斥：打开任意一个，都要关掉其余三个。
    /// <summary>设置弹窗打开时关闭其余互斥弹窗。</summary>
    partial void OnIsSettingsPopupOpenChanged(bool value)
    {
        if (value && IsColorPopupOpen) IsColorPopupOpen = false;
        if (value && IsEraserPopupOpen) IsEraserPopupOpen = false;
        if (value && IsMenuPopupOpen) IsMenuPopupOpen = false;
    }

    /// <summary>颜色弹窗打开时关闭其余互斥弹窗。</summary>
    partial void OnIsColorPopupOpenChanged(bool value)
    {
        if (value && IsSettingsPopupOpen) IsSettingsPopupOpen = false;
        if (value && IsEraserPopupOpen) IsEraserPopupOpen = false;
        if (value && IsMenuPopupOpen) IsMenuPopupOpen = false;
    }

    /// <summary>橡皮擦弹窗打开时关闭其余互斥弹窗。</summary>
    partial void OnIsEraserPopupOpenChanged(bool value)
    {
        if (value && IsSettingsPopupOpen) IsSettingsPopupOpen = false;
        if (value && IsColorPopupOpen) IsColorPopupOpen = false;
        if (value && IsMenuPopupOpen) IsMenuPopupOpen = false;
    }

    /// <summary>菜单弹窗打开时关闭其余互斥弹窗。</summary>
    partial void OnIsMenuPopupOpenChanged(bool value)
    {
        if (value && IsSettingsPopupOpen) IsSettingsPopupOpen = false;
        if (value && IsColorPopupOpen) IsColorPopupOpen = false;
        if (value && IsEraserPopupOpen) IsEraserPopupOpen = false;
    }

    /// <summary>
    /// 关闭主菜单，通知 View 展示“关于”窗口；若用户选择继续，再展示第三方开源许可列表。
    /// </summary>
    [RelayCommand]
    private async Task AboutMessage()
    {
        IsMenuPopupOpen = false;

        var showLibraries = await WeakReferenceMessenger.Default.Send(new ShowAboutMessage());

        if (showLibraries)
        {
            WeakReferenceMessenger.Default.Send(new ShowLibrariesMessage());
        }
    }

    #endregion

    #region 生命周期

    /// <summary>是否已释放；释放后不再启动预览或接受后台解码帧。</summary>
    private bool _disposed;

    /// <summary>窗口关闭 / 应用退出时释放预览会话、定时器与已解码位图。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        StopPreviewTimer();

        var cts = _previewCts;
        _previewCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览令牌时发生异常（通常已释放）"); }
            cts.Dispose();
        }

        var session = _previewSession;
        _previewSession = null;
        if (session is not null)
        {
            try { session.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时发生异常"); }
        }

        // 采集线程已停，此时归还残留帧是安全的。
        var pending = Interlocked.Exchange(ref _latestFrame, null);
        pending?.Dispose();

        var preview = PreviewImage;
        PreviewImage = null;
        preview?.Dispose();

        var captures = Captures.ToList();
        Captures.Clear();
        foreach (var item in captures)
            item.Image?.Dispose();

        OnPropertyChanged(nameof(HasCapturedImage));
    }

    #endregion

    #region 预览辅助

    /// <summary>加载一张内置示例图（1~31）到预览位图。</summary>
    public void ShowSampleImage()
    {
        int pictureToShowId = Random.Shared.Next(1, 8);
        // 让仍在后台解码的摄像头帧失效，避免覆盖示例图。
        Interlocked.Increment(ref _previewDecodeGeneration);
        try
        {
            var uri = new Uri("avares://OpenVisor/Assets/Samples/" + pictureToShowId.ToString() + ".jpg");
            using var stream = Avalonia.Platform.AssetLoader.Open(uri);
            var bmp = new Bitmap(stream);
            var old = PreviewImage;
            PreviewImage = bmp;
            old?.Dispose();
            _logger.LogDebug("已加载示例图：{SampleId}", pictureToShowId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "示例图加载失败：{SampleId}", pictureToShowId);
        }
    }

    /// <summary>清空当前预览位图（摄像头画面和示例图都清），并释放旧位图。</summary>
    public void ClearPreviewImage()
    {
        Interlocked.Increment(ref _previewDecodeGeneration);
        var old = PreviewImage;
        PreviewImage = null;
        old?.Dispose();
    }

    #endregion
}

/// <summary>
/// “无摄像头”通知消息，通过弱引用消息总线传给 UI 弹窗。
/// </summary>
/// <param name="Reason">展示给用户的提示文本。</param>
public sealed record NoCameraFoundMessage(string Reason);
