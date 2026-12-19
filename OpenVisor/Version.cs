// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace OpenVisor
{
    /// <summary>
    /// 应用版本：通过反射获取当前应用的版本号
    /// </summary>
    public static class Version
    {
        /// <summary>
        /// 获取当前应用的版本号
        /// </summary>
        /// <returns>如果成功获取，返回版本号；否则返回0.0.1</returns>
        public static string GetAppVersion()
        {
            var asm = Assembly.GetExecutingAssembly();
            string informalVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                                        ?? asm.GetName().Version?.ToString()
                                        ?? "0.0.1";
            return informalVersion;
        }
    }
}
