// SPDX-License-Identifier: GPL-3.0-or-later
// Helpers/ScreenshotHelper.cs
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace OpenVisor.Helpers;

/// <summary>
/// 截图辅助：把 Avalonia 控件渲染为内存位图。
/// </summary>
public static class ScreenshotHelper
{
    /// <summary>
    /// 把指定控件渲染为 RenderTargetBitmap（内存位图）。
    /// </summary>
    /// <param name="target">要渲染的控件。</param>
    /// <returns>包含控件当前视觉内容的位图。</returns>
    public static RenderTargetBitmap Capture(Control target)
    {
        var pixelSize = new PixelSize(
            (int)target.Bounds.Width,
            (int)target.Bounds.Height);

        var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96, 96));

        // 如果控件不在可视化树中，需要手动 Measure/Arrange
        // 你的 Grid 已经在窗口里，通常可以跳过，但写上更稳
        target.Measure(new Size(target.Bounds.Width, target.Bounds.Height));
        target.Arrange(new Rect(target.Bounds.Size));

        bitmap.Render(target);
        return bitmap;
    }
}