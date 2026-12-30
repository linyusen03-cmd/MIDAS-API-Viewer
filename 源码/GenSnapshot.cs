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
    public IntPtr Handle;
    public int Pid;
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
                string model = ReadPath(title);
                if (model == null) return true;
                int end = title.IndexOf("] - [", begin + 4, StringComparison.Ordinal);
                target.Dirty = model.EndsWith("*", StringComparison.Ordinal);
                target.File = model.TrimEnd('*', ' ');
                target.Instance = pid + "/" + h + "/" + Stem(target.File).ToUpperInvariant();
                target.Handle = h;
                target.Pid = pid;
                target.Busy = !IsWindowEnabled(h);
                main = h;
                target.Page = end < 0 ? "" : Topic(title.Substring(end + 5).TrimEnd(']'));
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
        if (title.Contains("结构组") || title.Contains("结构群")) return new[] { "GRUP" };
        if (title.Contains("组合")) return new[] { "LCOM-GEN", "LCOM-STEEL" };
        if (title.Contains("规范") || title.Contains("安全等级") || title.Contains("净毛比")) return new[] { "DSTL" };
        if (title.Contains("设计参数") || title.Contains("验算")) return new[] { "DSTL", "LENG", "MEMB" };
        if (title.Contains("压力荷载")) return new[] { "PRES", "STLD" };
        if (title.Contains("荷载") || title.Contains("自重") || title.Contains("工况"))
        {
            var load=CoveragePlan.Hints.Where(p=>p.Value.Length>=3 && title.Contains(p.Value) && CoveragePlan.IsDb(p.Key))
                .OrderByDescending(p=>p.Value.Length).FirstOrDefault();
            if (load.Key!=null && (load.Value.Contains("荷载") || load.Value.Contains("工况")))
                return new[] { load.Key, "STLD" }.Distinct().ToArray();
            return new[] { "STLD", "BMLD", "CNLD", "BODF", "PRES" };
        }
        if (title.Contains("弹性支承") || title.Contains("弹性支座")) return new[] { "NSPR", "GSPR" };
        if (title.Contains("支承") || title.Contains("支座") || title.Contains("约束") || title.Contains("释放"))
            return new[] { "CONS", "FRLS" };
        if (title.Contains("板厚")||title.Contains("厚度"))return new[]{"THIK","ELEM"};
        if (title.Contains("反应谱"))return new[]{"SPFC","SPLC","EIGV"};
        if (title.Contains("质量"))return new[]{"LTOM","NMAS"};
        if (title.Contains("截面") && title.Contains("材料")) return new[] { "SECT", "MATL", "ELEM" };
        if (title.Contains("材料")) return new[] { "MATL", "ELEM" };
        if (title.Contains("截面")) return new[] { "SECT", "ELEM" };
        if (title.Contains("分析控制")) return new[] { "ACTL" };
        if (title.Contains("结构类型") || title.Contains("结构设置")) return new[] { "STYP" };
        if (title.Contains("弹性连接")) return new[] { "ELNK" };
        if (title.Contains("构件定义")) return new[] { "MEMB" };
        if (title.Contains("计算长度") || title.Contains("无支撑长度")) return new[] { "LENG", "KFAC" };
        if (title.Contains("单位")) return new[] { "UNIT" };
        if (title.Contains("刚性连接")) return new[] { "RIGD" };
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

    internal static string ReadPath(string caption)
    {
        int i=caption.IndexOf(" - [",StringComparison.Ordinal);
        if(i<0)return null;
        int j=caption.IndexOf("] - [",i+4,StringComparison.Ordinal);
        if(j<0 && caption.EndsWith("]",StringComparison.Ordinal))j=caption.Length-1;
        if(j<=i+4)return null;
        string value=caption.Substring(i+4,j-i-4);
        return value.Length>=3 && value[1]==':' && (value[2]=='\\'||value[2]=='/') ||
            value.StartsWith(@"\\",StringComparison.Ordinal) ? value : null;
    }

    internal static bool Matches(string caption,string file)
    {
        var value=ReadPath(caption);
        return value!=null && String.Equals(Stem(value.TrimEnd('*',' ')),Stem(file),StringComparison.OrdinalIgnoreCase);
    }

    internal static string Stem(string path)
    {
        return path.EndsWith(".mgbx", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mgb", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(path, null) : path;
    }
}

internal sealed class ModelScan
{
    public string Key, Name, Project, Instance;
    public int Rotation;
    public readonly Dictionary<string,string> Probes=new Dictionary<string,string>();
    public readonly List<string> Blocks=new List<string>();
    public Dictionary<string,int> ProjectCounts=new Dictionary<string,int>();
    public bool Full, Sweep;
    public readonly Dictionary<string, TableFrame> Tables = new Dictionary<string, TableFrame>();
    public readonly Dictionary<string, string> Issues = new Dictionary<string, string>();
    public DateTime End;
    public string Units { get { return ModelData.Units(Tables["UNIT"].Rows); } }

    public static async Task<ModelScan> Read(GenWindow window, string[] names, bool full,
        Func<string, CancellationToken, Task<Json>> get, CancellationToken token, Action<string> progress,
        ModelSnapshot previous=null,Func<CancellationToken,Task<byte[]>> supplement=null,bool reviewing=false,bool sweep=false)
    {
        var result = new ModelScan { Full = full, Sweep=sweep };
        string path = window.CheckProject(await get("db/PJCF", token));
        result.Key = window.Instance + "|" + GenWindow.Stem(path).ToUpperInvariant();
        result.Name = Path.GetFileName(GenWindow.Stem(path));
        result.Project=SegmentEvidence.Resolve(path);
        if(result.Project!=null)result.Key=window.Instance+"|"+result.Project.ToUpperInvariant();
        result.Instance=window.Instance;
        string issue;
        Json unit = ModelData.Table("UNIT", await get("db/UNIT", token), new Dictionary<string, int>(), out issue);
        if (unit == null) throw new InvalidOperationException("无法核对单位");
        result.Tables["UNIT"] = new TableFrame(unit, DateTime.Now);
        var counts = ModelData.Counts(await get("ope/PROJECTSTATUS", token));
        if (counts.Count == 0) result.Issues["PROJECTSTATUS"] = "无法核实记录数";

        var namesRequested=new HashSet<string>(names);
        if(supplement!=null)
        {
            result.ProjectCounts=counts;
            if(counts.Count>0)
            {
                var rows=new Json();
                foreach(var kv in counts)rows[kv.Key]=new Json{{"count",kv.Value}};
                result.Tables[CoveragePlan.Counts]=new TableFrame(rows,DateTime.Now);
            }
            else result.Issues[CoveragePlan.Counts]="项目统计缺失";
            try
            {
                var data=await supplement(token);
                MgtSnapshot.Parse(data).AddTo(result);
            }
            catch(Exception e)
            {
                token.ThrowIfCancellationRequested();
                if(reviewing || e is OperationCanceledException)throw;
                result.Issues[CoveragePlan.Raw]=result.Issues[CoveragePlan.Steel]="本轮未取得可核对的 MGT · "+e.GetType().Name;
            }
            names=CoveragePlan.Plan(result,previous,counts,names,reviewing).ToArray();
        }
        foreach (var name in names)
        {
            if (name == "UNIT") continue;
            progress(name);
            Json response;
            try{response=await get("db/"+name,token);}
            catch(InvalidOperationException ex)
            {
                if(ModelData.Names.ContainsKey(name)||!ex.Message.StartsWith("采样请求失败 HTTP 5"))throw;
                response=null;
            }
            catch(OperationCanceledException)
            {
                if(token.IsCancellationRequested || ModelData.Names.ContainsKey(name))throw;
                response=null;
            }
            Json rows = ModelData.Table(name,response,counts,out issue);
            bool core=ModelData.Names.ContainsKey(name);
            if(!core)
            {
                string counter;int count=-1;
                bool counted=CoveragePlan.Hints.TryGetValue(name,out counter)&&counts.TryGetValue(counter,out count);
                bool expected=counted && count>0;
                if(expected && rows!=null && rows.Count==0){rows=null;issue="空表与工程统计不符";}
                result.Probes[name]=DateTime.Now.ToString("o")+" · "+(issue??"已读取");
                if(counted && count==0 && rows==null && response!=null && response.Count==1 &&
                    ModelData.Get(response,"message") as string=="")
                {
                    // Preserve zero-count evidence without inventing API rows.
                    result.Probes[name]=DateTime.Now.ToString("o")+" · 空消息，统计为零";
                    if(previous!=null && previous.Tables.ContainsKey(name))rows=new Json();
                }
                if(rows==null && !expected && (previous==null || !previous.Tables.ContainsKey(name)) &&
                    !namesRequested.Contains(name))continue;
            }
            if (rows == null) result.Issues[name] = issue;
            else result.Tables[name] = new TableFrame(rows, DateTime.Now);
        }
        Json finalUnit = ModelData.Table("UNIT", await get("db/UNIT", token), counts, out issue);
        if (finalUnit == null || !WriteIntent.Contains(unit, finalUnit) || !WriteIntent.Contains(finalUnit, unit))
            throw new InvalidOperationException("采样过程中单位发生变化或无法复核");
        string endPath = window.CheckProject(await get("db/PJCF", token));
        if (!String.Equals(path, endPath, StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(result.Project,SegmentEvidence.Resolve(endPath),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("采样过程中模型已切换");
        result.End = DateTime.Now;
        return result;
    }
}
