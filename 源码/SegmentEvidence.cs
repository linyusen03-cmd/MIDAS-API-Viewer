using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal sealed class SegmentEvidence
{
    public readonly string Instance,Project;
    public SegmentEvidence(string instance,string project){Instance=instance;Project=project;}
    public static string Resolve(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path))return null;
        path=Path.GetFullPath(path);
        if(GenWindow.Stem(path)!=path)return path;
        bool nx=File.Exists(path+".mgbx"),legacy=File.Exists(path+".mgb");
        if(nx==legacy)return null;
        return path+(nx?".mgbx":".mgb");
    }
}

internal sealed partial class ReviewPackage
{
    private readonly List<ApiCall> priorSegments;
    private List<ApiCall> Trace(List<ApiCall> calls)
    {
        SegmentEvidence end;
        Capture.Segments.TryGetValue(End.Label,out end);
        return calls.Where(c=>{
            if(c.Time>Capture.Finished || String.IsNullOrEmpty(c.Model))return false;
            SegmentEvidence segment;
            if(!Capture.Segments.TryGetValue(c.Model,out segment))return end==null && c.Model==End.Label;
            if(c.Binding!=null && c.Binding!=segment.Instance)return false;
            if(c.Model==End.Label)return true;
            return end!=null && end.Project!=null && String.Equals(segment.Project,end.Project,StringComparison.OrdinalIgnoreCase);
        }).OrderBy(c=>c.Time).ThenBy(c=>c.EventId).ToList();
    }
    private string TraceSummary()
    {
        return "同路径已核实历史段 "+priorSegments.Select(c=>c.Model).Distinct().Count()+" 个，历史记录 "+
            priorSegments.Count+" 条。当前段 "+history.Count+" 条。未收录 "+skipped+
            " 条。同路径不保证同一版本，历史仅在 02 和 14 追溯，不跨段套用修改或验算。";
    }
}
