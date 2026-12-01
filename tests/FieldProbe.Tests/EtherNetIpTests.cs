using FieldProbe.Core;
using FieldProbe.Drivers.EtherNetIP;

namespace FieldProbe.Tests;

public class EtherNetIpTests
{
    [Theory]
    [InlineData((ushort)0x00CA, DataType.Float32)] // REAL: same size as DINT, only the code tells them apart
    [InlineData((ushort)0x00C4, DataType.Int32)]   // DINT
    [InlineData((ushort)0x00CB, DataType.Float64)] // LREAL
    [InlineData((ushort)0x00C5, DataType.Int64)]   // LINT
    [InlineData((ushort)0x00C8, DataType.UInt32)]  // UDINT
    [InlineData((ushort)0x00C1, DataType.Bool)]
    [InlineData((ushort)0x00C2, DataType.Auto)]    // SINT: decided by size
    [InlineData((ushort)0x20CA, DataType.Float32)] // REAL in an array (high dimension bits)
    public void Tipo_CIP_vira_o_tipo_do_FieldProbe(ushort code, DataType expected) =>
        Assert.Equal(expected, EtherNetIpDriver.FromCipType(code));
}
