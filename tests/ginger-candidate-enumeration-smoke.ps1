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
$methods=@('public static string Normalize(','private static int Column(',
 'private static int CheckAccessibilityResult(','private static int RequireAccessibleState(','private static object[] ExactChildren(',
 'private enum MatchingList ','private static MatchingList ClassifyMatchingList(','private static int CandidateRole(',
 'private static IEnumerable<object> CandidateChildren(','private static GingerCandidateSnapshot ReadCandidatesOnce(')|ForEach-Object {Read-SyntheticDefinition $_}
$code=@'
using System;
using System.Text;
using System.Collections.Generic;
namespace CandidateEnumeration {
public sealed class IAccessible {
 public object Role;
 public int[] Counts;
 public int Queries;
 public int accChildCount { get {return Counts[Queries++];} }
 public object get_accRole(object id){
  if(Counts!=null && (int)id==0)return Role;
  SyntheticPanelRead.ChildQueries++;
  if(Counts!=null)return SyntheticPanelRead.ItemRole;
  if((int)id!=0)throw new Exception("Nested child lost its own identity");
  return Role;
 }
 // Distinct wrappers must not be collapsed by provider-defined equality.
 public override bool Equals(object other){throw new Exception("Unexpected equality query");}
 public override int GetHashCode(){throw new Exception("Unexpected provider hash");}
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
 static object[] supplied;
 public static int ChildQueries;
 public static int ItemRole {get{return words?44:34;}}
 public static bool InvalidItem {get{return fault=="item";}}
 static IntPtr[] Windows(IntPtr r,uint p){return new[]{new IntPtr(2)};}
 static void GetClassNameW(IntPtr w,StringBuilder b,int c){b.Append("SysListView32");}
 static bool IsWindowVisible(IntPtr hwnd){return true;}
 static string[][] Headers(IntPtr w,uint p){
  var left=new[]{"\u0441\u043b\u043e\u0432\u043e","\u043f\u043e\u0438\u0441\u043a"};
  var right=new[]{"\u0442\u043e\u0432\u0430\u0440","\u0446\u0435\u043d\u0430"};
  if(fault=="both")return new[]{left,right};
  if(fault=="combined")return new[]{new[]{left[1],right[0],left[0],right[1]}};
  if(fault=="reversed"){Array.Reverse(left);Array.Reverse(right);}
  return new[]{words?left:right};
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
  for(int i=0;i<obtained;i++)result[i]=supplied!=null ? supplied[i] : new IAccessible{Role=i<count?ItemRole:9};
  if(fault=="self")result[obtained-1]=parent;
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
 static void Shape(string scenario,int products,object[] children,string rejection=null){
  int n=children.Length;
  fault=scenario;supplied=children;count=products;available=n;
  sourceReads=requests=listCounts=ChildQueries=0;destination=null;
  list=new IAccessible{Role=scenario=="list_role"?(object)"33":33,Counts=new[]{n,n,n,n}};
  try {
   var result=ReadCandidatesOnce(new IntPtr(1),5,words);
   if(rejection!=null)throw new Exception("Unexpected acceptance: "+scenario);
   if(result.Candidates.Length!=count || sourceReads!=2 || requests!=1 || listCounts!=2 ||
      result.CanMatch || result.IdentityVerified || result.SearchCompletionVerified)
    throw new Exception("Unverified mixed panel");
   int position=0;
   foreach(object value in children){
    var nested=value as IAccessible;
    if(nested!=null && Convert.ToInt32(nested.Role)==9)continue;
    var row=result.Candidates[position++];
    if(!Object.ReferenceEquals(row.ActionOwner,nested??list) ||
       (int)row.ActionChild!=(nested==null?(int)value:0) || row.ObservedPosition!=position)
     throw new Exception("Wrong direct/nested row binding");
   }
  }catch(InvalidOperationException ex){
   if(rejection==null || !ex.Message.StartsWith(rejection,StringComparison.Ordinal) || sourceReads!=1 ||
      requests>1 || listCounts>1)throw;
   if(rejection=="Ambiguous matching panel" && (listCounts!=0 || requests!=0))
    throw new Exception("Read ambiguous list before rejecting headers");
   if(rejection=="Invalid candidate child identifier" && (requests!=1 || ChildQueries!=0))
    throw new Exception("Read partial panel before rejecting child identities");
  }finally{
   supplied=null;
   if(destination!=null && !Array.TrueForAll(destination,item=>item==null))
    throw new Exception("Leaked panel during identity check");
  }
 }
 public static void Identities(bool search){
  words=search;
  const string invalid="Invalid candidate child identifier";
  var row=new IAccessible{Role=ItemRole};
  var header=new IAccessible{Role=9};
  Shape("sparse",2,new object[]{41,7});
  Shape("unsigned_roles",1,new object[]{new IAccessible{Role=(uint)ItemRole},new IAccessible{Role=9U}});
  Shape("reversed",3,new object[]{header,7,row,41});
  Shape("interleaved",3,new object[]{row,header,41,new IAccessible{Role=ItemRole}});
  Shape("duplicate_id",3,new object[]{41,row,41},invalid);
  Shape("duplicate_row",3,new object[]{row,41,row},invalid);
  Shape("duplicate_header",1,new object[]{header,row,header},invalid);
  Shape("self",2,new object[]{row,41},invalid);
  foreach(object value in new object[]{null,0,-1,7L,7U,"7",false,new object()})
   Shape("malformed",2,new object[]{row,value},invalid);
  foreach(string kind in new[]{"both","combined"})
   Shape(kind,1,new object[]{row},"Ambiguous matching panel");
  Shape("list_role",1,new object[]{row},"Unsupported candidate list");
  foreach(object value in new object[]{"9",ItemRole.ToString(),ItemRole+0.1,null})
   Shape("role",(value as string)=="9"?1:2,new object[]{row,new IAccessible{Role=value}},"Unsupported candidate role");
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
[CandidateEnumeration.SyntheticPanelRead]::Identities($true)
[CandidateEnumeration.SyntheticPanelRead]::Identities($false)
'PASS: distinct direct IDs, nested rows, header order, mixed layouts and malformed panel identities'
