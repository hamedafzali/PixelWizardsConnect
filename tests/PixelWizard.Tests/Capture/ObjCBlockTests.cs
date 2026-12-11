using System.Runtime.InteropServices;
using PixelWizard.MacHost;
using Xunit;

namespace PixelWizard.Tests.Capture;

public unsafe class ObjCBlockTests
{
    private static readonly IntPtr FakeIsa = (IntPtr)0x1234;

    private static void Call(IntPtr block, IntPtr a, IntPtr b)
    {
        var fn = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Marshal.ReadIntPtr(block, ObjCBlock.InvokeOffset);
        fn(block, a, b);
    }

    [Fact]
    public void Layout_MatchesTheClangGlobalBlockAbi()
    {
        var block = ObjCBlock.Create(FakeIsa, (_, _) => { }, out var id);
        Assert.Equal(FakeIsa, Marshal.ReadIntPtr(block, ObjCBlock.IsaOffset));
        Assert.Equal(1 << 28, Marshal.ReadInt32(block, ObjCBlock.FlagsOffset)); // BLOCK_IS_GLOBAL only
        Assert.Equal(0, Marshal.ReadInt32(block, ObjCBlock.ReservedOffset));
        Assert.NotEqual(IntPtr.Zero, Marshal.ReadIntPtr(block, ObjCBlock.InvokeOffset));
        Assert.Equal(id, ObjCBlock.ReadContext(block));

        var desc = Marshal.ReadIntPtr(block, ObjCBlock.DescriptorOffset);
        Assert.NotEqual(IntPtr.Zero, desc);
        Assert.Equal(0L, Marshal.ReadInt64(desc, 0));
        Assert.Equal((long)ObjCBlock.LiteralSize, Marshal.ReadInt64(desc, 8));
        Assert.Equal(40, ObjCBlock.LiteralSize);
        Assert.Equal(ObjCBlock.ContextOffset + 8, ObjCBlock.LiteralSize);
        ObjCBlock.Cancel(id);
    }

    [Fact]
    public void Invoke_PassesBothArgumentsToTheHandler_Once()
    {
        IntPtr ga = default, gb = default; int calls = 0;
        var block = ObjCBlock.Create(FakeIsa, (a, b) => { ga = a; gb = b; calls++; }, out _);
        Call(block, (IntPtr)11, (IntPtr)22);
        Call(block, (IntPtr)33, (IntPtr)44); // a second call must be ignored
        Assert.Equal(1, calls);
        Assert.Equal((IntPtr)11, ga);
        Assert.Equal((IntPtr)22, gb);
    }

    [Fact]
    public void Cancel_MakesALateInvocationHarmless()
    {
        int calls = 0;
        var block = ObjCBlock.Create(FakeIsa, (_, _) => calls++, out var id);
        ObjCBlock.Cancel(id);
        Call(block, default, default);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void HandlerException_DoesNotEscape()
    {
        var block = ObjCBlock.Create(FakeIsa, (_, _) => throw new InvalidOperationException(), out _);
        Call(block, default, default); // would crash the test host if it unwound through native code
    }

    [Fact]
    public void Create_WithoutIsa_Throws() =>
        Assert.Throws<ArgumentException>(() => ObjCBlock.Create(IntPtr.Zero, (_, _) => { }, out _));

    [SkippableFact]
    public void GlobalBlockIsa_ResolvesOnMacOS()
    {
        Skip.IfNot(OperatingSystem.IsMacOS(), "libSystem block symbols only exist on macOS.");
        Assert.NotEqual(IntPtr.Zero, ObjCBlock.ResolveGlobalBlockIsa());
    }
}
