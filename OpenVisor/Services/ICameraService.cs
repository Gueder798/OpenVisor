// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor.Services;

/// <summary>摄像头抽象信息（与 FlashCap 解耦）。</summary>
public sealed record CameraInfo(string Id, string Name, string DeviceType);

/// <summary>
/// 摄像头服务抽象：枚举设备与实时预览，供视图模型依赖注入。
/// </summary>
public interface ICameraService : IAsyncDisposable
{
    /// <summary>
    /// 枚举可用摄像头并刷新内部设备描述表。
    /// </summary>
    /// <param name="ct">用于取消枚举的令牌。</param>
    /// <returns>摄像头信息列表。</returns>
    Task<IReadOnlyList<CameraInfo>> GetCamerasAsync(CancellationToken ct = default);

    /// <summary>
    /// 开始实时预览。onFrame 在预览帧压缩线程里同步触发，
    /// 回调里必须尽快返回（建议只做一次引用交换，不要阻塞）。
    /// 每帧缓冲区来自对象池，接收方用完后必须 Dispose 归还；同一帧同一时刻只有一个所有者。
    /// 返回的 session 在 DisposeAsync 时停止采集并释放设备。
    /// 返回 null 表示无法启动（找不到设备/无可用格式）。
    /// </summary>
    /// <param name="cameraId">摄像头 Id。</param>
    /// <param name="onFrame">帧到达回调，须尽快返回并负责归还帧缓冲。</param>
    /// <param name="ct">用于取消启动的令牌。</param>
    /// <returns>预览会话；无法启动时返回 null。</returns>
    Task<IPreviewSession?> StartPreviewAsync(
        string cameraId,
        Action<PreviewFrameBuffer> onFrame,
        CancellationToken ct = default);
}

/// <summary>
/// 实时预览会话句柄：提供从同一会话取帧拍照的能力，释放时停止采集并关闭摄像头设备。
/// </summary>
public interface IPreviewSession : IAsyncDisposable
{
    /// <summary>
    /// 取出最新一帧未经预览压缩的全幅原始图像；取走即清空。
    /// 没有可用帧时返回 null，绝不重新打开摄像头设备。
    /// </summary>
    /// <param name="frameIndex">帧号，便于诊断；无帧时为 -1。</param>
    /// <returns>独立的 JPEG/原始帧字节数组；调用方独占所有权。</returns>
    byte[]? TryGetLatestFrame(out long frameIndex);
}