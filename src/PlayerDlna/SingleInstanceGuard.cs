using System.Threading;

namespace PlayerDlna;

// Keeps one receiver per user session. A second launch asks the running instance to show its
// window and exits, because two renderers would announce the same device twice.
internal sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\PlayerDlna.SingleInstance.6E4D9B2C.Mutex";
    private const string ActivationEventName = @"Local\PlayerDlna.SingleInstance.6E4D9B2C.Activate";

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _activationEvent;
    private readonly RegisteredWaitHandle? _registration;

    private SingleInstanceGuard(Mutex? mutex, EventWaitHandle? activationEvent, Action onActivationRequested)
    {
        _mutex = mutex;
        _activationEvent = activationEvent;
        if (activationEvent is not null)
        {
            _registration = ThreadPool.RegisterWaitForSingleObject(
                activationEvent,
                (_, _) => onActivationRequested(),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
    }

    // Returns false when another instance already owns this session (that instance has been asked
    // to show its window). When the named objects cannot be created the app simply runs unguarded.
    public static bool TryAcquire(Action onActivationRequested, out SingleInstanceGuard? guard)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: false, MutexName, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                SignalRunningInstance();
                guard = null;
                return false;
            }

            var activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
            guard = new SingleInstanceGuard(mutex, activationEvent, onActivationRequested);
            return true;
        }
        catch (Exception)
        {
            guard = new SingleInstanceGuard(null, null, onActivationRequested);
            return true;
        }
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var created = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName, out var createdNew);
            if (!createdNew)
                created.Set();
        }
        catch
        {
            // The running instance still comes up with its window on its own.
        }
    }

    public void Dispose()
    {
        try { _registration?.Unregister(null); } catch { }
        try { _activationEvent?.Dispose(); } catch { }
        try { _mutex?.Dispose(); } catch { }
    }
}
