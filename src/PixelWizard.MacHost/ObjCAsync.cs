using System;
using System.Threading;

namespace PixelWizard.MacHost;

/// <summary>Why an asynchronous Objective-C call produced no result.</summary>
internal enum ObjCAsyncOutcome
{
    /// <summary>The handler ran with a non-null result, which the caller now owns (it was retained).</summary>
    Ok,
    /// <summary>The handler ran but had no result (typically an NSError, for example no Screen Recording permission).</summary>
    NoResult,
    /// <summary>The handler did not run within the timeout. The call was abandoned and a late result is discarded.</summary>
    TimedOut,
    /// <summary>The call could not be started.</summary>
    StartFailed,
}

/// <summary>
/// Bridges a block-based completion handler to a synchronous call with a bounded wait. Never blocks
/// forever: after the timeout the request is abandoned, and a result that arrives later is dropped
/// without being retained, so nothing leaks.
/// </summary>
internal static class ObjCAsync
{
    /// <param name="isa">The _NSConcreteGlobalBlock class object.</param>
    /// <param name="start">Starts the call, passing the completion block. May throw.</param>
    /// <param name="retain">Called inside the handler to take ownership of the first argument (it is only valid during the handler).</param>
    /// <param name="timeout">Longest the caller waits.</param>
    /// <param name="result">The retained result when the outcome is <see cref="ObjCAsyncOutcome.Ok"/>, otherwise zero.</param>
    public static ObjCAsyncOutcome Run(IntPtr isa, Action<IntPtr> start, Func<IntPtr, IntPtr> retain,
        TimeSpan timeout, out IntPtr result)
    {
        result = IntPtr.Zero;
        var gate = new object();
        using var signal = new ManualResetEventSlim(false);
        bool abandoned = false, completed = false;
        IntPtr got = IntPtr.Zero;

        var block = ObjCBlock.Create(isa, (first, _) =>
        {
            lock (gate)
            {
                if (abandoned) return; // the waiter is gone: do not retain, nothing to release
                if (first != IntPtr.Zero) got = retain(first);
                completed = true;
            }
            signal.Set();
        }, out var id);

        try { start(block); }
        catch
        {
            ObjCBlock.Cancel(id);
            return ObjCAsyncOutcome.StartFailed;
        }

        signal.Wait(timeout);
        lock (gate)
        {
            if (!completed)
            {
                abandoned = true;
                ObjCBlock.Cancel(id);
                return ObjCAsyncOutcome.TimedOut;
            }
        }
        result = got;
        return got == IntPtr.Zero ? ObjCAsyncOutcome.NoResult : ObjCAsyncOutcome.Ok;
    }
}
