using System;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using Json=System.Collections.Generic.Dictionary<string,object>;
class ScaleTest
{
    private static void Test(int n,int edit)
    {
        var stage1=new ModelScan { Key="perf",Name="perf",Full=true };
        var stage2=new ModelScan { Key="perf",Name="perf",Full=true };
        var node0=new Json();var node1=new Json();var el0=new Json();
        var lines=new StringBuilder("*VERSION\n9.8.0\n*UNIT\nKN,M,KJ,C\n*NODE\n");
        var els=new StringBuilder("*ELEMENT\n");
        for(int i=1;i<=n+1;i++){
            node0.Add(i.ToString(),new Json{{"X",i-1},{"Y",0},{"Z",0}});
            node1.Add(i.ToString(),new Json{{"X",i-1},{"Y",0},{"Z",i<=edit?1:0}});
            lines.AppendLine(i+", "+(i-1)+", 0, "+(i<=edit?1:0));
            if(i<=n){
                el0.Add(i.ToString(),new Json{{"TYPE","BEAM"},{"MATL",1},{"SECT",1},{"NODE",new object[]{i,i+1,0,0,0,0,0,0}},{"ANGLE",0},{"STYPE",0}});
                els.AppendLine(i+", BEAM, 1, 1, "+i+", "+(i+1)+", 0, 0");
            }
        }
        byte[] raw=Encoding.UTF8.GetBytes(lines.Append(els).AppendLine("*ENDDATA").ToString());
        var u=new Json{{"1",new Json{{"FORCE","KN"},{"DIST","M"},{"HEAT","KJ"},{"TEMPER","C"}}}};
        var j0=ModelData.Encode(node0);var j1=ModelData.Encode(node1);var je=ModelData.Encode(el0);
        var watch=Stopwatch.StartNew();
        foreach(var frame in new[]{stage1,stage2}){
            frame.Tables.Add("UNIT",new TableFrame(u,DateTime.Now));
            frame.Tables.Add("NODE",new TableFrame(MonitorWindow.ReadJsonObject(frame==stage1?j0:j1),DateTime.Now));
            frame.Tables.Add("ELEM",new TableFrame(MonitorWindow.ReadJsonObject(je),DateTime.Now));
            foreach(string key in ModelData.Names.Keys)if(!frame.Tables.ContainsKey(key)) frame.Issues[key]="size fixture excludes this table";
            frame.End=DateTime.Now;
        }
        long parse=watch.ElapsedMilliseconds;watch.Restart();
        var f=WatchResult.Merge(null,stage1,1,new List<WriteIntent>(),new Dictionary<string,string>());
        var g=WatchResult.Merge(f.View,stage2,1,new List<WriteIntent>(),new Dictionary<string,string>());
        var changes=g.Notices.Where(c=>c.IsChange).ToList();
        if(changes.Sum(c=>c.Delta.Fields)!=edit || (edit!=0&&changes.Count!=1))throw new Exception("wrong diff");
        long diff=watch.ElapsedMilliseconds;watch.Restart();
        var check=MgtCheck.Evaluate(raw,stage2);
        if(check.Checked.Count!=3)throw new Exception("failed MGT cross check");
        long native=watch.ElapsedMilliseconds;watch.Restart();
        var pkg=new ReviewPackage(new ReviewCapture{Initial=f.View,Prior=f.View,Final=g.View,Started=stage1.End,Finished=DateTime.Now,Check=check,Mgt=raw,Update=new WatchUpdate{Notices=g.Notices}},
            f.Notices.Concat(g.Notices).ToList());
        if(pkg.Ledger.Conflicts.Count!=0 || pkg.Ledger.Matched.Count!=3)throw new Exception("failed ledger");
        long ledger=watch.ElapsedMilliseconds;watch.Restart();
        var data=pkg.Zip();
        long zip=watch.ElapsedMilliseconds;watch.Restart();
        using(var z=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read)){
            if(z.Entries.Count!=14)throw new Exception("ZIP");
            var txt=new StreamReader(z.Entries[9].Open()).ReadToEnd();
            var tables=(Json)MonitorWindow.ReadJsonObject(txt)["tables"];
            if(((Json)tables["NODE"]).Count!=n+1 || ((Json)tables["ELEM"]).Count!=n)throw new Exception("row count");
        }
        Console.WriteLine("n={0} edit={1} parse2={2} diff={3} mgt={4} ledger={5} zip={6} read={7} bytes={8} peakMiB={9}",n,edit,parse,diff,native,ledger,zip,watch.ElapsedMilliseconds,data.Length,Process.GetCurrentProcess().PeakWorkingSet64/1048576);
    }
    public static int Main(string[] args){
        try{Test(20,1);Test(Int32.Parse(args[0]),Int32.Parse(args[1]));return 0;}catch(Exception e){Console.WriteLine("FAIL "+e.Message);return 1;}
    }
}
