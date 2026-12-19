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
public sealed class CameraService : ICameraService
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

    /// <summary>在后台线程枚举摄像头并缓存设备描述，供后续拍照/预览使用。</summary>
    public Task<IReadOnlyList<CameraInfo>> GetCamerasAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<CameraInfo>>(() =>
        {
            ct.ThrowIfCancellationRequested();

            var devices = new CaptureDevices();
            var entries = new List<(string Id, CaptureDeviceDescriptor Desc, CameraInfo Info)>();

            // 先本地枚举完成，再一次性写入字典，避免读到半成品
            foreach (var d in devices.EnumerateDescriptors())
            {
                ct.ThrowIfCancellationRequested();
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
            _logger.LogInformation("FlashCap 枚举到 {Count} 个摄像头设备", result.Count);
            return result;
        }, ct);
    }

    /// <summary>打开指定摄像头抓取一帧，超时返回 null；无论成功与否都会释放设备。</summary>
    public async Task<byte[]?> CaptureAsync(string cameraId, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!_descriptors.TryGetValue(cameraId, out var descriptor))
        {
            _logger.LogWarning("拍照失败：未找到摄像头 {CameraId} 的设备描述", cameraId);
            throw new InvalidOperationException($"未找到摄像头：{cameraId}");
        }

        ct.ThrowIfCancellationRequested();

        var characteristics = SelectBestCharacteristics(descriptor);
        _logger.LogDebug("拍照选用格式 {Characteristics}", FormatCharacteristics(characteristics));

        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        CaptureDevice? device = null;

        try
        {
            void OnFrame(PixelBufferScope bufferScope)
            {
                try
                {
                    var bytes = bufferScope.Buffer.ExtractImage();
                    if (bytes is { Length: > 0 })
                        tcs.TrySetResult(bytes);
                }
                catch (Exception ex)
                {
                    // 单帧异常忽略，交由超时结束
                    _logger.LogDebug(ex, "抓帧回调提取图像失败，等待下一帧或超时");
                }
            }

            device = await descriptor.OpenAsync(characteristics, OnFrame, ct).ConfigureAwait(false);
            await device.StartAsync().ConfigureAwait(false);

            try
            {
                var bytes = await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
                _logger.LogInformation("抓帧成功：{CameraId}，{Bytes} 字节", cameraId, bytes.Length);
                return bytes;
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("抓帧超时：{CameraId}，超时 {Timeout}", cameraId, timeout);
                return null;
            }
        }
        finally
        {
            if (device is not null)
            {
                try { await device.StopAsync().ConfigureAwait(false); }
                catch (Exception ex) { _logger.LogDebug(ex, "拍照后停止设备失败"); }
                try { device.Dispose(); }
                catch (Exception ex) { _logger.LogDebug(ex, "拍照后释放设备失败"); }
            }
        }
    }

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

        var characteristics = SelectBestCharacteristics(descriptor);
        _logger.LogDebug("预览 {CameraId} 选用格式 {Characteristics}", cameraId, FormatCharacteristics(characteristics));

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

                var frame = PreviewFrameBuffer.Rent(buffer.FrameIndex);
                frame.Write(data);
                onFrame(frame);
            }
            catch (Exception ex)
            {
                // 丢一帧无所谓，但保留诊断信息
                _logger.LogDebug(ex, "预览帧处理失败，丢弃该帧");
            }
        }

        var device = await descriptor.OpenAsync(characteristics, FrameArrived).ConfigureAwait(false);
        await device.StartAsync().ConfigureAwait(false);
        _logger.LogInformation("预览已启动：{CameraId}", cameraId);

        return new PreviewSession(device, _logger);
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

        double Fps(VideoCharacteristics c) => c.FramesPerSecond.Denominator == 0
            ? 0
            : (double)c.FramesPerSecond.Numerator / c.FramesPerSecond.Denominator;

        return chars
            .OrderByDescending(c => (long)c.Width * c.Height)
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

    /// <summary>单个摄像头的预览会话，确保设备只被停止和释放一次。</summary>
    private sealed class PreviewSession : IPreviewSession
    {
        private readonly CaptureDevice _device;
        private readonly ILogger<CameraService> _logger;
        private int _disposed;

        public PreviewSession(CaptureDevice device, ILogger<CameraService> logger)
        {
            _device = device;
            _logger = logger;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await _device.StopAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时停止设备失败"); }
            try { _device.Dispose(); }
            catch (Exception ex) { _logger.LogDebug(ex, "释放预览会话时释放设备失败"); }
        }
    }
}