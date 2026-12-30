using System;
using System.Linq;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class MgtCheck
{
    private static Json Named(Json rows,string name,string table)
    {
        var matches=rows.Values.Cast<Json>().Where(v=>Convert.ToString(ModelData.Get(v,"NAME"))==name).ToArray();
        Require(matches.Length==1,table+"/"+name);
        return matches[0];
    }
    private void Spectrum()
    {
        if(scan.Tables.ContainsKey("LTOM"))Match("LTOM","LOADTOMASS","质量方向、重力加速度、压力荷载开关及各工况系数",(rows,lines)=>{
            Unsupported(rows.Count==1);
            var row=rows.Values.Cast<Json>().Single();
            var header=lines[0].Parts;
            Equal(header[0],row["DIR"],"LTOM/DIR");
            Number(header[5],row["GRAV"],"LTOM/GRAV");
            Equal(header[4],Convert.ToBoolean(row["bPRES"])?"YES":"NO","LTOM/bPRES");
            var data=lines.Skip(1).SelectMany(l=>l.Parts).ToArray();
            var cs=row["vLC"] as object[];
            Unsupported(cs!=null && data.Length==cs.Length*2);
            for(int i=0;i<cs.Length;i++)
            {
                var c=(Json)cs[i];
                Equal(data[2*i],c["LCNAME"],"LTOM/LCNAME");
                Number(data[2*i+1],c["FACTOR"],"LTOM/FACTOR");
            }
        });
        if(scan.Tables.ContainsKey("EIGV"))Match("EIGV","EIGEN-CTRL","特征值方法、频率数量",(rows,lines)=>{
            Unsupported(lines.Count==1 && rows.Count==1 && lines[0].Parts[0]!="RITZ");
            var row=rows.Values.Cast<Json>().Single();
            Equal(lines[0].Parts[0],row["TYPE"],"EIGV/TYPE");
            Number(lines[0].Parts[1],row["iFREQ"],"EIGV/iFREQ");
        });
        if(scan.Tables.ContainsKey("SPFC"))Match("SPFC","SFUNCTION","反应谱函数名、类型、比例、重力加速度、阻尼和周期曲线",(rows,lines)=>{
            int count=0;
            for(int i=0;i<lines.Count;i++)
            {
                var p=lines[i].Parts;
                Unsupported(p[0].StartsWith("FUNC="));
                var row=Named(rows,p[0].Substring(5),"SPFC");
                count++;
                int f=1;
                foreach(var key in new[]{"iTYPE","iMETHOD","SCALE","GRAV","DRATIO"})
                    Number(p[f++],row[key],"SPFC/"+key);
                var terms=row["aFUNC"] as object[];
                Unsupported(terms!=null&&terms.Length>0);
                if(i+1<lines.Count && lines[i+1].Parts[0]=="CH2010")i++;
                int k=0;
                while(i+1<lines.Count&&!lines[i+1].Parts[0].StartsWith("FUNC="))
                {
                    var line=lines[++i].Parts;
                    Unsupported(line.Length%2==0);
                    for(int j=0;j<line.Length;j+=2)
                    {
                        Unsupported(k<terms.Length);
                        var pair=(Json)terms[k++];
                        Number(line[j],pair["PERIOD"],"SPFC/PERIOD");
                        Number(line[j+1],pair["VALUE"],"SPFC/VALUE");
                    }
                }
                Require(terms.Length==k,"SPFC/曲线点数");
            }
            Require(rows.Count==count,"SPFC/数量");
        });
        if(scan.Tables.ContainsKey("SPLC"))Match("SPLC","SPLDCASE","反应谱荷载名称、方向、角度、比例、组合方式及函数名",(rows,lines)=>{
            int count=0;
            for(int i=0;i<lines.Count;i++)
            {
                var p=lines[i].Parts;
                if(!p[0].StartsWith("NAME="))continue;
                var row=Named(rows,p[0].Substring(5),"SPLC");
                count++;
                Equal(p[1],row["DIR"],"SPLC/DIR");
                Number(p[2],row["ANGLE"],"SPLC/ANGLE");
                Number(p[3],row["SCALE"],"SPLC/SCALE");
                Unsupported(i+2<lines.Count);
                Equal(lines[i+1].Parts[0],row["COMTYPE"],"SPLC/COMTYPE");
                var names=row["aFUNCNAME"] as object[];
                Unsupported(names!=null && names.Length==lines[i+2].Parts.Length);
                for(int n=0;n<names.Length;n++)Equal(lines[i+2].Parts[n],names[n],"SPLC/FUNC");
            }
            Require(rows.Count==count,"SPLC/数量");
        });
    }
}
