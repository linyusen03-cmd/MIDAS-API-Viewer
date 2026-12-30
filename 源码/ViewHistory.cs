using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal sealed partial class GenWindow
{
    public string Selection;
    public bool Native;
    public string Page = "";

    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, Visitor callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr max, StringBuilder buffer,
        uint flags, uint timeout, out IntPtr length);

    // Only the two known GEN NX selection controls. No global input or text capture.
    private static string ReadSelection(IntPtr main)
    {
        string nodes = null, elements = null;
        EnumChildWindows(main, delegate(IntPtr hwnd, IntPtr unused) {
            int id = GetDlgCtrlID(hwnd);
            if ((id != 35622 && id != 35624) || !IsWindowVisible(hwnd)) return true;
            var name = new StringBuilder(64);
            GetClassName(hwnd, name, name.Capacity);
            if (!name.ToString().Equals("RICHEDIT50W", StringComparison.OrdinalIgnoreCase)) return true;
            IntPtr length;
            var buffer = new StringBuilder(4096);
            if (SendMessageTimeout(hwnd, 0x000D, (IntPtr)buffer.Capacity, buffer, 2, 90, out length) == IntPtr.Zero ||
                length.ToInt64() >= buffer.Capacity - 1) return true;
            string text = buffer.ToString().Trim();
            if (!Regex.IsMatch(text, @"\A(?:[0-9 ,~;\-]|to|by)*\z", RegexOptions.IgnoreCase)) return true;
            if (id == 35622) nodes = text;
            else elements = text;
            return nodes == null || elements == null;
        }, IntPtr.Zero);
        return nodes == null || elements == null ? null : SelectionText(nodes, elements);
    }

    private static string SelectionText(string nodes, string elements)
    {
        if (nodes == "" && elements == "") return "";
        return String.Join(" · ", new[] { nodes == "" ? "" : "节点 " + nodes,
            elements == "" ? "" : "单元 " + elements }.Where(x => x != ""));
    }

    private static string SelectedIds(object value)
    {
        var ids = value as object[];
        if (ids == null) return null;
        var list = new SortedSet<int>();
        foreach (var item in ids)
        {
            int id;
            if (!Int32.TryParse(Convert.ToString(item, CultureInfo.InvariantCulture), out id) || id <= 0) return null;
            list.Add(id);
        }
        return String.Join(" ", list);
    }

    internal static string ParseSelection(Json response)
    {
        var selected = ModelData.Get(response, "SELECT") as Json;
        string nodes = SelectedIds(ModelData.Get(selected, "NODE_LIST"));
        string elems = SelectedIds(ModelData.Get(selected, "ELEM_LIST"));
        return nodes == null || elems == null ? null : SelectionText(nodes, elems);
    }

    // Keep recognised window titles only. Do not capture the contents of dialogs.
    internal static string Topic(string title)
    {
        if (title.Length > 52 || !Regex.IsMatch(title, @"\A[\u4e00-\u9fff0-9a-zA-Z /()（）\-·]+\z") ||
            Regex.IsMatch(title, "登录|密钥|密码|用户|连接设置|账号|授权|key|token", RegexOptions.IgnoreCase)) return "";
        return Priority(title).Length != 0 ||
            Regex.IsMatch(title, "内力|变形|位移|反力|弯矩|应力|结果表|验算|设计参数|计算长度|分析控制|模型信息|荷载组合")
            ? title : "";
    }
}

internal sealed class ViewHistory
{
    private string dialog = "", page = "", selection, selectionSource;

    private static ApiCall View(string model, string topic, string title, string description, string before, string after)
    {
        return new ApiCall {
            Method = "查看", Model = model, Path = topic, Purpose = title, Context = description,
            IsObservation = true, IsView = true, Status = "已观测", Request = before, Response = after
        };
    }

    public List<ApiCall> Observe(GenWindow now, string model)
    {
        var events = new List<ApiCall>();
        if (dialog != now.Dialog)
        {
            if (dialog != "") events.Add(View(model, "对话框", "关闭 · " + dialog, "窗口已关闭，不代表编辑已生效", dialog, "已关闭"));
            if (now.Dialog != "") events.Add(View(model, "对话框", "打开 · " + now.Dialog, "只确认窗口可见，未推断具体查阅项", "未打开", now.Dialog));
            dialog = now.Dialog;
        }
        if (page != now.Page)
        {
            if (now.Page != "" || page != "")
                events.Add(View(model, "活动视图", now.Page == "" ? "离开 · " + page : "切换至 · " + now.Page,
                    "依据 GEN NX 活动子窗口标题", page, now.Page));
            page = now.Page;
        }
        if (now.Selection != null)
        {
            var change = Select(model, now.Selection, "原生选择框");
            if (change != null) events.Add(change);
        }
        return events;
    }

    public ApiCall Select(string model, string next, string source)
    {
        if (next == null) return null;
        var prior = selection;
        // Different representations (e.g. 1to18 and an explicit list) cannot
        // establish a change across providers; initialise the new source.
        bool switched = selectionSource != null && selectionSource != source;
        selectionSource = source;
        selection = next;
        if (switched || prior == next || (prior == null && next == "")) return null;
        string caption = next == "" ? "清空选择" : (prior == null ? "当前选中 · " : "选中 · ") + next;
        if (caption.Length > 84) caption = caption.Substring(0, 80) + "…";
        return View(model, "选择集", caption, source + " · 只表示观测时的选中状态",
            prior == null ? "未采样" : prior == "" ? "空" : prior, next == "" ? "空" : next);
    }
}

internal sealed partial class ModelWatch
{
    private ViewHistory views = new ViewHistory();
    private DateTime nextSelect;
    private readonly SemaphoreSlim reader = new SemaphoreSlim(1, 1);

    private async Task<Json> SerialRead(string path, CancellationToken token)
    {
        await reader.WaitAsync(token);
        try { return await get(path, token); }
        finally { reader.Release(); }
    }

    private void PostViews(List<ApiCall> items)
    {
        if (items.Count == 0) return;
        publish(new WatchUpdate { Session = session, View = current, Notices = items, Status = lastStatus ?? NormalStatus,
            Warning = current==null || current.Issues.Count > 0 || offline });
    }

    private async Task ReadSelectionIfNeeded(CancellationToken token)
    {
        int stamp;
        lock (gate)
        {
            if (!Valid(version) || current == null || !window.Native || window.Selection != null || offline ||
                full || priority.Count != 0 || DateTime.UtcNow < nextSelect || DateTime.UtcNow >= nextFull) return;
            stamp = version;
            nextSelect = DateTime.UtcNow.AddSeconds(6);
        }
        try
        {
            var selection = GenWindow.ParseSelection(await SerialRead("view/SELECT", token));
            lock (gate)
            {
                if (!Valid(stamp) || window.Selection != null || selection == null) return;
                var ev = views.Select(Label, selection, "GET view/SELECT");
                if (ev != null) PostViews(new List<ApiCall> { ev });
            }
        }
        catch (Exception)
        {
            // Selection is optional. Never turn a failed read into a deselection.
            lock (gate) nextSelect = DateTime.UtcNow.AddSeconds(30);
        }
    }
}
