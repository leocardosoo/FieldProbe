using System.Globalization;
using FieldProbe.Core;
using FieldProbe.Drivers.Modbus;
using FieldProbe.Drivers.Omron;

namespace FieldProbe.Tests;

/// <summary>
/// Troca de idioma dos textos do Core e dos drivers. A cultura é global (Text.Culture), então estes testes
/// não rodam em paralelo com os outros que dependem dela.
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
        Assert.Equal(FinsAddress.Dm, area); // a comparação entre áreas não depende do idioma
    }

    [Fact]
    public void Erro_de_rede_do_Windows_sai_no_idioma_do_app_mantendo_o_contexto()
    {
        // A mensagem da SocketException vem do Windows, no idioma do sistema (não do app)
        var socket = new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused);
        var wrapped = new IOException($"Connection lost: {socket.Message}", socket);

        Text.SetCulture(new CultureInfo("en"));
        var en = ErrorText.Of(wrapped);
        Assert.StartsWith("Connection lost: ", en);                  // contexto do driver mantido
        Assert.Contains("connection refused", en);                   // trecho do Windows traduzido
        Assert.DoesNotContain(socket.Message, en);
        Assert.Equal(ErrorText.Describe(System.Net.Sockets.SocketError.ConnectionRefused), ErrorText.OfBase(wrapped));

        Text.SetCulture(new CultureInfo("pt-BR"));
        Assert.Contains("conexão recusada", ErrorText.Of(wrapped));

        // Erro que não é de rede: mensagem original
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
