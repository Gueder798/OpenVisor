// SPDX-License-Identifier: GPL-3.0-or-later
using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenVisor.ViewModels;

/// <summary>
/// 视图模型基类：继承 <see cref="ObservableObject"/>，为所有 ViewModel 提供统一的属性变更通知能力。
/// </summary>
public abstract class ViewModelBase : ObservableObject
{
}
