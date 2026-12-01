using FieldProbe.Core;
using FieldProbe.Drivers.EtherNetIP;

namespace FieldProbe.Tests;

public class EtherNetIpTests
{
    [Theory]
    [InlineData((ushort)0x00CA, DataType.Float32)] // REAL: mesmo tamanho do DINT, só o código distingue
    [InlineData((ushort)0x00C4, DataType.Int32)]   // DINT
    [InlineData((ushort)0x00CB, DataType.Float64)] // LREAL
    [InlineData((ushort)0x00C5, DataType.Int64)]   // LINT
    [InlineData((ushort)0x00C8, DataType.UInt32)]  // UDINT
    [InlineData((ushort)0x00C1, DataType.Bool)]
    [InlineData((ushort)0x00C2, DataType.Auto)]    // SINT: decidido pelo tamanho
    [InlineData((ushort)0x20CA, DataType.Float32)] // REAL em array (bits altos de dimensão)
    public void Tipo_CIP_vira_o_tipo_do_FieldProbe(ushort code, DataType expected) =>
        Assert.Equal(expected, EtherNetIpDriver.FromCipType(code));
}
