using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Json=System.Collections.Generic.Dictionary<string,object>;

// GEN NX 2027 native DBG inventory, plus the non-Hyper-S keys in the vendor
// JSON index. Capability is established by a read, never by presence here.
internal static class CoveragePlan
{
    public const string Raw="MGT-DATA",Steel="MGT-STEEL",Counts="PROJECT-COUNTS";
    internal static readonly string[] Codes=@"ACTL ARPR BCCT BLDC BMLD BNGR BODF BTMP BUCK CAMB CCFC CGLP CJFG CLDR CLWP CMCS CMFT CNLD CONS CO_F CO_M
CO_S CO_T CRGR CRPC CSCS CSGR CUTL DCON DCTL DMAS DOEL DRLS DSTL DYFG DYLA DYNF EARE EDMP EFCT EIGV ELEM
ELNK EPMT EPSE EPST ESQW ESSF ETFC ETMP EWSF EXLD FBLA FBLD FIBR FIBW FIMP FMLD FRLS GALD GCMB GRDP GRUP
GSBG GSPR GSTP GTMP HAHS HECB HHCT HHND HPCE HSFC HSPT HSTG IEHC IEHG IEHP IELC IEPI IFGS IMFM IMPF INMF
IPCR IPDT KFAC LCOM-CFSTEEL LCOM-CONC LCOM-FDN LCOM-GEN LCOM-LINEAR LCOM-SEISMIC LCOM-SRC LCOM-STEEL
LCOM-STLCOMP LDGR LDSQ LENG LLAN LLANCH LLANID LLANOP LLANTR LTOM LTSR MADO MATD MATL MBTP MCON MDGN MEMB
MLFC MLSP MLSR MLTT MLTT-ELNK MLTT-NLNK MRFT MTCS MVCD MVCT MVCTBS MVCTCH MVCTID MVCTTR MVHC MVHL MVHLTR
MVLD MVLDBS MVLDCH MVLDEU MVLDID MVLDJP MVLDPL MVLDTR NBOF NLCT NLLP NLNK NMAS NODE NPLN NSPR NTMP NUCS
OFFS PDEL PHGE PHGT PLCB PNLA PNLD POGD POLC POSL POSP PRES PRLS PRST PSLT PSSF PTNS PZEF RCHK REBB REBC
REBR REBW RIGD RISS RPSC SBCT SBDO SDHY SDIS SDSP SDST SDVE SDVI SECF SECT SECV SEIS SINF SKEW SLAN
SLANCH SLANOP SLER SMCT SMLC SMPT SPAN SPFC SPLC SSEIS SSPS STAG STBK STCT STDG STLD STMP STOR STRPSSM
STYP SWIND TDCS TDGR TDME TDMF TDMT TDNA TDNT TDPL THFC THGA THGC THIK THIS THMS THNL THRE THRG THRI THRS
THSL TMAT TMLD TRFT TSGR UFIG ULCT ULFC UNIT VBEM VSEC WIND WMAK WNAT WSSF WVLD".Split((char[])null,StringSplitOptions.RemoveEmptyEntries);

    private static Dictionary<string,string> Pairs(string input)
    {
        var result=new Dictionary<string,string>();
        foreach(string entry in input.Split((char[])null,StringSplitOptions.RemoveEmptyEntries))
        {
            var pair=entry.Split('=');
            result[pair[0]]=pair[1];
        }
        return result;
    }

    // Hints for scheduling only. Some counters are not row counts (EIGV).
    internal static readonly Dictionary<string,string> Hints=Pairs(@"
STYP=结构类型 NUCS=已命名的UCS NPLN=已命名的平面 GRUP=组 BNGR=边界组 LDGR=荷载组 NODE=节点 ELEM=单元 MATL=材料
TDMF=时间依存性材料类型 TDMT=时间依存性材料 TDME=时间依存性材料(弹性) TMAT=时间依存性材料连接 EDMP=单元时间依存性材料特性
SECT=截面 SECF=截面刚度系数 TSGR=变截面组 THIK=板厚 CONS=一般支承 NSPR=节点弹性支承 GSTP=一般弹性支承类型 GSPR=一般弹性支承
ELNK=弹性连接 FRLS=释放梁单元约束 PRLS=释放板单元约束 OFFS=梁偏心 RIGD=刚性连接 DRLS=解除刚性板连接 PZEF=刚域 SKEW=节点局部坐标轴
DMAS=刚性楼板质量 NLLP=一般连接特性值 NLNK=一般连接 IEHP=非弹性铰特性值 IEHG=分配非弹性铰 NMAS=节点质量 LTOM=荷载转换为质量 BLDC=建筑控制数据 STOR=层
STLD=静力荷载工况 BODF=自重 NBOF=节点体积力 CNLD=节点荷载 SDSP=强制位移 BMLD=梁单元荷载 FBLD=楼面荷载类型 FBLA=楼面荷载
PNLD=平面荷载类型 PNLA=平面荷载 FMLD=装饰材料荷载 PRES=压力荷载 STMP=系统温度 NTMP=节点温度 ETMP=单元温度 BTMP=梁截面温度
GTMP=温度梯度 PRST=预应力 PTNS=初拉力 TMLD=时间荷载 CRPC=徐变系数 WIND=风荷载 SEIS=静力地震荷载 INMF=初始荷载数据 IFGS=几何刚度初始荷载
SPFC=反应谱函数 SPLC=反应谱荷载 THFC=时程函数 THNL=节点动力荷载 THGA=地面加速度 THSL=时变静力荷载 THIS=时程荷载 THMS=多支座激振
LDSQ=加载顺序 HHCT=水化热控制数据 ETFC=环境温度函数 CCFC=对流系数函数 HECB=单元对流边界 HSPT=固定温度 HSFC=热源方程 HAHS=热源 HPCE=管冷
HSTG=水化热施工阶段 STAG=施工阶段 ACTL=主控数据 PDEL=P-Delta BUCK=屈曲 EIGV=特征值 MVCD=移动荷载规范 MVCT=移动荷载控制数据
NLCT=非线性控制数据 STCT=施工阶段控制数据 BCCT=各荷载工况的边界条件数据 LCOM-GEN=荷载组合 LCOM-STEEL=荷载组合(钢结构)
LCOM-CONC=荷载组合(混凝土) LCOM-SRC=荷载组合(SRC) LCOM-FDN=荷载组合(基础) POGD=静力弹塑性控制数据 POLC=静力弹塑性荷载工况
PHGT=铰数据类型 PHGE=Pushover铰");
    internal static readonly Dictionary<string,string> Blocks=Pairs(@"
NODE=NODE ELEMENT=ELEM SECTION=SECT MATERIAL=MATL GROUP=GRUP DGN-STEEL=DSTL THICKNESS=THIK FRAME-RLS=FRLS PLATE-RLS=PRLS
CONSTRAINT=CONS NODE-LOCAL=SKEW LOADTOMASS=LTOM SELFWEIGHT=BODF BEAMLOAD=BMLD CONLOAD=CNLD PRESSURE=PRES
EIGEN-CTRL=EIGV SFUNCTION=SPFC SPLDCASE=SPLC STLDCASE=STLD STRUCTYPE=STYP SECT-COLOR=CO_S MATL-COLOR=CO_M THIK-COLOR=CO_T
BNDR-GROUP=BNGR LOAD-GROUP=LDGR STORY=STOR RIGIDLINK=RIGD ELASTICLINK=ELNK PDELTA=PDEL BUCKLING=BUCK DGN-MATL=MATD
NODEMASS=NMAS FLOORLOAD=FBLA FLOORLOADTYPE=FBLD THFUNCTION=THFC THLDCASE=THIS STAGE=STAG");
    internal static bool IsDb(string code){return ModelData.Names.ContainsKey(code)||Array.IndexOf(Codes,code)>=0;}
    internal static string Title(string name)
    {
        string label;
        if(ModelData.Names.TryGetValue(name,out label)||Hints.TryGetValue(name,out label))return label;
        switch(name)
        {
            case Raw:return "MGT 数据段";
            case Counts:return "工程统计";
            case Steel:return "钢设计规范选项";
            case "MDGN":return "设计材料参数";
            case "KFAC":return "有效长度系数";
            case "PSLT":return "压力荷载类型";
            default:return name;
        }
    }

    internal static IEnumerable<string> Plan(ModelScan scan,ModelSnapshot previous,Dictionary<string,int> counts,
        IEnumerable<string> requested,bool review)
    {
        var plan=new HashSet<string>(requested);
        if(previous!=null)
        {
            scan.Rotation=previous.Rotation;
            foreach(var kv in previous.Probes)scan.Probes[kv.Key]=kv.Value;
        }
        if(scan.Full)
        {
            foreach(var kv in Hints)
            {
                int number;
                if(counts.TryGetValue(kv.Value,out number)&&number>0&&IsDb(kv.Key))plan.Add(kv.Key);
            }
            foreach(var section in scan.Blocks)
            {
                string code;
                if(Blocks.TryGetValue(section,out code))plan.Add(code);
                else if(IsDb(section))plan.Add(section);
            }
            plan.Add("MDGN");
            if(previous!=null)
                foreach(var pair in previous.Tables)
                    if(IsDb(pair.Key) && (pair.Value.Rows.Count>0||review))plan.Add(pair.Key);
            // Do not spend an entire core scan on hundreds of unused tables.
            // Rotate through the remaining catalogue; failed/unseen probes are
            // separate from an observed empty table. Only advance on commit.
            if(scan.Sweep)plan.UnionWith(Codes);
            else if(!review)
            {
                int added=0;
                for(int i=0;i<Codes.Length && added<6;i++)
                {
                    var code=Codes[scan.Rotation++ % Codes.Length];
                    if(plan.Add(code))added++;
                }
            }
        }
        return requested.Concat(plan.OrderBy(x=>x)).Where(IsDb).Distinct();
    }
}

internal sealed partial class ModelSnapshot
{
    public int Rotation;
    public readonly Dictionary<string,string> Probes=new Dictionary<string,string>();
    public readonly List<string> Blocks=new List<string>();
    public readonly Dictionary<string,int> ProjectCounts=new Dictionary<string,int>();
    public IEnumerable<string> ReportKeys
    {
        get{return ModelData.Names.Keys.Concat(Tables.Keys).Concat(Issues.Keys).Distinct().Where(n=>n!="PROJECTSTATUS");}
    }
    internal Json Inventory()
    {
        var entries=new Json();
        foreach(string code in CoveragePlan.Codes.Concat(ReportKeys).Distinct())
        {
            TableFrame f;
            string issue,probe;
            bool read=Tables.TryGetValue(code,out f);
            string state=Issues.TryGetValue(code,out issue)?"未核实":read?"有读数":Probes.ContainsKey(code)?"探测无有效表":"未探测";
            entries[code]=new Json{{"title",CoveragePlan.Title(code)},{"state",state},
                {"issue",issue},{"probe",Probes.TryGetValue(code,out probe)?probe:null},
                {"lastValid",read?f.At.ToString("o"):null},{"objects",read?(int?)f.Rows.Count:null}};
        }
        return new Json{{"catalog",CoveragePlan.Codes.Length},{"tables",entries},{"mgtSections",Blocks.ToArray()},
            {"projectCounts",ProjectCounts},{"countOnly",ProjectCounts.Where(k=>k.Value!=0&&!CoveragePlan.Hints.ContainsValue(k.Key)).Select(k=>k.Key).ToArray()},
            {"verifiedCounts",new {core=ModelData.Names.Count, validDb=Tables.Keys.Count(n=>CoveragePlan.IsDb(n)&&!Issues.ContainsKey(n)),
                extendedTried=Probes.Count, mgtSections=Blocks.Count}},
            {"limits","表有读数不表示所有字段都经独立核实。未探测、空消息和失败都不能判定为零。"}};
    }
}
