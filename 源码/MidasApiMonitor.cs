using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MonitorWindow());
    }
}

internal sealed class ApiCall
{
    public long EventId = EventNumber.Next();
    public long Sequence;
    public string Binding;
    public bool EvidenceOnly;
    public string[] EditTargets;
    public bool EditChecked;
    public DateTime Time = DateTime.Now;
    public NativeSignal Native;
    public int Revision;
    public int? RequestRevision;
    public DateTime? Completed;
    public DateTime ProcessedAt;
    public double? DisplayMs;
    public string Method;
    public string Path;
    public string RequestContentType;
    public string Purpose;
    public string Status = "等待响应";
    public int StatusCode;
    public string Request;
    public string RequestWithFileName;
    public string ImportPreview;
    public string Response;
    public string ExportPreview;
    public long? ElapsedMilliseconds;
    public bool IsObservation, IsChange, WatchIssue, IsView;
    public Changes Delta;
    public ApiCall Freeze() { return (ApiCall)MemberwiseClone(); }
    public string Context, Model, Verification, Verdict;
    public string ListPurpose { get { return Verdict == null ? Purpose : Verdict + " · " + Purpose; } }
}

internal sealed partial class MonitorWindow : Form
{
    private const string LocalAddress = "http://127.0.0.1:18765/";
    private const string RegistryPath = @"HKEY_CURRENT_USER\Software\MIDAS\MIDASGENNX_CH\CONNECTION";
    private const int MaxColorizeChars = 350000;
    private const int EmSetCueBanner = 0x1501;

    private static readonly Color Ink = Color.FromArgb(23, 39, 57);
    private static readonly Color Muted = Color.FromArgb(85, 103, 124);
    private static readonly Color Line = Color.FromArgb(218, 226, 234);
    private static readonly Color Paper = Color.FromArgb(246, 248, 251);
    private static readonly Color AccentBlue = Color.FromArgb(29, 78, 216);
    private static readonly Color AccentGreen = Color.FromArgb(21, 128, 61);
    private static readonly Color AccentAmber = Color.FromArgb(180, 83, 9);
    private static readonly Color AccentRed = Color.FromArgb(185, 28, 28);
    private static readonly Color ErrorTint = Color.FromArgb(254, 242, 242);

    private static readonly Dictionary<string, string> OperationPurposes = new Dictionary<string, string>
    {
        { "GET /GEN/OPE/PROJECTSTATUS", "查看模型数据统计" },
        { "POST /GEN/DOC/NEW", "新建模型" },
        { "POST /GEN/DOC/OPEN", "打开模型文件" },
        { "POST /GEN/DOC/SAVE", "保存模型" },
        { "POST /GEN/DOC/SAVEAS", "另存模型" },
        { "POST /GEN/DOC/IMPORT", "从 JSON 文件导入模型数据" },
        { "POST /GEN/DOC/EXPORT", "将模型数据导出为 JSON" },
        { "POST /GEN/DOC/IMPORTMXT", "从 MGT 文件导入模型数据" },
        { "POST /GEN/DOC/EXPORTMXT", "将模型数据导出为 MGT" },
        { "POST /GEN/DOC/ANAL", "运行结构分析" },
        { "POST /GEN/POST/TABLE", "读取分析结果表格" }
    };
    private static readonly Dictionary<string, string> DatabaseObjects = new Dictionary<string, string>
    {
        { "/GEN/DB/UNIT", "模型单位" },
        { "/GEN/DB/NODE", "节点坐标" },
        { "/GEN/DB/ELEM", "单元数据" },
        { "/GEN/DB/MATL", "材料数据" },
        { "/GEN/DB/SECT", "截面数据" },
        { "/GEN/DB/CONS", "支座约束" },
        { "/GEN/DB/FRLS", "梁端释放" },
        { "/GEN/DB/STLD", "静力荷载工况" },
        { "/GEN/DB/BODF", "自重荷载" },
        { "/GEN/DB/BMLD", "梁单元荷载" }
    };
    private static readonly Dictionary<string, string> DatabaseActions = new Dictionary<string, string>
    {
        { "GET", "读取" }, { "POST", "新增" }, { "PUT", "更新" }, { "DELETE", "删除" }
    };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    private readonly HttpListener listener = new HttpListener();
    private readonly HttpClient upstream = new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient selfProbe = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

    private readonly List<ApiCall> allCalls = new List<ApiCall>();
    private readonly Label listenerStatus = new Label();
    private readonly Label connectionBadge = new Label();
    private readonly Button testButton = HeaderButton("测试连接", 86);
    private readonly Button composeButton = HeaderButton("手写请求", 86);
    private ManualRequestWindow composer;
    private readonly Button clearButton = HeaderButton("清空", 64);
    private readonly Button exportButton = HeaderButton("导出日志", 86);
    private readonly Button referenceButton = HeaderButton("格式参考", 88);

    private readonly TextBox searchBox = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    private const int KeyFilter = 10;
    private readonly Button filterKey = FilterButton("关键");
    private readonly Button filterAll = FilterButton("全部");
    private readonly Button filterErrors = FilterButton("仅错误");
    private readonly Button filterWrites = FilterButton("仅写入");
    private readonly Button filterActions = FilterButton("操作");
    private int activeFilter = KeyFilter;

    private readonly DataGridView calls = new DataGridView();
    private readonly Label details = new Label();

    private readonly Button reqTabBody = TabButton("请求正文");
    private readonly Button reqTabImport = TabButton("导入文件");
    private int requestTab; // 0 = body, 1 = import
    private readonly CheckBox showFullPath = new CheckBox
    {
        Text = "显示完整路径", AutoSize = false, Width = 108, Height = 26, Visible = false,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 0, 0)
    };
    private readonly CheckBox showNotes = new CheckBox
    {
        Text = "显示注释", AutoSize = false, Width = 84, Height = 26, Checked = true,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 0, 0)
    };
    private readonly Button copyRequestButton = CopyButton();
    private readonly RichTextBox requestBody = BodyBox();

    private readonly Button respTabBody = TabButton("响应正文");
    private readonly Button respTabExport = TabButton("导出文件");
    private readonly Button respTabTable = TabButton("表格预览");
    private int responseTab; // 0 = body, 1 = export, 2 = table, 3 = verification, 4 = differences
    private readonly Button copyResponseButton = CopyButton();
    private readonly RichTextBox responseBody = BodyBox();
    private readonly DataGridView responseTable = TableBox();

    private readonly SplitContainer split = new SplitContainer
    {
        Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 6, BackColor = Line
    };
    private int listWidthBeforeReference;
    private readonly Panel referenceDrawer = new Panel { Dock = DockStyle.Right, Width = 372, Visible = false };
    private readonly MidasReferencePanel referencePanel = new MidasReferencePanel();

    private ApiCall shownCall;
    private volatile bool closing;
    private bool insertingCall;
    private string currentRequestText = "";
    private string currentResponseText = "";

    public MonitorWindow()
    {
        Text = "MIDAS API 请求查看器  ·  V2.1.1";
        watch = new ModelWatch(ReadForWatch, GenWindow.Observe, DispatchUpdate, ReviewMgt);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1370, 810);
        MinimumSize = new Size(1020, 540);
        Font = new Font("Microsoft YaHei UI", 9F);
        ForeColor = Ink;
        BackColor = Paper;
        AutoScaleMode = AutoScaleMode.Dpi;
        BuildLayout();
    }

    private void BuildLayout()
    {
        var heading = new Label
        {
            Text = Text, Dock = DockStyle.Top, Height = 36, ForeColor = Color.White,
            Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        listenerStatus.Dock = DockStyle.Left;
        listenerStatus.AutoSize = true;
        listenerStatus.ForeColor = Color.FromArgb(181, 211, 232);
        listenerStatus.TextAlign = ContentAlignment.MiddleLeft;

        connectionBadge.Dock = DockStyle.Left;
        connectionBadge.AutoSize = true;
        connectionBadge.Padding = new Padding(12, 0, 0, 0);
        connectionBadge.ForeColor = Color.FromArgb(165, 190, 214);
        connectionBadge.TextAlign = ContentAlignment.MiddleLeft;
        connectionBadge.Text = "·  GEN NX: 待检测";

        var statusStrip = new Panel { Dock = DockStyle.Fill };
        statusStrip.Controls.Add(connectionBadge);
        statusStrip.Controls.Add(listenerStatus);

        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, Width = 460, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = new Padding(0, 14, 0, 14), BackColor = Color.Transparent
        };
        testButton.Click += async (sender, args) => await TestConnectionAsync();
        composeButton.Click += (sender, args) =>
        {
            if (composer == null || composer.IsDisposed)
            {
                composer = new ManualRequestWindow(new Uri(LocalAddress));
                composer.Show(this);
            }
            else
                composer.Activate();
        };
        clearButton.Click += (sender, args) => ClearCalls();
        exportButton.Click += async (sender, args) => await ExportSession(false);
        referenceButton.Click += (sender, args) => ToggleReferenceDrawer();
        buttonBar.Controls.Add(referenceButton);
        buttonBar.Controls.Add(exportButton);
        buttonBar.Controls.Add(clearButton);
        buttonBar.Controls.Add(testButton);
        buttonBar.Controls.Add(composeButton);

        var headerLeft = new Panel { Dock = DockStyle.Fill };
        headerLeft.Controls.Add(statusStrip);
        headerLeft.Controls.Add(heading);

        var header = new Panel
        {
            Dock = DockStyle.Top, Height = 86, Padding = new Padding(18, 10, 18, 10),
            BackColor = Color.FromArgb(20, 40, 61)
        };
        header.Controls.Add(headerLeft);
        header.Controls.Add(buttonBar);

        var filterBar = BuildFilterBar();
        ConfigureCallsGrid();

        var leftHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        leftHost.Controls.Add(calls);
        leftHost.Controls.Add(filterBar);

        details.Dock = DockStyle.Top;
        details.Height = 68;
        details.Padding = new Padding(10, 4, 4, 4);
        details.TextAlign = ContentAlignment.MiddleLeft;
        details.AutoEllipsis = true;
        details.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);

        reqTabBody.Click += (sender, args) => { requestTab = 0; ShowRequestBody(SelectedCall); };
        reqTabImport.Click += (sender, args) => { requestTab = 1; ShowRequestBody(SelectedCall); };
        showFullPath.CheckedChanged += (sender, args) => ShowRequestBody(SelectedCall);
        showNotes.CheckedChanged += (sender, args) => ShowSelectedCall(true);
        copyRequestButton.Click += (sender, args) => CopyText(currentRequestText, copyRequestButton);

        respTabBody.Click += (sender, args) => { responseTab = 0; ShowStatusAndResponse(SelectedCall); };
        respTabExport.Click += (sender, args) => { responseTab = 1; ShowStatusAndResponse(SelectedCall); };
        respTabTable.Click += (sender, args) => { responseTab = 2; ShowStatusAndResponse(SelectedCall); };
        verificationTab.Click += (sender, args) => { responseTab = 3; ShowStatusAndResponse(SelectedCall); };
        diffTab.Click += (sender, args) => { responseTab = 4; ShowStatusAndResponse(SelectedCall); };
        copyResponseButton.Click += (sender, args) => CopyResponseContent();

        var bodies = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        bodies.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        bodies.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        bodies.Controls.Add(BodyPanel(
            new[] { reqTabBody, reqTabImport },
            new Control[] { copyRequestButton, showNotes, showFullPath },
            requestBody), 0, 0);
        bodies.Controls.Add(BodyPanel(
            new[] { respTabBody, diffTab, respTabExport, respTabTable, verificationTab },
            new Control[] { copyResponseButton },
            responseBody, responseTable, differences), 0, 1);

        split.Panel1.Controls.Add(leftHost);
        split.Panel2.BackColor = Paper;
        split.Panel2.Padding = new Padding(8, 0, 8, 8);
        split.Panel2.Controls.Add(bodies);
        split.Panel2.Controls.Add(details);

        referencePanel.Dock = DockStyle.Fill;
        referencePanel.CloseRequested += (sender, args) => SetReferenceDrawerVisible(false);
        var drawerDivider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Line };
        referenceDrawer.Controls.Add(referencePanel);
        referenceDrawer.Controls.Add(drawerDivider);

        Controls.Add(split);
        Controls.Add(referenceDrawer);
        Controls.Add(HealthBar());
        Controls.Add(WatchBar());
        Controls.Add(header);

        split.SplitterDistance = 630;
        split.Panel1MinSize = 354;
        split.Panel2MinSize = 300;

        UpdateFilterButtons();
        ShowSelectedCall(true);
    }

    private Control BuildFilterBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top, Height = 71, Padding = new Padding(8, 7, 8, 4), BackColor = Paper
        };
        var divider = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Line };

        var filters = new[] { filterKey, filterApi, filterExternal, filterView, filterActions,
            filterAnalysis, filterDesign, filterWrites, filterChanges, filterErrors, filterAll };
        var buttons = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 29, RowCount = 1, ColumnCount = filters.Length, Margin = new Padding(0)
        };
        filterKey.Click += (sender, args) => SetFilter(KeyFilter);
        filterAll.Click += (sender, args) => SetFilter(0);
        filterErrors.Click += (sender, args) => SetFilter(1);
        filterWrites.Click += (sender, args) => SetFilter(2);
        filterChanges.Click += (sender, args) => SetFilter(3);
        filterView.Click += (sender, args) => SetFilter(4);
        filterActions.Click += (sender, args) => SetFilter(9);
        filterApi.Click += (sender, args) => SetFilter(5);
        filterAnalysis.Click += (sender, args) => SetFilter(7);
        filterDesign.Click += (sender, args) => SetFilter(8);
        filterExternal.Click += (sender, args) => SetFilter(6);
        // Give the three-character filters room without wrapping at the default width.
        Action setColumns = () =>
        {
            buttons.ColumnStyles.Clear();
            for (int i = 0; i < buttons.ColumnCount; i++)
            {
                float weight = buttons.RowCount == 1 && filters[i].Text.StartsWith("仅") ? 1.25F : 1F;
                buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
            }
        };
        setColumns();
        foreach (var btn in filters)
        {
            btn.Dock = DockStyle.Fill;
            btn.Margin = new Padding(1, 0, 1, 2);
            buttons.Controls.Add(btn);
        }
        // Keep full labels when the splitter or reference drawer narrows the list.
        int minWidth = TextRenderer.MeasureText("仅写入", filterWrites.Font).Width + 10;
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        buttons.SizeChanged += (sender, args) =>
        {
            int rows = buttons.Width < minWidth * filters.Length ? 2 : 1;
            if (rows == buttons.RowCount) return;
            buttons.SuspendLayout();
            int rowHeight = buttons.Height / buttons.RowCount;
            int extra = rowHeight * (rows - buttons.RowCount);
            // On two rows the first button spans the odd cell. Keep all labels intact.
            buttons.RowCount = rows;
            buttons.ColumnCount = rows == 1 ? filters.Length : (filters.Length + 1) / 2;
            buttons.SetColumnSpan(filterKey, rows);
            setColumns();
            bar.Height += extra;
            buttons.Height = rowHeight * rows;
            buttons.ResumeLayout();
        };

        var searchWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 1, 8, 0) };
        searchBox.TextChanged += (sender, args) => RebuildRows();
        searchBox.HandleCreated += (sender, args) =>
            SendMessage(searchBox.Handle, EmSetCueBanner, (IntPtr)1, "搜索接口、对象、窗口或作用…");
        searchWrap.Controls.Add(searchBox);

        bar.Controls.Add(searchWrap);
        bar.Controls.Add(buttons);
        bar.Controls.Add(divider);
        return bar;
    }

    private void ConfigureCallsGrid()
    {
        calls.Dock = DockStyle.Fill;
        calls.BackgroundColor = Color.White;
        calls.BorderStyle = BorderStyle.None;
        calls.GridColor = Line;
        calls.ReadOnly = true;
        calls.AllowUserToAddRows = false;
        calls.AllowUserToDeleteRows = false;
        calls.AllowUserToResizeRows = false;
        calls.RowHeadersVisible = false;
        calls.MultiSelect = false;
        calls.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        calls.EnableHeadersVisualStyles = false;
        calls.ColumnHeadersDefaultCellStyle.BackColor = Paper;
        calls.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        calls.ColumnHeadersHeight = 32;
        calls.RowTemplate.Height = 29;
        calls.DefaultCellStyle.SelectionBackColor = Color.FromArgb(224, 239, 251);
        calls.DefaultCellStyle.SelectionForeColor = Ink;
        calls.Columns.Add("time", "时间");
        calls.Columns.Add("method", "类型");
        calls.Columns.Add("path", "接口 / 对象");
        calls.Columns.Add("purpose", "作用 / 变化");
        calls.Columns.Add("elapsed", "耗时");
        calls.Columns["elapsed"].ToolTipText="API 显示请求耗时，原生事件显示有来源时钟的 WinEvent 接收延迟";
        calls.Columns.Add("status", "状态");
        calls.Columns["time"].Width = 93;
        calls.Columns["method"].Width = 56;
        calls.Columns["path"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        calls.Columns["path"].FillWeight = 44;
        calls.Columns["purpose"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        calls.Columns["purpose"].FillWeight = 56;
        calls.Columns["elapsed"].Width = 64;
        calls.Columns["elapsed"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        calls.Columns["status"].Width = 64;
        foreach (DataGridViewColumn column in calls.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;

        calls.CellFormatting += FormatCallCell;
        calls.CurrentCellChanged += (sender, args) =>
        {
            if (!insertingCall && SelectedCall != shownCall)
                ShowSelectedCall(false);
        };
    }

    private void FormatCallCell(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= calls.Rows.Count)
            return;
        var call = calls.Rows[e.RowIndex].Tag as ApiCall;
        if (call == null)
            return;

        if (call.StatusCode >= 400 || call.WatchIssue)
            e.CellStyle.BackColor = ErrorTint;

        string col = calls.Columns[e.ColumnIndex].Name;
        if (col == "method")
        {
            e.CellStyle.Font = new Font(calls.Font, FontStyle.Bold);
            switch ((call.Method ?? "").ToUpperInvariant())
            {
                case "分析": e.CellStyle.ForeColor = Color.FromArgb(0, 107, 126); break;
                case "验算": e.CellStyle.ForeColor = Color.FromArgb(150, 67, 10); break;
                case "操作": e.CellStyle.ForeColor = AccentBlue; break;
                case "文件": e.CellStyle.ForeColor = Muted; break;
                case "查看": e.CellStyle.ForeColor = Color.FromArgb(108, 72, 176); break;
                case "外部": e.CellStyle.ForeColor = AccentGreen; break;
                case "待定": e.CellStyle.ForeColor = AccentAmber; break;
                case "监控": e.CellStyle.ForeColor = Muted; break;
                case "GET": e.CellStyle.ForeColor = AccentBlue; break;
                case "POST": e.CellStyle.ForeColor = AccentGreen; break;
                case "PUT": e.CellStyle.ForeColor = AccentAmber; break;
                case "DELETE": e.CellStyle.ForeColor = AccentRed; break;
            }
        }
        else if (col == "status")
        {
            if (call.StatusCode >= 200 && call.StatusCode < 300)
            {
                e.CellStyle.ForeColor = AccentGreen;
                e.CellStyle.Font = new Font(calls.Font, FontStyle.Bold);
            }
            else if (call.StatusCode >= 400)
            {
                e.CellStyle.ForeColor = AccentRed;
                e.CellStyle.Font = new Font(calls.Font, FontStyle.Bold);
            }
        }
    }

    private static Button HeaderButton(string text, int width)
    {
        var btn = new Button
        {
            Text = text, Width = width, Height = 32, FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(33, 64, 91), ForeColor = Color.White,
            Margin = new Padding(6, 0, 0, 0)
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(92, 125, 153);
        return btn;
    }

    private static Button FilterButton(string text)
    {
        var btn = new Button
        {
            Text = text, Width = 58, Height = 24, FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Muted, Margin = new Padding(4, 0, 0, 0),
            Font = new Font("Microsoft YaHei UI", 8.5F)
        };
        btn.FlatAppearance.BorderColor = Line;
        return btn;
    }

    private static Button TabButton(string text)
    {
        var btn = new Button
        {
            Text = text, AutoSize = true, Height = 26, MinimumSize = new Size(68, 26),
            FlatStyle = FlatStyle.Flat, BackColor = Paper, ForeColor = Muted,
            Margin = new Padding(0, 2, 4, 2), Padding = new Padding(6, 0, 6, 0),
            Font = new Font("Microsoft YaHei UI", 8.5F)
        };
        btn.FlatAppearance.BorderColor = Line;
        return btn;
    }

    private static Button CopyButton()
    {
        var btn = new Button
        {
            Text = "复制", Width = 56, Height = 26, FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Muted, Margin = new Padding(8, 0, 0, 0),
            Font = new Font("Microsoft YaHei UI", 8.5F)
        };
        btn.FlatAppearance.BorderColor = Line;
        return btn;
    }

    private static RichTextBox BodyBox()
    {
        return new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false,
            DetectUrls = false, BorderStyle = BorderStyle.None,
            BackColor = Color.White, ForeColor = Ink, Font = new Font("Consolas", 10F)
        };
    }

    private static DataGridView TableBox()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, Visible = false, BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None, GridColor = Line, ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            RowHeadersVisible = false, EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells
        };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Paper;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.ColumnHeadersHeight = 28;
        grid.RowTemplate.Height = 25;
        return grid;
    }

    private static Control BodyPanel(Button[] tabs, Control[] options, params Control[] contents)
    {
        var tabFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Padding = new Padding(0)
        };
        foreach (var tab in tabs)
            tabFlow.Controls.Add(tab);

        var optionFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = new Padding(0, 2, 0, 2)
        };
        foreach (var option in options)
            optionFlow.Controls.Add(option);

        var header = new Panel { Dock = DockStyle.Top, Height = 32 };
        header.Controls.Add(tabFlow);
        header.Controls.Add(optionFlow);

        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 7) };
        foreach (var content in contents)
            panel.Controls.Add(content);
        panel.Controls.Add(header);
        return panel;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            listener.Prefixes.Add(LocalAddress);
            listener.Start();
            listenerStatus.Text = "● 正在监听  " + LocalAddress + "gen/";
            OpenReadApi();
            Task.Run((Func<Task>)Listen);
            var flags=Environment.GetCommandLineArgs().Skip(1).ToArray();
            if ((flags.Contains("--watch") || flags.Contains("--deep")) && !watch.Enabled)ToggleMonitoring();
            if(flags.Contains("--deep"))watch.Sweep();
        }
        catch (HttpListenerException error)
        {
            composeButton.Enabled = false;
            listenerStatus.Text = "● 监听失败  ·  " + error.Message;
            listenerStatus.ForeColor = Color.FromArgb(254, 202, 202);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        closing = true;
        heartbeat.Dispose();painting.Dispose();
        if (exporting != null) exporting.Cancel();
        watch.Dispose();
        listener.Close();
        upstream.Dispose();
        selfProbe.Dispose();
        base.OnFormClosed(e);
    }

    private async Task Listen()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (HttpListenerException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            Task request = Dispatch(context);
        }
    }

    private async Task Dispatch(HttpListenerContext context)
    {
        try
        {
            using (context.Response)
            {
                string path=context.Request.Url.AbsolutePath;
                if (path.StartsWith("/viewer/",StringComparison.OrdinalIgnoreCase))
                    await ReadApi(context);
                else await Forward(context);
            }
        }
        catch (HttpListenerException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (ApplicationException error)
        {
            if (!closing || error.HResult != unchecked((int)0x80070006))
                throw;
        }
    }

    private async Task Forward(HttpListenerContext context)
    {
        var incoming = context.Request;
        string rawPath = incoming.Url == null ? "" : incoming.Url.AbsolutePath;
        if (incoming.Headers["X-MIDAS-Monitor"] != "1" || !IsMonitorPath(rawPath))
        {
            context.Response.StatusCode = 403;
            return;
        }

        string key = Registry.GetValue(RegistryPath, "Key", null) as string;
        byte[] bytes;
        using (var payload = new MemoryStream())
        {
            await incoming.InputStream.CopyToAsync(payload);
            bytes = payload.ToArray();
        }

        string requestText = Encoding.UTF8.GetString(bytes);
        string requestContentType = incoming.HasEntityBody ? incoming.ContentType ?? "application/json" : null;
        string normalizedPath = rawPath.Equals("/gen", StringComparison.OrdinalIgnoreCase) ? "/gen/" : rawPath;
        string apiPath = normalizedPath.TrimEnd('/').ToUpperInvariant();
        string filePath = ReadFileArgument(incoming.HttpMethod, apiPath, requestText);
        bool import = apiPath == "/GEN/DOC/IMPORT" || apiPath == "/GEN/DOC/IMPORTMXT";
        bool export = apiPath == "/GEN/DOC/EXPORT" || apiPath == "/GEN/DOC/EXPORTMXT";
        var call = new ApiCall
        {
            Method = (incoming.HttpMethod ?? "GET").ToUpperInvariant(),
            Path = HideKey(incoming.RawUrl, key),
            RequestContentType = HideKey(requestContentType, key),
            Purpose = HideKey(Describe(incoming, apiPath), key),
            Request = HideKey(requestText, key),
            RequestWithFileName = HideKey(ShortenFileArgument(filePath), key),
            ImportPreview = import ? HideKey(ReadFilePreview(filePath), key) : null
        };
        var write = watch.BeforeRequest(call, apiPath);
        Publish(() => AddCall(call));

        var elapsed = Stopwatch.StartNew();
        int status;
        byte[] response;
        string contentType;
        try
        {
            if (String.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("GEN NX 的本机连接设置中没有 MAPI-Key。");

            Uri targetUri = BuildUpstreamUri(normalizedPath, incoming.Url == null ? "" : incoming.Url.Query);
            using (var message = new HttpRequestMessage(new HttpMethod(call.Method), targetUri))
            {
                message.Headers.Add("MAPI-Key", key);
                if (incoming.HasEntityBody)
                {
                    message.Content = new ByteArrayContent(bytes);
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", requestContentType);
                }
                using (var deadline = new CancellationTokenSource(RequestTimeout(apiPath)))
                using (var reply = await upstream.SendAsync(message, deadline.Token))
                {
                    status = (int)reply.StatusCode;
                    response = await reply.Content.ReadAsByteArrayAsync();
                    contentType = Convert.ToString(reply.Content.Headers.ContentType);
                }
            }
        }
        catch (Exception error)
        {
            status = 502;
            response = Encoding.UTF8.GetBytes(HideKey(error.GetBaseException().Message, key));
            contentType = "text/plain; charset=utf-8";
        }
        if (closing)
            return;

        string captured = HideKey(Encoding.UTF8.GetString(response), key);
        watch.AfterRequest(write, status, captured);
        string exportPreview = null;
        if (export && filePath != null && status >= 200 && status < 300)
        {
            var result = ReadJsonObject(captured);
            if (result != null && !result.ContainsKey("error"))
                exportPreview = HideKey(ReadFilePreview(filePath), key);
        }

        Publish(() =>
        {
            call.Sequence = ++changeSequence;
            call.Completed = DateTime.Now;
            call.StatusCode = status;
            call.Status = status.ToString();
            call.Response = captured;
            call.ExportPreview = exportPreview;
            call.ElapsedMilliseconds = elapsed.ElapsedMilliseconds;
            UpdateConnectionBadge(apiPath, status, captured);

            var row = FindRow(call);
            if (row != null)
            {
                row.Cells["elapsed"].Value = FormatElapsed(call.ElapsedMilliseconds);
                row.Cells["status"].Value = call.Status;
                calls.InvalidateRow(row.Index);
                if (calls.CurrentRow == row)
                    ShowStatusAndResponse(call);
            }
            else if ((activeFilter == 1 || activeFilter == KeyFilter) && MatchesFilter(call))
            {
                int index = allCalls.IndexOf(call);
                if (index >= 0)
                    InsertVisibleCall(call, allCalls.Take(index).Count(MatchesFilter));
            }
        });

        context.Response.StatusCode = status;
        if (!String.IsNullOrEmpty(contentType))
            context.Response.ContentType = contentType;
        if (status != 204 && status != 304 && call.Method != "HEAD")
        {
            context.Response.ContentLength64 = response.Length;
            await context.Response.OutputStream.WriteAsync(response, 0, response.Length);
        }
    }

    private static bool IsMonitorPath(string path)
    {
        return path.Equals("/gen", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("/gen/", StringComparison.OrdinalIgnoreCase);
    }

    private static Uri BuildUpstreamUri(string path, string query)
    {
        string rawHost = Registry.GetValue(RegistryPath, "URI", null) as string;
        if (String.IsNullOrWhiteSpace(rawHost))
            throw new InvalidOperationException("GEN NX 的本机连接设置中没有服务器地址 (URI)。");

        rawHost = rawHost.Trim();
        object rawPort = Registry.GetValue(RegistryPath, "PORT", null);
        int parsedPort;
        bool hasValidPort = Int32.TryParse(Convert.ToString(rawPort), out parsedPort) &&
                            parsedPort > 0 && parsedPort <= 65535;

        Uri baseUri;
        if (rawHost.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            rawHost.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(rawHost, UriKind.Absolute, out baseUri))
                throw new InvalidOperationException("GEN NX 连接地址格式无效：" + rawHost);
            var builder = new UriBuilder(baseUri);
            if (hasValidPort && baseUri.IsDefaultPort)
                builder.Port = parsedPort;
            builder.Path = builder.Path.TrimEnd('/') + path;
            builder.Query = (query ?? "").TrimStart('?');
            return builder.Uri;
        }

        int port = hasValidPort ? parsedPort : 443;
        var target = new UriBuilder(Uri.UriSchemeHttps, rawHost.TrimEnd('/'), port, path);
        target.Query = (query ?? "").TrimStart('?');
        return target.Uri;
    }

    private static TimeSpan RequestTimeout(string apiPath)
    {
        switch (apiPath)
        {
            case "/GEN/DOC/ANAL":
            case "/GEN/DOC/IMPORT":
            case "/GEN/DOC/IMPORTMXT":
            case "/GEN/DOC/EXPORT":
            case "/GEN/DOC/EXPORTMXT":
            case "/GEN/POST/TABLE":
                return TimeSpan.FromMinutes(10);
            default:
                return TimeSpan.FromSeconds(100);
        }
    }

    private static string HideKey(string text, string key)
    {
        return text == null || String.IsNullOrEmpty(key) ? text : text.Replace(key, "[已隐藏]");
    }

    private static string ReadFileArgument(string method, string apiPath, string body)
    {
        if (!String.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) || String.IsNullOrWhiteSpace(body))
            return null;

        switch (apiPath)
        {
            case "/GEN/DOC/OPEN":
            case "/GEN/DOC/SAVEAS":
            case "/GEN/DOC/IMPORT":
            case "/GEN/DOC/EXPORT":
            case "/GEN/DOC/IMPORTMXT":
            case "/GEN/DOC/EXPORTMXT":
                break;
            default:
                return null;
        }

        var values = ReadJsonObject(body);
        object argument;
        if (values == null || values.Count != 1 || !values.TryGetValue("Argument", out argument))
            return null;

        return argument as string;
    }

    internal static Dictionary<string, object> ReadJsonObject(string text)
    {
        if (String.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            return serializer.DeserializeObject(text) as Dictionary<string, object>;
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string ShortenFileArgument(string path)
    {
        if (String.IsNullOrEmpty(path))
            return null;

        int separator = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
        return separator >= 0 && separator < path.Length - 1
            ? "{\"Argument\": " + new JavaScriptSerializer().Serialize(path.Substring(separator + 1)) + "}"
            : null;
    }

    private static string ReadFilePreview(string filePath)
    {
        if (String.IsNullOrWhiteSpace(filePath))
            return null;

        try
        {
            string extension = Path.GetExtension(filePath);
            if (!String.Equals(extension, ".mgt", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(extension, ".mgtx", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
                return "（该文件类型无法按文本预览）";

            try
            {
                return File.ReadAllText(filePath, new UTF8Encoding(false, true));
            }
            catch (DecoderFallbackException)
            {
                return File.ReadAllText(filePath, Encoding.GetEncoding(54936));
            }
        }
        catch (IOException)
        {
            return "（本机无法读取该文件）";
        }
        catch (UnauthorizedAccessException)
        {
            return "（本机没有该文件的读取权限）";
        }
        catch (ArgumentException)
        {
            return "（文件路径无效）";
        }
        catch (NotSupportedException)
        {
            return "（文件路径无法预览）";
        }
    }

    private static string Describe(HttpListenerRequest request, string apiPath)
    {
        string note = request.Headers["X-MIDAS-Purpose"];
        if (!String.IsNullOrWhiteSpace(note))
            return SafeUnescape(note).Replace('\r', ' ').Replace('\n', ' ').Trim();

        string method = (request.HttpMethod ?? "").ToUpperInvariant();
        string purpose;
        if (OperationPurposes.TryGetValue(method + " " + apiPath, out purpose))
            return purpose;

        string action;
        string data;
        if (DatabaseActions.TryGetValue(method, out action) &&
            DatabaseObjects.TryGetValue(apiPath, out data))
            return action + data;

        return "未收录说明";
    }

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private void UpdateConnectionBadge(string apiPath, int status, string captured)
    {
        if (status >= 200 && status < 300)
        {
            string unitInfo = TryReadUnitSummary(apiPath, captured);
            connectionBadge.Text = unitInfo != null
                ? "·  GEN NX 已连接 (" + unitInfo + ")"
                : "·  GEN NX 已连接";
            connectionBadge.ForeColor = Color.FromArgb(134, 239, 172);
        }
        else if (status == 404 && captured != null && captured.IndexOf("client does not exist", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            connectionBadge.Text = "·  GEN NX 未连接";
            connectionBadge.ForeColor = Color.FromArgb(253, 224, 71);
        }
        else if (status == 502)
        {
            connectionBadge.Text = "·  连接失败 (502)";
            connectionBadge.ForeColor = Color.FromArgb(254, 202, 202);
        }
    }

    private static string TryReadUnitSummary(string apiPath, string captured)
    {
        if (apiPath != "/GEN/DB/UNIT")
            return null;
        var root = ReadJsonObject(captured);
        if (root == null)
            return null;
        object unitObj;
        if (!root.TryGetValue("UNIT", out unitObj))
            return null;
        var unitMap = unitObj as Dictionary<string, object>;
        if (unitMap == null)
            return null;
        object rowObj;
        if (!unitMap.TryGetValue("1", out rowObj))
            return null;
        var row = rowObj as Dictionary<string, object>;
        if (row == null)
            return null;
        object force;
        object dist;
        row.TryGetValue("FORCE", out force);
        row.TryGetValue("DIST", out dist);
        if (force == null && dist == null)
            return null;
        return Convert.ToString(force) + ", " + Convert.ToString(dist);
    }

    private async Task TestConnectionAsync()
    {
        testButton.Enabled = false;
        testButton.Text = "检测中...";
        try
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, LocalAddress + "gen/db/UNIT"))
            {
                req.Headers.Add("X-MIDAS-Monitor", "1");
                req.Headers.Add("X-MIDAS-Purpose", Uri.EscapeDataString("测试 GEN NX 连接并读取单位"));
                using (var resp = await selfProbe.SendAsync(req))
                {
                    await resp.Content.ReadAsByteArrayAsync();
                }
            }
        }
        catch
        {
            // Status badge and call row already reflect the outcome.
        }
        finally
        {
            if (!IsDisposed)
            {
                testButton.Enabled = true;
                testButton.Text = "测试连接";
            }
        }
    }

    private void Publish(Action action)
    {
        if (closing || IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (!closing)
                    action();
            }));
        }
        catch (InvalidOperationException)
        {
            if (!closing && !IsDisposed && IsHandleCreated)
                throw;
        }
    }

    private void AddCall(ApiCall call)
    {
        int pos=0;
        while(pos<allCalls.Count && allCalls[pos].Time>call.Time) pos++;
        call.Sequence = ++changeSequence;
        allCalls.Insert(pos,call);
        if (MatchesFilter(call))
            InsertVisibleCall(call, pos==0?0:allCalls.Take(pos).Count(MatchesFilter));
    }

    private void InsertVisibleCall(ApiCall call, int index)
    {
        var previous = calls.CurrentRow;
        bool follow = previous == null || (previous.Index == 0 && index == 0);
        var row = CreateGridRow(call);

        insertingCall = true;
        try
        {
            calls.Rows.Insert(index, row);
            if (follow)
            {
                calls.CurrentCell = row.Cells[0];
                calls.FirstDisplayedScrollingRowIndex = 0;
            }
            else if (calls.CurrentRow != previous)
            {
                calls.CurrentCell = previous.Cells[0];
            }
        }
        finally
        {
            insertingCall = false;
        }

        if (follow)
            ShowSelectedCall(true);
    }

    private DataGridViewRow CreateGridRow(ApiCall call)
    {
        var row = new DataGridViewRow { Tag = call };
        row.CreateCells(
            calls,
            call.Time.ToString("HH:mm:ss.fff"),
            call.Method,
            call.Path,
            call.ListPurpose,
            call.Native==null? FormatElapsed(call.ElapsedMilliseconds) : call.Native.SourceMs.HasValue ? call.Native.SourceMs.Value.ToString("0")+" ms" : "",
            call.Status);
        return row;
    }

    private static string FormatElapsed(long? ms)
    {
        if (!ms.HasValue)
            return "";
        return ms.Value >= 1000 ? (ms.Value / 1000.0).ToString("0.0") + " s" : ms.Value + " ms";
    }

    private DataGridViewRow FindRow(ApiCall call)
    {
        return calls.Rows.Cast<DataGridViewRow>().FirstOrDefault(item => item.Tag == call);
    }

    // Presentation only. Both exporters still use the unfiltered history of their own scope.
    private static bool IsKeyEvent(ApiCall call)
    {
        if (call.EvidenceOnly && !call.WatchIssue) return false;
        if (call.IsChange || call.StatusCode >= 400) return true;
        if (!call.IsObservation)
            return call.WatchIssue || !String.Equals(call.Method, "GET", StringComparison.OrdinalIgnoreCase);
        if (call.Native == null)
            return call.Method == "监控" || call.WatchIssue;

        switch (call.Native.Kind)
        {
            case "apply": case "mode":
            case "analysis-start": case "analysis-done":
            case "design-start": case "design-done":
            case "fault": case "warning":
                return true;
            case "file":
                return call.Path == ".MGBX" || call.Path == ".MGB" || call.Status == "待确认";
            case "command":
                if (call.EditTargets != null) return !call.EditChecked;
                return Regex.IsMatch(call.Native.Text, @"^(撤销|撤消|重做|保存|另存为|导入)$");
            default:
                // A pre-baseline choice can have WatchIssue set without being an error.
                return false;
        }
    }

    private bool MatchesFilter(ApiCall call)
    {
        if (activeFilter == KeyFilter && !IsKeyEvent(call)) return false;
        if (activeFilter == 1 && call.StatusCode < 400 && !call.WatchIssue)
            return false;
        if (activeFilter == 7 && call.Method!="分析" && (call.Path??"").IndexOf("/doc/ANAL",StringComparison.OrdinalIgnoreCase)<0) return false;
        if (activeFilter == 8 && call.Method!="验算" && (call.Path??"").IndexOf("STEELCODECHECK",StringComparison.OrdinalIgnoreCase)<0) return false;
        if (activeFilter == 3 && !call.IsChange) return false;
        if (activeFilter == 4 && !call.IsView) return false;
        if (activeFilter == 9 && call.Method != "操作") return false;
        if (activeFilter == 5 && call.IsObservation) return false;
        if (activeFilter == 6 && (!call.IsObservation || !call.IsChange)) return false;
        if (activeFilter == 2 && (call.IsObservation || String.Equals(call.Method, "GET", StringComparison.OrdinalIgnoreCase)))
            return false;

        string keyword = searchBox.Text.Trim();
        if (keyword.Length == 0)
            return true;

        return (call.Path != null && call.Path.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) ||
               (call.ListPurpose != null && call.ListPurpose.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) ||
               (call.Model != null && call.Model.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) ||
               (call.Method != null && call.Method.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private void SetFilter(int mode)
    {
        activeFilter = mode;
        UpdateFilterButtons();
        RebuildRows();
    }

    private void UpdateFilterButtons()
    {
        bool key = activeFilter == KeyFilter;
        calls.Columns["elapsed"].Visible = !key;
        calls.Columns["path"].HeaderText = key ? "对象" : "接口 / 对象";
        calls.Columns["path"].MinimumWidth = key ? 52 : 5;
        calls.Columns["path"].FillWeight = key ? 30 : 44;
        calls.Columns["purpose"].HeaderText = key ? "摘要" : "作用 / 变化";
        calls.Columns["purpose"].FillWeight = key ? 70 : 56;
        StyleFilterButton(filterKey, key);
        StyleFilterButton(filterAll, activeFilter == 0);
        StyleFilterButton(filterErrors, activeFilter == 1);
        StyleFilterButton(filterWrites, activeFilter == 2);
        StyleFilterButton(filterChanges, activeFilter == 3);
        StyleFilterButton(filterView, activeFilter == 4);
        StyleFilterButton(filterActions, activeFilter == 9);
        StyleFilterButton(filterAnalysis, activeFilter == 7);
        StyleFilterButton(filterDesign, activeFilter == 8);
        StyleFilterButton(filterApi, activeFilter == 5);
        StyleFilterButton(filterExternal, activeFilter == 6);
    }

    private static void StyleFilterButton(Button btn, bool active)
    {
        btn.BackColor = active ? Color.FromArgb(224, 239, 251) : Color.White;
        btn.ForeColor = active ? AccentBlue : Muted;
        btn.FlatAppearance.BorderColor = active ? AccentBlue : Line;
    }

    private void RebuildRows()
    {
        var previouslySelected = SelectedCall;
        insertingCall = true;
        try
        {
            calls.Rows.Clear();
            DataGridViewRow restoreRow = null;
            foreach (var call in allCalls)
            {
                if (!MatchesFilter(call))
                    continue;
                var row = CreateGridRow(call);
                calls.Rows.Add(row);
                if (call == previouslySelected)
                    restoreRow = row;
            }
            if (restoreRow != null)
                calls.CurrentCell = restoreRow.Cells[0];
            else if (calls.Rows.Count > 0)
                calls.CurrentCell = calls.Rows[0].Cells[0];
        }
        finally
        {
            insertingCall = false;
        }
        ShowSelectedCall(true);
    }

    private void ClearCalls()
    {
        watch.Clear();
        snapshot = null;
        coverage.Enabled = false;
        allCalls.Clear();
        pendingEdits.Clear();
        readSession=Guid.NewGuid().ToString("N");changeSequence=0;
        insertingCall = true;
        try
        {
            calls.Rows.Clear();
        }
        finally
        {
            insertingCall = false;
        }
        ShowSelectedCall(true);
    }

    private void WriteSessionLog(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# MIDAS API 请求会话日志");
        sb.AppendLine();
        sb.AppendLine("- 导出时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("- 记录总数: " + allCalls.Count);
        sb.AppendLine();
        if (snapshot != null)
            snapshot.AppendLog(sb, watchStatus.Text);
        sb.AppendLine("**历史日志，未进行当前模型一致性核对。**");
        AppendCalls(sb, Enumerable.Reverse(allCalls), false);
        SaveNew(path, Encoding.UTF8.GetBytes(sb.ToString()));
    }

    internal static void AppendCalls(StringBuilder sb, IEnumerable<ApiCall> rows, bool shorten)
    {
        foreach (var call in rows)
        {
            if (call.IsObservation)
            {
                AppendObservation(sb, call);
                continue;
            }
            sb.AppendLine("## [" + call.Time.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + call.Method + " " + call.Path);
            if (call.Model != null) sb.AppendLine("- 模型  " + call.Model);
            sb.AppendLine("- 事件 "+call.EventId+" · 请求时最近版本 "+
                (call.RequestRevision.HasValue?"V"+call.RequestRevision.Value:"未绑定")+
                (call.Delta==null?"":" · 回读关联 V"+call.Revision));
            sb.AppendLine("- 作用: " + call.Purpose);
            if (call.Verdict != null) sb.AppendLine("- 写入核对  " + call.Verdict);
            sb.AppendLine("- 状态: " + call.Status + (call.ElapsedMilliseconds.HasValue ? " (" + call.ElapsedMilliseconds + " ms)" : ""));
            sb.AppendLine();
            sb.AppendLine("### 请求正文");
            sb.AppendLine("```json");
            string body = shorten ? call.RequestWithFileName ?? call.Request : call.Request;
            sb.AppendLine(String.IsNullOrEmpty(body) ? "（无请求正文）" : MidasLineNotes.FormatJson(body));
            sb.AppendLine("```");
            AppendFileSection(sb, "导入文件", call.ImportPreview);
            if (!String.IsNullOrEmpty(call.Response))
            {
                sb.AppendLine("### 响应正文");
                sb.AppendLine("```json");
                sb.AppendLine(MidasLineNotes.FormatJson(shorten ? ShareText(call.Response) : call.Response));
                sb.AppendLine("```");
            }
            AppendFileSection(sb, "导出文件", call.ExportPreview);
            AppendFileSection(sb, "模型回读", call.Verification);
            sb.AppendLine();
        }
    }

    private static void AppendFileSection(StringBuilder log, string title, string content)
    {
        if (content == null)
            return;
        log.AppendLine("### " + title);
        log.AppendLine("```");
        log.Append(content);
        if (!content.EndsWith("\n", StringComparison.Ordinal))
            log.AppendLine();
        log.AppendLine("```");
    }

    private ApiCall SelectedCall
    {
        get { return calls.CurrentRow == null ? null : calls.CurrentRow.Tag as ApiCall; }
    }

    private void ShowSelectedCall(bool force)
    {
        var call = SelectedCall;
        if (!force && call == shownCall)
            return;

        if (call != shownCall)
        {
            requestTab = 0;
            responseTab = call != null && call.IsObservation && call.IsChange ? 4 : 0;
            shownCall = call;
        }
        ShowRequestBody(call);
        ShowStatusAndResponse(call);
        referencePanel.Follow(call != null && call.IsObservation ? null : call);
    }

    private void ShowRequestBody(ApiCall call)
    {
        bool observed = call != null && call.IsObservation;
        reqTabBody.Text = observed ? (call.IsChange ? "变化前" : call.IsView ? "观测前" : "监控事件") : "请求正文";
        showNotes.Visible = !observed;
        bool hasImport = call != null && call.ImportPreview != null;
        reqTabImport.Visible = hasImport;
        if (hasImport)
            reqTabImport.Text = "导入文件 (" + CountLines(call.ImportPreview) + "行)";
        if (requestTab == 1 && !hasImport)
            requestTab = 0;

        StyleTabButton(reqTabBody, requestTab == 0);
        StyleTabButton(reqTabImport, requestTab == 1);

        string shortened = call == null ? null : call.RequestWithFileName;
        showFullPath.Visible = requestTab == 0 && shortened != null;

        if (call == null)
        {
            currentRequestText = "";
            requestBody.Clear();
            return;
        }

        if (observed)
        {
            if(call.Native!=null)reqTabBody.Text="事件信息";
            currentRequestText = call.Native!=null ? NativeInfo(call) : call.IsChange ? MidasLineNotes.FormatJson(call.Request) : call.IsView ? call.Request :
                call.Path + Environment.NewLine + call.Purpose;
            requestBody.Text = currentRequestText;
            return;
        }
        string text;
        if (requestTab == 1)
        {
            text = showNotes.Checked ? MidasLineNotes.FileContent(call.ImportPreview) : call.ImportPreview;
        }
        else
        {
            string body = String.IsNullOrEmpty(call.Request)
                ? "（无请求正文）"
                : (!showFullPath.Checked && shortened != null ? shortened : call.Request);
            if (showNotes.Checked)
            {
                text = MidasLineNotes.Request(call, body);
            }
            else
            {
                text = call.Method + " " + call.Path;
                if (!String.IsNullOrEmpty(call.RequestContentType))
                    text += Environment.NewLine + "Content-Type: " + call.RequestContentType;
                text += Environment.NewLine + Environment.NewLine + MidasLineNotes.FormatJson(body);
            }
        }

        currentRequestText = text;
        RenderBodyText(requestBody, text);
    }

    private void ShowStatusAndResponse(ApiCall call)
    {
        bool comparing = ShowDifferences(call);
        if (call != null && call.IsObservation) { ShowObservation(call); return; }
        respTabBody.Text = "响应正文";
        verificationTab.Visible = call != null && call.Verification != null;
        StyleTabButton(verificationTab, responseTab == 3);
        details.Text = call == null ? "等待第一条 API 请求" : call.Method + "  " + call.Path +
            Environment.NewLine + call.Status +
            (call.ElapsedMilliseconds.HasValue ? "   ·   " + FormatElapsed(call.ElapsedMilliseconds) : "") +
            Environment.NewLine + call.ListPurpose;

        bool hasExport = call != null && call.ExportPreview != null;
        respTabExport.Visible = hasExport;
        if (hasExport)
            respTabExport.Text = "导出文件 (" + CountLines(call.ExportPreview) + "行)";
        if (responseTab == 1 && !hasExport)
            responseTab = 0;

        List<string> tableColumns = null;
        List<string[]> tableRows = null;
        bool hasTable = call != null && TryExtractTable(call, out tableColumns, out tableRows);
        respTabTable.Visible = hasTable;
        if (hasTable)
            respTabTable.Text = "表格预览 (" + tableRows.Count + "行)";
        if (responseTab == 2 && !hasTable)
            responseTab = 0;

        StyleTabButton(respTabBody, responseTab == 0);
        StyleTabButton(respTabExport, responseTab == 1);
        StyleTabButton(respTabTable, responseTab == 2);

        if (call == null)
        {
            currentResponseText = "";
            responseTable.Visible = false;
            responseBody.Visible = true;
            responseBody.Clear();
            return;
        }

        if (comparing) return;
        if (responseTab == 2 && hasTable)
        {
            PopulateResponseTable(tableColumns, tableRows);
            responseBody.Visible = false;
            responseTable.Visible = true;
            currentResponseText = BuildTsv(tableColumns, tableRows);
            return;
        }

        responseTable.Visible = false;
        responseBody.Visible = true;
        if (responseTab == 3 && call.Verification != null)
        {
            currentResponseText = call.Verification;
            responseBody.Text = currentResponseText;
            return;
        }
        string text;
        if (responseTab == 1)
        {
            text = showNotes.Checked ? MidasLineNotes.FileContent(call.ExportPreview) : call.ExportPreview;
        }
        else
        {
            string raw = call.Response ?? "（等待响应）";
            text = showNotes.Checked ? MidasLineNotes.Json(raw) : MidasLineNotes.FormatJson(raw);
        }

        currentResponseText = text;
        RenderBodyText(responseBody, text);
    }

    private void RenderBodyText(RichTextBox box, string text)
    {
        if (String.IsNullOrEmpty(text))
        {
            box.Clear();
            return;
        }

        if (showNotes.Checked && text.Length <= MaxColorizeChars)
        {
            try
            {
                box.Rtf = MidasLineNotes.BuildColorizedRtf(text, box.Font.Name, box.Font.SizeInPoints);
                return;
            }
            catch (ArgumentException)
            {
            }
        }
        box.Text = text;
    }

    private void PopulateResponseTable(List<string> columns, List<string[]> rows)
    {
        responseTable.Columns.Clear();
        responseTable.Rows.Clear();
        foreach (string col in columns)
            responseTable.Columns.Add(col, col);
        foreach (string[] row in rows)
            responseTable.Rows.Add(row);
    }

    private static bool TryExtractTable(ApiCall call, out List<string> columns, out List<string[]> rows)
    {
        columns = null;
        rows = null;

        string json = !String.IsNullOrEmpty(call.Response) && call.Response.TrimStart().StartsWith("{")
            ? call.Response
            : (!String.IsNullOrEmpty(call.Request) && call.Request.TrimStart().StartsWith("{") ? call.Request : null);
        if (json == null)
            return false;

        var root = ReadJsonObject(json);
        if (root == null)
            return false;

        // Pattern 1: POST /GEN/POST/TABLE -> { "HEAD": [...], "DATA": [[...], ...] } or nested under table key
        if (TryExtractHeadData(root, out columns, out rows))
            return true;
        foreach (var entry in root.Values)
        {
            var nested = entry as Dictionary<string, object>;
            if (nested != null && TryExtractHeadData(nested, out columns, out rows))
                return true;
        }

        // Pattern 2: DB entity map -> { "NODE": { "1": { "X": 0, ... } } } or { "Assign": { "1": { ... } } }
        foreach (string key in new[] { "NODE", "ELEM", "MATL", "SECT", "UNIT", "STLD", "Assign" })
        {
            object sectionObj;
            if (!root.TryGetValue(key, out sectionObj))
                continue;
            var map = sectionObj as Dictionary<string, object>;
            if (map != null && TryExtractEntityMap(map, out columns, out rows))
                return true;
        }
        return false;
    }

    private static bool TryExtractHeadData(Dictionary<string, object> obj, out List<string> columns, out List<string[]> rows)
    {
        columns = null;
        rows = null;
        object headObj;
        object dataObj;
        if (!obj.TryGetValue("HEAD", out headObj) || !obj.TryGetValue("DATA", out dataObj))
            return false;

        var headList = headObj as object[];
        var dataList = dataObj as object[];
        if (headList == null || dataList == null || headList.Length == 0)
            return false;

        columns = headList.Select(x => Convert.ToString(x)).ToList();
        rows = new List<string[]>(dataList.Length);
        foreach (object item in dataList)
        {
            var arr = item as object[];
            if (arr == null)
                continue;
            var vals = new string[columns.Count];
            for (int i = 0; i < columns.Count; i++)
                vals[i] = i < arr.Length ? Convert.ToString(arr[i]) : "";
            rows.Add(vals);
        }
        return rows.Count > 0;
    }

    private static bool TryExtractEntityMap(Dictionary<string, object> map, out List<string> columns, out List<string[]> rows)
    {
        columns = null;
        rows = null;
        if (map.Count == 0)
            return false;

        var fieldSet = new List<string>();
        var items = new List<KeyValuePair<string, Dictionary<string, object>>>();
        foreach (var pair in map)
        {
            var props = pair.Value as Dictionary<string, object>;
            if (props == null)
                return false;
            items.Add(new KeyValuePair<string, Dictionary<string, object>>(pair.Key, props));
            foreach (string propKey in props.Keys)
            {
                if (!fieldSet.Contains(propKey))
                    fieldSet.Add(propKey);
            }
        }
        if (fieldSet.Count == 0)
            return false;

        columns = new List<string>(fieldSet.Count + 1) { "ID" };
        columns.AddRange(fieldSet);
        rows = new List<string[]>(items.Count);
        foreach (var item in items)
        {
            var vals = new string[columns.Count];
            vals[0] = item.Key;
            for (int i = 0; i < fieldSet.Count; i++)
            {
                object v;
                item.Value.TryGetValue(fieldSet[i], out v);
                vals[i + 1] = FormatCellValue(v);
            }
            rows.Add(vals);
        }
        return true;
    }

    private static string FormatCellValue(object value)
    {
        if (value == null)
            return "";
        var arr = value as object[];
        if (arr != null)
            return "[" + String.Join(", ", arr.Select(x => Convert.ToString(x))) + "]";
        var dict = value as Dictionary<string, object>;
        if (dict != null)
            return new JavaScriptSerializer().Serialize(dict);
        return Convert.ToString(value);
    }

    private static string BuildTsv(List<string> columns, List<string[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(String.Join("\t", columns));
        foreach (var row in rows)
            sb.AppendLine(String.Join("\t", row));
        return sb.ToString();
    }

    private static void StyleTabButton(Button btn, bool active)
    {
        btn.BackColor = active ? Color.White : Paper;
        btn.ForeColor = active ? AccentBlue : Muted;
        btn.FlatAppearance.BorderColor = active ? AccentBlue : Line;
    }

    private static int CountLines(string text)
    {
        if (String.IsNullOrEmpty(text))
            return 0;
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                lines++;
        }
        return lines;
    }

    private void CopyResponseContent()
    {
        CopyText(responseTab == 4 ? differences.AsText() : currentResponseText, copyResponseButton);
    }

    private void CopyText(string text, Button trigger)
    {
        if (String.IsNullOrEmpty(text))
            return;

        try
        {
            Clipboard.SetText(text);
            string original = trigger.Text;
            trigger.Text = "已复制";
            var timer = new System.Windows.Forms.Timer { Interval = 1200 };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                timer.Dispose();
                if (!IsDisposed)
                    trigger.Text = original;
            };
            timer.Start();
        }
        catch (ExternalException)
        {
        }
    }

    private void ToggleReferenceDrawer()
    {
        SetReferenceDrawerVisible(!referenceDrawer.Visible);
    }

    private void SetReferenceDrawerVisible(bool visible)
    {
        if (visible == referenceDrawer.Visible)
            return;
        if (visible)
            listWidthBeforeReference = split.SplitterDistance;
        referenceDrawer.Visible = visible;
        int desired = visible ? Math.Min(listWidthBeforeReference, split.ClientSize.Width * 2 / 5)
                              : listWidthBeforeReference;
        split.SplitterDistance = Math.Max(split.Panel1MinSize,
            Math.Min(desired, split.ClientSize.Width - split.SplitterWidth - split.Panel2MinSize));
        referenceButton.BackColor = visible ? Color.FromArgb(46, 90, 128) : Color.FromArgb(33, 64, 91);
        if (visible)
            referencePanel.Follow(SelectedCall != null && SelectedCall.IsObservation ? null : SelectedCall);
    }
}
