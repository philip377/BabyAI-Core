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
$types=@('GingerSelectionEvidence','GingerProductRow','GingerSelectedProduct','GingerPriceDocument') |
    ForEach-Object {Definition "public sealed class $_ "}
$methods=@('private static object[] FirstChildren(','private static GingerSelectedProduct ReadSelectedProductOnce(',
    'private static GingerProductRow[] ReadProductRowsOnce(','public static GingerProductRow[] ReadProductRowsForRecovery(',
    'public static void RequireSameSelectedProduct(','public static void RequireSameProductRows(',
    'private static GingerProductRow[] ReadStableProductRows(','public static GingerSelectedProduct RestoreProductSelection(',
    'public static GingerProductRow[] RestoreProductSelectionRows(',
    'public static GingerProductRow[] RestoreProductSelectionRowsWithProgress(') |
    ForEach-Object {Definition $_}
$code=@'
using System;
using System.Collections.Generic;
using System.Text;
public sealed class IAccessible {
    public int Role,State,CountReads,StateReads;
    public string Text="value";
    public object[] Children=new object[0];
    public int? DeclaredWidth;
    public int accChildCount {get {CountReads++;return DeclaredWidth ?? Children.Length;}}
    public int get_accRole(int child){return Role;}
    public int get_accState(int child){StateReads++;return State;}
    public void accSelect(int flags,int child){Fixture.SelectCell(this,flags,child);}
}
'@ + ($types -join "`n") + @'

public static class Fixture {
    static IAccessible table,header,row;
    static int checks,rowFetches;
    static int? forcedHresult,forcedObtained;
    static bool growTable;
    static int selects;
    static IAccessible otherRow;
    static string postSelectChange;
    static bool expectPause;
    static readonly System.Diagnostics.Stopwatch sinceFirstRead=new System.Diagnostics.Stopwatch();
    static IAccessible Node(int role,params object[] children){return new IAccessible{Role=role,Children=children};}
    static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
    static IntPtr[] Windows(IntPtr root,uint p){return new[]{new IntPtr(2)};}
    static bool IsWindowVisible(IntPtr hwnd){return true;}
    static IAccessible Client(IntPtr hwnd){return table;}
    static void RequireWindow(IntPtr root,uint p){}
    static void GetClassNameW(IntPtr hwnd,StringBuilder cls,int capacity){cls.Append("Table");}
    static GingerPriceDocument ReadPriceDocument(IntPtr root,uint p){return new GingerPriceDocument{Number="1",Supplier="S"};}
    static string[] TableHeaders(IAccessible t){return new[]{"A","B","C"};}
    static int Column(string[] headers,params string[] names){
        if(names.Length==1)return 2;
        return names[0].StartsWith("\u0446") ? 1 : 0;
    }
    static string CellValue(IAccessible cell){if(cell==null)throw new Exception("null value access");return cell.Text;}
    public static void SelectCell(IAccessible cell,int flags,int child) {
        Check(flags==3 && child==0 && cell==otherRow.Children[0],"Wrong selection input");
        selects++;rowFetches=0;
        ((IAccessible)row.Children[0]).State=0x200000;
        cell.State=0x200002;
    }
    static int AccessibleChildren(IAccessible parent,int start,int requested,object[] result,out int obtained){
        bool target=parent==row;
        if(target){
            rowFetches++;
            Check(start==0 && requested==4 && result.Length==4,"Missing extra slot");
            if(selects==1 && rowFetches==1)sinceFirstRead.Restart();
            if(selects==1 && rowFetches==2){
                if(expectPause)Check(sinceFirstRead.ElapsedMilliseconds>=550,"No settling pause between complete reads");
                if(postSelectChange=="content")((IAccessible)row.Children[1]).Text="changed";
                if(postSelectChange=="selection"){
                    ((IAccessible)row.Children[0]).State=0x200002;
                    ((IAccessible)otherRow.Children[0]).State=0x200000;
                }
            }
            if(growTable)table.DeclaredWidth=table.Children.Length+1;
        }
        obtained=Math.Min(requested,parent.Children.Length);
        Array.Copy(parent.Children,result,obtained);
        if(target && forcedObtained.HasValue)obtained=forcedObtained.Value;
        return target && forcedHresult.HasValue ? forcedHresult.Value : obtained==requested ? 0 : 1;
    }
    static void Reset(){
        header=Node(28,Node(25),Node(25),Node(25));
        row=Node(28,Node(29),Node(29),Node(29));
        table=Node(24,header,row);
        rowFetches=0;forcedHresult=forcedObtained=null;growTable=false;
        selects=0;postSelectChange="";expectPause=false;
    }
    static void Read(){ReadSelectedProductOnce(new IntPtr(1),5);}
    static void Reject(string reason){
        try{Read();}
        catch(InvalidOperationException failure){Check(failure.Message.Contains(reason),"Wrong rejection: "+failure.Message);return;}
        throw new Exception("Missing rejection: "+reason);
    }
    static GingerProductRow[] SelectionFixture(bool targetAlreadySelected){
        Reset();
        otherRow=Node(28,Node(29),Node(29),Node(29));
        table.Children=new object[]{header,row,otherRow};
        ((IAccessible)row.Children[0]).State=targetAlreadySelected?0x200000:0x200002;
        ((IAccessible)otherRow.Children[0]).State=targetAlreadySelected?0x200002:0x200000;
        return ReadProductRowsForRecovery(new IntPtr(1),5);
    }
    static void CheckSelection(){
        var root=new IntPtr(1);
        foreach(bool alreadySelected in new[]{false,true}){
            var before=SelectionFixture(alreadySelected);
            expectPause=true;
            var stages=new List<string>();
            var after=RestoreProductSelectionRowsWithProgress(root,5,before,2,true,true,delegate(string stage){
                stages.Add(stage);
                Check(selects==(stage=="select_verify_table"?1:0),"Unexpected input count at "+stage);
            });
            Check(string.Join(",",stages.ToArray())=="select_recheck_table,select_read_target,select_dispatching,select_verify_table","Incorrect select progress");
            Check(after.Length==2 && !after[0].Selected && after[1].Selected,"Incomplete selection receipt");
            Check(selects==1 && rowFetches==2,"Selection/input or full table read repeated");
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
    public static int Run(){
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
            Reset();row.DeclaredWidth=width;Reject("Unexpected product row structure");
            Check(rowFetches==0,"Width mismatch reached enumeration");
            Reset();row.DeclaredWidth=3;Array.Resize(ref row.Children,width);Reject("Product row width changed");
        }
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
Add-Type -TypeDefinition $code
"PASS: $([Fixture]::Run()) product row enumeration and selection checks; synthetic only"
