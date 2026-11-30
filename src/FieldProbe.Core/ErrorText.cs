using System.Net.Sockets;

namespace FieldProbe.Core;

/// <summary>
/// Mensagem de erro para mostrar ao usuário.
/// Erros de rede (SocketException) trazem o texto do próprio Windows, no idioma do sistema e não no do app
/// (ex.: "Nenhuma conexão pôde ser feita porque a máquina de destino as recusou ativamente." com o app em inglês).
/// Aqui esse trecho é trocado por um texto do FieldProbe, pelo código do erro, no idioma atual; o resto da mensagem
/// (o contexto que o driver acrescentou) é mantido. Use no lugar de <c>ex.Message</c> sempre que a mensagem for exibida.
/// </summary>
public static class ErrorText
{
    /// <summary>Equivalente a <c>ex.Message</c>, com os erros de rede do Windows no idioma do app.</summary>
    public static string Of(Exception ex) => Translate(ex, ex.Message);

    /// <summary>Equivalente a <c>ex.GetBaseException().Message</c>, com os erros de rede do Windows no idioma do app.</summary>
    public static string OfBase(Exception ex) => Translate(ex, ex.GetBaseException().Message);

    private static string Translate(Exception ex, string message)
    {
        var socket = FindSocketException(ex);
        if (socket is null || string.IsNullOrEmpty(socket.Message)) return message;
        var ours = Describe(socket.SocketErrorCode);
        return message.Contains(socket.Message, StringComparison.Ordinal)
            ? message.Replace(socket.Message, ours, StringComparison.Ordinal)
            : message;
    }

    private static SocketException? FindSocketException(Exception? ex)
    {
        for (var depth = 0; ex is not null && depth < 10; depth++)
        {
            if (ex is SocketException socket) return socket;
            if (ex is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                    if (FindSocketException(inner) is { } found) return found;
                return null;
            }
            ex = ex.InnerException;
        }
        return null;
    }

    public static string Describe(SocketError code) => code switch
    {
        SocketError.ConnectionRefused => R.T("Core.Net.ConnectionRefused"),
        SocketError.TimedOut => R.T("Core.Net.TimedOut"),
        SocketError.HostUnreachable => R.T("Core.Net.HostUnreachable"),
        SocketError.NetworkUnreachable => R.T("Core.Net.NetworkUnreachable"),
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => R.T("Core.Net.HostNotFound"),
        SocketError.ConnectionReset => R.T("Core.Net.ConnectionReset"),
        SocketError.ConnectionAborted => R.T("Core.Net.ConnectionAborted"),
        SocketError.NetworkDown => R.T("Core.Net.NetworkDown"),
        SocketError.AddressAlreadyInUse => R.T("Core.Net.AddressInUse"),
        SocketError.AddressNotAvailable => R.T("Core.Net.AddressNotAvailable"),
        SocketError.AccessDenied => R.T("Core.Net.AccessDenied"),
        SocketError.Shutdown or SocketError.NotConnected => R.T("Core.Net.NotConnected"),
        _ => R.F("Core.Net.Other", code, (int)code)
    };
}
