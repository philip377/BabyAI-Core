# The host must load only the type and packet function, never the navigation script.
throw 'fixture trap'

Add-Type -TypeDefinition @'
using System;

using System.Collections.Generic;
using System.Text;

// INSERT_TYPES

// Plain managed nodes. No accessibility assembly, desktop or handle lookups.
public sealed class IAccessible {
    public readonly int Role, Position;
    public readonly string Text;
    public readonly object[] Children;
    public int State;
    public IAccessible(int role, string text, int position, params object[] children) {
        Role=role; Text=text; Position=position; Children=children;
    }
    public int accChildCount { get { return Children.Length; } }
    public int get_accRole(object child) { return Role; }
    public string get_accName(object child) { return Text; }
    public int get_accState(int child) { return State; }
    public string get_accValue(int child) { GingerMenuAccess.Values++; return Text; }
}

public static class GingerMenuAccess {
    // INSERT_METHODS

    private static BaselineTabSession current;
    private static int pass, position;
    internal static int Values;
    private static class productSession {
        public static void RequireStarted(uint pid,long ticks) {
            if (pid!=5 || ticks!=123) throw new InvalidOperationException();
        }
    }
    private static void RequireWindow(IntPtr root,uint pid) {
        if (root.ToInt64()!=42 || pid!=5 || current==null) throw new InvalidOperationException();
    }
    private static void RequireForeground(IntPtr root,uint pid) { RequireWindow(root,pid); }
    private static void RequireProductReadCapacity(IntPtr root,uint pid) { RequireWindow(root,pid); }
    private static IntPtr[] Windows(IntPtr root,uint pid) { RequireWindow(root,pid);return new[]{new IntPtr(43)}; }
    private static bool IsWindowVisible(IntPtr hwnd) { return hwnd.ToInt64()==43; }
    private static bool IsChild(IntPtr root,IntPtr hwnd) { return root.ToInt64()==42 && IsWindowVisible(hwnd); }
    private static uint GetWindowThreadProcessId(IntPtr hwnd,out uint owner) { owner=5;return IsWindowVisible(hwnd)?1u:0u; }
    private static GingerPriceDocument ReadPriceDocument(IntPtr root,uint pid) {
        RequireWindow(root,pid);
        return new GingerPriceDocument { Number=current.DocumentNumber, Supplier=current.Supplier };
    }
    private static IAccessible Client(IntPtr hwnd) {
        if (!IsWindowVisible(hwnd) || ++pass>2) throw new InvalidOperationException();
        position=0;
        var rows=new object[501];
        rows[0]=new IAccessible(28,"",0,new IAccessible(25,"Название в прайсе",0),
            new IAccessible(25,"Цена",0),new IAccessible(25,"Товар",0));
        bool switched=pass==2 && (current.DocumentNumber=="switched" || current.Mode==3);
        for (int i=1;i<=500;++i) {
            bool changed=pass==2 && current.DocumentNumber=="changed" && i==500;
            rows[i]=new IAccessible(28,"",i,new IAccessible(29,BaselineTabSession.Label+"-"+i,i),
                new IAccessible(29,changed?"2":"1",i),new IAccessible(29,"fixture",i)) {
                State=i==(switched?252:251)?2:0
            };
        }
        return new IAccessible(24,"",0,rows);
    }
    private static int AccessibleChildren(IAccessible parent,int start,int requested,object[] result,out int obtained) {
        if (start!=0 || requested!=result.Length) throw new InvalidOperationException();
        obtained=Math.Min(requested,parent.Children.Length);
        Array.Copy(parent.Children,result,obtained);
        if (parent.Position>0) {
            if (parent.Position!=++position) throw new InvalidOperationException();
            if (position==325) {
                if (pass==1) current.FirstReadCheckpoint(position);
                if (pass==2 && current.Mode==1) return unchecked((int)0x80010100);
                if (pass==2 && current.Mode==2) result[obtained]=0;
            }
        }
        return obtained==requested?0:1;
    }
    public static bool IsFixture { get { return true; } }
    public sealed class BaselineTabSession : IDisposable {
        internal const string Label = "\u0422\u0435\u0441\u0442 \uD83C\uDF38";
        private readonly Guid id;
        private readonly string root, supplier;
        private readonly long deadline;
        private readonly bool tableMode;
        private bool verified, issued, consumed, disposed;
        public readonly string DocumentNumber;
        internal string Supplier { get { return supplier; } }
        public readonly BaselineReader Reader;
        internal readonly int Mode;
        private readonly string traceKey;
        private int encoded, released;

        private object[] Inspect(string stage) {
            if (!verified || disposed || current!=this) throw new InvalidOperationException();
            if (stage=="baseline_encode") encoded++;
            if (stage=="baseline_release") released++;
            return new object[]{new Dictionary<string,object>{
                {"SessionId",id},{"ProcessId",5u},{"StartedUtcTicks",123L},{"MainHandle",42L},{"TableHandle",43L},
                {"TabStatus","new_matching_tab_visually_selected"},{"LockHeld",true},{"StopRequested",false},
                {"CanMatch",false},{"CanWrite",false}
            }};
        }

        public BaselineTabSession(Guid sessionId, string sessionRoot, uint processId, long startedUtcTicks,
            long mainHandle, long tableHandle, string documentNumber, string supplierName, int rowCount,
            long deadlineUtcTicks, Func<System.Drawing.Bitmap,byte[]> readPixels,
            Func<byte[],int,int,bool,object[]> readLabel) {
            if (readPixels == null || readLabel == null || sessionId == Guid.Empty ||
                String.IsNullOrWhiteSpace(sessionRoot) || supplierName == null || !supplierName.Contains(Label))
                throw new InvalidOperationException();
            switch (documentNumber) {
                case "ok": case "noise": case "warning": case "failed":
                case "dispose": case "unicode": case "stall": break;
                case "rpc": case "rpc-status": case "rpc-text": case "rpc-stdout": case "rpc-stderr": break;
                case "500": case "changed": case "switched": tableMode = true; break;
                default: throw new InvalidOperationException();
            }
            id = sessionId; root = sessionRoot; supplier = supplierName;
            DocumentNumber = documentNumber; deadline = deadlineUtcTicks;
            Check(sessionId, sessionRoot, processId, startedUtcTicks, mainHandle, tableHandle,
                documentNumber, supplierName, rowCount, deadlineUtcTicks);
            if (tableMode) {
                string leaf=System.IO.Path.GetFileName(root);
                if (leaf.StartsWith("unix-op-packet-",StringComparison.Ordinal)) {
                    traceKey=@"Local\"+leaf+"-trace";
                    using (var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(traceKey))
                    using (var state=map.CreateViewAccessor(0,40))
                    using (var self=System.Diagnostics.Process.GetCurrentProcess()) {
                        Mode=state.ReadInt32(0);
                        if (Mode<0 || Mode>3) throw new InvalidOperationException();
                        state.Write(4,state.ReadInt32(4)+1);
                        state.Write(8,self.Id);
                        state.Write(12,IntPtr.Size*8);
                    }
                    // Let the test hold a process query across both successful
                    // reads, delivery of the packet and normal child exit.
                    if (leaf.StartsWith("unix-op-packet-late-",StringComparison.Ordinal)) {
                        using (var ready=System.Threading.EventWaitHandle.OpenExisting(traceKey+"-ready"))
                        using (var start=System.Threading.EventWaitHandle.OpenExisting(traceKey+"-start")) {
                            ready.Set();
                            if (!start.WaitOne(30000)) throw new TimeoutException("synthetic start gate");
                        }
                    }
                }
                Reader=new BaselineReader(id,processId,startedUtcTicks,mainHandle,tableHandle,
                    documentNumber,supplierName,rowCount,deadlineUtcTicks,Inspect);
            }
        }

        private void Check(Guid sessionId, string sessionRoot, uint processId, long startedUtcTicks,
            long mainHandle, long tableHandle, string documentNumber, string supplierName, int rowCount,
            long deadlineUtcTicks) {
            if (disposed || sessionId != id || sessionRoot != root || processId != 5 || startedUtcTicks != 123 ||
                mainHandle != 42 || tableHandle != 43 || documentNumber != DocumentNumber ||
                supplierName != supplier || rowCount != (tableMode ? 500 : 1) || deadlineUtcTicks != deadline ||
                deadline <= DateTime.UtcNow.Ticks) throw new InvalidOperationException();
        }

        public void VerifyRequest(Guid sessionId, string sessionRoot, uint processId, long startedUtcTicks,
            long mainHandle, long tableHandle, string documentNumber, string supplierName, int rowCount,
            long deadlineUtcTicks) {
            Check(sessionId, sessionRoot, processId, startedUtcTicks, mainHandle, tableHandle,
                documentNumber, supplierName, rowCount, deadlineUtcTicks);
            if (verified || current!=null) throw new InvalidOperationException();
            current=this;
            verified = true;
        }

        private string packet;

        // Only the operation fault tests use this random temporary root.
        // Keep the normal synthetic owner and both independent views intact.
        internal void FirstReadCheckpoint(int position) {
            string leaf = System.IO.Path.GetFileName(root);
            if (!leaf.StartsWith("unix-op-fault-", StringComparison.Ordinal)) return;
            string key = @"Local\" + leaf;
            using (var map = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(key + "-state"))
            using (var state = map.CreateViewAccessor(0, 24))
            using (var ready = System.Threading.EventWaitHandle.OpenExisting(key + "-ready"))
            using (var release = System.Threading.EventWaitHandle.OpenExisting(key + "-release"))
            using (var self = System.Diagnostics.Process.GetCurrentProcess()) {
                state.Write(4, state.ReadInt32(4) + 1);
                state.Write(8, self.Id);
                state.Write(12, position);
                state.Write(16, 8 * IntPtr.Size);
                ready.Set();
                // Ignore cancellation inside this simulated external call. The
                // parent must retire the worker, even if the call never returns.
                if (!release.WaitOne(30000) || state.ReadInt32(0) != 1)
                    throw new TimeoutException("blocked synthetic baseline");
                var failure = new System.Runtime.InteropServices.COMException(
                    "synthetic-secret", unchecked((int)0x80010100));
                state.Write(20, failure.HResult);
                throw failure;
            }
        }

        public string ReadControl() {
            if (!verified || issued || disposed) throw new InvalidOperationException();
            issued = true;
            if (DocumentNumber == "rpc-status") throw GingerProductReadStoppedException.FixtureFailure();
            if (DocumentNumber == "rpc-text") throw new InvalidOperationException("0x80010100 synthetic-secret");
            if (DocumentNumber == "rpc-stdout") Console.OpenStandardOutput().WriteByte(32);
            if (DocumentNumber == "rpc-stderr") Console.OpenStandardError().WriteByte(32);
            if (DocumentNumber.StartsWith("rpc", StringComparison.Ordinal))
                throw new System.Runtime.InteropServices.COMException("synthetic-secret", unchecked((int)0x80010100));
            if (DocumentNumber == "stall") System.Threading.Thread.Sleep(60000);
            if (tableMode) throw new InvalidOperationException();
            return packet = "{\"ok\":\"" + (DocumentNumber == "unicode" ? "\uD800" : Label) + "\"}";
        }

        public void VerifyResponse(string packet, Guid sessionId, string sessionRoot, uint processId,
            long startedUtcTicks, long mainHandle, long tableHandle, string documentNumber, string supplierName,
            int rowCount, long deadlineUtcTicks) {
            if (!verified || consumed) throw new InvalidOperationException();
            if (tableMode) Reader.Consume(packet);
            else if (!issued || packet!=this.packet) throw new InvalidOperationException();
            consumed = true;
            Check(sessionId, sessionRoot, processId, startedUtcTicks, mainHandle, tableHandle,
                documentNumber, supplierName, rowCount, deadlineUtcTicks);
        }

        public void Dispose() {
            if (disposed || DocumentNumber == "dispose") throw new InvalidOperationException("synthetic-secret");
            disposed = true;
            if (Reader!=null) Reader.Discard();
            current=null;
            if (traceKey!=null) {
                using (var map=System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(traceKey))
                using (var state=map.CreateViewAccessor(0,40)) {
                    state.Write(16,pass);
                    state.Write(20,position);
                    state.Write(24,Values);
                    state.Write(28,encoded);
                    state.Write(32,state.ReadInt32(32)+1);
                    state.Write(36,released);
                }
            }
        }
    }
}
'@

function Read-GingerBaselinePacket([GingerMenuAccess+BaselineTabSession]$Session) {
    if(![GingerMenuAccess]::IsFixture){throw 'Wrong type'}
    switch -CaseSensitive ($Session.DocumentNumber) {
        'noise' { 'synthetic-secret' }
        'warning' { Write-Warning 'synthetic-secret' }
        'failed' { throw 'synthetic-secret' }
    }
    if ($null -ne $Session.Reader) {
        # INSERT_ENCODER
    } else {
        $Session.ReadControl()
    }
}

throw 'fixture trap'
