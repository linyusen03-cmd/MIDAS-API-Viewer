using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Json=System.Collections.Generic.Dictionary<string,object>;

internal sealed partial class MgtCheck
{
    // Field offsets depend on which face/edge form GEN wrote. Never align
    // multiple loads using the volatile ITEMS.ID or the position of an item.
    private static bool PressureValue(string text, object raw)
    {
        if(raw==null)return false;
        double a=Double.Parse(text,NumberStyles.Float,CultureInfo.InvariantCulture);
        double b=Convert.ToDouble(raw,CultureInfo.InvariantCulture);
        // The GEN pressure writer emits six significant digits. Permit only
        // the value actually obtained by formatting the DB number that way.
        return a==b || a==Double.Parse(b.ToString("G6",CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
    }
    private static bool PressureItem(Json item,string[] p,string load)
    {
        string shape=p[2],location=shape=="PLATE"?p[3]:shape=="SOLID"?"PRES":"EDGE";
        bool plateFace=shape=="PLATE"&&location=="FACE";
        bool edge=location=="EDGE";
        Unsupported((shape=="PLATE"&&(plateFace||edge)) || shape=="SOLID" || shape=="PLANE");
        int dir=shape=="PLATE"&&edge?5:4;
        int force=dir+(edge?4:5),size=edge?3:5;

        if(p.Length<force+size)throw new FormatException();
        if(Convert.ToString(ModelData.Get(item,"LCNAME"))!=load||
            Convert.ToString(ModelData.Get(item,"GROUP_NAME"))!=(p.Length>force+size?p[force+size]:"")||
            Convert.ToString(ModelData.Get(item,"CMD")??"PRES")!=p[1] ||
            Convert.ToString(ModelData.Get(item,"ELEM_TYPE")??"PLATE")!=shape||
            Convert.ToString(ModelData.Get(item,"FACE_EDGE_TYPE"))!=location||
            Convert.ToString(ModelData.Get(item,"DIRECTION")??"NORMAL")!=p[dir])return false;
        if(!plateFace && Convert.ToString(ModelData.Get(item,"EDGE_FACE"))!=p[dir-1])return false;
        if(!edge)
        {
            Unsupported(p[dir+4]=="YES"||p[dir+4]=="NO");
            if(Convert.ToBoolean(ModelData.Get(item,"OPT_PROJECTION")??false)!=(p[dir+4]=="YES"))return false;
        }
        var values=ModelData.Get(item,"FORCES") as object[];
        Unsupported(values!=null && values.Length>=size);
        if(p[dir]=="VECTOR")
        {
            var vector=item["VECTORS"] as object[];
            Unsupported(vector!=null && vector.Length==3);
            for(int i=0;i<3;i++)if(!PressureValue(p[dir+1+i],vector[i]))return false;
        }
        for(int i=0;i<size;i++)if(!PressureValue(p[force+i],values[i]))return false;
        return true;
    }

    private void Pressure()
    {
        Match("PRES","PRESSURE","压力荷载单元、工况、组、位置、方向、投影及荷载值",(rows,lines)=>{
            var items=new Dictionary<string,List<Json>>();
            foreach(var pair in rows)
            {
                var values=ModelData.Get(pair.Value as Json,"ITEMS") as object[];
                Unsupported(values!=null && values.All(v=>v is Json));
                items[pair.Key]=values.Cast<Json>().ToList();
            }
            foreach(var line in lines)
            {
                var p=line.Parts;
                Unsupported(p[1]=="PRES" && line.Case!="");
                foreach(string id in ModelData.ExpandList(p[0]))
                {
                    List<Json> group;
                    Require(items.TryGetValue(id,out group),"PRES/"+id);
                    int index=group.FindIndex(x=>PressureItem(x,p,line.Case));
                    Require(index>=0,"PRES/"+id+"/"+line.Case+" 方向、位置、组或数值");
                    group.RemoveAt(index);
                }
            }
            Require(items.Values.All(v=>v.Count==0),"PRES 仍有未配对的荷载子项");
        });
    }
}
