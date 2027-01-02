// SPDX-License-Identifier: GPL-3.0-or-later
using FlashCap;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor.Services;

/// <summary>
/// 基于 FlashCap 的摄像头服务实现：负责设备枚举、单帧拍照与实时预览会话管理。
/// </summary>
public sealed class CameraService : ICameraService, IDisposable
{
    private readonly ILogger<CameraService> _logger;
    private readonly ConcurrentDictionary<string, CaptureDeviceDescriptor> _descriptors = new();
    private readonly object _enumerateLock = new();

    /// <summary>默认构造（供设计器使用），使用空日志器。</summary>
    public CameraService() : this(NullLogger<CameraService>.Instance) { }

    /// <summary>依赖注入构造。</summary>
    public CameraService(ILogger<CameraService> logger) => _logger = logger;

    // 预览/拍照的格式偏好：唯一硬指标是总像素最高（sensor 全幅）。
    // 设备型号千变万化，不能用固定分辨率或固定比例去套；只按 Width*Height 取最大。
    // 其余（JPEG、4:3、帧率）仅作为总像素相同时的次要排序条件。
    private const double PreferredAspectRatio = 4.0 / 3.0;
    private const int PreferredMaxFps = 30;

    /// <summary>重新编码预览 JPEG 的质量（0-100）。只降质量、不缩放，保持原始分辨率与宽高比。</summary>
    private const int PreviewJpegQuality = 80;

    /// <summary>在后台线程枚举摄像头并缓存设备描述，供后续拍照/预览使用。</summary>
    public Task<IReadOnlyList<CameraInfo>> GetCamerasAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<CameraInfo>>(() =>
        {
            ct.ThrowIfCancellationRequested();

            var devices = new CaptureDevices();
            var entries = new List<(string Id, CaptureDeviceDescriptor Desc, CameraInfo Info)>();
            var skipped = 0;

            // 先本地枚举完成，再一次性写入字典，避免读到半成品
            foreach (var d in devices.EnumerateDescriptors())
            {
                ct.ThrowIfCancellationRequested();

                // Windows 在没有摄像头时，VFW 接口仍会暴露一个名为 "Default" 的伪设备
                // （下拉框里显示 Default / VideoForWindows）。它无法真正打开，必须过滤，
                // 否则会被当成可用摄像头选中，导致拍照按钮误启用、预览失败。
                if (IsVfwDummyDevice(d))
                {
                    skipped++;
                    _logger.LogDebug("跳过 VFW 伪设备：{Name} ({DeviceType})", d.Name, d.DeviceType);
                    continue;
                }

                var id = $"{d.DeviceType}:{d.Name}";
                entries.Add((id, d, new CameraInfo(id, d.Name, d.DeviceType.ToString())));
            }

            var result = new List<CameraInfo>(entries.Count);
            lock (_enumerateLock)
            {
                _descriptors.Clear();
                foreach (var e in entries)
                {
                    _descriptors[e.Id] = e.Desc;
                    result.Add(e.Info);
                }
            }
            _logger.LogInformation("FlashCap 枚举到 {Count} 个摄像头设备（已过滤 {Skipped} 个伪设备）",
                result.Count, skipped);
            return result;
        }, ct);
    }

    /// <summary>
    /// 判断是否为 Windows 无摄像头时 VFW 接口暴露的伪设备。
    /// 该设备名固定为 "Default"（下拉框里显示 Default / VideoForWindows），
    /// 无法真正打开；真实摄像头的名称不会是 "Default"。
    /// </summary>
    private static bool IsVfwDummyDevice(CaptureDeviceDescriptor d)
        => string.Equals(d.Name, "Default", StringComparison.OrdinalIgnoreCase);

    /// <summary>打开摄像头开始持续采集，每帧通过 onFrame 回调投递给调用方。</summary>
    public async Task<IPreviewSession?> StartPreviewAsync(
        string cameraId,
        Action<PreviewFrameBuffer> onFrame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(onFrame);
        ct.ThrowIfCancellationRequested();

        if (!_descriptors.TryGetValue(cameraId, out var descriptor))
        {
            _logger.LogWarning("启动预览失败：未找到摄像头 {CameraId} 的设备描述", cameraId);
            return null;
        }

        // 摄像头格式仍然默认选 sensor 全幅，保证取景与拍照的原始数据一致；
        // 卡顿来自全幅帧本身过大，因此改为在后台降低 JPEG 质量重新编码后再交给 UI，
        // 不做任何缩放，保持原始分辨率和宽高比。
        var characteristics = SelectBestCharacteristics(descriptor);
        _logger.LogInformation("预览 {CameraId} 选用格式 {Characteristics}",
            cameraId, FormatCharacteristics(characteristics));

        var compressor = new PreviewFrameCompressor(onFrame, _logger, PreviewJpegQuality);
        var rawFrameSlot = new LatestRawFrameBuffer();

        // 直接回调（在 FlashCap 采集线程上执行）：
        // 调用方必须保证 onFrame 快速返回、不做耗时操作。
        // 本项目的 ViewModel 里 onFrame 仅做一次引用交换，满足要求。
        void FrameArrived(PixelBufferScope bufferScope)
        {
            try
            {
                var buffer = bufferScope.Buffer;

                // 零拷贝取 FlashCap 内部帧数据，写入池化数组。
                var seg = PixelBufferExtension.ReferImage(buffer);
                if (seg.Array is null || seg.Count == 0) return;

                ReadOnlySpan<byte> data = seg.Array.AsSpan(seg.Offset, seg.Count);
                byte[]? transcoded = null;
                if (!IsJpeg(data))
                {
                    // 未压缩档（YUYV/RGB）：ReferImage 给的是原始像素，UI 无法直接解码。
                    // 回退到 ExtractImage 由 FlashCap 内部编码成 JPEG（这类设备较少，且拍照同样需要）。
                    transcoded = PixelBufferExtension.ExtractImage(buffer);
                    data = transcoded;
                }
                if (data.Length == 0) return;

                // 拍照槽位保存压缩前的全幅原始帧，保证成片画质，且无需二次打开设备。
                rawFrameSlot.Publish(data, buffer.FrameIndex);

                var frame = PreviewFrameBuffer.Rent(buffer.FrameIndex);
                frame.Write(data);
                // 采集线程只做一次拷贝后入队，压缩在后台线程完成，绝不阻塞摄像头。
                if (!compressor.TryEnqueue(frame))
                    _logger.LogTrace("预览帧队列已满，丢弃帧 {FrameIndex}", buffer.FrameIndex);
            }
            catch (Exception ex)
            {
                // 丢一帧无所谓，但保留诊断信息
                _logger.LogDebug(ex, "预览帧处理失败，丢弃该帧");
            }
        }

        CaptureDevice device;
        try
        {
            device = await descriptor.OpenAsync(characteristics, FrameArrived).ConfigureAwait(false);
            await device.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            compressor.Dispose();
            rawFrameSlot.Dispose();
            throw;
        }

        _logger.LogInformation("预览已启动：{CameraId}", cameraId);
        return new PreviewSession(device, _logger, compressor, rawFrameSlot);
    }

    /// <summary>判断字节流是否为 JPEG（FF D8 FF 魔数），决定是否走零拷贝快路径。</summary>
    private static bool IsJpeg(ReadOnlySpan<byte> data)
        => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>把视频格式格式化成便于诊断的简短文本。</summary>
    private static string FormatCharacteristics(VideoCharacteristics c)
    {
        var fps = c.FramesPerSecond.Denominator == 0
            ? 0
            : (double)c.FramesPerSecond.Numerator / c.FramesPerSecond.Denominator;
        return $"{c.Width}x{c.Height} {c.PixelFormat} @ {fps:f1}fps";
    }

    /// <summary>视频格式的像素总数。</summary>
    private static long PixelCount(VideoCharacteristics c) => (long)c.Width * c.Height;

    /// <summary>视频格式的帧率；分母为 0 时按 0 处理。</summary>
    private static double Fps(VideoCharacteristics c) => c.FramesPerSecond.Denominator == 0
        ? 0
        : (double)c.FramesPerSecond.Numerator / c.FramesPerSecond.Denominator;

    /// <summary>
    /// 选择"sensor 全幅"的视频格式。硬指标只有一个：总像素最高。
    /// 1) 按 Width*Height 取最大档（全幅通常是最大分辨率，裁切档像素更少）
    /// 2) 总像素相同时优先 JPEG/MJPG（ExtractImage 直接返回 JPEG 字节，无需内部转码）
    /// 3) 仍相同时优先宽高比更接近 4:3 的档（sensor 原生比例）
    /// 4) 仍相同时优先帧率不超过 30 且更大的（避免 60fps 无谓开销）
    /// </summary>
    /// <param name="descriptor">已枚举到的摄像头描述。</param>
    /// <returns>总像素最高的视频格式。</returns>
    private static VideoCharacteristics SelectBestCharacteristics(CaptureDeviceDescriptor descriptor)
    {
        var chars = descriptor.Characteristics;
        if (chars is null || chars.Length == 0)
            throw new InvalidOperationException("该摄像头没有可用的视频格式");

        return chars
            .OrderByDescending(PixelCount)
            .ThenByDescending(c => c.PixelFormat == PixelFormats.JPEG)
            .ThenBy(c => Math.Abs((double)c.Width / c.Height - PreferredAspectRatio))
            .ThenByDescending(c => Math.Min(Fps(c), PreferredMaxFps))
            .First();
    }

    /// <summary>清空设备描述缓存（预览会话由各自句柄负责释放）。</summary>
    public ValueTask DisposeAsync()
    {
        lock (_enumerateLock)
            _descriptors.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>同步释放入口，供依赖注入容器在应用退出时调用。</summary>
    public void Dispose() => DisposeAsync().GetAwaiter().GetResult();

    /// <summary>
    /// 采集线程与拍照线程之间的最新全幅原始帧槽位：只保留一帧，取走即清空。
    /// 使用池化缓冲避免每帧分配大数组；同一时刻只有一个所有者。
    /// </summary>
    private sealed class LatestRawFrameBuffer : IDisposable
    {
        private readonly object _lock = new();
        private PreviewFrameBuffer? _frame;
        private int _disposed;

        /// <summary>采集线程调用：写入压缩前的最新原始帧，并归还上一帧。</summary>
        public void Publish(ReadOnlySpan<byte> data, long frameIndex)
        {
            if (Volatile.Read(ref _disposed) != 0) return;

            var frame = PreviewFrameBuffer.Rent(frameIndex);
            frame.Write(data);
            PreviewFrameBuffer? stale;
            lock (_lock)
            {
                if (_disposed != 0)
                {
                    stale = frame;
                }
                else
                {
                    stale = _frame;
                    _frame = frame;
                }
            }
            stale?.Dispose();
        }

        /// <summary>拍照线程调用：取走最新一帧并复制成独立数组，随后归还池化缓冲。</summary>
        public byte[]? Take(out long frameIndex)
        {
            PreviewFrameBuffer? frame;
            lock (_lock)
            {
                frame = _frame;
                _frame = null;
            }
            if (frame is null)
            {
                frameIndex = -1;
                return null;
            }
            try
            {
                frameIndex = frame.FrameIndex;
                return frame.Buffer.AsSpan(0, frame.Length).ToArray();
            }
            finally
            {
                frame.Dispose();
            }
        }

        public void Dispose()
        {
            PreviewFrameBuffer? frame;
            lock (_lock)
            {
                if (_disposed != 0) return;
                _disposed = 1;
                frame = _frame;
                _frame = null;
            }
            frame?.Dispose();
        }
    }

    /// <summary>单个摄像头的预览会话，确保设备只被停止和释放一次。</summary>
    private sealed class PreviewSession : IPreviewSession
    {
        private readonly CaptureDevice _device;
        private readonly PreviewFrameCompressor _compressor;
        private readonly LatestRawFrameBuffer _rawFrameSlot;
        private readonly ILogger<CameraService> _logger;
        private int _disposed;

        public PreviewSession(
            CaptureDevice device,
            ILogger<CameraService> logger,
            PreviewFrameCompressor compressor,
            LatestRawFrameBuffer rawFrameSlot)
        {
            _device = device;
            _logger = logger;
            _compressor = compressor;
            _rawFrameSlot = rawFrameSlot;
        }

        public byte[]? TryGetLatestFrame(out long frameIndex)
        {
            var bytes = _rawFrameSlot.Take(out frameIndex);
            if (bytes is not null)
                _logger.LogInformation("从预览会话取帧成功：帧号 {FrameIndex}，{Bytes} 字节", frameIndex, bytes.Length);
            else
                _logger.LogWarning("从预览会话取帧失败：暂无可用帧");
            return bytes;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await _device.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时停止设备失败"); }
            try { _device.Dispose(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时释放设备失败"); }
            // 先停采集再停压缩线程与拍照槽位，避免还有全幅帧在队列中等待处理。
            try { _compressor.Dispose(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览帧压缩器失败"); }
            try { _rawFrameSlot.Dispose(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放拍照原始帧槽位失败"); }
        }
    }
}