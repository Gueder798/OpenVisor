// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia.Markup.Xaml;
using System;

namespace OpenVisor.Helpers.Icons;

/// <summary>
/// 返回 Glyph 字符串，可塞进任何 Text / Content / string 属性。
/// 用法: Text="{icons:Glyph AddFilled}"
/// </summary>
public class Glyph : MarkupExtension
{
    /// <summary>要显示的图标类型。</summary>
    public FluentIconKind Icon { get; set; }

    /// <summary>创建未指定图标的扩展实例。</summary>
    public Glyph() { }

    /// <summary>创建显示指定图标的扩展实例。</summary>
    public Glyph(FluentIconKind icon) => Icon = icon;

    /// <summary>XAML 解析时返回 <see cref="Icon"/> 对应的字形字符串。</summary>
    public override object ProvideValue(IServiceProvider serviceProvider)
        => Icon.GetGlyph();
}