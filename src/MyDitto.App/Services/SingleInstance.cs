using System;
using System.Threading;
using MyDitto.Native;

namespace MyDitto.App.Services;

/// <summary>Named mutex + event: a second instance asks the first one to show the popup (APP-2).</summary>
public sealed class SingleInstance : IDisposable
{
    private const string Name = @"Local\myDitto.SingleInstance";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private Thread? _listener;
    private volatile bool _disposed;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, Name, out bool createdNew);
        IsFirst = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
    }

    public bool IsFirst { get; }

    public void SignalFirstInstance()
    {
        Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
        _showEvent.Set();
    }

    public void Listen(Action onShowRequested)
    {
        _listener = new Thread(() =>
        {
            while (!_disposed)
            {
                try
                {
                    _showEvent.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                if (!_disposed) onShowRequested();
            }
        }) { IsBackground = true, Name = "single-instance" };
        _listener.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        if (IsFirst)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _mutex.Dispose();
    }
}
