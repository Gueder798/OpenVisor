// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor.Services;

/// <summary>摄像头抽象信息（与 FlashCap 解耦）。</summary>
public sealed record CameraInfo(string Id, string Name, string DeviceType);

/// <summary>
/// 摄像头服务抽象：枚举设备、单帧拍照与实时预览，供视图模型依赖注入。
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
    /// 打开指定摄像头抓取一帧图像。
    /// </summary>
    /// <param name="cameraId">摄像头 Id。</param>
    /// <param name="timeout">等待图像的超时时间。</param>
    /// <param name="ct">用于取消拍照的令牌。</param>
    /// <returns>图像字节；超时未取得画面时返回 null。</returns>
    Task<byte[]?> CaptureAsync(string cameraId, TimeSpan timeout, CancellationToken ct = default);

    /// <summary>
    /// 开始实时预览。onFrame 在 FlashCap 采集线程里同步触发，
    /// 回调里必须尽快返回（建议只做一次引用交换，不要阻塞）。
    /// 每帧缓冲区来自对象池，接收方用完后必须 Dispose 归还；同一帧同一时刻只有一个所有者。
    /// 返回的 session 在 DisposeAsync 时停止采集并释放设备。
    /// 返回 null 表示无法启动（找不到设备/无可用格式）。
    /// </summary>
    /// <param name="cameraId">摄像头 Id。</param>
    /// <param name="onFrame">帧到达回调，在采集线程同步触发，须尽快返回并负责归还帧缓冲。</param>
    /// <param name="ct">用于取消启动的令牌。</param>
    /// <returns>预览会话；无法启动时返回 null。</returns>
    Task<IPreviewSession?> StartPreviewAsync(
        string cameraId,
        Action<PreviewFrameBuffer> onFrame,
        CancellationToken ct = default);
}

/// <summary>
/// 实时预览会话句柄：释放时停止采集并关闭摄像头设备。
/// </summary>
public interface IPreviewSession : IAsyncDisposable
{
}