namespace CiscoTopology.WinForms;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const string MutexName = @"Local\CiscoNetworkScanner.SingleInstance";
    private const string ActivationEventName = @"Local\CiscoNetworkScanner.Activate";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activationEvent;
    private RegisteredWaitHandle? _activationWait;
    private bool _ownsMutex;

    public bool IsPrimaryInstance { get; }

    public SingleInstanceCoordinator()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        _ownsMutex = createdNew;
        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
    }

    public void ActivatePrimaryInstance()
    {
        if (!IsPrimaryInstance) _activationEvent.Set();
    }

    public void ListenForActivation(Control owner, Action activate)
    {
        if (!IsPrimaryInstance) throw new InvalidOperationException("Only the primary instance can listen for activation.");
        _activationWait = ThreadPool.RegisterWaitForSingleObject(_activationEvent, (_, _) =>
        {
            if (owner.IsDisposed || !owner.IsHandleCreated) return;
            try { owner.BeginInvoke(activate); }
            catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _activationWait?.Unregister(null);
        _activationEvent.Dispose();
        if (_ownsMutex)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            _ownsMutex = false;
        }
        _mutex.Dispose();
    }
}
