// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Buffers;
using System.Collections.Concurrent;

namespace OpenVisor.Services;

/// <summary>
/// 预览帧缓冲区：大 byte[] 来自 <see cref="ArrayPool{T}"/>，对象本身也池化。
/// 稳定态下每帧零分配，避免高帧率预览持续触发 GC。
/// </summary>
/// <remarks>
/// 所有权：从池取出后由持有者负责 <see cref="Dispose"/> 归还；
/// 归还后 Buffer/Length 归池中其他帧复用，不得再访问。
/// 采集线程写入 → 发布给 UI 线程 → UI 解码完归还，同一时刻只有一个所有者。
/// </remarks>
public sealed class PreviewFrameBuffer : IDisposable
{
    // 全幅 JPEG 一般 1~3MB；8MB 以内的数组才进池，超大帧直接分配以免撑爆池。
    private const int MaxPooledArray = 8 * 1024 * 1024;
    private static readonly ArrayPool<byte> ArrayPool = ArrayPool<byte>.Create(MaxPooledArray, 24);
    private static readonly ConcurrentBag<PreviewFrameBuffer> ObjectPool = new();

    private byte[]? _buffer;
    private bool _disposed;

    /// <summary>帧数据缓冲区；有效内容仅前 <see cref="Length"/> 字节。</summary>
    public byte[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(PreviewFrameBuffer));

    /// <summary>本帧有效字节数。</summary>
    public int Length { get; private set; }

    /// <summary>FlashCap 单调递增帧号，用于 UI 线程去重（不依赖引用）。</summary>
    public long FrameIndex { get; private set; }

    private PreviewFrameBuffer() { }

    /// <summary>从对象池取一个帧缓冲，并设置帧号。</summary>
    internal static PreviewFrameBuffer Rent(long frameIndex)
    {
        if (!ObjectPool.TryTake(out var frame))
            frame = new PreviewFrameBuffer();
        frame.FrameIndex = frameIndex;
        frame._disposed = false;
        return frame;
    }

    /// <summary>把帧数据写入缓冲区；容量不足时换一个更大的池化数组。</summary>
    internal void Write(ReadOnlySpan<byte> data)
    {
        if (_buffer is null || _buffer.Length < data.Length)
        {
            if (_buffer is not null)
                ReturnArray(_buffer);
            _buffer = RentArray(data.Length);
        }
        data.CopyTo(_buffer);
        Length = data.Length;
    }

    /// <summary>归还缓冲区与对象本身；可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_buffer is not null)
        {
            ReturnArray(_buffer);
            _buffer = null;
        }
        Length = 0;
        ObjectPool.Add(this);
    }

    private static byte[] RentArray(int size)
        => size <= MaxPooledArray ? ArrayPool.Rent(size) : new byte[size];

    private static void ReturnArray(byte[] array)
    {
        if (array.Length <= MaxPooledArray)
            ArrayPool.Return(array, clearArray: false);
    }
}
