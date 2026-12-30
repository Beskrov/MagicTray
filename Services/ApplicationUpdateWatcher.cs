namespace MagicTray;

/// <summary>
/// Фоновая проверка новой версии приложения. Окно драйверов узнаёт об
/// обновлении только пока открыто, а значок в трее должен показывать точку
/// и без него, поэтому найденное обновление хранится здесь: и значок, и меню,
/// и окно берут его из одного места.
/// </summary>
internal sealed class ApplicationUpdateWatcher : IDisposable
{
    // Первая проверка выполняется мягко вскоре после старта: даёт сети проснуться
    // после входа в Windows, а далее повторяется раз в 24 часа.
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private static readonly TimeSpan FailedCheckBackoff = TimeSpan.FromMinutes(15);

    private static readonly Lock Gate = new();
    private static ApplicationUpdate? _available;
    private static DateTime _lastCheckedUtc = DateTime.MinValue;
    private static DateTime _lastFailedCheckUtc = DateTime.MinValue;
    private static int _staleCheckInFlight;

    /// <summary>Необязательный хук для юнит-тестов автопроверки (в продакшене null).</summary>
    internal static Func<CancellationToken, Task<ApplicationUpdateCheck?>>? CheckOverrideForTests;

    /// <summary>Сообщает, что найденное обновление появилось или сменилось.</summary>
    internal static event Action? Changed;

    /// <summary>Доступное обновление приложения или null, если его нет.</summary>
    internal static ApplicationUpdate? Available
    {
        get { lock (Gate) return _available; }
    }

    /// <summary>Время последней успешной проверки обновлений (UTC) — общее для фона, окна драйверов и Мастера.</summary>
    internal static DateTime LastCheckedUtc
    {
        get { lock (Gate) return _lastCheckedUtc; }
    }

    internal static void ResetStateForTests()
    {
        lock (Gate)
        {
            _available = null;
            _lastCheckedUtc = DateTime.MinValue;
            _lastFailedCheckUtc = DateTime.MinValue;
        }
        Interlocked.Exchange(ref _staleCheckInFlight, 0);
        CheckOverrideForTests = null;
    }

    /// <summary>
    /// Запоминает результат проверки. Вызывается и отсюда, и из окна драйверов:
    /// проверка там свежее фоновой, поэтому её результат тоже гасит или
    /// зажигает точку на значке.
    /// </summary>
    internal static void Publish(ApplicationUpdate? update)
    {
        bool changed;
        lock (Gate)
        {
            _lastCheckedUtc = DateTime.UtcNow;
            _lastFailedCheckUtc = DateTime.MinValue;
            changed = _available?.Version != update?.Version;
            if (changed)
                _available = update;
        }
        if (changed)
            Changed?.Invoke();
    }

    /// <summary>
    /// Тихая неблокирующая проверка новой версии приложения с общим кулдауном (по умолчанию 60 мин)
    /// и защитной паузой после сетевых ошибок (15 мин): не мешает ручной проверке в окне
    /// «Обновления и драйверы», не спамит GitHub в офлайне и защищена от параллельных запросов.
    /// </summary>
    internal static async Task<ApplicationUpdate?> TryCheckIfStaleAsync(
        TimeSpan cooldown,
        CancellationToken cancellationToken = default)
    {
        var cached = Available;
        if (cached is not null)
            return cached;

        DateTime last;
        DateTime lastFailed;
        lock (Gate)
        {
            last = _lastCheckedUtc;
            lastFailed = _lastFailedCheckUtc;
        }
        DateTime now = DateTime.UtcNow;
        if (last != DateTime.MinValue && (now - last) < cooldown)
            return null;
        TimeSpan failBackoff = cooldown < FailedCheckBackoff ? cooldown : FailedCheckBackoff;
        if (lastFailed != DateTime.MinValue && (now - lastFailed) < failBackoff)
            return null;

        if (Interlocked.CompareExchange(ref _staleCheckInFlight, 1, 0) != 0)
            return Available;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
            var overrideFn = CheckOverrideForTests;
            var check = overrideFn is not null
                ? await overrideFn(timeoutCts.Token).ConfigureAwait(false)
                : await new ApplicationUpdateService().CheckAsync(timeoutCts.Token).ConfigureAwait(false);
            if (check is not null)
                Publish(check.Update);
            else
            {
                lock (Gate)
                    _lastFailedCheckUtc = DateTime.UtcNow;
            }
            return Available;
        }
        catch (OperationCanceledException)
        {
            // Если отмена пришла из-за 6-секундного таймаута (не от закрытия окна), ставим backoff.
            if (!cancellationToken.IsCancellationRequested)
            {
                lock (Gate)
                    _lastFailedCheckUtc = DateTime.UtcNow;
            }
            return Available;
        }
        catch (Exception ex)
        {
            lock (Gate)
                _lastFailedCheckUtc = DateTime.UtcNow;
            AppLog.Error("Checkup wizard application update check failed", ex);
            return Available;
        }
        finally
        {
            Interlocked.Exchange(ref _staleCheckInFlight, 0);
        }
    }

    private readonly ApplicationUpdateService _service = new();
    private readonly Lock _ctsGate = new();
    private CancellationTokenSource? _cancellation;
    private int _started;
    private volatile bool _disposed;

    internal void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) != 0)
            return;

        CancellationTokenSource cts;
        lock (_ctsGate)
        {
            if (_disposed)
                return;
            cts = new CancellationTokenSource();
            _cancellation = cts;
        }
        _ = RunAsync(cts);
    }

    private async Task RunAsync(CancellationTokenSource cts)
    {
        var cancellationToken = cts.Token;
        var delay = FirstDelay;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken);
                    // Null - GitHub не ответил по существу: прежнее состояние точки остаётся.
                    var check = await _service.CheckAsync(cancellationToken);
                    if (check is not null)
                        Publish(check.Update);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // Сеть недоступна или GitHub ответил ошибкой - к следующей
                    // проверке это пройдёт само, поэтому только запись в журнал.
                    AppLog.Error("Background application update check failed", exception);
                }
                delay = Interval;
            }
        }
        finally
        {
            lock (_ctsGate)
            {
                if (ReferenceEquals(_cancellation, cts))
                    _cancellation = null;
            }
            try { cts.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CancellationTokenSource? cts;
        lock (_ctsGate)
            cts = _cancellation;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
