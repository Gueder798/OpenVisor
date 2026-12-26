// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace OpenVisor.Services;

/// <summary>
/// 预览帧压缩器：摄像头仍以 sensor 全幅格式采集，这里在后台线程把全幅帧
/// 以更低 JPEG 质量重新编码，再交给 UI。采集线程只做一次拷贝和入队，不参与压缩。
/// </summary>
/// <remarks>
/// 不做任何缩放：保持原始分辨率和宽高比，只降低 JPEG 质量来减小帧体积。
/// 全幅原始数据只用于拍照，因此成片画质不变。
/// </remarks>
internal sealed class PreviewFrameCompressor : IDisposable
{
    // 队列里最多留 2 帧，满了就丢最旧的，保证预览始终跟最新画面且不会堆积延迟。
    private readonly Channel<PreviewFrameBuffer> _queue = Channel.CreateBounded<PreviewFrameBuffer>(
        new BoundedChannelOptions(2)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

    private readonly Action<PreviewFrameBuffer> _onFrame;
    private readonly ILogger _logger;
    private readonly int _quality;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private int _disposed;

    public PreviewFrameCompressor(Action<PreviewFrameBuffer> onFrame, ILogger logger, int quality)
    {
        _onFrame = onFrame ?? throw new ArgumentNullException(nameof(onFrame));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _quality = quality;
        _worker = Task.Run(ProcessAsync, CancellationToken.None);
    }

    /// <summary>采集线程调用：入队一帧全幅原始数据；队列已满或已停止时直接丢弃。</summary>
    public bool TryEnqueue(PreviewFrameBuffer frame)
    {
        if (_cts.IsCancellationRequested)
        {
            frame.Dispose();
            return false;
        }

        if (_queue.Writer.TryWrite(frame)) return true;

        frame.Dispose();
        return false;
    }

    private async Task ProcessAsync()
    {
        try
        {
            await foreach (var raw in _queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                PreviewFrameBuffer? compressed = null;
                try
                {
                    compressed = Compress(raw);
                    _onFrame(compressed);
                    compressed = null;   // 所有权已交给调用方
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "预览帧压缩失败，丢弃该帧");
                }
                finally
                {
                    raw.Dispose();
                    compressed?.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    /// <summary>保持原始分辨率与宽高比，只按指定质量重新编码成 JPEG。</summary>
    private PreviewFrameBuffer Compress(PreviewFrameBuffer raw)
    {
        using var bitmap = SKBitmap.Decode(raw.Buffer.AsSpan(0, raw.Length))
            ?? throw new InvalidOperationException("全幅预览帧解码失败");
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, _quality)
            ?? throw new InvalidOperationException("预览帧 JPEG 编码失败");

        var bytes = encoded.ToArray();
        var output = PreviewFrameBuffer.Rent(raw.FrameIndex);
        try
        {
            output.Write(bytes);
            _logger.LogTrace("预览帧 JPEG 重编码：{Width}×{Height} {SrcBytes}B → {DstBytes}B（质量 {Quality}）",
                bitmap.Width, bitmap.Height, raw.Length, bytes.Length, _quality);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cts.Cancel();
        _queue.Writer.TryComplete();

        // 丢弃还没处理的全幅帧，避免停止预览后继续解压缩。
        while (_queue.Reader.TryRead(out var pending))
            pending.Dispose();

        try
        {
            _worker.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "等待预览帧压缩线程退出时发生异常");
        }
        finally
        {
            _cts.Dispose();
        }
    }
}
