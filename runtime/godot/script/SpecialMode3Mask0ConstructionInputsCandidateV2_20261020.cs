// SOURCE-ONLY private construction-input proposal; UNCOMPILED/UNEXECUTED.
// No original table or executable payload is embedded. Math.Sin reproducibility
// on .NET is UNTESTED; a digest mismatch refuses rather than changing the table.
// This helper neither constructs an owner nor reads/uses a random stream.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Security.Cryptography;

public sealed class SpecialMode3Mask0ConstructionInputsCandidateV2_20261020
{
    public const string DriftSha256="14263a2bfb2bc3dd1906e46baeebfeacb34ba005d3de661381ab8750629e0588";
    public const string Zero400Sha256="f85f2c34eb2843d2aa5951ee6e8e76985655b2e3ae2cbdd76bdfd654ecf19997";
    public const string FrozenModelSha256="07654305d397503bf7bde7e9f841eb660a11b033c072634cb7e2dc6ab7e7ac80";
    public const ushort ControlledFpcw=0x037f;
    public const int RecordCount=400,RecordBytes=40,DriftCount=256;

    public sealed class OperandIdentity
    {
        public int Address { get; }
        public int Width { get; }
        public string IeeeType { get; }
        public string Sha256 { get; }
        internal OperandIdentity(int address,int width,string type,string sha)
        {Address=address;Width=width;IeeeType=type;Sha256=sha;}
    }

    private static readonly OperandIdentity[] ExpectedOperands=
    {
        new OperandIdentity(0x49f628,8,"binary64","5d39fb0c9ed2b5c26abe8098a3612a5f93d412f4cdedb1b5cdc207df28c8c999"),
        new OperandIdentity(0x49f560,8,"binary64","24b1f4ef66b650ff816e519b01742ff1753733d36e1b4c3e3b52743168915b1f"),
        new OperandIdentity(0x49f5c0,8,"binary64","68b60b1aa7693afedf6e83261ef608190ed91db474cf4806a0a5773599073163"),
        new OperandIdentity(0x49f09c,4,"binary32","e9f6aad00c88fd2ff3726d0bd94258482dd4fe168e22b4e1266b31e2e5e4c3d3")
    };
    private readonly byte[] zero400,drift;
    private readonly Dictionary<int,byte[]> constants;

    private SpecialMode3Mask0ConstructionInputsCandidateV2_20261020(
        byte[] generatedZero,byte[] generatedDrift,Dictionary<int,byte[]> generatedConstants)
    {
        Need(generatedZero!=null&&generatedZero.Length==RecordCount*RecordBytes,"Exactly zero400 bytes");
        foreach(byte value in generatedZero)Need(value==0,"All initial particle bytes must be zero");
        Need(Hash(generatedZero)==Zero400Sha256,"Generated zero400 digest mismatch");
        Need(generatedDrift!=null&&generatedDrift.Length==DriftCount*2,"Exactly256 little-endian Int16 drift values");
        Need(Hash(generatedDrift)==DriftSha256,"Generated Math.Sin drift digest mismatch; no fallback table");
        Need(generatedConstants!=null&&generatedConstants.Count==ExpectedOperands.Length,"Exactly four typed operand addresses");
        foreach(OperandIdentity identity in ExpectedOperands)
        {
            Need((identity.Width==8&&identity.IeeeType=="binary64")||
                 (identity.Width==4&&identity.IeeeType=="binary32"),"Explicit IEEE type and byte width");
            Need(generatedConstants.TryGetValue(identity.Address,out byte[] raw)&&raw!=null,
                 "Required fixed typed operand address");
            Need(raw.Length==identity.Width&&Hash(raw)==identity.Sha256,"Generated typed operand digest mismatch");
        }
        // No generated buffer escapes before every identity has passed.
        zero400=(byte[])generatedZero.Clone();drift=(byte[])generatedDrift.Clone();
        constants=CopyConstants(generatedConstants);
    }

    public static SpecialMode3Mask0ConstructionInputsCandidateV2_20261020 CreateValidated()
    {
        byte[] zero=new byte[RecordCount*RecordBytes];
        byte[] generatedDrift=new byte[DriftCount*2];
        for(int i=0;i<DriftCount;i++)
        {
            // Keep the declared operation order: sin((i*pi)/128)*4096, then
            // truncate toward zero. No symmetry/table repair is permitted.
            double value=Math.Sin((i*Math.PI)/128.0)*4096.0;
            Need(double.IsFinite(value)&&value>=-4096.0&&value<=4096.0,"Finite bounded mathematical drift");
            short sample=checked((short)Math.Truncate(value));
            BinaryPrimitives.WriteInt16LittleEndian(generatedDrift.AsSpan(2*i,2),sample);
        }
        var generatedConstants=new Dictionary<int,byte[]>
        {
            {0x49f628,Pack64(1.0/4096.0)},
            {0x49f560,Pack64(10.0)},
            {0x49f5c0,Pack64(40.0)},
            {0x49f09c,Pack32(720.0f)}
        };
        return new SpecialMode3Mask0ConstructionInputsCandidateV2_20261020(zero,generatedDrift,generatedConstants);
    }

    // Each call returns independent buffers. Editing returned arrays cannot
    // alter this validated bundle or another future owner's input buffers.
    public byte[] Zero400=>(byte[])zero400.Clone();
    public byte[] Drift=>(byte[])drift.Clone();
    public IReadOnlyDictionary<int,byte[]> Constants=>
        new ReadOnlyDictionary<int,byte[]>(CopyConstants(constants));
    public IReadOnlyList<OperandIdentity> TypedOperands=>
        new ReadOnlyCollection<OperandIdentity>((OperandIdentity[])ExpectedOperands.Clone());
    public ushort Fpcw=>ControlledFpcw;
    public bool DotNetGenerationNumericallyAccepted=>false;
    public bool RuntimeIntegrationOrRenderingAccepted=>false;

    private static Dictionary<int,byte[]> CopyConstants(IReadOnlyDictionary<int,byte[]> source)
    {
        var copy=new Dictionary<int,byte[]>();
        foreach(var item in source)copy.Add(item.Key,(byte[])item.Value.Clone());
        return copy;
    }
    private static byte[] Pack64(double value)
    {
        byte[] raw=new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(raw,BitConverter.DoubleToInt64Bits(value));
        return raw;
    }
    private static byte[] Pack32(float value)
    {
        byte[] raw=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(raw,BitConverter.SingleToInt32Bits(value));
        return raw;
    }
    private static string Hash(byte[] raw)=>Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    private static void Need(bool condition,string message)
    {if(!condition)throw new InvalidOperationException(message);}
}
