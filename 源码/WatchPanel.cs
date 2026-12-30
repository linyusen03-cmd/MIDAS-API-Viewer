using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal sealed partial class MonitorWindow
{
    private readonly ModelWatch watch;
    private readonly Button toggleWatch = WatchButton("开始监控", 94);
    private readonly Button syncWatch = WatchButton("立即同步", 90);
    private readonly Button coverage = WatchButton("覆盖范围", 90);
    private readonly Button filterChanges = FilterButton("仅变化");
    private readonly Button verificationTab = TabButton("写入核对");
    private readonly Label watchStatus = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    private ModelSnapshot snapshot;

    private static Button WatchButton(string text, int width)
    {
        var b = new Button { Text = text, Width = width, Height = 30, FlatStyle = FlatStyle.Flat,
            ForeColor = Ink, BackColor = Color.White, Margin = new Padding(0, 0, 8, 0) };
        b.FlatAppearance.BorderColor = Line;
        return b;
    }

    private Control WatchBar()
    {
        var bar = new Panel { Height = 48, Padding = new Padding(16, 8, 16, 8), Dock = DockStyle.Top,
            BackColor = Color.FromArgb(235, 242, 248) };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Left, WrapContents = false };
        buttons.Controls.AddRange(new Control[] { toggleWatch, syncWatch, coverage });
        toggleWatch.BackColor = AccentBlue;
        toggleWatch.ForeColor = Color.White;
        toggleWatch.FlatAppearance.BorderSize = 0;
        coverage.Enabled = syncWatch.Enabled = false;
        watchStatus.Text = "模型监控未开启   ·   开启后只读采样，记录经查看器写入及外部变化";
        watchStatus.ForeColor = Muted;
        toggleWatch.Click += (s, e) => ToggleMonitoring();
        syncWatch.Click += (s, e) => watch.Sync();
        coverage.Click += (s, e) =>
        {
            if (snapshot != null)
                MessageBox.Show(this, snapshot.Coverage() + Environment.NewLine + Environment.NewLine +
                    "只列最近一次读取结果。没有有效响应的表不能判定为空。",
                    "模型监控 · 覆盖范围", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        bar.Controls.Add(watchStatus);
        bar.Controls.Add(buttons);
        AddReviewButton(bar);
        return bar;
    }

    private void ToggleMonitoring()
    {
        bool start = !watch.Enabled;
        watch.Enable(start);
        toggleWatch.Text = start ? "暂停监控" : "继续监控";
        toggleWatch.BackColor = start ? Ink : AccentBlue;
        syncWatch.Enabled = start;
        reviewButton.Enabled = start && snapshot != null;
    }

    // Address, method and table names come from the built-in sampling plan. The
    // relay and its request history are never used for these internal reads.
    private async Task<Json> ReadForWatch(string path, CancellationToken token)
    {
        if (path != "view/SELECT" && path != "db/PJCF" && path != "ope/PROJECTSTATUS" &&
            !(path.StartsWith("db/", StringComparison.Ordinal) && ModelData.Names.ContainsKey(path.Substring(3))))
            throw new InvalidOperationException("未收录的采样接口");
        var key = Registry.GetValue(RegistryPath, "Key", null) as string;
        if (String.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("未配置 GEN NX 连接密钥");
        using (var request = new HttpRequestMessage(HttpMethod.Get, BuildUpstreamUri("/gen/" + path, "")))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            request.Headers.Add("MAPI-Key", key);
            using (var reply = await upstream.SendAsync(request, timeout.Token))
            {
                string body = HideKey(Encoding.UTF8.GetString(await reply.Content.ReadAsByteArrayAsync()), key);
                int status = (int)reply.StatusCode;
                if (status == 404 && body.IndexOf("client does not exist", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidOperationException("GEN NX 未连接");
                if (status == 401 || status == 403 || status == 429 || status >= 500)
                    throw new InvalidOperationException("采样请求失败 HTTP " + status);
                return reply.IsSuccessStatusCode ? ReadJsonObject(body) : null;
            }
        }
    }

    private void ApplyWatch(WatchUpdate update)
    {
        if (update.Session != watch.Session) return;
        snapshot = update.View;
        coverage.Enabled = snapshot != null;
        if (exporting == null)
        {
            reviewButton.Enabled = watch.Enabled && snapshot != null;
            watchStatus.Text = update.Status;
        }
        watchStatus.ForeColor = update.Warning ? AccentAmber : AccentGreen;
        if (snapshot != null && update.Status.StartsWith("监控中", StringComparison.Ordinal))
        {
            connectionBadge.Text = "·  GEN NX 已连接 (" + snapshot.Units + ")";
            connectionBadge.ForeColor = Color.FromArgb(134, 239, 172);
        }
        else if (update.Status.Contains("未连接")) UpdateConnectionBadge("", 404, "client does not exist");

        foreach (var audit in update.Audits)
        {
            var call = audit.Call;
            if (!allCalls.Contains(call)) continue;
            if(audit.Revision>0)call.Revision=audit.Revision;
            call.Verdict = audit.Verdict;
            call.Verification = audit.Detail;
            call.WatchIssue = audit.Warning;
            call.IsChange = audit.HasChange;
            call.Delta = audit.Delta;
            var row = FindRow(call);
            if (row != null)
            {
                row.Cells["purpose"].Value = call.ListPurpose;
                calls.InvalidateRow(row.Index);
                if (SelectedCall == call) ShowStatusAndResponse(call);
            }
            else if (MatchesFilter(call))
                InsertVisibleCall(call, allCalls.TakeWhile(c => c != call).Count(MatchesFilter));
        }
        foreach (var notice in update.Notices) AddCall(notice);
        if(update.View!=null && update.Status!=null && update.Status.StartsWith("监控中",StringComparison.Ordinal))RefreshHealth();
    }

    internal static void AppendObservation(StringBuilder sb, ApiCall call)
    {
        sb.AppendLine("## [" + call.Time.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + call.Method +
            " · " + call.Purpose);
        sb.AppendLine();
        sb.AppendLine("事件 "+call.EventId+" · V"+call.Revision+" · "+(call.Model??"未绑定")+" · "+call.Status);
        sb.AppendLine();
        if (call.Native != null)
        {
            sb.AppendLine("~~~text").AppendLine(NativeInfo(call)).AppendLine(call.Response).AppendLine("~~~").AppendLine();
            return;
        }
        if (call.Context != null && call.Context.Contains("\n"))
            sb.AppendLine("~~~text").AppendLine(call.Context).AppendLine("~~~");
        else sb.AppendLine(call.Context);
        sb.AppendLine();
        if (call.IsView)
        {
            sb.AppendLine("观测前  " + call.Request);
            sb.AppendLine();
            sb.AppendLine("观测后  " + call.Response).AppendLine();
        }
        if (call.IsChange)
        {
            sb.AppendLine("### 变化前");
            sb.AppendLine("~~~json").AppendLine(MidasLineNotes.FormatJson(call.Request)).AppendLine("~~~");
            sb.AppendLine("### 变化后");
            sb.AppendLine("~~~json").AppendLine(MidasLineNotes.FormatJson(call.Response)).AppendLine("~~~");
            sb.AppendLine();
        }
    }

    private void ShowObservation(ApiCall call)
    {
        if (responseTab != 4) responseTab = 0;
        respTabExport.Visible = respTabTable.Visible = verificationTab.Visible = false;
        respTabBody.Text = call.Native!=null?"观测详情":call.IsChange ? "变化后" : call.IsView ? "观测后" : "监控信息";
        StyleTabButton(respTabBody, responseTab == 0);
        responseTable.Visible = false;
        responseBody.Visible = responseTab == 0;
        details.Text = call.Method + "  ·  " + call.Purpose + Environment.NewLine +
            (call.IsChange ? call.Context : call.IsView ? call.Model + " · " + call.Context : call.Model);
        if(call.Native!=null)details.Text=call.Method+"  ·  "+call.Purpose+Environment.NewLine+
            call.Model+"   V"+call.Revision+"    ·   "+call.Status+"    ·   "+call.Native.Source;
        currentResponseText = call.IsChange ? MidasLineNotes.FormatJson(call.Response) : call.Response;
        responseBody.Text = currentResponseText;
    }
}
