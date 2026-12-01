using System.Globalization;
using FieldProbe.Core;
using FieldProbe.Drivers.Modbus;
using FieldProbe.Drivers.Omron;

namespace FieldProbe.Tests;

/// <summary>
/// Language switching of the Core and driver texts. The culture is global (Text.Culture), so these tests
/// do not run in parallel with the others that depend on it.
/// </summary>
[Collection(nameof(LanguageTests))]
public class LanguageTests : IDisposable
{
    public void Dispose() => Text.SetCulture(new CultureInfo("pt-BR"));

    [Fact]
    public void Mensagem_de_erro_do_driver_segue_o_idioma()
    {
        Text.SetCulture(new CultureInfo("pt-BR"));
        Assert.Contains("inválido", Assert.Throws<FormatException>(() => ModbusAddress.Parse("XX:1")).Message);

        Text.SetCulture(new CultureInfo("en"));
        Assert.Contains("Invalid prefix", Assert.Throws<FormatException>(() => ModbusAddress.Parse("XX:1")).Message);
    }

    [Fact]
    public void Area_Omron_traduz_na_leitura_e_continua_igual_ao_trocar_o_idioma()
    {
        Text.SetCulture(new CultureInfo("pt-BR"));
        var area = FinsAddress.Parse("D100").Area;
        Assert.Equal("Memória de dados (DM)", area.Description);

        Text.SetCulture(new CultureInfo("en"));
        Assert.Equal("Data memory (DM)", area.Description);
        Assert.Equal(FinsAddress.Dm, area); // comparing areas does not depend on the language
    }

    [Fact]
    public void Erro_de_rede_do_Windows_sai_no_idioma_do_app_mantendo_o_contexto()
    {
        // The SocketException message comes from Windows, in the system language (not the app's)
        var socket = new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused);
        var wrapped = new IOException($"Connection lost: {socket.Message}", socket);

        Text.SetCulture(new CultureInfo("en"));
        var en = ErrorText.Of(wrapped);
        Assert.StartsWith("Connection lost: ", en);                  // driver context kept
        Assert.Contains("connection refused", en);                   // Windows part translated
        Assert.DoesNotContain(socket.Message, en);
        Assert.Equal(ErrorText.Describe(System.Net.Sockets.SocketError.ConnectionRefused), ErrorText.OfBase(wrapped));

        Text.SetCulture(new CultureInfo("pt-BR"));
        Assert.Contains("conexão recusada", ErrorText.Of(wrapped));

        // Non-network error: original message
        Assert.Equal("outro erro", ErrorText.Of(new InvalidOperationException("outro erro")));
    }

    [Fact]
    public void Registro_de_protocolos_e_recriado_na_troca_de_idioma()
    {
        DriverRegistry.Register(ModbusDrivers.All);

        Text.SetCulture(new CultureInfo("pt-BR"));
        Assert.Equal("Endereço IP", DriverRegistry.Get(ModbusDrivers.TcpName).HostLabel);

        Text.SetCulture(new CultureInfo("en"));
        Assert.Equal("IP address", DriverRegistry.Get(ModbusDrivers.TcpName).HostLabel);
    }
}
