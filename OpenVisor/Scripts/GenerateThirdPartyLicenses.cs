// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

/// <summary>
/// 构建时从 NuGet 依赖生成第三方许可清单（JSON 资源）。
/// 纯 C# MSBuild 内联任务：仅依赖 SDK 自带的 RoslynCodeTaskFactory，不依赖 PowerShell 或额外 NuGet 包。
/// </summary>
public sealed class GenerateThirdPartyLicensesTask : Task
{
    /// <summary>obj/project.assets.json 路径。</summary>
    [Required] public string AssetsFile { get; set; } = "";

    /// <summary>输出 JSON 路径。</summary>
    [Required] public string OutputPath { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            if (!File.Exists(AssetsFile))
            {
                Log.LogError("找不到 {0}，请先执行 dotnet restore。", AssetsFile);
                return false;
            }

            // 极简 JSON 解析：MSBuild 内联任务默认不引用 System.Text.Json，故自行解析。
            var root = JsonParser.Parse(File.ReadAllText(AssetsFile)) as Dictionary<string, object>;
            if (root == null)
            {
                Log.LogError("无法解析 {0}。", AssetsFile);
                return false;
            }

            var packageFolders = new List<string>();
            if (root.TryGetValue("packageFolders", out var pf) && pf is Dictionary<string, object> folderObj)
            {
                foreach (var key in folderObj.Keys) packageFolders.Add(key);
            }

            var items = new List<LibraryItem>();
            if (root.TryGetValue("libraries", out var libs) && libs is Dictionary<string, object> libsObj)
            {
                foreach (var kv in libsObj)
                {
                    var info = kv.Value as Dictionary<string, object>;
                    if (info == null) continue;
                    if (!info.TryGetValue("type", out var typeValue) ||
                        !string.Equals(typeValue as string, "package", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!info.TryGetValue("path", out var pathValue) || pathValue == null) continue;

                    string relativePath = (pathValue as string) ?? "";
                    if (relativePath.Length == 0) continue;

                    string license = "Unknown";
                    foreach (var folder in packageFolders)
                    {
                        string packageDir = Path.Combine(folder, relativePath.Replace('/', Path.DirectorySeparatorChar));
                        if (!Directory.Exists(packageDir)) continue;

                        string[] nuspecs = Directory.GetFiles(packageDir, "*.nuspec");
                        if (nuspecs.Length == 0) continue;

                        license = GetLicenseExpression(nuspecs[0]);
                        break;
                    }

                    string[] parts = kv.Key.Split('/');
                    items.Add(new LibraryItem
                    {
                        Name = parts[0],
                        Version = parts.Length > 1 ? parts[1] : "",
                        License = license
                    });
                }
            }

            items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            var sb = new StringBuilder();
            sb.AppendLine("[");
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                sb.Append("  { \"name\": ").Append(JsonString(item.Name))
                  .Append(", \"version\": ").Append(JsonString(item.Version))
                  .Append(", \"license\": ").Append(JsonString(item.License)).Append(" }");
                if (i < items.Count - 1) sb.Append(',');
                sb.AppendLine();
            }
            sb.AppendLine("]");

            string outDir = Path.GetDirectoryName(OutputPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            File.WriteAllText(OutputPath, sb.ToString(), new UTF8Encoding(false));

            Log.LogMessage(MessageImportance.Normal, "已生成第三方许可清单：{0}（{1} 个库）", OutputPath, items.Count);
            return true;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, true);
            return false;
        }
    }

    /// <summary>从包的 .nuspec 提取许可证：优先 SPDX 表达式，兼容 licenseUrl 与 type="file"。</summary>
    private static string GetLicenseExpression(string nuspecPath)
    {
        try
        {
            XDocument doc = XDocument.Load(nuspecPath);
            XElement root = doc.Root;
            if (root == null) return "Unknown";

            XNamespace ns = root.Name.Namespace;
            XElement metadata = root.Element(ns + "metadata");
            if (metadata == null) return "Unknown";

            XElement license = metadata.Element(ns + "license");
            if (license != null)
            {
                string type = (string)license.Attribute("type") ?? "";
                string text = license.Value.Trim();
                if (text.Length > 0)
                {
                    if (string.Equals(type, "expression", StringComparison.OrdinalIgnoreCase))
                        return text;

                    if (string.Equals(type, "file", StringComparison.OrdinalIgnoreCase))
                    {
                        string packageDir = Path.GetDirectoryName(nuspecPath);
                        string licenseFile = Path.Combine(packageDir, text.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(licenseFile))
                        {
                            string body = File.ReadAllText(licenseFile);
                            string detected = DetectLicense(body);
                            if (detected != null) return detected;

                            foreach (string raw in body.Split('\n'))
                            {
                                string line = raw.Trim();
                                if (line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                                    return line;
                            }
                        }
                        return "见包内许可文件 (" + text + ")";
                    }

                    return text;
                }
            }

            string licenseUrl = (string)metadata.Element(ns + "licenseUrl");
            if (!string.IsNullOrWhiteSpace(licenseUrl))
            {
                Match match = Regex.Match(licenseUrl, @"licenses\.nuget\.org/([^/]+)", RegexOptions.IgnoreCase);
                return match.Success ? match.Groups[1].Value : licenseUrl;
            }

            string projectUrl = (string)metadata.Element(ns + "projectUrl");
            if (!string.IsNullOrWhiteSpace(projectUrl))
                return "详见项目主页 (" + projectUrl + ")";

            return "Unknown";
        }
        catch
        {
            return "Unknown";
        }
    }

    /// <summary>从许可文件正文识别常见协议。</summary>
    private static string DetectLicense(string body)
    {
        if (Regex.IsMatch(body, @"Apache License\s*[\r\n]*\s*Version\s*2\.0", RegexOptions.IgnoreCase))
            return "Apache-2.0";
        if (body.IndexOf("Mozilla Public License Version 2.0", StringComparison.OrdinalIgnoreCase) >= 0)
            return "MPL-2.0";
        if (body.IndexOf("Redistribution and use in source and binary forms", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            if (body.IndexOf("Neither the name", StringComparison.OrdinalIgnoreCase) >= 0)
                return "BSD-3-Clause";
            return "BSD-2-Clause";
        }

        Match spdx = Regex.Match(body, @"SPDX-License-Identifier:\s*([A-Za-z0-9.+-]+)", RegexOptions.IgnoreCase);
        return spdx.Success ? spdx.Groups[1].Value : null;
    }

    /// <summary>转义为 JSON 字符串字面量。</summary>
    private static string JsonString(string value)
    {
        if (value == null) return "null";

        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private sealed class LibraryItem
    {
        public string Name;
        public string Version;
        public string License;
    }

    /// <summary>极简 JSON 解析器：支持 project.assets.json 所需的对象/数组/字符串/数字/布尔/null。</summary>
    private sealed class JsonParser
    {
        private readonly string _text;
        private int _position;

        private JsonParser(string text) { _text = text; }

        public static object Parse(string text)
        {
            var parser = new JsonParser(text);
            parser.SkipWhitespace();
            object value = parser.ParseValue();
            parser.SkipWhitespace();
            return value;
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position])) _position++;
        }

        private object ParseValue()
        {
            SkipWhitespace();
            if (_position >= _text.Length) return null;

            char c = _text[_position];
            if (c == '{') return ParseObject();
            if (c == '[') return ParseArray();
            if (c == '"') return ParseString();
            if (c == 't') { Expect("true"); return true; }
            if (c == 'f') { Expect("false"); return false; }
            if (c == 'n') { Expect("null"); return null; }
            return ParseNumber();
        }

        private Dictionary<string, object> ParseObject()
        {
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            _position++; // {
            SkipWhitespace();
            if (_position < _text.Length && _text[_position] == '}') { _position++; return result; }

            while (_position < _text.Length)
            {
                SkipWhitespace();
                string key = ParseString();
                SkipWhitespace();
                if (_position < _text.Length && _text[_position] == ':') _position++;
                result[key] = ParseValue();

                SkipWhitespace();
                if (_position < _text.Length && _text[_position] == ',') { _position++; continue; }
                if (_position < _text.Length && _text[_position] == '}') { _position++; break; }
                break;
            }
            return result;
        }

        private List<object> ParseArray()
        {
            var result = new List<object>();
            _position++; // [
            SkipWhitespace();
            if (_position < _text.Length && _text[_position] == ']') { _position++; return result; }

            while (_position < _text.Length)
            {
                result.Add(ParseValue());
                SkipWhitespace();
                if (_position < _text.Length && _text[_position] == ',') { _position++; continue; }
                if (_position < _text.Length && _text[_position] == ']') { _position++; break; }
                break;
            }
            return result;
        }

        private string ParseString()
        {
            SkipWhitespace();
            if (_position >= _text.Length || _text[_position] != '"')
                throw new InvalidDataException("JSON 字符串解析失败，位置 " + _position);
            _position++;

            var sb = new StringBuilder();
            while (_position < _text.Length)
            {
                char c = _text[_position++];
                if (c == '"') break;
                if (c != '\\') { sb.Append(c); continue; }
                if (_position >= _text.Length) break;

                char escape = _text[_position++];
                switch (escape)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_position + 4 <= _text.Length)
                        {
                            string hex = _text.Substring(_position, 4);
                            _position += 4;
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                sb.Append((char)code);
                        }
                        break;
                    default: sb.Append(escape); break;
                }
            }
            return sb.ToString();
        }

        private void Expect(string token)
        {
            if (_position + token.Length > _text.Length ||
                string.CompareOrdinal(_text, _position, token, 0, token.Length) != 0)
                throw new InvalidDataException("JSON 标记解析失败：" + token);
            _position += token.Length;
        }

        private object ParseNumber()
        {
            int start = _position;
            while (_position < _text.Length &&
                   (char.IsDigit(_text[_position]) || _text[_position] == '-' || _text[_position] == '+' ||
                    _text[_position] == '.' || _text[_position] == 'e' || _text[_position] == 'E'))
                _position++;

            string token = _text.Substring(start, _position - start);
            return double.TryParse(token, NumberStyles.Any, CultureInfo.InvariantCulture, out double value)
                ? (object)value
                : token;
        }
    }
}
