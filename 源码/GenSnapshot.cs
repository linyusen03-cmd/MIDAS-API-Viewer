using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

// No focus changes, keystrokes or commands. A window title is a sampling hint,
// never evidence that a row changed.
internal sealed partial class GenWindow
{
    public string Instance;
    public string File;
    public bool Busy;
    public bool Dirty;
    public string Dialog = "";

    private delegate bool Visitor(IntPtr h, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr h, StringBuilder text, int size);

    public static GenWindow Observe()
    {
        var processes = Process.GetProcessesByName("GenNX");
        int pid;
        try
        {
            if (processes.Length != 1)
                throw new InvalidOperationException(processes.Length == 0 ? "等待启动 GEN NX" : "多个 GEN NX 实例，不能唯一绑定");
            pid = processes[0].Id;
        }
        finally { foreach (var p in processes) p.Dispose(); }

        var target = new GenWindow { Native = true };
        IntPtr main = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            uint owner;
            GetWindowThreadProcessId(h, out owner);
            if (owner != pid || !IsWindowVisible(h)) return true;
            var buffer = new StringBuilder(2048);
            if (GetWindowText(h, buffer, buffer.Capacity) <= 0) return true;
            string title = buffer.ToString();
            int begin = title.IndexOf(" - [", StringComparison.Ordinal);
            if (title.StartsWith("MIDAS GEN NX ", StringComparison.OrdinalIgnoreCase) && begin > 0)
            {
                int end = title.IndexOf("] - [", begin + 4, StringComparison.Ordinal);
                if (end < 0) return true;
                string model = title.Substring(begin + 4, end - begin - 4);
                target.Dirty = model.EndsWith("*", StringComparison.Ordinal);
                target.File = model.TrimEnd('*', ' ');
                target.Instance = pid + "/" + h + "/" + target.File.ToUpperInvariant();
                target.Busy = !IsWindowEnabled(h);
                main = h;
                target.Page = Topic(title.Substring(end + 5).TrimEnd(']'));
            }
            else if (Topic(title) != "") target.Dialog = title;
            return true;
        }, IntPtr.Zero);
        if (String.IsNullOrEmpty(target.File) || !Path.IsPathRooted(target.File))
            throw new InvalidOperationException("等待可核对路径的模型，未命名模型暂不绑定");
        if (!target.Busy && main != IntPtr.Zero) target.Selection = ReadSelection(main);
        return target;
    }

    public static string[] Priority(string title)
    {
        if (title.Contains("组合")) return new[] { "LCOM-GEN", "LCOM-STEEL" };
        if (title.Contains("荷载")) return new[] { "STLD", "BMLD", "CNLD", "BODF" };
        if (title.Contains("支承") || title.Contains("支座") || title.Contains("约束") || title.Contains("释放"))
            return new[] { "CONS", "FRLS" };
        if (title.Contains("截面") || title.Contains("材料")) return new[] { "SECT", "MATL", "ELEM" };
        if (title.Contains("节点")) return new[] { "NODE", "ELEM" };
        if (title.Contains("单元")) return new[] { "ELEM", "NODE" };
        return new string[0];
    }

    public string CheckProject(Json value)
    {
        var row = ModelData.First(value, "PJCF");
        string file = ModelData.Get(row, "FILE_NAME") as string;
        string dir = ModelData.Get(row, "DIR") as string;
        if (String.IsNullOrWhiteSpace(file) || String.IsNullOrWhiteSpace(dir) ||
            !Path.IsPathRooted(dir) || Path.GetFileName(file) != file)
            throw new InvalidOperationException("PJCF 没有返回有效的模型路径");
        string path = Path.GetFullPath(Path.Combine(dir, file));
        if (!String.Equals(Stem(path), Stem(File), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GEN NX 窗口与 API 返回的模型不一致");
        return path;
    }

    private static string Stem(string path)
    {
        return path.EndsWith(".mgbx", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mgb", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(path, null) : path;
    }
}

internal sealed class ModelScan
{
    public string Key, Name;
    public bool Full;
    public readonly Dictionary<string, TableFrame> Tables = new Dictionary<string, TableFrame>();
    public readonly Dictionary<string, string> Issues = new Dictionary<string, string>();
    public DateTime End;
    public string Units { get { return ModelData.Units(Tables["UNIT"].Rows); } }

    public static async Task<ModelScan> Read(GenWindow window, string[] names, bool full,
        Func<string, CancellationToken, Task<Json>> get, CancellationToken token, Action<string> progress)
    {
        var result = new ModelScan { Full = full };
        string path = window.CheckProject(await get("db/PJCF", token));
        result.Key = window.Instance + "|" + path.ToUpperInvariant();
        result.Name = Path.GetFileName(path);
        string issue;
        Json unit = ModelData.Table("UNIT", await get("db/UNIT", token), new Dictionary<string, int>(), out issue);
        if (unit == null) throw new InvalidOperationException("无法核对单位");
        result.Tables["UNIT"] = new TableFrame(unit, DateTime.Now);
        var counts = ModelData.Counts(await get("ope/PROJECTSTATUS", token));
        if (counts.Count == 0) result.Issues["PROJECTSTATUS"] = "无法核实记录数";

        foreach (var name in names)
        {
            if (name == "UNIT") continue;
            progress(name);
            Json rows = ModelData.Table(name, await get("db/" + name, token), counts, out issue);
            if (rows == null) result.Issues[name] = issue;
            else result.Tables[name] = new TableFrame(rows, DateTime.Now);
        }
        Json finalUnit = ModelData.Table("UNIT", await get("db/UNIT", token), counts, out issue);
        if (finalUnit == null || !WriteIntent.Contains(unit, finalUnit) || !WriteIntent.Contains(finalUnit, unit))
            throw new InvalidOperationException("采样过程中单位发生变化或无法复核");
        string endPath = window.CheckProject(await get("db/PJCF", token));
        if (!String.Equals(path, endPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("采样过程中模型已切换");
        result.End = DateTime.Now;
        return result;
    }
}
