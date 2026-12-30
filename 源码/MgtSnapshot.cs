using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using Json=System.Collections.Generic.Dictionary<string,object>;

// Supplement the DB with ALL non-comment MGT command bodies, including
// unknown extensions. Repeated commands retain their headers and load case.
internal sealed class MgtSnapshot
{
    public readonly Json Sections=new Json(),Steel=new Json();
    public string SteelNote="";
    public string Force,Length;
    internal static string Decode(byte[] data)
    {
        try{return new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');}
        catch(DecoderFallbackException){return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback).GetString(data);}
    }

    internal static string[] Csv(string line)
    {
        var values=new List<string>();
        var field=new StringBuilder();
        bool quoted=false;
        for(int i=0;i<line.Length;i++)
        {
            char c=line[i];
            if(c=='"')
            {
                if(quoted&&i+1<line.Length&&line[i+1]=='"'){field.Append('"');i++;}
                else quoted=!quoted;
            }
            else if(c==','&&!quoted){values.Add(field.ToString().Trim());field.Clear();}
            else if(c==';'&&!quoted)break;
            else field.Append(c);
        }
        values.Add(field.ToString().Trim());
        return values.ToArray();
    }

    public static MgtSnapshot Parse(byte[] bytes)
    {
        var result=new MgtSnapshot();
        string current=null,load="",raw;
        var blocks=new Dictionary<string,List<string>>();
        var steel=new List<string>();
        var templates=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        bool end=false;
        using(var sr=new StringReader(Decode(bytes)))
        while((raw=sr.ReadLine())!=null)
        {
            var line=raw.Trim();
            if(line.Length==0)continue;
            if(line[0]==';')
            {
                if(current=="DGN-STEEL")
                {
                    var schema=Regex.Match(line,@"^;\s*\[([^\]]+)\]\s*:\s*([^;]+);\s*line\s+2\b",RegexOptions.IgnoreCase);
                    if(schema.Success)templates[schema.Groups[1].Value.Trim()]=Csv(schema.Groups[2].Value);
                }
                continue;
            }
            if(line[0]=='*')
            {
                current=line.Substring(1).Split(',',' ','\t',';')[0].ToUpperInvariant();
                if(current=="ENDDATA"){end=true;break;}
                if(current.Length==0)throw new FormatException("MGT 空段名");
                if(current=="USE-STLD")load=Csv(line).Skip(1).FirstOrDefault()??"";
                if(!blocks.ContainsKey(current))blocks[current]=new List<string>();
                blocks[current].Add(line.Split(';')[0].TrimEnd()+
                    (load!="" && current!="USE-STLD" ? " [USE-STLD="+load+"]":""));
            }
            else if(current!=null)
            {
                if(current=="DGN-STEEL")steel.Add(line);
                blocks[current].Add(line);
            }
        }
        if(!end || !blocks.ContainsKey("VERSION") || !blocks.ContainsKey("UNIT") ||
            blocks["UNIT"].Count!=2 || blocks["VERSION"].Count<2)throw new FormatException("MGT 文件不完整");
        var unit=Csv(blocks["UNIT"][1]);
        if(unit.Length<2)throw new FormatException("MGT 单位不完整");
        result.Force=unit[0];result.Length=unit[1];
        foreach(var b in blocks)
            result.Sections.Add(b.Key,new Json{{"Lines",b.Value.ToArray()}});
        result.ReadSteel(steel,templates);
        return result;
    }

    private void ReadSteel(List<string> rows,Dictionary<string,string[]> templates)
    {
        if(rows.Count==0)return;
        var first=Csv(rows[0]);
        if(!first[0].StartsWith("CODE=",StringComparison.OrdinalIgnoreCase))
        {SteelNote="未识别的设计规范抬头，保留原文";return;}
        string code=first[0].Substring(5).Trim();
        var obj=new Json{{"DGNCODE",code}};
        var common=new[]{"CODE","bBRACED","bDEFLECT","iWTL"};
        for(int i=1;i<first.Length;i++)obj[i<common.Length?common[i]:"Header"+i]=first[i];
        if(rows.Count>1)
        {
            var fields=Csv(rows[1]);
            string[] keys;
            if(!templates.TryGetValue(code,out keys))
            {
                switch(code.ToUpperInvariant())
                {
                    case "GB50017-17":keys="bSPECIAL iCLASS SafeLevel EqGrade BendingEnvelope NetGrossAreaRatio".Split(' ');break;
                    case "GB50017-03":case "GBJ17-88":keys="bSPECIAL iCLASS NetGrossAreaRatio".Split(' ');break;
                    case "GB50017-15":keys="iCLASS AreaRatio iSeis bSPECIAL bWeldBeam bStiffRib StiffRibSpace".Split(' ');break;
                    default:keys=new string[0];break;
                }
            }
            if(keys.Length!=fields.Length||keys.Any(k=>!Regex.IsMatch(k,@"^[\w.()/-]+$"))||
                keys.Distinct().Count()!=keys.Length||keys.Any(obj.ContainsKey))
            {
                SteelNote="规范 "+code+" 的选项列数或名称待核，保留原始列序";
                obj["RawOptions"]=fields;
            }
            else for(int i=0;i<keys.Length;i++)
            {
                double number;
                string value=fields[i];
                obj[keys[i]]=Double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out number) &&
                    !Double.IsInfinity(number)&&!Double.IsNaN(number)?(object)number:value;
            }
            if(rows.Count>2)obj["AdditionalLines"]=rows.Skip(2).ToArray();
        }
        else if(code=="GB50017-17")SteelNote="GB50017-17 选项行缺失";
        Steel["1"]=obj;
    }
    public void AddTo(ModelScan scan)
    {
        var units=scan.Tables["UNIT"].Rows["1"] as Json;
        if(!String.Equals(Convert.ToString(units["FORCE"]),Force,StringComparison.OrdinalIgnoreCase)||
            !String.Equals(Convert.ToString(units["DIST"]),Length,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MGT 与 API 单位不一致");
        scan.Blocks.AddRange(Sections.Keys);
        scan.Tables[CoveragePlan.Raw]=new TableFrame(Sections,DateTime.Now);
        if(SteelNote!="")scan.Issues[CoveragePlan.Steel]=SteelNote;
        else scan.Tables[CoveragePlan.Steel]=new TableFrame(Steel,DateTime.Now);
    }
}
