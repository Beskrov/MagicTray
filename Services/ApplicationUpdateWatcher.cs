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

    private static readonly Lock Gate = new();
    private static ApplicationUpdate? _available;

    /// <summary>Сообщает, что найденное обновление появилось или сменилось.</summary>
    internal static event Action? Changed;

    /// <summary>Доступное обновление приложения или null, если его нет.</summary>
    internal static ApplicationUpdate? Available
    {
        get { lock (Gate) return _available; }
    }

    /// <summary>
    /// Запоминает результат проверки. Вызывается и отсюда, и из окна драйверов:
    /// проверка там свежее фоновой, поэтому её результат тоже гасит или
    /// зажигает точку на значке.
    /// </summary>
    internal static void Publish(ApplicationUpdate? update)
    {
        lock (Gate)
        {
            if (_available?.Version == update?.Version)
                return;
            _available = update;
        }
        Changed?.Invoke();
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
