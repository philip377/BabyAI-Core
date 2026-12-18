# Compile just the product-row reader, with an in-memory MSAA provider.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Definition([string]$signature) {
    $start=$source.IndexOf($signature,[StringComparison]::Ordinal)
    if($start -lt 0){throw "Missing production definition $signature"}
    $end=$source.IndexOf('{',$start)+1;$depth=1
    while($end -lt $source.Length -and $depth) {
        if($source[$end] -eq '{'){$depth++}
        if($source[$end] -eq '}'){$depth--}
        $end++
    }
    if($depth){throw 'Incomplete production definition'}
    $source.Substring($start,$end-$start)
}
$types=@('GingerSelectionEvidence','GingerProductRow','GingerProductBaseline','GingerSelectedProduct','GingerPriceDocument','GingerMenuNode','GingerTabCandidate') |
    ForEach-Object {Definition "public sealed class $_ "}
# Count only references stored on product rows. Do not retain the objects in the
# counter or change the reader, its enumeration, or the pre-dispatch comparisons.
$types=$types -replace 'internal IAccessible Target;', 'internal static int Attached; private IAccessible target; internal IAccessible Target { get {return target;} set {if(value!=null)Attached++;target=value;} }'
$types+=Definition 'public sealed class GingerProductReadStoppedException'
$methods=@('private sealed class ProductReadSession ','private static object[] ExactChildren(','private static GingerSelectedProduct ReadSelectedProductOnce(',
    'private static int CheckAccessibilityResult(','private static int RequireAccessibleState(','private static GingerSelectedProduct ReadProductSnapshot(',
    'private static string CellValue(',
    'private static void Walk(','public static string Normalize(','private static void RequireReadOwner(',
    'public static GingerProductRow[] ReadProductValues(','public static GingerProductRow[] ReadProductValuesWithProgress(',
    'private static GingerProductRow[] ReadProductValuesWithProgress(','public static GingerProductBaseline ReadProductBaseline(',
    'private sealed class ProductReadBinding ','public sealed class BaselineReader ',
    'public sealed class BaselineTabSession ','public static string NormalizeTabLabel(','public static void RequireSelectedTab(',
    'public static GingerProductRow[] ReadProductRows(',
    'public static GingerSelectedProduct SelectNextProduct(','public static GingerProductRow[] SelectNextProductValues(',
    'private static void DispatchProductSelection(',
    'public static GingerProductRow[] ReadProductValuesForRecovery(',
    'public static GingerSelectionEvidence[] InspectProductSelection(',
    'private static GingerProductRow[] ReadProductRowsOnce(','public static GingerProductRow[] ReadProductRowsForRecovery(',
    'public static void RequireSameSelectedProduct(','public static void RequireSameProductRows(',
    'private static GingerProductRow[] ReadStableProductRows(','public static GingerSelectedProduct RestoreProductSelection(',
    'public static GingerProductRow[] RestoreProductSelectionRows(',
    'public static GingerProductRow[] RestoreProductSelectionRowsWithProgress(',
    'public static GingerProductRow[] RestoreProductSelectionValuesWithProgress(',
    'private static GingerProductRow[] RestoreProductSelectionCore(') |
    ForEach-Object {Definition $_}
$code=@'
using System;
using System.Collections.Generic;
using System.Text;
public sealed class IAccessible {
    public int Role,State,CountReads,StateReads,RoleReads;
    public int? RoleDuringState;
    public bool OverrideState;
    public object RawState;
    public string Text="value";
    public object[] Children=new object[0];
    public int? DeclaredWidth;
    public int accChildCount {get {CountReads++;return DeclaredWidth ?? Children.Length;}}
    public string get_accName(object child){return Text;}
    public string get_accValue(int child){Fixture.valuesRead++;return Text;}
    public int get_accRole(int child){RoleReads++;return Role;}
    public object get_accState(int child){StateReads++;if(RoleDuringState.HasValue)Role=RoleDuringState.Value;return OverrideState ? RawState : (object)State;}
    public int get_accRole(object child){return get_accRole((int)child);}
    public object get_accState(object child){return get_accState((int)child);}
    public void accSelect(int flags,int child){Fixture.SelectCell(this,flags,child);}
}
'@ + ($types -join "`n") + @'

public static class Fixture {
    static IAccessible table,header,row,failedMenu;
    static object[] lastRows;
    static int checks,rowFetches,clientReads;
    static string windowFault;
    static int capacityReads,blockAt,documentReads;
    static int foregroundChecks,loseFocusAt,changedDocumentAt;
    public static int valuesRead;
    static ProductReadSession productSession;
    public static bool BudgetExhausted,OtherTable,FocusLost;
    public static int Selects { get {return selects;} }
    public static int Fetches { get {return rowFetches;} }
    public static int CapacitySamples { get {return capacityReads;} }
    static void RequireProductReadCapacity(IntPtr root,uint p){
        capacityReads++;
        productSession.Check(p,123,true,(capacityReads==blockAt || BudgetExhausted ? 1900L : 900L)*1048576);
    }
    static int? forcedHresult,forcedObtained;
    static bool throwRpc;
    static bool growTable;
    static int selects;
    static IAccessible otherRow;
    static string postSelectChange,secondSnapshotChange,preSelectChange;
    static bool expectPause;
    static readonly System.Diagnostics.Stopwatch sinceFirstRead=new System.Diagnostics.Stopwatch();
    static IAccessible Node(int role,params object[] children){return new IAccessible{Role=role,Children=children};}
    static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
    static IntPtr[] Windows(IntPtr root,uint p){return new[]{new IntPtr(OtherTable ? 3 : 2)};}
    static bool IsWindowVisible(IntPtr hwnd){return hwnd.ToInt32()!=99 || TabFault!="hidden-parent";}
    static bool IsChild(IntPtr root,IntPtr hwnd){
        if(root.ToInt32()==1 && hwnd.ToInt32()==99)return true;
        if(root.ToInt32()==1 && hwnd.ToInt32()>=100 && hwnd.ToInt32()<=102)return TabFault!="foreign";
        return root==new IntPtr(1) && (hwnd==new IntPtr(2) || (OtherTable && hwnd==new IntPtr(3))) && windowFault!="detached" &&
            !(windowFault=="during rows" && valuesRead>=15*3) &&
            !(windowFault=="after rows" && documentReads>=2);
    }
    static uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner){
        owner=windowFault=="foreign" || (hwnd.ToInt32()==99 && TabFault=="foreign-parent") ? 6u : 5u;
        return windowFault=="destroyed" ? 0u : 1u;
    }
    static IAccessible Client(IntPtr hwnd){clientReads++;return table;}
    public static string TabFault="";
    private struct Rectangle { public int Left,Top,Right,Bottom; }
    private struct Point { public int X,Y; }
    static IntPtr GetForegroundWindow(){return new IntPtr(FocusLost?0:1);}
    static IntPtr GetParent(IntPtr tab){
        if(tab.ToInt32()==99)return TabFault=="detached-parent" ? IntPtr.Zero : new IntPtr(1);
        if(tab.ToInt32()>=100 && tab.ToInt32()<=102)return new IntPtr(TabFault=="parent"?98:99);
        return IntPtr.Zero;
    }
    static bool GetWindowRect(IntPtr tab,out Rectangle rect){
        int handle=tab.ToInt32();
        if(handle==1 || handle==99){
            bool clipped=handle==1 ? TabFault=="root-clip" : TabFault=="parent-clip";
            rect=new Rectangle{Left=clipped?11:0,Top=0,Right=600,Bottom=100};
            return true;
        }
        if(handle>=110 && handle<=112){
            // One pixel inside tab zero, away from the five usual sample points.
            rect=new Rectangle{Left=27,Top=25,Right=28,Bottom=26};
            return true;
        }
        int x=10+(tab.ToInt32()-100)*152;
        if(TabFault=="moved")x++;
        rect=new Rectangle{Left=x,Top=20,Right=x+150,Bottom=TabFault=="resize"?37:36};
        return TabFault!="unreadable";
    }
    static IntPtr GetTopWindow(IntPtr parent){
        switch(parent.ToInt32()){
            case 0:return new IntPtr(TabFault=="root-overlay"?112:1);
            case 1:return new IntPtr(TabFault=="parent-overlay"?111:99);
            case 99:
                if(TabFault=="lost-z-order")return IntPtr.Zero;
                if(TabFault=="z-cycle")return new IntPtr(103);
                return new IntPtr(TabFault=="tab-overlay"?110:100);
            case 100:if(TabFault=="child-overlay")return new IntPtr(110);break;
        }
        return IntPtr.Zero;
    }
    static IntPtr GetWindow(IntPtr hwnd,uint command){
        Check(command==2,"Unexpected window enumeration");
        switch(hwnd.ToInt32()){
            case 100:return new IntPtr(101);
            case 101:return new IntPtr(102);
            case 103:return new IntPtr(103);
            case 110:return new IntPtr(100);
            case 111:return new IntPtr(99);
            case 112:return new IntPtr(1);
            default:return IntPtr.Zero;
        }
    }
    // Synthetic handles only. A single lease binds every copy and release to the
    // exact tab, and identifies the raw test frame without exposing coordinates.
    public static Action<System.Drawing.Bitmap,int> DrawTab;
    public static int DcRequests,DcGranted,DcReleases,BitCopies,LastTabIndex;
    static IntPtr leasedDc,leasedTab;
    static IntPtr GetDCEx(IntPtr hwnd,IntPtr region,uint flags){
        int index=hwnd.ToInt32()-100;
        DcRequests++;
        Check(index>=0 && index<3 && index==BitCopies%3 && region==IntPtr.Zero && flags==0x1B &&
            leasedDc==IntPtr.Zero,"Unbound DC request");
        if(TabFault=="no-dc")return IntPtr.Zero;
        leasedTab=hwnd;
        leasedDc=new IntPtr(1000+(++DcGranted));
        return leasedDc;
    }
    static void CheckDc(IntPtr dc){Check(dc!=IntPtr.Zero && dc==leasedDc,"Invalid synthetic DC");}
    static IntPtr WindowFromDC(IntPtr dc){
        CheckDc(dc);
        return TabFault=="wrong-dc"?new IntPtr(99):leasedTab;
    }
    static bool GetDCOrgEx(IntPtr dc,out Point origin){
        CheckDc(dc);
        origin=new Point{X=10+152*(leasedTab.ToInt32()-100),Y=TabFault=="wrong-origin"?21:20};
        return TabFault!="missing-origin";
    }
    static int GetClipBox(IntPtr dc,out Rectangle rect){
        CheckDc(dc);
        rect=new Rectangle{Left=TabFault=="offset-clip"?1:0,Top=0,Right=TabFault=="short-clip"?149:150,Bottom=16};
        return TabFault=="complex-clip"?3:2;
    }
    static bool CopyTabBits(System.Drawing.Bitmap image,IntPtr dc){
        CheckDc(dc);
        LastTabIndex=leasedTab.ToInt32()-100;
        BitCopies++;
        Check(BitCopies==DcGranted && image.Width==150 && image.Height==16,"Unexpected bitmap copy");
        if(TabFault=="copy-failed")return false;
        if(TabFault=="copy-threw")throw new InvalidOperationException("Synthetic copy exception");
        if(DrawTab!=null)DrawTab(image,LastTabIndex);
        return true;
    }
    static int ReleaseDC(IntPtr hwnd,IntPtr dc){
        DcReleases++;
        CheckDc(dc);
        Check(hwnd==leasedTab,"Released a different tab");
        leasedTab=leasedDc=IntPtr.Zero;
        return TabFault=="release-failed"?0:1;
    }
    static void RequireInputScale(IntPtr root){if(TabFault=="scale")throw new Exception("Test scale");}
    static void RequireTabSurface(GingerTabCandidate tab,bool inspectEdges){
        if(!inspectEdges || TabFault=="covered")throw new Exception("Test coverage");
    }
    static GingerPriceDocument ReadDocumentIdentityOnce(IntPtr root,uint p){
        return new GingerPriceDocument{Number="1",Supplier=TabFault=="document"?"different":"S"};
    }
    static GingerTabCandidate[] TabCandidates(IntPtr root,uint p){
        var tabs=new GingerTabCandidate[3];
        for(int i=0;i<3;i++)tabs[i]=new GingerTabCandidate{Handle=100+i,Parent=99,X=10+152*i,Y=20,Width=150,Height=16};
        if(TabFault=="moved")tabs[1].Y++;
        if(TabFault=="parent")tabs[2].Parent++;
        if(TabFault=="duplicate")tabs[0].Handle=101;
        if(TabFault=="table-handle")tabs[0].Handle=2;
        if(TabFault=="root-handle")tabs[0].Handle=1;
        if(TabFault=="self-parent")tabs[0].Handle=99;
        if(TabFault=="overlap")tabs[1].X=159;
        if(TabFault=="gap")tabs[2].X+=3;
        if(TabFault=="width")tabs[2].Width+=5;
        if(TabFault=="height")tabs[2].Height+=1;
        if(TabFault=="outside")tabs[2].X=Int32.MaxValue;
        if(TabFault=="missing")Array.Resize(ref tabs,2);
        if(TabFault=="extra")Array.Resize(ref tabs,4);
        return tabs;
    }
    static void RequireWindow(IntPtr root,uint p){}
    static void RequireForeground(IntPtr root,uint p){
        if(++foregroundChecks==loseFocusAt || FocusLost)throw new InvalidOperationException("Synthetic foreground lost");
    }
    static void GetClassNameW(IntPtr hwnd,StringBuilder cls,int capacity){cls.Append("Table");}
    static GingerPriceDocument ReadPriceDocument(IntPtr root,uint p){
        documentReads++;
        if(documentReads==9 && preSelectChange!=null){
            var tail=(IAccessible)table.Children[table.Children.Length-1];
            if(preSelectChange=="last")((IAccessible)tail.Children[2]).Text="different";
            if(preSelectChange=="selection"){((IAccessible)row.Children[0]).State=0x200000;tail.State=2;}
        }
        if(documentReads==3 && secondSnapshotChange!=null){
            var last=(IAccessible)table.Children[table.Children.Length-1];
            if(secondSnapshotChange=="selection"){row.State=0;last.State=2;}
            if(secondSnapshotChange=="linked")((IAccessible)last.Children[2]).Text="changed";
        }
        return new GingerPriceDocument{Number=documentReads==changedDocumentAt?"other":"1",
            Supplier=documentReads>=3 && secondSnapshotChange=="supplier"?"other":"S"};
    }
    static string[] TableHeaders(IAccessible t){return new[]{"A","B","C"};}
    static int Column(string[] headers,params string[] names){
        if(names.Length==1)return 2;
        return names[0].StartsWith("\u0446") ? 1 : 0;
    }
    public static void SelectCell(IAccessible cell,int flags,int child) {
        Check(flags==3 && child==0 && cell==otherRow.Children[0],"Wrong selection input");
        selects++;rowFetches=0;
        ((IAccessible)row.Children[0]).State=0x200000;
        cell.State=0x200002;
    }
    // Inspect only the most recent two provider destinations. The synthetic
    // table owns its nodes throughout. These are counts of filled array slots,
    // not live COM objects, managed heap size or memory usage in Ginger.
    sealed class Buffers {
        object[] rows,cells;
        public int Pass,Index,PeakRows,PeakCells,PeakTogether,CellBuffers,BeforeNext;
        public string Fault;
        public readonly int FailPass;
        public Buffers(int failPass){FailPass=failPass;}
        static int Used(object[] a){
            int n=0;
            if(a!=null)foreach(object value in a)if(value!=null)n++;
            return n;
        }
        public int Rows {get{return Used(rows);}}
        public int Cells {get{return Used(cells);}}
        public void Before(IAccessible parent,object[] destination){
            if(parent==table){
                Pass++;Index=0;
                BeforeNext=Math.Max(BeforeNext,Rows+Cells);
                Check(rows!=destination,"Shared table destination across snapshots");
                rows=destination;
            }else{
                BeforeNext=Math.Max(BeforeNext,Cells);
                if(cells!=destination)CellBuffers++;
                cells=destination;
                if(parent!=header)Index++;
            }
            Check(Used(destination)==0,"Dirty destination passed to the provider");
        }
        public bool Filled(IAccessible parent){
            // The previous cell destination is kept only for the identity
            // comparison at a pass boundary. Exclude it from the new peak.
            int r=Rows,c=parent==table?0:Cells;
            PeakRows=Math.Max(PeakRows,r);PeakCells=Math.Max(PeakCells,c);
            PeakTogether=Math.Max(PeakTogether,r+c);
            return Pass==FailPass && Index==325;
        }
    }
    static Buffers trace;
    public static void CheckScrollBars(){
        SetUpWideTable();
        object[] slots=new object[503];
        Array.Copy(table.Children,0,slots,1,501);
        slots[0]=Node(3);slots[502]=Node(3);table.Children=slots;
        var b=trace=new Buffers(0);
        try{
            var snapshot=ReadProductBaseline(new IntPtr(1),5,"1","S",500,s=>new object[]{true});
            Check(snapshot.Rows.Length==500 && b.Pass==2 && valuesRead==3000 && b.PeakRows==503 && b.PeakTogether==504,
                "Unexpected size or count with both scroll bars");
            Check(b.CellBuffers==2 && b.Rows==0 && b.Cells==0 && b.BeforeNext==0 && selects==0 &&
                slots[1]==header && slots[2]==row && slots[502]!=null,"Table buffer escaped or changed a provider node");
        }finally{trace=null;}
    }
    public static void CheckInterruptedBuffers(){
        foreach(string fault in new[]{"table","header","cell","throw","state","checkpoint","missing"}){
            SetUpWideTable();
            var b=trace=new Buffers(0){Fault=fault};
            try{
                if(fault=="state"){
                    var cell=(IAccessible)((IAccessible)table.Children[325]).Children[1];
                    cell.OverrideState=true;cell.RawState=null;
                }
                // Refuse the next group immediately after the first 15 items.
                if(fault=="checkpoint")blockAt=4;
                string error=fault=="table" ? "Product rows changed" : fault=="throw" ? "0x80010100" :
                    fault=="state" ? "state unavailable" : fault=="checkpoint" ? "budget exhausted" : "Product row width changed";
                Action read=delegate{ReadProductBaseline(new IntPtr(1),5,"1","S",500,s=>new object[]{true});};
                if(fault=="missing"){
                    try{read();throw new Exception("Stale value survived the preceding row");}
                    catch(InvalidOperationException ex){Check(ex.Message=="Unreadable product cell","Wrong missing cell failure");}
                }else MustStop(read,error);
                int done=fault=="state" ? 324 : fault=="checkpoint" ? 15 :
                    (fault=="table" || fault=="header" ? 500 : 824);
                Check(valuesRead==done*3 && b.Pass==(done<500?1:2) && selects==0 && GingerProductRow.Attached==0,
                    "Invalid listing retried or consumed a value after "+fault);
                Check(b.Rows==0 && b.Cells==0 && b.BeforeNext==0,"References survived "+fault);
            }finally{trace=null;}
        }
    }
    public static string Measure(int count,int failPass){
        SetUpWideTable();
        Array.Resize(ref table.Children,count+1);
        var b=trace=new Buffers(failPass);
        try{
            Func<GingerProductBaseline> read=()=>ReadProductBaseline(new IntPtr(1),5,"1","S",count,s=>new object[]{true});
            if(failPass==0){
                Check(read().Rows.Length==count && b.Pass==2 && valuesRead==count*6,"Missing snapshot pair");
            }else{
                MustStop(delegate{read();},"0x80010100");
                Check(b.Pass==failPass && b.Index==325 && valuesRead==((failPass-1)*count+324)*3,
                    "Repeated read or continued after an interrupted row");
            }
            Check(selects==0 && GingerProductRow.Attached==0 && table.Children[count]!=null &&
                ((IAccessible)table.Children[count]).Children[2]!=null,"Provider tree or selection changed");
            Check(b.PeakRows==count+1 && b.PeakCells==3 && b.PeakTogether==count+3,
                "Unexpected number of occupied array slots");
            Check(b.CellBuffers==b.Pass && b.BeforeNext==0 && b.Rows==0 && b.Cells==0,
                "Expected one clean cell buffer per pass and empty destinations on exit");
            return "rows="+count+" interruptedPass="+failPass+" peakRows="+b.PeakRows+
                " peakCells="+b.PeakCells+" peakTogether="+b.PeakTogether+" cellBuffers="+b.CellBuffers+
                " beforeNext="+b.BeforeNext+" exitRows="+b.Rows+" exitCells="+b.Cells;
        }finally{trace=null;}
    }
    static int AccessibleChildren(IAccessible parent,int start,int requested,object[] result,out int obtained){
        if(throwRpc)throw new System.Runtime.InteropServices.COMException("synthetic",unchecked((int)0x80010100));
        if(parent==failedMenu){obtained=0;return unchecked((int)0x80010100);}
        if(parent==table)lastRows=result;
        bool target=parent==row;
        if(target){
            rowFetches++;
            Check(start==0 && requested==4 && result.Length==4,"Missing extra slot");
            if(selects==1 && rowFetches==1)sinceFirstRead.Restart();
            if(selects==1 && rowFetches==2){
                if(expectPause)Check(sinceFirstRead.ElapsedMilliseconds>=550,"No settling pause between complete reads");
                if(postSelectChange=="content")((IAccessible)row.Children[1]).Text="changed";
                if(postSelectChange=="last"){
                    var tail=(IAccessible)table.Children[table.Children.Length-1];
                    ((IAccessible)tail.Children[2]).Text="changed";
                }
                if(postSelectChange=="selection"){
                    ((IAccessible)row.Children[0]).State=0x200002;
                    ((IAccessible)otherRow.Children[0]).State=0x200000;
                }
            }
            if(growTable)table.DeclaredWidth=table.Children.Length+1;
        }
        obtained=Math.Min(requested,parent.Children.Length);
        if(trace!=null)trace.Before(parent,result);
        // A dishonest provider reports a full row while leaving a slot untouched.
        bool shortWrite=trace!=null && trace.Fault=="missing" && trace.Pass==2 && trace.Index==325;
        Array.Copy(parent.Children,result,shortWrite?obtained-1:obtained);
        if(trace!=null){
            if(trace.Filled(parent))return unchecked((int)0x80010100);
            if(trace.Pass==2){
                if((trace.Fault=="table" && parent==table) ||
                   (trace.Fault=="header" && parent==header) ||
                   (trace.Fault=="cell" && trace.Index==325))result[requested-1]=0;
                if(trace.Fault=="throw" && trace.Index==325)
                    throw new System.Runtime.InteropServices.COMException("fixture",unchecked((int)0x80010100));
            }
        }
        if(target && forcedObtained.HasValue)obtained=forcedObtained.Value;
        return target && forcedHresult.HasValue ? forcedHresult.Value : obtained==requested ? 0 : 1;
    }
    static void Reset(){
        GingerProductRow.Attached=0;preSelectChange=null;
        foregroundChecks=loseFocusAt=changedDocumentAt=0;
        productSession=new ProductReadSession();BudgetExhausted=OtherTable=FocusLost=false;TabFault="";
        DcRequests=DcGranted=DcReleases=BitCopies=0;LastTabIndex=-1;
        leasedTab=leasedDc=IntPtr.Zero;DrawTab=null;
        capacityReads=blockAt=documentReads=valuesRead=0;
        failedMenu=null;lastRows=null;windowFault="";clientReads=0;
        header=Node(28,Node(25),Node(25),Node(25));
        for(int i=0;i<3;i++)((IAccessible)header.Children[i]).Text=((char)('A'+i)).ToString();
        row=Node(28,Node(29),Node(29),Node(29));
        table=Node(24,header,row);
        rowFetches=0;forcedHresult=forcedObtained=null;growTable=throwRpc=false;
        selects=0;postSelectChange="";secondSnapshotChange=null;expectPause=false;
    }
    static void Read(){ReadSelectedProductOnce(new IntPtr(1),5);}
    static void Reject(string reason){
        try{Read();}
        catch(InvalidOperationException failure){Check(failure.Message.Contains(reason),"Wrong rejection: "+failure.Message);return;}
        throw new Exception("Missing rejection: "+reason);
    }
    public static void SetUpSelection(bool targetAlreadySelected){
        Reset();
        otherRow=Node(28,Node(29),Node(29),Node(29));
        table.Children=new object[]{header,row,otherRow};
        ((IAccessible)row.Children[0]).State=targetAlreadySelected?0x200000:0x200002;
        ((IAccessible)otherRow.Children[0]).State=targetAlreadySelected?0x200002:0x200000;
    }
    static GingerProductRow[] SelectionFixture(bool targetAlreadySelected){
        SetUpSelection(targetAlreadySelected);
        return ReadProductRowsForRecovery(new IntPtr(1),5);
    }
    public static void SetUpWideTable(){
        SetUpSelection(false);
        Array.Resize(ref table.Children,501);
        for(int i=3;i<=500;i++)table.Children[i]=Node(28,Node(29),Node(29),Node(29));
        for(int i=1;i<=500;i++){
            var cells=((IAccessible)table.Children[i]).Children;
            ((IAccessible)cells[0]).Text="item-"+i;
            ((IAccessible)cells[1]).Text="price-"+i;
            ((IAccessible)cells[2]).Text="link-"+i;
        }
    }
    public static void SetPacketRow(){
        var cells=((IAccessible)table.Children[2]).Children;
        ((IAccessible)cells[0]).Text="\u0422\u0435\u0441\u0442 \u2116 2 \u2014 \u0451 \ud83c\udf38";
    }
    static void CheckBaseline(){
        var root=new IntPtr(1);
        SetUpWideTable();
        var previous=ReadProductRows(root,5);
        Check(GingerProductRow.Attached==500 && Array.TrueForAll(previous,r=>r.Target!=null),
            "Reference path did not retain the expected targets");
        SetUpWideTable();
        var stages=new List<string>();
        var baseline=ReadProductBaseline(root,5,"1","S",500,delegate(string stage){stages.Add(stage);return new object[]{true};});
        RequireSameProductRows(previous,baseline.Rows,true);
        Check(GingerProductRow.Attached==0 && Array.TrueForAll(baseline.Rows,r=>r.Target==null) &&
            baseline.Source==baseline.Rows[0].Observation && !baseline.Source.CanMatch &&
            !baseline.CanWrite && !baseline.CanMatch,"Baseline retained live cells or granted input");
        Check(documentReads==4 && rowFetches==2 && valuesRead==3000 && selects==0 && foregroundChecks==3 &&
            stages[0]=="product_1_document" && stages[stages.Count-1]=="baseline_check",
            "Incomplete or repeated baseline");
        SetUpSelection(false);
        table.Children=new object[]{Node(3),header,row,otherRow,Node(3)};
        Check(ReadProductBaseline(root,5,"1","S",2,stage=>new object[]{true}).Rows.Length==2 && valuesRead==12,
            "Scroll bars counted as products");
        foreach(string mutation in new[]{"missing","number","supplier","count","limit","no-guard","wrong-count","short","short-scroll",
            "selection","duplicate","none","linked","second-supplier","first-before","first-after","second-before",
            "second-after","initial-focus","mid-focus","final-focus","foreign","rpc","memory","last-owner","last-memory",
            "stop-before","stop-midway","stop-after","stop-final"}){
            SetUpSelection(false);stages.Clear();
            string number="1",supplier="S",failure="";
            int total=2;
            if(mutation=="missing"){number="";failure="Missing Ginger baseline context";}
            if(mutation=="limit" || mutation=="count"){
                total=mutation=="limit"?501:0;failure="Missing Ginger baseline context";
            }
            if(mutation=="number"){number="2";failure="baseline document changed";}
            if(mutation=="supplier"){supplier="s";failure="baseline document changed";}
            if(mutation=="wrong-count"){total=1;failure="Product rows changed";}
            if(mutation=="short" || mutation=="short-scroll"){
                total=3;failure="Product rows changed";
                if(mutation=="short-scroll")table.Children=new object[]{header,row,otherRow,Node(3)};
            }
            if(mutation=="selection"){
                ((IAccessible)row.Children[0]).State=0;row.State=2;secondSnapshotChange="selection";
                failure="Product selection changed";
            }
            if(mutation=="duplicate"){otherRow.State=2;failure="Multiple selected products";}
            if(mutation=="none"){((IAccessible)row.Children[0]).State=0;failure="Exactly one selected product";}
            if(mutation=="linked"){secondSnapshotChange="linked";failure="Selected product changed";}
            if(mutation=="second-supplier"){secondSnapshotChange="supplier";failure="baseline document changed";}
            changedDocumentAt=Array.IndexOf(new[]{"first-before","first-after","second-before","second-after"},mutation)+1;
            if(changedDocumentAt>0)failure=changedDocumentAt%2==1?"baseline document changed":"document changed during read";
            loseFocusAt=Array.IndexOf(new[]{"initial-focus","mid-focus","final-focus"},mutation)+1;
            if(loseFocusAt>0)failure="foreground lost";
            if(mutation=="foreign" || mutation=="last-owner")failure="process changed";
            if(mutation=="foreign")windowFault="foreign";
            if(mutation=="rpc"){forcedHresult=unchecked((int)0x80010100);failure="0x80010100";}
            if(mutation=="memory" || mutation=="last-memory"){blockAt=mutation=="memory"?1:9;failure="budget exhausted";}
            if(mutation.StartsWith("stop-"))failure="baseline session stopped";
            Func<string,object[]> current=delegate(string stage){
                stages.Add(stage);
                if(mutation=="last-owner" && stage=="baseline_check")windowFault="foreign";
                bool stop=mutation=="stop-before" && stage=="product_1_document" ||
                    mutation=="stop-midway" && stage=="product_2_cells" ||
                    mutation=="stop-after" && stage=="product_done" || mutation=="stop-final" && stage=="baseline_check";
                return new object[]{!stop};
            };
            if(mutation=="no-guard"){current=null;failure="Missing Ginger baseline context";}
            GingerProductBaseline result=null;
            try{
                result=ReadProductBaseline(root,5,number,supplier,total,current);
                throw new Exception("Invalid baseline accepted: "+mutation);
            }catch(InvalidOperationException ex){
                Check(failure!="" && ex.Message.Contains(failure),"Unexpected baseline rejection: "+mutation+" / "+ex.Message);
            }
            Check(result==null && selects==0 && rowFetches<=2 && documentReads<=4 && GingerProductRow.Attached==0,
                "Partial result, input or retry: "+mutation);
            if(changedDocumentAt>0)Check(documentReads==changedDocumentAt && valuesRead==6*(changedDocumentAt/2),
                "Read data from a different document");
            if(mutation=="supplier" || mutation=="number" || mutation=="memory" || mutation=="stop-before" ||
               mutation=="foreign" || mutation=="initial-focus" || failure=="Missing Ginger baseline context")
                Check(valuesRead==0 && rowFetches==0,"Invalid context reached the row reader");
            if(mutation=="second-supplier" || mutation=="stop-midway" || mutation=="mid-focus")
                Check(rowFetches==1 && valuesRead==6,"Second snapshot continued after context loss");
            if(mutation=="wrong-count" || mutation=="short" || mutation=="short-scroll")
                Check(documentReads==1 && valuesRead==(mutation=="wrong-count"?3:mutation=="short"?0:6) &&
                    !stages.Contains("product_2_document") && !stages.Contains("product_done"),
                    "Wrong row count reached another snapshot or completion");
        }
    }
    static void CheckReadProgress(){
        var root=new IntPtr(1);
        var stages=new List<string>();
        SetUpWideTable();
        var rows=ReadProductValuesWithProgress(root,5,stages.Add);
        Check(rows.Length==500 && documentReads==4 && valuesRead==3000 && rowFetches==2 &&
            GingerProductRow.Attached==0 && selects==0,"Progress changed the full detached read");
        var expected=new List<string>();
        foreach(string prefix in new[]{"product_1_","product_2_"}){
            expected.Add(prefix+"document");expected.Add(prefix+"table");expected.Add(prefix+"rows");
            for(int i=0;i<501;i+=16)expected.Add(prefix+"cells");
            expected.Add(prefix+"recheck");
        }
        expected.Add("product_compare");expected.Add("product_done");
        Check(String.Join(",",stages)==String.Join(",",expected),"Unexpected stage order, count or data");

        SetUpSelection(false);stages.Clear();throwRpc=true;
        MustStop(delegate{ReadProductValuesWithProgress(root,5,stages.Add);},"0x80010100");
        Check(stages[stages.Count-1]=="product_1_rows" && rowFetches==0 && documentReads==1,
            "Row enumeration failed outside its stage or was retried");
        SetUpSelection(false);stages.Clear();
        MustStop(delegate{ReadProductValuesWithProgress(root,5,delegate(string stage){
            stages.Add(stage);
            if(stage=="product_2_cells")forcedHresult=unchecked((int)0x80010100);
        });},"0x80010100");
        Check(stages[stages.Count-1]=="product_2_cells" && rowFetches==2 && valuesRead==6 && selects==0,
            "Second snapshot cell failure completed, advanced or retried");
        SetUpWideTable();stages.Clear();windowFault="during rows";
        MustStop(delegate{ReadProductValuesWithProgress(root,5,stages.Add);},"process changed");
        Check(valuesRead==45 && documentReads==1 && selects==0 && stages[stages.Count-1]=="product_1_cells",
            "Ownership change during read reached the next group");
        SetUpSelection(false);stages.Clear();secondSnapshotChange="linked";
        try{ReadProductValuesWithProgress(root,5,stages.Add);throw new Exception("Stale pair accepted");}
        catch(InvalidOperationException failure){
            Check(failure.Message.Contains("Selected product changed") && stages[stages.Count-1]=="product_compare" &&
                documentReads==4 && selects==0,"Conflicting snapshots reported completion or retried");
        }
    }
    static void CheckTableCount(){
        var root=new IntPtr(1);
        foreach(int width in new[]{2,4,503}){
            SetUpSelection(false);
            table.DeclaredWidth=width; // Three actual children, including the header.
            MustStop(delegate{ReadProductValues(root,5);},"Product rows changed");
            Check(lastRows.Length==width+1 && rowFetches==0 && valuesRead==0 &&
                documentReads==1 && selects==0,"Table changed but a partial snapshot was consumed");
        }
        SetUpSelection(false);growTable=true;
        MustStop(delegate{ReadProductValues(root,5);},"Product rows changed");
        Check(rowFetches==1 && valuesRead==6 && documentReads==1 && selects==0,
            "Final row count check was skipped or input replayed");
    }
    static void CheckSingleTarget(){
        var root=new IntPtr(1);
        foreach(int position in new[]{1,250,500}){
            SetUpWideTable();
            var rows=ReadProductRowsOnce(root,5,false,true,position);
            Check(rows.Length==500 && rows[0].Selected && valuesRead==1500 && documentReads==2,
                "Target filter skipped product data or selection");
            Check(GingerProductRow.Attached==1 && rows[position-1].Target==((IAccessible)table.Children[position]).Children[0] &&
                Array.FindAll(rows,r=>r.Target!=null).Length==1,"Incorrect one-based target");
            int states=0;
            for(int i=1;i<=500;i++)foreach(IAccessible cell in ((IAccessible)table.Children[i]).Children)states+=cell.StateReads;
            Check(states==1500 && selects==0,"Target filter skipped state checks or sent input");
        }
        SetUpWideTable();
        var viewport=ReadProductRowsForRecovery(root,5);
        Check(GingerProductRow.Attached==500 && Array.TrueForAll(viewport,r=>r.Target!=null),
            "Recovery viewport lost a diagnostic target");
        var source=ReadProductRows(root,5);
        Check(GingerProductRow.Attached==1000 && Array.TrueForAll(source,r=>r.Target!=null),
            "Geometry snapshot lost a target");
        var detached=ReadProductValues(root,5);
        Check(GingerProductRow.Attached==1000 && Array.TrueForAll(detached,r=>r.Target==null),
            "Detached snapshot retained a cell");
        RequireSameProductRows(source,detached,true);
    }
    static void CheckJournalReceipts(){
        var root=new IntPtr(1);
        foreach(bool recover in new[]{false,true}){
            foreach(string mutation in new[]{"","last","selection"}){
                SetUpWideTable();
                if(recover)((IAccessible)row.Children[0]).State=0x200000;
                var before=recover ? ReadProductValuesForRecovery(root,5) : ReadProductValues(root,5);
                Check(before.Length==500 && Array.TrueForAll(before,r=>r.Target==null),"Live pre-input target in journal");
                expectPause=true;postSelectChange=mutation;
                try {
                    var after=recover ? RestoreProductSelectionValuesWithProgress(root,5,before,2,true,null) :
                        SelectNextProductValues(root,5,before,true);
                    Check(mutation=="","Changed post-input receipt accepted");
                    RequireSameProductRows(before,after,false);
                    Check(after.Length==500 && after[1].Selected && Array.FindAll(after,r=>r.Selected).Length==1 &&
                        Array.TrueForAll(after,r=>r.Target==null),"Incomplete or live post-input receipt");
                } catch(InvalidOperationException failure) {
                    string expected=mutation=="last"?"Selected product changed":"Product selection changed";
                    Check(mutation!="" && failure.Message.Contains(expected),"Wrong receipt failure: "+failure.Message);
                }
                // Two initial observations, two independent prechecks, one fresh target, two settled observations.
                Check(documentReads==7*2 && valuesRead==7*500*3 && selects==1 && rowFetches==2,
                    "Missing or redundant snapshots, dispatch or verification");
                Check(GingerProductRow.Attached==1,"Expected one live cell per journal operation, got "+GingerProductRow.Attached);
            }
            foreach(string mutation in new[]{"last","selection"}){
                SetUpWideTable();
                var before=recover ? ReadProductValuesForRecovery(root,5) : ReadProductValues(root,5);
                preSelectChange=mutation;
                try {
                    if(recover)RestoreProductSelectionValuesWithProgress(root,5,before,2,true,null);
                    else SelectNextProductValues(root,5,before,true);
                    throw new Exception("Stale target selected");
                } catch(InvalidOperationException failure) {
                    string expected=mutation=="last"?"Selected product changed":"Product selection changed";
                    Check(failure.Message.Contains(expected) && documentReads==10 && valuesRead==5*500*3 &&
                        selects==0,"A different row changed during the final full recheck");
                }
            }
            SetUpSelection(false);
            var original=ReadProductValues(root,5);
            try{
                if(recover)RestoreProductSelectionValuesWithProgress(root,5,original,2,false,null);
                else SelectNextProductValues(root,5,original,false);
                throw new Exception("Unconfirmed journal step");
            }catch(InvalidOperationException failure){
                Check(failure.Message.Contains("confirmation required") && selects==0 && documentReads==4,
                    "Unconfirmed journal step touched the driver");
            }
        }
        SetUpSelection(true);
        var end=ReadProductValues(root,5);
        Check(SelectNextProductValues(root,5,end,true)==null && selects==0,"Last row produced a receipt");
    }
    static void CheckSelection(){
        var root=new IntPtr(1);
        SelectionFixture(false);
        var detached=ReadProductValues(root,5);
        Check(Array.TrueForAll(detached,r=>r.Target==null),"Comparison snapshot retained a cell");
        var next=SelectNextProduct(root,5,detached,true);
        Check(next.ObservedRowPosition==2 && selects==1 && rowFetches==2,"Fresh target or readback lost");
        var end=ReadProductValues(root,5);
        Check(SelectNextProduct(root,5,end,true)==null && selects==1,"Navigation wrapped or repeated");
        SelectionFixture(false);
        var stale=ReadProductValues(root,5);
        ((IAccessible)otherRow.Children[1]).Text="changed";
        try {SelectNextProduct(root,5,stale,true);throw new Exception("Stale values accepted");}
        catch(InvalidOperationException failure) {
            Check(failure.Message.Contains("Selected product changed") && selects==0,"Stale snapshot dispatched input");
        }
        foreach(bool alreadySelected in new[]{false,true}){
            var before=SelectionFixture(alreadySelected);
            expectPause=true;
            var stages=new List<string>();
            var after=RestoreProductSelectionRowsWithProgress(root,5,before,2,true,true,delegate(string stage){
                stages.Add(stage);
                Check(selects==(stage=="select_verify_table"?1:0),"Unexpected input count at "+stage);
            });
            Check(string.Join(",",stages.ToArray())=="select_recheck_table,select_read_target,select_dispatching,select_verify_table","Incorrect select progress");
            Check(after.Length==2 && !after[0].Selected && after[1].Selected && after[1].Target!=null,"Incomplete selection receipt");
            Check(selects==1 && rowFetches==2,"Selection/input or full table read repeated");
            before=SelectionFixture(alreadySelected);
            expectPause=true;stages.Clear();
            var observed=RestoreProductSelectionValuesWithProgress(root,5,before,2,true,stages.Add);
            RequireSameProductRows(after,observed,true);
            Check(Array.TrueForAll(observed,r=>r.Target==null) && selects==1 && rowFetches==2,"Desktop kept live targets or lost verification");
            Check(string.Join(",",stages.ToArray())=="select_recheck_table,select_read_target,select_dispatching,select_verify_table","Lost desktop progress");
        }
        foreach(string mutation in new[]{"selection","content"}){
            var before=SelectionFixture(false);
            expectPause=true;postSelectChange=mutation;
            try{RestoreProductSelectionRows(root,5,before,2,true,true);throw new Exception("Changed table accepted");}
            catch(InvalidOperationException failure){
                string expected=mutation=="selection"?"Product selection changed":"Selected product changed";
                Check(failure.Message.Contains(expected),"Wrong settled rejection: "+failure.Message);
                Check(selects==1 && rowFetches==2,"Selection retried after change");
            }
        }
        var original=SelectionFixture(false);
        try{RestoreProductSelectionRows(root,5,original,2,false,true);throw new Exception("Unconfirmed select");}
        catch(InvalidOperationException){Check(selects==0,"Unconfirmed navigation sent input");}
        var receipt=RestoreProductSelection(root,5,original,2,true);
        Check(receipt.ObservedRowPosition==2 && selects==1 && rowFetches==2,"Recovery receipt contract changed");
    }
    static void MustStop(Action read,string reason) {
        try {read();}
        catch(GingerProductReadStoppedException ex){
            Check(ex.Message.Contains(reason),"Wrong capacity refusal");
            Check(ex.HResult==(reason=="0x80010100" ? unchecked((int)0x80010100) : new InvalidOperationException().HResult),
                "Unexpected typed read failure");
            return;
        }
        throw new Exception("Missing read stop: "+reason);
    }
    static void CheckTableOwnership(){
        var root=new IntPtr(1);
        foreach(string fault in new[]{"foreign","detached","destroyed"}){
            Reset();row.State=2;windowFault=fault;
            MustStop(delegate{ReadProductValues(root,5);},"process changed");
            Check(clientReads==0 && valuesRead==0 && selects==0,"Foreign window reached MSAA");
        }
        Reset();row.State=2;windowFault="during rows";
        var many=new object[35];many[0]=header;many[1]=row;
        for(int i=2;i<many.Length;i++)many[i]=Node(28,Node(29),Node(29),Node(29));
        table.Children=many;
        MustStop(delegate{ReadProductValues(root,5);},"process changed");
        Check(valuesRead==15*3 && documentReads==1 && selects==0,"Detached grid reached next batch");
        Reset();row.State=2;windowFault="after rows";
        MustStop(delegate{ReadProductValues(root,5);},"process changed");
        Check(documentReads==2 && valuesRead==3 && selects==0,"Detached grid returned a snapshot");
        foreach(string fault in new[]{"foreign","detached","pressure"}){
            var before=SelectionFixture(false);
            MustStop(delegate{
                RestoreProductSelectionValuesWithProgress(root,5,before,2,true,delegate(string stage){
                    if(stage!="select_dispatching")return;
                    windowFault=fault;
                    if(fault=="pressure")blockAt=capacityReads+1;
                });
            },fault=="pressure"?"budget exhausted":"process changed");
            Check(selects==0,"Window or memory changed after checkpoint but input was dispatched");
        }
    }
    static void CheckDataCellRoles(){
        var root=new IntPtr(1);
        Reset();row.State=2;
        var many=new object[501];many[0]=header;many[1]=row;
        for(int i=2;i<many.Length;i++)many[i]=Node(28,Node(29),Node(29),Node(29));
        table.Children=many;
        var snapshot=ReadProductValues(root,5);
        int roles=0,states=0;
        for(int i=1;i<many.Length;i++)foreach(IAccessible cell in ((IAccessible)many[i]).Children){
            roles+=cell.RoleReads;states+=cell.StateReads;
        }
        Check(snapshot.Length==500 && roles==3000 && states==3000 && valuesRead==3000,
            "500 rows x 2 snapshots: role reads="+roles+", states="+states+", values="+valuesRead);
        foreach(int column in new[]{0,1,2}){
            Reset();row.State=2;
            ((IAccessible)row.Children[column]).RoleDuringState=25;
            Reject("Expected a data cell");
            Check(valuesRead==column && selects==0,"Used a stale cell role during the read");
        }
        Reset();row.State=2;table.Children=new object[]{header,row,header};
        Reject("Expected a data cell");
        Check(valuesRead==3 && selects==0,"Duplicate header reached the value reader");
        Reset();row.State=2;((IAccessible)row.Children[0]).Role=25;
        try{InspectProductSelection(root,5);throw new Exception("Evidence accepted a header");}
        catch(InvalidOperationException){Check(valuesRead==0 && selects==0,"Evidence touched cell values");}
    }
    static void CheckUnknownSelection(){
        var root=new IntPtr(1);
        foreach(object invalid in new object[]{null,false,"0",new object(),-1,uint.MaxValue}){
            foreach(bool cell in new[]{false,true}){
                var before=SelectionFixture(false);
                var node=cell ? (IAccessible)otherRow.Children[2] : otherRow;
                node.OverrideState=true;node.RawState=invalid;
                int reads=node.StateReads;
                MustStop(delegate{ReadProductValues(root,5);},"state unavailable");
                MustStop(delegate{ReadProductRowsForRecovery(root,5);},"state unavailable");
                MustStop(delegate{InspectProductSelection(root,5);},"state unavailable");
                MustStop(delegate{SelectNextProduct(root,5,before,true);},"state unavailable");
                Check(node.StateReads==reads+4 && selects==0,"Unknown selection retried or dispatched input");
            }
        }
        foreach(string mutation in new[]{"swap","missing","different-role"}){
            Reset();row.State=2;
            if(mutation=="swap")Array.Reverse(header.Children,1,2);
            if(mutation=="missing")header.Children[1]=null;
            if(mutation=="different-role")((IAccessible)header.Children[2]).Role=29;
            MustStop(delegate{ReadProductValues(root,5);},"columns changed");
            Check(rowFetches==0 && valuesRead==0 && selects==0,"Unverified layout reached data rows");
        }
    }
    static void CheckCapacity(){
        var root=new IntPtr(1);
        const long limit=1792L*1048576;
        var policy=new ProductReadSession();
        policy.Check(5,123,true,limit-1);
        MustStop(delegate{policy.Check(5,123,true,limit);},"budget exhausted");
        MustStop(delegate{policy.Check(5,123,true,0);},"metrics unavailable");
        MustStop(delegate{policy.Check(5,123,true,-1);},"metrics unavailable");
        MustStop(delegate{policy.Check(5,0,true,1);},"metrics unavailable");
        MustStop(delegate{policy.Check(5,124,true,1);},"process changed");
        MustStop(delegate{policy.Check(6,123,true,1);},"process changed");
        new ProductReadSession().Check(5,123,false,16L*1024*1048576);
        Reset();blockAt=1;
        MustStop(delegate{ReadStableProductRows(root,5,false);},"budget exhausted");
        Check(documentReads==0 && rowFetches==0 && selects==0,"MSAA or input before preflight");
        Reset();failedMenu=Node(12,1);
        MustStop(delegate{Walk(failedMenu,0,"",0,new List<GingerMenuNode>());},"0x80010100");
        Reset();row.State=2;forcedHresult=unchecked((int)0x80010100);
        MustStop(delegate{ReadStableProductRows(root,5,false);},"0x80010100");
        Check(rowFetches==1 && documentReads==1 && selects==0,"Returned RPC failure retried");
        Reset();throwRpc=true;
        MustStop(delegate{ReadProductRowsForRecovery(root,5);},"0x80010100");
        Check(rowFetches==0 && documentReads==1 && selects==0,"Thrown RPC failure retried");
        Reset();row.State=2;blockAt=5;
        MustStop(delegate{ReadProductRowsForRecovery(root,5);},"budget exhausted");
        Check(documentReads==2 && rowFetches==1 && selects==0,"Second snapshot bypassed its own gate");
        Reset();row.State=2;blockAt=4;
        MustStop(delegate{ReadStableProductRows(root,5,false);},"budget exhausted");
        Check(rowFetches==1 && selects==0,"End-of-read stop returned a usable snapshot");
        Reset();row.State=2;
        var values=ReadProductRowsOnce(root,5,false,false);
        Check(values[0].Target==null && values[0].Selected && valuesRead==3,"Comparison retained a proxy or reread selected text");
        var evidence=InspectProductSelection(root,5);
        Check(evidence[0].CellStates.Length==3 && evidence[0].RowState==2 && valuesRead==3,"Evidence lost state or read product values");
        Reset();row.State=2;
        var many=new object[501];many[0]=header;many[1]=row;
        for(int i=2;i<many.Length;i++)many[i]=Node(28,Node(29),Node(29),Node(29));
        table.Children=many;blockAt=4;
        MustStop(delegate{ReadStableProductRows(root,5,false);},"budget exhausted");
        Check(valuesRead==15*3 && documentReads==1 && selects==0,"Read beyond the first batch after pressure");
        Reset();table.Children=many;
        var stable=ReadProductRows(root,5);
        Check(stable.Length==500 && stable[0].Selected && stable[499].Target==((IAccessible)many[500]).Children[0],
            "Final product snapshot missing selection or target");
        Check(documentReads==4 && valuesRead==500*3*2 && capacityReads==70,"Two complete bounded snapshots required");
        var detached=ReadProductValues(root,5);
        RequireSameProductRows(stable,detached,true);
        Check(detached.Length==500 && Array.TrueForAll(detached,r=>r.Target==null),"Live cells in comparison result");
        Check(Array.TrueForAll(lastRows,r=>r==null) && table.Children[500]!=null,"Processed row references retained or provider changed");
        Check(documentReads==8 && valuesRead==500*3*4 && capacityReads==140,"Detached read skipped a snapshot or a guard");
        foreach(string mutation in new[]{"supplier","linked","selection"}){
            Reset();row.State=2;secondSnapshotChange=mutation;
            table.Children=new object[]{header,row,Node(28,Node(29),Node(29),Node(29))};
            try{ReadProductValues(root,5);throw new Exception("Conflicting detached snapshot accepted");}
            catch(InvalidOperationException failure){
                string reason=mutation=="selection"?"Product selection changed":"Selected product changed";
                Check(failure.Message.Contains(reason) && documentReads==4 && selects==0,"Detached read lost the "+mutation+" check");
            }
        }
        Reset();row.State=2;blockAt=8;
        MustStop(delegate{ReadProductValues(root,5);},"budget exhausted");
        Check(rowFetches==2 && selects==0,"Last safety check skipped or retried");
        var expected=SelectionFixture(false);
        blockAt=capacityReads+1;
        MustStop(delegate{RestoreProductSelectionRows(root,5,expected,2,true,false);},"budget exhausted");
        Check(selects==0,"A rejected recheck dispatched input");
    }
    public static int Run(){
        CheckBaseline();
        CheckTableCount();
        CheckReadProgress();
        CheckSingleTarget();
        CheckJournalReceipts();
        CheckDataCellRoles();
        CheckTableOwnership();
        CheckUnknownSelection();
        CheckCapacity();
        for(int selected=-1;selected<3;selected++){
            Reset();
            if(selected<0)row.State=2;else ((IAccessible)row.Children[selected]).State=2;
            var actual=ReadSelectedProductOnce(new IntPtr(1),5);
            Check(actual.ObservedRowPosition==1 && actual.TableHandle==2,"Selected source lost");
            Check(row.CountReads==1 && header.CountReads==1 && rowFetches==1,"Duplicate count or fetch");
            foreach(IAccessible cell in row.Children)Check(cell.StateReads==1,"Cell selection skipped");
        }
        Reset();Reject("Exactly one selected");
        Reset();row.State=2;growTable=true;Reject("Product rows changed");
        Reset();row.State=2;var other=Node(28,Node(29),Node(29),Node(29));((IAccessible)other.Children[2]).State=2;
        table.Children=new object[]{header,row,other};Reject("Multiple selected");
        foreach(int width in new[]{2,4}){
            Reset();row.DeclaredWidth=width;
            MustStop(delegate{ReadProductValues(new IntPtr(1),5);},"Unexpected product row structure");
            Check(rowFetches==0 && documentReads==1 && valuesRead==0 && selects==0,"Width mismatch reached enumeration");
            Reset();row.DeclaredWidth=3;Array.Resize(ref row.Children,width);
            MustStop(delegate{ReadProductValues(new IntPtr(1),5);},"Product row width changed");
            Check(rowFetches==1 && documentReads==1 && valuesRead==0 && selects==0,"Unstable width reached data or retried");
        }
        Reset();row.Role=9;
        MustStop(delegate{ReadProductValues(new IntPtr(1),5);},"Unexpected product row structure");
        Check(rowFetches==0 && valuesRead==0 && selects==0,"Invalid row role reached enumeration");
        foreach(int hr in new[]{-1,unchecked((int)0x80070057),0,2}){
            Reset();forcedHresult=hr;Reject("Product row width changed");
        }
        foreach(int count in new[]{-1,0,2,4,5}){
            Reset();forcedHresult=1;forcedObtained=count;Reject("Product row width changed");
        }
        foreach(object invalid in new object[]{null,2,"not a cell"}){
            Reset();row.State=2;row.Children[2]=invalid;Reject("Unreadable product cell");
        }
        CheckSelection();
        return checks;
    }
'@ + ($methods -join "`n") + "`n}"
if($code -match 'DllImport|SendInput|AccessibleObjectFromWindow|Get-Process'){throw 'Unexpected native access in fixture'}
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies @([Drawing.Bitmap].Assembly.Location) -TypeDefinition $code
"PASS: $([Fixture]::Run()) product row enumeration and selection checks; synthetic only"
foreach($count in 1,342,500){"PASS: $([Fixture]::Measure($count,0))"}
foreach($pass in 1,2){"PASS: $([Fixture]::Measure(500,$pass))"}
[Fixture]::CheckScrollBars()
'PASS: 503 exact slots, 500 rows, two scroll bars and two cell buffers'
[Fixture]::CheckInterruptedBuffers()
'PASS: dirty spare slots, short write, thrown RPC, invalid state and interrupted group rejected without retained slots'

# Exercise the command's end-of-list report without importing the live driver.
$start=$source.IndexOf('if ($Mode -eq ''SelectNextProduct'') {',[StringComparison]::Ordinal)
$end=$source.IndexOf('if ($Mode -eq ''ReadSelectedProduct'') {',[StringComparison]::Ordinal)
if($start -lt 0 -or $end -le $start){throw 'Missing navigation report boundaries'}
$fragment=$source.Substring($start,$end-$start).Replace('[GingerMenuAccess]::','[Fixture]::')
if($fragment -match 'Get-Process|GingerMenuAccess|DllImport|SendInput|Add-Type|Start-Process'){throw 'Unexpected native access in report'}
$Mode='SelectNextProduct';$ConfirmNavigation=$true;$window=[IntPtr]1;$processId=[uint32]5
foreach($last in @($true,$false)){
    [Fixture]::SetUpSelection($last)
    $actions=[Collections.Generic.List[string]]::new()
    $selectedProduct=$null
    . ([scriptblock]::Create($fragment))
    $prefix=if($last){'No later observed source row'}else{'Next source row observed'}
    if($actions.Count -ne 1 -or !$actions[0].StartsWith($prefix) -or ($null -eq $selectedProduct) -ne $last){
        throw 'Incorrect next-row observation at the end of the table'
    }
}
'PASS: next row and end of observed table reported separately'

# Exercise the same pair with the full header and identity readers, not stubs.
& (Join-Path $PSScriptRoot 'ginger-snapshot-cost-smoke.ps1')
& (Join-Path $PSScriptRoot 'ginger-baseline-serialization-smoke.ps1')
