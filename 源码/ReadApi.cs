using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class MonitorWindow
{
    private long changeSequence;
    private string readSession=Guid.NewGuid().ToString("N");
    private string readToken;
    private const string ReadPrefix="/viewer/v1/";
    internal static string ReaderPath(int port)
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MidasApiViewer","reader-"+port+".token");
    }

    // The reader token is unrelated to the GEN key. Rotate on each successful bind.
    private void OpenReadApi()
    {
        try
        {
            int port=new Uri(listener.Prefixes.First()).Port;
            string path=ReaderPath(port);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var acl=new FileSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,
                FileSystemRights.FullControl,AccessControlType.Allow));
            byte[] random=new byte[32];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(random);
            string token=Convert.ToBase64String(random);
            if(File.Exists(path))File.SetAccessControl(path,acl);
            using(var f=new FileStream(path,FileMode.Create,FileSystemRights.Write,FileShare.None,4096,FileOptions.None,acl))
            {
                var bytes=Encoding.ASCII.GetBytes(token);
                f.Write(bytes,0,bytes.Length);
            }
            readToken=token;
        }
        catch(Exception){readToken=null;listenerStatus.Text+="  ·  只读日志不可用";}
    }

    private static readonly Regex PrivateField=new Regex(@"(?i)password|passw|authorization|credential|cookie|mapi[-_ ]?key|api[-_ ]?key|access[-_ ]?key|secret|token|密钥|密码");
    internal static string CleanField(string text)
    {
        if(String.IsNullOrEmpty(text))return text;
        if(PrivateField.IsMatch(text))return "[敏感字段已隐藏]";
        return Regex.Replace(ShareText(text),@"(?i)\beyJ[A-Za-z0-9_.\-]{14,}|(?:bearer|basic)\s+\S+","[已隐藏]");
    }
    internal static object SafeValue(object value)
    {
        var map=value as Json;
        if(map!=null)
        {
            var result=new Json();
            foreach(var p in map)
            {
                string key=CleanField(p.Key);
                if(result.ContainsKey(key))key+="#"+result.Count;
                result[key]=PrivateField.IsMatch(p.Key)?"[已隐藏]":SafeValue(p.Value);
            }
            return result;
        }
        var arr=value as object[];
        if(arr!=null)return arr.Select(SafeValue).ToArray();
        return value is string?CleanField((string)value):value;
    }
    internal static Json ReadItem(ApiCall c,bool detail)
    {
        var n=c.Native;
        var d=c.Delta;
        var x=new Json {
            {"id",c.EventId},{"cursor",c.Sequence},{"time",c.Time.ToString("o")},
            {"segment",CleanField(c.Model)},{"version",c.IsObservation?(int?)c.Revision:c.RequestRevision},
            {"type",c.Method},{"path",CleanField((c.Path??"").Split('?')[0])},
            {"event",CleanField(c.ListPurpose)},{"status",c.Status},{"verdict",c.Verdict},
            {"source",n!=null?n.Source:c.IsObservation?"本机回读":"API"},
            {"kind",n==null?null:n.Kind},{"key",IsKeyEvent(c)},{"issue",c.WatchIssue||c.StatusCode>=400},
            {"changed",c.IsChange},{"evidenceOnly",c.EvidenceOnly},{"table",d==null?null:d.Table},{"fields",d==null?0:d.Fields}
        };
        if(c.EditTargets!=null)
        {
            x["editTargets"]=c.EditTargets;
            x["editChecked"]=c.EditChecked;
        }
        if(!detail)return x;
        x["completed"]=c.Completed.HasValue?c.Completed.Value.ToString("o"):null;
        x["elapsedMs"]=c.ElapsedMilliseconds;
        x["resultVersion"]=c.Revision;
        if(d!=null)
        {
            x["observedAt"]=d.ObservedAt.ToString("o");
            x["before"]=SafeValue(d.Before);x["after"]=SafeValue(d.After);
            x["rowsBefore"]=SafeValue(d.OldRows);x["rowsAfter"]=SafeValue(d.NewRows);
        }
        // Do not expose raw request/response bodies, headers or local paths.
        if(c.IsObservation && d==null && c.Method!="监控")x["evidence"]=CleanField(c.Response);
        if(c.Method=="监控" && c.WatchIssue)x["reason"]=CleanField(c.Context);
        if(n!=null)
        {
            x["received"]=n.Received.ToString("o");x["displayMs"]=c.DisplayMs;
            if(n.Panel!=null)x["panel"]=new {name=CleanField(n.Panel.Name),loadCase=CleanField(n.Panel.Case),
                component=CleanField(n.Panel.Component),selection=CleanField(n.Panel.Selection),groups=CleanField(n.Panel.Groups),
                options=CleanField(n.Panel.Options),incomplete=n.Panel.Incomplete};
        }
        return x;
    }

    private sealed class ReadPage
    {
        public int Code=200;
        public object Body;
        public ApiCall[] Calls;
        public TableFrame Frame;
        public string Id;
        public int Limit,Offset;
        public Json Envelope;
        public bool Detail;
        public static ReadPage Error(int code,string reason)
        {return new ReadPage{Code=code,Body=new {error=reason}};}
    }
    private static DateTimeOffset BoundTime(string raw,bool upper)
    {
        if(String.IsNullOrEmpty(raw))return upper?DateTimeOffset.MaxValue:DateTimeOffset.MinValue;
        DateTimeOffset value;
        if(!DateTimeOffset.TryParse(raw,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out value))
            throw new FormatException();
        return value;
    }
    private ReadPage SnapshotPage(HttpListenerRequest request)
    {
        var q=request.QueryString;
        var route=request.Url.AbsolutePath.Substring(ReadPrefix.Length).TrimEnd('/');
        if(q["session"]!=null && q["session"]!=readSession)return ReadPage.Error(409,"session changed");
        var envelope=new Json{{"session",readSession},{"head",changeSequence},{"count",allCalls.Count}};
        if(route=="status" || route=="coverage")
        {
            envelope["viewer"]="2.1.1";envelope["monitoring"]=watch.Enabled;
            envelope["model"]=snapshot==null?null:CleanField(snapshot.Label);
            envelope["revision"]=snapshot==null?(int?)null:snapshot.Revision;
            envelope["units"]=snapshot==null?null:snapshot.Units;
            envelope["sampledAt"]=snapshot==null?null:snapshot.Updated.ToString("o");
            envelope["status"]=CleanField(watchStatus.Text);envelope["pulse"]=watch.Pulse();
            envelope["metrics"]=watch.Details();
            envelope["identityVerified"]=watch.IdentityAvailable;
            envelope["pendingUi"]=delivered.Count;
            envelope["segments"]=allCalls.GroupBy(x=>x.Model??"未绑定").Select(g=>new{
                name=CleanField(g.Key),events=g.Count(),changes=g.Count(x=>x.IsChange),
                analysis=g.Count(x=>x.Native!=null&&x.Native.Kind=="analysis-done"),
                design=g.Count(x=>x.Native!=null&&x.Native.Kind=="design-done")}).ToArray();
            if(route=="coverage" && snapshot!=null)envelope["coverage"]=SafeValue(snapshot.Inventory());
            return new ReadPage{Body=envelope};
        }
        if(route.StartsWith("tables/",StringComparison.Ordinal))
        {
            string name=route.Substring(7).ToUpperInvariant();
            TableFrame frame;
            if(snapshot==null)return ReadPage.Error(409,"no confirmed baseline");
            if(q["segment"]!=null && q["segment"]!=snapshot.Label)return ReadPage.Error(409,"segment changed");
            if(snapshot.Issues.ContainsKey(name))return ReadPage.Error(409,"table not verified");
            if(!snapshot.Tables.TryGetValue(name,out frame))return ReadPage.Error(404,"table not sampled");
            int skip,take;
            if(!Int32.TryParse(q["offset"]??"0",out skip)||skip<0||
                !Int32.TryParse(q["limit"]??"50",out take)||take<1||take>500)return ReadPage.Error(400,"invalid page");
            if(q["id"]!=null&&!frame.Rows.ContainsKey(q["id"]))return ReadPage.Error(404,"row not found");
            envelope["table"]=name;envelope["segment"]=CleanField(snapshot.Label);envelope["version"]=snapshot.Revision;
            envelope["sampledAt"]=frame.At.ToString("o");envelope["total"]=frame.Rows.Count;
            envelope["monitoring"]=watch.Enabled;
            envelope["identityVerified"]=watch.IdentityAvailable;
            envelope["source"]="last confirmed snapshot";
            return new ReadPage{Envelope=envelope,Frame=frame,Id=q["id"],Limit=take,Offset=skip};
        }
        if(route.StartsWith("events/",StringComparison.Ordinal))
        {
            long id;
            if(!Int64.TryParse(route.Substring(7),out id))return ReadPage.Error(400,"invalid id");
            var found=allCalls.FirstOrDefault(c=>c.EventId==id);
            if(found==null)return ReadPage.Error(404,"event not found");
            return new ReadPage{Envelope=envelope,Calls=new[]{found.Freeze()},Detail=true};
        }
        if(route!="events"&&route!="changes"&&route!="results")return ReadPage.Error(404,"unknown read route");
        long after;int limit;
        if(!Int64.TryParse(q["after"]??"0",out after)||after<0||!Int32.TryParse(q["limit"]??"100",out limit)||
            limit<1||limit>500)return ReadPage.Error(400,"invalid cursor or limit");
        if(after>changeSequence)return ReadPage.Error(409,"cursor beyond current session");
        var from=BoundTime(q["from"],false);var to=BoundTime(q["to"],true);
        if(to<from)throw new FormatException();
        var rows=allCalls.Where(c=>c.Sequence>after && c.Time>=from && c.Time<=to &&
            (route!="changes"||c.IsChange) && (route!="results"||c.Method=="分析"||c.Method=="验算"||c.Method=="文件"||
                c.Native!=null&&c.Native.Kind=="apply"||!c.IsObservation&&IsRunRequest(c.Path)) &&
            (q["key"]!="1"||IsKeyEvent(c)) && (q["type"]==null||c.Method==q["type"]) &&
            (q["segment"]==null||c.Model==q["segment"]) && (q["table"]==null||c.Delta!=null&&c.Delta.Table==q["table"]))
            .OrderBy(c=>c.Sequence).Take(limit+1).ToList();
        bool more=rows.Count>limit;
        envelope["more"]=more;envelope["next"]=more?rows[limit-1].Sequence:changeSequence;
        return new ReadPage{Envelope=envelope,Calls=rows.Take(limit).Select(c=>c.Freeze()).ToArray(),Detail=q["detail"]=="1"};
    }
    private static bool IsRunRequest(string path)
    {
        string p=(path??"").Split('?')[0].TrimEnd('/');
        return p.EndsWith("/doc/ANAL",StringComparison.OrdinalIgnoreCase)||p.EndsWith("/post/STEELCODECHECK",StringComparison.OrdinalIgnoreCase);
    }
    private async Task ReadApi(HttpListenerContext context)
    {
        var r=context.Request;var response=context.Response;
        response.ContentType="application/json; charset=utf-8";
        response.Headers["Cache-Control"]="no-store";response.Headers["X-Content-Type-Options"]="nosniff";
        ReadPage page;
        if(r.HttpMethod!="GET"){response.Headers["Allow"]="GET";page=ReadPage.Error(405,"GET only");}
        else if(readToken==null || !IPAddress.IsLoopback(r.RemoteEndPoint.Address) ||
            r.Headers["Host"]!="127.0.0.1:"+r.LocalEndPoint.Port || r.Headers["Origin"]!=null ||
            r.Headers["X-Viewer-Token"]!=readToken || r.HasEntityBody)page=ReadPage.Error(403,"reader authorization required");
        else if(!r.Url.AbsolutePath.StartsWith(ReadPrefix,StringComparison.Ordinal))page=ReadPage.Error(404,"unknown version");
        else
        {
            var job=new TaskCompletionSource<ReadPage>(TaskCreationOptions.RunContinuationsAsynchronously);
            Publish(()=>{try{job.TrySetResult(SnapshotPage(r));}
                catch(FormatException){job.TrySetResult(ReadPage.Error(400,"invalid time range"));}
                catch(Exception){job.TrySetResult(ReadPage.Error(500,"snapshot failed"));}});
            page=await Task.WhenAny(job.Task,Task.Delay(5000))==job.Task?await job.Task:ReadPage.Error(503,"viewer busy");
        }
        byte[] data;
        try
        {
            if(page.Calls!=null){page.Envelope["events"]=page.Calls.Select(c=>ReadItem(c,page.Detail)).ToArray();page.Body=page.Envelope;}
            if(page.Frame!=null)
            {
                var rows=page.Frame.Rows;
                var selected=page.Id!=null?new Json{{page.Id,rows[page.Id]}}:
                    rows.OrderBy(k=>k.Key,StringComparer.Ordinal).Skip(page.Offset).Take(page.Limit)
                        .ToDictionary(k=>k.Key,k=>k.Value);
                page.Envelope["rows"]=SafeValue(selected);
                page.Envelope["more"]=page.Id==null && (long)page.Offset+page.Limit<rows.Count;
                page.Body=page.Envelope;
            }
            string json=ModelData.Encode(page.Body);
            if(readToken!=null)json=json.Replace(readToken,"[已隐藏]");
            data=Encoding.UTF8.GetBytes(json);
        }
        catch(Exception){page.Code=500;data=Encoding.UTF8.GetBytes("{\"error\":\"encoding failed\"}");}
        response.StatusCode=page.Code;response.ContentLength64=data.Length;
        await response.OutputStream.WriteAsync(data,0,data.Length);
    }
}
