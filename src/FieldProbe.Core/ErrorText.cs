using System.Net.Sockets;

namespace FieldProbe.Core;

/// <summary>
/// Error message to show to the user.
/// Network errors (SocketException) carry Windows' own text, in the system language rather than the app's
/// (e.g. "Nenhuma conexão pôde ser feita porque a máquina de destino as recusou ativamente." with the app in English).
/// Here that part is replaced by a FieldProbe text, based on the error code, in the current language; the rest of the message
/// (the context the driver added) is kept. Use it instead of <c>ex.Message</c> whenever the message is displayed.
/// </summary>
public static class ErrorText
{
    /// <summary>Equivalent to <c>ex.Message</c>, with Windows network errors in the app language.</summary>
    public static string Of(Exception ex) => Translate(ex, ex.Message);

    /// <summary>Equivalent to <c>ex.GetBaseException().Message</c>, with Windows network errors in the app language.</summary>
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
