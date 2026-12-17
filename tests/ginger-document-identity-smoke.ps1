# Actual identity reader/DTO with synthetic accessibility fields only.
# No driver import, native API, UI, filesystem output or model access.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../scripts/windows/ginger-navigation.ps1'))
function Get-ProductionBlock([string]$Signature) {
    $start=$source.IndexOf($Signature,[StringComparison]::Ordinal)
    if($start -lt 0){throw "Production identity block missing: $Signature"}
    $brace=$source.IndexOf('{',$start);$depth=1;$end=$brace+1
    while($end -lt $source.Length -and $depth -gt 0) {
        if($source[$end] -eq '{'){$depth++}
        if($source[$end] -eq '}'){$depth--}
        $end++
    }
    if($depth -ne 0){throw 'Production identity block boundary missing'}
    return $source.Substring($start,$end-$start)
}
$documentType=Get-ProductionBlock 'public sealed class GingerPriceDocument '
$normalize=Get-ProductionBlock 'public static string Normalize('
$identity=Get-ProductionBlock 'public static GingerPriceDocument ReadDocumentIdentity('
$identity+=[Environment]::NewLine + (Get-ProductionBlock 'private static GingerPriceDocument ReadDocumentIdentityOnce(')
$identity+=[Environment]::NewLine + (Get-ProductionBlock 'private static void RequireReadOwner(')
$identity+=[Environment]::NewLine + (Get-ProductionBlock 'public sealed class GingerProductReadStoppedException ')
$busy=Get-ProductionBlock 'public sealed class GingerUiBusyException '
if(($documentType+$normalize+$identity) -match 'DllImport|SendInput|ActivateForRead|ReadPriceDocument|Headers\('){
    throw 'Identity-only fixture unexpectedly includes native input or table recognition'
}
$fixture=@'
using System;
using System.Collections.Generic;
'@ + $busy + [Environment]::NewLine + $documentType + @'

public static class DocumentIdentityFixture {
    private interface IAccessible {
        object get_accRole(int child);
        string get_accName(int child);
        string get_accValue(int child);
        void set_accValue(int child,string value);
    }
    private sealed class Node : IAccessible {
        public int Role=42;
        public string Name,Value;
        public bool Visible=true,Accessible=true,ForbidValueRead;
        public object get_accRole(int child) {return Role;}
        public string get_accName(int child) {if(DetachAfterName)Detached=true;return Name;}
        public string get_accValue(int child) {
            ValueReads++;
            if(DetachAfterValue)Detached=true;
            if(ForbidValueRead)throw new Exception("Unrelated field/row contents were read");
            return Value;
        }
        public void set_accValue(int child,string value) {Writes++;throw new Exception("Identity reader attempted a write");}
    }
    private static readonly Dictionary<long,Node> nodes=new Dictionary<long,Node>();
    private static int WindowChecks,WindowFailureAt,ValueReads,Writes,checks,BusyChecks;
    private static bool Foreign,Detached,DetachAfterName,DetachAfterValue;
    private static bool IsChild(IntPtr root,IntPtr hwnd){
        return !Detached && root==new IntPtr(42) && nodes.ContainsKey(hwnd.ToInt64());
    }
    private static uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner){
        owner=Foreign ? 8u:7u;return 1;
    }
    private static void Reset() {
        nodes.Clear();WindowChecks=WindowFailureAt=ValueReads=Writes=BusyChecks=0;
        Foreign=Detached=DetachAfterName=DetachAfterValue=false;
        nodes.Add(11,new Node {Name="Номер",Value="Doc-A"});
        nodes.Add(12,new Node {Name="Поставщик",Value="Поставщик \"А\""});
    }
    private static void RequireWindow(IntPtr root,uint process) {
        WindowChecks++;
        if(BusyChecks>0){BusyChecks--;throw new GingerUiBusyException();}
        if(root.ToInt64()!=42 || process!=7 || WindowChecks==WindowFailureAt)
            throw new InvalidOperationException("Ginger window changed");
    }
    private static List<IntPtr> Windows(IntPtr root,uint process) {
        // Production Windows performs this owner check before enumeration.
        RequireWindow(root,process);
        var keys=new List<long>(nodes.Keys);keys.Sort();
        return keys.ConvertAll(key=>new IntPtr(key));
    }
    private static bool IsWindowVisible(IntPtr handle) {return nodes[handle.ToInt64()].Visible;}
    private static IAccessible Client(IntPtr handle) {
        if(Foreign || Detached)throw new Exception("Read a foreign identity field");
        var node=nodes[handle.ToInt64()];return node.Accessible?node:null;
    }
    private static void Check(bool value,string message) {checks++;if(!value)throw new Exception(message);}
    private static GingerPriceDocument Read() {return ReadDocumentIdentity(new IntPtr(42),7);}
    private static void Denied(string expected) {
        try {Read();}
        catch(InvalidOperationException error) {
            Check(error.Message.Contains(expected),"Unexpected identity rejection: "+error.Message);
            Check(Writes==0,"Rejected identity wrote data");return;
        }
        throw new Exception("Invalid identity was accepted: "+expected);
    }
'@ + [Environment]::NewLine + $normalize + [Environment]::NewLine + $identity + @'

    public static int Run() {
        checks=0;
        Reset();Foreign=true;Denied("process changed");
        Check(WindowChecks==1 && ValueReads==0,"Foreign field reached MSAA or was retried");
        Reset();DetachAfterName=true;Denied("process changed");
        Check(WindowChecks==1 && ValueReads==0,"Detached field value was read");
        Reset();DetachAfterValue=true;Denied("process changed");
        Check(WindowChecks==1 && ValueReads==1,"Detached value was accepted or retried");
        Reset();var identity=Read();
        Check(identity.Number=="Doc-A" && identity.Supplier=="Поставщик \"А\"" && !identity.CanWrite,
            "Fields without a table were rejected, altered or granted write authority");
        Check(WindowChecks==2 && ValueReads==2 && Writes==0,"Identity reader skipped boundary checks or repeated field reads");
        Reset();BusyChecks=1;identity=Read();
        Check(identity.Number=="Doc-A" && WindowChecks==3 && Writes==0,"Transient busy read did not recover");
        Reset();BusyChecks=2;Denied("not responding");
        Check(WindowChecks==2 && ValueReads==0,"Persistent busy read exceeded retry limit");
        Reset();nodes[11].Name=" &НОМЕР ";nodes[12].Name=" поставщик ";nodes[11].Value=" 00Ab ";nodes[12].Value="ООО \"Пример\"";
        identity=Read();
        Check(identity.Number==" 00Ab " && identity.Supplier=="ООО \"Пример\"","Identity values were normalized or lost Unicode/quotes");
        foreach(long field in new long[] {11,12}) {
            Reset();nodes.Remove(field);Denied("Document identity unavailable");
            foreach(string value in new string[] {null,""," ","\r\n\t","(null)",new string('x',513)}) {
                Reset();nodes[field].Value=value;Denied("Document identity field unavailable");
            }
            Reset();nodes[field].Value=new string('Ж',512);identity=Read();
            Check((field==11?identity.Number:identity.Supplier).Length==512 && !identity.CanWrite,"Valid boundary identity was rejected");
            Reset();nodes.Add(20,new Node {Name=nodes[field].Name,Value=nodes[field].Value});
            Denied(field==11?"Ambiguous document number":"Ambiguous document supplier");
            Reset();nodes.Add(20,new Node {Name=nodes[field].Name,Value="Other"});
            Denied(field==11?"Ambiguous document number":"Ambiguous document supplier");
            Reset();nodes[field].Visible=false;Denied("Document identity unavailable");
            Check(ValueReads==1,"Hidden identity field was read");
            Reset();nodes[field].Accessible=false;Denied("Document identity unavailable");
            Reset();nodes[field].Role=29;nodes[field].ForbidValueRead=true;Denied("Document identity unavailable");
            Reset();nodes[field].Name="Prefix "+nodes[field].Name;nodes[field].ForbidValueRead=true;Denied("Document identity unavailable");
        }
        Reset();nodes.Add(20,new Node {Name="Номер",Value="Hidden duplicate",Visible=false,ForbidValueRead=true});
        Check(Read().Number=="Doc-A" && ValueReads==2,"Hidden duplicate affected current identity");
        Reset();nodes.Add(20,new Node {Name="Private row",Role=29,ForbidValueRead=true});
        nodes.Add(21,new Node {Name="Unrelated text field",Role=42,ForbidValueRead=true});
        Check(Read().Number=="Doc-A" && ValueReads==2,"Identity reader touched unrelated field or row contents");
        Reset();WindowFailureAt=1;Denied("Ginger window changed");
        Check(ValueReads==0,"Invalid initial owner still exposed fields");
        Reset();WindowFailureAt=2;Denied("Ginger window changed");
        Check(ValueReads==2 && WindowChecks==2,"Changed owner was not rejected after field reads");
        return checks;
    }
}
'@
Add-Type -TypeDefinition $fixture -Language CSharp
$checks=[DocumentIdentityFixture]::Run()
Write-Output "PASS: $checks production document-identity checks; no table, native UI, input or model"
