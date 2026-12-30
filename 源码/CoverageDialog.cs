using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class MonitorWindow
{
    private void ShowCoverage()
    {
        var state=snapshot;
        if(state==null)return;
        using(var f=new Form{Text="监控覆盖范围 · "+state.Label,StartPosition=FormStartPosition.CenterParent,
            Size=new Size(830,650),MinimumSize=new Size(540,390),Font=Font,BackColor=Paper})
        {
            var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=42,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(6)};
            var close=WatchButton("关闭",76);
            close.DialogResult=DialogResult.Cancel;
            var sweep=WatchButton("全库巡检",112);
            sweep.Enabled=watch.Enabled && exporting==null;
            sweep.DialogResult=DialogResult.OK;
            footer.Controls.Add(close);footer.Controls.Add(sweep);
            var tabs=new TabControl{Dock=DockStyle.Fill};
            Action<string,string> tab=(name,text)=>{
                var p=new TabPage(name);
                p.Controls.Add(new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,
                    BorderStyle=BorderStyle.None,BackColor=Color.White,ScrollBars=ScrollBars.Both,
                    Font=Font,Text=text,WordWrap=false});
                tabs.TabPages.Add(p);
            };
            tab("当前采样",state.Coverage());
            var list=new StringBuilder();
            list.AppendLine("按表轮询，未探测和空消息不代表模型中没有此类数据。");
            var tables=(Json)state.Inventory()["tables"];
            foreach(var kv in tables)
            {
                var row=(Json)kv.Value;
                list.AppendLine(kv.Key+"  "+row["title"]+"  "+row["state"]+"  "+(row["issue"]??row["probe"]??row["lastValid"]));
            }
            tab("数据库目录",list.ToString());
            tab("MGT 数据段","原文级对比不等于每个字段均已解释。"+Environment.NewLine+
                String.Join(Environment.NewLine,state.Blocks.Select(x=>"*"+x)));
            tab("工程统计",String.Join(Environment.NewLine,state.ProjectCounts.Select(k=>k.Key+"    "+k.Value)));
            var hint=new Label{Dock=DockStyle.Top,Height=52,Padding=new Padding(10,6,10,4),ForeColor=Ink,
                Text="默认优先读取活跃表、轮询其他候选键，并采集临时 MGT。全库巡检将串行尝试 "+CoveragePlan.Codes.Length+
                " 个数据库键，可能需要数分钟。建议空闲时执行，暂停监控可中止。"};
            f.CancelButton=close;
            f.Controls.Add(tabs);f.Controls.Add(hint);f.Controls.Add(footer);
            if(f.ShowDialog(this)==DialogResult.OK && snapshot!=null && snapshot.Key==state.Key)watch.Sweep();
        }
    }
}
