using FieldProbe.Drivers.Mitsubishi;
using FieldProbe.Drivers.Modbus;
using FieldProbe.Drivers.Omron;
using FieldProbe.Drivers.Siemens;

namespace FieldProbe.Tests;

/// <summary>Interpretação de endereços de cada protocolo (o que o usuário digita no campo Endereço).</summary>
public class AddressTests
{
    // ----- Modbus -----

    [Theory]
    [InlineData("HR:0", ModbusArea.HoldingRegister, 0)]
    [InlineData("ir:10", ModbusArea.InputRegister, 10)]
    [InlineData("CO:3", ModbusArea.Coil, 3)]
    [InlineData("DI:7", ModbusArea.DiscreteInput, 7)]
    [InlineData("40001", ModbusArea.HoldingRegister, 0)]
    [InlineData("30011", ModbusArea.InputRegister, 10)]
    [InlineData("00004", ModbusArea.Coil, 3)]
    [InlineData("10008", ModbusArea.DiscreteInput, 7)]
    public void Modbus_formatos_0_based_e_classico(string text, ModbusArea area, int offset)
    {
        var address = ModbusAddress.Parse(text);
        Assert.Equal(area, address.Area);
        Assert.Equal(offset, address.Offset);
    }

    [Theory]
    [InlineData("")]
    [InlineData("XX:1")]
    [InlineData("HR:70000")]
    [InlineData("abc")]
    public void Modbus_endereco_invalido_da_erro(string text)
    {
        Assert.Throws<FormatException>(() => ModbusAddress.Parse(text));
    }

    // ----- Siemens S7 -----

    [Fact]
    public void S7_bit_de_DB()
    {
        var a = S7Address.Parse("DB1.DBX0.3");
        Assert.Equal((1, 0, 3, 'X'), (a.Db, a.ByteOffset, a.Bit, a.Size));
        Assert.True(a.IsBit);
    }

    [Theory]
    [InlineData("DB1.DBD4", 1, 4, 'D')]
    [InlineData("DB12.DBW2", 12, 2, 'W')]
    [InlineData("db5.dbb10", 5, 10, 'B')]
    public void S7_palavras_de_DB(string text, int db, int offset, char size)
    {
        var a = S7Address.Parse(text);
        Assert.Equal((db, offset, size), (a.Db, a.ByteOffset, a.Size));
    }

    [Theory]
    [InlineData("DB1.DBX0")]      // bit sem o número do bit
    [InlineData("DB1.DBW0.1")]    // ".bit" só em endereços X
    [InlineData("XYZ")]
    public void S7_endereco_invalido_da_erro(string text)
    {
        Assert.Throws<FormatException>(() => S7Address.Parse(text));
    }

    // ----- Mitsubishi -----

    [Fact]
    public void Mitsubishi_registrador_e_bit_de_palavra()
    {
        var d = McAddress.Parse("D100", McSeries.QL);
        Assert.Equal(("D", 100, -1), (d.Device.Symbol, d.Number, d.Bit));

        var bit = McAddress.Parse("D100.5", McSeries.QL);
        Assert.Equal(5, bit.Bit);
    }

    [Fact]
    public void Mitsubishi_X_hexadecimal_no_Q_e_octal_no_iQF()
    {
        Assert.Equal(0x1F, McAddress.Parse("X1F", McSeries.QL).Number);
        Assert.Equal(15, McAddress.Parse("X17", McSeries.IqF).Number);
        Assert.Throws<FormatException>(() => McAddress.Parse("X18", McSeries.IqF));
    }

    [Fact]
    public void Mitsubishi_dispositivos_de_duas_letras_antes_das_de_uma()
    {
        Assert.Equal("SM", McAddress.Parse("SM400", McSeries.QL).Device.Symbol);
        Assert.Equal("SD", McAddress.Parse("SD203", McSeries.QL).Device.Symbol);
    }

    [Fact]
    public void Mitsubishi_bit_em_dispositivo_de_bit_da_erro()
    {
        Assert.Throws<FormatException>(() => McAddress.Parse("M10.1", McSeries.QL));
    }

    // ----- Omron -----

    [Fact]
    public void Omron_DM_com_bit()
    {
        var a = FinsAddress.Parse("D100.05");
        Assert.Equal(FinsAddress.Dm, a.Area);
        Assert.Equal((100, 5), (a.Word, a.Bit));
    }

    [Theory]
    [InlineData("100.00", "CIO", 100, 0)]
    [InlineData("CIO100", "CIO", 100, -1)]
    [InlineData("W10.03", "W", 10, 3)]
    [InlineData("H5", "H", 5, -1)]
    [InlineData("T0", "T", 0, -1)]
    public void Omron_areas(string text, string prefix, int word, int bit)
    {
        var a = FinsAddress.Parse(text);
        Assert.Equal((prefix, word, bit), (a.Area.Prefix, a.Word, a.Bit));
    }

    [Fact]
    public void Omron_contador_usa_deslocamento_0x8000()
    {
        Assert.Equal(0x8000 + 7, FinsAddress.Parse("C7").WireAddress);
    }

    [Theory]
    [InlineData("D40000")]   // além de D32767
    [InlineData("T0.01")]    // temporizador não tem bit
    [InlineData("D100.16")]  // bit vai de 00 a 15
    public void Omron_endereco_invalido_da_erro(string text)
    {
        Assert.Throws<FormatException>(() => FinsAddress.Parse(text));
    }
}
