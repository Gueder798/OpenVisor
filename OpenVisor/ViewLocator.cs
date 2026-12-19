// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using OpenVisor.ViewModels;
using System;
using System.Diagnostics.CodeAnalysis;

namespace OpenVisor;

/// <summary>
/// Given a view model, returns the corresponding view if possible.
/// </summary>
[RequiresUnreferencedCode(
    "Default implementation of ViewLocator involves reflection which may be trimmed away.",
    Url = "https://docs.avaloniaui.net/docs/concepts/view-locator")]
public class ViewLocator : IDataTemplate
{
    /// <summary>
    /// 根据视图模型实例按命名约定查找并创建对应视图；找不到类型时返回提示文本。
    /// </summary>
    /// <param name="param">视图模型实例。</param>
    /// <returns>匹配到的视图控件，或显示“Not Found”的提示文本；参数为 null 时返回 null。</returns>
    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        var name = param.GetType().FullName!.Replace("ViewModel", "View", StringComparison.Ordinal);
        var type = Type.GetType(name);

        if (type != null)
        {
            return (Control)Activator.CreateInstance(type)!;
        }

        return new TextBlock { Text = "Not Found: " + name };
    }

    /// <summary>
    /// 判断给定数据是否为需要本模板解析的视图模型。
    /// </summary>
    /// <param name="data">待判断的数据。</param>
    /// <returns>数据是 <see cref="ViewModelBase"/> 时返回 true。</returns>
    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
