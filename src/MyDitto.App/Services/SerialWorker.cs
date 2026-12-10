using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace MyDitto.App.Services;

/// <summary>A dedicated background thread that runs queued work in order (STO-6, CAP-11).</summary>
public sealed class SerialWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public SerialWorker(string name, bool sta = false)
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        if (sta) _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Run()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error($"Unhandled error on worker '{_thread.Name}'", ex);
            }
        }
    }

    public void Post(Action action)
    {
        if (!_queue.IsAddingCompleted)
            _queue.Add(action);
    }

    public Task<T> Run<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public Task Run(Action action) => Run(() => { action(); return true; });

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(3));
    }
}
