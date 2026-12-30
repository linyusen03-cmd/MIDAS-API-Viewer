using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

// These are the tables understood by the monitor, not an inventory of all GEN data.
internal static class ModelData
{
    public static readonly Dictionary<string, string> Names = new Dictionary<string, string>
    {
        { "UNIT", "单位" }, { "GRUP", "结构组" }, { "NODE", "节点" }, { "ELEM", "单元" },
        { "MATL", "材料" }, { "SECT", "截面" }, { "CONS", "一般支承" },
        { "FRLS", "梁端释放" }, { "ELNK", "弹性连接" }, { "NSPR", "节点弹性支承" },
        { "STLD", "静力工况" }, { "BODF", "自重" }, { "BMLD", "梁荷载" },
        { "CNLD", "节点荷载" }, { "LCOM-GEN", "一般组合" }, { "LCOM-STEEL", "钢设计组合" },
        { "DSTL", "钢设计规范" }, { "LENG", "无支撑长度" }, { "MEMB", "构件定义" },
        { "STYP", "结构设置" }, { "ACTL", "分析控制" },
        { "PRES", "压力荷载" }, { "THIK", "板厚" }
    };

    // Only counters whose meaning matches the table are used. A silent response
    // for an unmapped table cannot establish that the last row was deleted.
    private static readonly Dictionary<string, string> Counters = new Dictionary<string, string>
    {
        { "GRUP", "组" }, { "NODE", "节点" }, { "ELEM", "单元" }, { "MATL", "材料" }, { "SECT", "截面" },
        { "CONS", "一般支承" }, { "FRLS", "释放梁单元约束" }, { "ELNK", "弹性连接" },
        { "NSPR", "节点弹性支承" }, { "STLD", "静力荷载工况" }, { "BODF", "自重" },
        { "BMLD", "梁单元荷载" }, { "CNLD", "节点荷载" }, { "LCOM-GEN", "荷载组合" },
        { "LCOM-STEEL", "荷载组合(钢结构)" }, { "STYP", "结构类型" }, { "ACTL", "主控数据" },
        { "PRES","压力荷载" }, { "THIK","板厚" }
    };

    public static IEnumerable<string> ExpandList(string raw)
    {
        if (String.IsNullOrWhiteSpace(raw)) yield break;
        var tokens = Regex.Split(Regex.Replace(raw.Trim(), @"\s*(to|by)\s*", "$1", RegexOptions.IgnoreCase), @"\s+");
        int total = 0;
        foreach (string token in tokens)
        {
            var m = Regex.Match(token, @"^(\d+)(?:to(\d+)(?:by(\d+))?)?$", RegexOptions.IgnoreCase);
            int first, last, step;
            if (!m.Success || !Int32.TryParse(m.Groups[1].Value, out first) || first < 1 ||
                !Int32.TryParse(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value, out last) ||
                !Int32.TryParse(m.Groups[3].Success ? m.Groups[3].Value : "1", out step) || last < first || step < 1)
                throw new FormatException("对象编号格式未识别");
            for (long value = first; value <= last; value += step)
            {
                if (++total > 2000000) throw new FormatException("范围过大");
                yield return value.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public static string Encode(object value)
    {
        return new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(value);
    }

    public static object Get(Json value, string key)
    {
        object result;
        return value != null && value.TryGetValue(key, out result) ? result : null;
    }

    public static Json First(Json response, string key)
    {
        return Get(Get(response, key) as Json, "1") as Json;
    }

    public static Dictionary<string, int> Counts(Json response)
    {
        var result = new Dictionary<string, int>();
        var status = Get(response, "PROJECTSTATUS") as Json;
        foreach (var group in new[] { "DATA", "DATA_LOAD" })
        {
            var rows = Get(status, group) as object[];
            if (rows == null) continue;
            foreach (object[] row in rows.OfType<object[]>())
            {
                int count;
                if (row.Length >= 2 && row[0] is string &&
                    Int32.TryParse(Convert.ToString(row[1]), out count) && count >= 0)
                    result[(string)row[0]] = count;
            }
        }
        return result;
    }

    public static Json Table(string name, Json reply, Dictionary<string, int> counts, out string problem)
    {
        problem = null;
        string counter;
        int expected = -1, number;
        if (Counters.TryGetValue(name, out counter) && counts.TryGetValue(counter, out number))
            expected = number;
        if (reply == null || reply.ContainsKey("error"))
            problem = "没有有效响应";
        else if (!reply.ContainsKey(name))
        {
            if (reply.Count == 1 && (Get(reply, "message") as string) == "")
            {
                if (expected == 0) return new Json();
                problem = expected < 0 ? "空消息，无独立数量佐证" : "空消息与数量不符";
            }
            else problem = "缺少预期数据键";
        }
        else
        {
            var rows = reply[name] as Json;
            if (rows == null || rows.Any(kv => !(kv.Value is Json) || ((Json)kv.Value).Count == 0))
                problem = "数据结构异常";
            else if (name == "UNIT" && (String.IsNullOrEmpty(Get(First(reply, name), "DIST") as string)
                || String.IsNullOrEmpty(Get(First(reply, name), "FORCE") as string)))
                problem = "单位不完整";
            else if (name == "NODE" && rows.Values.Cast<Json>().Any(v =>
                !Number(Get(v, "X")) || !Number(Get(v, "Y")) || !Number(Get(v, "Z"))))
                problem = "节点坐标不完整";
            else
            {
                int count = rows.Count;
                if (name == "BMLD" || name == "CNLD" || name=="PRES")
                {
                    count = 0;
                    foreach (var row in rows.Values.Cast<Json>())
                    {
                        var items = Get(row, "ITEMS") as object[];
                        if (items == null || items.Length == 0 || items.Any(item => !(item is Json)))
                        {
                            problem = "荷载子项不完整";
                            return null;
                        }
                        if(name=="PRES" && items.Cast<Json>().Any(x=>String.IsNullOrWhiteSpace(Get(x,"LCNAME") as string) ||
                            String.IsNullOrWhiteSpace(Get(x,"DIRECTION") as string) ||
                            !(Get(x,"FORCES") is object[]) || ((object[])x["FORCES"]).Length==0 ||
                            !((object[])x["FORCES"]).All(Number)))
                        {problem="压力荷载工况、方向或数值不完整";return null;}
                        count += items.Length;
                    }
                }
                if (expected >= 0 && count != expected)
                    problem = "记录数 " + count + "，项目统计 " + expected;
                else return rows;
            }
        }
        return null;
    }

    private static bool Number(object value)
    {
        return value is int || value is long || value is double || value is decimal || value is float;
    }

    public static bool SameScalar(object a, object b)
    {
        if (Object.Equals(a, b)) return true;
        if (!Number(a) || !Number(b)) return false;
        // Compare the round-trip value, never a rounded display string.
        decimal x, y;
        return Decimal.TryParse(Encode(a), NumberStyles.Float, CultureInfo.InvariantCulture, out x)
            && Decimal.TryParse(Encode(b), NumberStyles.Float, CultureInfo.InvariantCulture, out y)
            && x == y && (x != 0 || Convert.ToDouble(a) == Convert.ToDouble(b));
    }

    public static string Units(Json unitTable)
    {
        var row = Get(unitTable, "1") as Json;
        return Convert.ToString(Get(row, "FORCE")) + " / " + Convert.ToString(Get(row, "DIST"));
    }
}

internal sealed class TableFrame
{
    public readonly Json Rows;
    public readonly DateTime At;

    public TableFrame(Json rows, DateTime at)
    {
        Rows = rows;
        At = at;
    }
}

// Keep the JSON values themselves. Formatting and Chinese comments never participate in comparison.
internal sealed class Changes
{
    public string Table;
    public DateTime ObservedAt;
    // Row references point to immutable sampled objects. The package verifier
    // can replay them without parsing display text or guessing API defaults.
    public readonly Json OldRows = new Json();
    public readonly Json NewRows = new Json();
    public readonly Json Before = new Json();
    public readonly Json After = new Json();
    public readonly HashSet<string> Keys = new HashSet<string>();
    public readonly List<string> Actions = new List<string>();
    public int Fields;
    public int Added, Removed, Edited;

    public void Include(string table, string id, Json prior, Json next)
    {
        int start = Fields;
        string path = table + "/" + id;
        if (prior == null) { Added++; After.Add(path, next); Fields++; }
        else if (next == null) { Removed++; Before.Add(path, prior); Fields++; }
        else
        {
            Diff(path, prior, next);
            if (start == Fields) return;
            Edited++;
        }
        Table = table;
        if (prior != null) OldRows.Add(id, prior);
        if (next != null) NewRows.Add(id, next);
        Keys.Add(id);
        Actions.Add((prior == null ? "新增 " : next == null ? "删除 " : "修改 ") + id);
    }

    // ITEMS arrays are sets keyed by ID. Arrays such as ELEM.NODE, section dimensions
    // and load vectors must retain their positional meaning.
    internal static Json IndexItems(object[] array)
    {
        var map = new Json();
        foreach (var value in array)
        {
            string id = Convert.ToString(ModelData.Get(value as Json, "ID"));
            if (id.Length == 0 || map.ContainsKey(id)) return null;
            map.Add(id, value);
        }
        return map;
    }

    private static string LoadKey(Json row, bool detailed)
    {
        string c = Convert.ToString(ModelData.Get(row,"LCNAME"));
        if (c=="") return null;
        var parts = new List<string>{c,Convert.ToString(ModelData.Get(row,"GROUP_NAME"))};
        if (detailed)
            foreach(string name in new[]{"CMD","TYPE","DIRECTION","D","USE_PROJECTION","USE_ECCEN","ELEM_TYPE","FACE_EDGE_TYPE","EDGE_FACE","VECTORS","OPT_PROJECTION"})
                parts.Add(ModelData.Encode(ModelData.Get(row,name)));
        return String.Join("·",parts).TrimEnd('·');
    }

    // In GEN a new load may reuse an ID or renumber all ITEMS. Match unique
    // case/group pairs first. Keep the entire ambiguous subset when necessary.
    private bool LoadDiff(string path,object[] a,object[] b)
    {
        var rows=a.Concat(b).OfType<Json>().ToArray();
        if (rows.Length!=a.Length+b.Length || rows.Any(r=>LoadKey(r,false)==null)) return false;
        foreach(var group in rows.GroupBy(r=>LoadKey(r,false)))
        {
            var left=a.Cast<Json>().Where(x=>LoadKey(x,false)==group.Key).ToArray();
            var right=b.Cast<Json>().Where(x=>LoadKey(x,false)==group.Key).ToArray();
            bool multi=left.Length>1 || right.Length>1;
            var before=left.GroupBy(x=>LoadKey(x,multi)).ToDictionary(g=>g.Key,g=>g.ToArray());
            var after=right.GroupBy(x=>LoadKey(x,multi)).ToDictionary(g=>g.Key,g=>g.ToArray());
            foreach(var key in before.Keys.Union(after.Keys))
            {
                Json[] v0,v1;
                if(!before.TryGetValue(key,out v0))v0=new Json[0];
                if(!after.TryGetValue(key,out v1))v1=new Json[0];
                string label=path+"[工况]/"+key.Replace("~","~0").Replace("/","~1");
                if(v0.Length>1||v1.Length>1)
                {
                    var old=v0.Select(ModelData.Encode).OrderBy(x=>x).ToArray();
                    var now=v1.Select(ModelData.Encode).OrderBy(x=>x).ToArray();
                    if(old.SequenceEqual(now))continue;
                    label+="（同类多项，整组对比）";
                    if(v0.Length>0)Before[label]=v0;
                    if(v1.Length>0)After[label]=v1;
                    Fields++;
                }
                else if(v0.Length==0){After[label]=v1[0];Fields++;}
                else if(v1.Length==0){Before[label]=v0[0];Fields++;}
                else Diff(label,v0[0],v1[0]);
            }
        }
        return true;
    }

    private void Diff(string path, object a, object b)
    {
        if (ModelData.SameScalar(a, b)) return;
        var left = a as Json;
        var right = b as Json;
        var oldList = a as object[];
        var newList = b as object[];
        if (oldList != null && newList != null && path.EndsWith("/ITEMS", StringComparison.Ordinal))
        {
            if ((path.StartsWith("BMLD/") || path.StartsWith("CNLD/") || path.StartsWith("PRES/")) && LoadDiff(path,oldList,newList)) return;
            left = IndexItems(oldList);
            right = IndexItems(newList);
            path += "[ID]";
        }
        if (left != null && right != null)
        {
            foreach (string key in left.Keys.Union(right.Keys))
            {
                string child = path + "/" + key.Replace("~", "~0").Replace("/", "~1");
                if (!left.ContainsKey(key)) { After.Add(child, right[key]); Fields++; }
                else if (!right.ContainsKey(key)) { Before.Add(child, left[key]); Fields++; }
                else Diff(child, left[key], right[key]);
            }
            return;
        }
        if (oldList != null && newList != null && path.StartsWith("GRUP/") &&
            (path.EndsWith("/E_LIST") || path.EndsWith("/N_LIST")))
        {
            if (oldList.Select(Convert.ToString).OrderBy(v=>v).SequenceEqual(newList.Select(Convert.ToString).OrderBy(v=>v))) return;
            Before[path]=oldList; After[path]=newList; Fields++; return;
        }
        if(oldList!=null && newList!=null && oldList.Length!=newList.Length && path.StartsWith("MGT-DATA/"))
        {
            // Retain the changed span rather than duplicating a large table in the grid.
            // OldRows / NewRows still carry the complete block for replay.
            int prefix=0,tail=0,cap=Math.Min(oldList.Length,newList.Length);
            while(prefix<cap && Object.Equals(oldList[prefix],newList[prefix]))prefix++;
            while(tail<cap-prefix && Object.Equals(oldList[oldList.Length-1-tail],newList[newList.Length-1-tail]))tail++;
            string item=path+"["+prefix+"...]";
            Before[item]=oldList.Skip(prefix).Take(oldList.Length-prefix-tail).ToArray();
            After[item]=newList.Skip(prefix).Take(newList.Length-prefix-tail).ToArray();
            Fields++;return;
        }
        if (oldList != null && newList != null && oldList.Length == newList.Length)
        {
            for (int i = 0; i < oldList.Length; i++) Diff(path + "[" + i + "]", oldList[i], newList[i]);
            return;
        }
        Before[path] = a;
        After[path] = b;
        Fields++;
    }

    // Show a short verified value pair without flattening entire rows or exposing
    // arbitrary text fields. Keep the original paths and values in the diff.
    private string Pair(string path)
    {
        object a,b;
        if(!Before.TryGetValue(path,out a) || !After.TryGetValue(path,out b) ||
           a is Json || b is Json || a is object[] || b is object[]) return "";
        string left=MonitorText.Safe(Convert.ToString(a,CultureInfo.InvariantCulture));
        string right=MonitorText.Safe(Convert.ToString(b,CultureInfo.InvariantCulture));
        return left=="" || right=="" || left.Length>32 || right.Length>32 || left==right ? "" : left+" → "+right;
    }

    private string Preview(string table)
    {
        if (Edited==0) return "";
        if (table=="MATL" && Keys.Count==1)
        {
            string prefix="MATL/"+Keys.First()+"/";
            string grade=Pair(prefix+"PARAM[0]/DB");
            if (grade!="") return grade==Pair(prefix+"NAME") ? grade+"（名称、牌号）" : "牌号 "+grade;
        }
        foreach (var path in Before.Keys.Take(16))
        {
            string field=path.Substring(path.LastIndexOf('/')+1);
            string label;
            if (table=="MATL" && (field=="NAME" || field=="DB")) label=field=="NAME"?"名称":"牌号";
            else if (table=="SECT" && field=="SECT_NAME") label="名称";
            else if (table=="ELEM" && (field=="MATL" || field=="SECT")) label=field=="MATL"?"材料号":"截面号";
            else if (table=="DSTL" && field=="DGNCODE") label="规范";
            else if ((table=="PRES" || table=="BMLD" || table=="CNLD") &&
                Regex.IsMatch(field,@"^(?:DIRECTION|FORCES|FORCE|P|D|LOAD)(?:\[\d+\])?$"))
                label=field=="DIRECTION"?"方向":field;
            else continue;
            string pair=Pair(path);
            if(pair!="")return (Keys.Count==1?"":"例 "+path.Split('/')[1]+" 号 ")+label+" "+pair;
        }
        return "";
    }

    public string Summary(string table)
    {
        string text = CoveragePlan.Title(table) + " · ";
        if(table==CoveragePlan.Steel)
        {
            var fields=Before.Keys.Union(After.Keys).Select(path=>{
                string key=path.Split('/').Last();
                string label=key=="NetGrossAreaRatio"?"净毛比":key=="SafeLevel"?"结构安全等级原码":key=="DGNCODE"?"规范":key;
                string pair=label==key?"":Pair(path);
                return pair==""?label:label+" "+pair;
            }).Distinct();
            return text+String.Join("、",fields.Take(8));
        }
        if(table==CoveragePlan.Raw||table==CoveragePlan.Counts)
            return text+String.Join("、",Keys.Take(8))+(Keys.Count>8?" 等 "+Keys.Count+" 项":"");
        if(table=="PRES")text+="涉及 "+Keys.Count+" 个单元 · ";
        string hint=Preview(table);
        if(hint!="")hint=" · "+hint;
        if (Actions.Count == 1)
            return text + Actions[0] + " 号" + hint + (Edited == 1 ? "，" + Fields + " 个字段" : "");
        return text + String.Join("，", new[] { "新增 " + Added, "修改 " + Edited, "删除 " + Removed }
            .Where(n => !n.EndsWith(" 0", StringComparison.Ordinal))) + hint;
    }

    public string Related(string table, Json elements)
    {
        if (elements == null || (table != "NODE" && table != "MATL" && table != "SECT")) return "";
        var ids = new List<string>();
        foreach (var item in elements)
        {
            object value = ModelData.Get(item.Value as Json, table);
            var nodes = value as object[];
            if (table == "NODE" ? nodes != null && nodes.Any(n => Keys.Contains(Convert.ToString(n)))
                                 : Keys.Contains(Convert.ToString(value)))
                ids.Add(item.Key);
        }
        if (ids.Count == 0) return "";
        return " · 关联单元 " + String.Join("、", ids.Take(15)) +
               (ids.Count > 15 ? " 等 " + ids.Count + " 个" : "");
    }
}
