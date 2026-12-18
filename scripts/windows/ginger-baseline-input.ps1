# Definition only. The caller owns the stream and enforces the process timeout.
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

public sealed class GingerBaselineInput {
    private const int HeaderSize=64, DigestSize=32;
    private static readonly int[] FieldLimits={4096,2048,2048};
    private const int MaxFrameSize=HeaderSize+3*2+4096+2048+2048+DigestSize;
    private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    private static int attempted;

    public Guid SessionId { get; private set; }
    public string SessionRoot { get; private set; }
    public uint ProcessId { get; private set; }
    public long StartedUtcTicks { get; private set; }
    public long MainHandle { get; private set; }
    public long TableHandle { get; private set; }
    public string DocumentNumber { get; private set; }
    public string SupplierName { get; private set; }
    public int RowCount { get; private set; }
    public long DeadlineUtcTicks { get; private set; }

    private GingerBaselineInput() {}
    private static InvalidDataException Invalid() {
        return new InvalidDataException("Invalid Ginger baseline input");
    }

    private static int Fill(Stream stream,byte[] buffer,int offset,int size) {
        int end=offset+size;
        if(end>MaxFrameSize)throw Invalid();
        while(offset<end) {
            int n=stream.Read(buffer,offset,end-offset);
            if(n<=0 || n>end-offset)throw Invalid();
            offset+=n;
        }
        return end;
    }

    public static GingerBaselineInput Read(Stream stream) {
        if(Interlocked.Exchange(ref attempted,1)!=0)throw Invalid();
        byte[] buffer=new byte[MaxFrameSize+1];
        try {
            if(stream==null || !stream.CanRead)throw Invalid();
            int end=Fill(stream,buffer,0,HeaderSize);
            foreach(int limit in FieldLimits) {
                end=Fill(stream,buffer,end,2);
                int size=buffer[end-2] | (buffer[end-1]<<8);
                if(size<1 || size>limit)throw Invalid();
                end=Fill(stream,buffer,end,size);
            }
            end=Fill(stream,buffer,end,DigestSize);
            // The input is one frame, never a sequence. Probe at most one extra byte.
            if(stream.Read(buffer,end,1)!=0)throw Invalid();
            return Decode(buffer,end);
        } catch {
            // A stream implementation may include input data in its own exceptions.
            throw Invalid();
        } finally { Array.Clear(buffer,0,buffer.Length); }
    }

    // Test seam for independent synthetic frames. It cannot reset the process gate.
    internal static GingerBaselineInput Parse(byte[] bytes) {
        return Decode(bytes,bytes==null ? 0 : bytes.Length);
    }

    private static GingerBaselineInput Decode(byte[] bytes,int count) {
        try {
            if(count<HeaderSize+3*2+DigestSize || count>MaxFrameSize)throw Invalid();
            int payload=count-DigestSize;
            using(var sha=SHA256.Create()) {
                byte[] hash=sha.ComputeHash(bytes,0,payload);
                int difference=0;
                for(int i=0;i<DigestSize;i++)difference|=hash[i]^bytes[payload+i];
                if(difference!=0)throw Invalid();
            }
            // BinaryReader reads signed integers and length prefixes little-endian.
            using(var reader=new BinaryReader(new MemoryStream(bytes,0,payload,false))) {
                if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="UNIXGB01")throw Invalid();
                var input=new GingerBaselineInput();
                input.SessionId=new Guid(reader.ReadBytes(16));
                int pid=reader.ReadInt32();
                input.StartedUtcTicks=reader.ReadInt64();
                input.MainHandle=reader.ReadInt64();
                input.TableHandle=reader.ReadInt64();
                input.RowCount=reader.ReadInt32();
                input.DeadlineUtcTicks=reader.ReadInt64();
                if(input.SessionId==Guid.Empty || pid<=0 || input.RowCount<1 || input.RowCount>500 ||
                   input.MainHandle<=0 || input.TableHandle<=0 || input.MainHandle==input.TableHandle ||
                   (IntPtr.Size==4 && (input.MainHandle>Int32.MaxValue || input.TableHandle>Int32.MaxValue)))
                    throw Invalid();
                input.ProcessId=(uint)pid;
                input.SessionRoot=ReadText(reader,FieldLimits[0],1024);
                CheckRoot(input.SessionRoot);
                input.DocumentNumber=ReadText(reader,FieldLimits[1],512);
                input.SupplierName=ReadText(reader,FieldLimits[2],512);
                if(reader.BaseStream.Position!=payload)throw Invalid();
                long now=DateTime.UtcNow.Ticks;
                if(input.StartedUtcTicks<=0 || input.StartedUtcTicks>now ||
                   input.DeadlineUtcTicks<=now || input.DeadlineUtcTicks>DateTime.MaxValue.Ticks)throw Invalid();
                return input;
            }
        } catch {
            // In particular, never propagate a decoder error containing raw bytes.
            throw Invalid();
        }
    }

    private static string ReadText(BinaryReader reader,int maxBytes,int maxChars) {
        int length=reader.ReadUInt16();
        if(length<1 || length>maxBytes || length>reader.BaseStream.Length-reader.BaseStream.Position)
            throw Invalid();
        string value=Utf8.GetString(reader.ReadBytes(length));
        if(value.Length>maxChars || String.IsNullOrWhiteSpace(value) ||
           String.Equals(value.Trim(),"(null)",StringComparison.OrdinalIgnoreCase))throw Invalid();
        foreach(char c in value) {
            if(Char.IsControl(c) || c=='\uFEFF' || c=='\u2028' || c=='\u2029')throw Invalid();
        }
        return value;
    }

    // Lexical validation only. Drive type and directory identity belong to the lease.
    private static void CheckRoot(string path) {
        if(path.Length<4 || !((path[0]>='A' && path[0]<='Z') || (path[0]>='a' && path[0]<='z')) ||
           path[1]!=':' || path[2]!='\\' || path.IndexOfAny(@"<>:""/|?*".ToCharArray(),2)>=0)
            throw Invalid();
        foreach(string part in path.Substring(3).Split('\\')) {
            if(part.Length==0 || part[part.Length-1]=='.' || part[part.Length-1]==' ' ||
               Regex.IsMatch(part,@"^(?:CON|NUL|AUX|PRN|COM[1-9\u00B9\u00B2\u00B3]|LPT[1-9\u00B9\u00B2\u00B3]|CONIN\$|CONOUT\$) *(?:\.|$)",
                   RegexOptions.CultureInvariant|RegexOptions.IgnoreCase))throw Invalid();
        }
    }
}
'@
