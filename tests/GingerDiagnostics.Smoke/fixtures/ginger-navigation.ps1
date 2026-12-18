# The host must load only the type and packet function, never the navigation script.
throw 'fixture trap'

Add-Type -TypeDefinition @'
using System;

// Mirrors only the typed HRESULT produced by the native return-code guard.
public sealed class GingerProductReadStoppedException : InvalidOperationException {
    public GingerProductReadStoppedException() : base("synthetic-secret") {
        HResult=unchecked((int)0x80010100);
    }
}

public static class GingerMenuAccess {
    public static bool IsFixture { get { return true; } }
    public sealed class BaselineTabSession : IDisposable {
        private const string Label = "\u0422\u0435\u0441\u0442 \uD83C\uDF38";
        private readonly Guid id;
        private readonly string root, supplier;
        private readonly long deadline;
        private readonly bool tableMode;
        private bool verified, issued, consumed, disposed;
        public readonly string DocumentNumber;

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
            if (verified) throw new InvalidOperationException();
            verified = true;
        }

        private string packet;

        // Only the operation fault tests use this random temporary root.
        // Keep the normal synthetic owner and both independent views intact.
        private void FirstReadCheckpoint(int position) {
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

        private object[] ReadRows(bool second, out object source) {
            var rows = new object[500];
            int selected = second && DocumentNumber == "switched" ? 252 : 251;
            source = null;
            for (int position = 1; position <= rows.Length; position++) {
                var row = new {
                    TableHandle = 43, ObservedRowPosition = position, DocumentNumber = DocumentNumber,
                    Supplier = supplier, Title = Label + "-" + position,
                    PriceText = second && DocumentNumber == "changed" && position == 500 ? "2" : "1",
                    LinkedProductText = "fixture",
                    IdentityVerified = false, CanMatch = false
                };
                if (position == selected) source = row;
                rows[position - 1] = new { Observation = row, Selected = position == selected };
                if (!second && position == 325) FirstReadCheckpoint(position);
            }
            return rows;
        }

        public string Read(Func<object,string> encode) {
            if (!verified || issued || disposed) throw new InvalidOperationException();
            issued = true;
            if (DocumentNumber == "rpc-status") throw new GingerProductReadStoppedException();
            if (DocumentNumber == "rpc-text") throw new InvalidOperationException("0x80010100 synthetic-secret");
            if (DocumentNumber == "rpc-stdout") Console.OpenStandardOutput().WriteByte(32);
            if (DocumentNumber == "rpc-stderr") Console.OpenStandardError().WriteByte(32);
            if (DocumentNumber.StartsWith("rpc", StringComparison.Ordinal))
                throw new System.Runtime.InteropServices.COMException("synthetic-secret", unchecked((int)0x80010100));
            if (DocumentNumber == "stall") System.Threading.Thread.Sleep(60000);
            if (!tableMode)
                return packet = "{\"ok\":\"" + (DocumentNumber == "unicode" ? "\uD800" : Label) + "\"}";
            object firstSource, source;
            var first = ReadRows(false, out firstSource);
            var rows = ReadRows(true, out source);
            if (first.Length != rows.Length) throw new InvalidOperationException();
            // Anonymous types compare all properties by value, including the
            // nested observation and selection flag. Publish only the second read.
            for (int i = 0; i < rows.Length; i++)
                if (!Object.Equals(first[i], rows[i])) throw new InvalidOperationException();
            if (source == null || !Object.Equals(firstSource, source)) throw new InvalidOperationException();
            return packet = encode(new {
                sessionId = id.ToString("N"), processId = 5, started = 123, mainHandle = 42,
                snapshot = new { Rows = rows, Source = source, CanMatch = false, CanWrite = false }
            });
        }

        public void VerifyResponse(string packet, Guid sessionId, string sessionRoot, uint processId,
            long startedUtcTicks, long mainHandle, long tableHandle, string documentNumber, string supplierName,
            int rowCount, long deadlineUtcTicks) {
            if (!issued || consumed || packet != this.packet) throw new InvalidOperationException();
            consumed = true;
            Check(sessionId, sessionRoot, processId, startedUtcTicks, mainHandle, tableHandle,
                documentNumber, supplierName, rowCount, deadlineUtcTicks);
        }

        public void Dispose() {
            if (disposed || DocumentNumber == "dispose") throw new InvalidOperationException("synthetic-secret");
            disposed = true;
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
    $Session.Read([Func[object,string]]{
        param($payload)
        Microsoft.PowerShell.Utility\ConvertTo-Json -InputObject $payload -Depth 10 -Compress
    })
}

throw 'fixture trap'
