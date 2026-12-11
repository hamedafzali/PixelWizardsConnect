using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace PixelWizard.MacHost;

/// <summary>
/// Hand-built Objective-C block literals, so a plain <c>net9.0</c> assembly can pass a completion
/// handler to an Objective-C API (no net9.0-macos workload, no native helper).
///
/// Layout (Clang block ABI, 64-bit): isa, flags, reserved, invoke, descriptor, then one trailing
/// context word that this class adds. The block is a GLOBAL block (<c>_NSConcreteGlobalBlock</c>,
/// BLOCK_IS_GLOBAL): <c>Block_copy</c>/<c>Block_release</c> on it are no-ops, so the receiver may copy and
/// release it freely and the memory stays ours. It captures nothing; the managed callback is found
/// through the context word instead. Blocks are pooled and never freed (bounded by the number of
/// completions in flight), because the runtime may still read the flags after the handler returns.
///
/// Handler signature handled here: <c>void (^)(id a, id b)</c>, which is both
/// <c>SCShareableContent</c>'s <c>(content, error)</c> and <c>SCScreenshotManager</c>'s <c>(image, error)</c>.
/// The arguments are only valid for the duration of the call; the handler must retain what it keeps.
/// </summary>
internal static unsafe class ObjCBlock
{
    public const int BlockIsGlobal = 1 << 28;

    // Byte offsets inside the literal.
    public const int IsaOffset = 0, FlagsOffset = 8, ReservedOffset = 12, InvokeOffset = 16, DescriptorOffset = 24, ContextOffset = 32;
    public const int LiteralSize = 40;
    public const int DescriptorSize = 16;

    private static readonly ConcurrentDictionary<long, Action<IntPtr, IntPtr>> Handlers = new();
    private static readonly ConcurrentBag<IntPtr> Pool = new();
    private static IntPtr _descriptor;
    private static long _nextId;

    /// <summary>Handlers registered and not yet invoked or cancelled.</summary>
    public static int PendingCount => Handlers.Count;

    /// <summary>The runtime's <c>_NSConcreteGlobalBlock</c> class object, or zero when it cannot be resolved.</summary>
    public static IntPtr ResolveGlobalBlockIsa()
    {
        try
        {
            var lib = NativeLibrary.Load("/usr/lib/libSystem.B.dylib");
            return NativeLibrary.TryGetExport(lib, "_NSConcreteGlobalBlock", out var p) ? p : IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
    }

    /// <summary>
    /// Builds a block whose invocation calls <paramref name="handler"/> once. Returns the block pointer and the
    /// id to <see cref="Cancel"/> with if the caller gives up (the block stays valid for a late call).
    /// </summary>
    public static IntPtr Create(IntPtr isa, Action<IntPtr, IntPtr> handler, out long id)
    {
        if (isa == IntPtr.Zero) throw new ArgumentException("A block needs the _NSConcreteGlobalBlock isa.", nameof(isa));
        id = System.Threading.Interlocked.Increment(ref _nextId);
        Handlers[id] = handler;

        if (!Pool.TryTake(out var block))
            block = (IntPtr)NativeMemory.AllocZeroed((nuint)LiteralSize);

        byte* b = (byte*)block;
        *(IntPtr*)(b + IsaOffset) = isa;
        *(int*)(b + FlagsOffset) = BlockIsGlobal;
        *(int*)(b + ReservedOffset) = 0;
        *(IntPtr*)(b + InvokeOffset) = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&Invoke;
        *(IntPtr*)(b + DescriptorOffset) = Descriptor();
        *(long*)(b + ContextOffset) = id;
        return block;
    }

    /// <summary>Drops the handler so a late invocation does nothing. The block memory is not reclaimed until it fires.</summary>
    public static void Cancel(long id) => Handlers.TryRemove(id, out _);

    public static long ReadContext(IntPtr block) => *(long*)((byte*)block + ContextOffset);

    private static IntPtr Descriptor()
    {
        if (_descriptor != IntPtr.Zero) return _descriptor;
        var d = (byte*)NativeMemory.AllocZeroed((nuint)DescriptorSize);
        *(ulong*)(d + 8) = LiteralSize; // descriptor->size
        if (System.Threading.Interlocked.CompareExchange(ref _descriptor, (IntPtr)d, IntPtr.Zero) != IntPtr.Zero)
            NativeMemory.Free(d);
        return _descriptor;
    }

    [UnmanagedCallersOnly]
    private static void Invoke(IntPtr block, IntPtr a, IntPtr b)
    {
        try
        {
            long id = ReadContext(block);
            if (Handlers.TryRemove(id, out var handler))
            {
                try { handler(a, b); } catch { /* never let a managed exception unwind into Objective-C */ }
            }
        }
        catch { }
        finally { Pool.Add(block); }
    }
}
