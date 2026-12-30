using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Json = System.Collections.Generic.Dictionary<string, object>;

// Compare only documented layouts actually understood by this reader. Keep the
// complete original file in the ZIP, including sections not represented by DB.
internal sealed partial class MgtCheck
{
    public readonly List<string> Checked = new List<string>();
    public readonly List<string> Unknown = new List<string>();
    public readonly List<string> Sections = new List<string>();
    private readonly Dictionary<string, List<Line>> blocks = new Dictionary<string, List<Line>>();
    private ModelScan scan;

    private sealed class Line
    {
        public string Case;
        public string[] Parts;
    }

    private void Parse(byte[] bytes)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { text = Encoding.GetEncoding(54936).GetString(bytes); }
        string section = "", load = "";
        bool end = false;
        using (var input = new StringReader(text.TrimStart('\uFEFF')))
        {
            string line;
            while ((line = input.ReadLine()) != null)
            {
                line = line.Split(';')[0].Trim();
                if (line == "") continue;
                if (line[0] == '*')
                {
                    section = line.Substring(1).Split(',', ' ', '\t')[0].ToUpperInvariant();
                    if (section == "ENDDATA") { end = true; break; }
                    if (section == "USE-STLD") load = MgtSnapshot.Csv(line).Skip(1).FirstOrDefault()??"";
                    if (!blocks.ContainsKey(section))
                    {
                        blocks[section] = new List<Line>();
                        Sections.Add(section);
                    }
                    continue;
                }
                if (section != "")
                    blocks[section].Add(new Line { Case = load, Parts = MgtSnapshot.Csv(line) });
            }
        }
        if (!end || !blocks.ContainsKey("VERSION") || !blocks.ContainsKey("UNIT") || blocks["UNIT"].Count != 1)
            throw new InvalidOperationException("MGT 缺失版本、单位或结束标记。");
    }

    private static void Require(bool valid, string field)
    {
        if (!valid) throw new InvalidOperationException("MGT 与 API 读数不一致 · " + field + "。请检查数据后再导出。");
    }

    private static void Unsupported(bool condition)
    {
        if (!condition) throw new FormatException();
    }

    private static void Equal(string actual, object expected, string field)
    {
        Unsupported(expected != null);
        Require(String.Equals(actual, Convert.ToString(expected, CultureInfo.InvariantCulture),
            StringComparison.OrdinalIgnoreCase), field);
    }

    private static void Number(string actual, object expected, string field)
    {
        Unsupported(expected != null);
        double a = Double.Parse(actual, NumberStyles.Float, CultureInfo.InvariantCulture);
        double b = Convert.ToDouble(expected, CultureInfo.InvariantCulture);
        Require(Math.Abs(a - b) <= 1e-8 + 1e-6 * Math.Max(Math.Abs(a), Math.Abs(b)), field);
    }

    private static Json Row(Json rows, string id, string table)
    {
        var value = ModelData.Get(rows, id) as Json;
        Require(value != null, table + " 对象 " + id);
        return value;
    }

    private void Match(string db, string block, string range, Action<Json, List<Line>> verify)
    {
        TableFrame frame;
        if (!scan.Tables.TryGetValue(db, out frame)) { Unknown.Add(db + " 缺少有效回读"); return; }
        List<Line> lines;
        if (!blocks.TryGetValue(block, out lines)) lines = new List<Line>();
        if (frame.Rows.Count == 0 && lines.Count == 0) { Checked.Add(db + " 两侧均无记录"); return; }
        if(db=="PRES" && lines.Count==0 && frame.Rows.Count>0)Require(false,"PRES 缺失压力数据段");
        if (lines.Count == 0 && db != "NODE" && db != "ELEM") { Unknown.Add(db + " 缺少可辨识的 MGT 段"); return; }
        try
        {
            verify(frame.Rows, lines);
            Checked.Add(db + " · " + range + "（" + frame.Rows.Count + " 个对象）");
        }
        catch (Exception e)
        {
            if (!(e is FormatException || e is IndexOutOfRangeException || e is OverflowException ||
                e is KeyNotFoundException || e is InvalidCastException || e is ArgumentException)) throw;
            Unknown.Add(db + " 格式超出已验证范围，请查 *" + block);
        }
    }

    private void ById(string db, string section, string scope, Action<Json, string[], string> compare)
    {
        Match(db, section, scope, (rows, lines) =>
        {
            var ids = new HashSet<string>();
            foreach (var line in lines)
            {
                string[] p = line.Parts;
                int parsed;
                Unsupported(Int32.TryParse(p[0], out parsed) && ids.Add(p[0]));
                compare(Row(rows, p[0], db), p, db + "/" + p[0]);
            }
            Require(ids.Count == rows.Count, db + " 数量");
        });
    }

    private void Loads(string db, string section, bool beam)
    {
        Match(db, section, beam ? "工况、类型、方向、位置及荷载值" : "工况、三向力和三向力矩", (rows, lines) =>
        {
            var keys = new HashSet<string>();
            foreach (var line in lines)
            {
                var p = line.Parts;
                string key = db + "/" + p[0] + "/" + line.Case;
                int id;
                Unsupported(Int32.TryParse(p[0], out id) && keys.Add(key));
                object[] entries = Row(rows, p[0], db)["ITEMS"] as object[];
                Unsupported(entries != null);
                var matches = entries.OfType<Json>().Where(j => (string)j["LCNAME"] == line.Case).ToArray();
                Unsupported(matches.Length <= 1);
                Require(matches.Length == 1, key);
                var item = matches[0];
                if (beam)
                {
                    Unsupported(p[1] == "BEAM" && p[2] == "UNILOAD" && p[5] == "NO");
                    Equal(p[2], item["TYPE"], key);
                    Equal(p[3], item["DIRECTION"], key);
                    for (int i = 0; i < 4; i++)
                    {
                        Number(p[10 + i * 2], ((object[])item["D"])[i], key + "/D");
                        Number(p[11 + i * 2], ((object[])item["P"])[i], key + "/P");
                    }
                }
                else
                {
                    string[] fields = { "FX", "FY", "FZ", "MX", "MY", "MZ" };
                    for (int i = 0; i < fields.Length; i++) Number(p[i + 1], item[fields[i]], key + "/" + fields[i]);
                }
            }
            Require(keys.Count == rows.Values.Cast<Json>().Sum(r => ((object[])r["ITEMS"]).Length), db + " 荷载条数");
        });
    }

    private void Combinations(string db, string type)
    {
        Match(db, "LOADCOMB", "组合名、成分工况和系数", (rows, lines) =>
        {
            var ids = new HashSet<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                var p = lines[i].Parts;
                if (!p[0].StartsWith("NAME=") || p[1] != type) continue;
                string name = p[0].Substring(5);
                Unsupported(ids.Add(name) && i + 1 < lines.Count);
                var selected = rows.Values.Cast<Json>().Where(m => Convert.ToString(m["NAME"]) == name).ToArray();
                Require(selected.Length == 1, db + "/" + name);
                var parts = new List<string>();
                while(i+1<lines.Count && !lines[i+1].Parts[0].StartsWith("NAME="))
                    parts.AddRange(lines[++i].Parts);
                var terms = selected[0]["vCOMB"] as object[];
                Unsupported(terms != null && parts.Count%3==0);
                Require(parts.Count==terms.Length*3,db+"/"+name+"/组合成分数量");
                for (int k = 0; k < terms.Length; k++)
                {
                    var term = (Json)terms[k];
                    Equal(parts[3*k], term["ANAL"], name);
                    Equal(parts[3*k+1], term["LCNAME"], name);
                    Number(parts[3*k+2], term["FACTOR"], name + "/系数");
                }
            }
            Unsupported(ids.Count > 0 || rows.Count == 0);
            Require(ids.Count == rows.Count, db + " 组合数量");
        });
    }

    private void FrameReleases()
    {
        // In the Chinese GEN NX sample each release spans two MGT lines.
        // Some DB releases have a seventh component that MGT does not print.
        bool hasExtra = false;
        Match("FRLS", "FRAME-RLS", "单元、输入方式、两端前六个释放位及数值、边界组", (rows, lines) =>
        {
            Unsupported(lines.Count % 2 == 0);
            var seen = new HashSet<string>();
            for (int i = 0; i < lines.Count; i += 2)
            {
                string[] a = lines[i].Parts, b = lines[i + 1].Parts;
                int id;
                Unsupported(a.Length == 9 && b.Length == 8 && Int32.TryParse(a[0], out id) &&
                    (a[1] == "YES" || a[1] == "NO") && seen.Add(a[0]));
                string label = "FRLS/" + a[0];
                var items = Row(rows, a[0], "FRLS")["ITEMS"] as object[];
                Unsupported(items != null && items.Length == 1 && items[0] is Json);
                var release = (Json)items[0];
                Require(Object.Equals(release["bVALUE"], a[1] == "YES"), label + "/bVALUE");
                Require(String.Equals(b[7], Convert.ToString(release["GROUP_NAME"]), StringComparison.Ordinal), label + "/GROUP_NAME");
                foreach (string end in new[] { "I", "J" })
                {
                    string[] fields = end == "I" ? a : b;
                    int offset = end == "I" ? 2 : 0;
                    string flag = release["FLAG_" + end] as string;
                    var values = release["VALUE_" + end] as object[];
                    Unsupported(flag != null && values != null && (flag.Length == 6 || flag.Length == 7) &&
                        (values.Length == 6 || values.Length == 7) && fields[offset].Length == 6);
                    Require(fields[offset] == flag.Substring(0, 6), label + "/FLAG_" + end);
                    for (int j = 0; j < 6; j++)
                        Number(fields[offset + 1 + j], values[j], label + "/VALUE_" + end + "[" + j + "]");
                    if (flag.Length > 6 || values.Length > 6) hasExtra = true;
                }
            }
            Require(seen.Count == rows.Count, "梁端释放数量");
        });
        if (hasExtra) Unknown.Add("FRLS 的 MGT 仅列前六项，数据库第七项无独立文本佐证");
    }

    public static MgtCheck Evaluate(byte[] raw, ModelScan scan)
    {
        var m = new MgtCheck { scan = scan };
        m.Parse(raw);
        var unit = m.blocks["UNIT"][0].Parts;
        Require(unit.Length >= 4, "单位列");
        int i = 0;
        foreach (var key in new[] { "FORCE", "DIST", "HEAT", "TEMPER" })
            Equal(unit[i++], ModelData.Get((Json)scan.Tables["UNIT"].Rows["1"], key), key);
        m.Checked.Add("UNIT · 力、长度、热量和温度");
        m.ById("NODE", "NODE", "编号和 XYZ 坐标", (row, p, tag) =>
        {
            Number(p[1], row["X"], tag + "/X");
            Number(p[2], row["Y"], tag + "/Y");
            Number(p[3], row["Z"], tag + "/Z");
        });
        m.ById("ELEM", "ELEMENT", "梁及板单元的材料、截面或板厚、节点及梁角度", (row, p, tag) =>
        {
            Unsupported(p[1] == "BEAM" || p[1] == "PLATE");
            Equal(p[1], row["TYPE"], tag);
            Equal(p[2], row["MATL"], tag + "/材料");
            Equal(p[3], row["SECT"], tag + "/截面");
            Equal(p[4], ((object[])row["NODE"])[0], tag + "/I");
            Equal(p[5], ((object[])row["NODE"])[1], tag + "/J");
            if(p[1]=="BEAM")Number(p[6], row["ANGLE"], tag + "/角度");
            else
            {
                Equal(p[6], ((object[])row["NODE"])[2], tag + "/K");
                Equal(p[7], ((object[])row["NODE"])[3], tag + "/L");
            }
        });
        m.ById("MATL", "MATERIAL", "钢材类别、名称、标准与牌号", (row, p, tag) =>
        {
            Unsupported(p[1] == "STEEL" && p[9] == "1");
            var par = (Json)((object[])row["PARAM"])[0];
            Equal(p[1], row["TYPE"], tag);
            Equal(p[2], row["NAME"], tag);
            Equal(p[10], par["STANDARD"], tag + "/标准");
            Equal(p[12], par["DB"], tag + "/钢号");
        });
        m.ById("SECT", "SECTION", "库截面名称、库名和规格", (row, p, tag) =>
        {
            Unsupported(p[1] == "DBUSER" && p[13] == "1");
            var data = (Json)((Json)row["SECT_BEFORE"])["SECT_I"];
            Equal(p[2], row["SECT_NAME"], tag);
            Equal(p[14], data["DB_NAME"], tag + "/截面库");
            Equal(p[15], data["SECT_NAME"], tag + "/规格");
        });
        m.Match("STLD", "STLDCASE", "工况名和类型", (rows, lines) =>
        {
            Require(rows.Count == lines.Count, "静力工况数量");
            foreach (var l in lines)
                Require(rows.Values.Cast<Json>().Any(r => (string)r["NAME"] == l.Parts[0] &&
                    (string)r["TYPE"] == l.Parts[1]), "静力工况 " + l.Parts[0]);
        });
        m.Match("CONS", "CONSTRAINT", "支承节点及约束码", (rows, lines) =>
        {
            var seen = new HashSet<string>();
            foreach (var line in lines)
            {
                foreach (string id in ModelData.ExpandList(line.Parts[0]))
                {
                    var items = (object[])Row(rows, id, "CONS")["ITEMS"];
                    Unsupported(seen.Add(id) && items.Length == 1);
                    Equal(line.Parts[1], ((Json)items[0])["CONSTRAINT"], "CONS/" + id);
                }
            }
            Require(seen.Count == rows.Count, "支承数量");
        });
        m.Match("BODF", "SELFWEIGHT", "自重工况及三向系数", (rows, lines) =>
        {
            Require(lines.Count == rows.Count, "自重条数");
            foreach (var l in lines)
            {
                var selected = rows.Values.Cast<Json>().Where(r => (string)r["LCNAME"] == l.Case).ToArray();
                Unsupported(selected.Length == 1);
                for (int a = 0; a < 3; a++) Number(l.Parts[a], ((object[])selected[0]["FV"])[a], "自重");
            }
        });
        m.Match("GRUP","GROUP","组名、节点和单元集合",(rows,lines)=>
        {
            var seen=new HashSet<string>();
            foreach(var line in lines)
            {
                var p=line.Parts;
                Unsupported(p.Length>=3 && seen.Add(p[0]));
                var groups=rows.Values.Cast<Json>().Where(row=>Convert.ToString(ModelData.Get(row,"NAME"))==p[0]).ToArray();
                Require(groups.Length==1,"GRUP / "+p[0]);
                for(int col=1;col<=2;col++)
                {
                    string key=col==1?"N_LIST":"E_LIST";
                    var members=ModelData.Get(groups[0],key) as object[] ?? new object[0];
                    var ids=new HashSet<string>(ModelData.ExpandList(p[col]));
                    Require(ids.SetEquals(members.Select(Convert.ToString)),p[0]+" / "+key);
                }
            }
            Require(seen.Count==rows.Count,"结构组数量");
        });
        m.FrameReleases();
        m.Pressure();
        m.Spectrum();
        foreach(var item in new[]{"CONC","SRC","FDN","STLCOMP","SEISMIC"})
            if(scan.Tables.ContainsKey("LCOM-"+item))m.Combinations("LCOM-"+item,item);
        m.ById("THIK","THICKNESS","数值板厚名称及面内、面外厚度",(row,p,tag)=>{
            Unsupported(p[1]=="VALUE");
            Equal(p[1],row["TYPE"],tag);
            Equal(p[2],row["NAME"],tag);
            Number(p[4],row["T_IN"],tag+"/面内");
            if(p[3]=="NO") Number(p[5],row["T_OUT"],tag+"/面外");
            else Unsupported(p[3]=="YES");
        });
        m.Loads("BMLD", "BEAMLOAD", true);
        m.Loads("CNLD", "CONLOAD", false);
        m.Combinations("LCOM-STEEL", "STEEL");
        m.Combinations("LCOM-GEN", "GEN");
        m.Match("DSTL", "DGN-STEEL", "钢设计规范代号", (rows, lines) =>
        {
            Unsupported(lines[0].Parts[0].StartsWith("CODE="));
            Equal(lines[0].Parts[0].Substring(5), Row(rows, "1", "DSTL")["DGNCODE"], "设计规范");
        });
        return m;
    }
}
