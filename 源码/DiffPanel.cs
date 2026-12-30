using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

internal sealed class DiffPanel : UserControl
{
    private readonly DataGridView grid = new DataGridView();
    private readonly TextBox search = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label count = new Label { Width = 80, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Right };
    private Changes delta;

    public DiffPanel(bool inline)
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var top = new Panel { Height = 35, Dock = DockStyle.Top, Padding = new Padding(7, 6, 7, 5) };
        var caption = new Label { Text = "筛选", Width = 38, Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft };
        var action = new Button { Text = inline ? "放大对比" : "复制表格", Dock = DockStyle.Right, Width = 84,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(232, 240, 254), ForeColor = Color.FromArgb(29, 78, 216) };
        action.FlatAppearance.BorderSize = 0;
        action.Click += (s, e) =>
        {
            if (inline) OpenExpanded();
            else if (grid.RowCount != 0)
            {
                try { Clipboard.SetText(AsText()); }
                catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(this, "剪贴板暂时不可用。"); }
            }
        };
        search.AccessibleName = "筛选字段或数值";
        search.TextChanged += (s, e) => RefreshRows();
        top.Controls.Add(search);
        top.Controls.Add(caption);
        top.Controls.Add(count);
        top.Controls.Add(action);

        grid.Dock = DockStyle.Fill;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.ReadOnly = true;
        grid.BorderStyle = BorderStyle.None;
        grid.BackgroundColor = Color.White;
        grid.GridColor = Color.FromArgb(218, 226, 234);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(240, 245, 250);
        grid.ColumnHeadersHeight = 28;
        grid.RowTemplate.Height = 26;
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(210, 229, 253);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(23, 39, 57);
        grid.Columns.Add("kind", "动作");
        grid.Columns[0].Width = 54;
        grid.Columns.Add("path", "对象 / 字段");
        grid.Columns.Add("before", "变化前");
        grid.Columns.Add("after", "变化后");
        foreach (DataGridViewColumn col in grid.Columns)
        {
            col.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (col.Index == 0) continue;
            col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            col.FillWeight = col.Index == 1 ? 40 : 30;
            col.MinimumWidth = 72;
        }
        grid.CellFormatting += (s, e) =>
        {
            if (e.RowIndex < 0) return;
            string kind = (string)grid[0, e.RowIndex].Value;
            e.CellStyle.BackColor = kind == "新增" ? Color.FromArgb(225, 247, 234)
                : kind == "删除" ? Color.FromArgb(255, 231, 232) : Color.FromArgb(255, 246, 216);
            if (e.ColumnIndex == 0)
                e.CellStyle.ForeColor = kind == "新增" ? Color.DarkGreen : kind == "删除" ? Color.Firebrick : Color.SaddleBrown;
        };
        grid.CellDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0) return;
            var cells = grid.Rows[e.RowIndex].Cells;
            var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BackColor = Color.White,
                ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10F),
                Text = ObjectDetails(Convert.ToString(cells[1].Value)) };
            using (var f = new Form { Text = Convert.ToString(cells[1].Value), Size = new Size(760, 510),
                StartPosition = FormStartPosition.CenterParent })
            {
                f.Controls.Add(text);
                f.ShowDialog(this);
            }
        };
        Controls.Add(grid);
        Controls.Add(top);
    }

    internal string ObjectDetails(string path)
    {
        string id = path.Split('/')[1];
        object a, b;
        string before = delta.OldRows.TryGetValue(id, out a) ?
            MidasLineNotes.FormatJson(ModelData.Encode(a)) : "（新增前无此对象）";
        string after = delta.NewRows.TryGetValue(id, out b) ?
            MidasLineNotes.FormatJson(ModelData.Encode(b)) : "（删除后无此对象）";
        return "变化前 · " + delta.Table + "/" + id + "\r\n" + before +
            "\r\n\r\n变化后 · " + delta.Table + "/" + id + "\r\n" + after;
    }

    public void Bind(Changes value)
    {
        if (value == delta) return;
        delta = value;
        if (search.Text == "") RefreshRows();
        else search.Clear();
    }

    private void RefreshRows()
    {
        grid.Rows.Clear();
        if (delta == null) return;
        var rows = new List<DataGridViewRow>();
        string term = search.Text.Trim();
        foreach (var key in delta.Before.Keys.Union(delta.After.Keys))
        {
            object a, b;
            bool hasA = delta.Before.TryGetValue(key, out a);
            bool hasB = delta.After.TryGetValue(key, out b);
            var values = new[] { !hasA ? "新增" : !hasB ? "删除" : "修改", key,
                hasA ? ModelData.Encode(a) : "—", hasB ? ModelData.Encode(b) : "—" };
            if (term.Length > 0 && !values.Any(x => x.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
            var row = new DataGridViewRow();
            row.CreateCells(grid, values);
            rows.Add(row);
        }
        if (rows.Count > 0) grid.Rows.AddRange(rows.ToArray());
        count.Text = rows.Count + " / " + delta.Fields + " 项";
    }

    public string AsText()
    {
        var sb = new StringBuilder("动作\t对象 / 字段\t变化前\t变化后\r\n");
        foreach (DataGridViewRow row in grid.Rows)
            sb.AppendLine(String.Join("\t", row.Cells.Cast<DataGridViewCell>().Select(c => Convert.ToString(c.Value))));
        return sb.ToString();
    }

    public void OpenExpanded()
    {
        if (delta == null) return;
        var f = new Form { Text = CoveragePlan.Title(delta.Table) + " · 差异对比   " + delta.ObservedAt.ToString("HH:mm:ss") +
            "    双击行查看原始值", MinimumSize = new Size(550, 340), Size = new Size(1040, 650),
            Font = new Font("Microsoft YaHei UI", 9F), StartPosition = FormStartPosition.CenterParent };
        var view = new DiffPanel(false);
        f.Controls.Add(view);
        view.Bind(delta);
        view.search.Text = search.Text;
        f.Show(FindForm());
    }
}

internal sealed partial class MonitorWindow
{
    private readonly DiffPanel differences = new DiffPanel(true) { Visible = false };
    private readonly Button diffTab = TabButton("差异对比");
    private readonly Button filterView = FilterButton("查看");
    private readonly Button filterApi = FilterButton("API");
    private readonly Button filterExternal = FilterButton("外部");

    private bool ShowDifferences(ApiCall call)
    {
        bool available = call != null && call.Delta != null;
        diffTab.Visible = available;
        bool visible = available && responseTab == 4;
        StyleTabButton(diffTab, visible);
        differences.Visible = visible;
        if (visible)
        {
            responseTable.Visible = responseBody.Visible = false;
            differences.Bind(call.Delta);
        }
        else if (!available) differences.Bind(null);
        return visible;
    }
}
