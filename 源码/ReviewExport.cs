using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed partial class MonitorWindow
{
    private readonly Button reviewButton = WatchButton("导出 AI 复核包", 144);
    private CancellationTokenSource exporting;

    private void AddReviewButton(Panel bar)
    {
        reviewButton.Dock = DockStyle.Right;
        reviewButton.BackColor = AccentBlue;
        reviewButton.ForeColor = Color.White;
        reviewButton.FlatAppearance.BorderSize = 0;
        reviewButton.Enabled = false;
        reviewButton.Click += async (s, e) =>
        {
            if (exporting != null) exporting.Cancel();
            else await ExportSession(true);
        };
        bar.Controls.Add(reviewButton);
    }

    private async Task ExportSession(bool zip)
    {
        if (exporting != null || closing) return;
        if (allCalls.Count == 0)
        {
            MessageBox.Show(this, "暂无记录。请先建立基线或发送 API 请求。", "导出");
            return;
        }
        bool monitored = watch.Enabled;
        if (monitored && snapshot == null || zip && !monitored)
        {
            MessageBox.Show(this, "请先开始监控并等待基线建立。", "导出前核对");
            return;
        }
        string dest;
        using (var dialog = new SaveFileDialog())
        {
            dialog.Title = zip ? "核对当前模型并导出 AI 复核包" : monitored ? "核对当前模型并导出会话日志" : "导出历史记录（未核对当前模型）";
            dialog.Filter = zip ? "AI 复核包 (*.zip)|*.zip" : "Markdown 日志 (*.md)|*.md|文本文件 (*.txt)|*.txt";
            dialog.FileName = (zip ? "MIDAS_AI复核包_" : "midas-api-session-") +
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + (zip ? ".zip" : ".md");
            dialog.OverwritePrompt = false;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            dest = dialog.FileName;
        }
        if (File.Exists(dest))
        {
            MessageBox.Show(this, "同名文件已存在，请选择新的文件名。", "未覆盖原文件");
            return;
        }

        var source = new CancellationTokenSource();
        exporting = source;
        exportButton.Enabled = clearButton.Enabled = toggleWatch.Enabled = syncWatch.Enabled = false;
        reviewButton.Text = "取消核对";
        reviewButton.Enabled = monitored;
        reviewButton.BackColor = Ink;
        try
        {
            if (!monitored)
            {
                WriteSessionLog(dest);
                MessageBox.Show(this, "已保存历史记录。未执行当前模型核对。", "日志导出完成");
                return;
            }
            var package = await ExportChecked(dest, zip, source.Token, message =>
                Publish(() => { if (exporting == source) watchStatus.Text = message; }));
            if (!closing)
            {
                var report = package.Ledger;
                MessageBox.Show(this, package.Conclusion + "\n\n" +
                    "日志还原相符 " + report.Matched.Count + " 张表，未核实 " + report.Missing.Count +
                    " 张，冲突 " + report.Conflicts.Count + " 张。\n" +
                    (zip ? "请先阅读 11 一致性检查报告和 13 监听完整性报告。" : "核对结果已附在日志开头。") +
                    "\n文件包含工程数据，分享前请检查。\n\n" + dest, "导出完成", MessageBoxButtons.OK,
                    package.HasAlerts ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            if (!closing)
            {
                string reason = source.IsCancellationRequested ? "操作已取消。" :
                    ex is OperationCanceledException ? "读取超时，请核实连接状态。" :
                    ex is IOException || ex is UnauthorizedAccessException ? "无法读写文件，请检查文件名、权限和磁盘空间。" :
                    ex is InvalidOperationException ? ex.Message : "核对未完成（" + ex.GetType().Name + "）。";
                MessageBox.Show(this, reason + "\n没有生成可用于复核的文件。", "未完成导出", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            exporting = null;
            source.Dispose();
            if (!closing)
            {
                exportButton.Enabled = clearButton.Enabled = toggleWatch.Enabled = true;
                syncWatch.Enabled = watch.Enabled;
                reviewButton.Enabled = watch.Enabled && snapshot != null;
                reviewButton.Text = "导出 AI 复核包";
                reviewButton.BackColor = AccentBlue;
                if (monitored && snapshot != null) watchStatus.Text = "最近采样   ·   " + snapshot.Summary;
            }
        }
    }

    // The capture boundary is fixed before any compression. New requests after
    // this point must not mutate the exported history.
    private async Task<ReviewPackage> ExportChecked(string dest, bool zip, CancellationToken token, Action<string> progress)
    {
        if (File.Exists(dest)) throw new IOException("文件已存在");
        var capture = await Task.Run(() => watch.CaptureAsync(ReviewMgt, progress, token), token);
        if (closing) throw new OperationCanceledException();
        ApplyWatch(capture.Update);
        FlushNative();
        watch.VerifyCutoff(capture);
        var frozen = allCalls.Select(c => c.Freeze()).Reverse().ToList();
        progress("整理日志、核对变化并生成文件…");
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var result = new ReviewPackage(capture, frozen);
            byte[] bytes;
            if (zip) bytes = result.Zip();
            else
            {
                var log = new StringBuilder();
                log.AppendLine(result.Report()).AppendLine();
                capture.Final.AppendLog(log, "导出核对完成，已核对范围及缺项见上文。", true);
                log.AppendLine("## 全部会话记录\n\n下列记录可能包含其他模型。上方报告仅对应 " + capture.Final.Label + "。\n");
                AppendCalls(log, frozen, false);
                bytes = Encoding.UTF8.GetBytes(log.ToString());
            }
            token.ThrowIfCancellationRequested();
            SaveNew(dest, bytes);
            return result;
        }, token);
    }

    private static void SaveNew(string path, byte[] bytes)
    {
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
        }
    }
}
