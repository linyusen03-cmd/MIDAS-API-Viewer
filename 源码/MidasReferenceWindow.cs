using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

internal sealed class MidasReferencePanel : UserControl
{
    private const string ApiManual = "https://support.midasuser.com/hc/en-us/articles/33016922742937-MIDAS-API-Online-Manual";
    private const string NodeManual = "https://support.midasuser.com/hc/en-us/articles/35806845654169-Node";
    private const string ImportManual = "https://support.midasuser.com/hc/en-us/articles/35994365225113-Import-to-mct-mgt";
    private const string ExportManual = "https://support.midasuser.com/hc/en-us/articles/35994462805017-Export-to-mct-mgt";
    private const string MgtManual = "https://manual.midasuser.com/KR/Gen/935/MGT_Command_Quick_Reference.htm";

    private readonly ComboBox topics = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox contents = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BackColor = Color.White,
        ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Consolas", 9.5F)
    };
    private readonly LinkLabel officialLink = new LinkLabel
    {
        Dock = DockStyle.Fill, Text = "打开官方手册", TextAlign = ContentAlignment.MiddleLeft
    };
    private ApiCall currentCall;

    public event EventHandler CloseRequested;

    public MidasReferencePanel()
    {
        BackColor = Color.FromArgb(246, 248, 251);
        ForeColor = Color.FromArgb(23, 39, 57);
        Font = new Font("Microsoft YaHei UI", 9F);
        Width = 370;
        Padding = new Padding(10, 8, 12, 10);

        var headerBar = new Panel { Dock = DockStyle.Top, Height = 30 };
        var headerLabel = new Label
        {
            Text = "MIDAS 格式参考", Dock = DockStyle.Fill,
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        var closeButton = new Button
        {
            Text = "×", Dock = DockStyle.Right, Width = 28, FlatStyle = FlatStyle.Flat,
            BackColor = BackColor, ForeColor = Color.FromArgb(85, 103, 124),
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.Click += (sender, args) =>
        {
            var handler = CloseRequested;
            if (handler != null)
                handler(this, EventArgs.Empty);
        };
        headerBar.Controls.Add(headerLabel);
        headerBar.Controls.Add(closeButton);

        title.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        contents.AccessibleName = "格式示例与字段说明";

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0), ColumnCount = 1, RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        topics.Margin = new Padding(0, 2, 0, 6);
        title.Height = 28;
        title.Margin = new Padding(0, 0, 0, 4);
        officialLink.Height = 26;
        officialLink.Margin = new Padding(0, 6, 0, 0);

        layout.Controls.Add(topics, 0, 0);
        layout.Controls.Add(title, 0, 1);
        layout.Controls.Add(contents, 0, 2);
        layout.Controls.Add(officialLink, 0, 3);
        Controls.Add(layout);
        Controls.Add(headerBar);

        topics.Items.AddRange(new object[]
        {
            "跟随当前请求", "API 手册索引", "节点接口", "MGT 导入", "MGT 导出", "MGT 文件格式"
        });
        topics.SelectedIndexChanged += (sender, args) => ShowTopic();
        officialLink.LinkClicked += (sender, args) => OpenOfficialManual();
        topics.SelectedIndex = 0;
    }

    private void OpenOfficialManual()
    {
        string url = officialLink.Tag as string;
        if (String.IsNullOrEmpty(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            MessageBox.Show(this, "无法打开浏览器：" + error.Message, "打开官方手册失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal void Follow(ApiCall call)
    {
        if (currentCall == call)
            return;

        currentCall = call;
        if (topics.SelectedIndex == 0)
            ShowTopic();
    }

    private void ShowTopic()
    {
        string path = currentCall == null || currentCall.Path == null
            ? ""
            : currentCall.Path.Split('?')[0].TrimEnd('/').ToUpperInvariant();
        int topic = topics.SelectedIndex;
        if (topic == 0)
        {
            switch (path)
            {
                case "/GEN/DB/NODE": topic = 2; break;
                case "/GEN/DOC/IMPORTMXT": topic = 3; break;
                case "/GEN/DOC/EXPORTMXT": topic = 4; break;
                default: topic = 1; break;
            }
        }

        switch (topic)
        {
            case 2:
                ShowPage("节点接口  ·  /gen/db/NODE", NodeManual,
                    @"GET /gen/db/NODE
读取节点。此查询的请求正文为空。

POST /gen/db/NODE
用 Assign 指定节点编号和坐标。例如：

{
  ""Assign"": {
    ""1"": { ""X"": 0, ""Y"": 0, ""Z"": 0 },
    ""2"": { ""X"": 6, ""Y"": 0, ""Z"": 0 }
  }
}

数字键是节点编号。
X、Y、Z 是全局坐标，长度按模型的单位设置读取。");
                break;
            case 3:
                ShowPage("MGT 导入  ·  /gen/doc/IMPORTMXT", ImportManual,
                    @"POST /gen/doc/IMPORTMXT

{
  ""Argument"": ""C:\\MIDAS\\grid.mgt""
}

Argument 指定 MIDAS 要读取的本机 MGT 文件。
请求区可切换到“导入文件”查看全文。
上方下拉框可切换到 MGT 文件格式。");
                break;
            case 4:
                ShowPage("MGT 导出  ·  /gen/doc/EXPORTMXT", ExportManual,
                    @"POST /gen/doc/EXPORTMXT

{
  ""Argument"": ""C:\\MIDAS\\grid-export.mgt""
}

Argument 指定 MIDAS 写出 MGT 的本机路径。
响应区可切换到“导出文件”查看全文。
上方下拉框可切换到 MGT 文件格式。");
                break;
            case 5:
                ShowPage("MGT 文件格式", MgtManual,
                    @"*GRIDLINE
   NAME=Grid-Example
   X=0, 6, 12
   Y=0, 4, 8
   AXIS_ANGLE=0, 0
   ORIGIN_POS=0, 0

NAME 是轴网名称。
X、Y 是两组轴线的累计坐标。
AXIS_ANGLE 是角度参数，ORIGIN_POS 是原点坐标。

*NODE
   1, 0, 0, 0
   2, 6, 0, 0

节点行按编号、X、Y、Z 排列。

*ELEMENT
单元行包括编号、类型、材料、截面和连接节点等字段。具体顺序按单元类型查阅手册。");
                break;
            default:
                string selected = currentCall == null || topics.SelectedIndex != 0
                    ? "" : "当前请求  " + currentCall.Method + " " + currentCall.Path + Environment.NewLine +
                        Environment.NewLine;
                ShowPage("MIDAS API 手册索引", ApiManual, selected +
                    @"在官方索引中用 API 路径搜索接口。

DOC 查项目打开、保存、导入、导出等命令。
DB 查节点、单元、截面、材料、荷载等数据。
接口页面列出可用方法、JSON 字段和示例。

上方下拉框可以直接查看内置的节点、导入、导出和 MGT 文件示例。");
                break;
        }
    }

    private void ShowPage(string heading, string url, string text)
    {
        title.Text = heading;
        contents.Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        officialLink.Tag = url;
    }
}
