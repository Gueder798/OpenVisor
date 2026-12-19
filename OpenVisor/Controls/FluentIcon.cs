// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls;
using OpenVisor.Helpers.Icons;

namespace OpenVisor.Controls;

/// <summary>
/// 裸用的 Fluent 图标控件，继承自 TextBlock。
/// 只依赖 Avalonia 核心，不依赖 FluentAvalonia。
/// 通过 FontSize 缩放，图标名有 IDE 补全。
/// </summary>
public class FluentIcon : TextBlock
{
    /// <summary>图标类型依赖属性。</summary>
    public static readonly StyledProperty<FluentIconKind> IconProperty =
        AvaloniaProperty.Register<FluentIcon, FluentIconKind>(nameof(Icon));

    /// <summary>要显示的 Fluent 图标；变更时自动刷新文本字形。</summary>
    public FluentIconKind Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>注册属性变更处理，使图标切换时同步更新字形。</summary>
    static FluentIcon()
    {
        IconProperty.Changed.AddClassHandler<FluentIcon>((c, _) => c.Update());
    }

    /// <summary>创建图标控件，默认使用可缩放 Fluent 图标字体、字号 20。</summary>
    public FluentIcon()
    {
        FontFamily = FluentFonts.Resizable;
        if (double.IsNaN(FontSize) || FontSize <= 0)
            FontSize = 20;
    }

    /// <summary>把当前图标类型解析为对应的 Unicode 字形并写入 <see cref="TextBlock.Text"/>。</summary>
    private void Update()
    {
        Text = Icon.GetGlyph();
    }
}