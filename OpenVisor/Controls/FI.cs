// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia.Markup.Xaml;
using FluentAvalonia.UI.Controls;
using OpenVisor.Helpers.Icons;
using System;

namespace OpenVisor.Controls;

/// <summary>
/// 图标快捷扩展。
/// XAML 用法: IconSource="{controls:FI Icon=AddFilled, Size=24}"
/// C#   用法: FI.Create(FluentIconKind.AddFilled)
/// </summary>
public class FI : MarkupExtension
{
    /// <summary>要显示的图标类型。</summary>
    public FluentIconKind Icon { get; set; }

    /// <summary>图标字号（像素），默认 20。</summary>
    public double Size { get; set; } = 20;

    /// <summary>创建未指定图标的扩展实例。</summary>
    public FI() { }

    /// <summary>创建显示指定图标的扩展实例。</summary>
    public FI(FluentIconKind icon) => Icon = icon;

    /// <summary>XAML 解析时返回按 <see cref="Icon"/> 与 <see cref="Size"/> 配置好的图标源。</summary>
    public override object ProvideValue(IServiceProvider serviceProvider)
        => Create(Icon, Size);

    /// <summary>
    /// 供 C# 代码直接调用，返回一个已配置好的 FontIconSource。
    /// </summary>
    public static FAFontIconSource Create(FluentIconKind icon, double size = 20)
        => new FAFontIconSource
        {
            FontFamily = FluentFonts.Resizable,
            Glyph = icon.GetGlyph(),
            FontSize = size
        };
}