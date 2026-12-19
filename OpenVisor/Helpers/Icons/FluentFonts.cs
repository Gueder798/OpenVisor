// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia.Media;

namespace OpenVisor.Helpers.Icons;

/// <summary>
/// 字体家族集中定义，避免多处重复写 URI。
/// Resizable 版本只有一个字体文件，同时包含 Filled 与 Regular 字形。
/// </summary>
internal static class FluentFonts
{
    /// <summary>当前程序集名，用于拼接 avares 字体资源 URI。</summary>
    private static readonly string AssemblyName =
        typeof(FluentFonts).Assembly.GetName().Name!;

    /// <summary>Resizable 字体家族（Filled + Regular 字形共用）。</summary>
    public static readonly FontFamily Resizable = new(
        $"avares://{AssemblyName}/Assets/Fonts/Icons#FluentSystemIcons-Resizable");
}