using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class ReviewPackage
{
    private string SupplementSummary()
    {
        var sb=new StringBuilder("## 补充数据核对\n\n");
        sb.AppendLine("候选数据库键 "+CoveragePlan.Codes.Length+" 个，当前快照中可用数据库表 "+
            End.Tables.Keys.Count(x=>CoveragePlan.IsDb(x)&&!End.Issues.ContainsKey(x))+
            " 张。实际数据源与时刻见 15。探测范围不等于已验证范围。");
        sb.AppendLine("MGT 读取 "+End.Blocks.Count+" 种命令段。MGT-DATA 保留各段非注释行、重复命令及荷载上下文，未知格式按原文比较。数字精度、排序或文本变化也可能导致差异。");
        sb.AppendLine("PROJECT-COUNTS 按原生项目统计名称比对数量。统计与原文变化可能和数据库变更重复，不能相加作为操作次数。");
        TableFrame steel,pressure;
        if(!End.Issues.ContainsKey(CoveragePlan.Steel) && End.Tables.TryGetValue(CoveragePlan.Steel,out steel))
        {
            sb.AppendLine("\n### 钢设计规范选项\n");
            foreach(var row in steel.Rows.Values.OfType<Json>())
                foreach(var f in row)sb.AppendLine("- "+(f.Key=="SafeLevel"?"结构安全等级原码 SafeLevel":
                    f.Key=="NetGrossAreaRatio"?"净毛比 NetGrossAreaRatio":f.Key)+"　"+ModelData.Encode(f.Value));
            sb.AppendLine("选项按当前 MGT 规范字段读取。安全等级保留原始编码，未校准前不按数值推断一、二、三级。DSTL 只用于核对规范代号。");
        }
        if(End.Issues.ContainsKey(CoveragePlan.Steel))sb.AppendLine("- 待核　"+End.Issues[CoveragePlan.Steel]);
        if(End.Tables.TryGetValue("PRES",out pressure)&&!End.Issues.ContainsKey("PRES"))
        {
            sb.AppendLine("\n### 压力荷载\n");
            foreach(var group in pressure.Rows.SelectMany(pair=>((object[])((Json)pair.Value)["ITEMS"])
                .Cast<Json>().Select(v=>new{id=pair.Key,item=v})).GroupBy(x=>new{
                    load=ModelData.Get(x.item,"LCNAME"),dir=ModelData.Get(x.item,"DIRECTION"),
                    face=ModelData.Get(x.item,"FACE_EDGE_TYPE"),name=ModelData.Get(x.item,"GROUP_NAME")}))
            {
                var values=group.Select(x=>ModelData.Encode(x.item["FORCES"])).Distinct().ToArray();
                sb.AppendLine("- "+group.Key.load+" · "+group.Key.dir+" · "+group.Key.face+
                    " · 组 "+(Convert.ToString(group.Key.name)==""?"（无）":group.Key.name)+" · "+
                    group.Select(x=>x.id).Distinct().Count()+" 个单元，"+group.Count()+" 条，"+
                    (values.Length==1?"FORCES "+values[0]:values.Length+" 种荷载向量，详见 09/PRES"));
            }
        }
        else sb.AppendLine("\n压力荷载缺少有效 API 证据，请核对 MGT 的 PRESSURE。");
        return sb.ToString();
    }
}
