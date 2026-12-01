using System.Diagnostics;

namespace FieldProbe.Core;

/// <summary>
/// Common base: latency, statistics, events, polling subscription and automatic reconnection.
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

    /// <summary>False when the user disconnected; true while the session should be kept.</summary>
    protected bool SessionRequested { get; private set; }

    /// <summary>Incremented on every (re)connection; native subscriptions use it to recreate themselves.</summary>
    public int ConnectionGeneration { get; private set; }

    public abstract string ProtocolName { get; }

    public abstract bool IsConnected { get; }

    public DriverStatistics Statistics { get; } = new();

    public event EventHandler<RawFrame>? FrameLogged;

    public event EventHandler<string>? StatusChanged;

    protected virtual bool AutoReconnect => Settings?.GetBoolOption("AutoReconnect", true) ?? true;

    // ----- Protocol-specific implementation -----

    protected abstract Task OpenAsync(ConnectionSettings settings, CancellationToken ct);

    protected abstract Task CloseAsync();

    public abstract Task<IReadOnlyList<TagNode>> BrowseAsync(TagNode? parent = null, CancellationToken ct = default);

    protected abstract Task<object?> ReadCoreAsync(TagAddress address, CancellationToken ct);

    protected abstract Task WriteCoreAsync(TagAddress address, object value, CancellationToken ct);

    // ----- Device health (CPU in STOP, major fault) -----

    /// <summary>True if the driver can query the device state.</summary>
    protected virtual bool SupportsHealthCheck => false;

    /// <summary>Interval between state queries (done in the background, along with the reads).</summary>
    protected virtual TimeSpan HealthCheckInterval => TimeSpan.FromSeconds(5);

    /// <summary>Returns the description of the device fault, or null if it is running normally.</summary>
    protected virtual Task<string?> CheckDeviceHealthAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>
    /// Current device fault: while there is one, reads go on but come out with Bad quality,
    /// because the values are not being updated by the program (e.g. CPU in STOP).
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
                // The state query is best-effort: a communication failure already shows up in the reads.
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

    /// <summary>Endpoint description for status messages.</summary>
    protected virtual string Endpoint(ConnectionSettings s) => s.Port > 0 ? $"{s.Host}:{s.Port}" : s.Host;

    // ----- Connection -----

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

    /// <summary>Ensures an active connection, reconnecting (with a minimum interval) if the session dropped.</summary>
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
            // Closing is best-effort.
        }
    }

    // ----- Read / write -----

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

    /// <summary>Descriptive record (no bytes) for protocols whose library does not expose the raw traffic.</summary>
    protected void OnTrace(string description, FrameDirection direction = FrameDirection.Info) =>
        FrameLogged?.Invoke(this, new RawFrame(DateTime.Now, direction, Array.Empty<byte>(), description));

    protected void OnStatus(string message) => StatusChanged?.Invoke(this, message);

    public virtual async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
