using System.Diagnostics;

namespace FieldProbe.Core;

/// <summary>
/// Base comum: latência, estatísticas, eventos, subscription por polling e reconexão automática.
/// </summary>
public abstract class DriverBase : IProtocolDriver
{
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private DateTime _lastReconnectAttempt = DateTime.MinValue;
    private volatile string? _deviceFault;
    private DateTime _lastHealthCheck = DateTime.MinValue;
    private int _healthCheckRunning;

    protected ConnectionSettings? Settings { get; private set; }

    /// <summary>Falso quando o usuário desconectou; verdadeiro enquanto a sessão deve ser mantida.</summary>
    protected bool SessionRequested { get; private set; }

    /// <summary>Incrementado a cada (re)conexão; subscriptions nativas usam para se recriar.</summary>
    public int ConnectionGeneration { get; private set; }

    public abstract string ProtocolName { get; }

    public abstract bool IsConnected { get; }

    public DriverStatistics Statistics { get; } = new();

    public event EventHandler<RawFrame>? FrameLogged;

    public event EventHandler<string>? StatusChanged;

    protected virtual bool AutoReconnect => Settings?.GetBoolOption("AutoReconnect", true) ?? true;

    // ----- Implementação específica do protocolo -----

    protected abstract Task OpenAsync(ConnectionSettings settings, CancellationToken ct);

    protected abstract Task CloseAsync();

    public abstract Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default);

    protected abstract Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct);

    protected abstract Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct);

    // ----- Saúde do equipamento (CPU em STOP, falha grave) -----

    /// <summary>Verdadeiro se o driver sabe consultar o estado do equipamento.</summary>
    protected virtual bool SupportsHealthCheck => false;

    /// <summary>Intervalo entre consultas de estado (feitas em segundo plano, junto com as leituras).</summary>
    protected virtual TimeSpan HealthCheckInterval => TimeSpan.FromSeconds(5);

    /// <summary>Retorna a descrição da falha do equipamento, ou null se ele está rodando normalmente.</summary>
    protected virtual Task<string?> CheckDeviceHealthAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>
    /// Falha atual do equipamento: enquanto houver, as leituras continuam mas saem com qualidade Bad,
    /// porque os valores não são atualizados pelo programa (ex.: CPU em STOP).
    /// </summary>
    public string? DeviceFault => _deviceFault;

    private void SetDeviceFault(string? fault)
    {
        if (_deviceFault == fault) return;
        var previous = _deviceFault;
        _deviceFault = fault;
        if (fault is not null) OnStatus(R.F("Core.EquipamentoEmFalha", fault));
        else if (previous is not null) OnStatus(R.T("Core.EquipamentoVoltouARodarNormalmente"));
    }

    private void MaybeCheckHealth()
    {
        if (!SupportsHealthCheck || DateTime.UtcNow - _lastHealthCheck < HealthCheckInterval) return;
        if (Interlocked.Exchange(ref _healthCheckRunning, 1) == 1) return;
        _lastHealthCheck = DateTime.UtcNow;

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                SetDeviceFault(await CheckDeviceHealthAsync(cts.Token).ConfigureAwait(false));
            }
            catch
            {
                // Consulta de estado é best-effort: falha de comunicação já aparece nas leituras.
            }
            finally
            {
                Interlocked.Exchange(ref _healthCheckRunning, 0);
            }
        });
    }

    private void ResetHealth()
    {
        _deviceFault = null;
        _lastHealthCheck = DateTime.MinValue;
    }

    /// <summary>Descrição do endpoint para mensagens de status.</summary>
    protected virtual string Endpoint(ConnectionSettings s) => s.Port > 0 ? $"{s.Host}:{s.Port}" : s.Host;

    // ----- Conexão -----

    public async Task ConnectAsync(ConnectionSettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        SessionRequested = true;
        ResetHealth();
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SafeCloseAsync().ConfigureAwait(false);
            OnStatus(R.F("Core.ConectandoEm", Endpoint(settings)));
            await OpenAsync(settings, ct).ConfigureAwait(false);
            ConnectionGeneration++;
            OnStatus(R.F("Core.ConectadoEm", Endpoint(settings)));
        }
        catch
        {
            SessionRequested = false;
            await SafeCloseAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        SessionRequested = false;
        ResetHealth();
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await SafeCloseAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectLock.Release();
        }
        OnStatus(R.T("Core.Desconectado"));
    }

    /// <summary>Garante conexão ativa, reconectando (com intervalo mínimo) se a sessão caiu.</summary>
    protected async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (IsConnected) return;
        if (!SessionRequested || Settings is null) throw new InvalidOperationException(R.T("Core.NaoConectado"));
        if (!AutoReconnect) throw new InvalidOperationException(R.T("Core.ConexaoPerdidaReconexaoAutomaticaDesligada"));

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected) return;
            if (DateTime.Now - _lastReconnectAttempt < ReconnectInterval)
                throw new InvalidOperationException(R.T("Core.ConexaoPerdidaAguardandoNovaTentativa"));

            _lastReconnectAttempt = DateTime.Now;
            OnStatus(R.F("Core.ConexaoPerdidaReconectandoEm", Endpoint(Settings)));
            await SafeCloseAsync().ConfigureAwait(false);
            try
            {
                await OpenAsync(Settings, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                OnStatus(R.F("Core.FalhaNaReconexao", ErrorText.Of(ex)));
                throw;
            }
            ConnectionGeneration++;
            OnStatus(R.F("Core.ReconectadoEm", Endpoint(Settings)));
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task SafeCloseAsync()
    {
        try
        {
            await CloseAsync().ConfigureAwait(false);
        }
        catch
        {
            // Fechamento é best-effort.
        }
    }

    // ----- Leitura / escrita -----

    public async Task<TagValue> ReadAsync(TagAddress address, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
            MaybeCheckHealth();
            var value = await ReadCoreAsync(address, ct).ConfigureAwait(false);
            sw.Stop();
            Statistics.RecordSuccess(sw.Elapsed);
            var fault = _deviceFault;
            return fault is null
                ? new TagValue(address, value, Quality.Good, DateTime.Now, sw.Elapsed, null, value?.GetType().Name)
                : new TagValue(address, value, Quality.Bad, DateTime.Now, sw.Elapsed, fault, value?.GetType().Name, DeviceFault: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            Statistics.RecordError();
            return new TagValue(address, null, Quality.Bad, DateTime.Now, sw.Elapsed, ErrorText.Of(ex));
        }
    }

    public async Task WriteAsync(TagAddress address, object value, CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        await WriteCoreAsync(address, value, ct).ConfigureAwait(false);
        OnTrace(R.F("Core.EscritaOK", address.Address, value));
    }

    public virtual IDisposable Subscribe(TagAddress address, int intervalMs, Action<TagValue> onValue) =>
        new PollingSubscription(ct => ReadAsync(address, ct), intervalMs, onValue);

    // ----- Eventos -----

    protected void OnFrame(FrameDirection direction, byte[] data, string? description = null) =>
        FrameLogged?.Invoke(this, new RawFrame(DateTime.Now, direction, data, description));

    /// <summary>Registro descritivo (sem bytes) para protocolos cuja biblioteca não expõe o tráfego bruto.</summary>
    protected void OnTrace(string description, FrameDirection direction = FrameDirection.Info) =>
        FrameLogged?.Invoke(this, new RawFrame(DateTime.Now, direction, Array.Empty<byte>(), description));

    protected void OnStatus(string message) => StatusChanged?.Invoke(this, message);

    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
