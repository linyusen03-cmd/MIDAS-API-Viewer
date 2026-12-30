using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// Only the last option in a single edit context can qualify a submit button.
// This is a readback hint. It never creates a Changes object or attributes a write.
internal sealed class ModelEditTracker
{
    private string choice="", page="", dialog="";
    private DateTime choiceTime, pageTime;

    internal static string ValueTopic(string value)
    {
        if (String.IsNullOrEmpty(value)) return "";
        if (Regex.IsMatch(value, @"^(?:Q\d{3}|S\d{3}|C\d{2,3}|HRB\d{3})[A-Za-z0-9+_.-]*$", RegexOptions.IgnoreCase)) return "材料";
        if (Regex.IsMatch(value, @"^[A-Za-z]{1,6}\s*\d+(?:[.]\d+)?(?:\s*[xX×*]\s*\d+(?:[.]\d+)?)+$")) return "截面";
        if (Regex.IsMatch(value, @"^(?:GBJ?|JGJ|AISC|EN)\s*\d{2,6}[\d. -]*$", RegexOptions.IgnoreCase)) return "设计规范";
        return "";
    }

    private static string Topic(string text)
    {
        if (String.IsNullOrEmpty(text) || GenControls.Result(text) ||
            Regex.IsMatch(text,@"结果|图例|显示|查询|筛选|选择集|组合\(all\)|^[A-Za-z]{1,7}\s*[:：]")) return "";
        string value=ValueTopic(text);
        return value!="" ? value : GenWindow.Topic(text);
    }

    private static bool Recent(DateTime now,DateTime prior)
    {
        return now>=prior && (now-prior).TotalSeconds<=60;
    }

    internal void Observe(ApiCall call,string windowDialog)
    {
        var s=call.Native;
        switch(s.Kind)
        {
            case "choice":
                choice=s.Text; choiceTime=call.Time; return;
            case "tab":
                choice=""; page=s.Text; pageTime=call.Time; return;
            case "dialog":
                choice=page=""; dialog=s.Text; return;
            case "hide": case "mode": case "apply": case "analysis-start": case "design-start":
                choice=page=dialog=""; return;
            case "command": break;
            default: return;
        }
        var value=Recent(call.Time,choiceTime)?choice:"";
        choice="";
        if (Regex.IsMatch(s.Text,@"^(取消|关闭|撤销|撤消|重做|Cancel)$",RegexOptions.IgnoreCase))
        {page=dialog="";return;}
        if (!Regex.IsMatch(s.Text,@"^(确认|确定|应用|适用|更新|修改|删除|添加|新增|OK|Apply)(?:$|\s*·\s*.+)",RegexOptions.IgnoreCase)) return;
        string context=s.Context;
        if (String.IsNullOrEmpty(context)) context=!String.IsNullOrEmpty(windowDialog)?windowDialog:dialog;
        if (String.IsNullOrEmpty(context) && Recent(call.Time,pageTime)) context=page;
        if (Regex.IsMatch(s.Text,@"^(确认|确定|OK)$",RegexOptions.IgnoreCase)) page=dialog="";
        string topic=Topic(context), option=Topic(value);
        if (!String.IsNullOrEmpty(context) && GenControls.Result(context)) return;
        if (topic=="") topic=option;
        if (topic=="") return;
        var tables=GenWindow.Priority(topic);
        if (tables.Length==0) return;
        if (option!="" && tables.Contains(GenWindow.Priority(option).FirstOrDefault()))
        {
            topic=option;
            tables=GenWindow.Priority(option);
        }
        else value="";
        call.EditTargets=tables;
        call.Path=topic;
        call.Purpose=s.Text+(value!="" && value!=topic?" · "+value:"");
        call.Status="待回读";
        call.Response="已捕获控件调用「"+s.Text+"」。"+(value==""?"":"最近选项为「"+value+"」。")+
            "\r\n这是编辑线索。只有回读的前后差异才计入模型变化。";
        call.Context=s.Source+" · "+call.Response;
    }
}

internal sealed partial class MonitorWindow
{
    private readonly List<ApiCall> pendingEdits=new List<ApiCall>();

    // Keep the original command in 全部. A comparable read removes its placeholder
    // from 关键. The separately timestamped net delta is the only model change.
    private void CheckEdits(WatchUpdate update)
    {
        var next=update.View;
        if (next==snapshot) return;
        FlushNative();
        bool refresh=false;
        for (int i=pendingEdits.Count-1;i>=0;i--)
        {
            var edit=pendingEdits[i];
            if (next==null || edit.Model!=next.Label || snapshot==null || snapshot.Key!=next.Key)
            {
                edit.Status="未核实";
                edit.Response+="\r\n缺少同一模型的可比基线，保留操作线索。";
                edit.Sequence=++changeSequence;
                pendingEdits.RemoveAt(i);
                refresh=true;
                continue;
            }
            if (next.Updated<edit.Time) continue;
            var targets=edit.EditTargets.AsEnumerable();
            if (targets.Contains("DSTL")) targets=targets.Concat(new[]{CoveragePlan.Steel});
            var read=targets.Where(t=>snapshot.Tables.ContainsKey(t) && !next.Issues.ContainsKey(t) &&
                next.Tables.ContainsKey(t) && next.Tables[t]!=snapshot.Tables[t] && next.Tables[t].At>=edit.Time).ToArray();
            // An unrelated element edit cannot settle a missing material/section read.
            string primary=edit.EditTargets[0];
            if ((primary=="MATL" || primary=="SECT") && !read.Contains(primary)) continue;
            bool changed=update.Notices.Any(c=>c.Delta!=null && read.Contains(c.Delta.Table)) ||
                update.Audits.Any(a=>a.Delta!=null && read.Contains(a.Delta.Table));
            if (!changed && read.Length!=targets.Count()) continue;
            edit.EditChecked=true;
            edit.Status=changed?"已回读":"未见变化";
            edit.Response+="\r\n"+next.Updated.ToString("HH:mm:ss")+" 核对 "+String.Join("、",read)+
                (changed?"，该区间有变化。无法仅凭点击确定变化来源。":"，可比字段未见净变化。");
            edit.Sequence=++changeSequence;
            pendingEdits.RemoveAt(i);
            refresh=true;
        }
        if (refresh) RebuildRows();
    }
}
