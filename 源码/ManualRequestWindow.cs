using System;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ManualRequestWindow : Form
{
    private readonly Uri relay;
    private readonly HttpClient client = new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false
    }) { Timeout = TimeSpan.FromMinutes(11) };
    private readonly ComboBox method = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox path = new TextBox { Dock = DockStyle.Fill, Text = "/gen/db/UNIT" };
    private readonly TextBox body = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Both,
        MaxLength = 0, WordWrap = false, Font = new Font("Consolas", 10F)
    };
    private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button send = new Button { Text = "发送", Dock = DockStyle.Fill };

    public ManualRequestWindow(Uri relay)
    {
        this.relay = relay;
        Text = "手写 MIDAS 请求";
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 360);
        MinimumSize = new Size(390, 260);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 24, 34, 26 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.Controls.Add(new Label { Text = "方法", AutoSize = true }, 0, 0);
        layout.Controls.Add(new Label { Text = "API 路径", AutoSize = true }, 1, 0);
        layout.Controls.Add(method, 0, 1);
        layout.Controls.Add(path, 1, 1);
        var bodyLabel = new Label { Text = "请求正文（JSON）", AutoSize = true };
        layout.Controls.Add(bodyLabel, 0, 2);
        layout.SetColumnSpan(bodyLabel, 2);
        layout.Controls.Add(body, 0, 3);
        layout.SetColumnSpan(body, 2);
        layout.Controls.Add(send, 0, 4);
        layout.Controls.Add(status, 1, 4);
        Controls.Add(layout);

        method.Items.AddRange(new object[] { "GET", "POST", "PUT", "DELETE" });
        method.SelectedIndexChanged += (sender, args) => body.Enabled = method.Text != "GET";
        method.SelectedIndex = 0;
        send.Click += async (sender, args) => await SendRequest();
    }

    private async Task SendRequest()
    {
        string input = path.Text.Trim();
        Uri target;
        if (!input.StartsWith("/gen/", StringComparison.OrdinalIgnoreCase) ||
            input.Contains("#") || !Uri.TryCreate(relay, input, out target) ||
            !relay.IsBaseOf(target) || !target.AbsolutePath.StartsWith("/gen/", StringComparison.OrdinalIgnoreCase))
        {
            status.Text = "请填写 /gen/ 开头的接口路径，例如 /gen/db/UNIT。";
            path.Focus();
            return;
        }

        send.Enabled = false;
        status.Text = "正在等待响应…";
        try
        {
            using (var request = new HttpRequestMessage(new HttpMethod(method.Text), target))
            {
                request.Headers.Add("X-MIDAS-Monitor", "1");
                if (method.Text != "GET" && !String.IsNullOrWhiteSpace(body.Text))
                    request.Content = new StringContent(body.Text, Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(request))
                {
                    if (!IsDisposed)
                        status.Text = "HTTP " + (int)response.StatusCode + "  ·  正文见主窗口请求记录";
                }
            }
        }
        catch (HttpRequestException error)
        {
            if (!IsDisposed)
                status.Text = "发送失败：" + error.GetBaseException().Message;
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                status.Text = "等待响应超时。";
        }
        finally
        {
            if (!IsDisposed)
                send.Enabled = true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            client.Dispose();
        base.Dispose(disposing);
    }
}
