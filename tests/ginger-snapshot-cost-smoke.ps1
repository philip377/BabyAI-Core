# Windows PowerShell. Only the extracted reader and an in-memory provider run.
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
$types=@('GingerSelectionEvidence','GingerProductRow','GingerSelectedProduct','GingerPriceDocument',
    'GingerMenuNode','GingerUiBusyException','GingerProductReadStoppedException') |
    ForEach-Object {Definition "public sealed class $_ "}
$methods=@('public static string Normalize(','private static void RequireReadOwner(',
    'private sealed class ProductReadBinding ',
    'private static int CheckAccessibilityResult(','private static int RequireAccessibleState(',
    'private static object[] FirstChildren(','private static object[] ExactChildren(','public static string[] TableHeaders(',
    'public static List<string[]> Headers(','private static int Column(','private static string DocumentTableFailure(',
    'public static GingerPriceDocument ReadDocumentIdentity(','private static GingerPriceDocument ReadDocumentIdentityOnce(',
    'public static GingerPriceDocument ReadPriceDocument(','private static string CellValue(',
    'private static GingerSelectedProduct ReadSelectedProductOnce(','private static GingerSelectedProduct ReadProductSnapshot(',
    'public static void RequireSameSelectedProduct(','public static void RequireSameProductRows(',
    'private static GingerProductRow[] ReadProductRowsOnce(','private static GingerProductRow[] ReadStableProductRows(',
    'public static GingerProductRow[] ReadProductValues(') | ForEach-Object {Definition $_}
$code=@'
using System;
using System.Collections.Generic;
using System.Text;
namespace GingerSnapshotSmoke {
public sealed class IAccessible {
    public int Role,State,Counts,Enumerations,Values,States;
    public int? DeclaredWidth;
    public string Name;
    public object[] Children;
    public IAccessible(int role,string name,params object[] children){Role=role;Name=name;Children=children;}
    public int accChildCount {get {Counts++;return DeclaredWidth ?? Children.Length;}}
    public string get_accName(object id){return Name;}
    public int get_accRole(object id){return Role;}
    public string get_accValue(int id){Values++;return Name;}
    public object get_accState(int id){States++;return State;}
}
'@ + ($types -join [Environment]::NewLine) + @'

public static class SnapshotCost {
    static int windows,clients,classes,owners,checks,capacity;
    static bool nativeHeader;
    static IAccessible[] nodes;
    static void Check(bool ok){if(!ok)throw new Exception("Invalid synthetic snapshot or access count");}
    static void RequireWindow(IntPtr root,uint p){checks++;Check(root.ToInt32()==1 && p==5);}
    static void RequireForeground(IntPtr root,uint p){throw new Exception("Unbound read changed focus requirements");}
    static void RequireProductReadCapacity(IntPtr root,uint p){capacity++;Check(root.ToInt32()==1 && p==5);}
    static IntPtr[] Windows(IntPtr root,uint p){
        RequireWindow(root,p);windows++;
        return new[]{root,new IntPtr(2),new IntPtr(3),new IntPtr(4),new IntPtr(5)};
    }
    static bool IsWindowVisible(IntPtr hwnd){return hwnd.ToInt32()!=5;}
    static bool IsChild(IntPtr root,IntPtr hwnd){return root.ToInt32()==1 && hwnd.ToInt32()>=2 && hwnd.ToInt32()<=5;}
    static uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner){owners++;owner=5;return 1;}
    static void GetClassNameW(IntPtr hwnd,StringBuilder name,int n){
        Check(IsWindowVisible(hwnd) && hwnd.ToInt32()!=2);classes++;
        name.Append(nativeHeader && hwnd.ToInt32()==1?"SysHeader32":"Fixture");
    }
    static IAccessible Client(IntPtr hwnd){Check(IsWindowVisible(hwnd));clients++;return nodes[hwnd.ToInt32()];}
    static void Walk(IAccessible value,int child,string path,int depth,List<GingerMenuNode> result){
        Check(nativeHeader && value==nodes[1]);
        foreach(string name in new[]{"Название в прайсе","Цена","Товар"})result.Add(new GingerMenuNode{Name=name});
    }
    static int AccessibleChildren(IAccessible parent,int start,int requested,object[] result,out int obtained){
        Check(start==0 && requested==result.Length);
        parent.Enumerations++;obtained=Math.Min(requested,parent.Children.Length);
        Array.Copy(parent.Children,result,obtained);return requested==obtained?0:1;
    }
    public static void CheckHeaderBounds(){
        foreach(int declared in new[]{-1,2,4}){
            var row=new IAccessible(28,"",new IAccessible(25,"A"),new IAccessible(25,"B"),new IAccessible(25,"C"));
            row.DeclaredWidth=declared;
            try{TableHeaders(new IAccessible(24,"",row));throw new Exception("Unstable header accepted");}
            catch(GingerProductReadStoppedException ex){
                Check(ex.Message.Contains("header width changed") && row.Counts==1 && row.Enumerations==(declared<0?0:1));
            }
        }
        foreach(int width in new[]{0,64,65}){
            var row=new IAccessible(28,"",new object[width]);
            for(int i=0;i<width;i++)row.Children[i]=new IAccessible(i==0?26:25,"column"+i);
            var names=TableHeaders(new IAccessible(24,"",new IAccessible(3,""),row));
            Check(row.Counts==1 && row.Enumerations==(width==64?1:0));
            Check(width==64 ? names.Length==64 && names[0]=="" && names[63]=="column63" : names.Length==0);
        }
        // A visible native header must still prevent choosing a second grid.
        nativeHeader=true;
        try{ReadPriceDocument(new IntPtr(1),5);throw new Exception("Duplicate native header accepted");}
        catch(InvalidOperationException failure){
            Check(failure.Message.Contains("matching_tables=2") && nodes[3].Values==4 && nodes[4].Values==4);
        }
    }
    public static string Run(){
        var header=new IAccessible(28,"",new IAccessible(25,"Название в прайсе"),new IAccessible(25,"Цена"),new IAccessible(25,"Товар"));
        var table=new IAccessible(24,"",new object[501]);table.Children[0]=header;
        var number=new IAccessible(42,"Номер");var supplier=new IAccessible(42,"Поставщик");
        // The last window exposes a hidden duplicate of the visible table.
        nodes=new[]{null,new IAccessible(9,""),table,number,supplier,table};
        for(int i=1;i<=500;i++){
            var item=new IAccessible(28,"",new IAccessible(29,"item"+i),new IAccessible(29,"1"),new IAccessible(29,"link"+i));
            if(i==250)((IAccessible)item.Children[2]).State=2;
            table.Children[i]=item;
        }
        var rows=ReadProductValues(new IntPtr(1),5);
        Check(rows.Length==500);
        int values=0,enumerations=0;
        for(int i=1;i<=500;i++){
            var row=(IAccessible)table.Children[i];enumerations+=row.Enumerations;
            var value=rows[i-1];
            Check(row.States==2 && row.Counts==2 && row.Enumerations==2 && value.Target==null && value.Selected==(i==250) &&
                value.Observation.Title=="item"+i && value.Observation.PriceText=="1" && value.Observation.LinkedProductText=="link"+i);
            foreach(IAccessible cell in row.Children){Check(cell.Values==2 && cell.States==2);values+=cell.Values;}
        }
        // Count independent observations, including the final size check and
        // the header bound to the exact enumeration used for the row values.
        Check(windows==10 && clients==40 && classes==12 && number.Values==4 && supplier.Values==4);
        Check(owners==130 && checks==16 && capacity==70);
        Check(table.Enumerations==8 && header.Enumerations==8 && table.Counts==10 && header.Counts==8);
        return "windows="+windows+" clients="+clients+" classes="+classes+" ownerChecks="+owners+
            " windowChecks="+checks+" capacityChecks="+capacity+" tableCounts="+table.Counts+" headerCounts="+header.Counts+
            " tableFetches="+table.Enumerations+" headerFetches="+header.Enumerations+" rowFetches="+enumerations+
            " values="+values+" numberReads="+number.Values+" supplierReads="+supplier.Values;
    }
'@ + ($methods -join [Environment]::NewLine) + [Environment]::NewLine + "}}"
if($code -match 'DllImport|SendInput|AccessibleObjectFromWindow|Get-Process|Start-Process|ActivateForRead'){throw 'Unexpected native access in fixture'}
Add-Type -TypeDefinition $code
"PASS: synthetic snapshot pair, 500 rows; $([GingerSnapshotSmoke.SnapshotCost]::Run())"
[GingerSnapshotSmoke.SnapshotCost]::CheckHeaderBounds()
'PASS: unstable, oversized and native duplicate headers rejected; corner offset preserved'
