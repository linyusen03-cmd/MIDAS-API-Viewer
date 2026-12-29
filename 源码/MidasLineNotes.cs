using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal static class MidasLineNotes
{
    private static readonly Regex JsonProperty = new Regex(@"(?<!\\)""(?<name>[\w.-]+)""\s*:");
    private static readonly Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "message", "MIDAS 返回的执行消息" },
        { "error", "MIDAS 报告的错误" },
        { "Assign", "要写入 MIDAS 的数据" },
        { "UNIT", "模型的单位设置" },
        { "FORCE", "力的单位" },
        { "DIST", "长度单位" },
        { "HEAT", "热量单位" },
        { "TEMPER", "温度单位" },
        { "NODE", "节点数据" },
        { "X", "X 坐标" },
        { "Y", "Y 坐标" },
        { "Z", "Z 坐标" },
        { "ELEM", "单元数据" },
        { "MATL", "材料数据" },
        { "SECT", "截面数据" },
        { "CONS", "支座约束数据" },
        { "STLD", "静力荷载工况" },
        { "PROJECTSTATUS", "当前模型的项目统计" },
        { "HEAD", "表格的列名" },
        { "DATA", "表格的数据行" }
    };
    private static readonly Dictionary<string, string> Sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "*VERSION", "文件版本" },
        { "*PRODUCT-SOLVER-TYPE", "求解器类型" },
        { "*UNIT", "模型单位设置" },
        { "*STRUCTYPE", "结构分析设置" },
        { "*REBAR-MATL-CODE", "钢筋材料规范和代号" },
        { "*GRIDLINE", "线轴网定义从这里开始" },
        { "*NODE", "节点定义" },
        { "*ELEMENT", "单元定义" },
        { "*MATERIAL", "材料定义" },
        { "*SECTION", "截面定义" },
        { "*ENDDATA", "模型数据结束" }
    };
    private static readonly Dictionary<string, string> GridFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "NAME", "轴网名称" },
        { "X", "各轴线的 X 坐标，轴线平行于 Y 方向" },
        { "Y", "各轴线的 Y 坐标，轴线平行于 X 方向" },
        { "AXIS_ANGLE", "X、Y 两组轴线的角度参数" },
        { "ORIGIN_POS", "轴网原点的 X、Y 坐标" }
    };

    internal static string Request(ApiCall call, string body)
    {
        if (call == null)
            return "";

        var output = new StringBuilder();
        AddLine(output, call.Method + " " + (call.Path ?? ""), call.Purpose);
        if (!String.IsNullOrEmpty(call.RequestContentType))
            AddLine(output, "Content-Type: " + call.RequestContentType, "告诉 MIDAS 如何解析正文");
        output.AppendLine();

        string argumentNote = "指定传给这个命令的参数";
        string route = (call.Path ?? "").Split('?')[0].TrimEnd('/').ToUpperInvariant();
        if (route.EndsWith("/EXPORTMXT") || route.EndsWith("/EXPORT") || route.EndsWith("/SAVEAS"))
            argumentNote = "指定导出文件的写入路径";
        if (route.EndsWith("/IMPORTMXT") || route.EndsWith("/IMPORT") || route.EndsWith("/OPEN"))
            argumentNote = "指定 MIDAS 要读取的文件路径";
        output.Append(Json(body, argumentNote));
        return output.ToString();
    }

    internal static string FormatJson(string text)
    {
        if (String.IsNullOrEmpty(text))
            return text ?? "";

        string trimmed = text.Trim();
        if (!(trimmed.StartsWith("{") || trimmed.StartsWith("[")))
            return text;

        var output = new StringBuilder(trimmed.Length + 64);
        int indent = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (inString)
            {
                output.Append(c);
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == '"')
                    inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                output.Append(c);
            }
            else if (c == '{' || c == '[')
            {
                output.Append(c);
                int next = SkipWhitespace(trimmed, i + 1);
                char close = c == '{' ? '}' : ']';
                if (next < trimmed.Length && trimmed[next] == close)
                {
                    output.Append(close);
                    i = next;
                }
                else
                {
                    indent++;
                    output.AppendLine().Append(' ', indent * 2);
                }
            }
            else if (c == '}' || c == ']')
            {
                if (indent > 0)
                    indent--;
                output.AppendLine().Append(' ', indent * 2).Append(c);
            }
            else if (c == ',')
            {
                output.Append(',').AppendLine().Append(' ', indent * 2);
            }
            else if (c == ':')
            {
                output.Append(": ");
            }
            else if (!Char.IsWhiteSpace(c))
            {
                output.Append(c);
            }
        }

        return inString ? text : output.ToString();
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && Char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    internal static string Json(string text, string argumentNote = "指定接口的命令参数")
    {
        if (String.IsNullOrEmpty(text))
            return "";

        string formatted = FormatJson(text);
        var output = new StringBuilder();
        using (var reader = new StringReader(formatted))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var notes = new List<string>();
                foreach (Match match in JsonProperty.Matches(line))
                {
                    string name = match.Groups["name"].Value;
                    string note;
                    if (name == "Argument")
                        notes.Add(name + " " + argumentNote);
                    else if (Fields.TryGetValue(name, out note))
                        notes.Add(name + " 为" + note);
                }
                AddLine(output, line, String.Join("，", notes.Distinct()));
            }
        }
        return WithoutFinalNewline(output);
    }

    internal static string FileContent(string text)
    {
        if (String.IsNullOrEmpty(text))
            return "";

        string trimmed = text.TrimStart();
        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
            return Json(text);

        var output = new StringBuilder();
        string section = "";
        using (var reader = new StringReader(text))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string field = line.Trim();
                string note = "";
                if (field.StartsWith("*"))
                {
                    section = field.Split(' ', '\t', ';')[0].ToUpperInvariant();
                    if (!Sections.TryGetValue(section, out note))
                        note = "MIDAS 的 " + section + " 数据段";
                }
                else if (field.StartsWith(";"))
                {
                    field = field.Substring(1).Trim();
                    if (field.StartsWith("MIDAS GEN NX", StringComparison.OrdinalIgnoreCase))
                        note = "MIDAS GEN NX 模型文本文件的标识";
                    else if (field.StartsWith("Date", StringComparison.OrdinalIgnoreCase))
                        note = "文件中的日期";
                    else if (field.Length > 0 && field[0] != '-')
                        note = DescribeComment(section, field);
                }
                else if (field.Length > 0)
                {
                    note = DescribeData(section, field);
                }
                AddLine(output, line, note);
            }
        }
        return WithoutFinalNewline(output);
    }

    private static string DescribeComment(string section, string comment)
    {
        if (section == "*GRIDLINE")
            return "MIDAS 原有的字段格式示例";
        if (!String.IsNullOrEmpty(section) && (comment.IndexOf(',') >= 0 || comment.IndexOf(';') >= 0))
            return "MIDAS 原有的列顺序说明";
        return "MGT 注释行";
    }

    private static string DescribeData(string section, string field)
    {
        switch (section)
        {
            case "*VERSION": return "文件使用的版本号";
            case "*PRODUCT-SOLVER-TYPE": return "该文件对应的求解器标识";
            case "*UNIT": return "依次为力、长度、热量和温度的单位";
            case "*STRUCTYPE": return "分析类型、质量转换、重力加速度等设置，顺序见上方列名";
            case "*REBAR-MATL-CODE": return "混凝土与型钢混凝土各自的钢筋规范和材料代号";
            case "*NODE": return "依次为节点编号和 X、Y、Z 坐标";
            case "*ELEMENT": return "含单元编号、类型、材料、截面及连接节点等信息";
            case "*GRIDLINE":
                string note;
                if (GridFields.TryGetValue(field.Split('=')[0].Trim(), out note))
                    return note;
                break;
        }
        return "";
    }

    internal static string BuildColorizedRtf(string text, string fontName, float fontSizePt)
    {
        // Color table: \cf1 = Ink (#172739), \cf2 = Note (#0F766E), \cf3 = MGT Section (#1D4ED8), \cf4 = Muted (#64748B)
        var rtf = new StringBuilder(text.Length * 2 + 256);
        rtf.Append(@"{\rtf1\ansi\deff0");
        rtf.Append(@"{\fonttbl{\f0 ").Append(EscapeRtfText(fontName)).Append(@";}}");
        rtf.Append(@"{\colortbl;\red23\green39\blue57;\red15\green118\blue110;\red29\green78\blue216;\red100\green116\blue139;}");
        rtf.Append(@"\viewkind4\uc1\pard\f0\fs").Append((int)Math.Round(fontSizePt * 2)).Append(' ');

        using (var reader = new StringReader(text))
        {
            string line;
            bool first = true;
            while ((line = reader.ReadLine()) != null)
            {
                if (!first)
                    rtf.Append(@"\par ");
                first = false;

                int commentIndex = FindTrailingNoteIndex(line);
                if (commentIndex >= 0)
                {
                    string codePart = line.Substring(0, commentIndex);
                    string notePart = line.Substring(commentIndex);
                    AppendStyledCode(rtf, codePart);
                    rtf.Append(@"\cf2 ").Append(EscapeRtfText(notePart));
                }
                else
                {
                    AppendStyledCode(rtf, line);
                }
            }
        }

        rtf.Append('}');
        return rtf.ToString();
    }

    private static int FindTrailingNoteIndex(string line)
    {
        int idx = line.IndexOf("    // ", StringComparison.Ordinal);
        if (idx >= 0)
            return idx;
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("// ", StringComparison.Ordinal))
            return line.IndexOf("// ", StringComparison.Ordinal);
        return -1;
    }

    private static void AppendStyledCode(StringBuilder rtf, string code)
    {
        string trimmed = code.TrimStart();
        if (trimmed.StartsWith("*", StringComparison.Ordinal))
            rtf.Append(@"\b\cf3 ").Append(EscapeRtfText(code)).Append(@"\b0");
        else if (trimmed.StartsWith(";", StringComparison.Ordinal) || trimmed.StartsWith("── ", StringComparison.Ordinal))
            rtf.Append(@"\cf4 ").Append(EscapeRtfText(code));
        else
            rtf.Append(@"\cf1 ").Append(EscapeRtfText(code));
    }

    private static string EscapeRtfText(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
                sb.Append(@"\\");
            else if (c == '{')
                sb.Append(@"\{");
            else if (c == '}')
                sb.Append(@"\}");
            else if (c == '\t')
                sb.Append(@"\tab ");
            else if (c < 128)
                sb.Append(c);
            else
                sb.Append(@"\u").Append((short)c).Append('?');
        }
        return sb.ToString();
    }

    private static void AddLine(StringBuilder output, string line, string note)
    {
        output.Append(line);
        if (!String.IsNullOrEmpty(note))
        {
            if (line.Length > 44 || note.Length > 42)
                output.AppendLine();
            output.Append("    // ").Append(note);
        }
        output.AppendLine();
    }

    private static string WithoutFinalNewline(StringBuilder output)
    {
        if (output.Length > 0)
            output.Length -= Environment.NewLine.Length;
        return output.ToString();
    }
}
