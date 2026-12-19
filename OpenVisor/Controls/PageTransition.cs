// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Animation;
using Avalonia.Rendering.Composition;
using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace OpenVisor.Controls;

/// <summary>
/// 页面切换动画：新页面淡入并从下往上位移，旧页面立即隐藏。
/// </summary>
public class PageTransition : IPageTransition
{
    /// <summary>动画时长</summary>
    public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>起始的垂直偏移量（像素），越大“从下往上”的感觉越强</summary>
    public double OffsetY { get; set; } = 40;

    /// <summary>
    /// 执行页面切换动画。
    /// </summary>
    /// <param name="from">即将离开的页面，可为 null。</param>
    /// <param name="to">即将进入的页面，为 null 时直接返回。</param>
    /// <param name="forward">导航方向；当前动画不区分前进与后退。</param>
    /// <param name="cancellationToken">取消动画等待的令牌。</param>
    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (to == null) return;

        // 旧页面：立即消失，不参与动画
        if (from != null)
        {
            from.IsVisible = false;
            from.Opacity = 0;
            from.RenderTransform = null;
        }

        // 新页面：先确保可见、状态正常
        to.IsVisible = true;
        to.Opacity = 1;
        to.RenderTransform = null;

        // 等一帧，确保布局完成，控件已附加到视觉树
        await Task.Yield();

        var visual = ElementComposition.GetElementVisual(to);
        if (visual == null)
        {
            // 兜底：无法获取 Composition 视觉对象，直接显示
            to.Opacity = 1;
            return;
        }

        var compositor = visual.Compositor;

        // 透明度动画：0 -> 1
        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f);
        opacityAnim.Duration = Duration;

        // 位移动画：OffsetY -> 0
        var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
        offsetAnim.InsertKeyFrame(0f, new Vector3(0f, (float)OffsetY, 0f));
        offsetAnim.InsertKeyFrame(1f, new Vector3(0f, 0f, 0f));
        offsetAnim.Duration = Duration;

        // 启动动画（Composition 会自动以动画优先级设置属性）
        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Offset", offsetAnim);

        // 等待动画完成
        try
        {
            await Task.Delay(Duration, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // 被取消，跳过后面的清理
            return;
        }

        // 清理：恢复最终状态，避免影响下次切换
        visual.Offset = new Vector3(0f, 0f, 0f);
        visual.Opacity = 1f;
    }
}