using FieldProbe.Core;
using FieldProbe.Core.Codec;

namespace FieldProbe.Tests;

/// <summary>Conversão de valores entre registradores de 16 bits e tipos (base de todos os drivers de registrador).</summary>
public class ValueCodecTests
{
    [Theory]
    [InlineData(ByteOrder.ABCD, new ushort[] { 0x3FC0, 0x0000 })]
    [InlineData(ByteOrder.CDAB, new ushort[] { 0x0000, 0x3FC0 })]
    public void Float32_vai_para_registradores_na_ordem_certa(ByteOrder order, ushort[] expected)
    {
        Assert.Equal(expected, ValueCodec.ToRegisters(1.5f, DataType.Float32, order));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD)]
    [InlineData(ByteOrder.CDAB)]
    [InlineData(ByteOrder.BADC)]
    [InlineData(ByteOrder.DCBA)]
    public void Float32_ida_e_volta_em_todas_as_ordens(ByteOrder order)
    {
        var registers = ValueCodec.ToRegisters(72.4f, DataType.Float32, order);
        var back = Convert.ToDouble(ValueCodec.FromRegisters(registers, DataType.Float32, order));
        Assert.Equal(72.4, back, 4);
    }

    [Fact]
    public void Int32_negativo_ABCD_igual_ao_simulador()
    {
        // tools/modbus_sim.py: IR:6-7 = Int32 -123456 em ABCD
        var registers = ValueCodec.ToRegisters(-123456, DataType.Int32, ByteOrder.ABCD);
        Assert.Equal(new ushort[] { 0xFFFE, 0x1DC0 }, registers);
        Assert.Equal(-123456, Convert.ToInt32(ValueCodec.FromRegisters(registers, DataType.Int32, ByteOrder.ABCD)));
    }

    [Theory]
    [InlineData(DataType.UInt16, 1)]
    [InlineData(DataType.Int32, 2)]
    [InlineData(DataType.Float32, 2)]
    [InlineData(DataType.Float64, 4)]
    public void Quantidade_de_registradores_por_tipo(DataType type, int expected)
    {
        Assert.Equal(expected, ValueCodec.RegisterCount(type));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("on", true)]
    [InlineData("sim", true)]
    [InlineData("yes", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("off", false)]
    [InlineData("não", false)]
    [InlineData("nao", false)]
    [InlineData("no", false)]
    public void Bool_aceita_as_formas_dos_dois_idiomas(string text, bool expected)
    {
        Assert.Equal(expected, ValueCodec.ParseBool(text));
    }
}
