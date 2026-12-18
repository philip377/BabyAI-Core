# Exercise the real enumeration on a fake panel, without desktop or native access.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Read-SyntheticDefinition([string]$key) {
    $pos=$source.IndexOf($key,[StringComparison]::Ordinal)
    if($pos -lt 0 -or $source.LastIndexOf($key,[StringComparison]::Ordinal) -ne $pos){throw "Missing or duplicate $key"}
    $end=$source.IndexOf('{',$pos)+1;$depth=1
    while($end -lt $source.Length -and $depth){
        if($source[$end] -eq '{'){$depth++}
        if($source[$end] -eq '}'){$depth--}
        $end++
    }
    if($depth){throw 'Incomplete definition'}
    $source.Substring($pos,$end-$pos)
}
$types=@('GingerProductReadStoppedException','GingerCandidateLimitException','GingerCatalogueCandidate','GingerCandidateSnapshot','GingerSelectedProduct')|ForEach-Object {Read-SyntheticDefinition "public sealed class $_ "}
$methods=@('public static string Normalize(','private static int Column(','private static int CheckAccessibilityResult(','private static int RequireAccessibleState(','private static object[] ExactChildren(','private static IEnumerable<object> CandidateChildren(','private static GingerCandidateSnapshot ReadCandidatesOnce(')|ForEach-Object {Read-SyntheticDefinition $_}
$code=@'
using System;
using System.Text;
using System.Collections.Generic;
namespace CandidateEnumeration {
public sealed class IAccessible {
 public int Role;
 public int[] Counts;
 public int Queries;
 public int accChildCount { get {return Counts[Queries++];} }
 public int get_accRole(object id){return Role;}
 public string get_accName(object id){return SyntheticPanelRead.InvalidItem ? null : "synthetic";}
 public string get_accDescription(object id){return "";}
 public int get_accState(object id){return 0;}
 public string get_accDefaultAction(object id){return "";}
 public void accLocation(out int x,out int y,out int w,out int h,object id){x=y=1;w=h=2;}
}
'@+($types -join [Environment]::NewLine)+@'

public static class SyntheticPanelRead {
 static int count,sourceReads,requests,available,listCounts;
 static IAccessible list;
 static object[] destination;
 static string fault;
 static bool words;
 public static bool InvalidItem {get{return fault=="item";}}
 static IntPtr[] Windows(IntPtr r,uint p){return new[]{new IntPtr(2)};}
 static void GetClassNameW(IntPtr w,StringBuilder b,int c){b.Append("SysListView32");}
 static bool IsWindowVisible(IntPtr hwnd){return true;}
 static string[][] Headers(IntPtr w,uint p){
  return new[]{words ? new[]{"\u0441\u043b\u043e\u0432\u043e","\u043f\u043e\u0438\u0441\u043a"} :
       new[]{"\u0442\u043e\u0432\u0430\u0440","\u0446\u0435\u043d\u0430"}};
 }
 static long ListCount(IntPtr w,uint p){return ++listCounts==2 && fault=="native" ? count+1 : count;}
 static IAccessible Client(IntPtr w){return list;}
 static void RequireWindow(IntPtr r,uint p){}
 static GingerSelectedProduct ReadSelectedProductOnce(IntPtr r,uint p){sourceReads++;return new GingerSelectedProduct();}
 static void RequireSameSelectedProduct(GingerSelectedProduct l,GingerSelectedProduct r){}
 static IntPtr SendMessageTimeoutW(IntPtr w,int m,IntPtr wp,IntPtr lp,int f,int t,out IntPtr o){
  if(!words || m!=0x102C)throw new Exception("Unexpected query");
  o=IntPtr.Zero;return new IntPtr(1);
 }
 static int AccessibleChildren(IAccessible parent,int start,int requested,object[] result,out int obtained){
  if(parent!=list || start!=0 || requested!=result.Length || ++requests!=1)throw new Exception("Unexpected enumeration");
  destination=result;
  obtained=Math.Min(available,requested);
  for(int i=0;i<obtained;i++)result[i]=new IAccessible{Role=i<count?(words?44:34):9};
  if(fault=="rpc")return unchecked((int)0x80010100);
  if(fault=="spare")result[requested-1]=new object();
  return obtained<requested?1:0;
 }
 static void Probe(bool valid,int products,int actual,int[] reports,string failure=null){
  count=products;available=actual;sourceReads=requests=listCounts=0;
  destination=null;fault=failure;list=new IAccessible{Role=33,Counts=reports};
  try {
   var result=ReadCandidatesOnce(new IntPtr(1),5,words);
   if(!valid || result.Candidates.Length!=count || result.CanMatch || result.SearchCompletionVerified ||
      result.IdentityVerified || sourceReads!=2 || listCounts!=2 || list.Queries!=4 ||
      requests!=(actual==0?0:1))throw new Exception("Unverified panel or unexpected authority");
   foreach(var row in result.Candidates)
    if(row.ActionOwner==null || row.Checked!=(words?(bool?)false:null))throw new Exception("Lost candidate binding");
  }catch(InvalidOperationException ex){
   if(valid || sourceReads!=1 || (ex.HResult==unchecked((int)0x80010100))!=(fault=="rpc"))throw;
  }
  if(destination!=null && !Array.TrueForAll(destination,item=>item==null))
   throw new Exception("Panel retained child references");
 }
 public static void Run(bool search){
  words=search;
  Probe(true,0,0,new[]{0,0,0,0});
  Probe(true,0,1,new[]{1,1,1,1});
  Probe(true,1,1,new[]{1,1,1,1});
  Probe(true,1,2,new[]{2,2,2,2});
  Probe(true,256,257,new[]{257,257,257,257});
  Probe(false,1,1,new[]{2,1,1,1});
  Probe(false,1,1,new[]{-1,1,1,1});
  Probe(false,1,1,new[]{2,2,1,2});
  Probe(false,1,1,new[]{1,1,1,2});
  Probe(false,1,2,new[]{1,1,1,1});
  Probe(false,1,1,new[]{2,2,2,2});
  Probe(false,256,261,new[]{260,261,261,261});
  Probe(false,256,261,new[]{261,261,261,261});
  Probe(false,257,257,new[]{257,257,257,257});
  foreach(string kind in new[]{"item","spare","rpc","native"})
   Probe(false,1,1,new[]{1,1,1,1},kind);
 }
'@ + ($methods -join [Environment]::NewLine) + [Environment]::NewLine + '}}'
if($code -match 'DllImport|LibraryImport|user32|kernel32|oleacc|extern |GetDC\(|Windows\.Media\.Ocr|System\.Diagnostics\.Process|Thread\.Sleep|System\.IO\.|System\.Net\.|GetProcesses|accSelect|accDoDefaultAction|SetForegroundWindow|GetWindowDC|CopyFromScreen|SendInput|AccessibleObjectFromWindow'){throw 'Unexpected dependency'}
Add-Type -TypeDefinition $code
[CandidateEnumeration.SyntheticPanelRead]::Run($true)
[CandidateEnumeration.SyntheticPanelRead]::Run($false)
'PASS: exact word and product panels, 10 valid and 26 refused, no replay, no native calls'
