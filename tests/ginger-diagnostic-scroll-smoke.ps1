# Production gates with synthetic MSAA and Win32. No native calls, process or input.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Get-TestDefinition([string]$signature) {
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
$types='GingerProductRow','GingerSelectedProduct','GingerPriceRow','GingerPriceSnapshot' | ForEach-Object {Get-TestDefinition "public sealed class $_ "}
$types+=Get-TestDefinition 'public sealed class GingerProductReadStoppedException '
$methods=@(
    'private static void RequireReadOwner(',
    'private static int RequireAccessibleState(',
    'private static void DispatchProductSelection(',
    'private static int[] PriceViewport(','private static GingerPriceSnapshot RevealPricePage(','private static void SamePrices(',
    'public static void RequireSameSelectedProduct(','public static void RequireSameProductRows(',
    'private static bool DiagnosticCellVisible(','private static int[] DiagnosticViewport(',
    'private static IntPtr DiagnosticVerticalBar(','public static GingerProductRow[] RevealDiagnosticProductRow(',
    'public static GingerProductRow[] RestoreProductSelectionRowsWithProgress(',
    'private static GingerProductRow[] RestoreProductSelectionCore('
) | ForEach-Object {Get-TestDefinition $_}
$fixture=@'
using System;
using System.Collections.Generic;
using System.Text;
public sealed class IAccessible {
    public int Role=3,State,Index;
    public int get_accRole(int child){return Role;}
    public int get_accState(int child){return State;}
    public void accSelect(int flags,int child){DiagnosticScrollFixture.Select(this,flags,child);}
}
'@ + ($types -join [Environment]::NewLine) + @'

public static class DiagnosticScrollFixture {
    static readonly IntPtr Root=new IntPtr(1),Grid=new IntPtr(2),Bar=new IntPtr(3),Other=new IntPtr(4);
    static int checks,first,selection,scrolls,selects,lastRequest,goal;
    static List<string> stages=new List<string>();
    static string fault;
    static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message+"; fault="+fault);}
    static void Reset(string failure,int prior,int target){
        fault=failure;first=7;selection=prior;goal=target;lastRequest=-1;scrolls=selects=0;stages.Clear();
    }
    static void RequireWindow(IntPtr root,uint p){
        if(root!=Root || p!=5)throw new InvalidOperationException("Bad root");
    }
    static void RequireProductReadCapacity(IntPtr root,uint p){RequireWindow(root,p);}
    static void RequireForeground(IntPtr root,uint p){
        RequireWindow(root,p);
        if(fault=="background" || (fault=="late background" && scrolls>0))
            throw new InvalidOperationException("Background");
    }
    static bool IsChild(IntPtr root,IntPtr table){return root==Root && table==Grid && fault!="detached";}
    static IntPtr GetParent(IntPtr child){return fault=="other parent" || child==Grid ? Root:Grid;}
    static bool IsWindowEnabled(IntPtr child){return !(fault=="disabled" && child==Bar);}
    static bool IsWindowVisible(IntPtr hwnd){return fault!="hidden" || hwnd!=Grid;}
    static uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner){
        owner=fault=="foreign owner" && hwnd==Bar ? 9u:5u;return 1;
    }
    static IntPtr[] Windows(IntPtr table,uint p) {
        Check(table==Grid && p==5,"Wrong child enumeration");
        if(fault=="duplicate" || fault=="edit")return new[]{Grid,Bar,Other};
        if(fault=="changed bar" && stages.Count>0)return new[]{Grid,Other};
        return new[]{Grid,Bar};
    }
    static int GetClassNameW(IntPtr hwnd,StringBuilder cls,int length){
        cls.Append(hwnd==Grid ? "WindowsForms10.Window.8.app.test" :
            (hwnd==Other && fault=="edit") ? "WindowsForms10.EDIT.app.test" :
            fault=="wrong class" ? "Impostor.SCROLLBAR" : "WindowsForms10.SCROLLBAR.app.test");
        return cls.Length;
    }
    static int GetWindowLongW(IntPtr hwnd,int index){
        Check(index==-16,"Expected GWL_STYLE");return fault=="horizontal" ? 0:1;
    }
    static IAccessible Client(IntPtr child){return new IAccessible{Role=fault=="wrong role" ? 24:3};}
    static void Journal(string stage){
        stages.Add(stage);
        if(fault=="journal" && stage=="select_scroll_dispatching")throw new InvalidOperationException("Unavailable journal");
    }
    static IntPtr SendMessageTimeoutW(IntPtr table,uint message,IntPtr operation,IntPtr bar,uint flags,uint timeout,out IntPtr result){
        Check(table==Grid && bar==Bar && message==0x0115 && flags==0x23 && timeout==1500,"Request not scoped to scrollbar");
        if(operation.ToInt32()==2 || operation.ToInt32()==3) {
            Check(scrolls==0 && selects==0 && stages.Count==0,"Price navigation replay");
            scrolls++;lastRequest=operation.ToInt32();
            if(fault!="no movement")first+=lastRequest==3 ? 12:-12;
            result=IntPtr.Zero;
            return fault=="timeout" ? IntPtr.Zero:new IntPtr(1);
        }
        Check(stages.Count==1 && stages[0]=="select_scroll_dispatching" && scrolls==0,"Missing journal or replay");
        scrolls++;
        lastRequest=operation.ToInt32();
        Check(lastRequest==6 || lastRequest==1 || lastRequest==0,"Unexpected scroll operation");
        if(fault!="no movement")first=lastRequest==6 ? 1:first+(lastRequest==1 ? 1:-1);
        if(fault=="selection changed")selection++;
        result=IntPtr.Zero;
        return fault=="timeout" ? IntPtr.Zero:new IntPtr(1);
    }
    public static void Select(IAccessible cell,int flags,int child){
        Check(flags==3 && child==0 && cell.Index==goal && cell.State==0x200000,"Selected unknown or hidden cell");
        Check(selects==0 && stages[stages.Count-1]=="select_dispatching","Selection repeated or not journaled");
        selection=cell.Index;selects++;
    }
    static GingerProductRow[] Snapshot(){
        var rows=new GingerProductRow[500];
        for(int p=1;p<=rows.Length;p++){
            int state=0x200000 | ((p<first || p>=first+12 || (fault=="gap" && p==11)) ? 0x10000:0);
            if(p==goal){
                if(fault=="hidden title")state|=0x8000;
                if(fault=="unavailable title")state|=1;
                if(fault=="unselectable title")state&=~0x200000;
            }
            rows[p-1]=new GingerProductRow{
                Observation=new GingerSelectedProduct{
                    ObservedRowPosition=p,DocumentNumber="doc",Supplier="supplier",Title="product"+p,PriceText="price",
                    LinkedProductText="",TableHandle=Grid.ToInt64()
                },
                Selected=p==selection || (fault=="ambiguous" && p==9),
                Target=new IAccessible{Index=p,State=state}
            };
        }
        if(scrolls>0){
            var row=rows[goal-1].Observation;
            if(fault=="supplier")row.Supplier="other";
            if(fault=="document")row.DocumentNumber="different";
            if(fault=="table")row.TableHandle++;
            if(fault=="index")row.ObservedRowPosition++;
            if(fault=="title")row.Title="other";
            if(fault=="price")row.PriceText="other";
            if(fault=="linked elsewhere")rows[90].Observation.LinkedProductText="other";
        }
        return rows;
    }
    static GingerProductRow[] ReadProductRowsOnce(IntPtr root,uint process,bool allowAmbiguous=false,bool retainTargets=true,int? targetPosition=null){
        RequireWindow(root,process);
        var rows=Snapshot();
        foreach(var row in rows)if(!retainTargets || (targetPosition.HasValue && row.Observation.ObservedRowPosition!=targetPosition.Value))row.Target=null;
        return rows;
    }
    static GingerProductRow[] ReadStableProductRows(IntPtr root,uint process,bool settle,bool retainTargets=true,bool allowAmbiguous=false){
        return ReadProductRowsOnce(root,process,allowAmbiguous,retainTargets);
    }
    static void Block(Action action,int allowedScrolls){
        try{action();}catch(InvalidOperationException){
            Check(scrolls==allowedScrolls && selects==0 && !stages.Contains("select_dispatching"),"Unexpected input after refusal");
            return;
        }
        throw new Exception("Missing rejection; fault="+fault);
    }
    static void Success(int prior,int target,int op){
        Reset("",prior,target);
        var before=Snapshot();
        var rows=RevealDiagnosticProductRow(Root,5,before,target,true,Journal);
        Check(lastRequest==op && selection==prior && selects==0,"Reveal changed selection");
        Check(scrolls==(op<0?0:1),"Incorrect scroll count");
        Check(op<0 ? stages.Count==0 : string.Join(",",stages.ToArray())=="select_scroll_dispatching,select_scroll_verified",
            "Incorrect scroll stages");
        var result=RestoreProductSelectionRowsWithProgress(Root,5,rows,target,true,true,Journal);
        Check(result[target-1].Selected && selects==1,"Missing verified selection");
    }
    static GingerPriceSnapshot ReadPricesOnce(IntPtr root,uint p){
        RequireWindow(root,p);
        var rows=new GingerPriceRow[60];
        for(int i=0;i<rows.Length;i++) {
            int state=0x200000 | ((i<first || i>=first+12 || (fault=="gap" && i==11)) ? 0x10000:0);
            rows[i]=new GingerPriceRow { Number=i.ToString(),Supplier="fixture",Position=i,
                Selected=i==selection,Included=true,RowTarget=new IAccessible(),Target=new IAccessible{Index=i,State=state} };
        }
        if(scrolls>0 && fault=="supplier")rows[goal].Supplier="other";
        if(scrolls>0 && fault=="selection changed")rows[0].Selected=true;
        return new GingerPriceSnapshot{Rows=rows,TableHandle=Grid.ToInt64()};
    }
    static void CheckPrices(){
        foreach(int to in new[]{5,23}) {
            Reset("",8,to);
            if(to==5)first=16;
            var before=ReadPricesOnce(Root,5);
            var after=RevealPricePage(Root,5,before,before.Rows[to]);
            Check(after.Rows[to].Target.State==0x200000 && after.Rows[8].Selected &&
                lastRequest==(to==5?2:3) && scrolls==1 && selects==0,"Adjacent supplier page");
        }
        foreach(string error in new[]{"background","gap","edit","duplicate","unlisted","distant","already visible",
            "timeout","no movement","selection changed","supplier","late background"}) {
            int to=error=="distant"?40:error=="already visible"?9:23;
            Reset(error,8,to);
            var before=ReadPricesOnce(Root,5);
            if(error=="unlisted")before.Rows[to].Included=false;
            int sent=(error=="timeout" || error=="no movement" || error=="selection changed" ||
                error=="supplier" || error=="late background") ? 1:0;
            Block(()=>RevealPricePage(Root,5,before,before.Rows[to]),sent);
        }
    }
    public static int Run(){
        CheckPrices();
        // Recreate a pre-dispatch failure at row 1 while rows 7-18 are visible.
        Reset("",7,1);
        Check(Snapshot()[0].Target.State==2162688,"Unexpected initial state");
        Block(()=>RestoreProductSelectionRowsWithProgress(Root,5,Snapshot(),1,true,true,Journal),0);
        Check(string.Join(",",stages.ToArray())=="select_recheck_table,select_read_target","Ordinary Select no longer refuses offscreen targets");
        Success(7,1,6);Success(18,19,1);Success(7,6,0);Success(7,8,-1);
        foreach(string error in new[]{"background","detached","foreign owner","hidden","disabled","other parent","horizontal",
            "duplicate","edit","wrong class","wrong role","changed bar","journal","ambiguous","hidden title",
            "unavailable title","unselectable title","gap"}){
            Reset(error,7,1);Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),1,true,Journal),0);
        }
        foreach(string error in new[]{"timeout","no movement","selection changed","supplier","document","table","index",
            "title","price","linked elsewhere","late background"}){
            Reset(error,7,1);Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),1,true,Journal),1);
            Check(!stages.Contains("select_scroll_verified"),"False success recorded");
        }
        Reset("",7,1);
        Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),1,false,Journal),0);
        Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),1,true,null),0);
        Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),0,true,Journal),0);
        Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),501,true,Journal),0);
        Block(()=>RevealDiagnosticProductRow(Root,5,new GingerProductRow[501],1,true,Journal),0);
        Block(()=>RevealDiagnosticProductRow(Root,5,Snapshot(),20,true,Journal),0);
        var stale=Snapshot();stale[0].Observation.Title="replaced";
        Block(()=>RevealDiagnosticProductRow(Root,5,stale,1,true,Journal),0);
        Reset("",7,1);
        var revealed=RevealDiagnosticProductRow(Root,5,Snapshot(),1,true,Journal);
        fault="title";
        Block(()=>RestoreProductSelectionRowsWithProgress(Root,5,revealed,1,true,true,Journal),1);
        return checks;
    }
'@ + [Environment]::NewLine + ($methods -join [Environment]::NewLine) + [Environment]::NewLine + '}'
if($fixture -match 'DllImport|SendInput|AccessibleObjectFromWindow|Get-Process'){throw 'Unexpected native access in fixture'}
Add-Type -TypeDefinition $fixture
"PASS: $([DiagnosticScrollFixture]::Run()) diagnostic viewport, one-shot scrolling and selection guards; synthetic only"
