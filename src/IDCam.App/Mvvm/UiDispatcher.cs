namespace IDCam.App.Mvvm;

/// <summary>Memindahkan pekerjaan ke UI thread (thread yang membuat objek ini). Tanpa SynchronizationContext, dijalankan langsung.</summary>
public sealed class UiDispatcher
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly int _threadId = Environment.CurrentManagedThreadId;

    public void Post(Action action)
    {
        if (_context is null || Environment.CurrentManagedThreadId == _threadId) action();
        else _context.Post(_ => action(), null);
    }
}
