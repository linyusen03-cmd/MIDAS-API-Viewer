using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class MonitorWindow
{
    internal static string ShareText(string text)
    {
        if(String.IsNullOrEmpty(text))return text;
        // Paths in raw request text may be JSON escaped multiple times.
        string filtered=Regex.Replace(text,@"(?i)(""DIR""\s*:\s*"")[^""\r\n]*("")","$1[目录已隐藏]$2");
        filtered=Regex.Replace(filtered,@"(?i)([A-Z]:[\\/]+|\\{2,})[^""\r\n<>|]*[\\/]","[目录已隐藏]/");
        return Regex.Replace(filtered,@"(?i)((?:mapi[-_]key|access_token|api[-_]key|authorization|password)""?\s*[:=]\s*""?)[^""\r\n&,]+","$1[已隐藏]");
    }
}

internal sealed partial class ReviewPackage
{
    private readonly Dictionary<string,byte[]> attachments = new Dictionary<string,byte[]>();
    private readonly List<string> attachmentsInfo = new List<string>();
    private static bool Is(ApiCall item,string kind)
    {
        return item.Native!=null && item.Native.Kind==kind;
    }
    private static bool Endpoint(ApiCall item,string name)
    {
        return !item.IsObservation && (item.Path??"").Split('?')[0].TrimEnd('/').Equals(name,StringComparison.OrdinalIgnoreCase);
    }

    private string NativeStatus(bool steel)
    {
        string title=steel?"钢构件验算":"结构分析";
        string prefix=steel?"design-":"analysis-";
        var latest=history.LastOrDefault(c=>Is(c,prefix+"done")||Is(c,prefix+"start")||
            (Is(c,"fault")&&c.Method==(steel?"验算":"分析")) ||
            Endpoint(c,steel?"/gen/post/STEELCODECHECK":"/gen/doc/ANAL"));
        if(latest==null)return null;
        if(!latest.IsObservation)
            return steel?"记录到验算请求，尚未核实原生报告。":null;
        if(!Is(latest,prefix+"done"))return title+"已见执行线索或异常，没有配对的完成证据。";
        bool newer=history.Any(c=>c.Time>latest.Time &&
            ((Is(c,"lost")&&(c.Path==".XOUT"||c.Path==".GAX1"||c.Path==".GEIGX"||steel&&c.Path==".GDX1")) ||
            (steel&&Is(c,"analysis-start")) || c.Purpose=="监控暂停" || c.Purpose=="出现采样空档"));
        bool changed=changes.Any(c=>c.Delta.ObservedAt>=latest.Time);
        string msg=title+" "+latest.Path+" 于 "+Stamp(latest.Time)+" 观测到完成消息，关联最近观测版本 V"+latest.Revision+"。";
        return msg+(newer||changed?"有更新、失效或采样空档，结果可能过期。":
            "未见后续失效事件，仍需核实版本对应关系。");
    }

    private void Attach(string ext,bool steel)
    {
        string kind=steel?"design-done":"analysis-done";
        var run=history.LastOrDefault(c=>Is(c,kind));
        var changed=history.LastOrDefault(c=>Is(c,"file")&&c.Native.File!=null&&c.Native.File.Extension==ext);
        string reason;
        if(steel && analysis.Contains("可能过期"))reason="对应分析时效待核";
        else if(run==null)reason="没有本段原生完成证据";
        else if(changed==null || changed.Time<run.Time.AddSeconds(-10) ||
                    changed.Native.File.ModifiedUtc<run.Time.ToUniversalTime().AddSeconds(-10) ||
                    changed.Native.File.ModifiedUtc>Capture.Finished.ToUniversalTime())reason="没有相应的新文件记录";
        else if(history.Any(c=>c.Time>run.Time && (Is(c,"analysis-start")||steel&&Is(c,"design-start")||
            Is(c,"fault")||Is(c,"lost")||c.Purpose=="监控暂停"||c.Purpose=="出现采样空档"||
            Endpoint(c,"/gen/doc/ANAL")||steel&&Endpoint(c,"/gen/post/STEELCODECHECK")))||
            changes.Any(c=>c.Delta.ObservedAt>=run.Time))reason="后续动作或数据变化使结果时效待确认";
        else if(String.IsNullOrWhiteSpace(Capture.BoundFile))reason="无已核对的本地路径";
        else
        {
            try
            {
                var fp=changed.Native.File;
                string path=GenWindow.Stem(Capture.BoundFile)+ext;
                var info=new FileInfo(path);
                if(!info.Exists || (info.Attributes&FileAttributes.ReparsePoint)!=0 || info.Length!=fp.Length ||
                    info.LastWriteTimeUtc!=fp.ModifiedUtc || fp.Length>64L*1024*1024)
                    reason="缺失、版本不符或大于 64 MiB";
                else
                {
                    byte[] bytes;
                    using(var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    using(var ms=new MemoryStream())
                    {
                        input.CopyTo(ms);bytes=ms.ToArray();
                    }
                    if(Hash(bytes)!=fp.Hash)reason="哈希与观测版本不一致";
                    else if(Regex.IsMatch(Encoding.UTF8.GetString(bytes),@"(?i)(?:MAPI[-_]Key|access_token|[a-z]:\\|\\\\[^\\\r\n]+\\)"))
                        reason="原文含路径或敏感标记，保留在本机";
                    else
                    {
                        string name="原生结果文件/"+(steel?"钢结构验算报告.STL":"分析输出.XOUT");
                        attachments.Add(name,bytes);
                        attachmentsInfo.Add(name+" · 同期文件，未确认工程正确性 · SHA-256 "+fp.Hash);
                        return;
                    }
                }
            }
            catch(Exception e)
            {
                if(!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException))throw;
                reason="文件不可读";
            }
        }
        attachmentsInfo.Add(ext+" 未收录 · "+reason);
    }

    private string Category(string heading,Func<ApiCall,bool> test)
    {
        var rows=history.Where(test).ToList();
        var sb=new StringBuilder("# "+heading+"\n\n"+End.Label+"　·　共 "+rows.Count+" 条\n\n");
        if(!String.IsNullOrEmpty(Capture.Note))sb.AppendLine(Capture.Note).AppendLine();
        if(heading.Contains("查看"))sb.AppendLine("查看 "+rows.Count(c=>c.IsView)+" 条，控件操作 "+rows.Count(c=>c.Method=="操作")+" 条。切换选项与点击应用分别记录。").AppendLine();
        if(rows.Count==0)sb.AppendLine("本段无可确认记录，不能据此判定没有执行。");
        MonitorWindow.AppendCalls(sb,rows,true);
        return sb.ToString();
    }

    private string Integrity()
    {
        var sb=new StringBuilder("# 监听完整性报告\n\n");
        sb.AppendLine("**"+Conclusion+"**　"+End.Label+"　V"+End.Revision);
        if(!String.IsNullOrEmpty(Capture.Note))sb.AppendLine("\n"+Capture.Note);
        sb.AppendLine("\n## 通道与延迟\n\n~~~text");
        sb.AppendLine(Capture.Integrity??"未采集运行时指标");
        sb.AppendLine("~~~\n\n统计范围为本次开启或清空以来的本地监听。接收延迟只使用可用的 WinEvent 原始时钟，列表延迟截至界面列表更新，未计显示器刷新。");
        sb.AppendLine("\n## 记录边界\n");
        sb.AppendLine("每个事件 ID 在进程内唯一，原始通知被过滤或合并后编号可以不连续。版本 V 随已核对的数据变化批次递增，无法证明相邻采样间没有其他操作。查看记录只反映观测到的选择和调用。");
        sb.AppendLine(TraceSummary());
        sb.AppendLine("\n- 本段纳入 "+history.Count+" 条，排除其他分段及未绑定记录 "+skipped+" 条。");
        sb.AppendLine("- API "+history.Count(c=>!c.IsObservation)+" 条，查看 "+history.Count(c=>c.IsView)+" 条，数据变化 "+changes.Count+" 条。");
        sb.AppendLine("- 原生分析完成信号 "+history.Count(c=>Is(c,"analysis-done"))+" 次，验算完成信号 "+history.Count(c=>Is(c,"design-done"))+" 次。请求、文件与进度信号不另算执行次数。");
        foreach(var c in history.Where(c=>c.WatchIssue || c.StatusCode>=400 || c.Purpose=="出现采样空档" || c.Purpose=="监控暂停"))
            sb.AppendLine("- "+Stamp(c.Time)+"　#"+c.EventId+"　"+c.Method+"　"+c.ListPurpose);
        sb.AppendLine("\n## 原生结果附件\n");
        foreach(string line in attachmentsInfo)sb.AppendLine("- "+line);
        sb.AppendLine("\n附件只证明收录文件与本次观察到的版本相符。核对原生报告中的模型、规范、组合和构件后，才能使用验算比。");
        return sb.ToString();
    }

    private void Section(ZipArchive zip,string name,string text)
    {
        Add(zip,name,Utf8.GetBytes(MonitorWindow.ShareText(text)));
    }

    public byte[] Zip()
    {
        using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true, Encoding.UTF8))
            {
                Section(zip,"00_复核说明.md",Guide());
                Section(zip,"01_模型概况.md",Overview());
                Section(zip,"02_完整操作时间线.md",Log());
                Section(zip,"03_API请求记录.md",Category("API 请求记录",c=>!c.IsObservation));
                Section(zip,"04_人工修改记录.md",External());
                Section(zip,"05_人工查看记录.md",Category("查看和控件操作记录",c=>c.IsView||c.Method=="操作"));
                Section(zip,"06_结构分析记录.md",analysis+"\n\n"+Category("结构分析记录",c=>c.Method=="分析"||Is(c,"mode")||
                    Endpoint(c,"/gen/doc/ANAL")||c.Method=="文件"&&(c.Path==".XOUT"||c.Path==".GAX1"||c.Path==".GEIGX")));
                Section(zip,"07_设计验算记录.md",steelStatus+"\n\n"+Category("设计验算记录",c=>c.Method=="验算"||
                    Endpoint(c,"/gen/post/STEELCODECHECK")||c.Method=="文件"&&(c.Path==".GDX1"||c.Path==".STL")));
                Add(zip,"08_初始模型.json",Utf8.GetBytes(ModelData.Encode(Data(Capture.Initial))));
                Add(zip,"09_最终模型.json",Utf8.GetBytes(ModelData.Encode(Data(End))));
                Add(zip,"10_最终模型.mgt",Capture.Mgt);
                Section(zip,"11_一致性检查报告.md",Report());
                Add(zip,"12_变化明细.json",Utf8.GetBytes(DeltaJson()));
                Section(zip,"13_监听完整性报告.md",Integrity());
                if(End.Blocks.Count>0 || End.Probes.Count>0 || End.Issues.ContainsKey(CoveragePlan.Raw))
                {
                    Add(zip,"15_全量覆盖清单.json",Utf8.GetBytes(ModelData.Encode(End.Inventory())));
                    Section(zip,"16_补充数据核对.md",SupplementSummary());
                }
                if(priorSegments.Count>0)
                    Add(zip,"14_同工程历史分段.json",Utf8.GetBytes(ModelData.Encode(priorSegments.Select(c=>MonitorWindow.ReadItem(c,true)).ToArray())));
                foreach(var entry in attachments)Add(zip,entry.Key,entry.Value);
            }
            return stream.ToArray();
        }
    }
}
